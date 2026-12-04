using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Candied.Primitives;
using Candied.Studio.Native;
using Candied.Vision.Controls;
using Candied.Vision.Hosting;
using Candied.Vision.Models;
using Candied.Vision.Protocol;

namespace Candied.Studio.Services;

internal sealed class TargetHostController : ITargetHostController
{
    public const int DefaultTargetWidth = 1920;
    public const int DefaultTargetHeight = 1080;

    private readonly IWindowsJobObject _jobObject;
    private readonly IWindowLocator _locator;
    private readonly IWindowEmbedder _embedder;

    private Process? _process;
    private ViewportShimSession? _shimSession;
    private WindowLaunchSpec? _activeSpec;
    private CancellationTokenSource? _logCts;
    private CancellationTokenSource? _boundsCts;
    private volatile bool _isStopping;
    private volatile bool _isUserResizing;
    private bool _isDisposed;
    private IntPtr _containerHwnd = IntPtr.Zero;
    private int _lastPanelWidth;
    private int _lastPanelHeight;
    private int _lastTargetWidth;
    private int _lastTargetHeight;
    private int _lastInputFlags = InputOwnershipPolicy.ShimFlagHumanActive;

    public WindowLaunchSpec? ActiveSpec => _activeSpec;
    public string? CurrentTargetPath => _activeSpec?.TargetPath;
    public string? CurrentRunnerPath => _activeSpec?.RunnerPath;
    public string? CurrentTargetName => _activeSpec?.TargetName;
    public bool IsRunning => _process != null && !_process.HasExited;
    public bool IsVirtualViewportActive => _shimSession is { IsDxgiHooked: true };

    public bool IsUserResizing
    {
        get => _isUserResizing;
        set => _isUserResizing = value;
    }

    public int? ActiveTargetProcessId => _process != null && !_process.HasExited ? _process.Id : null;
    public IntPtr EmbeddedTargetHwnd { get; private set; } = IntPtr.Zero;
    public string EmbeddingMode { get; private set; } = "Inattivo";
    public int? ActiveSensorPort { get; private set; }
    public string? ActiveSensorToken { get; private set; }
    public string? ActiveSensorBaseUrl => ActiveSensorPort.HasValue ? $"http://127.0.0.1:{ActiveSensorPort.Value}" : null;

    public int TargetWidth => _lastTargetWidth > 0 ? _lastTargetWidth : DefaultTargetWidth;
    public int TargetHeight => _lastTargetHeight > 0 ? _lastTargetHeight : DefaultTargetHeight;
    public int LastPanelWidth => _lastPanelWidth;
    public int LastPanelHeight => _lastPanelHeight;

    public event Action<string>? StatusChanged;
    public event Action<string>? LogReceived;
    public event Action<int>? ProcessExited;

    public TargetHostController(
        IWindowsJobObject jobObject,
        IWindowLocator locator,
        IWindowEmbedder embedder)
    {
        _jobObject = jobObject ?? throw new ArgumentNullException(nameof(jobObject));
        _locator = locator ?? throw new ArgumentNullException(nameof(locator));
        _embedder = embedder ?? throw new ArgumentNullException(nameof(embedder));
    }

    public static int GetAvailableTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    public Result<WindowLaunchSpec, string> SelectTarget(
        string targetPath,
        string? runnerPath = null,
        string? extraArguments = null)
    {
        var specRes = WindowLaunchProfileBuilder.Build(targetPath, runnerPath, extraArguments);
        if (specRes.IsFailure)
        {
            return specRes;
        }

        SelectLaunchSpec(specRes.Value);
        return specRes;
    }

    public void SelectLaunchSpec(WindowLaunchSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        _activeSpec = spec;
        StatusChanged?.Invoke($"Pronto · {spec.TargetName}");
    }

    public async Task<bool> LaunchAsync(
        IntPtr containerHwnd,
        int containerPixelWidth,
        int containerPixelHeight,
        CancellationToken ct = default)
    {
        if (_activeSpec == null)
        {
            StatusChanged?.Invoke("Seleziona un eseguibile per avviare.");
            return false;
        }

        if (IsRunning)
        {
            StatusChanged?.Invoke($"In esecuzione · {_activeSpec.TargetName}");
            return false;
        }

        if (containerHwnd == IntPtr.Zero)
        {
            StatusChanged?.Invoke("Contenitore finestra non inizializzato.");
            return false;
        }

        string exeToLaunch = !string.IsNullOrWhiteSpace(_activeSpec.RunnerPath)
            ? _activeSpec.RunnerPath!
            : _activeSpec.TargetPath;

        if (!File.Exists(exeToLaunch))
        {
            StatusChanged?.Invoke($"File non trovato: {exeToLaunch}");
            return false;
        }

        _isStopping = false;
        _containerHwnd = containerHwnd;

        var (exactW, exactH) = ResolveContainerClientPixels(containerHwnd, containerPixelWidth, containerPixelHeight);
        _lastPanelWidth = exactW;
        _lastPanelHeight = exactH;

        int virtualW = _lastTargetWidth >= 320
            ? (_lastTargetWidth & ~1)
            : (_activeSpec.TargetWidth >= 320 ? (_activeSpec.TargetWidth & ~1) : DefaultTargetWidth);
        int virtualH = _lastTargetHeight >= 180
            ? (_lastTargetHeight & ~1)
            : (_activeSpec.TargetHeight >= 180 ? (_activeSpec.TargetHeight & ~1) : DefaultTargetHeight);
        _lastTargetWidth = virtualW;
        _lastTargetHeight = virtualH;

        string args = WindowLaunchProfileBuilder.BuildEffectiveArguments(_activeSpec, containerHwnd, virtualW, virtualH);

        int port = GetAvailableTcpPort();
        string token = RandomNumberGenerator.GetHexString(32, lowercase: true);
        ActiveSensorPort = port;
        ActiveSensorToken = token;

        StatusChanged?.Invoke($"Avvio di {_activeSpec.TargetName}...");
        LogReceived?.Invoke($"[Host] Avvio ({virtualW}×{virtualH}): {exeToLaunch} {args}".Trim());
        LogReceived?.Invoke($"[Host] Canale sensore su 127.0.0.1:{port}");

        string workingDir = _activeSpec.WorkingDirectory ?? Path.GetDirectoryName(exeToLaunch) ?? Directory.GetCurrentDirectory();
        var extraEnv = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["CANDIED_PORT"] = port.ToString(CultureInfo.InvariantCulture),
            ["CANDIED_TOKEN"] = token
        };

        string? logPath = _activeSpec.LogFilePath;
        DateTime? preLaunchLogWriteUtc = (!string.IsNullOrWhiteSpace(logPath) && File.Exists(logPath))
            ? File.GetLastWriteTimeUtc(logPath)
            : null;
        long preLaunchLogLength = (!string.IsNullOrWhiteSpace(logPath) && File.Exists(logPath))
            ? new FileInfo(logPath).Length
            : -1;

        try
        {
            DisposeShimSession();
            var launchRes = Win32ProcessLauncher.LaunchWithVirtualViewport(
                exeToLaunch,
                args,
                workingDir,
                extraEnv,
                _jobObject,
                virtualW,
                virtualH,
                msg => LogReceived?.Invoke(msg));

            if (launchRes.Process == null)
            {
                StatusChanged?.Invoke("Impossibile avviare il processo.");
                if (!string.IsNullOrWhiteSpace(launchRes.ErrorMessage))
                {
                    LogReceived?.Invoke($"[Host] {launchRes.ErrorMessage}");
                }
                return false;
            }

            _process = launchRes.Process;
            _shimSession = launchRes.ShimSession;
            _shimSession?.UpdateInputFlags(_lastInputFlags);
            _process.EnableRaisingEvents = true;
            _process.Exited += OnProcessExited;

            StartLogMonitoring(logPath, preLaunchLogWriteUtc, preLaunchLogLength);

            if (launchRes.ShimInjected)
            {
                LogReceived?.Invoke($"[Host] Viewport virtuale iniettato ({virtualW}×{virtualH}).");
            }

            bool hasHint = !string.IsNullOrWhiteSpace(_activeSpec.WindowClassHint);
            IntPtr discoveredHwnd = IntPtr.Zero;
            bool isNativeChild = false;

            var discoveryStopwatch = Stopwatch.StartNew();
            while (discoveryStopwatch.ElapsedMilliseconds < 20000 && !ct.IsCancellationRequested)
            {
                if (_process.HasExited)
                {
                    break;
                }

                IntPtr childMatch = _locator.FindChildWindow(containerHwnd, _activeSpec.WindowClassHint, strictHintMatch: hasHint);
                if (childMatch != IntPtr.Zero)
                {
                    discoveredHwnd = childMatch;
                    isNativeChild = true;
                    break;
                }

                IntPtr dxgiMatch = ResolveUsableDxgiWindow(containerHwnd);
                if (dxgiMatch != IntPtr.Zero)
                {
                    discoveredHwnd = dxgiMatch;
                    isNativeChild = Win32Native.GetAncestor(dxgiMatch, Win32Native.GA_PARENT) == containerHwnd;
                    break;
                }

                bool strictHint = hasHint && discoveryStopwatch.ElapsedMilliseconds < 14000;
                IntPtr procMatch = _locator.FindWindowForProcessTree(_process.Id, _activeSpec.WindowClassHint, strictHintMatch: strictHint);
                if (procMatch != IntPtr.Zero)
                {
                    discoveredHwnd = procMatch;
                    isNativeChild = Win32Native.GetAncestor(procMatch, Win32Native.GA_PARENT) == containerHwnd;
                    break;
                }

                if (discoveryStopwatch.ElapsedMilliseconds >= 2000 && discoveryStopwatch.ElapsedMilliseconds < 2200)
                {
                    StatusChanged?.Invoke($"Collegamento finestra di {_activeSpec.TargetName}...");
                }

                await Task.Delay(150, ct).ConfigureAwait(false);
            }

            var (curW, curH) = ResolveContainerClientPixels(containerHwnd, exactW, exactH);

            if (discoveredHwnd != IntPtr.Zero)
            {
                _shimSession?.UpdateTargetHwnd(discoveredHwnd);
                bool embedded = _embedder.EmbedWindow(discoveredHwnd, containerHwnd, curW, curH);
                if (!isNativeChild && !embedded)
                {
                    StatusChanged?.Invoke("Impossibile incorporare la finestra del processo.");
                    LogReceived?.Invoke("[Host] Errore: SetParent non riuscito.");
                    return false;
                }

                EmbeddedTargetHwnd = discoveredHwnd;
                EmbeddingMode = _shimSession?.IsDxgiHooked == true
                    ? $"GPU {virtualW}×{virtualH}"
                    : (launchRes.ShimInjected
                        ? (isNativeChild ? "Nativo (GPU)" : "Incorporato (GPU)")
                        : (isNativeChild ? "Nativo" : "Incorporato"));
                StatusChanged?.Invoke($"In esecuzione · {_activeSpec.TargetName}");
                LogReceived?.Invoke(isNativeChild
                    ? $"[Host] Finestra collegata in modalità nativa (HWND {discoveredHwnd})."
                    : $"[Host] Finestra incorporata (HWND {discoveredHwnd}).");
            }
            else
            {
                StatusChanged?.Invoke("Nessuna finestra grafica rilevata per il processo.");
                LogReceived?.Invoke("[Host] Timeout ricerca finestra processo.");
                return false;
            }

            var (finalW, finalH) = ResolveContainerClientPixels(containerHwnd, curW, curH);
            Resize(finalW, finalH);
            Win32Native.EnsureWindowActiveWithoutStealingCursor(EmbeddedTargetHwnd);
            StartBoundsStabilizationLoop();

            return true;
        }
        catch (Exception ex)
        {
            StatusChanged?.Invoke($"Errore avvio: {ex.Message}");
            LogReceived?.Invoke($"[Host] Eccezione avvio: {ex}");
            return false;
        }
    }

    public async Task StopAsync()
    {
        _isStopping = true;
        StopBoundsStabilizationLoop();
        StopLogMonitoring();

        if (_process == null)
        {
            return;
        }

        try
        {
            StatusChanged?.Invoke("Arresto in corso...");
            if (!_process.HasExited)
            {
                try
                {
                    _process.CloseMainWindow();
                    bool exited = _process.WaitForExit(2500);
                    if (!exited)
                    {
                        _process.Kill(true);
                    }
                }
                catch
                {
                    try
                    {
                        _process.Kill(true);
                    }
                    catch
                    {
                    }
                }
            }
        }
        finally
        {
            DisposeShimSession();
            EmbeddedTargetHwnd = IntPtr.Zero;
            _containerHwnd = IntPtr.Zero;
            EmbeddingMode = "Inattivo";
            ActiveSensorPort = null;
            ActiveSensorToken = null;
            _process = null;
            StatusChanged?.Invoke("Inattivo");
            LogReceived?.Invoke("[Host] Processo arrestato.");
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    public async Task<bool> RestartAsync(
        IntPtr containerHwnd,
        int containerPixelWidth,
        int containerPixelHeight,
        CancellationToken ct = default)
    {
        await StopAsync().ConfigureAwait(false);
        await Task.Delay(400, ct).ConfigureAwait(false);
        return await LaunchAsync(containerHwnd, containerPixelWidth, containerPixelHeight, ct).ConfigureAwait(false);
    }

    public void SetInternalResolution(int virtualWidth, int virtualHeight)
    {
        if (virtualWidth < 320 || virtualHeight < 180)
        {
            return;
        }

        int evenW = Math.Clamp(virtualWidth & ~1, 320, 2560);
        int evenH = Math.Clamp(virtualHeight & ~1, 180, 1440);
        _lastTargetWidth = evenW;
        _lastTargetHeight = evenH;
        _shimSession?.UpdateVirtualResolution(evenW, evenH);

        if (_shimSession is { IsDxgiHooked: true })
        {
            EmbeddingMode = $"GPU {evenW}×{evenH}";
        }
    }

    public void UpdateInputState(InputOwnershipMode mode, bool isStudioForeground, bool isStageFocused)
    {
        int flags = InputOwnershipPolicy.ComputeShimInputFlags(mode, isStudioForeground, isStageFocused);
        _lastInputFlags = flags;
        _shimSession?.UpdateInputFlags(flags);
    }

    public void Resize(int containerPixelWidth, int containerPixelHeight)
    {
        Resize(containerPixelWidth, containerPixelHeight, 0, 0);
    }

    public void Resize(int containerPixelWidth, int containerPixelHeight, int targetWidth, int targetHeight)
    {
        int w = Math.Max(1, containerPixelWidth);
        int h = Math.Max(1, containerPixelHeight);
        if (_containerHwnd != IntPtr.Zero && Win32Native.GetClientRect(_containerHwnd, out var rect))
        {
            int cw = rect.Right - rect.Left;
            int ch = rect.Bottom - rect.Top;
            if (cw > 0 && ch > 0)
            {
                w = cw;
                h = ch;
            }
        }

        _lastPanelWidth = w;
        _lastPanelHeight = h;

        if (targetWidth >= 320 && targetHeight >= 180)
        {
            SetInternalResolution(targetWidth, targetHeight);
        }

        if (EmbeddedTargetHwnd != IntPtr.Zero)
        {
            if (_isUserResizing && !IsVirtualViewportActive)
            {
                return;
            }

            _ = _embedder.ResizeEmbeddedWindow(EmbeddedTargetHwnd, 0, 0, w, h, synchronous: IsVirtualViewportActive);
        }
    }

    private static (int width, int height) ResolveContainerClientPixels(IntPtr containerHwnd, int fallbackWidth, int fallbackHeight)
    {
        if (containerHwnd != IntPtr.Zero && Win32Native.GetClientRect(containerHwnd, out var rect))
        {
            int cw = rect.Right - rect.Left;
            int ch = rect.Bottom - rect.Top;
            if (cw > 0 && ch > 0)
            {
                return (cw, ch);
            }
        }

        return (Math.Max(1, fallbackWidth), Math.Max(1, fallbackHeight));
    }

    public byte[] CaptureExternalScreenshot()
    {
        if (EmbeddedTargetHwnd == IntPtr.Zero)
        {
            return Array.Empty<byte>();
        }

        if (_shimSession is { IsDxgiHooked: true })
        {
            byte[] gpuBytes = _shimSession.TryCaptureGpuFramePng(timeoutMs: 220);
            if (gpuBytes.Length > 0)
            {
                return gpuBytes;
            }
        }

        byte[] bytes = Win32Native.CaptureWindowPng(EmbeddedTargetHwnd);
        if (bytes.Length == 0)
        {
            IntPtr parent = Win32Native.GetParent(EmbeddedTargetHwnd);
            if (parent != IntPtr.Zero)
            {
                bytes = Win32Native.CaptureWindowPng(parent);
            }
        }

        return bytes;
    }

    public VisionInputResponse DispatchBaseWindowInput(VisionInputRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (EmbeddedTargetHwnd == IntPtr.Zero)
        {
            return new VisionInputResponse
            {
                Success = false,
                Channel = request.Channel,
                Action = request.Action,
                Message = "No embedded target window is active."
            };
        }

        string channel = (request.Channel ?? VisionConstants.ChannelPointer).Trim().ToLowerInvariant();
        string action = (request.Action ?? "click").Trim().ToLowerInvariant();

        if (channel == VisionConstants.ChannelKeyboard)
        {
            if (!VirtualKeyMapper.TryResolveKeyVk(request.Key, out int vk))
            {
                return new VisionInputResponse
                {
                    Success = false,
                    Channel = VisionConstants.ChannelKeyboard,
                    Action = action,
                    Message = $"Unrecognized keyboard key '{request.Key}'."
                };
            }

            bool useSynthKey = _shimSession is { IsShimActive: true, IsSubclassed: true };
            bool ok = action switch
            {
                "down" => useSynthKey
                    ? Win32Native.SendSyntheticVirtualKeyState(EmbeddedTargetHwnd, vk, isDown: true)
                    : Win32Native.SendKeyState(EmbeddedTargetHwnd, vk, isDown: true),
                "up" => useSynthKey
                    ? Win32Native.SendSyntheticVirtualKeyState(EmbeddedTargetHwnd, vk, isDown: false)
                    : Win32Native.SendKeyState(EmbeddedTargetHwnd, vk, isDown: false),
                _ => useSynthKey
                    ? Win32Native.SendSyntheticVirtualKeyTap(EmbeddedTargetHwnd, vk, Math.Max(30, request.HoldFrames * 16))
                    : Win32Native.SendKeyTap(EmbeddedTargetHwnd, vk, Math.Max(30, request.HoldFrames * 16))
            };

            return new VisionInputResponse
            {
                Success = ok,
                Channel = VisionConstants.ChannelKeyboard,
                Action = action,
                Message = $"[BaseWindow] Win32 key '{request.Key}' (VK 0x{vk:X2}) {action} dispatched."
            };
        }

        if (channel == VisionConstants.ChannelGamepad)
        {
            if (!VirtualKeyMapper.TryResolveGamepadFallbackVk(request.GamepadButton, out int vk))
            {
                return new VisionInputResponse
                {
                    Success = false,
                    Channel = VisionConstants.ChannelGamepad,
                    Action = action,
                    Message = $"Gamepad button '{request.GamepadButton}' requires a Tier 2 sensor or keyboard mapping in controls.json."
                };
            }

            bool useSynthKey = _shimSession is { IsShimActive: true, IsSubclassed: true };
            bool ok = action switch
            {
                "down" => useSynthKey
                    ? Win32Native.SendSyntheticVirtualKeyState(EmbeddedTargetHwnd, vk, isDown: true)
                    : Win32Native.SendKeyState(EmbeddedTargetHwnd, vk, isDown: true),
                "up" => useSynthKey
                    ? Win32Native.SendSyntheticVirtualKeyState(EmbeddedTargetHwnd, vk, isDown: false)
                    : Win32Native.SendKeyState(EmbeddedTargetHwnd, vk, isDown: false),
                _ => useSynthKey
                    ? Win32Native.SendSyntheticVirtualKeyTap(EmbeddedTargetHwnd, vk, Math.Max(30, request.HoldFrames * 16))
                    : Win32Native.SendKeyTap(EmbeddedTargetHwnd, vk, Math.Max(30, request.HoldFrames * 16))
            };

            return new VisionInputResponse
            {
                Success = ok,
                Channel = VisionConstants.ChannelGamepad,
                Action = action,
                Message = $"[BaseWindow] Gamepad '{request.GamepadButton}' fallback key (VK 0x{vk:X2}) {action} dispatched."
            };
        }

        bool useVirtualCoords = _shimSession is { IsShimActive: true, IsDxgiHooked: true, IsSubclassed: true };
        int clientW;
        int clientH;
        if (useVirtualCoords)
        {
            clientW = Math.Max(1, TargetWidth);
            clientH = Math.Max(1, TargetHeight);
        }
        else
        {
            Win32Native.GetClientRect(EmbeddedTargetHwnd, out var clientRect);
            clientW = Math.Max(1, clientRect.Right - clientRect.Left);
            clientH = Math.Max(1, clientRect.Bottom - clientRect.Top);
        }

        int clientX = request.X.HasValue ? Math.Clamp((int)Math.Round(request.X.Value), 0, clientW - 1) : clientW / 2;
        int clientY = request.Y.HasValue ? Math.Clamp((int)Math.Round(request.Y.Value), 0, clientH - 1) : clientH / 2;

        if (useVirtualCoords)
        {
            if (action == "move")
            {
                Win32Native.SendSyntheticVirtualMouseMove(EmbeddedTargetHwnd, clientX, clientY);
            }
            else if (action == "down")
            {
                Win32Native.SendSyntheticVirtualMouseButtonState(EmbeddedTargetHwnd, clientX, clientY, request.Button, isDown: true);
            }
            else if (action == "up")
            {
                Win32Native.SendSyntheticVirtualMouseButtonState(EmbeddedTargetHwnd, clientX, clientY, request.Button, isDown: false);
            }
            else if (action != "isolate" && action != "release_isolation")
            {
                Win32Native.SendSyntheticVirtualMouseClick(EmbeddedTargetHwnd, clientX, clientY, request.Button, Math.Max(30, request.HoldFrames * 16));
            }
        }
        else
        {
            if (action == "move")
            {
                Win32Native.SendMouseMove(EmbeddedTargetHwnd, clientX, clientY);
            }
            else if (action == "down")
            {
                Win32Native.SendMouseButtonState(EmbeddedTargetHwnd, clientX, clientY, request.Button, isDown: true);
            }
            else if (action == "up")
            {
                Win32Native.SendMouseButtonState(EmbeddedTargetHwnd, clientX, clientY, request.Button, isDown: false);
            }
            else if (action != "isolate" && action != "release_isolation")
            {
                Win32Native.SendMouseClick(EmbeddedTargetHwnd, clientX, clientY, request.Button, Math.Max(30, request.HoldFrames * 16));
            }
        }

        return new VisionInputResponse
        {
            Success = true,
            Channel = VisionConstants.ChannelPointer,
            Action = action,
            HitPointX = clientX,
            HitPointY = clientY,
            Message = $"[BaseWindow] Win32 window message '{action}' dispatched at ({clientX}, {clientY}) (physical OS cursor untouched)."
        };
    }

    private void OnProcessExited(object? sender, EventArgs e)
    {
        int exitCode = -1;
        try
        {
            if (_process != null)
            {
                exitCode = _process.ExitCode;
            }
        }
        catch
        {
        }

        DisposeShimSession();
        EmbeddedTargetHwnd = IntPtr.Zero;
        EmbeddingMode = "Inattivo";
        ActiveSensorPort = null;
        ActiveSensorToken = null;
        _process = null;
        StopBoundsStabilizationLoop();
        StopLogMonitoring();

        bool isCrash = !_isStopping && exitCode != 0;
        string status = _isStopping
            ? "Arrestato"
            : (isCrash
                ? $"Terminato con errore (codice {exitCode})"
                : "Chiuso");

        StatusChanged?.Invoke(status);
        LogReceived?.Invoke($"[Host] Processo terminato (codice {exitCode}).");
        ProcessExited?.Invoke(exitCode);
    }

    private void StartLogMonitoring(string? logPath, DateTime? preLaunchLogWriteUtc, long preLaunchLogLength)
    {
        StopLogMonitoring();

        if (string.IsNullOrWhiteSpace(logPath))
        {
            return;
        }

        _logCts = new CancellationTokenSource();
        var token = _logCts.Token;

        _ = Task.Run(() => MonitorLogFileAsync(logPath, preLaunchLogWriteUtc, preLaunchLogLength, token), token);
    }

    internal async Task MonitorLogFileAsync(
        string logPath,
        DateTime? preLaunchLogWriteUtc,
        long preLaunchLogLength,
        CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(logPath))
        {
            return;
        }

        try
        {
            while (!token.IsCancellationRequested && !File.Exists(logPath))
            {
                await Task.Delay(150, token).ConfigureAwait(false);
            }

            if (token.IsCancellationRequested)
            {
                return;
            }

            bool readFromBeginning = !preLaunchLogWriteUtc.HasValue;
            if (!readFromBeginning && preLaunchLogWriteUtc.HasValue)
            {
                var waitSw = Stopwatch.StartNew();
                while (!token.IsCancellationRequested && waitSw.ElapsedMilliseconds < 3500)
                {
                    if (!File.Exists(logPath))
                    {
                        readFromBeginning = true;
                        break;
                    }

                    DateTime curWrite = File.GetLastWriteTimeUtc(logPath);
                    long curLen = new FileInfo(logPath).Length;
                    if (curWrite > preLaunchLogWriteUtc.Value || curLen < preLaunchLogLength)
                    {
                        readFromBeginning = true;
                        break;
                    }

                    await Task.Delay(120, token).ConfigureAwait(false);
                }
            }

            while (!token.IsCancellationRequested && !File.Exists(logPath))
            {
                await Task.Delay(100, token).ConfigureAwait(false);
            }

            if (token.IsCancellationRequested)
            {
                return;
            }

            using var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);

            if (!readFromBeginning)
            {
                fs.Seek(0, SeekOrigin.End);
            }

            while (!token.IsCancellationRequested)
            {
                if (fs.Length < fs.Position)
                {
                    fs.Seek(0, SeekOrigin.Begin);
                    reader.DiscardBufferedData();
                }

                var line = await reader.ReadLineAsync(token).ConfigureAwait(false);
                if (line != null)
                {
                    if (!string.IsNullOrWhiteSpace(line))
                    {
                        LogReceived?.Invoke(line);
                    }
                }
                else
                {
                    await Task.Delay(200, token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            LogReceived?.Invoke($"[Host] Errore lettura log: {ex.Message}");
        }
    }

    private void StopLogMonitoring()
    {
        if (_logCts != null)
        {
            _logCts.Cancel();
            _logCts.Dispose();
            _logCts = null;
        }
    }

    private void StartBoundsStabilizationLoop()
    {
        StopBoundsStabilizationLoop();
        _boundsCts = new CancellationTokenSource();
        var token = _boundsCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                while (!token.IsCancellationRequested && IsRunning)
                {
                    await Task.Delay(400, token).ConfigureAwait(false);
                    if (token.IsCancellationRequested || !IsRunning || _isUserResizing)
                    {
                        continue;
                    }

                    HealChildBoundsIfGameSelfResized();
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch
            {
            }
        }, token);
    }

    private void HealChildBoundsIfGameSelfResized()
    {
        IntPtr child = EmbeddedTargetHwnd;
        IntPtr parent = _containerHwnd;
        if (child == IntPtr.Zero || parent == IntPtr.Zero || _isUserResizing)
        {
            return;
        }

        if (!Win32Native.GetClientRect(parent, out var parentClient))
        {
            return;
        }

        int targetW = parentClient.Right - parentClient.Left;
        int targetH = parentClient.Bottom - parentClient.Top;
        if (targetW <= 0 || targetH <= 0)
        {
            return;
        }

        if (_shimSession is { IsDxgiHooked: true })
        {
            EmbeddingMode = $"GPU {TargetWidth}×{TargetHeight}";
        }

        IntPtr promoted = ResolveUsableDxgiWindow(parent);
        if (promoted != IntPtr.Zero && promoted != child)
        {
            _shimSession?.UpdateTargetHwnd(promoted);
            _ = _embedder.EmbedWindow(promoted, parent, targetW, targetH);
            EmbeddedTargetHwnd = promoted;
            child = promoted;
            LogReceived?.Invoke($"[Host] Finestra grafica GPU promossa (HWND {promoted}).");
        }

        // Only re-embed if an external engine forcibly stripped WS_CHILD, re-added WS_POPUP/WS_EX_TOPMOST, or detached from parent.
        int style = Win32Native.GetWindowStyleInt(child, Win32Native.GWL_STYLE);
        int exStyle = Win32Native.GetWindowStyleInt(child, Win32Native.GWL_EXSTYLE);
        if ((style & Win32Native.WS_CHILD) == 0 ||
            (style & Win32Native.WS_POPUP) != 0 ||
            (exStyle & Win32Native.WS_EX_TOPMOST) != 0 ||
            Win32Native.GetAncestor(child, Win32Native.GA_PARENT) != parent)
        {
            _ = _embedder.EmbedWindow(child, parent, targetW, targetH);
            return;
        }

        if (Win32Native.GetWindowRect(child, out var childRect) &&
            Win32Native.GetWindowRect(parent, out var parentRect))
        {
            int actualX = childRect.Left - parentRect.Left;
            int actualY = childRect.Top - parentRect.Top;
            int actualW = childRect.Right - childRect.Left;
            int actualH = childRect.Bottom - childRect.Top;

            if (Math.Abs(actualX) > 2 ||
                Math.Abs(actualY) > 2 ||
                Math.Abs(actualW - targetW) > 2 ||
                Math.Abs(actualH - targetH) > 2)
            {
                _ = _embedder.ResizeEmbeddedWindow(child, 0, 0, targetW, targetH, synchronous: IsVirtualViewportActive);
                _lastPanelWidth = targetW;
                _lastPanelHeight = targetH;
            }
        }
    }

    private IntPtr ResolveUsableDxgiWindow(IntPtr containerHwnd)
    {
        IntPtr dxgi = _shimSession?.DxgiOutputHwnd ?? IntPtr.Zero;
        if (dxgi == IntPtr.Zero || !Win32Native.IsWindow(dxgi))
        {
            return IntPtr.Zero;
        }

        string? cls = Win32Native.GetClassNameString(dxgi);
        if (Win32WindowLocator.IsAuxiliaryOrConsoleWindowClass(cls))
        {
            return IntPtr.Zero;
        }

        if (Win32Native.GetAncestor(dxgi, Win32Native.GA_PARENT) == containerHwnd)
        {
            return dxgi;
        }

        if (!Win32Native.IsWindowVisible(dxgi))
        {
            return IntPtr.Zero;
        }

        if (Win32Native.GetWindowRect(dxgi, out var rect))
        {
            int w = rect.Right - rect.Left;
            int h = rect.Bottom - rect.Top;
            if (w < 64 || h < 64)
            {
                return IntPtr.Zero;
            }
        }

        return dxgi;
    }

    private void DisposeShimSession()
    {
        if (_shimSession != null)
        {
            _shimSession.Dispose();
            _shimSession = null;
        }
    }

    private void StopBoundsStabilizationLoop()
    {
        if (_boundsCts != null)
        {
            _boundsCts.Cancel();
            _boundsCts.Dispose();
            _boundsCts = null;
        }
    }

    public void Dispose()
    {
        if (!_isDisposed)
        {
            StopBoundsStabilizationLoop();
            StopLogMonitoring();
            DisposeShimSession();
            if (_process != null && !_process.HasExited)
            {
                try
                {
                    _process.Kill(true);
                }
                catch
                {
                }

                _process.Dispose();
                _process = null;
            }

            _jobObject.Dispose();
            _isDisposed = true;
        }
    }
}
