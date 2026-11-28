namespace Raider.Tests.Unit;

using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Raider.Core.Models;
using Raider.Core.Ports;
using Raider.Shared;
using Xunit;

/// <summary>
/// A Chore that runs for minutes answers "Running" with a job id; PluginGamePort waits for that job to finish.
/// </summary>
public sealed class PluginGamePortJobTests : IDisposable
{
    private const int Pid = 4242;
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "raider-jobs-" + Guid.NewGuid().ToString("N"));
    private readonly ScriptedPlugin _plugin = new();
    private readonly Chore _chore = new("arena", "Play Classic Arena", ChoreType.ClaimQuests);

    public PluginGamePortJobTests()
    {
        new InstanceRegistration(Pid, 50123, DateTimeOffset.UtcNow).WriteTo(_directory);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private PluginGamePort CreatePort(TimeSpan? jobTimeLimit = null)
    {
        var port = PluginGamePort.ForInstance(new PluginConnection(_directory), Pid, _plugin);
        port.JobPollInterval = TimeSpan.FromMilliseconds(5);
        port.JobTimeLimit = jobTimeLimit ?? TimeSpan.FromSeconds(10);
        return port;
    }

    [Fact]
    public async Task RunningChore_IsWaitedFor_UntilItsJobFinishes()
    {
        _plugin.ChoreAnswer = """{"success":true,"data":{"outcome":"Running","jobId":"j1"}}""";
        _plugin.JobAnswers.Enqueue("""{"state":"running","progress":[{"fight":1}]}""");
        _plugin.JobAnswers.Enqueue("""{"state":"running","progress":[{"fight":1},{"fight":2}]}""");
        _plugin.JobAnswers.Enqueue(
            """{"state":"done","result":{"success":true,"errorMessage":null,"data":{"outcome":"Success","fights":2}}}""");

        var result = await CreatePort().ExecuteChoreAsync(_chore);

        result.Success.Should().BeTrue();
        ((JsonElement)result.Data!).GetProperty("outcome").GetString().Should().Be("Success");
        _plugin.JobRequests.Should().HaveCount(3).And.AllSatisfy(uri => uri.Should().Contain("chore-job?id=j1"));
    }

    [Fact]
    public async Task RunningChore_ThatFails_ReportsTheJobsError()
    {
        _plugin.ChoreAnswer = """{"success":true,"data":{"outcome":"Running","jobId":"j1"}}""";
        _plugin.JobAnswers.Enqueue(
            """{"state":"done","result":{"success":false,"errorMessage":"Raid is not on the Classic Arena list","data":null}}""");

        var result = await CreatePort().ExecuteChoreAsync(_chore);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Be("Raid is not on the Classic Arena list");
    }

    [Fact]
    public async Task RunningChore_PastItsTimeLimit_FailsAndAsksThePluginToStop()
    {
        _plugin.ChoreAnswer = """{"success":true,"data":{"outcome":"Running","jobId":"j1"}}""";
        _plugin.RunningForever = true;

        var result = await CreatePort(jobTimeLimit: TimeSpan.FromMilliseconds(50)).ExecuteChoreAsync(_chore);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("did not finish");
        _plugin.CancelRequests.Should().ContainSingle().Which.Should().Contain("id=j1");
    }

    [Fact]
    public async Task RunningChore_WhenTheRunIsCancelled_StopsWaitingAndAsksThePluginToStop()
    {
        _plugin.ChoreAnswer = """{"success":true,"data":{"outcome":"Running","jobId":"j1"}}""";
        _plugin.RunningForever = true;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        var act = () => CreatePort().ExecuteChoreAsync(_chore, cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _plugin.CancelRequests.Should().ContainSingle().Which.Should().Contain("id=j1");
    }

    [Fact]
    public async Task ShortChore_IsNotPolled()
    {
        _plugin.ChoreAnswer = """{"success":true,"data":{"outcome":"Success"}}""";

        var result = await CreatePort().ExecuteChoreAsync(_chore);

        result.Success.Should().BeTrue();
        _plugin.JobRequests.Should().BeEmpty();
    }

    /// <summary>Answers like the plugin: execute-chore, then chore-job polls and cancels.</summary>
    private sealed class ScriptedPlugin : HttpMessageHandler
    {
        public string ChoreAnswer { get; set; } = "{}";
        public Queue<string> JobAnswers { get; } = new();
        public bool RunningForever { get; set; }
        public List<string> JobRequests { get; } = new();
        public List<string> CancelRequests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!.PathAndQuery;
            string body;
            if (uri.Contains("execute-chore"))
            {
                body = ChoreAnswer;
            }
            else if (uri.Contains("chore-job/cancel"))
            {
                CancelRequests.Add(uri);
                body = """{"cancelled":true}""";
            }
            else if (uri.Contains("chore-job"))
            {
                JobRequests.Add(uri);
                body = RunningForever || JobAnswers.Count == 0 ? """{"state":"running","progress":[]}""" : JobAnswers.Dequeue();
            }
            else
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }
}
