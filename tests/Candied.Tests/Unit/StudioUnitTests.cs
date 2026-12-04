#if WINDOWS
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Candied.Primitives;
using Candied.Studio.Native;
using Candied.Studio.Services;
using Candied.Studio.ViewModels;
using Candied.Vision.Controls;
using Candied.Vision.Hosting;
using Candied.Vision.Models;
using Candied.Vision.Ports;
using Candied.Vision.Protocol;
using Xunit;

namespace Candied.Tests.Unit;

public sealed class StudioUnitTests
{
    [Fact]
    public void Win32WindowEmbedder_CalculateChildWindowStyle_StripsTopLevelAndExtendedBorders()
    {
        var embedder = new Win32WindowEmbedder();

        int originalStyle = Win32Native.WS_POPUP | Win32Native.WS_CAPTION | Win32Native.WS_BORDER
            | Win32Native.WS_DLGFRAME | Win32Native.WS_SYSMENU | Win32Native.WS_THICKFRAME
            | Win32Native.WS_MINIMIZEBOX | Win32Native.WS_MAXIMIZEBOX;

        int newStyle = embedder.CalculateChildWindowStyle(originalStyle);

        Assert.Equal(0, newStyle & Win32Native.WS_POPUP);
        Assert.Equal(0, newStyle & Win32Native.WS_CAPTION);
        Assert.Equal(0, newStyle & Win32Native.WS_BORDER);
        Assert.Equal(0, newStyle & Win32Native.WS_DLGFRAME);
        Assert.Equal(0, newStyle & Win32Native.WS_SYSMENU);
        Assert.Equal(0, newStyle & Win32Native.WS_THICKFRAME);
        Assert.Equal(0, newStyle & Win32Native.WS_MINIMIZEBOX);
        Assert.Equal(0, newStyle & Win32Native.WS_MAXIMIZEBOX);

        Assert.NotEqual(0, newStyle & Win32Native.WS_CHILD);
        Assert.NotEqual(0, newStyle & Win32Native.WS_VISIBLE);
        Assert.NotEqual(0, newStyle & Win32Native.WS_CLIPCHILDREN);
        Assert.NotEqual(0, newStyle & Win32Native.WS_CLIPSIBLINGS);

        int originalExStyle = Win32Native.WS_EX_TOPMOST | Win32Native.WS_EX_DLGMODALFRAME | Win32Native.WS_EX_WINDOWEDGE
            | Win32Native.WS_EX_CLIENTEDGE | Win32Native.WS_EX_STATICEDGE
            | Win32Native.WS_EX_APPWINDOW | Win32Native.WS_EX_TOOLWINDOW;

        int newExStyle = embedder.CalculateChildExtendedWindowStyle(originalExStyle);

        Assert.Equal(0, newExStyle & Win32Native.WS_EX_TOPMOST);
        Assert.Equal(0, newExStyle & Win32Native.WS_EX_DLGMODALFRAME);
        Assert.Equal(0, newExStyle & Win32Native.WS_EX_WINDOWEDGE);
        Assert.Equal(0, newExStyle & Win32Native.WS_EX_CLIENTEDGE);
        Assert.Equal(0, newExStyle & Win32Native.WS_EX_STATICEDGE);
        Assert.Equal(0, newExStyle & Win32Native.WS_EX_APPWINDOW);
        Assert.Equal(0, newExStyle & Win32Native.WS_EX_TOOLWINDOW);
    }

    [Fact]
    public void Win32WindowEmbedder_EmbedWindow_ConvertsTopMostPopupIntoEmbeddedChild()
    {
        IntPtr parentHwnd = Win32Native.CreateWindowEx(
            0,
            "STATIC",
            "CandiedTestParent",
            Win32Native.WS_POPUP | Win32Native.WS_CLIPCHILDREN,
            0, 0, 800, 600,
            IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);

        IntPtr childHwnd = Win32Native.CreateWindowEx(
            Win32Native.WS_EX_TOPMOST | Win32Native.WS_EX_APPWINDOW,
            "STATIC",
            "CandiedTestChildPopup",
            Win32Native.WS_POPUP | Win32Native.WS_CAPTION,
            0, 0, 1920, 1080,
            IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);

        Assert.NotEqual(IntPtr.Zero, parentHwnd);
        Assert.NotEqual(IntPtr.Zero, childHwnd);

        try
        {
            var embedder = new Win32WindowEmbedder();
            bool ok = embedder.EmbedWindow(childHwnd, parentHwnd, 800, 600);
            Assert.True(ok);

            Assert.Equal(parentHwnd, Win32Native.GetAncestor(childHwnd, Win32Native.GA_PARENT));
            int style = Win32Native.GetWindowStyleInt(childHwnd, Win32Native.GWL_STYLE);
            int exStyle = Win32Native.GetWindowStyleInt(childHwnd, Win32Native.GWL_EXSTYLE);
            Assert.NotEqual(0, style & Win32Native.WS_CHILD);
            Assert.Equal(0, style & Win32Native.WS_POPUP);
            Assert.Equal(0, exStyle & Win32Native.WS_EX_TOPMOST);
        }
        finally
        {
            Win32Native.DestroyWindow(childHwnd);
            Win32Native.DestroyWindow(parentHwnd);
        }
    }

    [Fact]
    public void Win32WindowEmbedder_And_WindowsJobObject_HandleInvalidInputsSafely()
    {
        var embedder = new Win32WindowEmbedder();
        Assert.False(embedder.EmbedWindow(IntPtr.Zero, new IntPtr(123), 800, 600));
        Assert.False(embedder.EmbedWindow(new IntPtr(123), IntPtr.Zero, 800, 600));
        Assert.False(embedder.ResizeEmbeddedWindow(IntPtr.Zero, 800, 600));

        using var job = new WindowsJobObject();
        Assert.True(job.Initialize());
        Assert.False(job.AssignProcess(null!));
        Assert.False(job.AssignProcess(IntPtr.Zero));
    }

    [Fact]
    public void Win32Native_CaptureWindowPng_ReturnsValidPngBytes()
    {
        IntPtr hwnd = Win32Native.CreateWindowEx(
            0,
            "STATIC",
            "CaptureTestWindow",
            Win32Native.WS_CAPTION | Win32Native.WS_VISIBLE,
            100, 100, 400, 300,
            IntPtr.Zero,
            IntPtr.Zero,
            IntPtr.Zero,
            IntPtr.Zero);

        Assert.NotEqual(IntPtr.Zero, hwnd);
        try
        {
            byte[] png = Win32Native.CaptureWindowPng(hwnd);
            Assert.NotEmpty(png);
        }
        finally
        {
            Win32Native.DestroyWindow(hwnd);
        }
    }

    [Fact]
    public void Win32WindowLocator_TracksCurrentProcessTreeAndHandlesZeroInputs()
    {
        var locator = new Win32WindowLocator();
        Assert.Equal(IntPtr.Zero, locator.FindChildWindow(IntPtr.Zero));
        Assert.Equal(IntPtr.Zero, locator.FindWindowForProcessTree(0));
        Assert.Contains(Environment.ProcessId, locator.GetProcessTreeIds(Environment.ProcessId));
    }

    [Fact]
    public async Task TargetHostController_AcceptsAnyExecutableOrEmulatorWithoutEngineRestriction()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "Candied_HostCtrl_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            using var job = new WindowsJobObject();
            var locator = new Win32WindowLocator();
            var embedder = new Win32WindowEmbedder();
            using var controller = new TargetHostController(job, locator, embedder);

            var missing = controller.SelectTarget(Path.Combine(tempDir, "Missing.exe"));
            Assert.True(missing.IsFailure);

            string anyExe = Path.Combine(tempDir, "Il2CppOrCustomGame.exe");
            File.WriteAllText(anyExe, "MZ");

            var selected = controller.SelectTarget(anyExe);
            Assert.True(selected.IsSuccess);
            Assert.Equal("Il2CppOrCustomGame", controller.CurrentTargetName);

            bool launchedZero = await controller.LaunchAsync(IntPtr.Zero, 1280, 720);
            Assert.False(launchedZero);

            var inputResp = controller.DispatchBaseWindowInput(new VisionInputRequest { Channel = VisionConstants.ChannelKeyboard, Key = "Enter" });
            Assert.False(inputResp.Success);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Theory]
    [InlineData("auto_16_9", 1000, 700, 1.0, 1000, 562)]
    [InlineData("960x540", 1400, 900, 1.0, 960, 540)]
    [InlineData("1280x720", 1600, 1000, 1.0, 1280, 720)]
    [InlineData("1920x1080", 2000, 1200, 1.0, 1920, 1080)]
    [InlineData("fill", 1015, 633, 1.0, 1014, 632)]
    public void ViewportCalculator_ProducesEvenDevicePixelsAcrossPresets(
        string presetKey,
        double availDipW,
        double availDipH,
        double dpiScale,
        int expectedPxW,
        int expectedPxH)
    {
        var (dipW, dipH, pxW, pxH) = ViewportCalculator.CalculateStageViewport(availDipW, availDipH, dpiScale, dpiScale, presetKey);
        Assert.Equal(expectedPxW, pxW);
        Assert.Equal(expectedPxH, pxH);
        Assert.Equal(0, pxW & 1);
        Assert.Equal(0, pxH & 1);
        Assert.Equal(expectedPxW / dpiScale, dipW, 2);
        Assert.Equal(expectedPxH / dpiScale, dipH, 2);
    }

    [Theory]
    [InlineData("auto_16_9", 1440, 1080, 1000, 600, 800, 600)]
    [InlineData("auto_16_9", 1024, 768, 900, 900, 900, 674)]
    [InlineData("auto_16_9", 1920, 1080, 800, 600, 800, 450)]
    [InlineData("fill", 1440, 1080, 1001, 601, 1000, 600)]
    public void ViewportCalculator_RespectsCustomInternalAspectRatioAndStretchMode(
        string presetKey,
        int internalW,
        int internalH,
        double availDipW,
        double availDipH,
        int expectedPxW,
        int expectedPxH)
    {
        var (_, _, pxW, pxH) = ViewportCalculator.CalculateStageViewport(
            availDipW,
            availDipH,
            1.0,
            1.0,
            presetKey,
            internalW,
            internalH);

        Assert.Equal(expectedPxW, pxW);
        Assert.Equal(expectedPxH, pxH);
        Assert.Equal(0, pxW & 1);
        Assert.Equal(0, pxH & 1);
    }

    [Fact]
    public async Task ViewportShimSession_SharedMemoryRoundTrip_UpdatesConfigAndCapturesGpuPng()
    {
        int syntheticPid = 910_000 + (Environment.ProcessId % 50_000);
        using var session = ViewportShimSession.TryCreate(syntheticPid, 1920, 1080);
        Assert.NotNull(session);
        Assert.Equal(1920, session.VirtualWidth);
        Assert.Equal(1080, session.VirtualHeight);

        int initialSeq = session.ConfigSequence;
        session.UpdateTargetHwnd(new IntPtr(0x12345));
        session.UpdateVirtualResolution(1440, 1080);

        Assert.Equal(1440, session.VirtualWidth);
        Assert.Equal(1080, session.VirtualHeight);
        Assert.Equal(initialSeq + 1, session.ConfigSequence);

        using var simCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var simulatorTask = Task.Run(() =>
        {
            using var mmf = MemoryMappedFile.OpenExisting(session.MappingName, MemoryMappedFileRights.ReadWrite);
            using var acc = mmf.CreateViewAccessor(0, ViewportShimSession.TotalMappingBytes, MemoryMappedFileAccess.ReadWrite);

            acc.Write(28, 1); // ShimActive = 1
            acc.Write(32, 1); // DxgiHooked = 1
            Thread.MemoryBarrier();

            while (!simCts.IsCancellationRequested)
            {
                Thread.MemoryBarrier();
                int req = acc.ReadInt32(40);
                int ready = acc.ReadInt32(44);
                if (req > ready)
                {
                    const int w = 64;
                    const int h = 64;
                    const int stride = w * 4;
                    var bgra = new byte[stride * h];
                    for (int i = 0; i < bgra.Length; i += 4)
                    {
                        bgra[i + 0] = 220; // B
                        bgra[i + 1] = 120; // G
                        bgra[i + 2] = 40;  // R
                        bgra[i + 3] = 255; // A
                    }

                    acc.WriteArray(ViewportShimSession.HeaderBytes, bgra, 0, bgra.Length);
                    acc.Write(48, w);
                    acc.Write(52, h);
                    acc.Write(56, stride);
                    acc.Write(60, 1);
                    Thread.MemoryBarrier();
                    acc.Write(44, req);
                    Thread.MemoryBarrier();
                    break;
                }

                Thread.Sleep(2);
            }
        }, simCts.Token);

        // Wait briefly for simulator to flip DxgiHooked = 1
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!session.IsDxgiHooked && sw.ElapsedMilliseconds < 1000)
        {
            await Task.Delay(5);
        }

        Assert.True(session.IsShimActive);
        Assert.True(session.IsDxgiHooked);

        byte[] png = session.TryCaptureGpuFramePng(timeoutMs: 1500);
        await simulatorTask;

        Assert.NotEmpty(png);
        Assert.Equal(0x89, png[0]);
        Assert.Equal(0x50, png[1]);
        byte[] decoded = Candied.Vision.Analysis.PurePngDecoder.DecodeRgba(png, out int decW, out int decH);
        Assert.Equal(64, decW);
        Assert.Equal(64, decH);
        Assert.Equal(40, decoded[0]);  // R
        Assert.Equal(120, decoded[1]); // G
        Assert.Equal(220, decoded[2]); // B
    }

    [Fact]
    public void MainWindowViewModel_ResolutionIsDecoupledFromPanelSize()
    {
        using var job = new WindowsJobObject();
        var locator = new Win32WindowLocator();
        var embedder = new Win32WindowEmbedder();
        using var controller = new TargetHostController(job, locator, embedder);
        var spySensor = new RecordingSensorClient();
        using var vm = new MainWindowViewModel(controller, spySensor);

        Assert.Equal(1920, vm.SelectedInternalResolution.Width);
        Assert.Equal(1080, vm.SelectedInternalResolution.Height);
        Assert.Equal(1920, controller.TargetWidth);
        Assert.Equal(1080, controller.TargetHeight);

        // Resizing panel updates badge/panel size without changing internal target resolution or hitting sensor resize
        controller.IsUserResizing = true;
        controller.Resize(800, 450);
        vm.SetUserResizing(false);
        vm.OnHostResized(800, 450);

        Assert.Equal(1920, controller.TargetWidth);
        Assert.Equal(1080, controller.TargetHeight);
        Assert.Empty(spySensor.ResizeCalls);

        // Hot-switching internal resolution updates TargetWidth/TargetHeight cleanly
        var res43 = vm.InternalResolutions.First(r => r.Key == "1440x1080");
        vm.SelectedInternalResolution = res43;

        Assert.Equal(1440, controller.TargetWidth);
        Assert.Equal(1080, controller.TargetHeight);
        Assert.Contains("1440 × 1080", vm.ViewportResolutionBadge, StringComparison.Ordinal);
        Assert.False(controller.IsVirtualViewportActive);

        // Panel resize under fallback mode still tracks LastPanelWidth/Height without altering TargetWidth/TargetHeight
        controller.IsUserResizing = true;
        controller.Resize(640, 480);
        Assert.Equal(640, controller.LastPanelWidth);
        Assert.Equal(480, controller.LastPanelHeight);
        Assert.Equal(1440, controller.TargetWidth);
        Assert.Equal(1080, controller.TargetHeight);
    }

    [Fact]
    public async Task Win32ProcessLauncher_InjectsNativeViewportShimIntoLiveProcess_AndActivatesSharedMemory()
    {
        string cmdExe = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        if (!File.Exists(cmdExe))
        {
            return;
        }

        using var job = new WindowsJobObject();
        Assert.True(job.Initialize());

        var result = Win32ProcessLauncher.LaunchWithVirtualViewport(
            cmdExe,
            "/c ping -n 3 127.0.0.1 >nul",
            Environment.SystemDirectory,
            new Dictionary<string, string>(),
            job,
            1920,
            1080);

        try
        {
            Assert.NotNull(result.Process);
            Assert.NotNull(result.ShimSession);
            Assert.True(result.ShimInjected, result.ErrorMessage ?? "Shim DLL was not queued into target process.");

            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!result.ShimSession!.IsShimActive && sw.ElapsedMilliseconds < 2000)
            {
                await Task.Delay(15);
            }

            Assert.True(result.ShimSession.IsShimActive);
            Assert.Equal(1920, result.ShimSession.VirtualWidth);
            Assert.Equal(1080, result.ShimSession.VirtualHeight);
        }
        finally
        {
            try
            {
                if (result.Process != null && !result.Process.HasExited)
                {
                    result.Process.Kill(true);
                }
            }
            catch
            {
            }

            result.Process?.Dispose();
            result.ShimSession?.Dispose();
        }
    }

    [Fact]
    public void Win32WindowLocator_ExcludesConsoleAndAuxiliaryWindowClasses()
    {
        Assert.True(Win32WindowLocator.IsAuxiliaryOrConsoleWindowClass("ConsoleWindowClass"));
        Assert.True(Win32WindowLocator.IsAuxiliaryOrConsoleWindowClass("PseudoConsoleWindow"));
        Assert.True(Win32WindowLocator.IsAuxiliaryOrConsoleWindowClass("CASCADIA_HOSTING_WINDOW_CLASS"));
        Assert.True(Win32WindowLocator.IsAuxiliaryOrConsoleWindowClass("IME"));
        Assert.True(Win32WindowLocator.IsAuxiliaryOrConsoleWindowClass("MSCTFIME UI"));
        Assert.True(Win32WindowLocator.IsAuxiliaryOrConsoleWindowClass("CandiedDummyDxgiProbe"));

        Assert.False(Win32WindowLocator.IsAuxiliaryOrConsoleWindowClass("UnityWndClass"));
        Assert.False(Win32WindowLocator.IsAuxiliaryOrConsoleWindowClass("SDL_app"));
        Assert.False(Win32WindowLocator.IsAuxiliaryOrConsoleWindowClass(null));
    }

    [Fact]
    public async Task TargetHostController_MonitorLogFileAsync_StreamsStartupAndLiveLinesFromBeginning()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "Candied_LogTail_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string logFile = Path.Combine(tempDir, "LogOutput.log");

        try
        {
            // Seed stale previous-session log before launch
            await File.WriteAllTextAsync(logFile, "[Info:Old] Stale line from previous run\n");
            DateTime preLaunchWrite = File.GetLastWriteTimeUtc(logFile);
            long preLaunchLen = new FileInfo(logFile).Length;

            using var job = new WindowsJobObject();
            using var controller = new TargetHostController(job, new Win32WindowLocator(), new Win32WindowEmbedder());

            var received = new List<string>();
            var gate = new object();
            controller.LogReceived += line =>
            {
                lock (gate)
                {
                    received.Add(line);
                }
            };

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            Task tailTask = controller.MonitorLogFileAsync(logFile, preLaunchWrite, preLaunchLen, cts.Token);

            // Simulate BepInEx overwriting LogOutput.log at startup with Chainloader lines
            await Task.Delay(120);
            File.SetLastWriteTimeUtc(logFile, preLaunchWrite.AddSeconds(1));
            using (var fs = new FileStream(logFile, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
            using (var writer = new StreamWriter(fs) { AutoFlush = true })
            {
                await writer.WriteLineAsync("[Message:   BepInEx] BepInEx 5.4.23 - Startup");
                await writer.WriteLineAsync("[Info   :   BepInEx] Chainloader started");
                await Task.Delay(250);
                await writer.WriteLineAsync("[Info   :  TestMod] Runtime event streamed");
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 3000)
            {
                lock (gate)
                {
                    if (received.Count >= 3)
                    {
                        break;
                    }
                }

                await Task.Delay(40);
            }

            cts.Cancel();
            await tailTask;

            lock (gate)
            {
                Assert.Contains(received, l => l.Contains("BepInEx 5.4.23 - Startup", StringComparison.Ordinal));
                Assert.Contains(received, l => l.Contains("Chainloader started", StringComparison.Ordinal));
                Assert.Contains(received, l => l.Contains("Runtime event streamed", StringComparison.Ordinal));
                Assert.DoesNotContain(received, l => l.Contains("Stale line from previous run", StringComparison.Ordinal));
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Fact]
    public async Task MainWindowViewModel_SessionFeedbackPanel_SubmitsUserNotesCleanly()
    {
        using var job = new WindowsJobObject();
        var locator = new Win32WindowLocator();
        var embedder = new Win32WindowEmbedder();
        using var controller = new TargetHostController(job, locator, embedder);
        using var vm = new MainWindowViewModel(controller, new NoOpVisionSensorClient());

        vm.IsSidebarVisible = false;
        vm.SelectedSidebarTabIndex = 1;

        var taskPromise = vm.ExecuteHumanTaskAsync(new HumanTaskRequest(
            Title: "Verifica interfaccia",
            Instructions: "Controlla il posizionamento della finestra.",
            Checklist: new[] { "Nessuna sovrapposizione" },
            TimeoutSeconds: 30,
            AutoCaptureOnComplete: false));

        Assert.True(vm.IsHumanTaskActive);
        Assert.True(vm.IsSidebarVisible);
        Assert.Equal(0, vm.SelectedSidebarTabIndex);

        vm.HumanTaskNotes = "La finestra copre il menu principale.";
        vm.ReportHumanProblemCommand.Execute(null);

        var outcome = await taskPromise;
        Assert.Equal(HumanTaskOutcomeStatus.ProblemReported, outcome.Status);
        Assert.Equal("La finestra copre il menu principale.", outcome.UserNotes);
        Assert.False(vm.IsHumanTaskActive);
    }

    [Fact]
    public async Task MainWindowViewModel_ComandiTab_LoadsAddsAndRemovesTargetControls()
    {
        using var job = new WindowsJobObject();
        var locator = new Win32WindowLocator();
        var embedder = new Win32WindowEmbedder();
        using var controller = new TargetHostController(job, locator, embedder);
        var store = new InMemoryControlProfileStore();
        using var vm = new MainWindowViewModel(controller, new NoOpVisionSensorClient(), store);

        // Initially populated with built-in base controls
        Assert.Equal(3, vm.ControlActions.Count);

        string tempDir = Path.Combine(Path.GetTempPath(), "Candied_CtrlTab_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string fakeExe = Path.Combine(tempDir, "TestGame.exe");
            File.WriteAllText(fakeExe, "MZ");

            await vm.SelectTargetAsync(fakeExe);
            Assert.Equal("TestGame", vm.TargetName);

            vm.NewControlActionName = "Apri Inventario";
            vm.NewControlBindingValue = "I";
            Assert.True(vm.CanAddControlAction);

            await vm.AddCustomControlActionAsync();
            Assert.Single(vm.ControlActions);
            Assert.Equal("ApriInventario", vm.ControlActions[0].ActionName);
            Assert.Equal("Apri Inventario", vm.ControlActions[0].DisplayName);
            Assert.Equal("utente", vm.ControlActions[0].SourceBadge);
            Assert.Contains("I", vm.ControlActions[0].BindingsSummary, StringComparison.Ordinal);

            await vm.RemoveControlActionAsync("ApriInventario");
            Assert.Equal(3, vm.ControlActions.Count);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Fact]
    public void StudioLogEntry_ClassifiesSeverityAndFiltersAccurately()
    {
        var now = new DateTime(2026, 11, 26, 18, 30, 0);
        var errEntry = StudioLogEntry.Create("[Error  : Runtime] NullReferenceException", now);
        var sensorEntry = StudioLogEntry.Create("[SensorBridge] Handshake v2.0.0 riuscito", now);

        Assert.Equal("Error", errEntry.Level);
        Assert.True(errEntry.IsWarningOrError);
        Assert.Equal("Bridge", sensorEntry.Level);
        Assert.False(sensorEntry.IsWarningOrError);
        Assert.True(errEntry.MatchesFilter("NullReference", onlyWarningsAndErrors: true));
    }

    [Fact]
    public void FrameRingBuffer_RecordsAndSamplesRecentWindowFramesCleanly()
    {
        using var job = new WindowsJobObject();
        var locator = new Win32WindowLocator();
        var embedder = new Win32WindowEmbedder();
        using var controller = new TargetHostController(job, locator, embedder);
        using var ring = new FrameRingBuffer(controller);

        byte[] samplePng = new byte[] { 1, 2, 3, 4 };
        for (int i = 0; i < 8; i++)
        {
            ring.RecordFrame(samplePng);
        }

        var sampled = ring.SampleRecentFrames(durationMs: 3000, desiredCount: 4);
        Assert.Equal(4, sampled.Count);
        Assert.StartsWith("#1 ", sampled[0].Label, StringComparison.Ordinal);
        Assert.EndsWith("0.0S", sampled[^1].Label, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1264.0, 564.0)]
    [InlineData(949.0, 531.0)]
    public void ViewportCalculator_150PercentDpi_SidebarToggleMaintainsExactEven16By9Pixels(
        double availDipW,
        double availDipH)
    {
        const double dpiScale = 1.5;
        var (dipW, dipH, pxW, pxH) = ViewportCalculator.CalculateStageViewport(
            availDipW,
            availDipH,
            dpiScale,
            dpiScale,
            "auto_16_9",
            1920,
            1080);

        Assert.Equal(0, pxW & 1);
        Assert.Equal(0, pxH & 1);
        Assert.InRange(Math.Abs(((double)pxW / pxH) - (16.0 / 9.0)), 0.0, 0.02);
        Assert.Equal(pxW / dpiScale, dipW, 5);
        Assert.Equal(pxH / dpiScale, dipH, 5);
    }

    [Fact]
    public void NativeViewportShim_Binaries_ExistAndAreValidPeForBothArchitectures()
    {
        string? shim64 = Win32ProcessLauncher.ResolveNativeShimBinary("Candied.ViewportShim64.dll");
        string? shim32 = Win32ProcessLauncher.ResolveNativeShimBinary("Candied.ViewportShim32.dll");

        Assert.False(string.IsNullOrWhiteSpace(shim64));
        Assert.False(string.IsNullOrWhiteSpace(shim32));
        Assert.True(File.Exists(shim64));
        Assert.True(File.Exists(shim32));

        var info64 = new FileInfo(shim64!);
        var info32 = new FileInfo(shim32!);
        Assert.True(info64.Length > 16 * 1024);
        Assert.True(info32.Length > 16 * 1024);

        byte[] header64 = File.ReadAllBytes(shim64!);
        byte[] header32 = File.ReadAllBytes(shim32!);
        Assert.Equal((byte)'M', header64[0]);
        Assert.Equal((byte)'Z', header64[1]);
        Assert.Equal((byte)'M', header32[0]);
        Assert.Equal((byte)'Z', header32[1]);
    }

    private sealed class RecordingSensorClient : IVisionSensorClient
    {
        public List<(int Width, int Height)> ResizeCalls { get; } = new();

        public Task<Result<VisionHelloDto, VisionError>> GetHelloAsync(string baseUrl, string token, CancellationToken ct = default) =>
            Task.FromResult(Result.Fail<VisionHelloDto, VisionError>(new VisionError("OFFLINE", "Offline", string.Empty)));

        public Task<Result<VisionCapabilitiesDto, VisionError>> GetCapabilitiesAsync(string baseUrl, string token, CancellationToken ct = default) =>
            Task.FromResult(Result.Fail<VisionCapabilitiesDto, VisionError>(new VisionError("OFFLINE", "Offline", string.Empty)));

        public Task<Result<VisionFrame, VisionError>> CaptureScreenshotAsync(string baseUrl, string token, CancellationToken ct = default) =>
            Task.FromResult(Result.Fail<VisionFrame, VisionError>(new VisionError("OFFLINE", "Offline", string.Empty)));

        public Task<Result<IReadOnlyList<VisionUiElementDto>, VisionError>> GetUiElementsAsync(string baseUrl, string token, CancellationToken ct = default) =>
            Task.FromResult(Result.Fail<IReadOnlyList<VisionUiElementDto>, VisionError>(new VisionError("OFFLINE", "Offline", string.Empty)));

        public Task<Result<VisionInputResponse, VisionError>> SendInputAsync(string baseUrl, string token, VisionInputRequest request, CancellationToken ct = default) =>
            Task.FromResult(Result.Fail<VisionInputResponse, VisionError>(new VisionError("OFFLINE", "Offline", string.Empty)));

        public Task<Result<VisionWaitIdleResponse, VisionError>> WaitForIdleAsync(string baseUrl, string token, int maxFrames = 10, int timeoutMs = 5000, CancellationToken ct = default) =>
            Task.FromResult(Result.Fail<VisionWaitIdleResponse, VisionError>(new VisionError("OFFLINE", "Offline", string.Empty)));

        public Task<Result<VisionResizeResponse, VisionError>> ResizeAsync(string baseUrl, string token, int width, int height, CancellationToken ct = default)
        {
            ResizeCalls.Add((width, height));
            return Task.FromResult(Result.Ok<VisionResizeResponse, VisionError>(new VisionResizeResponse
            {
                Success = true,
                ScreenWidth = width,
                ScreenHeight = height
            }));
        }

        public Task<Result<VisionSceneInfoDto, VisionError>> GetSceneInfoAsync(string baseUrl, string token, CancellationToken ct = default) =>
            Task.FromResult(Result.Fail<VisionSceneInfoDto, VisionError>(new VisionError("OFFLINE", "Offline", string.Empty)));

        public Task<Result<VisionSceneGraphResponse, VisionError>> InspectSceneAsync(string baseUrl, string token, SceneGraphQuery? query = null, CancellationToken ct = default) =>
            Task.FromResult(Result.Fail<VisionSceneGraphResponse, VisionError>(new VisionError("OFFLINE", "Offline", string.Empty)));

        public Task<Result<VisionRuntimeAssetsResponse, VisionError>> InspectRuntimeAssetsAsync(string baseUrl, string token, RuntimeAssetsQuery? query = null, CancellationToken ct = default) =>
            Task.FromResult(Result.Fail<VisionRuntimeAssetsResponse, VisionError>(new VisionError("OFFLINE", "Offline", string.Empty)));
    }

    private sealed class NoOpVisionSensorClient : IVisionSensorClient
    {
        public Task<Result<VisionHelloDto, VisionError>> GetHelloAsync(string baseUrl, string token, CancellationToken ct = default) =>
            Task.FromResult(Result.Fail<VisionHelloDto, VisionError>(new VisionError("OFFLINE", "Offline", string.Empty)));

        public Task<Result<VisionCapabilitiesDto, VisionError>> GetCapabilitiesAsync(string baseUrl, string token, CancellationToken ct = default) =>
            Task.FromResult(Result.Fail<VisionCapabilitiesDto, VisionError>(new VisionError("OFFLINE", "Offline", string.Empty)));

        public Task<Result<VisionFrame, VisionError>> CaptureScreenshotAsync(string baseUrl, string token, CancellationToken ct = default) =>
            Task.FromResult(Result.Fail<VisionFrame, VisionError>(new VisionError("OFFLINE", "Offline", string.Empty)));

        public Task<Result<IReadOnlyList<VisionUiElementDto>, VisionError>> GetUiElementsAsync(string baseUrl, string token, CancellationToken ct = default) =>
            Task.FromResult(Result.Fail<IReadOnlyList<VisionUiElementDto>, VisionError>(new VisionError("OFFLINE", "Offline", string.Empty)));

        public Task<Result<VisionInputResponse, VisionError>> SendInputAsync(string baseUrl, string token, VisionInputRequest request, CancellationToken ct = default) =>
            Task.FromResult(Result.Fail<VisionInputResponse, VisionError>(new VisionError("OFFLINE", "Offline", string.Empty)));

        public Task<Result<VisionWaitIdleResponse, VisionError>> WaitForIdleAsync(string baseUrl, string token, int maxFrames = 10, int timeoutMs = 5000, CancellationToken ct = default) =>
            Task.FromResult(Result.Fail<VisionWaitIdleResponse, VisionError>(new VisionError("OFFLINE", "Offline", string.Empty)));

        public Task<Result<VisionResizeResponse, VisionError>> ResizeAsync(string baseUrl, string token, int width, int height, CancellationToken ct = default) =>
            Task.FromResult(Result.Fail<VisionResizeResponse, VisionError>(new VisionError("OFFLINE", "Offline", string.Empty)));

        public Task<Result<VisionSceneInfoDto, VisionError>> GetSceneInfoAsync(string baseUrl, string token, CancellationToken ct = default) =>
            Task.FromResult(Result.Fail<VisionSceneInfoDto, VisionError>(new VisionError("OFFLINE", "Offline", string.Empty)));

        public Task<Result<VisionSceneGraphResponse, VisionError>> InspectSceneAsync(string baseUrl, string token, SceneGraphQuery? query = null, CancellationToken ct = default) =>
            Task.FromResult(Result.Fail<VisionSceneGraphResponse, VisionError>(new VisionError("OFFLINE", "Offline", string.Empty)));

        public Task<Result<VisionRuntimeAssetsResponse, VisionError>> InspectRuntimeAssetsAsync(string baseUrl, string token, RuntimeAssetsQuery? query = null, CancellationToken ct = default) =>
            Task.FromResult(Result.Fail<VisionRuntimeAssetsResponse, VisionError>(new VisionError("OFFLINE", "Offline", string.Empty)));
    }

    private sealed class InMemoryControlProfileStore : IGameControlProfileStore
    {
        private GameControlProfile? _stored;

        public Task<GameControlProfile?> LoadProfileAsync(string profileFilePath, CancellationToken ct = default) =>
            Task.FromResult(_stored);

        public Task SaveProfileAsync(string profileFilePath, GameControlProfile profile, CancellationToken ct = default)
        {
            _stored = profile;
            return Task.CompletedTask;
        }

        public Task<GameControlProfile> MergeAndSaveActionsAsync(
            string profileFilePath,
            string targetId,
            string targetName,
            IReadOnlyList<ControlActionEntry> incomingActions,
            bool overwriteHigherPrioritySources = false,
            CancellationToken ct = default)
        {
            var list = _stored != null
                ? _stored.Actions.Where(a => incomingActions.All(inc => !string.Equals(inc.ActionName, a.ActionName, StringComparison.OrdinalIgnoreCase))).ToList()
                : new List<ControlActionEntry>();
            list.AddRange(incomingActions);
            _stored = new GameControlProfile(targetId, targetName, DateTimeOffset.UtcNow, list);
            return Task.FromResult(_stored);
        }
    }
}
#endif
