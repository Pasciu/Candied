using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Candied.Studio.Services;

/// <summary>
/// Manages the shared-memory IPC channel (<c>Local\CandiedViewport_&lt;pid&gt;</c>) between
/// Candied Studio and the injected native <c>Candied.ViewportShim</c> inside the target process.
/// </summary>
internal sealed class ViewportShimSession : IDisposable
{
    public const uint ProtocolMagic = 0x434E4456u; // 'CNDV'
    public const uint ProtocolVersion = 1u;
    public const int MaxPixelBytes = 2560 * 1440 * 4;
    public const int HeaderBytes = 80;
    public const int TotalMappingBytes = HeaderBytes + MaxPixelBytes;

    private const long OffsetMagic = 0;
    private const long OffsetVersion = 4;
    private const long OffsetVirtualWidth = 8;
    private const long OffsetVirtualHeight = 12;
    private const long OffsetTargetHwnd = 16;
    private const long OffsetConfigSequence = 24;
    private const long OffsetShimActive = 28;
    private const long OffsetDxgiHooked = 32;
    private const long OffsetSubclassed = 36;
    private const long OffsetCaptureRequestSeq = 40;
    private const long OffsetCaptureReadySeq = 44;
    private const long OffsetCapturedWidth = 48;
    private const long OffsetCapturedHeight = 52;
    private const long OffsetCapturedStride = 56;
    private const long OffsetCaptureFormat = 60;
    private const long OffsetDxgiOutputHwnd = 64;
    private const long OffsetMaxPixelBytes = 72;
    private const long OffsetInputFlags = 76;

    private readonly MemoryMappedFile _mmf;
    private readonly MemoryMappedViewAccessor _view;
    private readonly object _captureGate = new();
    private byte[]? _readBuffer;
    private bool _isDisposed;

    public int ProcessId { get; }
    public string MappingName { get; }

    private ViewportShimSession(int processId, string mappingName, MemoryMappedFile mmf, MemoryMappedViewAccessor view)
    {
        ProcessId = processId;
        MappingName = mappingName;
        _mmf = mmf;
        _view = view;
    }

    public static ViewportShimSession? TryCreate(int processId, int virtualWidth, int virtualHeight)
    {
        if (processId <= 0)
        {
            return null;
        }

        string mapName = BuildMappingName(processId);
        MemoryMappedFile? mmf = null;
        MemoryMappedViewAccessor? view = null;

        try
        {
            mmf = MemoryMappedFile.CreateOrOpen(mapName, TotalMappingBytes, MemoryMappedFileAccess.ReadWrite);
            view = mmf.CreateViewAccessor(0, TotalMappingBytes, MemoryMappedFileAccess.ReadWrite);

            int clampedW = Math.Clamp(virtualWidth & ~1, 320, 2560);
            int clampedH = Math.Clamp(virtualHeight & ~1, 180, 1440);

            view.Write(OffsetMagic, ProtocolMagic);
            view.Write(OffsetVersion, ProtocolVersion);
            view.Write(OffsetVirtualWidth, clampedW);
            view.Write(OffsetVirtualHeight, clampedH);
            view.Write(OffsetTargetHwnd, 0L);
            view.Write(OffsetConfigSequence, 1);
            view.Write(OffsetShimActive, 0);
            view.Write(OffsetDxgiHooked, 0);
            view.Write(OffsetSubclassed, 0);
            view.Write(OffsetCaptureRequestSeq, 0);
            view.Write(OffsetCaptureReadySeq, 0);
            view.Write(OffsetCapturedWidth, 0);
            view.Write(OffsetCapturedHeight, 0);
            view.Write(OffsetCapturedStride, 0);
            view.Write(OffsetCaptureFormat, 0);
            view.Write(OffsetDxgiOutputHwnd, 0L);
            view.Write(OffsetMaxPixelBytes, (uint)MaxPixelBytes);
            view.Write(OffsetInputFlags, InputOwnershipPolicy.ShimFlagHumanActive);
            Thread.MemoryBarrier();

            return new ViewportShimSession(processId, mapName, mmf, view);
        }
        catch
        {
            view?.Dispose();
            mmf?.Dispose();
            return null;
        }
    }

    public static string BuildMappingName(int processId)
    {
        return string.Create(CultureInfo.InvariantCulture, $"Local\\CandiedViewport_{processId}");
    }

    public bool IsShimActive
    {
        get
        {
            if (_isDisposed)
            {
                return false;
            }

            Thread.MemoryBarrier();
            return _view.ReadInt32(OffsetShimActive) != 0;
        }
    }

    public bool IsDxgiHooked
    {
        get
        {
            if (_isDisposed)
            {
                return false;
            }

            Thread.MemoryBarrier();
            return _view.ReadInt32(OffsetDxgiHooked) != 0;
        }
    }

    public bool IsSubclassed
    {
        get
        {
            if (_isDisposed)
            {
                return false;
            }

            Thread.MemoryBarrier();
            return _view.ReadInt32(OffsetSubclassed) != 0;
        }
    }

    public int VirtualWidth
    {
        get
        {
            if (_isDisposed)
            {
                return 1920;
            }

            Thread.MemoryBarrier();
            return _view.ReadInt32(OffsetVirtualWidth);
        }
    }

    public int VirtualHeight
    {
        get
        {
            if (_isDisposed)
            {
                return 1080;
            }

            Thread.MemoryBarrier();
            return _view.ReadInt32(OffsetVirtualHeight);
        }
    }

    public int ConfigSequence
    {
        get
        {
            if (_isDisposed)
            {
                return 0;
            }

            Thread.MemoryBarrier();
            return _view.ReadInt32(OffsetConfigSequence);
        }
    }

    public IntPtr DxgiOutputHwnd
    {
        get
        {
            if (_isDisposed)
            {
                return IntPtr.Zero;
            }

            Thread.MemoryBarrier();
            long raw = _view.ReadInt64(OffsetDxgiOutputHwnd);
            return raw != 0 ? new IntPtr(raw) : IntPtr.Zero;
        }
    }

    public int InputFlags
    {
        get
        {
            if (_isDisposed)
            {
                return 0;
            }

            Thread.MemoryBarrier();
            return _view.ReadInt32(OffsetInputFlags);
        }
    }

    public void UpdateInputFlags(int flags)
    {
        if (_isDisposed)
        {
            return;
        }

        _view.Write(OffsetInputFlags, flags);
        Thread.MemoryBarrier();
    }

    public void UpdateTargetHwnd(IntPtr hwnd)
    {
        if (_isDisposed)
        {
            return;
        }

        _view.Write(OffsetTargetHwnd, hwnd.ToInt64());
        Thread.MemoryBarrier();
    }

    public void UpdateVirtualResolution(int virtualWidth, int virtualHeight)
    {
        if (_isDisposed || virtualWidth < 320 || virtualHeight < 180)
        {
            return;
        }

        int clampedW = Math.Clamp(virtualWidth & ~1, 320, 2560);
        int clampedH = Math.Clamp(virtualHeight & ~1, 180, 1440);

        _view.Write(OffsetVirtualWidth, clampedW);
        _view.Write(OffsetVirtualHeight, clampedH);
        Thread.MemoryBarrier();

        int nextSeq = _view.ReadInt32(OffsetConfigSequence) + 1;
        _view.Write(OffsetConfigSequence, nextSeq);
        Thread.MemoryBarrier();
    }

    public byte[] TryCaptureGpuFramePng(int timeoutMs = 220)
    {
        if (_isDisposed || !IsDxgiHooked)
        {
            return Array.Empty<byte>();
        }

        lock (_captureGate)
        {
            if (_isDisposed)
            {
                return Array.Empty<byte>();
            }

            int reqSeq = _view.ReadInt32(OffsetCaptureRequestSeq) + 1;
            if (reqSeq <= 0)
            {
                reqSeq = 1;
            }

            Thread.MemoryBarrier();
            _view.Write(OffsetCaptureRequestSeq, reqSeq);
            Thread.MemoryBarrier();

            var sw = Stopwatch.StartNew();
            int clampedTimeout = Math.Clamp(timeoutMs, 20, 2000);
            bool ready = false;

            while (sw.ElapsedMilliseconds < clampedTimeout)
            {
                Thread.MemoryBarrier();
                if (_view.ReadInt32(OffsetCaptureReadySeq) == reqSeq)
                {
                    ready = true;
                    break;
                }

                Thread.Sleep(2);
            }

            if (!ready)
            {
                return Array.Empty<byte>();
            }

            Thread.MemoryBarrier();
            int width = _view.ReadInt32(OffsetCapturedWidth);
            int height = _view.ReadInt32(OffsetCapturedHeight);
            int stride = _view.ReadInt32(OffsetCapturedStride);
            int format = _view.ReadInt32(OffsetCaptureFormat);

            if (width <= 0 || height <= 0 || stride < width * 4 || format != 1)
            {
                return Array.Empty<byte>();
            }

            long byteCountLong = (long)stride * height;
            if (byteCountLong <= 0 || byteCountLong > MaxPixelBytes)
            {
                return Array.Empty<byte>();
            }

            int byteCount = (int)byteCountLong;
            if (_readBuffer == null || _readBuffer.Length < byteCount)
            {
                _readBuffer = new byte[byteCount];
            }

            _view.ReadArray(HeaderBytes, _readBuffer, 0, byteCount);

            var bitmap = BitmapSource.Create(
                width,
                height,
                96.0,
                96.0,
                PixelFormats.Bgra32,
                null,
                _readBuffer,
                stride);
            bitmap.Freeze();

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            return ms.ToArray();
        }
    }

    public void Dispose()
    {
        if (!_isDisposed)
        {
            _isDisposed = true;
            try { _view.Dispose(); } catch { }
            try { _mmf.Dispose(); } catch { }
        }
    }
}
