namespace Raider.Plugin.Ipc;

using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using BepInEx.Logging;
using Raider.Plugin.Game;

/// <summary>
/// The plugin's one HTTP server, on a free localhost port, with token authentication on every request.
/// Serves /raider/health itself and hands every other path to the <see cref="ChoreExecutor"/>.
/// Several Raid processes can run the plugin from one install; each gets its own port.
/// </summary>
public sealed class PluginServer
{
    private const int MaxBindAttempts = 10;

    private static readonly string PluginBuild = typeof(PluginServer).Assembly.ManifestModule.ModuleVersionId.ToString();

    private readonly string _token;
    private readonly ManualLogSource _log;
    private readonly Func<HttpListenerContext, Task> _handleOtherRequest;
    private readonly Thread _listenerThread;
    private readonly CancellationTokenSource _cancellationTokenSource = new();
    private HttpListener _listener = new();
    private volatile bool _isRunning;

    public PluginServer(string token, ManualLogSource log, Func<HttpListenerContext, Task> handleOtherRequest)
    {
        _token = token;
        _log = log;
        _handleOtherRequest = handleOtherRequest;

        _listenerThread = new Thread(ListenLoop)
        {
            IsBackground = true,
            Name = "Raider-PluginServer"
        };
    }

    /// <summary>The port the server listens on, or 0 when it is not running.</summary>
    public int Port { get; private set; }

    public void Start()
    {
        if (_isRunning) return;

        for (var attempt = 1; attempt <= MaxBindAttempts && !_isRunning; attempt++)
        {
            var port = FindFreePort();
            var listener = new HttpListener();
            // "localhost" (not 127.0.0.1) needs no URL reservation, so a non-elevated game can bind it
            listener.Prefixes.Add($"http://localhost:{port}/raider/");

            try
            {
                listener.Start();
                _listener = listener;
                Port = port;
                _isRunning = true;
            }
            catch (HttpListenerException ex)
            {
                // Another process took the port between probing and binding; try another one
                _log.LogWarning($"Could not bind port {port} (attempt {attempt}): {ex.Message}");
                listener.Close();
            }
        }

        if (!_isRunning)
        {
            _log.LogError($"Failed to start plugin server after {MaxBindAttempts} attempts");
            return;
        }

        _listenerThread.Start();
        _log.LogInfo($"Plugin server started on http://localhost:{Port}/raider/");
    }

    private static int FindFreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        try
        {
            return ((IPEndPoint)probe.LocalEndpoint).Port;
        }
        finally
        {
            probe.Stop();
        }
    }

    public void Stop()
    {
        if (!_isRunning) return;

        _isRunning = false;
        _cancellationTokenSource.Cancel();
        _listener.Stop();
        _listener.Close();
        _listenerThread.Join(TimeSpan.FromSeconds(2));
        Port = 0;
        _log.LogInfo("Plugin server stopped");
    }

    private void ListenLoop()
    {
        while (_isRunning && _listener.IsListening)
        {
            try
            {
                var context = _listener.GetContext();
                _ = Task.Run(() => HandleRequestAsync(context));
            }
            catch (HttpListenerException) when (!_isRunning)
            {
                break;
            }
            catch (Exception ex)
            {
                _log.LogError($"Error in plugin server listen loop: {ex.Message}");
            }
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext context)
    {
        var request = context.Request;
        var response = context.Response;

        try
        {
            // Require token authentication for all endpoints
            if (!ValidateToken(request))
            {
                await WriteResponseAsync(response, 401, new { error = "Invalid or missing token" });
                return;
            }

            if (request.HttpMethod == "GET" && request.Url?.AbsolutePath == "/raider/health")
            {
                await HandleHealthAsync(response, request.QueryString["battle"] == "1");
            }
            else
            {
                await _handleOtherRequest(context);
            }
        }
        catch (Exception ex)
        {
            _log.LogError($"Error handling request: {ex.Message}");
            await WriteResponseAsync(response, 500, new { error = ex.Message });
        }
    }

    private bool ValidateToken(HttpListenerRequest request)
    {
        // Allow empty token only if no token is configured (for testing)
        if (string.IsNullOrEmpty(_token))
        {
            return true;
        }

        var providedToken = request.Headers["X-Raider-Token"];
        return !string.IsNullOrEmpty(providedToken) && providedToken == _token;
    }

    private async Task HandleHealthAsync(HttpListenerResponse response, bool askBattle)
    {
        var userId = GameAccess.GetUserId();
        string? playerName = null;
        if (userId != null)
        {
            try
            {
                playerName = await MainThread.RunAsync(GameAccess.GetPlayerName);
            }
            catch (Exception ex)
            {
                _log.LogWarning($"Could not read the player name: {ex.GetBaseException().Message}");
            }
        }

        // Whether a battle holds the game: asked only on request (?battle=1, before a Chore; it walks the open views),
        // when the game can act and its frame loop is running, and briefly, so a frozen game never holds up the health
        // check. Null when it was not asked or could not be told.
        bool? inBattle = null;
        if (askBattle && userId != null && MainThread.UnavailableReason == null && MainThread.SinceLastFrame < TimeSpan.FromSeconds(2))
        {
            try
            {
                inBattle = await MainThread.RunAsync(Screens.InBattle, TimeSpan.FromSeconds(2));
            }
            catch (Exception ex)
            {
                _log.LogDebug($"Could not tell whether a battle is on: {ex.GetBaseException().Message}");
            }
        }

        var health = new
        {
            // Null when the plugin can act in the game; why it cannot otherwise (such as a build without interop)
            cannotActReason = MainThread.UnavailableReason,
            // How long since the game last ran a frame; a large value means it is frozen or still loading
            sinceLastFrameMs = MainThread.SinceLastFrame is { } since ? (long?)since.TotalMilliseconds : null,
            inBattle,
            isInGame = userId != null,
            gameBuild = GameAccess.GetGameBuild(),
            pluginVersion = PluginInfo.PLUGIN_VERSION,
            // This build's module version id: Raider compares it with the build it ships to spot a game still running
            // an older plugin (the game loads the plugin only when it starts)
            pluginBuild = PluginBuild,
            // Who is logged in to this Instance; Raider keys Accounts by this id
            userId = userId?.ToString(),
            playerName
        };

        await WriteResponseAsync(response, 200, health);
    }

    private static async Task WriteResponseAsync(HttpListenerResponse response, int statusCode, object data)
    {
        response.StatusCode = statusCode;
        response.ContentType = "application/json";
        var json = JsonSerializer.Serialize(data, JsonOptions.Default);
        var buffer = Encoding.UTF8.GetBytes(json);
        response.ContentLength64 = buffer.Length;
        await response.OutputStream.WriteAsync(buffer, 0, buffer.Length);
        response.OutputStream.Close();
    }
}