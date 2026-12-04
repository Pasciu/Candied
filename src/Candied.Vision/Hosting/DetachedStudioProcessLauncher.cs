using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Candied.Vision.Hosting;

/// <summary>
/// Launches Candied.Studio detached from the caller's Windows Job Object and inherited stdio pipes
/// so restarting or timing out an MCP server process never closes Candied Studio or its hosted game.
/// </summary>
internal static class DetachedStudioProcessLauncher
{
    private const uint CreateNewProcessGroup = 0x00000200;
    private const uint CreateDefaultErrorMode = 0x04000000;
    private const uint CreateBreakawayFromJob = 0x01000000;
    private const uint StartfUseShowWindow = 0x00000001;
    private const short SwShowNormal = 1;
    private const int ErrorAccessDenied = 5;

    public static bool TryLaunch(string executablePath, out string? errorMessage)
    {
        errorMessage = null;
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            errorMessage = "Executable path is empty.";
            return false;
        }

        string fullPath = Path.GetFullPath(executablePath);
        if (!File.Exists(fullPath))
        {
            errorMessage = $"Executable does not exist: '{fullPath}'.";
            return false;
        }

        string workingDir = Path.GetDirectoryName(fullPath) ?? Directory.GetCurrentDirectory();

        if (OperatingSystem.IsWindows())
        {
            if (TryCreateProcess(
                fullPath,
                workingDir,
                CreateBreakawayFromJob | CreateNewProcessGroup | CreateDefaultErrorMode,
                out int breakawayErr))
            {
                return true;
            }

            if (breakawayErr == ErrorAccessDenied && TryLaunchViaExplorer(fullPath, workingDir))
            {
                return true;
            }

            if (TryCreateProcess(
                fullPath,
                workingDir,
                CreateNewProcessGroup | CreateDefaultErrorMode,
                out _))
            {
                return true;
            }
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fullPath,
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Normal,
                WorkingDirectory = workingDir
            };

            using var proc = Process.Start(psi);
            if (proc == null)
            {
                errorMessage = "Process.Start returned null for Candied Studio.";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            errorMessage = $"Failed to start Candied Studio: {ex.Message}";
            return false;
        }
    }

    private static bool TryLaunchViaExplorer(string fullPath, string workingDir)
    {
        try
        {
            string explorerExe = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                "explorer.exe");
            if (!File.Exists(explorerExe))
            {
                return false;
            }

            var psi = new ProcessStartInfo
            {
                FileName = explorerExe,
                Arguments = $"\"{fullPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = workingDir
            };

            using var proc = Process.Start(psi);
            return proc != null;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryCreateProcess(
        string fullPath,
        string workingDir,
        uint creationFlags,
        out int win32Error)
    {
        var si = new StartupInfoW
        {
            cb = Marshal.SizeOf<StartupInfoW>(),
            lpDesktop = "WinSta0\\Default",
            dwFlags = StartfUseShowWindow,
            wShowWindow = SwShowNormal
        };

        char[] commandLineBuffer = $"\"{fullPath}\"\0".ToCharArray();
        bool started = CreateProcessW(
            lpApplicationName: fullPath,
            lpCommandLine: commandLineBuffer,
            lpProcessAttributes: IntPtr.Zero,
            lpThreadAttributes: IntPtr.Zero,
            bInheritHandles: false,
            dwCreationFlags: creationFlags,
            lpEnvironment: IntPtr.Zero,
            lpCurrentDirectory: workingDir,
            lpStartupInfo: ref si,
            lpProcessInformation: out var pi);

        if (!started)
        {
            win32Error = Marshal.GetLastWin32Error();
            return false;
        }

        win32Error = 0;
        if (pi.hThread != IntPtr.Zero)
        {
            _ = CloseHandle(pi.hThread);
        }

        if (pi.hProcess != IntPtr.Zero)
        {
            _ = CloseHandle(pi.hProcess);
        }

        return true;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfoW
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public uint dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessW(
        string? lpApplicationName,
        [In, Out] char[]? lpCommandLine,
        IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles,
        uint dwCreationFlags,
        IntPtr lpEnvironment,
        string? lpCurrentDirectory,
        ref StartupInfoW lpStartupInfo,
        out ProcessInformation lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);
}
