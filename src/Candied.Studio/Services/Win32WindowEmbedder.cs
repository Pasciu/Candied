using System;
using Candied.Studio.Native;

namespace Candied.Studio.Services;

internal sealed class Win32WindowEmbedder : IWindowEmbedder
{
    public int CalculateChildWindowStyle(int currentStyle)
    {
        currentStyle &= ~Win32Native.WS_POPUP;
        currentStyle &= ~Win32Native.WS_CAPTION;
        currentStyle &= ~Win32Native.WS_BORDER;
        currentStyle &= ~Win32Native.WS_DLGFRAME;
        currentStyle &= ~Win32Native.WS_SYSMENU;
        currentStyle &= ~Win32Native.WS_THICKFRAME;
        currentStyle &= ~Win32Native.WS_MINIMIZEBOX;
        currentStyle &= ~Win32Native.WS_MAXIMIZEBOX;

        currentStyle |= Win32Native.WS_CHILD;
        currentStyle |= Win32Native.WS_VISIBLE;
        currentStyle |= Win32Native.WS_CLIPCHILDREN;
        currentStyle |= Win32Native.WS_CLIPSIBLINGS;

        return currentStyle;
    }

    public int CalculateChildExtendedWindowStyle(int currentExStyle)
    {
        currentExStyle &= ~Win32Native.WS_EX_NOPARENTNOTIFY;
        currentExStyle &= ~Win32Native.WS_EX_TOPMOST;
        currentExStyle &= ~Win32Native.WS_EX_DLGMODALFRAME;
        currentExStyle &= ~Win32Native.WS_EX_WINDOWEDGE;
        currentExStyle &= ~Win32Native.WS_EX_CLIENTEDGE;
        currentExStyle &= ~Win32Native.WS_EX_STATICEDGE;
        currentExStyle &= ~Win32Native.WS_EX_APPWINDOW;
        currentExStyle &= ~Win32Native.WS_EX_TOOLWINDOW;

        return currentExStyle;
    }

    public bool EmbedWindow(IntPtr childHwnd, IntPtr parentHwnd, int width, int height)
    {
        if (childHwnd == IntPtr.Zero || parentHwnd == IntPtr.Zero)
        {
            return false;
        }

        int currentExStyle = Win32Native.GetWindowStyleInt(childHwnd, Win32Native.GWL_EXSTYLE);
        if ((currentExStyle & Win32Native.WS_EX_TOPMOST) != 0 &&
            Win32Native.GetAncestor(childHwnd, Win32Native.GA_PARENT) != parentHwnd)
        {
            _ = Win32Native.SetWindowPos(
                childHwnd,
                Win32Native.HWND_NOTOPMOST,
                0,
                0,
                0,
                0,
                Win32Native.SWP_NOMOVE | Win32Native.SWP_NOSIZE | Win32Native.SWP_NOACTIVATE);
            currentExStyle = Win32Native.GetWindowStyleInt(childHwnd, Win32Native.GWL_EXSTYLE);
        }

        int newExStyle = CalculateChildExtendedWindowStyle(currentExStyle);
        if (newExStyle != currentExStyle)
        {
            _ = Win32Native.SetWindowLongPtr(childHwnd, Win32Native.GWL_EXSTYLE, new IntPtr(newExStyle));
        }

        if (Win32Native.GetAncestor(childHwnd, Win32Native.GA_PARENT) != parentHwnd)
        {
            _ = Win32Native.SetParent(childHwnd, parentHwnd);
        }

        int currentStyle = Win32Native.GetWindowStyleInt(childHwnd, Win32Native.GWL_STYLE);
        int newStyle = CalculateChildWindowStyle(currentStyle);
        if (newStyle != currentStyle)
        {
            _ = Win32Native.SetWindowLongPtr(childHwnd, Win32Native.GWL_STYLE, new IntPtr(newStyle));
        }

        if (Win32Native.GetAncestor(childHwnd, Win32Native.GA_PARENT) != parentHwnd)
        {
            _ = Win32Native.SetParent(childHwnd, parentHwnd);
        }

        return Win32Native.SetWindowPos(
            childHwnd,
            Win32Native.HWND_NOTOPMOST,
            0,
            0,
            Math.Max(1, width),
            Math.Max(1, height),
            Win32Native.SWP_NOACTIVATE | Win32Native.SWP_FRAMECHANGED | Win32Native.SWP_SHOWWINDOW);
    }

    public bool ResizeEmbeddedWindow(IntPtr childHwnd, int width, int height)
    {
        return ResizeEmbeddedWindow(childHwnd, 0, 0, width, height, synchronous: false);
    }

    public bool ResizeEmbeddedWindow(IntPtr childHwnd, int x, int y, int width, int height)
    {
        return ResizeEmbeddedWindow(childHwnd, x, y, width, height, synchronous: false);
    }

    public bool ResizeEmbeddedWindow(IntPtr childHwnd, int x, int y, int width, int height, bool synchronous)
    {
        if (childHwnd == IntPtr.Zero)
        {
            return false;
        }

        uint flags = Win32Native.SWP_NOZORDER | Win32Native.SWP_NOACTIVATE;
        if (!synchronous)
        {
            flags |= Win32Native.SWP_ASYNCWINDOWPOS;
        }

        return Win32Native.SetWindowPos(
            childHwnd,
            IntPtr.Zero,
            x,
            y,
            Math.Max(1, width),
            Math.Max(1, height),
            flags);
    }
}
