namespace Raider.Desktop.ViewModels;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Raider.Core.Models;
using Raider.Core.Services;
using System.Collections.ObjectModel;
using System.IO;
using System;

/// <summary>
/// View model for a detected game Instance. Its Run always uses the Account logged in to this Instance and only
/// talks to this Instance's own plugin.
/// </summary>
public sealed partial class InstanceViewModel : ObservableObject
{
    private readonly IAccountStore _accountStore;
    private readonly Func<int, RunOrchestrator> _orchestratorForInstance;
    private readonly Action _onRunStateChanged;
    private CancellationTokenSource? _runCts;

    public InstanceViewModel(
        Instance instance,
        IAccountStore accountStore,
        Func<int, RunOrchestrator> orchestratorForInstance,
        Action onRunStateChanged)
    {
        _accountStore = accountStore;
        _orchestratorForInstance = orchestratorForInstance;
        _onRunStateChanged = onRunStateChanged;

        Id = instance.Id;
        ProcessId = instance.ProcessId;
        GamePath = instance.GamePath;
        State = instance.State;
        UpdatePlayer(instance);
    }

    public string Id { get; }

    public int ProcessId { get; }

    public string GamePath { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRunNow))]
    [NotifyCanExecuteChangedFor(nameof(RunNowCommand))]
    private string? _accountId;

    [ObservableProperty]
    private string? _playerName;

    [ObservableProperty]
    private string _accountName = "Not logged in";

    [ObservableProperty]
    private string _subtitle = string.Empty;

    /// <summary>The game runs an older plugin build than Raider ships; a restart of the game loads the new one.</summary>
    [ObservableProperty]
    private bool _runsOutdatedPlugin;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateDisplay), nameof(CanRunNow), nameof(IsRunning), nameof(IsNotRunning))]
    [NotifyCanExecuteChangedFor(nameof(RunNowCommand), nameof(StopCommand))]
    private InstanceState _state;

    [ObservableProperty]
    private DateTimeOffset? _lastRunStartedAt;

    [ObservableProperty]
    private DateTimeOffset? _lastRunCompletedAt;

    [ObservableProperty]
    private RunStatus? _lastRunStatus;

    /// <summary>One line: the Chore running, or the last Run in a few words ("12 done · 1 failed"); the lines are in <see cref="ResultLines"/>.</summary>
    [ObservableProperty]
    private string? _lastRunMessage;

    /// <summary>The last Run's result per Chore, failures first; shown in this Instance's tab.</summary>
    public ObservableCollection<RunResultLine> ResultLines { get; } = new();

    /// <summary>The resources the last Run used up.</summary>
    public ObservableCollection<ResourceChangeLine> Spent { get; } = new();

    /// <summary>The resources the last Run brought in.</summary>
    public ObservableCollection<ResourceChangeLine> Gained { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFailures))]
    private int _failedCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblems))]
    private int _problemCount;

    /// <summary>Whether the plugin reported the resources at the last Run's start and end.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResourcesNote))]
    private bool _resourcesKnown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResourcesNote))]
    private bool _hasRunResult;

    public bool HasFailures => FailedCount > 0;

    public bool HasProblems => ProblemCount > 0;

    /// <summary>Why no resources are listed, or null when there is nothing to explain.</summary>
    public string? ResourcesNote =>
        !HasRunResult ? null
        : !ResourcesKnown ? "The plugin did not report the resources (update the plugin to see them)"
        : Spent.Count == 0 && Gained.Count == 0 ? "No resources changed"
        : null;

    public string StateDisplay => State switch
    {
        InstanceState.Idle => "Idle",
        InstanceState.Busy => "Busy",
        InstanceState.Running => "Running",
        InstanceState.DoneToday => "Done Today",
        InstanceState.Failed => "Failed",
        InstanceState.Duplicate => "Duplicate",
        _ => State.ToString()
    };

    /// <summary>A Run of this Instance is going on, so it can be stopped.</summary>
    public bool IsRunning => State == InstanceState.Running;

    public bool IsNotRunning => !IsRunning;

    /// <summary>A Run needs a logged-in player, and never two Runs at once on one Instance.</summary>
    public bool CanRunNow =>
        AccountId != null && State is InstanceState.Idle or InstanceState.Failed or InstanceState.DoneToday;

    /// <summary>
    /// Takes who is logged in from a fresh detection. Run state (results, Running) stays as it is: detection
    /// doesn't know it.
    /// </summary>
    public void UpdatePlayer(Instance instance)
    {
        AccountId = instance.AccountId;
        PlayerName = instance.PlayerName;
        // UpdateAccountName replaces this with the Account's own name once the Accounts are at hand
        AccountName = instance.AccountId == null
            ? (instance.GameUserId == null ? "Not logged in" : "Unknown player")
            : instance.PlayerName ?? "Logged in";
        RunsOutdatedPlugin = instance.RunsOutdatedPlugin;
        Subtitle = (instance.GameUserId == null
            ? $"pid {ProcessId}"
            : $"pid {ProcessId} · user {instance.GameUserId}")
            + (instance.RunsOutdatedPlugin ? " · old plugin build, restart Raid" : string.Empty);
    }

    /// <summary>Shows the linked Account's current name (it can be renamed in the Accounts panel).</summary>
    public void UpdateAccountName(IReadOnlyList<Account> accounts)
    {
        if (AccountId != null && accounts.FirstOrDefault(a => a.Id == AccountId) is { } account)
        {
            AccountName = account.DisplayName;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRunNow))]
    internal async Task RunNowAsync()
    {
        if (AccountId == null)
        {
            LastRunMessage = "Nobody is logged in to this Instance";
            return;
        }

        _runCts?.Cancel();
        _runCts = new CancellationTokenSource();

        State = InstanceState.Running;
        LastRunStartedAt = DateTimeOffset.UtcNow;
        LastRunMessage = "Running...";
        ShowResults(null);
        _onRunStateChanged();

        try
        {
            var accounts = await _accountStore.LoadAsync();
            var account = accounts.FirstOrDefault(a => a.Id == AccountId);
            if (account == null)
            {
                LastRunMessage = "The logged-in player's Account was deleted";
                State = InstanceState.Failed;
                return;
            }

            if (account.Routine.Chores.Count == 0)
            {
                LastRunMessage = "No Chores ticked for this Account";
                State = InstanceState.Idle;
                return;
            }

            var logDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Raider", "logs", "instances", ProcessId.ToString(), DateTime.Now.ToString("yyyyMMdd-HHmmss"));

            // Created here, on the UI thread, so each report lands there. A report can arrive after the Run has ended
            // or while it is stopping; it is dropped then, so it never covers the summary or "Stopping..."
            var runCts = _runCts;
            var progress = new Progress<RunProgress>(p =>
            {
                if (State == InstanceState.Running && !runCts.IsCancellationRequested)
                {
                    LastRunMessage = RunSummary.Running(p);
                }
            });
            var run = await _orchestratorForInstance(ProcessId).ExecuteRunAsync(account, logDirectory, runCts.Token, progress);

            LastRunCompletedAt = DateTimeOffset.UtcNow;
            LastRunStatus = run.Status;
            State = run.Status == RunStatus.Stopped
                ? InstanceState.Idle
                : run.HasFailures || run.Status == RunStatus.Aborted ? InstanceState.Failed : InstanceState.DoneToday;
            LastRunMessage = RunSummary.Headline(run);
            ShowResults(run);
        }
        catch (OperationCanceledException)
        {
            State = InstanceState.Idle;
            LastRunMessage = "Stopped";
        }
        catch (Exception ex)
        {
            State = InstanceState.Failed;
            LastRunMessage = $"Error: {ex.Message}";
        }
        finally
        {
            _onRunStateChanged();
        }
    }

    /// <summary>Fills this Instance's tab from <paramref name="run"/>; empties it when null (a Run is starting).</summary>
    private void ShowResults(Run? run)
    {
        ResultLines.Clear();
        Spent.Clear();
        Gained.Clear();
        if (run != null)
        {
            foreach (var line in RunSummary.Lines(run)) ResultLines.Add(line);
            foreach (var line in RunSummary.Spent(run)) Spent.Add(line);
            foreach (var line in RunSummary.Gained(run)) Gained.Add(line);
        }

        FailedCount = ResultLines.Count(l => l.Kind == RunResultKind.Failed);
        ProblemCount = ResultLines.Count(l => l.Kind == RunResultKind.Problems);
        ResourcesKnown = run?.ResourceChanges != null;
        HasRunResult = run != null;
        OnPropertyChanged(nameof(ResourcesNote));
    }

    /// <summary>
    /// Stops this Instance's Run: the Chore running is asked to stop at its next step (a battle already started plays
    /// out in Raid), and no further Chore starts. The Chores that finished keep their results.
    /// </summary>
    [RelayCommand(CanExecute = nameof(IsRunning))]
    internal void Stop()
    {
        _runCts?.Cancel();
        LastRunMessage = "Stopping...";
    }
}
