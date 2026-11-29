namespace Raider.Desktop.ViewModels;

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Raider.Core.Models;

/// <summary>
/// One Account in the Accounts list, with its own Routine shown as Chore toggles.
/// </summary>
public sealed partial class AccountItemViewModel : ObservableObject
{
    private readonly Action _routineChanged;

    public AccountItemViewModel(Account account, Action routineChanged)
    {
        _routineChanged = routineChanged;
        Id = account.Id;
        PlariumLogin = account.PlariumLogin;
        GameUserId = account.GameUserId;
        _displayName = account.DisplayName;

        // Every Chore, grouped and in Run order (fixed by Raider); the ones in the Account's Routine are ticked
        var enabled = account.Routine.Chores.Select(c => c.Type).ToHashSet();
        Groups = Routine.Groups
            .Select(g => new ChoreGroupViewModel(
                g.Name,
                g.Chores.Select(c => new ChoreToggleViewModel(c, enabled.Contains(c.Type), OnChoreToggled)).ToList()))
            .ToList();
        Chores = new ObservableCollection<ChoreToggleViewModel>(Groups.SelectMany(g => g.Chores));

        _status = "Idle";
    }

    public string Id { get; }

    public string PlariumLogin { get; }

    /// <summary>Raid's user id of this Account's player, once an Instance has reported them.</summary>
    public string? GameUserId { get; }

    /// <summary>What tells this Account apart in the list: its game user id, else its Plarium login.</summary>
    public string Subtitle => GameUserId != null
        ? $" (user {GameUserId})"
        : PlariumLogin.Length > 0 ? $" ({PlariumLogin}, not seen in game yet)" : " (not seen in game yet)";

    [ObservableProperty]
    private string _displayName;

    public ObservableCollection<ChoreToggleViewModel> Chores { get; }

    /// <summary>The Chores as the Routine shows them: in groups, in Run order.</summary>
    public IReadOnlyList<ChoreGroupViewModel> Groups { get; }

    /// <summary>How many Chores are on, for the collapsed Routine's header.</summary>
    public string RoutineSummary => $"Routine: {Chores.Count(c => c.IsEnabled)} of {Chores.Count} Chores on";

    /// <summary>Whether this Account's Chore list is shown; collapsed by default so many Accounts fit.</summary>
    [ObservableProperty]
    private bool _isRoutineExpanded;

    /// <summary>Set while Select all / Deselect all switch many Chores, so the Routine is saved once.</summary>
    private bool _bulkChange;

    [ObservableProperty]
    private string _status;

    public Account ToAccount() => new(
        Id,
        PlariumLogin,
        DisplayName,
        // In Run order: Chores is built from Routine.Groups
        new Routine(Chores.Where(c => c.IsEnabled).Select(c => c.Chore).ToList()),
        GameUserId);

    private void OnChoreToggled()
    {
        if (_bulkChange)
        {
            return;
        }

        OnPropertyChanged(nameof(RoutineSummary));
        _routineChanged();
    }

    [RelayCommand]
    private void SelectAll() => SetAll(true);

    [RelayCommand]
    private void DeselectAll() => SetAll(false);

    private void SetAll(bool enabled)
    {
        _bulkChange = true;
        try
        {
            foreach (var chore in Chores)
            {
                chore.IsEnabled = enabled;
            }
        }
        finally
        {
            _bulkChange = false;
        }

        OnPropertyChanged(nameof(RoutineSummary));
        _routineChanged();
    }

    [RelayCommand]
    private void Rename()
    {
        // The rename is done by editing the DisplayName property directly
        // This command exists for the button binding
        _routineChanged();
    }
}

/// <summary>
/// One group of Chores in an Account's Routine (Collect, Battles, Rewards, ...).
/// </summary>
public sealed class ChoreGroupViewModel
{
    public ChoreGroupViewModel(string name, IReadOnlyList<ChoreToggleViewModel> chores)
    {
        Name = name;
        Chores = chores;
    }

    public string Name { get; }

    public IReadOnlyList<ChoreToggleViewModel> Chores { get; }
}

/// <summary>
/// A Chore that can be switched on or off in an Account's Routine.
/// </summary>
public sealed partial class ChoreToggleViewModel : ObservableObject
{
    private readonly Action _changed;

    public ChoreToggleViewModel(Chore chore, bool isEnabled, Action changed)
    {
        Chore = chore;
        _isEnabled = isEnabled;
        _changed = changed;
    }

    public Chore Chore { get; }

    public string Name => Chore.Name;

    /// <summary>For Do Daily quests: the steps it runs, which the Routine does not list on their own.</summary>
    public string? Description => Chore.Type == ChoreType.DoDailyQuests
        ? "Also runs, each only when an open Daily quest needs it: "
          + string.Join(", ", Routine.DailyQuestSteps.Select(c => c.Name)) + ". Then claims the Daily quests."
        : null;

    [ObservableProperty]
    private bool _isEnabled;

    partial void OnIsEnabledChanged(bool value) => _changed();
}
