namespace Raider.Desktop.ViewModels;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Raider.Core.Models;
using Raider.Core.Ports;
using Raider.Core.Services;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System;

/// <summary>
/// View model for the Instances and Accounts window.
/// </summary>
public sealed partial class InstancesAndAccountsViewModel : ObservableObject
{
    private readonly IInstanceDetectionService _instanceDetectionService;
    private readonly IAccountStore _accountStore;
    private readonly Func<int, RunOrchestrator> _orchestratorForInstance;
    private readonly IGameDetectionService _gameDetectionService;
    private readonly PluginConnection _pluginConnection;
    private readonly PluginRepair _pluginRepair;

    // When the plugin was last put in the game folder; Raid processes started before then still run the old one
    private DateTime? _pluginChangedAt;
    private readonly ILogger<InstancesAndAccountsViewModel> _logger;
    private CancellationTokenSource? _refreshCts;
    private readonly object _instancesLock = new();

    public InstancesAndAccountsViewModel(
        IInstanceDetectionService instanceDetectionService,
        IAccountStore accountStore,
        Func<int, RunOrchestrator> orchestratorForInstance,
        IGameDetectionService gameDetectionService,
        PluginConnection pluginConnection,
        PluginRepair pluginRepair,
        ILogger<InstancesAndAccountsViewModel> logger)
    {
        _pluginRepair = pluginRepair;
        _gameDetectionService = gameDetectionService;
        _pluginConnection = pluginConnection;
        _instanceDetectionService = instanceDetectionService;
        _accountStore = accountStore;
        _orchestratorForInstance = orchestratorForInstance;
        _logger = logger;

        Instances = new ObservableCollection<InstanceViewModel>();
        Accounts = new ObservableCollection<AccountItemViewModel>();
        
        StatusMessage = "Initializing...";
        LogEntries = new ObservableCollection<string>();
    }

    public ObservableCollection<InstanceViewModel> Instances { get; }

    public ObservableCollection<AccountItemViewModel> Accounts { get; }

    [ObservableProperty]
    private string _statusMessage;

    [ObservableProperty]
    private bool _isRefreshing;

    public ObservableCollection<string> LogEntries { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunAllInstancesCommand), nameof(StopAllInstancesCommand))]
    private bool _isRunningAny;

    /// <summary>
    /// Initializes the view model - loads accounts and starts instance detection.
    /// </summary>
    public async Task InitializeAsync()
    {
        await RepairPluginAsync(retryNow: true);
        await LoadPluginTokenAsync();
        await LoadAccountsAsync();
        await RefreshInstancesAsync();
        StartPeriodicRefresh();
    }

    /// <summary>
    /// Puts BepInEx and the plugin back when a Raid update has deleted them, and uses the new token. Running Instances
    /// only load the plugin once restarted, so the player is told to restart them.
    /// </summary>
    private async Task RepairPluginAsync(bool retryNow)
    {
        var progress = new Progress<string>(AddLog);
        var result = await _pluginRepair.EnsureInstalledAsync(progress, retryNow);
        switch (result.Outcome)
        {
            case PluginRepairOutcome.Reinstalled:
                _pluginConnection.Token = result.Token;
                _pluginChangedAt = DateTime.Now;
                StatusMessage = "Plugin reinstalled (a Raid update had removed it): restart every running Raid";
                AddLog("The plugin was missing from the game folder (a Raid update removes it) and is reinstalled. "
                    + "Restart every running Raid to load it; the first start after this takes a few minutes.");
                break;
            case PluginRepairOutcome.PluginUpdated:
                _pluginChangedAt = DateTime.Now;
                StatusMessage = "Plugin updated to this Raider's build: restart every running Raid";
                AddLog("The plugin in the game folder differed from this Raider's build and is replaced. "
                    + "Restart every running Raid to load it.");
                break;
            case PluginRepairOutcome.Failed:
                StatusMessage = $"Plugin missing from the game folder; reinstalling failed: {result.Message}";
                AddLog($"Could not reinstall the plugin: {result.Message}");
                break;
        }
    }

    /// <summary>Whether Raid process <paramref name="processId"/> started before <paramref name="time"/>.</summary>
    private static bool StartedBefore(int processId, DateTime? time)
    {
        if (time == null)
        {
            return false;
        }

        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(processId);
            return process.StartTime < time;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Reads the per-install token from the game folder so requests to the plugin are authorized.
    /// Never creates one: a new token only takes effect once the plugin is (re)installed.
    /// </summary>
    private async Task LoadPluginTokenAsync()
    {
        try
        {
            var game = await _gameDetectionService.FindGameInstallationAsync();
            var tokenPath = game == null ? null : Path.Combine(game.GamePath, "raider.token");
            if (tokenPath == null || !File.Exists(tokenPath))
            {
                AddLog("No plugin token found; install the plugin first");
                return;
            }

            _pluginConnection.Token = (await File.ReadAllTextAsync(tokenPath)).Trim();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reading plugin token");
            AddLog($"Could not read the plugin token: {ex.Message}");
        }
    }

    /// <summary>
    /// Loads accounts from the store.
    /// </summary>
    private async Task LoadAccountsAsync()
    {
        try
        {
            var accounts = await _accountStore.LoadAsync();
            Accounts.Clear();
            foreach (var account in accounts)
            {
                Accounts.Add(new AccountItemViewModel(account, SaveAccountsInBackground));
            }
            AddLog($"Loaded {accounts.Count} account(s)");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading accounts");
            AddLog($"Could not load accounts: {ex.Message}");
        }
    }

    /// <summary>
    /// Refreshes the list of detected instances.
    /// </summary>
    [RelayCommand]
    private async Task RefreshInstancesAsync()
    {
        if (IsRefreshing)
            return;

        IsRefreshing = true;
        await RepairPluginAsync(retryNow: false);
        StatusMessage = "Detecting instances...";
        AddLog("Detecting game instances...");

        try
        {
            var accounts = await _accountStore.LoadAsync();
            var detected = await _instanceDetectionService.DetectInstancesAsync(accounts);

            // Whoever is logged in gets an Account, so each Instance runs its own player's Routine
            var (linkedAccounts, detectedInstances, accountsChanged) = AccountLinker.Link(accounts, detected);
            if (accountsChanged)
            {
                await _accountStore.SaveAsync(linkedAccounts);
                await LoadAccountsAsync();
                AddLog("Linked the logged-in player(s) to their Account");
            }

            lock (_instancesLock)
            {
                var detectedIds = new HashSet<string>(detectedInstances.Select(i => i.Id));

                // Drop Instances whose game has closed
                for (int i = Instances.Count - 1; i >= 0; i--)
                {
                    if (!detectedIds.Contains(Instances[i].Id))
                    {
                        Instances.RemoveAt(i);
                    }
                }

                foreach (var instance in detectedInstances)
                {
                    var existing = Instances.FirstOrDefault(i => i.Id == instance.Id);
                    if (instance.RunsOutdatedPlugin && existing?.RunsOutdatedPlugin != true)
                    {
                        AddLog($"Raid (pid {instance.ProcessId}) runs an older Raider plugin build; restart it to get Raider's latest fixes");
                    }

                    if (existing != null)
                    {
                        // Keeps its Run state and last results; only who is logged in can change
                        existing.UpdatePlayer(instance);
                    }
                    else
                    {
                        Instances.Add(new InstanceViewModel(
                            instance,
                            _accountStore,
                            _orchestratorForInstance,
                            OnInstanceRunStateChanged));
                    }
                }

                MarkDuplicateInstances();
            }

            foreach (var instanceVm in Instances)
            {
                instanceVm.UpdateAccountName(linkedAccounts);
            }
            RunAllInstancesCommand.NotifyCanExecuteChanged();

            var stale = Instances.Count(i => i.RunsOutdatedPlugin || StartedBefore(i.ProcessId, _pluginChangedAt));
            StatusMessage = stale > 0
                ? $"Found {Instances.Count} instance(s); {stale} still on the old plugin: restart them to load the new one"
                : $"Found {Instances.Count} instance(s)";
            AddLog($"Detected {Instances.Count} game instance(s)");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error detecting instances");
            StatusMessage = $"Error: {ex.Message}";
            AddLog($"Error detecting instances: {ex.Message}");
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    private void MarkDuplicateInstances()
    {
        var accountCounts = Instances
            .Where(i => i.AccountId != null)
            .GroupBy(i => i.AccountId!)
            .ToDictionary(g => g.Key, g => g.Count());

        foreach (var instance in Instances)
        {
            // A Run in progress keeps going; its state is settled when it ends
            if (instance.State == InstanceState.Running)
                continue;

            if (instance.AccountId != null && accountCounts.GetValueOrDefault(instance.AccountId, 0) > 1)
            {
                if (instance.State != InstanceState.Duplicate)
                {
                    instance.State = InstanceState.Duplicate;
                }
            }
            else if (instance.State == InstanceState.Duplicate)
            {
                instance.State = InstanceState.Idle;
            }
        }
    }

    /// <summary>
    /// Runs all idle instances.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRunAll))]
    private async Task RunAllInstancesAsync()
    {
        var idleInstances = Instances.Where(i => i.CanRunNow).ToList();
        if (idleInstances.Count == 0)
            return;

        IsRunningAny = true;
        StatusMessage = $"Running {idleInstances.Count} instance(s)...";
        AddLog($"Starting runs for {idleInstances.Count} instance(s)");

        try
        {
            // Run all instances in parallel (each in its own game process)
            var tasks = idleInstances.Select(i => i.RunNowAsync()).ToList();
            await Task.WhenAll(tasks);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error running instances");
            StatusMessage = $"Error: {ex.Message}";
            AddLog($"Error: {ex.Message}");
        }
        finally
        {
            IsRunningAny = false;
            StatusMessage = "Ready";
        }
    }

    private bool CanRunAll() => !IsRunningAny && Instances.Any(i => i.CanRunNow);

    /// <summary>Stops every Instance's Run (see <see cref="InstanceViewModel.Stop"/>).</summary>
    [RelayCommand(CanExecute = nameof(IsRunningAny))]
    private void StopAllInstances()
    {
        var running = Instances.Where(i => i.IsRunning).ToList();
        foreach (var instance in running)
        {
            instance.Stop();
        }

        StatusMessage = $"Stopping {running.Count} instance(s)...";
        AddLog($"Stopping runs for {running.Count} instance(s)");
    }

    private void OnInstanceRunStateChanged()
    {
        // A Run started or ended: update IsRunningAny from whether any instance is running
        IsRunningAny = Instances.Any(i => i.State == InstanceState.Running || i.State == InstanceState.Busy);
        
        // Re-check duplicates after runs complete
        MarkDuplicateInstances();
    }

    /// <summary>
    /// Starts periodic instance refresh.
    /// </summary>
    private void StartPeriodicRefresh()
    {
        _refreshCts?.Cancel();
        _refreshCts = new CancellationTokenSource();

        _ = Task.Run(async () =>
        {
            while (!_refreshCts.Token.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(10), _refreshCts.Token);
                if (!_refreshCts.Token.IsCancellationRequested)
                {
                    await Application.Current?.Dispatcher.InvokeAsync(() => RefreshInstancesAsync())!;
                }
            }
        }, _refreshCts.Token);
    }

    [RelayCommand]
    private async Task RemoveAccountAsync(AccountItemViewModel? item)
    {
        if (item == null)
            return;

        Accounts.Remove(item);
        await SaveAccountsAsync();
        AddLog($"Removed account {item.DisplayName}");
        
        // Refresh instances to update duplicate states
        await RefreshInstancesAsync();
    }

    private void SaveAccountsInBackground() => _ = SaveAccountsAsync();

    private async Task SaveAccountsAsync()
    {
        try
        {
            await _accountStore.SaveAsync(Accounts.Select(a => a.ToAccount()).ToList());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving accounts");
            AddLog($"Could not save accounts: {ex.Message}");
        }
    }

    private void AddLog(string message)
    {
        var timestamp = DateTime.Now.ToString("HH:mm:ss");
        var entry = $"[{timestamp}] {message}";
        
        Application.Current?.Dispatcher.Invoke(() =>
        {
            LogEntries.Insert(0, entry);
            while (LogEntries.Count > 100)
            {
                LogEntries.RemoveAt(LogEntries.Count - 1);
            }
        });
    }
}