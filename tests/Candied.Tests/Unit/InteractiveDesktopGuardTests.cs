using System;
using System.IO;
using System.Threading.Tasks;
using Candied.Vision.Adapters;
using Candied.Vision.Hosting;
using Xunit;

namespace Candied.Tests.Unit;

public sealed class InteractiveDesktopGuardTests : IDisposable
{
    private readonly string _tempDir;

    public InteractiveDesktopGuardTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "Candied_DesktopGuardTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
        }
    }

    [Theory]
    [InlineData("WinSta0", "Default")]
    [InlineData("winsta0", "default")]
    [InlineData("  WinSta0 ", " Default ")]
    public void EvaluateWindowsDesktop_AllowsRealInteractiveDesktop(string station, string desktop)
    {
        var result = InteractiveDesktopGuard.EvaluateWindowsDesktop(station, desktop);

        Assert.True(result.IsSuccess);
        Assert.Equal(@"WinSta0\Default", result.Value);
    }

    [Theory]
    [InlineData("WinSta0", "exebox-AQEFZW4HCXRWDENEBYBWWZXYZJ")]
    [InlineData("Service-0x0-3e7$", "Default")]
    [InlineData("WinSta0", "Disconnect")]
    [InlineData(null, null)]
    [InlineData("", "")]
    public void EvaluateWindowsDesktop_RefusesHiddenOrNonInteractiveDesktop(string? station, string? desktop)
    {
        var result = InteractiveDesktopGuard.EvaluateWindowsDesktop(station, desktop);

        Assert.True(result.IsFailure);
        Assert.Contains("Refusing to launch Candied Studio", result.Error, StringComparison.Ordinal);
        Assert.Contains("MCP", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HttpStudioHostClientAdapter_EnsureStudioRunningAsync_RefusesWhenValidatorFails()
    {
        string missingSessionPath = Path.Combine(_tempDir, "studio_session.json");
        var sessionManager = new DiskStudioSessionManagerAdapter(missingSessionPath);

        using var adapter = new HttpStudioHostClientAdapter(
            sessionManager,
            httpClient: null,
            interactiveDesktopValidator: () => InteractiveDesktopGuard.EvaluateWindowsDesktop("WinSta0", "exebox-TEST"));

        var result = await adapter.EnsureStudioRunningAsync();

        Assert.True(result.IsFailure);
        Assert.Contains("exebox-TEST", result.Error, StringComparison.Ordinal);
        Assert.Contains("MCP", result.Error, StringComparison.Ordinal);
    }
}
