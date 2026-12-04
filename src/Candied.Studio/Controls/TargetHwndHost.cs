using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Candied.Studio.Native;

namespace Candied.Studio.Controls;

public sealed class TargetHwndHost : HwndHost
{
    private const string HostWindowClassName = "CandiedViewportHost";
    private static readonly object ClassSync = new();
    private static readonly Win32Native.WndProcDelegate HostClassWndProc = DefaultHostClassWndProc;
    private static bool _isClassRegistered;

    private IntPtr _hwndHost = IntPtr.Zero;
    private int _lastClientPxW;
    private int _lastClientPxH;

    public IntPtr ContainerHwnd => _hwndHost;
    public Func<bool>? IsAgentModeFunc { get; set; }

    public event Action<int, int>? HostResized;
    public event Action? HostClicked;

    private static void EnsureHostWindowClassRegistered()
    {
        lock (ClassSync)
        {
            if (_isClassRegistered)
            {
                return;
            }

            var wc = new Win32Native.WNDCLASSEX
            {
                cbSize = (uint)Marshal.SizeOf<Win32Native.WNDCLASSEX>(),
                style = 0, // Never set CS_HREDRAW | CS_VREDRAW so resizing never invalidates/flashes white
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(HostClassWndProc),
                cbClsExtra = 0,
                cbWndExtra = 0,
                hInstance = Win32Native.GetModuleHandle(null),
                hIcon = IntPtr.Zero,
                hCursor = Win32Native.LoadCursor(IntPtr.Zero, Win32Native.IDC_ARROW),
                hbrBackground = Win32Native.GetStockObject(Win32Native.BLACK_BRUSH),
                lpszMenuName = null,
                lpszClassName = HostWindowClassName,
                hIconSm = IntPtr.Zero
            };

            ushort atom = Win32Native.RegisterClassEx(ref wc);
            _isClassRegistered = atom != 0 || Marshal.GetLastWin32Error() == 1410; // ERROR_CLASS_ALREADY_EXISTS
        }
    }

    private static IntPtr DefaultHostClassWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == Win32Native.WM_ERASEBKGND)
        {
            if (wParam != IntPtr.Zero && Win32Native.GetClientRect(hWnd, out var rect))
            {
                _ = Win32Native.FillRect(wParam, ref rect, Win32Native.GetStockObject(Win32Native.BLACK_BRUSH));
            }

            return new IntPtr(1);
        }

        if (msg == Win32Native.WM_PAINT)
        {
            IntPtr hdc = Win32Native.BeginPaint(hWnd, out var ps);
            if (hdc != IntPtr.Zero)
            {
                _ = Win32Native.FillRect(hdc, ref ps.rcPaint, Win32Native.GetStockObject(Win32Native.BLACK_BRUSH));
                _ = Win32Native.EndPaint(hWnd, ref ps);
            }

            return IntPtr.Zero;
        }

        return Win32Native.DefWindowProc(hWnd, msg, wParam, lParam);
    }

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        EnsureHostWindowClassRegistered();

        var dpi = VisualTreeHelper.GetDpi(this);
        int initialWidth = Math.Max(1, (int)Math.Round(ActualWidth * dpi.DpiScaleX));
        int initialHeight = Math.Max(1, (int)Math.Round(ActualHeight * dpi.DpiScaleY));

        _hwndHost = Win32Native.CreateWindowEx(
            0,
            _isClassRegistered ? HostWindowClassName : "static",
            string.Empty,
            Win32Native.WS_CHILD | Win32Native.WS_VISIBLE | Win32Native.WS_CLIPCHILDREN | Win32Native.WS_CLIPSIBLINGS,
            0,
            0,
            initialWidth,
            initialHeight,
            hwndParent.Handle,
            IntPtr.Zero,
            Win32Native.GetModuleHandle(null),
            IntPtr.Zero);

        return new HandleRef(this, _hwndHost);
    }

    protected override IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32Native.WM_ERASEBKGND)
        {
            if (wParam != IntPtr.Zero && Win32Native.GetClientRect(hwnd, out var rect))
            {
                _ = Win32Native.FillRect(wParam, ref rect, Win32Native.GetStockObject(Win32Native.BLACK_BRUSH));
            }

            handled = true;
            return new IntPtr(1);
        }

        if (msg == Win32Native.WM_MOUSEACTIVATE)
        {
            if (IsAgentModeFunc?.Invoke() == true)
            {
                handled = true;
                return new IntPtr(Win32Native.MA_NOACTIVATEANDEAT);
            }

            HostClicked?.Invoke();
            handled = true;
            return new IntPtr(Win32Native.MA_ACTIVATE);
        }

        if (msg == Win32Native.WM_CANDIED_STAGE_CLICKED)
        {
            if (IsAgentModeFunc?.Invoke() != true)
            {
                HostClicked?.Invoke();
            }

            handled = true;
            return IntPtr.Zero;
        }

        if (msg == Win32Native.WM_PARENTNOTIFY)
        {
            int childMsg = unchecked((int)(wParam.ToInt64() & 0xFFFF));
            if (childMsg == Win32Native.WM_LBUTTONDOWN ||
                childMsg == Win32Native.WM_RBUTTONDOWN ||
                childMsg == Win32Native.WM_MBUTTONDOWN)
            {
                if (IsAgentModeFunc?.Invoke() != true)
                {
                    HostClicked?.Invoke();
                }
            }
        }

        return base.WndProc(hwnd, msg, wParam, lParam, ref handled);
    }

    protected override void OnWindowPositionChanged(Rect rcBoundingBox)
    {
        // Let WPF HwndHost position _hwndHost accurately at (rcBoundingBox.X, rcBoundingBox.Y) inside MainWindow.
        // NEVER override _hwndHost's parent coordinates with (0, 0)!
        base.OnWindowPositionChanged(rcBoundingBox);

        if (_hwndHost == IntPtr.Zero)
        {
            return;
        }

        var (pxWidth, pxHeight) = GetCurrentPixelSize();
        if (pxWidth > 0 && pxHeight > 0 && (pxWidth != _lastClientPxW || pxHeight != _lastClientPxH))
        {
            _lastClientPxW = pxWidth;
            _lastClientPxH = pxHeight;
            HostResized?.Invoke(pxWidth, pxHeight);
        }
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        if (hwnd.Handle != IntPtr.Zero)
        {
            _ = Win32Native.DestroyWindow(hwnd.Handle);
            _hwndHost = IntPtr.Zero;
            _lastClientPxW = 0;
            _lastClientPxH = 0;
        }
    }

    public (int pixelWidth, int pixelHeight) GetCurrentPixelSize()
    {
        if (_hwndHost != IntPtr.Zero && Win32Native.GetClientRect(_hwndHost, out var clientRect))
        {
            int cw = clientRect.Right - clientRect.Left;
            int ch = clientRect.Bottom - clientRect.Top;
            if (cw > 0 && ch > 0)
            {
                return (cw, ch);
            }
        }

        var dpi = VisualTreeHelper.GetDpi(this);
        int pxWidth = (int)Math.Max(1, Math.Round(ActualWidth * dpi.DpiScaleX));
        int pxHeight = (int)Math.Max(1, Math.Round(ActualHeight * dpi.DpiScaleY));
        return (pxWidth, pxHeight);
    }
}
