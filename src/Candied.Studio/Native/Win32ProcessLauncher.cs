using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Candied.Studio.Services;

namespace Candied.Studio.Native;

/// <summary>
/// Launches target executables suspended, binds them to a Win32 Job Object and shared-memory
/// virtual viewport session, injects the native 64-bit or 32-bit viewport shim before frame 0,
/// and resumes execution cleanly.
/// </summary>
internal static class Win32ProcessLauncher
{
    private const uint CREATE_SUSPENDED = 0x00000004;
    private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
    private const uint MEM_COMMIT = 0x00001000;
    private const uint MEM_RESERVE = 0x00002000;
    private const uint MEM_RELEASE = 0x00008000;
    private const uint PAGE_READWRITE = 0x04;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFOW
    {
        public uint cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public uint dwX;
        public uint dwY;
        public uint dwXSize;
        public uint dwYSize;
        public uint dwXCountChars;
        public uint dwYCountChars;
        public uint dwFillAttribute;
        public uint dwFlags;
        public ushort wShowWindow;
        public ushort cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public uint dwProcessId;
        public uint dwThreadId;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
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
        [In] ref STARTUPINFOW lpStartupInfo,
        out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(IntPtr hThread);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWow64Process(IntPtr hProcess, [MarshalAs(UnmanagedType.Bool)] out bool wow64Process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr VirtualAllocEx(
        IntPtr hProcess,
        IntPtr lpAddress,
        UIntPtr dwSize,
        uint flAllocationType,
        uint flProtect);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool VirtualFreeEx(
        IntPtr hProcess,
        IntPtr lpAddress,
        UIntPtr dwSize,
        uint dwFreeType);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WriteProcessMemory(
        IntPtr hProcess,
        IntPtr lpBaseAddress,
        byte[] lpBuffer,
        UIntPtr nSize,
        out UIntPtr lpNumberOfBytesWritten);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true, BestFitMapping = false, ThrowOnUnmappableChar = true, SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr hModule, [MarshalAs(UnmanagedType.LPStr)] string procName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint QueueUserAPC(IntPtr pfnAPC, IntPtr hThread, IntPtr dwData);

    public sealed record LaunchResult(
        Process? Process,
        ViewportShimSession? ShimSession,
        bool ShimInjected,
        string? ErrorMessage);

    public static LaunchResult LaunchWithVirtualViewport(
        string exePath,
        string arguments,
        string workingDirectory,
        IReadOnlyDictionary<string, string> extraEnvironment,
        IWindowsJobObject jobObject,
        int virtualWidth,
        int virtualHeight,
        Action<string>? logCallback = null)
    {
        var si = new STARTUPINFOW
        {
            cb = (uint)Marshal.SizeOf<STARTUPINFOW>()
        };

        string fullCmd = string.IsNullOrWhiteSpace(arguments)
            ? $"\"{exePath}\""
            : $"\"{exePath}\" {arguments}";
        char[] cmdBuffer = (fullCmd + '\0').ToCharArray();

        IntPtr envPtr = BuildUnicodeEnvironmentBlock(extraEnvironment);
        PROCESS_INFORMATION pi = default;

        try
        {
            bool created = CreateProcessW(
                exePath,
                cmdBuffer,
                IntPtr.Zero,
                IntPtr.Zero,
                false,
                CREATE_SUSPENDED | CREATE_UNICODE_ENVIRONMENT,
                envPtr,
                workingDirectory,
                ref si,
                out pi);

            if (!created)
            {
                int err = Marshal.GetLastWin32Error();
                return new LaunchResult(null, null, false, $"CreateProcessW failed (Win32 error {err}).");
            }

            _ = jobObject.AssignProcess(pi.hProcess);

            int pid = (int)pi.dwProcessId;
            ViewportShimSession? shimSession = ViewportShimSession.TryCreate(pid, virtualWidth, virtualHeight);
            bool injected = false;

            if (shimSession != null)
            {
                try
                {
                    injected = TryInjectShim(pi.hProcess, pi.hThread, pid, (int)pi.dwThreadId, logCallback);
                }
                catch (Exception ex)
                {
                    logCallback?.Invoke($"[Host] Shim injection warning: {ex.Message}");
                }
            }

            Process? managedProc = null;
            try
            {
                managedProc = Process.GetProcessById(pid);
            }
            catch (Exception ex)
            {
                shimSession?.Dispose();
                return new LaunchResult(null, null, false, ex.Message);
            }

            return new LaunchResult(managedProc, shimSession, injected, null);
        }
        finally
        {
            if (envPtr != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(envPtr);
            }

            if (pi.hThread != IntPtr.Zero)
            {
                _ = ResumeThread(pi.hThread);
                _ = Win32Native.CloseHandle(pi.hThread);
            }

            if (pi.hProcess != IntPtr.Zero)
            {
                _ = Win32Native.CloseHandle(pi.hProcess);
            }
        }
    }

    private static bool TryInjectShim(IntPtr hProcess, IntPtr hThread, int pid, int tid, Action<string>? logCallback)
    {
        bool isWow64 = false;
        if (Environment.Is64BitOperatingSystem)
        {
            _ = IsWow64Process(hProcess, out isWow64);
        }

        bool targetIs32Bit = !Environment.Is64BitOperatingSystem || isWow64;
        string shimFileName = targetIs32Bit ? "Candied.ViewportShim32.dll" : "Candied.ViewportShim64.dll";
        string? shimPath = ResolveNativeShimBinary(shimFileName);

        if (string.IsNullOrEmpty(shimPath))
        {
            logCallback?.Invoke($"[Host] Native viewport shim '{shimFileName}' not found; using deferred resize fallback.");
            return false;
        }

        if (targetIs32Bit && Environment.Is64BitProcess)
        {
            string? injector32 = ResolveNativeShimBinary("Candied.ShimInjector32.exe");
            if (string.IsNullOrEmpty(injector32))
            {
                logCallback?.Invoke("[Host] Candied.ShimInjector32.exe not found for 32-bit target; using fallback.");
                return false;
            }

            using var injProc = Process.Start(new ProcessStartInfo
            {
                FileName = injector32,
                Arguments = $"{pid} {tid} \"{shimPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true
            });

            if (injProc == null)
            {
                return false;
            }

            _ = injProc.WaitForExit(2000);
            return injProc.ExitCode == 0;
        }

        return InjectDllSameBitnessApc(hProcess, hThread, shimPath);
    }

    private static bool InjectDllSameBitnessApc(IntPtr hProcess, IntPtr hThread, string dllPath)
    {
        byte[] pathBytes = Encoding.Unicode.GetBytes(dllPath + "\0");
        IntPtr remoteMem = VirtualAllocEx(
            hProcess,
            IntPtr.Zero,
            (UIntPtr)pathBytes.Length,
            MEM_COMMIT | MEM_RESERVE,
            PAGE_READWRITE);

        if (remoteMem == IntPtr.Zero)
        {
            return false;
        }

        if (!WriteProcessMemory(hProcess, remoteMem, pathBytes, (UIntPtr)pathBytes.Length, out _))
        {
            _ = VirtualFreeEx(hProcess, remoteMem, UIntPtr.Zero, MEM_RELEASE);
            return false;
        }

        IntPtr k32 = Win32Native.GetModuleHandle("kernel32.dll");
        IntPtr loadLibraryW = k32 != IntPtr.Zero ? GetProcAddress(k32, "LoadLibraryW") : IntPtr.Zero;
        if (loadLibraryW == IntPtr.Zero)
        {
            _ = VirtualFreeEx(hProcess, remoteMem, UIntPtr.Zero, MEM_RELEASE);
            return false;
        }

        // Queue APC on suspended primary thread: runs right after ntdll LdrInitializeThunk and before main/WinMain.
        // Keep remoteMem allocated in target address space so the APC string stays valid when ResumeThread fires.
        if (QueueUserAPC(loadLibraryW, hThread, remoteMem) != 0)
        {
            return true;
        }

        _ = VirtualFreeEx(hProcess, remoteMem, UIntPtr.Zero, MEM_RELEASE);
        return false;
    }

    internal static string? ResolveNativeShimBinary(string fileName)
    {
        string baseDirCandidate = Path.Combine(AppContext.BaseDirectory, fileName);
        if (File.Exists(baseDirCandidate))
        {
            return baseDirCandidate;
        }

        string? dir = AppContext.BaseDirectory;
        for (int i = 0; i < 6 && !string.IsNullOrEmpty(dir); i++)
        {
            string devBin = Path.Combine(dir, "src", "Candied.Studio", "NativeShim", "bin", fileName);
            if (File.Exists(devBin))
            {
                return devBin;
            }

            dir = Directory.GetParent(dir)?.FullName;
        }

        return null;
    }

    private static IntPtr BuildUnicodeEnvironmentBlock(IReadOnlyDictionary<string, string> extraEnvironment)
    {
        var merged = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string key && !string.IsNullOrEmpty(key) && entry.Value is string val)
            {
                merged[key] = val;
            }
        }

        if (extraEnvironment != null)
        {
            foreach (var kv in extraEnvironment)
            {
                if (!string.IsNullOrEmpty(kv.Key))
                {
                    merged[kv.Key] = kv.Value;
                }
            }
        }

        var sb = new StringBuilder(4096);
        foreach (var kv in merged)
        {
            sb.Append(kv.Key).Append('=').Append(kv.Value).Append('\0');
        }
        sb.Append('\0');

        byte[] bytes = Encoding.Unicode.GetBytes(sb.ToString());
        IntPtr ptr = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, ptr, bytes.Length);
        return ptr;
    }
}
