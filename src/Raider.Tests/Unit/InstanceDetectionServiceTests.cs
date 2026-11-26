namespace Raider.Tests.Unit;

using System.Net;
using System.Net.Http;
using System.Text;
using FluentAssertions;
using Raider.Core.Ports;
using Raider.Core.Services;
using Raider.Shared;
using Xunit;

public sealed class InstanceDetectionServiceTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "raider-instances-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private InstanceDetectionService Service(StubHandler handler) =>
        new(new PluginConnection(_directory) { Token = "secret" }, handler);

    [Fact]
    public async Task IdentifyPlayer_ReadsWhoIsLoggedIn_FromThatInstancesPlugin()
    {
        new InstanceRegistration(42, 50042, DateTimeOffset.UtcNow).WriteTo(_directory);
        new InstanceRegistration(43, 50043, DateTimeOffset.UtcNow.AddMinutes(1)).WriteTo(_directory);
        var handler = new StubHandler("{\"isInGame\":true,\"userId\":\"12345\",\"playerName\":\"Carol\"}");

        var player = await Service(handler).IdentifyPlayerAsync(42);

        player.Should().Be(new LoggedInPlayer("12345", "Carol"));
        handler.Request!.RequestUri!.Port.Should().Be(50042);
    }

    [Fact]
    public async Task IdentifyPlayer_IsNull_WhenNobodyIsLoggedIn()
    {
        new InstanceRegistration(42, 50042, DateTimeOffset.UtcNow).WriteTo(_directory);

        var player = await Service(new StubHandler("{\"isInGame\":false,\"userId\":null}")).IdentifyPlayerAsync(42);

        player.Should().BeNull();
    }

    [Fact]
    public async Task IdentifyPlayer_IsNull_WhenThePluginIsNotLoadedInThatProcess()
    {
        var handler = new StubHandler("{\"isInGame\":true,\"userId\":\"1\"}");

        var player = await Service(handler).IdentifyPlayerAsync(42);

        player.Should().BeNull();
        handler.Request.Should().BeNull();
    }

    [Fact]
    public async Task IdentifyPlayer_IsNull_WhenThePluginRejectsTheRequest()
    {
        new InstanceRegistration(42, 50042, DateTimeOffset.UtcNow).WriteTo(_directory);

        var player = await Service(new StubHandler("{\"error\":\"Invalid or missing token\"}", HttpStatusCode.Unauthorized))
            .IdentifyPlayerAsync(42);

        player.Should().BeNull();
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly string _body;
        private readonly HttpStatusCode _status;

        public StubHandler(string body, HttpStatusCode status = HttpStatusCode.OK)
        {
            _body = body;
            _status = status;
        }

        public HttpRequestMessage? Request { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            return Task.FromResult(new HttpResponseMessage(_status)
            {
                Content = new StringContent(_body, Encoding.UTF8, "application/json")
            });
        }
    }
}
