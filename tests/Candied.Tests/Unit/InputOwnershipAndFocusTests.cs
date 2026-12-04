#if WINDOWS
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Candied.Primitives;
using Candied.Studio.Native;
using Candied.Studio.Services;
using Candied.Studio.ViewModels;
using Candied.Vision.Models;
using Candied.Vision.Ports;
using Candied.Vision.Protocol;
using Xunit;

namespace Candied.Tests.Unit;

public sealed class InputOwnershipAndFocusTests
{
    [Fact]
    public void InputOwnershipPolicy_ResolvesInitialMode_AgentDispatchPermission_AndShimFlags()
    {
        Assert.Equal(InputOwnershipMode.Human, InputOwnershipPolicy.ResolveInitialMode(launchedByAgent: false));
        Assert.Equal(InputOwnershipMode.Agent, InputOwnershipPolicy.ResolveInitialMode(launchedByAgent: true));

        Assert.True(InputOwnershipPolicy.CanAgentDispatchInput(InputOwnershipMode.Agent, isHumanTaskActive: false));
        Assert.False(InputOwnershipPolicy.CanAgentDispatchInput(InputOwnershipMode.Human, isHumanTaskActive: false));
        Assert.False(InputOwnershipPolicy.CanAgentDispatchInput(InputOwnershipMode.Agent, isHumanTaskActive: true));
        Assert.False(InputOwnershipPolicy.CanAgentDispatchInput(InputOwnershipMode.Human, isHumanTaskActive: true));

        Assert.Equal(
            InputOwnershipPolicy.ShimFlagHumanActive,
            InputOwnershipPolicy.ComputeShimInputFlags(InputOwnershipMode.Human, isStudioForeground: true, isStageFocused: true));
        Assert.Equal(
            0,
            InputOwnershipPolicy.ComputeShimInputFlags(InputOwnershipMode.Human, isStudioForeground: true, isStageFocused: false));
        Assert.Equal(
            0,
            InputOwnershipPolicy.ComputeShimInputFlags(InputOwnershipMode.Human, isStudioForeground: false, isStageFocused: true));
        Assert.Equal(
            InputOwnershipPolicy.ShimFlagAgentMode,
            InputOwnershipPolicy.ComputeShimInputFlags(InputOwnershipMode.Agent, isStudioForeground: true, isStageFocused: false));
        Assert.Equal(
            InputOwnershipPolicy.ShimFlagAgentMode,
            InputOwnershipPolicy.ComputeShimInputFlags(InputOwnershipMode.Agent, isStudioForeground: false, isStageFocused: false));
    }

    [Fact]
    public void CtrlAltReleaseChordDetector_TriggersOnlyOnCleanLeftCtrlAlt_AndIgnoresAltGrOrOtherKeys()
    {
        var detector = new CtrlAltReleaseChordDetector();

        // Clean Left Ctrl + Left Alt press then lift -> triggers once
        Assert.False(detector.Update(leftCtrlDown: true, leftAltDown: false, rightAltDown: false, anyOtherKeyDown: false));
        Assert.False(detector.Update(leftCtrlDown: true, leftAltDown: true, rightAltDown: false, anyOtherKeyDown: false));
        Assert.True(detector.Update(leftCtrlDown: false, leftAltDown: true, rightAltDown: false, anyOtherKeyDown: false));
        Assert.False(detector.Update(leftCtrlDown: false, leftAltDown: false, rightAltDown: false, anyOtherKeyDown: false));

        // Right Alt (AltGr) -> never triggers (protects Italian @, #, [, ])
        Assert.False(detector.Update(leftCtrlDown: true, leftAltDown: false, rightAltDown: true, anyOtherKeyDown: false));
        Assert.False(detector.Update(leftCtrlDown: true, leftAltDown: true, rightAltDown: true, anyOtherKeyDown: false));
        Assert.False(detector.Update(leftCtrlDown: false, leftAltDown: false, rightAltDown: false, anyOtherKeyDown: false));

        // Left Ctrl + Left Alt + Del / letter -> cancelled
        Assert.False(detector.Update(leftCtrlDown: true, leftAltDown: true, rightAltDown: false, anyOtherKeyDown: false));
        Assert.False(detector.Update(leftCtrlDown: true, leftAltDown: true, rightAltDown: false, anyOtherKeyDown: true));
        Assert.False(detector.Update(leftCtrlDown: false, leftAltDown: false, rightAltDown: false, anyOtherKeyDown: false));
    }

    [Fact]
    public void ViewportShimSession_UpdateInputFlags_RoundTripsThroughSharedMemory()
    {
        int syntheticPid = 920_000 + (Environment.ProcessId % 50_000);
        using var session = ViewportShimSession.TryCreate(syntheticPid, 1920, 1080);
        Assert.NotNull(session);

        Assert.Equal(InputOwnershipPolicy.ShimFlagHumanActive, session.InputFlags);

        session.UpdateInputFlags(InputOwnershipPolicy.ShimFlagAgentMode);
        Assert.Equal(InputOwnershipPolicy.ShimFlagAgentMode, session.InputFlags);

        session.UpdateInputFlags(0);
        Assert.Equal(0, session.InputFlags);

        session.UpdateInputFlags(InputOwnershipPolicy.ShimFlagHumanActive);
        Assert.Equal(InputOwnershipPolicy.ShimFlagHumanActive, session.InputFlags);
    }

    [Fact]
    public async Task MainWindowViewModel_ExecuteHumanTaskAsync_SwitchesToHumanDuringTaskAndRestoresAgentOnSubmit()
    {
        using var job = new WindowsJobObject();
        var locator = new Win32WindowLocator();
        var embedder = new Win32WindowEmbedder();
        using var controller = new TargetHostController(job, locator, embedder);
        var sensor = new FakeVisionSensorClient();
        using var vm = new MainWindowViewModel(controller, sensor);

        await vm.SetInputModeAsync(InputOwnershipMode.Agent, focusGameStageIfHuman: false);
        Assert.Equal(InputOwnershipMode.Agent, vm.InputMode);

        var taskPromise = vm.ExecuteHumanTaskAsync(new HumanTaskRequest(
            Title: "Test controllo",
            Instructions: "Verifica che il gioco torni ad Agente al termine.",
            TimeoutSeconds: 30,
            AutoCaptureOnComplete: false));

        Assert.Equal(InputOwnershipMode.Human, vm.InputMode);
        Assert.True(vm.IsHumanTaskActive);

        vm.CompleteHumanTaskCommand.Execute(null);
        var result = await taskPromise;

        Assert.Equal(HumanTaskOutcomeStatus.Completed, result.Status);
        Assert.False(vm.IsHumanTaskActive);
        Assert.Equal(InputOwnershipMode.Agent, vm.InputMode);
    }

    [Fact]
    public void ScreenshotHotkeyDetector_F12TriggersOncePerPressWithCooldown_AndResetsCleanly()
    {
        var detector = new ScreenshotHotkeyDetector(cooldownMs: 400);

        Assert.False(detector.Update(isKeyDown: false, nowTickMs: 1000));
        Assert.True(detector.Update(isKeyDown: true, nowTickMs: 1000));
        // Holding key down does not re-trigger
        Assert.False(detector.Update(isKeyDown: true, nowTickMs: 1050));
        Assert.False(detector.Update(isKeyDown: false, nowTickMs: 1100));
        // Re-pressing inside cooldown window is debounced
        Assert.False(detector.Update(isKeyDown: true, nowTickMs: 1250));
        Assert.False(detector.Update(isKeyDown: false, nowTickMs: 1300));
        // Re-pressing after cooldown window triggers again
        Assert.True(detector.Update(isKeyDown: true, nowTickMs: 1450));

        detector.Reset();
        Assert.True(detector.Update(isKeyDown: true, nowTickMs: 2000));
    }

    [Fact]
    public async Task MainWindowViewModel_ExecuteHumanTaskAsync_ChunkExpiresReturnsWaitingWithoutClosingCard_AndResumesWithRequestId()
    {
        using var job = new WindowsJobObject();
        var locator = new Win32WindowLocator();
        var embedder = new Win32WindowEmbedder();
        using var controller = new TargetHostController(job, locator, embedder);
        var sensor = new FakeVisionSensorClient();
        using var vm = new MainWindowViewModel(controller, sensor);

        var firstChunk = await vm.ExecuteHumanTaskAsync(new HumanTaskRequest(
            Title: "Test persistente",
            Instructions: "Prendi il tempo necessario.",
            TimeoutSeconds: 1,
            AutoCaptureOnComplete: false));

        // After WaitAsync timeout inside Studio, card MUST remain open and InputMode stays Human!
        Assert.Equal(HumanTaskOutcomeStatus.Waiting, firstChunk.Status);
        Assert.False(string.IsNullOrWhiteSpace(firstChunk.RequestId));
        Assert.True(vm.IsHumanTaskActive);
        Assert.Equal(InputOwnershipMode.Human, vm.InputMode);

        // Resume waiting with the same requestId and complete on user submit
        var resumedTask = vm.ExecuteHumanTaskAsync(new HumanTaskRequest(
            Title: "Test persistente",
            Instructions: "Prendi il tempo necessario.",
            TimeoutSeconds: 30,
            AutoCaptureOnComplete: false,
            RequestId: firstChunk.RequestId));

        vm.HumanTaskNotes = "Fatto con calma!";
        vm.CompleteHumanTaskCommand.Execute(null);
        var finalResult = await resumedTask;

        Assert.Equal(HumanTaskOutcomeStatus.Completed, finalResult.Status);
        Assert.Equal(firstChunk.RequestId, finalResult.RequestId);
        Assert.Equal("Fatto con calma!", finalResult.UserNotes);
        Assert.False(vm.IsHumanTaskActive);
        Assert.Equal(InputOwnershipMode.Agent, vm.InputMode);
    }

    private sealed class FakeVisionSensorClient : IVisionSensorClient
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
}
#endif
