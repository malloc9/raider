namespace Raider.Core.Services;

using Raider.Core.Models;
using Raider.Core.Ports;

/// <summary>
/// Orchestrates the execution of a Run for an Account.
/// </summary>
public sealed class RunOrchestrator
{
    private readonly IGamePort _gamePort;
    private readonly ISnapshotService _snapshotService;
    private readonly INotificationService _notificationService;
    private readonly GameBuild _targetedGameBuild;
    private readonly ILogger<RunOrchestrator> _logger;
    private readonly IErrorLog? _errorLog;

    /// <param name="errorLog">Where each Run's errors are collected; none when null.</param>
    public RunOrchestrator(
        IGamePort gamePort,
        ISnapshotService snapshotService,
        INotificationService notificationService,
        GameBuild targetedGameBuild,
        ILogger<RunOrchestrator> logger,
        IErrorLog? errorLog = null)
    {
        _gamePort = gamePort;
        _snapshotService = snapshotService;
        _notificationService = notificationService;
        _targetedGameBuild = targetedGameBuild;
        _logger = logger;
        _errorLog = errorLog;
    }

    /// <summary>How long the Run waits for its Instance to be ready before each Chore; see <see cref="ReadinessPolicy"/>.</summary>
    public ReadinessPolicy Readiness { get; set; } = ReadinessPolicy.Default;

    /// <summary>When a Chore that has more to do later (see <see cref="ChoreExecutionResult.ComeBackIn"/>) is run again.</summary>
    public ComeBackPolicy ComeBack { get; set; } = ComeBackPolicy.Default;

    /// <summary>
    /// Executes a complete Run for the given account. Cancelling <paramref name="cancellationToken"/> stops the Run:
    /// the Chore running then is asked to stop and is not recorded, no further Chore starts, and the Run comes back
    /// <see cref="RunStatus.Stopped"/> with the results of the Chores that finished.
    /// <paramref name="progress"/>, when given, hears of each Chore as it starts.
    /// Every error the Run meets (failed Chores, problems inside Chores that succeeded, or an unexpected error that
    /// breaks the Run off) is collected in the error log.
    /// </summary>
    public async Task<Run> ExecuteRunAsync(
        Account account,
        string logDirectory,
        CancellationToken cancellationToken = default,
        IProgress<RunProgress>? progress = null)
    {
        var runId = Guid.NewGuid().ToString("N")[..12];
        Run run;
        try
        {
            run = await RunAsync(runId, account, logDirectory, cancellationToken, progress);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            await CollectAsync(new[] { CollectedError.RunError(runId, account, ex) });
            throw;
        }

        await CollectAsync(CollectedError.Of(run));
        return run;
    }

    private async Task CollectAsync(IReadOnlyList<CollectedError> errors)
    {
        if (_errorLog == null)
        {
            return;
        }

        try
        {
            await _errorLog.CollectAsync(errors);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Could not collect the Run's errors: {Error}", ex.Message);
        }
    }

    private async Task<Run> RunAsync(
        string runId,
        Account account,
        string logDirectory,
        CancellationToken cancellationToken,
        IProgress<RunProgress>? progress)
    {
        var startedAt = DateTimeOffset.UtcNow;
        
        _logger.LogInformation("Starting run {RunId} for account {AccountId}", runId, account.Id);

        var results = new List<ChoreResult>();
        string? stoppedDuring = null;

        // Get actual game build
        GameBuild actualGameBuild;
        try
        {
            actualGameBuild = await _gamePort.GetGameBuildAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return await StoppedAsync(runId, account, GameBuild.Unknown, results, startedAt, logDirectory, null, null);
        }

        // What the Account has before the first Chore, to tell what the Run spent and gained
        var resourcesBefore = await ReadResourcesAsync(cancellationToken);

        // An Unknown target means no build is pinned, so nothing can be a mismatch
        var isBuildMismatch = _targetedGameBuild != GameBuild.Unknown && !_targetedGameBuild.Matches(actualGameBuild);
        
        if (isBuildMismatch)
        {
            _logger.LogWarning(
                "Game build mismatch: targeted {Targeted}, actual {Actual}",
                _targetedGameBuild.Version,
                actualGameBuild.Version);
        }

        // Always in Run order: the order is fixed by Raider, not by how the Routine was saved
        var runOrder = account.Routine.RunOrder().ToList();
        var number = 0;
        var pending = new Queue<Chore>(runOrder);
        // Chores to run again once their time comes; the Run does the others meanwhile
        var later = new List<ComeBackVisit>();
        var total = runOrder.Count;
        while (pending.Count > 0 || later.Count > 0)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return await StoppedAsync(runId, account, actualGameBuild, results, startedAt, logDirectory, null, resourcesBefore);
            }

            // A Chore whose time has come goes before the next one in Run order; with only those left, wait for one
            var visit = later.Where(v => v.Due <= DateTimeOffset.UtcNow).MinBy(v => v.Due);
            if (visit == null && pending.Count == 0)
            {
                var next = later.MinBy(v => v.Due)!;
                _logger.LogInformation("Waiting {Wait} to run {ChoreId} again", next.Due - DateTimeOffset.UtcNow, next.Chore.Id);
                progress?.Report(new RunProgress(next.Chore, number, total, next.Due));
                try
                {
                    await Task.Delay(Max(next.Due - DateTimeOffset.UtcNow, TimeSpan.Zero), cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return await StoppedAsync(runId, account, actualGameBuild, results, startedAt, logDirectory, null, resourcesBefore);
                }

                continue;
            }

            Chore chore;
            int pass;
            if (visit != null)
            {
                later.Remove(visit);
                (chore, pass) = (visit.Chore, visit.Pass);
            }
            else
            {
                (chore, pass) = (pending.Dequeue(), 1);
            }

            // An Instance that closed, froze or cannot act fails every Chore left the same way: the Run breaks off
            // once, with the reason, instead of failing each of them
            string? notReady;
            try
            {
                notReady = await WaitUntilReadyAsync(chore, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return await StoppedAsync(runId, account, actualGameBuild, results, startedAt, logDirectory, null, resourcesBefore);
            }

            if (notReady != null)
            {
                return await AbortedAsync(runId, account, actualGameBuild, results, startedAt, logDirectory,
                    $"{notReady}; {pending.Count + (pass == 1 ? 1 : 0)} Chore(s) not run, from {chore.Name} on", resourcesBefore);
            }

            progress?.Report(new RunProgress(chore, ++number, total));

            var choreStartedAt = DateTimeOffset.UtcNow;
            _logger.LogInformation("Executing chore {ChoreId} ({ChoreName})", chore.Id, chore.Name);

            // A Chore that fails, however it fails, never stops the Run: the next Chore runs regardless
            ChoreExecutionResult executionResult;
            try
            {
                executionResult = await _gamePort.ExecuteChoreAsync(chore, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Stopped while this Chore ran: it is not recorded, as it neither finished nor failed
                return await StoppedAsync(runId, account, actualGameBuild, results, startedAt, logDirectory, chore.Name, resourcesBefore);
            }
            catch (Exception ex)
            {
                executionResult = new ChoreExecutionResult(false, $"Unexpected error: {ex.Message}");
            }
            var choreCompletedAt = DateTimeOffset.UtcNow;

            ChoreResult choreResult;

            // A later pass is its own line in the Run's results
            var recorded = pass == 1 ? chore : chore with { Name = $"{chore.Name} (pass {pass})" };
            if (executionResult.Success)
            {
                choreResult = ChoreResult.Success(recorded, choreStartedAt, choreCompletedAt, executionResult.GemsCollected, executionResult.Data);
                _logger.LogInformation("Chore {ChoreId} succeeded with {GemsCollected} gems collected", chore.Id, executionResult.GemsCollected);

                if (ComeBack.Schedules(executionResult.ComeBackIn, pass) is { } wait)
                {
                    later.Add(new ComeBackVisit(chore, choreCompletedAt + wait, pass + 1));
                    total++;
                    _logger.LogInformation("Chore {ChoreId} has more to do in {Wait}; it runs again then", chore.Id, wait);
                }
            }
            else
            {
                // Determine outcome based on build mismatch
                ChoreOutcome outcome = isBuildMismatch 
                    ? ChoreOutcome.BrokenByGameUpdate 
                    : ChoreOutcome.Failed;


                // Create chore result with correct outcome for snapshot
                var choreResultForSnapshot = new ChoreResult(
                    recorded,
                    outcome,
                    executionResult.ErrorMessage,
                    null,
                    null,
                    choreStartedAt,
                    choreCompletedAt,
                    0);

                // Save failure snapshot; a snapshot that cannot be taken is logged, and the Run goes on. An Instance that
                // no longer answers has nothing to show, and the next Chore's readiness check breaks the Run off
                string? snapshotPath = null;
                try
                {
                    if (await _gamePort.GetInstanceStatusAsync(cancellationToken) == null)
                    {
                        throw new InvalidOperationException("the Instance is not answering");
                    }

                    var gameStateJson = await _gamePort.GetGameStateJsonAsync(cancellationToken);
                    var pluginLogExcerpt = await _gamePort.GetPluginLogExcerptAsync(50, cancellationToken);
                    snapshotPath = await _snapshotService.SaveFailureSnapshotAsync(
                        logDirectory,
                        choreResultForSnapshot,
                        gameStateJson,
                        pluginLogExcerpt,
                        cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    // Stopped while the snapshot was taken: the failure is kept, without a snapshot
                    stoppedDuring = recorded.Name;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning("Could not save a failure snapshot for chore {ChoreId}: {Error}", chore.Id, ex.Message);
                }

                choreResult = choreResultForSnapshot with { SnapshotPath = snapshotPath };

                _logger.LogError(
                    "Chore {ChoreId} failed with outcome {Outcome}: {Error}",
                    chore.Id,
                    outcome,
                    executionResult.ErrorMessage);
            }

            results.Add(choreResult);
            if (stoppedDuring != null)
            {
                return await StoppedAsync(runId, account, actualGameBuild, results, startedAt, logDirectory, stoppedDuring, resourcesBefore);
            }
        }

        var resourceChanges = ResourceChanges.Between(resourcesBefore, await ReadResourcesAsync(cancellationToken));
        var completedAt = DateTimeOffset.UtcNow;
        var run = new Run(
            runId,
            account,
            _targetedGameBuild,
            actualGameBuild,
            results,
            startedAt,
            completedAt,
            logDirectory,
            ResourceChanges: resourceChanges);

        _logger.LogInformation(
            "Run {RunId} completed: {SuccessCount} succeeded, {FailureCount} failed, {BrokenCount} broken by game update",
            runId,
            run.SuccessCount,
            run.FailureCount - run.BrokenByGameUpdateCount,
            run.BrokenByGameUpdateCount);

        // Show notification only if there were failures
        if (run.HasFailures)
        {
            try
            {
                await _notificationService.ShowRunCompletionNotificationAsync(run, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning("Could not show the Run notification: {Error}", ex.Message);
            }
        }

        return run;
    }

    /// <summary>
    /// Waits until the Instance can take <paramref name="chore"/>: its plugin answers and can act, its game runs frames,
    /// a player is logged in, and no battle holds it. Returns why the Run cannot go on, or null to go ahead.
    /// A battle that does not end within <see cref="ReadinessPolicy.BattleWait"/> is left to the Chore, which says
    /// what to do about it.
    /// </summary>
    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

    private async Task<string?> WaitUntilReadyAsync(Chore chore, CancellationToken cancellationToken)
    {
        var policy = Readiness;
        var started = DateTimeOffset.UtcNow;
        var unanswered = 0;
        string? waitingFor = null;

        while (true)
        {
            var status = await _gamePort.GetInstanceStatusAsync(cancellationToken);
            var waited = DateTimeOffset.UtcNow - started;
            string? reason;
            TimeSpan limit;

            if (status == null)
            {
                if (++unanswered >= policy.UnansweredChecks)
                {
                    return "Raid stopped answering (the game closed or crashed)";
                }

                reason = "Raid to answer";
                limit = TimeSpan.MaxValue;
            }
            else if (status.CannotActReason != null)
            {
                return $"The plugin cannot act in the game: {status.CannotActReason}";
            }
            else if (status.SinceLastFrame is { } sinceFrame && sinceFrame > policy.FrozenAfter)
            {
                reason = "the game to run again (it is frozen or loading)";
                limit = policy.FrozenWait;
                if (waited >= limit)
                {
                    return $"Raid's game froze (no frame for {sinceFrame.TotalSeconds:0} s)";
                }
            }
            else if (!status.IsInGame)
            {
                reason = "a player to log in";
                limit = policy.LoginWait;
                if (waited >= limit)
                {
                    return "No player is logged in to the game";
                }
            }
            else if (status.InBattle == true)
            {
                reason = "the battle to end";
                limit = policy.BattleWait;
                if (waited >= limit)
                {
                    _logger.LogWarning("A battle still holds the game after {Waited}; {ChoreId} starts anyway", waited, chore.Id);
                    return null;
                }
            }
            else
            {
                if (waitingFor != null)
                {
                    _logger.LogInformation("Instance ready for {ChoreId} after waiting {Waited}", chore.Id, waited);
                }

                return null;
            }

            if (status != null)
            {
                unanswered = 0;
            }

            if (reason != waitingFor)
            {
                _logger.LogInformation("Before {ChoreId}: waiting for {Reason}", chore.Id, reason);
                waitingFor = reason;
            }

            await Task.Delay(policy.PollInterval, cancellationToken);
        }
    }

    /// <summary>
    /// A Run broken off because its Instance could not go on (see <see cref="RunStatus.Aborted"/>). The failure
    /// notification is shown, as the Account's Routine did not get done.
    /// </summary>
    private async Task<Run> AbortedAsync(
        string runId, Account account, GameBuild actualGameBuild, List<ChoreResult> results, DateTimeOffset startedAt,
        string logDirectory, string message, IReadOnlyDictionary<string, double>? resourcesBefore)
    {
        IReadOnlyDictionary<string, double>? resourceChanges = null;
        if (resourcesBefore != null)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            resourceChanges = ResourceChanges.Between(resourcesBefore, await ReadResourcesAsync(timeout.Token));
        }

        _logger.LogWarning("Run {RunId} broke off: {Message}; {Count} Chore(s) finished", runId, message, results.Count);
        var run = new Run(
            runId,
            account,
            _targetedGameBuild,
            actualGameBuild,
            results,
            startedAt,
            DateTimeOffset.UtcNow,
            logDirectory,
            RunStatus.Aborted,
            message,
            resourceChanges);

        try
        {
            await _notificationService.ShowRunCompletionNotificationAsync(run, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Could not show the Run notification: {Error}", ex.Message);
        }

        return run;
    }

    /// <summary>
    /// A Run stopped on request, with the results so far. No failure notification is shown: stopping is not an error,
    /// and the person who stopped it is looking at Raider.
    /// </summary>
    private async Task<Run> StoppedAsync(
        string runId, Account account, GameBuild actualGameBuild, List<ChoreResult> results, DateTimeOffset startedAt,
        string logDirectory, string? choreName, IReadOnlyDictionary<string, double>? resourcesBefore)
    {
        // The Run's token is cancelled by now; what was spent until the stop is still worth knowing
        IReadOnlyDictionary<string, double>? resourceChanges = null;
        if (resourcesBefore != null)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            resourceChanges = ResourceChanges.Between(resourcesBefore, await ReadResourcesAsync(timeout.Token));
        }

        var message = choreName != null ? $"Stopped during {choreName}" : "Stopped before the next Chore";
        _logger.LogInformation("Run {RunId} stopped: {Message}; {Count} Chore(s) finished", runId, message, results.Count);
        return new Run(
            runId,
            account,
            _targetedGameBuild,
            actualGameBuild,
            results,
            startedAt,
            DateTimeOffset.UtcNow,
            logDirectory,
            RunStatus.Stopped,
            message,
            resourceChanges);
    }

    /// <summary>
    /// The Account's resources as the plugin reports them now, or null when they can't be read: a Run never fails for
    /// want of them.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, double>?> ReadResourcesAsync(CancellationToken cancellationToken)
    {
        try
        {
            return ResourceChanges.Read(await _gamePort.GetGameStateJsonAsync(cancellationToken));
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Could not read the resources: {Error}", ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Runs several Accounts one at a time, in the given order.
    /// Each Account's logs and snapshots go to its own subfolder of <paramref name="logDirectory"/>.
    /// </summary>
    public async Task<IReadOnlyList<Run>> ExecuteRunsAsync(
        IEnumerable<Account> accounts,
        string logDirectory,
        CancellationToken cancellationToken = default)
    {
        var runs = new List<Run>();

        foreach (var account in accounts)
        {
            var accountLogDirectory = Path.Combine(logDirectory, account.Id);
            var run = await ExecuteRunAsync(account, accountLogDirectory, cancellationToken);
            runs.Add(run);
            if (run.Status == RunStatus.Stopped)
            {
                // Stopping stops every Account still to go, too
                break;
            }
        }

        return runs;
    }
}

/// <summary>
/// When a Chore that says it has more to do later is run again within the same Run. Until then the Run goes on with its
/// other Chores; once only such Chores are left, it waits for them.
/// </summary>
/// <param name="MaxWait">The longest wait a Run takes on; a Chore with more to do later than this waits for the next Run.</param>
/// <param name="MaxPasses">The most times one Chore runs in one Run.</param>
public sealed record ComeBackPolicy(TimeSpan MaxWait, int MaxPasses)
{
    public static readonly ComeBackPolicy Default = new(MaxWait: TimeSpan.FromMinutes(20), MaxPasses: 3);

    /// <summary>
    /// How long until pass <paramref name="pass"/>'s Chore runs again, for a result saying
    /// <paramref name="comeBackIn"/>; null when it doesn't run again in this Run.
    /// </summary>
    public TimeSpan? Schedules(TimeSpan? comeBackIn, int pass) =>
        comeBackIn is { } wait && wait <= MaxWait && pass < MaxPasses
            ? Max(wait, TimeSpan.Zero)
            : null;

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;
}

/// <summary>A Chore to run again at <paramref name="Due"/>, as its pass number <paramref name="Pass"/>.</summary>
internal sealed record ComeBackVisit(Chore Chore, DateTimeOffset Due, int Pass);

/// <summary>
/// How long a Run waits, before each Chore, for its Instance to be ready, and when it gives up and breaks off.
/// </summary>
/// <param name="PollInterval">How often the Instance is asked while the Run waits.</param>
/// <param name="UnansweredChecks">Health checks in a row that get no answer before the Instance counts as gone.</param>
/// <param name="FrozenAfter">No frame for this long means the game is frozen (or loading).</param>
/// <param name="FrozenWait">How long a frozen game is waited for before the Run breaks off.</param>
/// <param name="LoginWait">How long the Run waits for a player to log in (the game restarting) before it breaks off.</param>
/// <param name="BattleWait">How long a battle is waited out before the Chore is started anyway.</param>
public sealed record ReadinessPolicy(
    TimeSpan PollInterval,
    int UnansweredChecks,
    TimeSpan FrozenAfter,
    TimeSpan FrozenWait,
    TimeSpan LoginWait,
    TimeSpan BattleWait)
{
    public static readonly ReadinessPolicy Default = new(
        PollInterval: TimeSpan.FromSeconds(3),
        UnansweredChecks: 3,
        FrozenAfter: TimeSpan.FromSeconds(5),
        FrozenWait: TimeSpan.FromSeconds(90),
        LoginWait: TimeSpan.FromMinutes(2),
        BattleWait: TimeSpan.FromMinutes(5));
}
