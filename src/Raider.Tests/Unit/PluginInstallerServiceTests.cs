namespace Raider.Tests.Unit;

using Raider.Core.Models;
using Raider.Core.Services;
using Xunit;
using FluentAssertions;
using Moq;
using Microsoft.Extensions.Logging;

/// <summary>
/// Unit tests for PluginInstallerService.
/// </summary>
public sealed class PluginInstallerServiceTests
{
    private readonly PluginInstallerService _service;
    private readonly Mock<ILogger<PluginInstallerService>> _loggerMock;
    private readonly string _testGamePath;

    public PluginInstallerServiceTests()
    {
        _loggerMock = new Mock<ILogger<PluginInstallerService>>();
        _service = new PluginInstallerService(_loggerMock.Object);
        _testGamePath = Path.Combine(Path.GetTempPath(), "raider-test-game-" + Guid.NewGuid());
        Directory.CreateDirectory(_testGamePath);
        Directory.CreateDirectory(Path.Combine(_testGamePath, "Raid_Data"));
        File.WriteAllText(Path.Combine(_testGamePath, "Raid.exe"), "dummy");
    }

    [Fact]
    public void Constructor_CreatesInstance()
    {
        _service.Should().NotBeNull();
    }

    [Fact]
    public async Task GetOrCreateTokenAsync_GeneratesNewToken_WhenNoneExists()
    {
        var installation = new GameInstallation(
            GamePath: _testGamePath,
            ExecutablePath: Path.Combine(_testGamePath, "Raid.exe"),
            DataPath: Path.Combine(_testGamePath, "Raid_Data"),
            IsPlariumPlay: false);

        var token = await _service.GetOrCreateTokenAsync(installation);
        
        token.Should().NotBeNullOrEmpty();
        token.Length.Should().BeGreaterThan(20); // Base64 encoded 32 bytes
    }

    [Fact]
    public async Task GetOrCreateTokenAsync_ReturnsExistingToken_WhenTokenFileExists()
    {
        var installation = new GameInstallation(
            GamePath: _testGamePath,
            ExecutablePath: Path.Combine(_testGamePath, "Raid.exe"),
            DataPath: Path.Combine(_testGamePath, "Raid_Data"),
            IsPlariumPlay: false);

        var token1 = await _service.GetOrCreateTokenAsync(installation);
        var token2 = await _service.GetOrCreateTokenAsync(installation);
        
        token2.Should().Be(token1);
    }

    [Fact]
    public async Task GetInstallStateAsync_ReturnsNotInstalled_ForEmptyGameFolder()
    {
        var installation = new GameInstallation(
            GamePath: _testGamePath,
            ExecutablePath: Path.Combine(_testGamePath, "Raid.exe"),
            DataPath: Path.Combine(_testGamePath, "Raid_Data"),
            IsPlariumPlay: false);

        var state = await _service.GetInstallStateAsync(installation);
        
        state.Should().Be(PluginInstallState.NotInstalled);
    }

    [Fact]
    public async Task GenerateToken_ProducesValidBase64UrlString()
    {
        // Test the private GenerateToken method via reflection or just verify token format
        var installation = new GameInstallation(
            GamePath: _testGamePath,
            ExecutablePath: Path.Combine(_testGamePath, "Raid.exe"),
            DataPath: Path.Combine(_testGamePath, "Raid_Data"),
            IsPlariumPlay: false);

        var token = await _service.GetOrCreateTokenAsync(installation);
        
        // Should be valid base64url (no +, /, =)
        token.Should().NotContain("+");
        token.Should().NotContain("/");
        token.Should().NotContain("=");
        token.Should().NotContain("=");
    }
    private string PluginsPath()
    {
        var path = Path.Combine(_testGamePath, "BepInEx", "plugins");
        Directory.CreateDirectory(path);
        return path;
    }

    [Fact]
    public void DeleteOldPluginBuilds_RemovesEverySetAsideBuild_AndNothingElse()
    {
        var plugins = PluginsPath();
        foreach (var name in new[] { "Raider.Plugin.dll", "Raider.Plugin.dll.old-locked", "Raider.Plugin.dll.old-locked2", "Raider.Plugin.dll.old-locked10", "Other.dll" })
            File.WriteAllText(Path.Combine(plugins, name), "x");

        PluginInstallerService.DeleteOldPluginBuilds(plugins).Should().Be(3);

        Directory.GetFiles(plugins).Select(Path.GetFileName).Should().BeEquivalentTo("Raider.Plugin.dll", "Other.dll");
    }

    [Fact]
    public void DeleteOldPluginBuilds_LeavesOneThatIsStillLoaded()
    {
        var plugins = PluginsPath();
        var loaded = Path.Combine(plugins, "Raider.Plugin.dll.old-locked");
        File.WriteAllText(loaded, "x");
        File.WriteAllText(Path.Combine(plugins, "Raider.Plugin.dll.old-locked2"), "x");

        using (new FileStream(loaded, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            PluginInstallerService.DeleteOldPluginBuilds(plugins).Should().Be(1);
        }

        File.Exists(loaded).Should().BeTrue();
    }

    [Fact]
    public void DeleteOldPluginBuilds_WithNoPluginsFolder_DeletesNothing()
    {
        PluginInstallerService.DeleteOldPluginBuilds(Path.Combine(_testGamePath, "missing")).Should().Be(0);
    }

    [Fact]
    public void ReplacePluginDll_WhenTheGameHasItLoaded_SetsItAsideUnderTheFirstFreeName()
    {
        var plugins = PluginsPath();
        var source = Path.Combine(_testGamePath, "new.dll");
        File.WriteAllText(source, "new");
        var target = Path.Combine(plugins, "Raider.Plugin.dll");
        File.WriteAllText(target, "old");
        File.WriteAllText(target + ".old-locked", "older");

        // Like a loaded assembly: readable and renamable, but not writable
        using (new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
        {
            PluginInstallerService.ReplacePluginDll(source, plugins);
        }

        File.ReadAllText(target).Should().Be("new");
        File.ReadAllText(target + ".old-locked2").Should().Be("old");
    }

    [Fact]
    public void ReplacePluginDll_WhenNothingHoldsIt_Overwrites()
    {
        var plugins = PluginsPath();
        var source = Path.Combine(_testGamePath, "new.dll");
        File.WriteAllText(source, "new");
        File.WriteAllText(Path.Combine(plugins, "Raider.Plugin.dll"), "old");

        PluginInstallerService.ReplacePluginDll(source, plugins);

        File.ReadAllText(Path.Combine(plugins, "Raider.Plugin.dll")).Should().Be("new");
        Directory.GetFiles(plugins).Should().ContainSingle();
    }
}