namespace Raider.Core.Ports;

using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using Raider.Core.Models;

/// <summary>
/// Game port implementation that communicates with the in-process plugin via HTTP, through a <see cref="PluginConnection"/>.
/// </summary>
public sealed class PluginGamePort : IGamePort
{
    private readonly HttpClient _httpClient;
    private readonly JsonSerializerOptions _jsonOptions;

    public PluginGamePort(PluginConnection connection, HttpMessageHandler? innerHandler = null)
        : this(connection.CreateHandler(innerHandler))
    {
    }

    private PluginGamePort(HttpMessageHandler routedHandler)
    {
        _httpClient = new HttpClient(routedHandler)
        {
            BaseAddress = PluginConnection.PlaceholderBaseUrl,
            Timeout = TimeSpan.FromSeconds(60)
        };
        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };
    }

    /// <summary>How often a long-running Chore's job is asked how it is going.</summary>
    public TimeSpan JobPollInterval { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// The longest Raider waits for one long-running Chore (such as Play Classic Arena). Each Chore's own limit in the
    /// plugin is shorter (up to 110 minutes for the Chores that spend keys), so this only catches a job that hangs.
    /// </summary>
    public TimeSpan JobTimeLimit { get; set; } = TimeSpan.FromMinutes(120);

    /// <summary>A game port that only ever talks to the Instance running as process <paramref name="pid"/>.</summary>
    public static PluginGamePort ForInstance(PluginConnection connection, int pid, HttpMessageHandler? innerHandler = null) =>
        new(connection.CreateHandlerFor(pid, innerHandler));

    /// <inheritdoc />
    public async Task<GameBuild> GetGameBuildAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await _httpClient.GetAsync("game-build", cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                var result = await response.Content.ReadFromJsonAsync<GameBuildResponse>(_jsonOptions, cancellationToken);
                if (result != null && !string.IsNullOrEmpty(result.Version))
                {
                    return new GameBuild(result.Version, DateTimeOffset.UtcNow);
                }
            }
        }
        catch (Exception)
        {
            // Log error but don't throw - return unknown
        }
        
        return GameBuild.Unknown;
    }

    /// <inheritdoc />
    public async Task<ChoreExecutionResult> ExecuteChoreAsync(Chore chore, CancellationToken cancellationToken = default)
    {
        var request = new PluginChoreRequest
        {
            ChoreType = chore.Type.ToString(),
            Parameters = new Dictionary<string, object>()
        };

        try
        {
            var response = await _httpClient.PostAsJsonAsync("execute-chore", request, _jsonOptions, cancellationToken);
            
            if (!response.IsSuccessStatusCode)
            {
                var errorContent = await response.Content.ReadAsStringAsync(cancellationToken);
                return new ChoreExecutionResult(false, $"Plugin returned {response.StatusCode}: {errorContent}");
            }

            var result = await response.Content.ReadFromJsonAsync<PluginChoreResponse>(_jsonOptions, cancellationToken);
            
            if (result == null)
            {
                return new ChoreExecutionResult(false, "Plugin returned null response");
            }

            // A long-running Chore answers at once with a job to wait for
            if (result.Success && result.Data is JsonElement started
                && started.ValueKind == JsonValueKind.Object
                && started.TryGetProperty("outcome", out var outcome) && outcome.GetString() == "Running"
                && started.TryGetProperty("jobId", out var jobIdElement) && jobIdElement.GetString() is { } jobId)
            {
                result = await WaitForJobAsync(jobId, cancellationToken);
                if (result == null)
                {
                    return new ChoreExecutionResult(false, $"The Chore did not finish within {JobTimeLimit.TotalMinutes:0} minutes and was stopped");
                }
            }

            // Extract gems collected from Data if present
            int gemsCollected = 0;
            TimeSpan? comeBackIn = null;
            if (result.Data is JsonElement { ValueKind: JsonValueKind.Object } jsonElement)
            {
                if (jsonElement.TryGetProperty("gemsCollected", out var gemsProp) && gemsProp.ValueKind == JsonValueKind.Number)
                {
                    gemsCollected = gemsProp.GetInt32();
                }

                if (jsonElement.TryGetProperty("comeBackInSeconds", out var comeBack)
                    && comeBack.ValueKind == JsonValueKind.Number && comeBack.TryGetDouble(out var seconds) && seconds >= 0)
                {
                    comeBackIn = TimeSpan.FromSeconds(seconds);
                }
            }

            return new ChoreExecutionResult(result.Success, result.ErrorMessage, gemsCollected, result.Data, comeBackIn);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (HttpRequestException ex)
        {
            return new ChoreExecutionResult(false, $"Failed to communicate with plugin: {ex.Message}");
        }
        catch (TaskCanceledException ex) when (ex.InnerException is TimeoutException)
        {
            return new ChoreExecutionResult(false, "Plugin request timed out");
        }
        catch (Exception ex)
        {
            return new ChoreExecutionResult(false, $"Unexpected error: {ex.Message}");
        }
    }

    /// <summary>
    /// Polls a long-running Chore's job until it is done; null when it does not finish within
    /// <see cref="JobTimeLimit"/>. On giving up or on cancellation, the plugin is asked to stop the job.
    /// </summary>
    private async Task<PluginChoreResponse?> WaitForJobAsync(string jobId, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + JobTimeLimit;
        try
        {
            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(JobPollInterval, cancellationToken);
                var status = await _httpClient.GetFromJsonAsync<PluginJobStatus>(
                    $"chore-job?id={Uri.EscapeDataString(jobId)}", _jsonOptions, cancellationToken);
                if (status?.State == "done")
                {
                    return status.Result ?? new PluginChoreResponse { Success = false, ErrorMessage = "The Chore's job ended without a result" };
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await StopJobAsync(jobId);
            throw;
        }

        await StopJobAsync(jobId);
        return null;
    }

    /// <summary>Asks the plugin to stop a job, best effort: the Chore stops at its next step.</summary>
    private async Task StopJobAsync(string jobId)
    {
        try
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await _httpClient.PostAsync($"chore-job/cancel?id={Uri.EscapeDataString(jobId)}", null, stop.Token);
        }
        catch
        {
            // The job also stops on its own at the plugin's limits
        }
    }

    /// <inheritdoc />
    public async Task<string> GetGameStateJsonAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await _httpClient.GetAsync("game-state", cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await response.Content.ReadAsStringAsync(cancellationToken);
            }
        }
        catch
        {
            // Ignore errors
        }
        return "{}";
    }

    /// <inheritdoc />
    public async Task<string> GetPluginLogExcerptAsync(int maxLines, CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await _httpClient.GetAsync($"plugin-log?maxLines={maxLines}", cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                var result = await response.Content.ReadFromJsonAsync<PluginLogResponse>(_jsonOptions, cancellationToken);
                return result?.Log ?? "";
            }
        }
        catch
        {
            // Ignore errors
        }
        return "";
    }

    /// <summary>The longest the health check may take; the plugin answers it without waiting on a frozen game.</summary>
    public TimeSpan StatusTimeout { get; set; } = TimeSpan.FromSeconds(8);

    /// <inheritdoc />
    public async Task<InstanceStatus?> GetInstanceStatusAsync(CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(StatusTimeout);
        try
        {
            var response = await _httpClient.GetAsync("health?battle=1", timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var health = await response.Content.ReadFromJsonAsync<HealthStatusResponse>(_jsonOptions, timeout.Token);
            return health == null
                ? null
                : new InstanceStatus(
                    health.IsInGame,
                    health.CannotActReason,
                    health.SinceLastFrameMs is { } ms ? TimeSpan.FromMilliseconds(ms) : null,
                    health.InBattle);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Unreachable, timed out or garbled: the Instance is not answering
            return null;
        }
    }

    /// <summary>
    /// Checks if the plugin is reachable.
    /// </summary>
    public async Task<bool> IsPluginHealthyAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await _httpClient.GetAsync("health", cancellationToken);
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Gets the plugin version.
    /// </summary>
    public async Task<string> GetPluginVersionAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await _httpClient.GetAsync("plugin-version", cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                var result = await response.Content.ReadFromJsonAsync<PluginVersionResponse>(_jsonOptions, cancellationToken);
                return result?.Version ?? "unknown";
            }
        }
        catch
        {
            // Ignore errors
        }
        return "unknown";
    }

    /// <summary>
    /// Request sent to the plugin to execute a chore.
    /// </summary>
    private sealed class PluginChoreRequest
    {
        public string ChoreType { get; set; } = string.Empty;
        public Dictionary<string, object> Parameters { get; set; } = new();
    }

    /// <summary>
    /// Response received from the plugin after chore execution.
    /// </summary>
    private sealed class PluginChoreResponse
    {
        public bool Success { get; set; }
        public string? ErrorMessage { get; set; }
        public object? Data { get; set; }
    }

    /// <summary>A long-running Chore's job: "running" with progress so far, or "done" with the Chore's result.</summary>
    private sealed class PluginJobStatus
    {
        public string State { get; set; } = string.Empty;
        public PluginChoreResponse? Result { get; set; }
    }

    private sealed class HealthStatusResponse
    {
        public bool IsInGame { get; set; }
        public string? CannotActReason { get; set; }
        public long? SinceLastFrameMs { get; set; }
        public bool? InBattle { get; set; }
    }

    private sealed class GameBuildResponse
    {
        public string Version { get; set; } = string.Empty;
    }

    private sealed class PluginLogResponse
    {
        public string Log { get; set; } = string.Empty;
    }

    private sealed class PluginVersionResponse
    {
        public string Version { get; set; } = string.Empty;
    }
}