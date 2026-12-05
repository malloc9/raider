namespace Raider.Plugin.Chores;

/// <summary>
/// Long-running Chores (such as Play Classic Arena) run as a job. The request that starts one answers at once with
/// <c>{outcome: "Running", jobId}</c>, and Raider then polls <c>GET /raider/chore-job?id=</c> until it is done
/// (PluginGamePort). One job runs at a time; <c>POST /raider/chore-job/cancel?id=</c> asks it to stop at its next step.
/// </summary>
internal static class ChoreJobs
{
    private static readonly object Lock = new();
    private static Job? _current;

    /// <summary>
    /// Starts <paramref name="work"/> as the job, unless one is still running. <paramref name="work"/> gets a callback
    /// for progress items and a token that is cancelled on request or after <paramref name="timeLimit"/>.
    /// </summary>
    public static ChoreHandlerResult Start(
        string choreName,
        TimeSpan timeLimit,
        Func<Action<object>, CancellationToken, Task<ChoreHandlerResult>> work)
    {
        lock (Lock)
        {
            if (_current is { IsDone: false } running)
            {
                return new ChoreHandlerResult(false, $"{running.ChoreName} is still running in this Instance");
            }

            var job = new Job(choreName, timeLimit);
            _current = job;
            job.Run(work);
            return new ChoreHandlerResult(true, null, new { outcome = "Running", jobId = job.Id, gemsCollected = 0 });
        }
    }

    /// <summary>The job's state for the status endpoint, or null when no job has that id.</summary>
    public static object? Status(string? id)
    {
        var job = Find(id);
        if (job == null)
        {
            return null;
        }

        var progress = job.ProgressSnapshot();
        return job.Result is { } result
            ? new { state = "done", progress, result = (object?)new { success = result.Success, errorMessage = result.ErrorMessage, data = result.Data } }
            : new { state = "running", progress, result = (object?)null };
    }

    /// <summary>Asks the job to stop; false when no job has that id.</summary>
    public static bool Cancel(string? id)
    {
        var job = Find(id);
        job?.Cancellation.Cancel();
        return job != null;
    }

    private static Job? Find(string? id)
    {
        lock (Lock)
        {
            return _current != null && _current.Id == id ? _current : null;
        }
    }

    private sealed class Job
    {
        private readonly List<object> _progress = new();

        public Job(string choreName, TimeSpan timeLimit)
        {
            ChoreName = choreName;
            Cancellation = new CancellationTokenSource(timeLimit);
        }

        public string Id { get; } = Guid.NewGuid().ToString("N")[..12];
        public string ChoreName { get; }
        public CancellationTokenSource Cancellation { get; }
        public ChoreHandlerResult? Result { get; private set; }
        public bool IsDone => Result != null;

        public void Run(Func<Action<object>, CancellationToken, Task<ChoreHandlerResult>> work)
        {
            Task.Run(async () =>
            {
                ChoreHandlerResult result;
                try
                {
                    result = await work(Report, Cancellation.Token);
                }
                catch (OperationCanceledException)
                {
                    RaiderPlugin.Log.LogInfo($"{ChoreName} was stopped (time limit, or Raider asked)");
                    result = new ChoreHandlerResult(false, $"{ChoreName} was stopped (time limit, or Raider asked)",
                        new { progress = ProgressSnapshot() });
                }
                catch (Exception ex)
                {
                    RaiderPlugin.Log.LogError($"{ChoreName} failed: {ex}");
                    result = new ChoreHandlerResult(false, $"{ChoreName} failed: {ex.GetBaseException().Message}",
                        new { progress = ProgressSnapshot() });
                }

                Result = result;
            });
        }

        public List<object> ProgressSnapshot()
        {
            lock (_progress)
            {
                return _progress.ToList();
            }
        }

        private void Report(object item)
        {
            lock (_progress)
            {
                _progress.Add(item);
            }
        }
    }
}
