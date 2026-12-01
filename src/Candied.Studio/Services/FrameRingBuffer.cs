using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Candied.Vision.Models;

namespace Candied.Studio.Services;

/// <summary>
/// Lightweight host-side circular frame buffer that samples the embedded game window via Win32
/// off the game's render thread (zero FPS impact) to provide instant recent-history replay clips.
/// </summary>
public sealed class FrameRingBuffer : IDisposable
{
    private const int Capacity = 36;
    private const int SampleIntervalMs = 250;

    private readonly ITargetHostController _controller;
    private readonly object _gate = new();
    private readonly (byte[] PngBytes, long ElapsedMs)[] _buffer = new (byte[], long)[Capacity];
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private int _writeIndex;
    private int _count;
    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private bool _isDisposed;

    public FrameRingBuffer(ITargetHostController controller)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
    }

    public void Start()
    {
        if (_loopTask != null)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        _loopTask = Task.Run(() => SampleLoopAsync(_cts.Token));
    }

    public void RecordFrame(byte[] pngBytes)
    {
        if (pngBytes == null || pngBytes.Length == 0)
        {
            return;
        }

        lock (_gate)
        {
            _buffer[_writeIndex] = (pngBytes, _clock.ElapsedMilliseconds);
            _writeIndex = (_writeIndex + 1) % Capacity;
            if (_count < Capacity)
            {
                _count++;
            }
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            Array.Clear(_buffer, 0, _buffer.Length);
            _writeIndex = 0;
            _count = 0;
        }
    }

    public IReadOnlyList<ClipFrameEntry> SampleRecentFrames(int durationMs, int desiredCount)
    {
        int clampedCount = Math.Clamp(desiredCount <= 0 ? 6 : desiredCount, 2, 12);
        long windowMs = Math.Clamp(durationMs <= 0 ? 3000 : durationMs, 500, 10000);

        List<(byte[] PngBytes, long ElapsedMs)> snapshot;
        lock (_gate)
        {
            if (_count == 0)
            {
                return Array.Empty<ClipFrameEntry>();
            }

            snapshot = new List<(byte[] PngBytes, long ElapsedMs)>(_count);
            int oldestIdx = (_writeIndex - _count + Capacity) % Capacity;
            for (int i = 0; i < _count; i++)
            {
                var entry = _buffer[(oldestIdx + i) % Capacity];
                if (entry.PngBytes != null && entry.PngBytes.Length > 0)
                {
                    snapshot.Add(entry);
                }
            }
        }

        if (snapshot.Count == 0)
        {
            return Array.Empty<ClipFrameEntry>();
        }

        long newestMs = snapshot[^1].ElapsedMs;
        long cutoffMs = newestMs - windowMs;
        var inWindow = snapshot.FindAll(f => f.ElapsedMs >= cutoffMs);
        if (inWindow.Count < 2)
        {
            inWindow = snapshot;
        }

        var selected = new List<(byte[] PngBytes, long ElapsedMs)>(clampedCount);
        if (inWindow.Count <= clampedCount)
        {
            selected.AddRange(inWindow);
        }
        else
        {
            for (int i = 0; i < clampedCount; i++)
            {
                int idx = (int)Math.Round((double)i * (inWindow.Count - 1) / (clampedCount - 1));
                selected.Add(inWindow[Math.Clamp(idx, 0, inWindow.Count - 1)]);
            }
        }

        long endMs = selected[^1].ElapsedMs;
        var result = new List<ClipFrameEntry>(selected.Count);
        for (int i = 0; i < selected.Count; i++)
        {
            long relMs = selected[i].ElapsedMs - endMs;
            double relSec = relMs / 1000.0;
            string label = string.Create(CultureInfo.InvariantCulture, $"#{i + 1} {relSec:0.0}S");
            result.Add(new ClipFrameEntry(selected[i].PngBytes, relMs, label));
        }

        return result;
    }

    private async Task SampleLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(SampleIntervalMs));
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (!await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
                {
                    break;
                }

                if (!_controller.IsRunning || _controller.IsUserResizing)
                {
                    continue;
                }

                byte[] png = _controller.CaptureExternalScreenshot();
                if (png.Length > 0)
                {
                    RecordFrame(png);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
            }
        }
    }

    public void Dispose()
    {
        if (!_isDisposed)
        {
            _cts?.Cancel();
            _cts?.Dispose();
            _isDisposed = true;
        }
    }
}
