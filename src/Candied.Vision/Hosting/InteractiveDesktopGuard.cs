using System;
using System.Runtime.InteropServices;
using System.Text;
using Candied.Primitives;

namespace Candied.Vision.Hosting;

/// <summary>
/// Ensures Candied Studio and target game windows are only started on the real interactive Windows desktop (<c>WinSta0\Default</c>),
/// refusing hidden or sandboxed desktops such as Antigravity's <c>exebox-*</c> terminal desktop.
/// </summary>
public static class InteractiveDesktopGuard
{
    private const string RequiredWindowStation = "WinSta0";
    private const string RequiredDesktop = "Default";
    private const int UoiName = 2;

    public static Result<string, string> EvaluateWindowsDesktop(string? windowStation, string? desktopName)
    {
        string normalizedStation = windowStation?.Trim() ?? string.Empty;
        string normalizedDesktop = desktopName?.Trim() ?? string.Empty;

        if (string.Equals(normalizedStation, RequiredWindowStation, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(normalizedDesktop, RequiredDesktop, StringComparison.OrdinalIgnoreCase))
        {
            return Result.Ok<string, string>($"{RequiredWindowStation}\\{RequiredDesktop}");
        }

        string displayStation = string.IsNullOrEmpty(normalizedStation) ? "<unknown>" : normalizedStation;
        string displayDesktop = string.IsNullOrEmpty(normalizedDesktop) ? "<unknown>" : normalizedDesktop;
        string current = $"{displayStation}\\{displayDesktop}";

        return Result.Fail<string, string>(
            $"Refusing to launch Candied Studio on hidden/non-interactive Windows desktop '{current}' (expected '{RequiredWindowStation}\\{RequiredDesktop}'). " +
            "This typically happens when running from a sandboxed AI shell/terminal (e.g. 'exebox-*'). " +
            "Invoke 'game-launch' through the Candied MCP server running on your interactive desktop instead; " +
            "if the MCP server disconnected after running setup.ps1, reload/reconnect it in your IDE first.");
    }

    public static Result<string, string> ValidateCurrentDesktop()
    {
        if (!OperatingSystem.IsWindows())
        {
            return Result.Ok<string, string>("Non-Windows");
        }

        string? windowStation = TryGetObjectName(GetProcessWindowStation());
        string? desktopName = TryGetObjectName(GetThreadDesktop(GetCurrentThreadId()));

        return EvaluateWindowsDesktop(windowStation, desktopName);
    }

    private static string? TryGetObjectName(IntPtr handle)
    {
        if (handle == IntPtr.Zero)
        {
            return null;
        }

        _ = GetUserObjectInformationW(handle, UoiName, IntPtr.Zero, 0, out uint neededBytes);
        if (neededBytes == 0)
        {
            return null;
        }

        IntPtr buffer = Marshal.AllocHGlobal((int)neededBytes);
        try
        {
            if (!GetUserObjectInformationW(handle, UoiName, buffer, neededBytes, out uint bytesWritten) || bytesWritten == 0)
            {
                return null;
            }

            int byteCount = (int)Math.Min(bytesWritten, neededBytes);
            byte[] raw = new byte[byteCount];
            Marshal.Copy(buffer, raw, 0, byteCount);
            return Encoding.Unicode.GetString(raw).TrimEnd('\0');
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr GetProcessWindowStation();

    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr GetThreadDesktop(uint dwThreadId);

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", SetLastError = true, EntryPoint = "GetUserObjectInformationW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetUserObjectInformationW(
        IntPtr hObj,
        int nIndex,
        IntPtr pvInfo,
        uint nLength,
        out uint lpnLengthNeeded);
}
