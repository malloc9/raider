namespace Raider.Tests.Unit;

/// <summary>
/// A Raid update deletes BepInEx and the plugin; Raider puts them back on its own.
/// </summary>
public sealed class PluginRepairTests
{
    private readonly GameInstallation _game = new(@"C:\raid\build", @"C:\raid\build\Raid.exe", @"C:\raid\build\Raid_Data", true);
    private readonly Mock<IGameDetectionService> _detection = new();
    private readonly Mock<IPluginInstallerService> _installer = new();
    private DateTimeOffset _now = DateTimeOffset.Parse("2026-12-09T12:00:00Z");

    public PluginRepairTests()
    {
        _detection.Setup(d => d.FindGameInstallationAsync(It.IsAny<CancellationToken>())).ReturnsAsync(_game);
        _installer.Setup(i => i.GetOrCreateTokenAsync(_game, It.IsAny<CancellationToken>())).ReturnsAsync("new-token");
        _installer.Setup(i => i.RefreshPlugin(_game)).Returns(false);
    }

    private PluginRepair Repair() => new(_detection.Object, _installer.Object, () => _now);

    private void Installed(PluginInstallState state) =>
        _installer.Setup(i => i.GetInstallStateAsync(_game, It.IsAny<CancellationToken>())).ReturnsAsync(state);

    private void InstallReturns(bool success) =>
        _installer.Setup(i => i.InstallAsync(_game, It.IsAny<string>(), It.IsAny<IProgress<string>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PluginInstallResult(success, success ? PluginInstallState.Installed : PluginInstallState.NotInstalled,
                success ? null : "download failed"));

    [Fact]
    public async Task EverythingThere_InstallsNothing()
    {
        Installed(PluginInstallState.Installed);

        var result = await Repair().EnsureInstalledAsync();

        result.Outcome.Should().Be(PluginRepairOutcome.AlreadyInstalled);
        _installer.Verify(i => i.InstallAsync(It.IsAny<GameInstallation>(), It.IsAny<string>(), It.IsAny<IProgress<string>?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task FilesWipedByAnUpdate_AreReinstalled_WithTheToken()
    {
        Installed(PluginInstallState.NotInstalled);
        InstallReturns(true);

        var result = await Repair().EnsureInstalledAsync();

        result.Outcome.Should().Be(PluginRepairOutcome.Reinstalled);
        result.Token.Should().Be("new-token");
        _installer.Verify(i => i.InstallAsync(_game, "new-token", It.IsAny<IProgress<string>?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task FailedRepair_WaitsBeforeTryingAgain_UnlessAsked()
    {
        Installed(PluginInstallState.NotInstalled);
        InstallReturns(false);
        var repair = Repair();

        (await repair.EnsureInstalledAsync()).Should().Be(new PluginRepairResult(PluginRepairOutcome.Failed, "download failed", _game));
        _now += TimeSpan.FromMinutes(1);
        (await repair.EnsureInstalledAsync()).Outcome.Should().Be(PluginRepairOutcome.WaitingToRetry);
        (await repair.EnsureInstalledAsync(retryNow: true)).Outcome.Should().Be(PluginRepairOutcome.Failed);
        _now += PluginRepair.RetryAfterFailure;
        InstallReturns(true);
        (await repair.EnsureInstalledAsync()).Outcome.Should().Be(PluginRepairOutcome.Reinstalled);
    }

    [Fact]
    public async Task InstallerThatThrows_IsAFailure_NotAnException()
    {
        Installed(PluginInstallState.NotInstalled);
        _installer.Setup(i => i.GetOrCreateTokenAsync(_game, It.IsAny<CancellationToken>())).ThrowsAsync(new IOException("access denied"));

        var result = await Repair().EnsureInstalledAsync();

        result.Outcome.Should().Be(PluginRepairOutcome.Failed);
        result.Message.Should().Be("access denied");
    }

    [Fact]
    public async Task NoGame_DoesNothing()
    {
        _detection.Setup(d => d.FindGameInstallationAsync(It.IsAny<CancellationToken>())).ReturnsAsync((GameInstallation?)null);

        (await Repair().EnsureInstalledAsync()).Outcome.Should().Be(PluginRepairOutcome.NoGame);
    }

    [Fact]
    public async Task InstalledPluginOfAnotherBuild_IsReplaced_BepInExLeftAlone()
    {
        Installed(PluginInstallState.Installed);
        _installer.Setup(i => i.RefreshPlugin(_game)).Returns(true);

        var result = await Repair().EnsureInstalledAsync();

        result.Outcome.Should().Be(PluginRepairOutcome.PluginUpdated);
        _installer.Verify(i => i.RefreshPlugin(_game), Times.Once);
        _installer.Verify(i => i.InstallAsync(It.IsAny<GameInstallation>(), It.IsAny<string>(), It.IsAny<IProgress<string>?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CurrentPlugin_IsNotCopiedAgain()
    {
        Installed(PluginInstallState.Installed);

        var result = await Repair().EnsureInstalledAsync();

        // RefreshPlugin answers whether it replaced anything: the same build is left alone
        result.Outcome.Should().Be(PluginRepairOutcome.AlreadyInstalled);
    }
}
