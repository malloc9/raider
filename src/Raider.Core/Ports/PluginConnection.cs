namespace Raider.Core.Ports;

using System.Net.Http;
using Raider.Shared;

/// <summary>
/// Where the plugin clients send their requests: the most recently started registered Instance, with the
/// per-install token on every request. A stop-gap until Raider drives every Instance (#33).
/// </summary>
public sealed class PluginConnection
{
    /// <summary>Base address the clients use; the handler swaps it for the Instance's real one.</summary>
    public static readonly Uri PlaceholderBaseUrl = new("http://raider-instance/raider/");

    private const string TokenHeader = "X-Raider-Token";
    private readonly string _instancesDirectory;

    public PluginConnection(string? instancesDirectory = null)
    {
        _instancesDirectory = instancesDirectory ?? InstanceRegistration.DefaultDirectory;
    }

    /// <summary>The per-install token; null until the desktop app has read it.</summary>
    public string? Token { get; set; }

    /// <summary>The most recently started registered Instance, or null when none is registered.</summary>
    public InstanceRegistration? CurrentInstance() =>
        InstanceRegistration.ReadAll(_instancesDirectory).MaxBy(r => r.ProcessStart);

    /// <summary>The registration of the Instance running as process <paramref name="pid"/>, or null when it has none.</summary>
    /// <summary>
    /// Deletes the registrations of Raid processes that no longer run (the game crashed or was killed, so its plugin
    /// never removed its file). <paramref name="processStartOf"/> replaces the check against Windows in tests.
    /// </summary>
    public int DeleteDeadRegistrations(Func<int, DateTimeOffset?>? processStartOf = null) =>
        InstanceRegistration.DeleteDead(_instancesDirectory, processStartOf);

    public InstanceRegistration? InstanceFor(int pid) =>
        InstanceRegistration.ReadAll(_instancesDirectory).FirstOrDefault(r => r.Pid == pid);

    /// <summary>A handler that sends each request to <see cref="CurrentInstance"/>.</summary>
    public HttpMessageHandler CreateHandler(HttpMessageHandler? innerHandler = null) =>
        new RoutingHandler(
            this,
            CurrentInstance,
            "No running Instance has registered with Raider",
            innerHandler ?? new HttpClientHandler());

    /// <summary>A handler that sends each request only to the Instance running as process <paramref name="pid"/>.</summary>
    public HttpMessageHandler CreateHandlerFor(int pid, HttpMessageHandler? innerHandler = null) =>
        new RoutingHandler(
            this,
            () => InstanceFor(pid),
            $"Instance {pid} has not registered with Raider",
            innerHandler ?? new HttpClientHandler());

    private sealed class RoutingHandler : DelegatingHandler
    {
        private readonly PluginConnection _connection;
        private readonly Func<InstanceRegistration?> _target;
        private readonly string _missingMessage;

        public RoutingHandler(
            PluginConnection connection,
            Func<InstanceRegistration?> target,
            string missingMessage,
            HttpMessageHandler innerHandler)
            : base(innerHandler)
        {
            _connection = connection;
            _target = target;
            _missingMessage = missingMessage;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var instance = _target() ?? throw new HttpRequestException(_missingMessage);

            var relative = PlaceholderBaseUrl.MakeRelativeUri(request.RequestUri!);
            request.RequestUri = new Uri(instance.BaseUrl, relative);

            if (_connection.Token is { Length: > 0 } token && !request.Headers.Contains(TokenHeader))
            {
                request.Headers.Add(TokenHeader, token);
            }

            return base.SendAsync(request, cancellationToken);
        }
    }
}
