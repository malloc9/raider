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
        foreach (var chore in runOrder)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return await StoppedAsync(runId, account, actualGameBuild, results, startedAt, logDirectory, null, resourcesBefore);
            }

            progress?.Report(new RunProgress(chore, ++number, runOrder.Count));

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

            if (executionResult.Success)
            {
                choreResult = ChoreResult.Success(chore, choreStartedAt, choreCompletedAt, executionResult.GemsCollected, executionResult.Data);
                _logger.LogInformation("Chore {ChoreId} succeeded with {GemsCollected} gems collected", chore.Id, executionResult.GemsCollected);
            }
            else
            {
                // Determine outcome based on build mismatch
                ChoreOutcome outcome = isBuildMismatch 
                    ? ChoreOutcome.BrokenByGameUpdate 
                    : ChoreOutcome.Failed;


                // Create chore result with correct outcome for snapshot
                var choreResultForSnapshot = new ChoreResult(
                    chore,
                    outcome,
                    executionResult.ErrorMessage,
                    null,
                    null,
                    choreStartedAt,
                    choreCompletedAt,
                    0);

                // Save failure snapshot; a snapshot that cannot be taken is logged, and the Run goes on
                string? snapshotPath = null;
                try
                {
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
                    stoppedDuring = chore.Name;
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
