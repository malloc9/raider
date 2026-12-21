namespace Raider.Tests.Fakes;

using Raider.Core.Models;
using Raider.Core.Ports;

/// <summary>
/// Fake implementation of IGamePort for testing.
/// </summary>
public sealed class FakeGamePort : IGamePort
{
    private GameBuild _gameBuild = GameBuild.Unknown;
    private readonly Dictionary<Chore, ChoreExecutionResult> _choreResults = new();
    private string _gameStateJson = "{}";
    private string _pluginLogExcerpt = "";

    /// <summary>
    /// Sets the game build to return.
    /// </summary>
    public void SetGameBuild(GameBuild build) => _gameBuild = build;

    /// <summary>
    /// Sets the result for a specific chore.
    /// </summary>
    public void SetChoreResult(Chore chore, ChoreExecutionResult result) => _choreResults[chore] = result;

    private readonly Dictionary<Chore, Queue<ChoreExecutionResult>> _choreResultSequences = new();

    /// <summary>The results of <paramref name="chore"/>'s next runs, in turn; after them, its SetChoreResult one.</summary>
    public void SetChoreResultSequence(Chore chore, params ChoreExecutionResult[] results) =>
        _choreResultSequences[chore] = new Queue<ChoreExecutionResult>(results);

    private readonly Dictionary<Chore, Exception> _choreExceptions = new();

    /// <summary>Makes executing <paramref name="chore"/> throw, like a broken connection would.</summary>
    public void SetChoreException(Chore chore, Exception exception) => _choreExceptions[chore] = exception;

    private readonly Dictionary<Chore, CancellationTokenSource> _choreStops = new();

    /// <summary>
    /// Stops the Run while <paramref name="chore"/> executes: cancels <paramref name="run"/> (the Run's token source)
    /// and throws, as the real port does when its token is cancelled during a Chore.
    /// </summary>
    public void StopRunDuring(Chore chore, CancellationTokenSource run) => _choreStops[chore] = run;

    /// <summary>
    /// Sets the game state JSON to return.
    /// </summary>
    public void SetGameStateJson(string json) => _gameStateJson = json;

    private readonly Queue<string> _gameStateSequence = new();

    /// <summary>
    /// Game states to return one per call, in order, before falling back to <see cref="SetGameStateJson"/>'s: the
    /// Account's resources at a Run's start, then at its end.
    /// </summary>
    public void SetGameStateSequence(params string[] json)
    {
        foreach (var state in json)
            _gameStateSequence.Enqueue(state);
    }

    /// <summary>
    /// Sets the plugin log excerpt to return.
    /// </summary>
    public void SetPluginLogExcerpt(string excerpt) => _pluginLogExcerpt = excerpt;

    public Task<GameBuild> GetGameBuildAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(_gameBuild);

    /// <summary>
    /// Chore ids executed, in order.
    /// </summary>
    public List<string> CallLog { get; } = new();

    public Task<ChoreExecutionResult> ExecuteChoreAsync(Chore chore, CancellationToken cancellationToken = default)
    {
        CallLog.Add(chore.Id);

        if (_choreStops.TryGetValue(chore, out var stop))
        {
            stop.Cancel();
            throw new OperationCanceledException(stop.Token);
        }

        if (_choreExceptions.TryGetValue(chore, out var exception))
        {
            throw exception;
        }

        if (_choreResultSequences.TryGetValue(chore, out var sequence) && sequence.TryDequeue(out var next))
        {
            return Task.FromResult(next);
        }

        if (_choreResults.TryGetValue(chore, out var result))
        {
            return Task.FromResult(result);
        }
        
        // Default to success if not configured
        return Task.FromResult(new ChoreExecutionResult(true, null, 0, null));
    }

    public Task<string> GetGameStateJsonAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(_gameStateSequence.TryDequeue(out var state) ? state : _gameStateJson);

    public Task<string> GetPluginLogExcerptAsync(int maxLines, CancellationToken cancellationToken = default)
        => Task.FromResult(_pluginLogExcerpt);

    private InstanceStatus? _status = new(IsInGame: true);
    private readonly Queue<InstanceStatus?> _statusSequence = new();

    /// <summary>The Instance status to answer with from now on; null for an Instance that does not answer.</summary>
    public void SetInstanceStatus(InstanceStatus? status) => _status = status;

    /// <summary>Statuses to answer with one per call, in order, before falling back to <see cref="SetInstanceStatus"/>'s.</summary>
    public void SetInstanceStatusSequence(params InstanceStatus?[] statuses)
    {
        foreach (var status in statuses)
            _statusSequence.Enqueue(status);
    }

    /// <summary>How many times the Instance's status was asked for.</summary>
    public int StatusChecks { get; private set; }

    public Task<InstanceStatus?> GetInstanceStatusAsync(CancellationToken cancellationToken = default)
    {
        StatusChecks++;
        return Task.FromResult(_statusSequence.TryDequeue(out var status) ? status : _status);
    }
}