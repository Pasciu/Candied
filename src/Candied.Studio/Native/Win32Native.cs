using System;
using System.Runtime.InteropServices;

namespace Candied.Studio.Native;

internal static class Win32Native
{
    public const int GWL_STYLE = -16;
    public const int GWL_EXSTYLE = -20;

    public const int WS_VISIBLE = 0x10000000;
    public const int WS_CHILD = 0x40000000;
    public const int WS_CLIPCHILDREN = 0x02000000;
    public const int WS_CLIPSIBLINGS = 0x04000000;
    public const int WS_POPUP = unchecked((int)0x80000000);
    public const int WS_CAPTION = 0x00C00000;
    public const int WS_BORDER = 0x00800000;
    public const int WS_DLGFRAME = 0x00400000;
    public const int WS_SYSMENU = 0x00080000;
    public const int WS_THICKFRAME = 0x00040000;
    public const int WS_MINIMIZEBOX = 0x00020000;
    public const int WS_MAXIMIZEBOX = 0x00010000;

    public const int WS_EX_DLGMODALFRAME = 0x00000001;
    public const int WS_EX_NOPARENTNOTIFY = 0x00000004;
    public const int WS_EX_TOPMOST = 0x00000008;
    public const int WS_EX_TOOLWINDOW = 0x00000080;
    public const int WS_EX_WINDOWEDGE = 0x00000100;
    public const int WS_EX_CLIENTEDGE = 0x00000200;
    public const int WS_EX_STATICEDGE = 0x00020000;
    public const int WS_EX_APPWINDOW = 0x00040000;

    public const int SW_HIDE = 0;
    public const int SW_SHOWNORMAL = 1;
    public const int SW_SHOWMINIMIZED = 2;
    public const int SW_SHOWMAXIMIZED = 3;
    public const int SW_SHOWNOACTIVATE = 4;
    public const int SW_SHOW = 5;
    public const int SW_MINIMIZE = 6;
    public const int SW_SHOWMINNOACTIVE = 7;
    public const int SW_SHOWNA = 8;
    public const int SW_RESTORE = 9;

    public const int WM_SIZE = 0x0005;
    public const uint WM_ACTIVATE = 0x0006;
    public const uint WM_SETFOCUS = 0x0007;
    public const int WM_PAINT = 0x000F;
    public const int WM_ERASEBKGND = 0x0014;
    public const uint WM_ACTIVATEAPP = 0x001C;
    public const int WM_MOUSEACTIVATE = 0x0021;
    public const uint WM_KEYDOWN = 0x0100;
    public const uint WM_KEYUP = 0x0101;
    public const uint WM_MOUSEMOVE = 0x0200;
    public const uint WM_LBUTTONDOWN = 0x0201;
    public const uint WM_LBUTTONUP = 0x0202;
    public const uint WM_RBUTTONDOWN = 0x0204;
    public const uint WM_RBUTTONUP = 0x0205;
    public const uint WM_MBUTTONDOWN = 0x0207;
    public const uint WM_MBUTTONUP = 0x0208;
    public const int WM_PARENTNOTIFY = 0x0210;
    public const int WM_ENTERSIZEMOVE = 0x0231;
    public const int WM_EXITSIZEMOVE = 0x0232;
    public const uint WM_APP = 0x8000;
    public const uint WM_CANDIED_SYNTH_MOUSE = WM_APP + 0x3C1;
    public const uint WM_CANDIED_SYNTH_KEY = WM_APP + 0x3C3;
    public const uint WM_CANDIED_INPUT_CONTROL = WM_APP + 0x3C4;
    public const int WM_CANDIED_STAGE_CLICKED = unchecked((int)(WM_APP + 0x3C5));

    public const int CANDIED_INPUT_CTRL_ACQUIRE_HUMAN = 1;
    public const int CANDIED_INPUT_CTRL_RELEASE_FOCUS = 2;
    public const int CANDIED_INPUT_CTRL_ENTER_AGENT = 3;

    public const int VK_LCONTROL = 0xA2;
    public const int VK_LMENU = 0xA4;
    public const int VK_RMENU = 0xA5;
    public const int VK_F12 = 0x7B;

    public const int WA_ACTIVE = 1;
    public const int MA_ACTIVATE = 1;
    public const int MA_NOACTIVATEANDEAT = 4;
    public const int MK_LBUTTON = 0x0001;
    public const int MK_RBUTTON = 0x0002;
    public const int MK_MBUTTON = 0x0010;
    public const int BLACK_BRUSH = 4;
    public const int IDC_ARROW = 32512;

    public const int DWMWA_USE_IMMERSIVE_DARK_MODE_LEGACY = 19;
    public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    public const int DWMWA_BORDER_COLOR = 34;
    public const int DWMWA_CAPTION_COLOR = 35;

    public static readonly IntPtr HWND_TOP = IntPtr.Zero;
    public static readonly IntPtr HWND_NOTOPMOST = new(-2);
    public const uint GA_PARENT = 1u;

    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOMOVE = 0x0002;
    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_NOREDRAW = 0x0008;
    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_FRAMECHANGED = 0x0020;
    public const uint SWP_SHOWWINDOW = 0x0040;
    public const uint SWP_NOCOPYBITS = 0x0100;
    public const uint SWP_NOOWNERZORDER = 0x0200;
    public const uint SWP_NOSENDCHANGING = 0x0400;
    public const uint SWP_ASYNCWINDOWPOS = 0x4000;

    public const int JobObjectExtendedLimitInformation = 9;
    public const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;

    public const uint TH32CS_SNAPPROCESS = 0x00000002;
    public const uint PW_CLIENTONLY = 1;
    public const uint PW_RENDERFULLCONTENT = 2;

    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    public delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct WNDCLASSEX
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PAINTSTRUCT
    {
        public IntPtr hdc;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fErase;
        public RECT rcPaint;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fRestore;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fIncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] rgbReserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryLimit;
        public UIntPtr PeakJobMemoryLimit;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    public struct PROCESSENTRY32
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public UIntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public POINT pt;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern ushort RegisterClassEx([In] ref WNDCLASSEX lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr DefWindowProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr LoadCursor(IntPtr hInstance, int lpCursorName);

    [DllImport("user32.dll")]
    public static extern IntPtr BeginPaint(IntPtr hWnd, out PAINTSTRUCT lpPaint);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EndPaint(IntPtr hWnd, [In] ref PAINTSTRUCT lpPaint);

    [DllImport("dwmapi.dll")]
    public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsHungAppWindow(IntPtr hWnd);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetInformationJobObject(
        IntPtr hJob,
        int JobObjectInfoClass,
        IntPtr lpJobObjectInfo,
        uint cbJobObjectInfoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CloseHandle(IntPtr hObject);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr CreateWindowEx(
        int dwExStyle,
        string lpClassName,
        string lpWindowName,
        int dwStyle,
        int x,
        int y,
        int nWidth,
        int nHeight,
        IntPtr hWndParent,
        IntPtr hMenu,
        IntPtr hInstance,
        IntPtr lpParam);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLong", SetLastError = true)]
    private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLong", SetLastError = true)]
    private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

    public static IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex)
    {
        return IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, nIndex) : new IntPtr(GetWindowLong32(hWnd, nIndex));
    }

    public static int GetWindowStyleInt(IntPtr hWnd, int nIndex)
    {
        return unchecked((int)GetWindowLongPtr(hWnd, nIndex).ToInt64());
    }

    public static IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong)
    {
        return IntPtr.Size == 8 ? SetWindowLongPtr64(hWnd, nIndex, dwNewLong) : new IntPtr(SetWindowLong32(hWnd, nIndex, dwNewLong.ToInt32()));
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int X,
        int Y,
        int cx,
        int cy,
        uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool MoveWindow(
        IntPtr hWnd,
        int X,
        int Y,
        int nWidth,
        int nHeight,
        [MarshalAs(UnmanagedType.Bool)] bool bRepaint);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetClassNameW")]
    public static extern int GetClassName(IntPtr hWnd, [Out] char[] lpClassName, int nMaxCount);

    public static string? GetClassNameString(IntPtr hWnd)
    {
        var buffer = new char[256];
        int length = GetClassName(hWnd, buffer, buffer.Length);
        return length > 0 ? new string(buffer, 0, length) : null;
    }

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindow(IntPtr hWnd);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool Process32First(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool Process32Next(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SendMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern uint MapVirtualKey(uint uCode, uint uMapType);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

    [DllImport("user32.dll")]
    public static extern IntPtr GetParent(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

    [DllImport("user32.dll")]
    public static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    public static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    public static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int nWidth, int nHeight);

    [DllImport("gdi32.dll")]
    public static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool BitBlt(IntPtr hdcDest, int nXDest, int nYDest, int nWidth, int nHeight, IntPtr hdcSrc, int nXSrc, int nYSrc, uint dwRop);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeleteObject(IntPtr hObject);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    public static extern IntPtr GetStockObject(int fnObject);

    [DllImport("user32.dll")]
    public static extern int FillRect(IntPtr hDC, [In] ref RECT lprc, IntPtr hbr);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern IntPtr SetFocus(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, [MarshalAs(UnmanagedType.Bool)] bool fAttach);

    [DllImport("kernel32.dll")]
    public static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    public static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ClipCursor(IntPtr lpRect);

    public static void ApplyDarkWindowChrome(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        try
        {
            int useDark = 1;
            int hr = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int));
            if (hr != 0)
            {
                _ = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_LEGACY, ref useDark, sizeof(int));
            }

            // COLORREF is 0x00BBGGRR: #0E0E11 -> 0x00110E0E, #222228 -> 0x00282222
            int captionColor = 0x00110E0E;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref captionColor, sizeof(int));

            int borderColor = 0x00282222;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref borderColor, sizeof(int));
        }
        catch
        {
        }
    }

    public static byte[] CaptureWindowPng(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return Array.Empty<byte>();
        }

        GetClientRect(hwnd, out RECT clientRect);
        int width = clientRect.Right - clientRect.Left;
        int height = clientRect.Bottom - clientRect.Top;

        if (width <= 0 || height <= 0)
        {
            if (GetWindowRect(hwnd, out RECT winRect))
            {
                width = winRect.Right - winRect.Left;
                height = winRect.Bottom - winRect.Top;
            }
        }

        if (width <= 0 || height <= 0)
        {
            IntPtr parent = GetParent(hwnd);
            if (parent != IntPtr.Zero && GetClientRect(parent, out RECT parentRect))
            {
                width = parentRect.Right - parentRect.Left;
                height = parentRect.Bottom - parentRect.Top;
            }
        }

        if (width <= 0 || height <= 0)
        {
            return Array.Empty<byte>();
        }

        POINT pt = new POINT { X = 0, Y = 0 };
        ClientToScreen(hwnd, ref pt);

        IntPtr screenDc = GetDC(IntPtr.Zero);
        IntPtr memDc = CreateCompatibleDC(screenDc);
        IntPtr hBitmap = CreateCompatibleBitmap(screenDc, width, height);
        IntPtr oldBitmap = SelectObject(memDc, hBitmap);

        bool printed = PrintWindow(hwnd, memDc, PW_RENDERFULLCONTENT);
        if (!printed)
        {
            BitBlt(memDc, 0, 0, width, height, screenDc, pt.X, pt.Y, 0x00CC0020 /* SRCCOPY */);
        }

        SelectObject(memDc, oldBitmap);
        DeleteDC(memDc);
        _ = ReleaseDC(IntPtr.Zero, screenDc);

        try
        {
            using var bmp = System.Drawing.Image.FromHbitmap(hBitmap);
            using var ms = new System.IO.MemoryStream();
            bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            return ms.ToArray();
        }
        catch
        {
            return Array.Empty<byte>();
        }
        finally
        {
            DeleteObject(hBitmap);
        }
    }

    public static void EnsureWindowActiveWithoutStealingCursor(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        _ = SendMessage(hwnd, WM_ACTIVATEAPP, new IntPtr(1), IntPtr.Zero);
        _ = SendMessage(hwnd, WM_ACTIVATE, new IntPtr(WA_ACTIVE), IntPtr.Zero);
        _ = SendMessage(hwnd, WM_SETFOCUS, IntPtr.Zero, IntPtr.Zero);
    }

    public static void FocusEmbeddedChildWindow(IntPtr studioTopHwnd, IntPtr childHwnd)
    {
        if (childHwnd == IntPtr.Zero || !IsWindow(childHwnd))
        {
            return;
        }

        uint studioTid = studioTopHwnd != IntPtr.Zero
            ? GetWindowThreadProcessId(studioTopHwnd, out _)
            : GetCurrentThreadId();
        uint childTid = GetWindowThreadProcessId(childHwnd, out _);

        bool attached = false;
        if (studioTid != 0 && childTid != 0 && studioTid != childTid)
        {
            attached = AttachThreadInput(studioTid, childTid, true);
        }

        try
        {
            _ = SetFocus(childHwnd);
        }
        finally
        {
            if (attached)
            {
                _ = AttachThreadInput(studioTid, childTid, false);
            }
        }

        _ = PostMessage(childHwnd, WM_CANDIED_INPUT_CONTROL, new IntPtr(CANDIED_INPUT_CTRL_ACQUIRE_HUMAN), IntPtr.Zero);
        EnsureWindowActiveWithoutStealingCursor(childHwnd);
    }

    public static void ReleaseGameFocusToStudio(IntPtr studioTopHwnd, IntPtr childHwnd, bool enterAgentMode)
    {
        if (childHwnd != IntPtr.Zero && IsWindow(childHwnd))
        {
            int ctrl = enterAgentMode ? CANDIED_INPUT_CTRL_ENTER_AGENT : CANDIED_INPUT_CTRL_RELEASE_FOCUS;
            _ = PostMessage(childHwnd, WM_CANDIED_INPUT_CONTROL, new IntPtr(ctrl), IntPtr.Zero);
        }

        _ = ClipCursor(IntPtr.Zero);

        if (studioTopHwnd != IntPtr.Zero && IsWindow(studioTopHwnd))
        {
            uint currentTid = GetCurrentThreadId();
            uint targetTid = GetWindowThreadProcessId(studioTopHwnd, out _);
            bool attached = currentTid != 0 && targetTid != 0 && currentTid != targetTid &&
                            AttachThreadInput(currentTid, targetTid, true);
            try
            {
                _ = SetFocus(studioTopHwnd);
            }
            finally
            {
                if (attached)
                {
                    _ = AttachThreadInput(currentTid, targetTid, false);
                }
            }
        }
    }

    public static bool IsKeyPressedAsync(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    public static bool IsAnyNonCtrlAltKeyPressedAsync()
    {
        for (int vk = 0x08; vk <= 0xFE; vk++)
        {
            if (vk == 0x11 || vk == 0x12 || // VK_CONTROL, VK_MENU
                vk == 0xA2 || vk == 0xA3 || // VK_LCONTROL, VK_RCONTROL
                vk == 0xA4 || vk == 0xA5)   // VK_LMENU, VK_RMENU
            {
                continue;
            }

            if ((GetAsyncKeyState(vk) & 0x8000) != 0)
            {
                return true;
            }
        }

        return false;
    }

    public static void SendMouseMove(IntPtr hwnd, int clientX, int clientY)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        int lParam = ((clientY & 0xFFFF) << 16) | (clientX & 0xFFFF);
        _ = PostMessage(hwnd, WM_MOUSEMOVE, IntPtr.Zero, new IntPtr(lParam));
    }

    public static void SendMouseButtonState(IntPtr hwnd, int clientX, int clientY, int button, bool isDown)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        EnsureWindowActiveWithoutStealingCursor(hwnd);
        IntPtr lParam = new IntPtr(((clientY & 0xFFFF) << 16) | (clientX & 0xFFFF));
        _ = PostMessage(hwnd, WM_MOUSEMOVE, IntPtr.Zero, lParam);

        uint msg = button switch
        {
            1 => isDown ? WM_RBUTTONDOWN : WM_RBUTTONUP,
            2 => isDown ? WM_MBUTTONDOWN : WM_MBUTTONUP,
            _ => isDown ? WM_LBUTTONDOWN : WM_LBUTTONUP
        };

        IntPtr wParam = !isDown
            ? IntPtr.Zero
            : button switch
            {
                1 => new IntPtr(MK_RBUTTON),
                2 => new IntPtr(MK_MBUTTON),
                _ => new IntPtr(MK_LBUTTON)
            };

        _ = PostMessage(hwnd, msg, wParam, lParam);
    }

    public static void SendMouseClick(IntPtr hwnd, int clientX, int clientY, int button = 0, int holdMs = 50)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        SendMouseButtonState(hwnd, clientX, clientY, button, isDown: true);
        System.Threading.Thread.Sleep(Math.Clamp(holdMs, 16, 500));
        SendMouseButtonState(hwnd, clientX, clientY, button, isDown: false);
    }

    public static void SendSyntheticVirtualMouseMove(IntPtr hwnd, int virtualX, int virtualY)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        int lParam = ((virtualY & 0xFFFF) << 16) | (virtualX & 0xFFFF);
        int wParam = (int)WM_MOUSEMOVE & 0xFFFF;
        _ = PostMessage(hwnd, WM_CANDIED_SYNTH_MOUSE, new IntPtr(wParam), new IntPtr(lParam));
    }

    public static void SendSyntheticVirtualMouseButtonState(IntPtr hwnd, int virtualX, int virtualY, int button, bool isDown)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        EnsureWindowActiveWithoutStealingCursor(hwnd);
        IntPtr lParam = new IntPtr(((virtualY & 0xFFFF) << 16) | (virtualX & 0xFFFF));
        _ = PostMessage(hwnd, WM_CANDIED_SYNTH_MOUSE, new IntPtr((int)WM_MOUSEMOVE & 0xFFFF), lParam);

        uint msg = button switch
        {
            1 => isDown ? WM_RBUTTONDOWN : WM_RBUTTONUP,
            2 => isDown ? WM_MBUTTONDOWN : WM_MBUTTONUP,
            _ => isDown ? WM_LBUTTONDOWN : WM_LBUTTONUP
        };

        int mkFlags = !isDown
            ? 0
            : button switch
            {
                1 => MK_RBUTTON,
                2 => MK_MBUTTON,
                _ => MK_LBUTTON
            };

        IntPtr wParam = new IntPtr(((mkFlags & 0xFFFF) << 16) | ((int)msg & 0xFFFF));
        _ = PostMessage(hwnd, WM_CANDIED_SYNTH_MOUSE, wParam, lParam);
    }

    public static void SendSyntheticVirtualMouseClick(IntPtr hwnd, int virtualX, int virtualY, int button = 0, int holdMs = 50)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        SendSyntheticVirtualMouseButtonState(hwnd, virtualX, virtualY, button, isDown: true);
        System.Threading.Thread.Sleep(Math.Clamp(holdMs, 16, 500));
        SendSyntheticVirtualMouseButtonState(hwnd, virtualX, virtualY, button, isDown: false);
    }

    public static bool SendKeyState(IntPtr hwnd, int virtualKeyCode, bool isDown)
    {
        if (hwnd == IntPtr.Zero || virtualKeyCode <= 0)
        {
            return false;
        }

        uint scanCode = MapVirtualKey((uint)virtualKeyCode, 0);
        uint lParamVal = 1u | ((scanCode & 0xFFu) << 16);
        if (!isDown)
        {
            lParamVal |= (1u << 30) | (1u << 31);
        }

        return PostMessage(hwnd, isDown ? WM_KEYDOWN : WM_KEYUP, new IntPtr(virtualKeyCode), new IntPtr(unchecked((int)lParamVal)));
    }

    public static bool SendKeyTap(IntPtr hwnd, int virtualKeyCode, int holdMs = 80)
    {
        if (!SendKeyState(hwnd, virtualKeyCode, isDown: true))
        {
            return false;
        }

        System.Threading.Thread.Sleep(Math.Clamp(holdMs, 16, 1000));
        return SendKeyState(hwnd, virtualKeyCode, isDown: false);
    }

    public static bool SendSyntheticVirtualKeyState(IntPtr hwnd, int virtualKeyCode, bool isDown)
    {
        if (hwnd == IntPtr.Zero || virtualKeyCode <= 0)
        {
            return false;
        }

        uint msg = isDown ? WM_KEYDOWN : WM_KEYUP;
        uint scanCode = MapVirtualKey((uint)virtualKeyCode, 0);
        uint lParamVal = 1u | ((scanCode & 0xFFu) << 16);
        if (!isDown)
        {
            lParamVal |= (1u << 30) | (1u << 31);
        }

        IntPtr wParam = new IntPtr(((virtualKeyCode & 0xFFFF) << 16) | ((int)msg & 0xFFFF));
        return PostMessage(hwnd, WM_CANDIED_SYNTH_KEY, wParam, new IntPtr(unchecked((int)lParamVal)));
    }

    public static bool SendSyntheticVirtualKeyTap(IntPtr hwnd, int virtualKeyCode, int holdMs = 80)
    {
        if (!SendSyntheticVirtualKeyState(hwnd, virtualKeyCode, isDown: true))
        {
            return false;
        }

        System.Threading.Thread.Sleep(Math.Clamp(holdMs, 16, 1000));
        return SendSyntheticVirtualKeyState(hwnd, virtualKeyCode, isDown: false);
    }
}
