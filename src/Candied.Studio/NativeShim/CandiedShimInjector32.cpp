#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shellapi.h>
#include <stdlib.h>

int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR, int) {
    int argc = 0;
    LPWSTR* argv = CommandLineToArgvW(GetCommandLineW(), &argc);
    if (!argv || argc < 4) {
        if (argv) LocalFree(argv);
        return 1;
    }

    DWORD pid = wcstoul(argv[1], nullptr, 10);
    DWORD tid = wcstoul(argv[2], nullptr, 10);
    const wchar_t* dllPath = argv[3];
    if (pid == 0 || !dllPath || !dllPath[0]) {
        LocalFree(argv);
        return 2;
    }

    HANDLE hProcess = OpenProcess(
        PROCESS_CREATE_THREAD | PROCESS_QUERY_INFORMATION |
        PROCESS_VM_OPERATION | PROCESS_VM_WRITE | PROCESS_VM_READ,
        FALSE,
        pid);
    if (!hProcess) {
        LocalFree(argv);
        return 3;
    }

    size_t byteCount = (wcslen(dllPath) + 1) * sizeof(wchar_t);
    void* remoteMem = VirtualAllocEx(hProcess, nullptr, byteCount, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
    if (!remoteMem) {
        CloseHandle(hProcess);
        LocalFree(argv);
        return 4;
    }

    if (!WriteProcessMemory(hProcess, remoteMem, dllPath, byteCount, nullptr)) {
        VirtualFreeEx(hProcess, remoteMem, 0, MEM_RELEASE);
        CloseHandle(hProcess);
        LocalFree(argv);
        return 5;
    }

    HMODULE k32 = GetModuleHandleW(L"kernel32.dll");
    void* loadLibW = k32 ? reinterpret_cast<void*>(GetProcAddress(k32, "LoadLibraryW")) : nullptr;

    int exitCode = 6;
    if (loadLibW && tid != 0) {
        HANDLE hThread = OpenThread(THREAD_SET_CONTEXT, FALSE, tid);
        if (hThread) {
            if (QueueUserAPC(reinterpret_cast<PAPCFUNC>(loadLibW), hThread, reinterpret_cast<ULONG_PTR>(remoteMem)) != 0) {
                exitCode = 0;
            }
            CloseHandle(hThread);
        }
    }

    if (exitCode != 0 && loadLibW) {
        HANDLE hRemoteThread = CreateRemoteThread(
            hProcess,
            nullptr,
            0,
            reinterpret_cast<LPTHREAD_START_ROUTINE>(loadLibW),
            remoteMem,
            0,
            nullptr);
        if (hRemoteThread) {
            WaitForSingleObject(hRemoteThread, 2000);
            CloseHandle(hRemoteThread);
            VirtualFreeEx(hProcess, remoteMem, 0, MEM_RELEASE);
            exitCode = 0;
        } else {
            VirtualFreeEx(hProcess, remoteMem, 0, MEM_RELEASE);
        }
    }

    CloseHandle(hProcess);
    LocalFree(argv);
    return exitCode;
}
