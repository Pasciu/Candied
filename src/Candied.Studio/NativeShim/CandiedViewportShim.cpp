#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <windowsx.h>
#include <tlhelp32.h>
#include <d3d11.h>
#include <dxgi1_4.h>
#include <intrin.h>
#include <stdio.h>
#include <string.h>

#pragma intrinsic(_ReturnAddress)

#include "CandiedViewportProtocol.h"

namespace {

HMODULE g_SelfModule = nullptr;
HANDLE g_MapHandle = nullptr;
CandiedViewportHeader* g_Header = nullptr;
uint8_t* g_PixelBuffer = nullptr;

CRITICAL_SECTION g_HookLock;
CRITICAL_SECTION g_WndLock;
CRITICAL_SECTION g_CaptureLock;
bool g_LocksInitialized = false;

volatile LONG g_VTablesHooked = 0;
volatile LONG g_StopWorker = 0;
HANDLE g_WorkerThread = nullptr;

HWND g_CandidateHwnd = nullptr;
HWND g_EmbeddedParentHwnd = nullptr;
HWND g_SubclassedHwnd = nullptr;
WNDPROC g_OrigWndProc = nullptr;
LONG g_LastReportedVirtW = 0;
LONG g_LastReportedVirtH = 0;
LONG g_LastAppliedConfigSeq = 0;
volatile LONG g_CursorForceShowCount = 0;
bool g_AllowSyntheticResize = false;
bool g_InitialVirtualSizePosted = false;

thread_local int tls_InInternalDxgiCall = 0;
thread_local int tls_InGetProcHook = 0;
thread_local int tls_InLoadLibHook = 0;

struct ChainedIatEntry {
    HMODULE CallerModule;
    void* PrevFn;
};

struct ChainedIatTable {
    ChainedIatEntry Entries[64];
    volatile LONG Count;
};

ChainedIatTable g_ChainedGetProc{};
ChainedIatTable g_ChainedLoadLibW{};
ChainedIatTable g_ChainedLoadLibA{};
ChainedIatTable g_ChainedLoadLibExW{};
ChainedIatTable g_ChainedLoadLibExA{};

struct CandiedXInputGamepad {
    WORD wButtons;
    BYTE bLeftTrigger;
    BYTE bRightTrigger;
    SHORT sThumbLX;
    SHORT sThumbLY;
    SHORT sThumbRX;
    SHORT sThumbRY;
};

struct CandiedXInputState {
    DWORD dwPacketNumber;
    CandiedXInputGamepad Gamepad;
};

// Cached D3D11 readback resources (owned solely on the SwapChain render thread)
ID3D11Device* g_CachedDevice = nullptr;
ID3D11Texture2D* g_CachedStaging = nullptr;
ID3D11Texture2D* g_CachedResolve = nullptr;
UINT g_CachedWidth = 0;
UINT g_CachedHeight = 0;
DXGI_FORMAT g_CachedFormat = DXGI_FORMAT_UNKNOWN;

// Original Win32 API pointers
typedef BOOL(WINAPI* PFN_GetClientRect)(HWND, LPRECT);
typedef BOOL(WINAPI* PFN_ScreenToClient)(HWND, LPPOINT);
typedef BOOL(WINAPI* PFN_ClientToScreen)(HWND, LPPOINT);
typedef BOOL(WINAPI* PFN_ClipCursor)(const RECT*);
typedef int(WINAPI* PFN_ShowCursor)(BOOL);
typedef BOOL(WINAPI* PFN_RegisterRawInputDevices)(PCRAWINPUTDEVICE, UINT, UINT);
typedef HWND(WINAPI* PFN_GetForegroundWindow)();
typedef HWND(WINAPI* PFN_GetActiveWindow)();
typedef HWND(WINAPI* PFN_GetFocus)();
typedef HWND(WINAPI* PFN_SetFocus)(HWND);
typedef SHORT(WINAPI* PFN_GetAsyncKeyState)(int);
typedef SHORT(WINAPI* PFN_GetKeyState)(int);
typedef DWORD(WINAPI* PFN_XInputGetState)(DWORD, CandiedXInputState*);
typedef HWND(WINAPI* PFN_SetParent)(HWND, HWND);
typedef BOOL(WINAPI* PFN_SetWindowPos)(HWND, HWND, int, int, int, int, UINT);
typedef BOOL(WINAPI* PFN_MoveWindow)(HWND, int, int, int, int, BOOL);
typedef LONG(WINAPI* PFN_SetWindowLongW)(HWND, int, LONG);
typedef LONG(WINAPI* PFN_SetWindowLongA)(HWND, int, LONG);
#ifdef _WIN64
typedef LONG_PTR(WINAPI* PFN_SetWindowLongPtrW)(HWND, int, LONG_PTR);
typedef LONG_PTR(WINAPI* PFN_SetWindowLongPtrA)(HWND, int, LONG_PTR);
#endif
typedef HMODULE(WINAPI* PFN_LoadLibraryW)(LPCWSTR);
typedef HMODULE(WINAPI* PFN_LoadLibraryA)(LPCSTR);
typedef HMODULE(WINAPI* PFN_LoadLibraryExW)(LPCWSTR, HANDLE, DWORD);
typedef HMODULE(WINAPI* PFN_LoadLibraryExA)(LPCSTR, HANDLE, DWORD);
typedef FARPROC(WINAPI* PFN_GetProcAddress)(HMODULE, LPCSTR);

PFN_GetClientRect RealGetClientRect = nullptr;
PFN_ScreenToClient RealScreenToClient = nullptr;
PFN_ClientToScreen RealClientToScreen = nullptr;
PFN_ClipCursor RealClipCursor = nullptr;
PFN_ShowCursor RealShowCursor = nullptr;
PFN_RegisterRawInputDevices RealRegisterRawInputDevices = nullptr;
PFN_GetForegroundWindow RealGetForegroundWindow = nullptr;
PFN_GetActiveWindow RealGetActiveWindow = nullptr;
PFN_GetFocus RealGetFocus = nullptr;
PFN_SetFocus RealSetFocus = nullptr;
PFN_GetAsyncKeyState RealGetAsyncKeyState = nullptr;
PFN_GetKeyState RealGetKeyState = nullptr;
PFN_XInputGetState RealXInputGetState = nullptr;
PFN_SetParent RealSetParent = nullptr;
PFN_SetWindowPos RealSetWindowPos = nullptr;
PFN_MoveWindow RealMoveWindow = nullptr;
PFN_SetWindowLongW RealSetWindowLongW = nullptr;
PFN_SetWindowLongA RealSetWindowLongA = nullptr;
#ifdef _WIN64
PFN_SetWindowLongPtrW RealSetWindowLongPtrW = nullptr;
PFN_SetWindowLongPtrA RealSetWindowLongPtrA = nullptr;
#endif
PFN_LoadLibraryW RealLoadLibraryW = nullptr;
PFN_LoadLibraryA RealLoadLibraryA = nullptr;
PFN_LoadLibraryExW RealLoadLibraryExW = nullptr;
PFN_LoadLibraryExA RealLoadLibraryExA = nullptr;
PFN_GetProcAddress RealGetProcAddress = nullptr;

// Original DXGI / D3D11 entry points
typedef HRESULT(WINAPI* PFN_CreateDXGIFactory)(REFIID, void**);
typedef HRESULT(WINAPI* PFN_CreateDXGIFactory1)(REFIID, void**);
typedef HRESULT(WINAPI* PFN_CreateDXGIFactory2)(UINT, REFIID, void**);
typedef HRESULT(WINAPI* PFN_D3D11CreateDevice)(
    IDXGIAdapter*, D3D_DRIVER_TYPE, HMODULE, UINT,
    const D3D_FEATURE_LEVEL*, UINT, UINT,
    ID3D11Device**, D3D_FEATURE_LEVEL*, ID3D11DeviceContext**);
typedef HRESULT(WINAPI* PFN_D3D11CreateDeviceAndSwapChain)(
    IDXGIAdapter*, D3D_DRIVER_TYPE, HMODULE, UINT,
    const D3D_FEATURE_LEVEL*, UINT, UINT,
    const DXGI_SWAP_CHAIN_DESC*, IDXGISwapChain**,
    ID3D11Device**, D3D_FEATURE_LEVEL*, ID3D11DeviceContext**);

PFN_CreateDXGIFactory RealCreateDXGIFactory = nullptr;
PFN_CreateDXGIFactory1 RealCreateDXGIFactory1 = nullptr;
PFN_CreateDXGIFactory2 RealCreateDXGIFactory2 = nullptr;
PFN_D3D11CreateDevice RealD3D11CreateDevice = nullptr;
PFN_D3D11CreateDeviceAndSwapChain RealD3D11CreateDeviceAndSwapChain = nullptr;

// Original DXGI COM VTable pointers
typedef HRESULT(STDMETHODCALLTYPE* PFN_FactoryCreateSwapChain)(
    IDXGIFactory*, IUnknown*, DXGI_SWAP_CHAIN_DESC*, IDXGISwapChain**);
typedef HRESULT(STDMETHODCALLTYPE* PFN_Factory2CreateSwapChainForHwnd)(
    IDXGIFactory2*, IUnknown*, HWND, const DXGI_SWAP_CHAIN_DESC1*,
    const DXGI_SWAP_CHAIN_FULLSCREEN_DESC*, IDXGIOutput*, IDXGISwapChain1**);
typedef HRESULT(STDMETHODCALLTYPE* PFN_SwapChainPresent)(
    IDXGISwapChain*, UINT, UINT);
typedef HRESULT(STDMETHODCALLTYPE* PFN_SwapChainPresent1)(
    IDXGISwapChain1*, UINT, UINT, const DXGI_PRESENT_PARAMETERS*);
typedef HRESULT(STDMETHODCALLTYPE* PFN_SwapChainGetDesc)(
    IDXGISwapChain*, DXGI_SWAP_CHAIN_DESC*);
typedef HRESULT(STDMETHODCALLTYPE* PFN_SwapChain1GetDesc1)(
    IDXGISwapChain1*, DXGI_SWAP_CHAIN_DESC1*);
typedef HRESULT(STDMETHODCALLTYPE* PFN_SwapChainResizeBuffers)(
    IDXGISwapChain*, UINT, UINT, UINT, DXGI_FORMAT, UINT);
typedef HRESULT(STDMETHODCALLTYPE* PFN_SwapChain3ResizeBuffers1)(
    IDXGISwapChain3*, UINT, UINT, UINT, DXGI_FORMAT, UINT, const UINT*, IUnknown* const*);
typedef HRESULT(STDMETHODCALLTYPE* PFN_SwapChainResizeTarget)(
    IDXGISwapChain*, const DXGI_MODE_DESC*);
typedef HRESULT(STDMETHODCALLTYPE* PFN_SwapChainSetFullscreenState)(
    IDXGISwapChain*, BOOL, IDXGIOutput*);

PFN_FactoryCreateSwapChain OrigCreateSwapChain = nullptr;
PFN_Factory2CreateSwapChainForHwnd OrigCreateSwapChainForHwnd = nullptr;
PFN_SwapChainPresent OrigPresent = nullptr;
PFN_SwapChainPresent1 OrigPresent1 = nullptr;
PFN_SwapChainGetDesc OrigGetDesc = nullptr;
PFN_SwapChain1GetDesc1 OrigGetDesc1 = nullptr;
PFN_SwapChainResizeBuffers OrigResizeBuffers = nullptr;
PFN_SwapChain3ResizeBuffers1 OrigResizeBuffers1 = nullptr;
PFN_SwapChainResizeTarget OrigResizeTarget = nullptr;
PFN_SwapChainSetFullscreenState OrigSetFullscreenState = nullptr;

void ReleaseCaptureResources() {
    if (g_CachedStaging) {
        g_CachedStaging->Release();
        g_CachedStaging = nullptr;
    }
    if (g_CachedResolve) {
        g_CachedResolve->Release();
        g_CachedResolve = nullptr;
    }
    if (g_CachedDevice) {
        g_CachedDevice->Release();
        g_CachedDevice = nullptr;
    }
    g_CachedWidth = 0;
    g_CachedHeight = 0;
    g_CachedFormat = DXGI_FORMAT_UNKNOWN;
}

void ReadVirtualDimensions(LONG& outW, LONG& outH) {
    LONG w = 1920;
    LONG h = 1080;
    if (g_Header) {
        w = InterlockedCompareExchange(&g_Header->VirtualWidth, 0, 0);
        h = InterlockedCompareExchange(&g_Header->VirtualHeight, 0, 0);
    }
    outW = w >= 320 ? w : 1920;
    outH = h >= 180 ? h : 1080;
}

HWND ReadTrackedTargetHwnd() {
    if (!g_Header) {
        return g_CandidateHwnd;
    }
    LONG64 raw = InterlockedCompareExchange64(&g_Header->TargetHwnd, 0, 0);
    if (raw != 0) {
        return reinterpret_cast<HWND>(static_cast<ULONG_PTR>(raw));
    }
    return g_CandidateHwnd;
}

bool IsVirtualizationActive() {
    return g_Header && InterlockedCompareExchange(&g_Header->DxgiHooked, 0, 0) != 0;
}

bool IsShimLive() {
    return g_Header && InterlockedCompareExchange(&g_Header->ShimActive, 0, 0) != 0;
}

LONG ReadInputFlags() {
    if (!g_Header) {
        return CANDIED_INPUT_FLAG_HUMAN_ACTIVE;
    }
    return InterlockedCompareExchange(&g_Header->InputFlags, 0, 0);
}

bool IsHumanInputActive() {
    return (ReadInputFlags() & CANDIED_INPUT_FLAG_HUMAN_ACTIVE) != 0;
}

bool IsAgentModeActive() {
    return (ReadInputFlags() & CANDIED_INPUT_FLAG_AGENT_MODE) != 0;
}

HWND GetVirtualForegroundTarget() {
    if (!IsShimLive() || (!IsHumanInputActive() && !IsAgentModeActive())) {
        return nullptr;
    }
    HWND tracked = ReadTrackedTargetHwnd();
    if (tracked && IsWindow(tracked)) {
        return tracked;
    }
    return nullptr;
}

bool ContainsAsciiSubstringInsensitiveW(const wchar_t* haystack, const wchar_t* needle) {
    if (!haystack || !needle || !*needle) {
        return false;
    }
    size_t needleLen = wcslen(needle);
    for (const wchar_t* p = haystack; *p != L'\0'; ++p) {
        if (_wcsnicmp(p, needle, needleLen) == 0) {
            return true;
        }
    }
    return false;
}

void NotifyParentStageClicked(HWND childHwnd) {
    HWND parent = GetAncestor(childHwnd, GA_PARENT);
    if (parent && parent != GetDesktopWindow()) {
        PostMessageW(parent, WM_CANDIED_STAGE_CLICKED, 0, 0);
    }
}

void ReleaseLockedCursorAndShow() {
    if (RealClipCursor) {
        RealClipCursor(nullptr);
    }
    if (RealShowCursor) {
        for (int iter = 0; iter < 16; ++iter) {
            int cnt = RealShowCursor(TRUE);
            if (cnt > 0) {
                RealShowCursor(FALSE);
                break;
            }
            InterlockedIncrement(&g_CursorForceShowCount);
            if (cnt == 0) {
                break;
            }
        }
    }
}

void RestoreCursorHideBalance() {
    if (!RealShowCursor) {
        InterlockedExchange(&g_CursorForceShowCount, 0);
        return;
    }
    while (true) {
        LONG prev = InterlockedCompareExchange(&g_CursorForceShowCount, 0, 0);
        if (prev <= 0) {
            break;
        }
        if (InterlockedCompareExchange(&g_CursorForceShowCount, prev - 1, prev) == prev) {
            RealShowCursor(FALSE);
        }
    }
}

bool IsTrackedHwnd(HWND hWnd) {
    if (!hWnd) {
        return false;
    }
    HWND tracked = ReadTrackedTargetHwnd();
    if (tracked != nullptr) {
        return hWnd == tracked;
    }
    return false;
}

LONG_PTR SanitizeChildStyle(LONG_PTR style) {
    style &= ~static_cast<LONG_PTR>(
        WS_POPUP | WS_CAPTION | WS_BORDER | WS_DLGFRAME |
        WS_SYSMENU | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX);
    style |= static_cast<LONG_PTR>(WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN | WS_CLIPSIBLINGS);
    return style;
}

LONG_PTR SanitizeChildExStyle(LONG_PTR exStyle) {
    exStyle &= ~static_cast<LONG_PTR>(
        WS_EX_TOPMOST | WS_EX_DLGMODALFRAME | WS_EX_WINDOWEDGE |
        WS_EX_CLIENTEDGE | WS_EX_STATICEDGE | WS_EX_APPWINDOW | WS_EX_TOOLWINDOW);
    return exStyle;
}

bool IsEmbeddedStudioWindow(HWND hWnd) {
    if (!hWnd || !g_Header || InterlockedCompareExchange(&g_Header->ShimActive, 0, 0) == 0) {
        return false;
    }

    HWND parent = GetAncestor(hWnd, GA_PARENT);
    HWND desktop = GetDesktopWindow();
    bool currentlyChild = (parent != nullptr && parent != desktop);

    if (currentlyChild && (IsTrackedHwnd(hWnd) || hWnd == g_CandidateHwnd)) {
        g_EmbeddedParentHwnd = parent;
        return true;
    }

    if (g_EmbeddedParentHwnd != nullptr && IsWindow(g_EmbeddedParentHwnd) &&
        (IsTrackedHwnd(hWnd) || hWnd == g_CandidateHwnd)) {
        return true;
    }

    if (currentlyChild && (GetWindowLongPtrW(hWnd, GWL_STYLE) & WS_CHILD) != 0) {
        wchar_t cls[64]{};
        if (GetClassNameW(hWnd, cls, 64) > 0 && wcscmp(cls, L"CandiedDummyDxgiProbe") == 0) {
            return false;
        }
        if (g_CandidateHwnd == nullptr) {
            g_CandidateHwnd = hWnd;
        }
        if (hWnd == g_CandidateHwnd) {
            g_EmbeddedParentHwnd = parent;
            return true;
        }
    }

    return false;
}

const wchar_t* GetPathBaseNameW(const wchar_t* path) {
    if (!path) {
        return L"";
    }
    const wchar_t* lastSlash = wcsrchr(path, L'\\');
    const wchar_t* lastFwd = wcsrchr(path, L'/');
    const wchar_t* sep = lastSlash;
    if (lastFwd && (!sep || lastFwd > sep)) {
        sep = lastFwd;
    }
    return sep ? (sep + 1) : path;
}

bool IsSystemModulePath(HMODULE mod) {
    if (!mod || mod == g_SelfModule) {
        return true;
    }
    wchar_t path[MAX_PATH];
    DWORD len = GetModuleFileNameW(mod, path, MAX_PATH);
    if (len == 0 || len >= MAX_PATH) {
        return false;
    }

    // Never touch Windows system DLLs (their internal GetClientRect calls must see physical DWM bounds)
    if (wcsstr(path, L"\\Windows\\System32\\") != nullptr ||
        wcsstr(path, L"\\Windows\\SysWOW64\\") != nullptr ||
        wcsstr(path, L"\\Windows\\WinSxS\\") != nullptr ||
        wcsstr(path, L"\\WINDOWS\\System32\\") != nullptr ||
        wcsstr(path, L"\\WINDOWS\\SysWOW64\\") != nullptr ||
        wcsstr(path, L"\\WINDOWS\\WinSxS\\") != nullptr) {
        return true;
    }

    wchar_t winDir[MAX_PATH];
    UINT winLen = GetWindowsDirectoryW(winDir, MAX_PATH);
    if (winLen > 0 && winLen < MAX_PATH) {
        if (_wcsnicmp(path, winDir, winLen) == 0 && path[winLen] == L'\\') {
            return true;
        }
    }

    return false;
}

bool ShouldSkipModuleIat(HMODULE mod) {
    if (IsSystemModulePath(mod)) {
        return true;
    }
    wchar_t path[MAX_PATH]{};
    DWORD len = GetModuleFileNameW(mod, path, MAX_PATH);
    if (len == 0 || len >= MAX_PATH) {
        return false;
    }
    const wchar_t* baseName = GetPathBaseNameW(path);
    return _wcsicmp(baseName, L"winhttp.dll") == 0 ||
           _wcsicmp(baseName, L"version.dll") == 0 ||
           _wcsicmp(baseName, L"doorstop.dll") == 0 ||
           _wcsicmp(baseName, L"dobby.dll") == 0;
}

bool IsKernelLoaderAddress(void* fn) {
    if (!fn) {
        return true;
    }
    HMODULE owner = nullptr;
    if (!GetModuleHandleExW(
            GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
            reinterpret_cast<LPCWSTR>(fn),
            &owner) || !owner) {
        return false;
    }
    wchar_t path[MAX_PATH]{};
    DWORD len = GetModuleFileNameW(owner, path, MAX_PATH);
    if (len == 0 || len >= MAX_PATH) {
        return false;
    }
    const wchar_t* baseName = GetPathBaseNameW(path);
    return _wcsicmp(baseName, L"kernel32.dll") == 0 ||
           _wcsicmp(baseName, L"kernelbase.dll") == 0 ||
           _wcsicmp(baseName, L"ntdll.dll") == 0;
}

void RecordChainedIatTarget(ChainedIatTable* table, HMODULE callerMod, void* existingFn, void* replacementFn) {
    if (!table || !callerMod || !existingFn || existingFn == replacementFn || IsKernelLoaderAddress(existingFn)) {
        return;
    }
    if (!g_LocksInitialized) {
        return;
    }

    EnterCriticalSection(&g_HookLock);
    LONG n = InterlockedCompareExchange(&table->Count, 0, 0);
    bool exists = false;
    for (LONG i = 0; i < n; ++i) {
        if (table->Entries[i].CallerModule == callerMod) {
            exists = true;
            break;
        }
    }
    if (!exists && n < 64) {
        table->Entries[n].CallerModule = callerMod;
        table->Entries[n].PrevFn = existingFn;
        MemoryBarrier();
        InterlockedExchange(&table->Count, n + 1);
    }
    LeaveCriticalSection(&g_HookLock);
}

void* ResolveChainedIatTarget(ChainedIatTable* table, void* returnAddr, void* fallbackRealFn) {
    if (!table || !returnAddr) {
        return fallbackRealFn;
    }
    LONG n = InterlockedCompareExchange(&table->Count, 0, 0);
    if (n <= 0) {
        return fallbackRealFn;
    }

    HMODULE callerMod = nullptr;
    if (!GetModuleHandleExW(
            GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
            reinterpret_cast<LPCWSTR>(returnAddr),
            &callerMod) || !callerMod) {
        return fallbackRealFn;
    }

    for (LONG i = 0; i < n && i < 64; ++i) {
        if (table->Entries[i].CallerModule == callerMod && table->Entries[i].PrevFn != nullptr) {
            return table->Entries[i].PrevFn;
        }
    }
    return fallbackRealFn;
}

void EnsureCoreApiPointers() {
    PFN_GetProcAddress k32GetProc = RealGetProcAddress ? RealGetProcAddress : GetProcAddress;

    if (!RealLoadLibraryW) {
        HMODULE k32 = GetModuleHandleW(L"kernel32.dll");
        if (k32) {
            RealGetProcAddress = reinterpret_cast<PFN_GetProcAddress>(k32GetProc(k32, "GetProcAddress"));
            if (RealGetProcAddress) {
                k32GetProc = RealGetProcAddress;
            }
            RealLoadLibraryW = reinterpret_cast<PFN_LoadLibraryW>(k32GetProc(k32, "LoadLibraryW"));
            RealLoadLibraryA = reinterpret_cast<PFN_LoadLibraryA>(k32GetProc(k32, "LoadLibraryA"));
            RealLoadLibraryExW = reinterpret_cast<PFN_LoadLibraryExW>(k32GetProc(k32, "LoadLibraryExW"));
            RealLoadLibraryExA = reinterpret_cast<PFN_LoadLibraryExA>(k32GetProc(k32, "LoadLibraryExA"));
        }
    }

    if (!RealGetClientRect) {
        HMODULE u32 = GetModuleHandleW(L"user32.dll");
        if (u32) {
            RealGetClientRect = reinterpret_cast<PFN_GetClientRect>(k32GetProc(u32, "GetClientRect"));
            RealScreenToClient = reinterpret_cast<PFN_ScreenToClient>(k32GetProc(u32, "ScreenToClient"));
            RealClientToScreen = reinterpret_cast<PFN_ClientToScreen>(k32GetProc(u32, "ClientToScreen"));
            RealClipCursor = reinterpret_cast<PFN_ClipCursor>(k32GetProc(u32, "ClipCursor"));
            RealShowCursor = reinterpret_cast<PFN_ShowCursor>(k32GetProc(u32, "ShowCursor"));
            RealRegisterRawInputDevices = reinterpret_cast<PFN_RegisterRawInputDevices>(k32GetProc(u32, "RegisterRawInputDevices"));
            RealGetForegroundWindow = reinterpret_cast<PFN_GetForegroundWindow>(k32GetProc(u32, "GetForegroundWindow"));
            RealGetActiveWindow = reinterpret_cast<PFN_GetActiveWindow>(k32GetProc(u32, "GetActiveWindow"));
            RealGetFocus = reinterpret_cast<PFN_GetFocus>(k32GetProc(u32, "GetFocus"));
            RealSetFocus = reinterpret_cast<PFN_SetFocus>(k32GetProc(u32, "SetFocus"));
            RealGetAsyncKeyState = reinterpret_cast<PFN_GetAsyncKeyState>(k32GetProc(u32, "GetAsyncKeyState"));
            RealGetKeyState = reinterpret_cast<PFN_GetKeyState>(k32GetProc(u32, "GetKeyState"));
            RealSetParent = reinterpret_cast<PFN_SetParent>(k32GetProc(u32, "SetParent"));
            RealSetWindowPos = reinterpret_cast<PFN_SetWindowPos>(k32GetProc(u32, "SetWindowPos"));
            RealMoveWindow = reinterpret_cast<PFN_MoveWindow>(k32GetProc(u32, "MoveWindow"));
            RealSetWindowLongW = reinterpret_cast<PFN_SetWindowLongW>(k32GetProc(u32, "SetWindowLongW"));
            RealSetWindowLongA = reinterpret_cast<PFN_SetWindowLongA>(k32GetProc(u32, "SetWindowLongA"));
#ifdef _WIN64
            RealSetWindowLongPtrW = reinterpret_cast<PFN_SetWindowLongPtrW>(k32GetProc(u32, "SetWindowLongPtrW"));
            RealSetWindowLongPtrA = reinterpret_cast<PFN_SetWindowLongPtrA>(k32GetProc(u32, "SetWindowLongPtrA"));
#endif
        }
    }

    if (!RealXInputGetState) {
        const wchar_t* xinputMods[] = { L"xinput1_4.dll", L"xinput1_3.dll", L"xinput9_1_0.dll" };
        for (int i = 0; i < 3 && !RealXInputGetState; ++i) {
            HMODULE xi = GetModuleHandleW(xinputMods[i]);
            if (xi) {
                RealXInputGetState = reinterpret_cast<PFN_XInputGetState>(k32GetProc(xi, "XInputGetState"));
            }
        }
    }

    if (!RealCreateDXGIFactory) {
        HMODULE dxgi = GetModuleHandleW(L"dxgi.dll");
        if (dxgi) {
            RealCreateDXGIFactory = reinterpret_cast<PFN_CreateDXGIFactory>(k32GetProc(dxgi, "CreateDXGIFactory"));
            RealCreateDXGIFactory1 = reinterpret_cast<PFN_CreateDXGIFactory1>(k32GetProc(dxgi, "CreateDXGIFactory1"));
            RealCreateDXGIFactory2 = reinterpret_cast<PFN_CreateDXGIFactory2>(k32GetProc(dxgi, "CreateDXGIFactory2"));
        }
    }

    if (!RealD3D11CreateDevice || !RealD3D11CreateDeviceAndSwapChain) {
        HMODULE d3d11 = GetModuleHandleW(L"d3d11.dll");
        if (d3d11) {
            if (!RealD3D11CreateDevice) {
                RealD3D11CreateDevice = reinterpret_cast<PFN_D3D11CreateDevice>(
                    k32GetProc(d3d11, "D3D11CreateDevice"));
            }
            if (!RealD3D11CreateDeviceAndSwapChain) {
                RealD3D11CreateDeviceAndSwapChain = reinterpret_cast<PFN_D3D11CreateDeviceAndSwapChain>(
                    k32GetProc(d3d11, "D3D11CreateDeviceAndSwapChain"));
            }
        }
    }
}

void PatchVTableSlot(void** vtable, int index, void* hookFn, void** outOrig) {
    if (!vtable || !hookFn) {
        return;
    }
    if (vtable[index] == hookFn) {
        return;
    }
    DWORD oldProt = 0;
    if (VirtualProtect(&vtable[index], sizeof(void*), PAGE_EXECUTE_READWRITE, &oldProt)) {
        if (outOrig && *outOrig == nullptr) {
            *outOrig = vtable[index];
        }
        vtable[index] = hookFn;
        VirtualProtect(&vtable[index], sizeof(void*), oldProt, &oldProt);
    }
}

LONG ScaleCoord(LONG value, LONG targetExtent, LONG sourceExtent) {
    if (sourceExtent <= 0 || targetExtent <= 0) {
        return value;
    }
    return MulDiv(value, targetExtent, sourceExtent);
}

LRESULT CALLBACK ShimWndProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam) {
    WNDPROC orig = g_OrigWndProc;
    if (!orig) {
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    if (msg == WM_CANDIED_SYNTH_MOUSE) {
        UINT realMsg = static_cast<UINT>(LOWORD(wParam));
        WPARAM realWParam = static_cast<WPARAM>(HIWORD(wParam));
        return CallWindowProcW(orig, hwnd, realMsg, realWParam, lParam);
    }

    if (msg == WM_CANDIED_SYNTH_KEY) {
        UINT realMsg = static_cast<UINT>(LOWORD(wParam));
        WPARAM realVk = static_cast<WPARAM>(HIWORD(wParam));
        return CallWindowProcW(orig, hwnd, realMsg, realVk, lParam);
    }

    if (msg == WM_CANDIED_INPUT_CONTROL) {
        if (wParam == CANDIED_INPUT_CTRL_ACQUIRE_HUMAN) {
            RestoreCursorHideBalance();
            if (RealSetFocus) {
                RealSetFocus(hwnd);
            }
            CallWindowProcW(orig, hwnd, WM_ACTIVATEAPP, TRUE, 0);
            CallWindowProcW(orig, hwnd, WM_ACTIVATE, WA_ACTIVE, 0);
        } else if (wParam == CANDIED_INPUT_CTRL_RELEASE_FOCUS) {
            ReleaseLockedCursorAndShow();
        } else if (wParam == CANDIED_INPUT_CTRL_ENTER_AGENT) {
            ReleaseLockedCursorAndShow();
            CallWindowProcW(orig, hwnd, WM_ACTIVATEAPP, TRUE, 0);
            CallWindowProcW(orig, hwnd, WM_ACTIVATE, WA_ACTIVE, 0);
        }
        return 0;
    }

    if (msg == WM_INPUT && IsShimLive()) {
        if (IsHumanInputActive()) {
            WPARAM fwdWParam = (GET_RAWINPUT_CODE_WPARAM(wParam) == RIM_INPUTSINK) ? RIM_INPUT : wParam;
            return CallWindowProcW(orig, hwnd, WM_INPUT, fwdWParam, lParam);
        }
        DefWindowProcW(hwnd, msg, wParam, lParam);
        return 0;
    }

    if (msg == WM_MOUSEACTIVATE && IsShimLive()) {
        if (IsAgentModeActive()) {
            return MA_NOACTIVATEANDEAT;
        }
        NotifyParentStageClicked(hwnd);
        if (RealSetFocus) {
            RealSetFocus(hwnd);
        }
        return CallWindowProcW(orig, hwnd, msg, wParam, lParam);
    }

    if (IsShimLive() && IsAgentModeActive()) {
        if ((msg == WM_ACTIVATE && LOWORD(wParam) == WA_INACTIVE) ||
            (msg == WM_ACTIVATEAPP && wParam == FALSE) ||
            msg == WM_KILLFOCUS) {
            return 0;
        }
    }

    if (msg == WM_CANDIED_SYNTH_RESIZE) {
        LONG virtW = 1920, virtH = 1080;
        ReadVirtualDimensions(virtW, virtH);
        g_LastReportedVirtW = virtW;
        g_LastReportedVirtH = virtH;
        g_AllowSyntheticResize = true;
        LRESULT r = CallWindowProcW(orig, hwnd, WM_SIZE, SIZE_RESTORED, MAKELPARAM(virtW, virtH));
        g_AllowSyntheticResize = false;
        return r;
    }

    if (msg == WM_WINDOWPOSCHANGED && lParam != 0 && IsVirtualizationActive()) {
        LONG virtW = 1920, virtH = 1080;
        ReadVirtualDimensions(virtW, virtH);
        WINDOWPOS wp = *reinterpret_cast<const WINDOWPOS*>(lParam);
        if ((wp.flags & SWP_NOSIZE) == 0 && !g_AllowSyntheticResize &&
            g_LastReportedVirtW == virtW && g_LastReportedVirtH == virtH) {
            wp.flags |= SWP_NOSIZE;
            wp.cx = virtW;
            wp.cy = virtH;
            return CallWindowProcW(orig, hwnd, msg, wParam, reinterpret_cast<LPARAM>(&wp));
        }
    }

    if (msg == WM_SIZE && wParam != SIZE_MINIMIZED && IsVirtualizationActive()) {
        LONG virtW = 1920, virtH = 1080;
        ReadVirtualDimensions(virtW, virtH);

        if (!g_AllowSyntheticResize && g_LastReportedVirtW == virtW && g_LastReportedVirtH == virtH) {
            return 0;
        }

        g_LastReportedVirtW = virtW;
        g_LastReportedVirtH = virtH;
        return CallWindowProcW(orig, hwnd, msg, wParam, MAKELPARAM(virtW, virtH));
    }

    if (msg == WM_STYLECHANGING && lParam != 0 && IsEmbeddedStudioWindow(hwnd)) {
        STYLESTRUCT* ss = reinterpret_cast<STYLESTRUCT*>(lParam);
        int idx = static_cast<int>(wParam);
        if (idx == GWL_STYLE) {
            ss->styleNew = static_cast<DWORD>(SanitizeChildStyle(static_cast<LONG_PTR>(ss->styleNew)));
        } else if (idx == GWL_EXSTYLE) {
            ss->styleNew = static_cast<DWORD>(SanitizeChildExStyle(static_cast<LONG_PTR>(ss->styleNew)));
        }
        return CallWindowProcW(orig, hwnd, msg, wParam, lParam);
    }

    if (msg == WM_GETMINMAXINFO && lParam != 0) {
        LRESULT r = CallWindowProcW(orig, hwnd, msg, wParam, lParam);
        MINMAXINFO* mmi = reinterpret_cast<MINMAXINFO*>(lParam);
        if (mmi->ptMaxTrackSize.x < 4096) mmi->ptMaxTrackSize.x = 4096;
        if (mmi->ptMaxTrackSize.y < 4096) mmi->ptMaxTrackSize.y = 4096;
        return r;
    }

    if (msg == WM_KEYDOWN || msg == WM_KEYUP || msg == WM_SYSKEYDOWN || msg == WM_SYSKEYUP || msg == WM_CHAR) {
        if (IsShimLive() && !IsHumanInputActive()) {
            return 0;
        }
    }

    if (msg == WM_MOUSEMOVE ||
        msg == WM_LBUTTONDOWN || msg == WM_LBUTTONUP || msg == WM_LBUTTONDBLCLK ||
        msg == WM_RBUTTONDOWN || msg == WM_RBUTTONUP || msg == WM_RBUTTONDBLCLK ||
        msg == WM_MBUTTONDOWN || msg == WM_MBUTTONUP || msg == WM_MBUTTONDBLCLK ||
        msg == WM_XBUTTONDOWN || msg == WM_XBUTTONUP || msg == WM_XBUTTONDBLCLK ||
        msg == WM_MOUSEWHEEL || msg == WM_MOUSEHWHEEL || msg == WM_MOUSEHOVER) {
        if (IsShimLive() && !IsHumanInputActive()) {
            if (!IsAgentModeActive() &&
                (msg == WM_LBUTTONDOWN || msg == WM_RBUTTONDOWN || msg == WM_MBUTTONDOWN || msg == WM_XBUTTONDOWN)) {
                NotifyParentStageClicked(hwnd);
                if (RealSetFocus) {
                    RealSetFocus(hwnd);
                }
            }
            return 0;
        }

        if ((msg == WM_LBUTTONDOWN || msg == WM_RBUTTONDOWN || msg == WM_MBUTTONDOWN) &&
            RealGetFocus && RealGetFocus() != hwnd && RealSetFocus) {
            RealSetFocus(hwnd);
        }

        if (IsVirtualizationActive() && msg != WM_MOUSEWHEEL && msg != WM_MOUSEHWHEEL) {
            RECT phys{};
            if (RealGetClientRect && RealGetClientRect(hwnd, &phys)) {
                LONG physW = phys.right - phys.left;
                LONG physH = phys.bottom - phys.top;
                LONG virtW = 1920, virtH = 1080;
                ReadVirtualDimensions(virtW, virtH);
                if (physW > 0 && physH > 0) {
                    int px = GET_X_LPARAM(lParam);
                    int py = GET_Y_LPARAM(lParam);
                    int vx = ScaleCoord(px, virtW, physW);
                    int vy = ScaleCoord(py, virtH, physH);
                    LPARAM scaled = (static_cast<LPARAM>(static_cast<WORD>(static_cast<short>(vy))) << 16) |
                                    static_cast<WORD>(static_cast<short>(vx));
                    return CallWindowProcW(orig, hwnd, msg, wParam, scaled);
                }
            }
        }
    }

    if (msg == WM_NCDESTROY) {
        LRESULT r = CallWindowProcW(orig, hwnd, msg, wParam, lParam);
        EnterCriticalSection(&g_WndLock);
        if (g_SubclassedHwnd == hwnd) {
            g_SubclassedHwnd = nullptr;
            g_OrigWndProc = nullptr;
            if (g_Header) {
                InterlockedExchange(&g_Header->Subclassed, 0);
            }
        }
        LeaveCriticalSection(&g_WndLock);
        return r;
    }

    return CallWindowProcW(orig, hwnd, msg, wParam, lParam);
}

void EnsureHwndSubclassed(HWND hwnd) {
    if (!hwnd || !IsWindow(hwnd) || !g_LocksInitialized) {
        return;
    }

    if (g_SubclassedHwnd == hwnd) {
        return;
    }

    EnterCriticalSection(&g_WndLock);
    if (g_SubclassedHwnd != hwnd) {
        WNDPROC currentProc = reinterpret_cast<WNDPROC>(GetWindowLongPtrW(hwnd, GWLP_WNDPROC));
        if (currentProc && currentProc != ShimWndProc) {
            LONG_PTR prev = SetWindowLongPtrW(hwnd, GWLP_WNDPROC, reinterpret_cast<LONG_PTR>(ShimWndProc));
            if (prev != 0) {
                g_OrigWndProc = reinterpret_cast<WNDPROC>(prev);
                g_SubclassedHwnd = hwnd;
                if (g_Header) {
                    InterlockedExchange(&g_Header->Subclassed, 1);
                }
            }
        }
    }
    LeaveCriticalSection(&g_WndLock);
}

BOOL WINAPI HookedGetClientRect(HWND hWnd, LPRECT lpRect) {
    if (!lpRect) {
        return FALSE;
    }
    if (!RealGetClientRect) {
        EnsureCoreApiPointers();
    }
    BOOL ok = RealGetClientRect ? RealGetClientRect(hWnd, lpRect) : FALSE;
    if (ok && IsVirtualizationActive() && IsTrackedHwnd(hWnd)) {
        LONG virtW = 1920, virtH = 1080;
        ReadVirtualDimensions(virtW, virtH);
        lpRect->left = 0;
        lpRect->top = 0;
        lpRect->right = virtW;
        lpRect->bottom = virtH;
    }
    return ok;
}

BOOL WINAPI HookedScreenToClient(HWND hWnd, LPPOINT lpPoint) {
    if (!lpPoint) {
        return FALSE;
    }
    if (!RealScreenToClient) {
        EnsureCoreApiPointers();
    }
    BOOL ok = RealScreenToClient ? RealScreenToClient(hWnd, lpPoint) : FALSE;
    if (ok && IsVirtualizationActive() && IsTrackedHwnd(hWnd) && RealGetClientRect) {
        RECT phys{};
        if (RealGetClientRect(hWnd, &phys)) {
            LONG physW = phys.right - phys.left;
            LONG physH = phys.bottom - phys.top;
            LONG virtW = 1920, virtH = 1080;
            ReadVirtualDimensions(virtW, virtH);
            if (physW > 0 && physH > 0) {
                lpPoint->x = ScaleCoord(lpPoint->x, virtW, physW);
                lpPoint->y = ScaleCoord(lpPoint->y, virtH, physH);
            }
        }
    }
    return ok;
}

BOOL WINAPI HookedClientToScreen(HWND hWnd, LPPOINT lpPoint) {
    if (!lpPoint) {
        return FALSE;
    }
    if (!RealClientToScreen) {
        EnsureCoreApiPointers();
    }
    if (IsVirtualizationActive() && IsTrackedHwnd(hWnd) && RealGetClientRect) {
        RECT phys{};
        if (RealGetClientRect(hWnd, &phys)) {
            LONG physW = phys.right - phys.left;
            LONG physH = phys.bottom - phys.top;
            LONG virtW = 1920, virtH = 1080;
            ReadVirtualDimensions(virtW, virtH);
            if (physW > 0 && physH > 0) {
                lpPoint->x = ScaleCoord(lpPoint->x, physW, virtW);
                lpPoint->y = ScaleCoord(lpPoint->y, physH, virtH);
            }
        }
    }
    return RealClientToScreen ? RealClientToScreen(hWnd, lpPoint) : FALSE;
}

BOOL WINAPI HookedClipCursor(const RECT* lpRect) {
    if (!RealClipCursor) {
        EnsureCoreApiPointers();
    }
    if (!RealClipCursor) {
        return FALSE;
    }
    if (IsShimLive() && lpRect != nullptr && !IsHumanInputActive()) {
        RealClipCursor(nullptr);
        return TRUE;
    }
    if (!lpRect || !IsVirtualizationActive()) {
        return RealClipCursor(lpRect);
    }

    HWND tracked = ReadTrackedTargetHwnd();
    if (tracked && RealGetClientRect && RealClientToScreen) {
        RECT phys{};
        if (RealGetClientRect(tracked, &phys)) {
            POINT tl{ phys.left, phys.top };
            POINT br{ phys.right, phys.bottom };
            RealClientToScreen(tracked, &tl);
            RealClientToScreen(tracked, &br);

            RECT clamped = *lpRect;
            if (clamped.left < tl.x) clamped.left = tl.x;
            if (clamped.top < tl.y) clamped.top = tl.y;
            if (clamped.right > br.x) clamped.right = br.x;
            if (clamped.bottom > br.y) clamped.bottom = br.y;
            if (clamped.right > clamped.left && clamped.bottom > clamped.top) {
                return RealClipCursor(&clamped);
            }
            RECT bounds{ tl.x, tl.y, br.x, br.y };
            return RealClipCursor(&bounds);
        }
    }

    return RealClipCursor(lpRect);
}

BOOL WINAPI HookedRegisterRawInputDevices(PCRAWINPUTDEVICE pRawInputDevices, UINT uiNumDevices, UINT cbSize) {
    if (!RealRegisterRawInputDevices) {
        EnsureCoreApiPointers();
    }
    if (!RealRegisterRawInputDevices) {
        return FALSE;
    }
    if (!pRawInputDevices || uiNumDevices == 0 || uiNumDevices > 64 || cbSize != sizeof(RAWINPUTDEVICE)) {
        return RealRegisterRawInputDevices(pRawInputDevices, uiNumDevices, cbSize);
    }

    RAWINPUTDEVICE patched[64]{};
    bool modified = false;
    HWND fallbackTarget = ReadTrackedTargetHwnd();

    for (UINT i = 0; i < uiNumDevices; ++i) {
        patched[i] = pRawInputDevices[i];
        if ((patched[i].dwFlags & RIDEV_REMOVE) != 0) {
            continue;
        }

        HWND target = patched[i].hwndTarget;
        if (target == nullptr) {
            target = fallbackTarget;
            if (target != nullptr) {
                patched[i].hwndTarget = target;
                modified = true;
            }
        }

        if (target != nullptr) {
            if ((patched[i].dwFlags & RIDEV_INPUTSINK) == 0) {
                patched[i].dwFlags |= RIDEV_INPUTSINK;
                modified = true;
            }
            if (g_CandidateHwnd == nullptr && IsWindow(target)) {
                g_CandidateHwnd = target;
            }
            if (IsWindow(target)) {
                EnsureHwndSubclassed(target);
            }
        }
    }

    if (modified) {
        if (RealRegisterRawInputDevices(patched, uiNumDevices, cbSize)) {
            return TRUE;
        }
    }

    return RealRegisterRawInputDevices(pRawInputDevices, uiNumDevices, cbSize);
}

HWND WINAPI HookedGetForegroundWindow() {
    if (!RealGetForegroundWindow) {
        EnsureCoreApiPointers();
    }
    HWND t = GetVirtualForegroundTarget();
    if (t != nullptr) {
        return t;
    }
    return RealGetForegroundWindow ? RealGetForegroundWindow() : nullptr;
}

HWND WINAPI HookedGetActiveWindow() {
    if (!RealGetActiveWindow) {
        EnsureCoreApiPointers();
    }
    HWND t = GetVirtualForegroundTarget();
    if (t != nullptr) {
        return t;
    }
    return RealGetActiveWindow ? RealGetActiveWindow() : nullptr;
}

HWND WINAPI HookedGetFocus() {
    if (!RealGetFocus) {
        EnsureCoreApiPointers();
    }
    HWND t = GetVirtualForegroundTarget();
    if (t != nullptr) {
        return t;
    }
    return RealGetFocus ? RealGetFocus() : nullptr;
}

SHORT WINAPI HookedGetAsyncKeyState(int vKey) {
    if (!RealGetAsyncKeyState) {
        EnsureCoreApiPointers();
    }
    if (IsShimLive() && !IsHumanInputActive()) {
        return 0;
    }
    return RealGetAsyncKeyState ? RealGetAsyncKeyState(vKey) : 0;
}

SHORT WINAPI HookedGetKeyState(int nVirtKey) {
    if (!RealGetKeyState) {
        EnsureCoreApiPointers();
    }
    if (IsShimLive() && !IsHumanInputActive()) {
        return 0;
    }
    return RealGetKeyState ? RealGetKeyState(nVirtKey) : 0;
}

DWORD WINAPI HookedXInputGetState(DWORD dwUserIndex, CandiedXInputState* pState) {
    if (!RealXInputGetState) {
        EnsureCoreApiPointers();
    }
    if (!RealXInputGetState) {
        return ERROR_DEVICE_NOT_CONNECTED;
    }
    DWORD res = RealXInputGetState(dwUserIndex, pState);
    if (res == ERROR_SUCCESS && pState != nullptr && IsShimLive() && !IsHumanInputActive()) {
        memset(&pState->Gamepad, 0, sizeof(pState->Gamepad));
    }
    return res;
}

HWND WINAPI HookedSetParent(HWND hWndChild, HWND hWndNewParent) {
    if (!RealSetParent) {
        EnsureCoreApiPointers();
    }
    if (IsEmbeddedStudioWindow(hWndChild)) {
        HWND desktop = GetDesktopWindow();
        if (hWndNewParent == nullptr || hWndNewParent == desktop) {
            return g_EmbeddedParentHwnd ? g_EmbeddedParentHwnd : GetAncestor(hWndChild, GA_PARENT);
        }
    }
    return RealSetParent ? RealSetParent(hWndChild, hWndNewParent) : nullptr;
}

LONG WINAPI HookedSetWindowLongW(HWND hWnd, int nIndex, LONG dwNewLong) {
    if (!RealSetWindowLongW) {
        EnsureCoreApiPointers();
    }
    if (IsEmbeddedStudioWindow(hWnd)) {
        if (nIndex == GWL_STYLE) {
            dwNewLong = static_cast<LONG>(SanitizeChildStyle(static_cast<LONG_PTR>(dwNewLong)));
        } else if (nIndex == GWL_EXSTYLE) {
            dwNewLong = static_cast<LONG>(SanitizeChildExStyle(static_cast<LONG_PTR>(dwNewLong)));
        }
    }
    return RealSetWindowLongW ? RealSetWindowLongW(hWnd, nIndex, dwNewLong) : 0;
}

LONG WINAPI HookedSetWindowLongA(HWND hWnd, int nIndex, LONG dwNewLong) {
    if (!RealSetWindowLongA) {
        EnsureCoreApiPointers();
    }
    if (IsEmbeddedStudioWindow(hWnd)) {
        if (nIndex == GWL_STYLE) {
            dwNewLong = static_cast<LONG>(SanitizeChildStyle(static_cast<LONG_PTR>(dwNewLong)));
        } else if (nIndex == GWL_EXSTYLE) {
            dwNewLong = static_cast<LONG>(SanitizeChildExStyle(static_cast<LONG_PTR>(dwNewLong)));
        }
    }
    return RealSetWindowLongA ? RealSetWindowLongA(hWnd, nIndex, dwNewLong) : 0;
}

#ifdef _WIN64
LONG_PTR WINAPI HookedSetWindowLongPtrW(HWND hWnd, int nIndex, LONG_PTR dwNewLong) {
    if (!RealSetWindowLongPtrW) {
        EnsureCoreApiPointers();
    }
    if (IsEmbeddedStudioWindow(hWnd)) {
        if (nIndex == GWL_STYLE) {
            dwNewLong = SanitizeChildStyle(dwNewLong);
        } else if (nIndex == GWL_EXSTYLE) {
            dwNewLong = SanitizeChildExStyle(dwNewLong);
        }
    }
    return RealSetWindowLongPtrW ? RealSetWindowLongPtrW(hWnd, nIndex, dwNewLong) : 0;
}

LONG_PTR WINAPI HookedSetWindowLongPtrA(HWND hWnd, int nIndex, LONG_PTR dwNewLong) {
    if (!RealSetWindowLongPtrA) {
        EnsureCoreApiPointers();
    }
    if (IsEmbeddedStudioWindow(hWnd)) {
        if (nIndex == GWL_STYLE) {
            dwNewLong = SanitizeChildStyle(dwNewLong);
        } else if (nIndex == GWL_EXSTYLE) {
            dwNewLong = SanitizeChildExStyle(dwNewLong);
        }
    }
    return RealSetWindowLongPtrA ? RealSetWindowLongPtrA(hWnd, nIndex, dwNewLong) : 0;
}
#endif

BOOL WINAPI HookedSetWindowPos(HWND hWnd, HWND hWndInsertAfter, int X, int Y, int cx, int cy, UINT uFlags) {
    if (!RealSetWindowPos) {
        EnsureCoreApiPointers();
    }
    if (IsEmbeddedStudioWindow(hWnd)) {
        HWND parent = GetAncestor(hWnd, GA_PARENT);
        if (parent == nullptr || parent == GetDesktopWindow()) {
            parent = g_EmbeddedParentHwnd;
        }
        if (parent && IsWindow(parent) && RealGetClientRect) {
            RECT parentRect{};
            if (RealGetClientRect(parent, &parentRect)) {
                LONG parentW = parentRect.right - parentRect.left;
                LONG parentH = parentRect.bottom - parentRect.top;
                if (parentW > 0 && parentH > 0) {
                    X = 0;
                    Y = 0;
                    cx = static_cast<int>(parentW);
                    cy = static_cast<int>(parentH);
                }
            }
        }
        hWndInsertAfter = nullptr;
        uFlags = (uFlags & ~static_cast<UINT>(SWP_HIDEWINDOW)) | static_cast<UINT>(SWP_NOZORDER);
    }
    return RealSetWindowPos ? RealSetWindowPos(hWnd, hWndInsertAfter, X, Y, cx, cy, uFlags) : FALSE;
}

BOOL WINAPI HookedMoveWindow(HWND hWnd, int X, int Y, int nWidth, int nHeight, BOOL bRepaint) {
    if (!RealMoveWindow) {
        EnsureCoreApiPointers();
    }
    if (IsEmbeddedStudioWindow(hWnd)) {
        HWND parent = GetAncestor(hWnd, GA_PARENT);
        if (parent == nullptr || parent == GetDesktopWindow()) {
            parent = g_EmbeddedParentHwnd;
        }
        if (parent && IsWindow(parent) && RealGetClientRect) {
            RECT parentRect{};
            if (RealGetClientRect(parent, &parentRect)) {
                LONG parentW = parentRect.right - parentRect.left;
                LONG parentH = parentRect.bottom - parentRect.top;
                if (parentW > 0 && parentH > 0) {
                    X = 0;
                    Y = 0;
                    nWidth = static_cast<int>(parentW);
                    nHeight = static_cast<int>(parentH);
                }
            }
        }
    }
    return RealMoveWindow ? RealMoveWindow(hWnd, X, Y, nWidth, nHeight, bRepaint) : FALSE;
}

bool IsSupportedBgraOrRgbaFormat(DXGI_FORMAT fmt, bool& outSwapRb) {
    switch (fmt) {
        case DXGI_FORMAT_B8G8R8A8_UNORM:
        case DXGI_FORMAT_B8G8R8A8_UNORM_SRGB:
        case DXGI_FORMAT_B8G8R8A8_TYPELESS:
        case DXGI_FORMAT_B8G8R8X8_UNORM:
        case DXGI_FORMAT_B8G8R8X8_UNORM_SRGB:
        case DXGI_FORMAT_B8G8R8X8_TYPELESS:
            outSwapRb = false;
            return true;
        case DXGI_FORMAT_R8G8B8A8_UNORM:
        case DXGI_FORMAT_R8G8B8A8_UNORM_SRGB:
        case DXGI_FORMAT_R8G8B8A8_TYPELESS:
            outSwapRb = true;
            return true;
        default:
            outSwapRb = false;
            return false;
    }
}

void TryCaptureSwapChainFrame(IDXGISwapChain* pSwapChain) {
    if (!g_Header || !g_PixelBuffer || !pSwapChain) {
        return;
    }

    LONG reqSeq = InterlockedCompareExchange(&g_Header->CaptureRequestSeq, 0, 0);
    LONG readySeq = InterlockedCompareExchange(&g_Header->CaptureReadySeq, 0, 0);
    if (reqSeq == readySeq || reqSeq == 0) {
        return;
    }

    if (!TryEnterCriticalSection(&g_CaptureLock)) {
        return;
    }

    reqSeq = InterlockedCompareExchange(&g_Header->CaptureRequestSeq, 0, 0);
    readySeq = InterlockedCompareExchange(&g_Header->CaptureReadySeq, 0, 0);
    if (reqSeq != readySeq) {
        ID3D11Texture2D* pBackBuffer = nullptr;
        if (SUCCEEDED(pSwapChain->GetBuffer(0, __uuidof(ID3D11Texture2D), reinterpret_cast<void**>(&pBackBuffer))) && pBackBuffer) {
            D3D11_TEXTURE2D_DESC desc{};
            pBackBuffer->GetDesc(&desc);

            bool swapRb = false;
            UINT stride = desc.Width * 4u;
            uint64_t totalBytes = static_cast<uint64_t>(stride) * static_cast<uint64_t>(desc.Height);

            if (desc.Width > 0 && desc.Height > 0 &&
                totalBytes <= g_Header->MaxPixelBytes &&
                IsSupportedBgraOrRgbaFormat(desc.Format, swapRb)) {
                ID3D11Device* pDevice = nullptr;
                pBackBuffer->GetDevice(&pDevice);
                if (pDevice) {
                    ID3D11DeviceContext* pCtx = nullptr;
                    pDevice->GetImmediateContext(&pCtx);
                    if (pCtx) {
                        if (g_CachedDevice != pDevice ||
                            g_CachedWidth != desc.Width ||
                            g_CachedHeight != desc.Height ||
                            g_CachedFormat != desc.Format) {
                            ReleaseCaptureResources();
                            g_CachedDevice = pDevice;
                            g_CachedDevice->AddRef();
                            g_CachedWidth = desc.Width;
                            g_CachedHeight = desc.Height;
                            g_CachedFormat = desc.Format;
                        }

                        if (!g_CachedStaging) {
                            D3D11_TEXTURE2D_DESC stDesc = desc;
                            stDesc.SampleDesc.Count = 1;
                            stDesc.SampleDesc.Quality = 0;
                            stDesc.Usage = D3D11_USAGE_STAGING;
                            stDesc.BindFlags = 0;
                            stDesc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
                            stDesc.MiscFlags = 0;
                            pDevice->CreateTexture2D(&stDesc, nullptr, &g_CachedStaging);
                        }

                        ID3D11Texture2D* pCopySrc = pBackBuffer;
                        if (desc.SampleDesc.Count > 1) {
                            if (!g_CachedResolve) {
                                D3D11_TEXTURE2D_DESC resDesc = desc;
                                resDesc.SampleDesc.Count = 1;
                                resDesc.SampleDesc.Quality = 0;
                                resDesc.Usage = D3D11_USAGE_DEFAULT;
                                resDesc.BindFlags = 0;
                                resDesc.CPUAccessFlags = 0;
                                resDesc.MiscFlags = 0;
                                pDevice->CreateTexture2D(&resDesc, nullptr, &g_CachedResolve);
                            }

                            if (g_CachedResolve) {
                                DXGI_FORMAT resolveFmt = desc.Format;
                                if (resolveFmt == DXGI_FORMAT_R8G8B8A8_TYPELESS) resolveFmt = DXGI_FORMAT_R8G8B8A8_UNORM;
                                if (resolveFmt == DXGI_FORMAT_B8G8R8A8_TYPELESS) resolveFmt = DXGI_FORMAT_B8G8R8A8_UNORM;
                                pCtx->ResolveSubresource(g_CachedResolve, 0, pBackBuffer, 0, resolveFmt);
                                pCopySrc = g_CachedResolve;
                            }
                        }

                        if (g_CachedStaging && (desc.SampleDesc.Count <= 1 || g_CachedResolve)) {
                            pCtx->CopyResource(g_CachedStaging, pCopySrc);
                            D3D11_MAPPED_SUBRESOURCE mapped{};
                            if (SUCCEEDED(pCtx->Map(g_CachedStaging, 0, D3D11_MAP_READ, 0, &mapped))) {
                                const uint8_t* srcBase = static_cast<const uint8_t*>(mapped.pData);
                                for (UINT y = 0; y < desc.Height; ++y) {
                                    const uint8_t* srcRow = srcBase + static_cast<size_t>(y) * mapped.RowPitch;
                                    uint8_t* dstRow = g_PixelBuffer + static_cast<size_t>(y) * stride;
                                    if (!swapRb) {
                                        for (UINT x = 0; x < desc.Width; ++x) {
                                            size_t off = static_cast<size_t>(x) * 4u;
                                            dstRow[off + 0] = srcRow[off + 0];
                                            dstRow[off + 1] = srcRow[off + 1];
                                            dstRow[off + 2] = srcRow[off + 2];
                                            dstRow[off + 3] = 255;
                                        }
                                    } else {
                                        for (UINT x = 0; x < desc.Width; ++x) {
                                            size_t off = static_cast<size_t>(x) * 4u;
                                            dstRow[off + 0] = srcRow[off + 2];
                                            dstRow[off + 1] = srcRow[off + 1];
                                            dstRow[off + 2] = srcRow[off + 0];
                                            dstRow[off + 3] = 255;
                                        }
                                    }
                                }
                                pCtx->Unmap(g_CachedStaging, 0);

                                InterlockedExchange(&g_Header->CapturedWidth, static_cast<LONG>(desc.Width));
                                InterlockedExchange(&g_Header->CapturedHeight, static_cast<LONG>(desc.Height));
                                InterlockedExchange(&g_Header->CapturedStride, static_cast<LONG>(stride));
                                InterlockedExchange(&g_Header->CaptureFormat, 1);
                                MemoryBarrier();
                                InterlockedExchange(&g_Header->CaptureReadySeq, reqSeq);
                            }
                        }

                        pCtx->Release();
                    }
                    pDevice->Release();
                }
            }

            pBackBuffer->Release();
        }
    }

    LeaveCriticalSection(&g_CaptureLock);
}

bool IsSwapChainStretchCapable(IDXGISwapChain* pSwapChain) {
    if (!pSwapChain) {
        return false;
    }

    bool capable = true;
    IDXGISwapChain1* sc1 = nullptr;
    if (SUCCEEDED(pSwapChain->QueryInterface(__uuidof(IDXGISwapChain1), reinterpret_cast<void**>(&sc1))) && sc1) {
        DXGI_SWAP_CHAIN_DESC1 d1{};
        tls_InInternalDxgiCall++;
        HRESULT hr = OrigGetDesc1 ? OrigGetDesc1(sc1, &d1) : sc1->GetDesc1(&d1);
        tls_InInternalDxgiCall--;
        if (SUCCEEDED(hr)) {
            bool isFlip = (d1.SwapEffect == DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL ||
                           d1.SwapEffect == DXGI_SWAP_EFFECT_FLIP_DISCARD);
            if (isFlip && d1.Scaling == DXGI_SCALING_NONE) {
                capable = false;
            }
        }
        sc1->Release();
    }
    return capable;
}

void HandlePresentPreActions(IDXGISwapChain* pSwapChain) {
    if (tls_InInternalDxgiCall > 0 || !pSwapChain) {
        return;
    }

    HWND outputHwnd = nullptr;
    if (OrigGetDesc) {
        tls_InInternalDxgiCall++;
        DXGI_SWAP_CHAIN_DESC desc{};
        if (SUCCEEDED(OrigGetDesc(pSwapChain, &desc))) {
            outputHwnd = desc.OutputWindow;
        }
        tls_InInternalDxgiCall--;
    }

    bool isRelevantHwnd = (outputHwnd == nullptr || IsTrackedHwnd(outputHwnd) || ReadTrackedTargetHwnd() == nullptr);
    bool stretchCapable = IsSwapChainStretchCapable(pSwapChain);

    if (g_Header && isRelevantHwnd && stretchCapable) {
        InterlockedExchange(&g_Header->DxgiHooked, 1);
    }

    if (outputHwnd && IsWindow(outputHwnd)) {
        if (g_Header) {
            InterlockedExchange64(&g_Header->DxgiOutputHwnd, static_cast<LONG64>(reinterpret_cast<ULONG_PTR>(outputHwnd)));
        }

        if (!g_CandidateHwnd) {
            g_CandidateHwnd = outputHwnd;
        }

        HWND tracked = ReadTrackedTargetHwnd();
        if (tracked == outputHwnd) {
            EnsureHwndSubclassed(outputHwnd);

            if (g_Header && stretchCapable) {
                LONG seq = InterlockedCompareExchange(&g_Header->ConfigSequence, 0, 0);
                bool needInitialSync = (!g_InitialVirtualSizePosted && g_LastReportedVirtW == 0);
                if (seq != g_LastAppliedConfigSeq || needInitialSync) {
                    g_LastAppliedConfigSeq = seq;
                    g_InitialVirtualSizePosted = true;
                    LONG virtW = 1920, virtH = 1080;
                    ReadVirtualDimensions(virtW, virtH);
                    PostMessageW(outputHwnd, WM_CANDIED_SYNTH_RESIZE, 0, MAKELPARAM(virtW, virtH));
                }
            }
        }
    }

    TryCaptureSwapChainFrame(pSwapChain);
}

HRESULT STDMETHODCALLTYPE HookedPresent(IDXGISwapChain* pSwapChain, UINT SyncInterval, UINT Flags) {
    HandlePresentPreActions(pSwapChain);
    return OrigPresent(pSwapChain, SyncInterval, Flags);
}

HRESULT STDMETHODCALLTYPE HookedPresent1(
    IDXGISwapChain1* pSwapChain,
    UINT SyncInterval,
    UINT PresentFlags,
    const DXGI_PRESENT_PARAMETERS* pPresentParameters) {
    HandlePresentPreActions(pSwapChain);
    return OrigPresent1(pSwapChain, SyncInterval, PresentFlags, pPresentParameters);
}

HRESULT STDMETHODCALLTYPE HookedGetDesc(IDXGISwapChain* pSwapChain, DXGI_SWAP_CHAIN_DESC* pDesc) {
    HRESULT hr = OrigGetDesc(pSwapChain, pDesc);
    if (SUCCEEDED(hr) && pDesc && tls_InInternalDxgiCall == 0 && IsVirtualizationActive()) {
        if (IsTrackedHwnd(pDesc->OutputWindow) || ReadTrackedTargetHwnd() == nullptr) {
            LONG virtW = 1920, virtH = 1080;
            ReadVirtualDimensions(virtW, virtH);
            if (pDesc->BufferDesc.Width >= 200) {
                pDesc->BufferDesc.Width = static_cast<UINT>(virtW);
                pDesc->BufferDesc.Height = static_cast<UINT>(virtH);
            }
        }
    }
    return hr;
}

HRESULT STDMETHODCALLTYPE HookedGetDesc1(IDXGISwapChain1* pSwapChain, DXGI_SWAP_CHAIN_DESC1* pDesc) {
    HRESULT hr = OrigGetDesc1(pSwapChain, pDesc);
    if (SUCCEEDED(hr) && pDesc && tls_InInternalDxgiCall == 0 && IsVirtualizationActive()) {
        LONG virtW = 1920, virtH = 1080;
        ReadVirtualDimensions(virtW, virtH);
        if (pDesc->Width >= 200) {
            pDesc->Width = static_cast<UINT>(virtW);
            pDesc->Height = static_cast<UINT>(virtH);
        }
    }
    return hr;
}

HRESULT STDMETHODCALLTYPE HookedResizeBuffers(
    IDXGISwapChain* pSwapChain,
    UINT BufferCount,
    UINT Width,
    UINT Height,
    DXGI_FORMAT NewFormat,
    UINT SwapChainFlags) {
    if (tls_InInternalDxgiCall == 0) {
        HWND outputHwnd = nullptr;
        if (OrigGetDesc) {
            tls_InInternalDxgiCall++;
            DXGI_SWAP_CHAIN_DESC desc{};
            if (SUCCEEDED(OrigGetDesc(pSwapChain, &desc))) {
                outputHwnd = desc.OutputWindow;
            }
            tls_InInternalDxgiCall--;
        }

        if (outputHwnd && (IsTrackedHwnd(outputHwnd) || ReadTrackedTargetHwnd() == nullptr) &&
            IsSwapChainStretchCapable(pSwapChain)) {
            LONG virtW = 1920, virtH = 1080;
            ReadVirtualDimensions(virtW, virtH);
            Width = static_cast<UINT>(virtW);
            Height = static_cast<UINT>(virtH);
            ReleaseCaptureResources();
        }
    }

    return OrigResizeBuffers(pSwapChain, BufferCount, Width, Height, NewFormat, SwapChainFlags);
}

HRESULT STDMETHODCALLTYPE HookedResizeBuffers1(
    IDXGISwapChain3* pSwapChain,
    UINT BufferCount,
    UINT Width,
    UINT Height,
    DXGI_FORMAT NewFormat,
    UINT SwapChainFlags,
    const UINT* pCreationNodeMask,
    IUnknown* const* ppPresentQueue) {
    if (tls_InInternalDxgiCall == 0) {
        HWND outputHwnd = nullptr;
        if (OrigGetDesc) {
            tls_InInternalDxgiCall++;
            DXGI_SWAP_CHAIN_DESC desc{};
            if (SUCCEEDED(OrigGetDesc(pSwapChain, &desc))) {
                outputHwnd = desc.OutputWindow;
            }
            tls_InInternalDxgiCall--;
        }

        if (outputHwnd && (IsTrackedHwnd(outputHwnd) || ReadTrackedTargetHwnd() == nullptr) &&
            IsSwapChainStretchCapable(pSwapChain)) {
            LONG virtW = 1920, virtH = 1080;
            ReadVirtualDimensions(virtW, virtH);
            Width = static_cast<UINT>(virtW);
            Height = static_cast<UINT>(virtH);
            ReleaseCaptureResources();
        }
    }

    return OrigResizeBuffers1(pSwapChain, BufferCount, Width, Height, NewFormat, SwapChainFlags, pCreationNodeMask, ppPresentQueue);
}

HRESULT STDMETHODCALLTYPE HookedResizeTarget(
    IDXGISwapChain* pSwapChain,
    const DXGI_MODE_DESC* pNewTargetParameters) {
    if (tls_InInternalDxgiCall == 0 && pNewTargetParameters) {
        HWND outputHwnd = nullptr;
        if (OrigGetDesc) {
            tls_InInternalDxgiCall++;
            DXGI_SWAP_CHAIN_DESC desc{};
            if (SUCCEEDED(OrigGetDesc(pSwapChain, &desc))) {
                outputHwnd = desc.OutputWindow;
            }
            tls_InInternalDxgiCall--;
        }

        if (outputHwnd && (IsTrackedHwnd(outputHwnd) || ReadTrackedTargetHwnd() == nullptr) &&
            IsSwapChainStretchCapable(pSwapChain)) {
            DXGI_MODE_DESC patched = *pNewTargetParameters;
            LONG virtW = 1920, virtH = 1080;
            ReadVirtualDimensions(virtW, virtH);
            patched.Width = static_cast<UINT>(virtW);
            patched.Height = static_cast<UINT>(virtH);
            return OrigResizeTarget(pSwapChain, &patched);
        }
    }

    return OrigResizeTarget(pSwapChain, pNewTargetParameters);
}

HRESULT STDMETHODCALLTYPE HookedSetFullscreenState(
    IDXGISwapChain* pSwapChain,
    BOOL Fullscreen,
    IDXGIOutput* pTarget) {
    if (tls_InInternalDxgiCall == 0 && Fullscreen != FALSE) {
        return S_OK;
    }

    return OrigSetFullscreenState(pSwapChain, Fullscreen, pTarget);
}

void HookSwapChainVTable(IDXGISwapChain* pSwapChain, bool isSwapChain1) {
    if (!pSwapChain) {
        return;
    }

    EnterCriticalSection(&g_HookLock);
    void** vtable = *reinterpret_cast<void***>(pSwapChain);
    if (vtable) {
        PatchVTableSlot(vtable, 8, reinterpret_cast<void*>(HookedPresent), reinterpret_cast<void**>(&OrigPresent));
        PatchVTableSlot(vtable, 10, reinterpret_cast<void*>(HookedSetFullscreenState), reinterpret_cast<void**>(&OrigSetFullscreenState));
        PatchVTableSlot(vtable, 12, reinterpret_cast<void*>(HookedGetDesc), reinterpret_cast<void**>(&OrigGetDesc));
        PatchVTableSlot(vtable, 13, reinterpret_cast<void*>(HookedResizeBuffers), reinterpret_cast<void**>(&OrigResizeBuffers));
        PatchVTableSlot(vtable, 14, reinterpret_cast<void*>(HookedResizeTarget), reinterpret_cast<void**>(&OrigResizeTarget));

        if (isSwapChain1) {
            PatchVTableSlot(vtable, 18, reinterpret_cast<void*>(HookedGetDesc1), reinterpret_cast<void**>(&OrigGetDesc1));
            PatchVTableSlot(vtable, 22, reinterpret_cast<void*>(HookedPresent1), reinterpret_cast<void**>(&OrigPresent1));
        } else {
            IDXGISwapChain1* sc1 = nullptr;
            if (SUCCEEDED(pSwapChain->QueryInterface(__uuidof(IDXGISwapChain1), reinterpret_cast<void**>(&sc1))) && sc1) {
                void** vtable1 = *reinterpret_cast<void***>(sc1);
                PatchVTableSlot(vtable1, 18, reinterpret_cast<void*>(HookedGetDesc1), reinterpret_cast<void**>(&OrigGetDesc1));
                PatchVTableSlot(vtable1, 22, reinterpret_cast<void*>(HookedPresent1), reinterpret_cast<void**>(&OrigPresent1));
                sc1->Release();
            }
        }

        IDXGISwapChain3* sc3 = nullptr;
        if (SUCCEEDED(pSwapChain->QueryInterface(__uuidof(IDXGISwapChain3), reinterpret_cast<void**>(&sc3))) && sc3) {
            void** vtable3 = *reinterpret_cast<void***>(sc3);
            PatchVTableSlot(vtable3, 39, reinterpret_cast<void*>(HookedResizeBuffers1), reinterpret_cast<void**>(&OrigResizeBuffers1));
            sc3->Release();
        }
    }
    LeaveCriticalSection(&g_HookLock);
}

HRESULT STDMETHODCALLTYPE HookedCreateSwapChain(
    IDXGIFactory* pFactory,
    IUnknown* pDevice,
    DXGI_SWAP_CHAIN_DESC* pDesc,
    IDXGISwapChain** ppSwapChain) {
    DXGI_SWAP_CHAIN_DESC localDesc{};
    DXGI_SWAP_CHAIN_DESC* effectiveDesc = pDesc;

    if (tls_InInternalDxgiCall == 0 && pDesc && pDesc->OutputWindow) {
        if (!g_CandidateHwnd && (pDesc->BufferDesc.Width >= 200 || pDesc->BufferDesc.Width == 0)) {
            g_CandidateHwnd = pDesc->OutputWindow;
        }
        if (IsTrackedHwnd(pDesc->OutputWindow) || pDesc->BufferDesc.Width >= 200 || pDesc->BufferDesc.Width == 0) {
            localDesc = *pDesc;
            LONG virtW = 1920, virtH = 1080;
            ReadVirtualDimensions(virtW, virtH);
            localDesc.BufferDesc.Width = static_cast<UINT>(virtW);
            localDesc.BufferDesc.Height = static_cast<UINT>(virtH);
            localDesc.Windowed = TRUE;
            effectiveDesc = &localDesc;
        }
    }

    HRESULT hr = OrigCreateSwapChain(pFactory, pDevice, effectiveDesc, ppSwapChain);
    if (SUCCEEDED(hr) && ppSwapChain && *ppSwapChain) {
        HookSwapChainVTable(*ppSwapChain, false);
        if (g_Header && tls_InInternalDxgiCall == 0) {
            if (IsSwapChainStretchCapable(*ppSwapChain)) {
                InterlockedExchange(&g_Header->DxgiHooked, 1);
            }
            if (effectiveDesc && effectiveDesc->OutputWindow && IsWindow(effectiveDesc->OutputWindow)) {
                InterlockedExchange64(&g_Header->DxgiOutputHwnd, static_cast<LONG64>(reinterpret_cast<ULONG_PTR>(effectiveDesc->OutputWindow)));
                EnsureHwndSubclassed(effectiveDesc->OutputWindow);
            }
        }
    }
    return hr;
}

HRESULT STDMETHODCALLTYPE HookedCreateSwapChainForHwnd(
    IDXGIFactory2* pFactory,
    IUnknown* pDevice,
    HWND hWnd,
    const DXGI_SWAP_CHAIN_DESC1* pDesc,
    const DXGI_SWAP_CHAIN_FULLSCREEN_DESC* pFullscreenDesc,
    IDXGIOutput* pRestrictToOutput,
    IDXGISwapChain1** ppSwapChain) {
    DXGI_SWAP_CHAIN_DESC1 localDesc{};
    const DXGI_SWAP_CHAIN_DESC1* effectiveDesc = pDesc;
    DXGI_SWAP_CHAIN_FULLSCREEN_DESC localFsDesc{};
    const DXGI_SWAP_CHAIN_FULLSCREEN_DESC* effectiveFsDesc = pFullscreenDesc;

    if (tls_InInternalDxgiCall == 0 && pDesc && hWnd) {
        if (!g_CandidateHwnd && (pDesc->Width >= 200 || pDesc->Width == 0)) {
            g_CandidateHwnd = hWnd;
        }
        if (IsTrackedHwnd(hWnd) || pDesc->Width >= 200 || pDesc->Width == 0) {
            localDesc = *pDesc;
            LONG virtW = 1920, virtH = 1080;
            ReadVirtualDimensions(virtW, virtH);
            localDesc.Width = static_cast<UINT>(virtW);
            localDesc.Height = static_cast<UINT>(virtH);
            localDesc.Scaling = DXGI_SCALING_STRETCH;
            effectiveDesc = &localDesc;

            if (pFullscreenDesc != nullptr && !pFullscreenDesc->Windowed) {
                localFsDesc = *pFullscreenDesc;
                localFsDesc.Windowed = TRUE;
                effectiveFsDesc = &localFsDesc;
            }
        }
    }

    HRESULT hr = OrigCreateSwapChainForHwnd(pFactory, pDevice, hWnd, effectiveDesc, effectiveFsDesc, pRestrictToOutput, ppSwapChain);
    if (FAILED(hr) && effectiveDesc == &localDesc) {
        hr = OrigCreateSwapChainForHwnd(pFactory, pDevice, hWnd, pDesc, pFullscreenDesc, pRestrictToOutput, ppSwapChain);
    }
    if (SUCCEEDED(hr) && ppSwapChain && *ppSwapChain) {
        HookSwapChainVTable(*ppSwapChain, true);
        if (g_Header && tls_InInternalDxgiCall == 0) {
            if (IsSwapChainStretchCapable(*ppSwapChain)) {
                InterlockedExchange(&g_Header->DxgiHooked, 1);
            }
            if (hWnd && IsWindow(hWnd)) {
                InterlockedExchange64(&g_Header->DxgiOutputHwnd, static_cast<LONG64>(reinterpret_cast<ULONG_PTR>(hWnd)));
                EnsureHwndSubclassed(hWnd);
            }
        }
    }
    return hr;
}

void HookFactoryVTable(IUnknown* pFactory) {
    if (!pFactory) {
        return;
    }

    EnterCriticalSection(&g_HookLock);
    IDXGIFactory* fac1 = nullptr;
    if (SUCCEEDED(pFactory->QueryInterface(__uuidof(IDXGIFactory), reinterpret_cast<void**>(&fac1))) && fac1) {
        void** vtable = *reinterpret_cast<void***>(fac1);
        PatchVTableSlot(vtable, 10, reinterpret_cast<void*>(HookedCreateSwapChain), reinterpret_cast<void**>(&OrigCreateSwapChain));
        fac1->Release();
    }

    IDXGIFactory2* fac2 = nullptr;
    if (SUCCEEDED(pFactory->QueryInterface(__uuidof(IDXGIFactory2), reinterpret_cast<void**>(&fac2))) && fac2) {
        void** vtable2 = *reinterpret_cast<void***>(fac2);
        PatchVTableSlot(vtable2, 15, reinterpret_cast<void*>(HookedCreateSwapChainForHwnd), reinterpret_cast<void**>(&OrigCreateSwapChainForHwnd));
        fac2->Release();
    }
    LeaveCriticalSection(&g_HookLock);
}

HRESULT WINAPI HookedCreateDXGIFactory(REFIID riid, void** ppFactory) {
    if (!RealCreateDXGIFactory) {
        EnsureCoreApiPointers();
    }
    HRESULT hr = RealCreateDXGIFactory ? RealCreateDXGIFactory(riid, ppFactory) : E_FAIL;
    if (SUCCEEDED(hr) && ppFactory && *ppFactory) {
        HookFactoryVTable(static_cast<IUnknown*>(*ppFactory));
    }
    return hr;
}

HRESULT WINAPI HookedCreateDXGIFactory1(REFIID riid, void** ppFactory) {
    if (!RealCreateDXGIFactory1) {
        EnsureCoreApiPointers();
    }
    HRESULT hr = RealCreateDXGIFactory1 ? RealCreateDXGIFactory1(riid, ppFactory) : E_FAIL;
    if (SUCCEEDED(hr) && ppFactory && *ppFactory) {
        HookFactoryVTable(static_cast<IUnknown*>(*ppFactory));
    }
    return hr;
}

HRESULT WINAPI HookedCreateDXGIFactory2(UINT Flags, REFIID riid, void** ppFactory) {
    if (!RealCreateDXGIFactory2) {
        EnsureCoreApiPointers();
    }
    HRESULT hr = RealCreateDXGIFactory2 ? RealCreateDXGIFactory2(Flags, riid, ppFactory) : E_FAIL;
    if (SUCCEEDED(hr) && ppFactory && *ppFactory) {
        HookFactoryVTable(static_cast<IUnknown*>(*ppFactory));
    }
    return hr;
}

HRESULT WINAPI HookedD3D11CreateDevice(
    IDXGIAdapter* pAdapter,
    D3D_DRIVER_TYPE DriverType,
    HMODULE Software,
    UINT Flags,
    const D3D_FEATURE_LEVEL* pFeatureLevels,
    UINT FeatureLevels,
    UINT SDKVersion,
    ID3D11Device** ppDevice,
    D3D_FEATURE_LEVEL* pFeatureLevel,
    ID3D11DeviceContext** ppImmediateContext) {
    if (!RealD3D11CreateDevice) {
        EnsureCoreApiPointers();
    }

    if (tls_InInternalDxgiCall == 0 && pAdapter != nullptr) {
        IDXGIFactory* adapterFac = nullptr;
        if (SUCCEEDED(pAdapter->GetParent(__uuidof(IDXGIFactory), reinterpret_cast<void**>(&adapterFac))) && adapterFac) {
            HookFactoryVTable(adapterFac);
            adapterFac->Release();
        }
    }

    HRESULT hr = RealD3D11CreateDevice
        ? RealD3D11CreateDevice(
              pAdapter, DriverType, Software, Flags,
              pFeatureLevels, FeatureLevels, SDKVersion,
              ppDevice, pFeatureLevel, ppImmediateContext)
        : E_FAIL;

    if (tls_InInternalDxgiCall == 0 && SUCCEEDED(hr) && ppDevice && *ppDevice) {
        IDXGIDevice* dxgiDev = nullptr;
        if (SUCCEEDED((*ppDevice)->QueryInterface(__uuidof(IDXGIDevice), reinterpret_cast<void**>(&dxgiDev))) && dxgiDev) {
            IDXGIAdapter* adapter = nullptr;
            if (SUCCEEDED(dxgiDev->GetAdapter(&adapter)) && adapter) {
                IDXGIFactory* factory = nullptr;
                if (SUCCEEDED(adapter->GetParent(__uuidof(IDXGIFactory), reinterpret_cast<void**>(&factory))) && factory) {
                    HookFactoryVTable(factory);
                    factory->Release();
                }
                adapter->Release();
            }
            dxgiDev->Release();
        }
    }

    return hr;
}

HRESULT WINAPI HookedD3D11CreateDeviceAndSwapChain(
    IDXGIAdapter* pAdapter,
    D3D_DRIVER_TYPE DriverType,
    HMODULE Software,
    UINT Flags,
    const D3D_FEATURE_LEVEL* pFeatureLevels,
    UINT FeatureLevels,
    UINT SDKVersion,
    const DXGI_SWAP_CHAIN_DESC* pSwapChainDesc,
    IDXGISwapChain** ppSwapChain,
    ID3D11Device** ppDevice,
    D3D_FEATURE_LEVEL* pFeatureLevel,
    ID3D11DeviceContext** ppImmediateContext) {
    if (!RealD3D11CreateDeviceAndSwapChain) {
        EnsureCoreApiPointers();
    }

    DXGI_SWAP_CHAIN_DESC localDesc{};
    const DXGI_SWAP_CHAIN_DESC* effectiveDesc = pSwapChainDesc;

    if (tls_InInternalDxgiCall == 0 && pSwapChainDesc && pSwapChainDesc->OutputWindow) {
        if (!g_CandidateHwnd && (pSwapChainDesc->BufferDesc.Width >= 200 || pSwapChainDesc->BufferDesc.Width == 0)) {
            g_CandidateHwnd = pSwapChainDesc->OutputWindow;
        }
        if (IsTrackedHwnd(pSwapChainDesc->OutputWindow) || pSwapChainDesc->BufferDesc.Width >= 200 || pSwapChainDesc->BufferDesc.Width == 0) {
            localDesc = *pSwapChainDesc;
            LONG virtW = 1920, virtH = 1080;
            ReadVirtualDimensions(virtW, virtH);
            localDesc.BufferDesc.Width = static_cast<UINT>(virtW);
            localDesc.BufferDesc.Height = static_cast<UINT>(virtH);
            localDesc.Windowed = TRUE;
            effectiveDesc = &localDesc;
        }
    }

    HRESULT hr = RealD3D11CreateDeviceAndSwapChain
        ? RealD3D11CreateDeviceAndSwapChain(
              pAdapter, DriverType, Software, Flags,
              pFeatureLevels, FeatureLevels, SDKVersion,
              effectiveDesc, ppSwapChain, ppDevice, pFeatureLevel, ppImmediateContext)
        : E_FAIL;

    if (SUCCEEDED(hr) && ppSwapChain && *ppSwapChain) {
        HookSwapChainVTable(*ppSwapChain, false);
        if (g_Header && tls_InInternalDxgiCall == 0) {
            if (IsSwapChainStretchCapable(*ppSwapChain)) {
                InterlockedExchange(&g_Header->DxgiHooked, 1);
            }
            if (effectiveDesc && effectiveDesc->OutputWindow && IsWindow(effectiveDesc->OutputWindow)) {
                InterlockedExchange64(&g_Header->DxgiOutputHwnd, static_cast<LONG64>(reinterpret_cast<ULONG_PTR>(effectiveDesc->OutputWindow)));
                EnsureHwndSubclassed(effectiveDesc->OutputWindow);
            }
        }
    }
    return hr;
}

void HookModuleIAT(HMODULE mod);

HMODULE WINAPI HookedLoadLibraryW(LPCWSTR lpLibFileName) {
    if (!RealLoadLibraryW) EnsureCoreApiPointers();
    void* retAddr = _ReturnAddress();
    PFN_LoadLibraryW fn = RealLoadLibraryW;
    if (tls_InLoadLibHook == 0) {
        fn = reinterpret_cast<PFN_LoadLibraryW>(ResolveChainedIatTarget(&g_ChainedLoadLibW, retAddr, reinterpret_cast<void*>(RealLoadLibraryW)));
    }
    tls_InLoadLibHook++;
    HMODULE mod = fn ? fn(lpLibFileName) : nullptr;
    tls_InLoadLibHook--;
    if (mod) {
        EnsureCoreApiPointers();
        HookModuleIAT(mod);
    }
    return mod;
}

HMODULE WINAPI HookedLoadLibraryA(LPCSTR lpLibFileName) {
    if (!RealLoadLibraryA) EnsureCoreApiPointers();
    void* retAddr = _ReturnAddress();
    PFN_LoadLibraryA fn = RealLoadLibraryA;
    if (tls_InLoadLibHook == 0) {
        fn = reinterpret_cast<PFN_LoadLibraryA>(ResolveChainedIatTarget(&g_ChainedLoadLibA, retAddr, reinterpret_cast<void*>(RealLoadLibraryA)));
    }
    tls_InLoadLibHook++;
    HMODULE mod = fn ? fn(lpLibFileName) : nullptr;
    tls_InLoadLibHook--;
    if (mod) {
        EnsureCoreApiPointers();
        HookModuleIAT(mod);
    }
    return mod;
}

HMODULE WINAPI HookedLoadLibraryExW(LPCWSTR lpLibFileName, HANDLE hFile, DWORD dwFlags) {
    if (!RealLoadLibraryExW) EnsureCoreApiPointers();
    void* retAddr = _ReturnAddress();
    PFN_LoadLibraryExW fn = RealLoadLibraryExW;
    if (tls_InLoadLibHook == 0) {
        fn = reinterpret_cast<PFN_LoadLibraryExW>(ResolveChainedIatTarget(&g_ChainedLoadLibExW, retAddr, reinterpret_cast<void*>(RealLoadLibraryExW)));
    }
    tls_InLoadLibHook++;
    HMODULE mod = fn ? fn(lpLibFileName, hFile, dwFlags) : nullptr;
    tls_InLoadLibHook--;
    if (mod && (dwFlags & (LOAD_LIBRARY_AS_DATAFILE | LOAD_LIBRARY_AS_DATAFILE_EXCLUSIVE | LOAD_LIBRARY_AS_IMAGE_RESOURCE)) == 0) {
        EnsureCoreApiPointers();
        HookModuleIAT(mod);
    }
    return mod;
}

HMODULE WINAPI HookedLoadLibraryExA(LPCSTR lpLibFileName, HANDLE hFile, DWORD dwFlags) {
    if (!RealLoadLibraryExA) EnsureCoreApiPointers();
    void* retAddr = _ReturnAddress();
    PFN_LoadLibraryExA fn = RealLoadLibraryExA;
    if (tls_InLoadLibHook == 0) {
        fn = reinterpret_cast<PFN_LoadLibraryExA>(ResolveChainedIatTarget(&g_ChainedLoadLibExA, retAddr, reinterpret_cast<void*>(RealLoadLibraryExA)));
    }
    tls_InLoadLibHook++;
    HMODULE mod = fn ? fn(lpLibFileName, hFile, dwFlags) : nullptr;
    tls_InLoadLibHook--;
    if (mod && (dwFlags & (LOAD_LIBRARY_AS_DATAFILE | LOAD_LIBRARY_AS_DATAFILE_EXCLUSIVE | LOAD_LIBRARY_AS_IMAGE_RESOURCE)) == 0) {
        EnsureCoreApiPointers();
        HookModuleIAT(mod);
    }
    return mod;
}

FARPROC WINAPI HookedGetProcAddress(HMODULE hModule, LPCSTR lpProcName) {
    if (!RealGetProcAddress) {
        EnsureCoreApiPointers();
    }
    PFN_GetProcAddress fallbackFn = RealGetProcAddress ? RealGetProcAddress : GetProcAddress;
    PFN_GetProcAddress targetFn = fallbackFn;
    if (tls_InGetProcHook == 0) {
        targetFn = reinterpret_cast<PFN_GetProcAddress>(
            ResolveChainedIatTarget(&g_ChainedGetProc, _ReturnAddress(), reinterpret_cast<void*>(fallbackFn)));
    }

    tls_InGetProcHook++;
    FARPROC proc = targetFn ? targetFn(hModule, lpProcName) : nullptr;
    tls_InGetProcHook--;

    if (proc && lpProcName && reinterpret_cast<ULONG_PTR>(lpProcName) > 0xFFFFu) {
        wchar_t modPath[MAX_PATH]{};
        DWORD len = hModule ? GetModuleFileNameW(hModule, modPath, MAX_PATH) : 0;
        if (len > 0) {
            if (strcmp(lpProcName, "XInputGetState") == 0 && ContainsAsciiSubstringInsensitiveW(modPath, L"xinput")) {
                if (!RealXInputGetState) {
                    RealXInputGetState = reinterpret_cast<PFN_XInputGetState>(proc);
                }
                return reinterpret_cast<FARPROC>(HookedXInputGetState);
            }

            const wchar_t* baseName = GetPathBaseNameW(modPath);
            if (_wcsicmp(baseName, L"dxgi.dll") == 0) {
                if (strcmp(lpProcName, "CreateDXGIFactory") == 0) {
                    if (!RealCreateDXGIFactory) RealCreateDXGIFactory = reinterpret_cast<PFN_CreateDXGIFactory>(proc);
                    return reinterpret_cast<FARPROC>(HookedCreateDXGIFactory);
                }
                if (strcmp(lpProcName, "CreateDXGIFactory1") == 0) {
                    if (!RealCreateDXGIFactory1) RealCreateDXGIFactory1 = reinterpret_cast<PFN_CreateDXGIFactory1>(proc);
                    return reinterpret_cast<FARPROC>(HookedCreateDXGIFactory1);
                }
                if (strcmp(lpProcName, "CreateDXGIFactory2") == 0) {
                    if (!RealCreateDXGIFactory2) RealCreateDXGIFactory2 = reinterpret_cast<PFN_CreateDXGIFactory2>(proc);
                    return reinterpret_cast<FARPROC>(HookedCreateDXGIFactory2);
                }
            } else if (_wcsicmp(baseName, L"d3d11.dll") == 0) {
                if (strcmp(lpProcName, "D3D11CreateDevice") == 0) {
                    if (!RealD3D11CreateDevice) RealD3D11CreateDevice = reinterpret_cast<PFN_D3D11CreateDevice>(proc);
                    return reinterpret_cast<FARPROC>(HookedD3D11CreateDevice);
                }
                if (strcmp(lpProcName, "D3D11CreateDeviceAndSwapChain") == 0) {
                    if (!RealD3D11CreateDeviceAndSwapChain) RealD3D11CreateDeviceAndSwapChain = reinterpret_cast<PFN_D3D11CreateDeviceAndSwapChain>(proc);
                    return reinterpret_cast<FARPROC>(HookedD3D11CreateDeviceAndSwapChain);
                }
            }
        }
    }
    return proc;
}

void* LookupHookReplacement(const char* dllName, const char* funcName) {
    if (!dllName || !funcName) {
        return nullptr;
    }

    if (_stricmp(dllName, "user32.dll") == 0) {
        if (strcmp(funcName, "GetClientRect") == 0) return reinterpret_cast<void*>(HookedGetClientRect);
        if (strcmp(funcName, "ScreenToClient") == 0) return reinterpret_cast<void*>(HookedScreenToClient);
        if (strcmp(funcName, "ClientToScreen") == 0) return reinterpret_cast<void*>(HookedClientToScreen);
        if (strcmp(funcName, "ClipCursor") == 0) return reinterpret_cast<void*>(HookedClipCursor);
        if (strcmp(funcName, "RegisterRawInputDevices") == 0) return reinterpret_cast<void*>(HookedRegisterRawInputDevices);
        if (strcmp(funcName, "GetForegroundWindow") == 0) return reinterpret_cast<void*>(HookedGetForegroundWindow);
        if (strcmp(funcName, "GetActiveWindow") == 0) return reinterpret_cast<void*>(HookedGetActiveWindow);
        if (strcmp(funcName, "GetFocus") == 0) return reinterpret_cast<void*>(HookedGetFocus);
        if (strcmp(funcName, "GetAsyncKeyState") == 0) return reinterpret_cast<void*>(HookedGetAsyncKeyState);
        if (strcmp(funcName, "GetKeyState") == 0) return reinterpret_cast<void*>(HookedGetKeyState);
        if (strcmp(funcName, "SetParent") == 0) return reinterpret_cast<void*>(HookedSetParent);
        if (strcmp(funcName, "SetWindowPos") == 0) return reinterpret_cast<void*>(HookedSetWindowPos);
        if (strcmp(funcName, "MoveWindow") == 0) return reinterpret_cast<void*>(HookedMoveWindow);
        if (strcmp(funcName, "SetWindowLongW") == 0) return reinterpret_cast<void*>(HookedSetWindowLongW);
        if (strcmp(funcName, "SetWindowLongA") == 0) return reinterpret_cast<void*>(HookedSetWindowLongA);
#ifdef _WIN64
        if (strcmp(funcName, "SetWindowLongPtrW") == 0) return reinterpret_cast<void*>(HookedSetWindowLongPtrW);
        if (strcmp(funcName, "SetWindowLongPtrA") == 0) return reinterpret_cast<void*>(HookedSetWindowLongPtrA);
#endif
    } else if (_stricmp(dllName, "xinput1_4.dll") == 0 ||
               _stricmp(dllName, "xinput1_3.dll") == 0 ||
               _stricmp(dllName, "xinput9_1_0.dll") == 0) {
        if (strcmp(funcName, "XInputGetState") == 0) return reinterpret_cast<void*>(HookedXInputGetState);
    } else if (_stricmp(dllName, "kernel32.dll") == 0 ||
               _stricmp(dllName, "api-ms-win-core-libraryloader-l1-2-0.dll") == 0 ||
               _stricmp(dllName, "api-ms-win-core-libraryloader-l1-1-0.dll") == 0) {
        if (strcmp(funcName, "LoadLibraryW") == 0) return reinterpret_cast<void*>(HookedLoadLibraryW);
        if (strcmp(funcName, "LoadLibraryA") == 0) return reinterpret_cast<void*>(HookedLoadLibraryA);
        if (strcmp(funcName, "LoadLibraryExW") == 0) return reinterpret_cast<void*>(HookedLoadLibraryExW);
        if (strcmp(funcName, "LoadLibraryExA") == 0) return reinterpret_cast<void*>(HookedLoadLibraryExA);
        if (strcmp(funcName, "GetProcAddress") == 0) return reinterpret_cast<void*>(HookedGetProcAddress);
    } else if (_stricmp(dllName, "dxgi.dll") == 0) {
        if (strcmp(funcName, "CreateDXGIFactory") == 0) return reinterpret_cast<void*>(HookedCreateDXGIFactory);
        if (strcmp(funcName, "CreateDXGIFactory1") == 0) return reinterpret_cast<void*>(HookedCreateDXGIFactory1);
        if (strcmp(funcName, "CreateDXGIFactory2") == 0) return reinterpret_cast<void*>(HookedCreateDXGIFactory2);
    } else if (_stricmp(dllName, "d3d11.dll") == 0) {
        if (strcmp(funcName, "D3D11CreateDevice") == 0) return reinterpret_cast<void*>(HookedD3D11CreateDevice);
        if (strcmp(funcName, "D3D11CreateDeviceAndSwapChain") == 0) return reinterpret_cast<void*>(HookedD3D11CreateDeviceAndSwapChain);
    }

    return nullptr;
}

void HookModuleIAT(HMODULE mod) {
    if (!mod || ShouldSkipModuleIat(mod)) {
        return;
    }

    BYTE* base = reinterpret_cast<BYTE*>(mod);
    PIMAGE_DOS_HEADER dos = reinterpret_cast<PIMAGE_DOS_HEADER>(base);
    if (dos->e_magic != IMAGE_DOS_SIGNATURE) {
        return;
    }

    PIMAGE_NT_HEADERS nt = reinterpret_cast<PIMAGE_NT_HEADERS>(base + dos->e_lfanew);
    if (nt->Signature != IMAGE_NT_SIGNATURE) {
        return;
    }

    const IMAGE_DATA_DIRECTORY& impDir = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
    if (impDir.VirtualAddress == 0 || impDir.Size == 0) {
        return;
    }

    PIMAGE_IMPORT_DESCRIPTOR impDesc = reinterpret_cast<PIMAGE_IMPORT_DESCRIPTOR>(base + impDir.VirtualAddress);
    for (; impDesc->Name != 0; ++impDesc) {
        const char* dllName = reinterpret_cast<const char*>(base + impDesc->Name);
        if (!dllName) {
            continue;
        }

        if (impDesc->FirstThunk == 0 || impDesc->OriginalFirstThunk == 0) {
            continue;
        }

        PIMAGE_THUNK_DATA origThunk = reinterpret_cast<PIMAGE_THUNK_DATA>(base + impDesc->OriginalFirstThunk);
        PIMAGE_THUNK_DATA iatThunk = reinterpret_cast<PIMAGE_THUNK_DATA>(base + impDesc->FirstThunk);

        for (; origThunk->u1.AddressOfData != 0; ++origThunk, ++iatThunk) {
            if (IMAGE_SNAP_BY_ORDINAL(origThunk->u1.Ordinal)) {
                continue;
            }

            PIMAGE_IMPORT_BY_NAME impByName = reinterpret_cast<PIMAGE_IMPORT_BY_NAME>(base + origThunk->u1.AddressOfData);
            void* replacement = LookupHookReplacement(dllName, impByName->Name);
            if (!replacement) {
                continue;
            }

            void* existing = reinterpret_cast<void*>(iatThunk->u1.Function);
            if (existing == replacement) {
                continue;
            }

            if (replacement == reinterpret_cast<void*>(HookedGetProcAddress)) {
                RecordChainedIatTarget(&g_ChainedGetProc, mod, existing, replacement);
            } else if (replacement == reinterpret_cast<void*>(HookedLoadLibraryW)) {
                RecordChainedIatTarget(&g_ChainedLoadLibW, mod, existing, replacement);
            } else if (replacement == reinterpret_cast<void*>(HookedLoadLibraryA)) {
                RecordChainedIatTarget(&g_ChainedLoadLibA, mod, existing, replacement);
            } else if (replacement == reinterpret_cast<void*>(HookedLoadLibraryExW)) {
                RecordChainedIatTarget(&g_ChainedLoadLibExW, mod, existing, replacement);
            } else if (replacement == reinterpret_cast<void*>(HookedLoadLibraryExA)) {
                RecordChainedIatTarget(&g_ChainedLoadLibExA, mod, existing, replacement);
            }

            DWORD oldProt = 0;
            if (VirtualProtect(&iatThunk->u1.Function, sizeof(ULONG_PTR), PAGE_READWRITE, &oldProt)) {
                iatThunk->u1.Function = reinterpret_cast<ULONG_PTR>(replacement);
                VirtualProtect(&iatThunk->u1.Function, sizeof(ULONG_PTR), oldProt, &oldProt);
            }
        }
    }
}

void HookAllLoadedProcessModules() {
    HANDLE snap = CreateToolhelp32Snapshot(TH32CS_SNAPMODULE, GetCurrentProcessId());
    if (snap == INVALID_HANDLE_VALUE) {
        HMODULE exe = GetModuleHandleW(nullptr);
        if (exe) {
            HookModuleIAT(exe);
        }
        return;
    }

    MODULEENTRY32W me{};
    me.dwSize = sizeof(me);
    if (Module32FirstW(snap, &me)) {
        do {
            HookModuleIAT(me.hModule);
        } while (Module32NextW(snap, &me));
    }

    CloseHandle(snap);
}

void TryHookDxgiViaDummySwapChain() {
    if (InterlockedCompareExchange(&g_VTablesHooked, 0, 0) != 0) {
        return;
    }

    HMODULE dxgiMod = GetModuleHandleW(L"dxgi.dll");
    HMODULE d3d11Mod = GetModuleHandleW(L"d3d11.dll");
    if (!dxgiMod && !d3d11Mod) {
        return;
    }

    EnsureCoreApiPointers();

    if (dxgiMod && RealCreateDXGIFactory2) {
        IDXGIFactory2* directFac2 = nullptr;
        tls_InInternalDxgiCall++;
        HRESULT hrFac = RealCreateDXGIFactory2(0, __uuidof(IDXGIFactory2), reinterpret_cast<void**>(&directFac2));
        tls_InInternalDxgiCall--;
        if (SUCCEEDED(hrFac) && directFac2) {
            HookFactoryVTable(directFac2);
            directFac2->Release();
        }
    }

    if (!d3d11Mod || !RealD3D11CreateDeviceAndSwapChain) {
        return;
    }

    WNDCLASSEXW wc{};
    wc.cbSize = sizeof(wc);
    wc.lpfnWndProc = DefWindowProcW;
    wc.hInstance = g_SelfModule ? g_SelfModule : GetModuleHandleW(nullptr);
    wc.lpszClassName = L"CandiedDummyDxgiProbe";
    RegisterClassExW(&wc);

    HWND dummyHwnd = CreateWindowExW(
        0, wc.lpszClassName, L"", WS_OVERLAPPEDWINDOW,
        0, 0, 64, 64, nullptr, nullptr, wc.hInstance, nullptr);
    if (!dummyHwnd) {
        return;
    }

    DXGI_SWAP_CHAIN_DESC sd{};
    sd.BufferCount = 1;
    sd.BufferDesc.Width = 64;
    sd.BufferDesc.Height = 64;
    sd.BufferDesc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
    sd.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
    sd.OutputWindow = dummyHwnd;
    sd.SampleDesc.Count = 1;
    sd.Windowed = TRUE;
    sd.SwapEffect = DXGI_SWAP_EFFECT_DISCARD;

    IDXGISwapChain* pSwapChain = nullptr;
    ID3D11Device* pDevice = nullptr;
    ID3D11DeviceContext* pCtx = nullptr;
    D3D_FEATURE_LEVEL fl = D3D_FEATURE_LEVEL_11_0;

    tls_InInternalDxgiCall++;
    HRESULT hr = RealD3D11CreateDeviceAndSwapChain(
        nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, 0,
        &fl, 1, D3D11_SDK_VERSION,
        &sd, &pSwapChain, &pDevice, nullptr, &pCtx);
    if (FAILED(hr)) {
        hr = RealD3D11CreateDeviceAndSwapChain(
            nullptr, D3D_DRIVER_TYPE_WARP, nullptr, 0,
            &fl, 1, D3D11_SDK_VERSION,
            &sd, &pSwapChain, &pDevice, nullptr, &pCtx);
    }
    tls_InInternalDxgiCall--;

    if (SUCCEEDED(hr) && pSwapChain) {
        HookSwapChainVTable(pSwapChain, false);

        IDXGIDevice* dxgiDev = nullptr;
        if (SUCCEEDED(pSwapChain->GetDevice(__uuidof(IDXGIDevice), reinterpret_cast<void**>(&dxgiDev))) && dxgiDev) {
            IDXGIAdapter* adapter = nullptr;
            if (SUCCEEDED(dxgiDev->GetAdapter(&adapter)) && adapter) {
                IDXGIFactory* factory = nullptr;
                if (SUCCEEDED(adapter->GetParent(__uuidof(IDXGIFactory), reinterpret_cast<void**>(&factory))) && factory) {
                    HookFactoryVTable(factory);
                    factory->Release();
                }
                adapter->Release();
            }
            dxgiDev->Release();
        }

        InterlockedExchange(&g_VTablesHooked, 1);
    }

    if (pSwapChain) pSwapChain->Release();
    if (pCtx) pCtx->Release();
    if (pDevice) pDevice->Release();
    DestroyWindow(dummyHwnd);
    UnregisterClassW(wc.lpszClassName, wc.hInstance);
}

DWORD WINAPI ShimWorkerThread(LPVOID) {
    // Probe shared DXGI VTables immediately on iteration 0 and keep monitoring
    // so TargetHwnd becomes subclassed even before first Present if needed.
    for (int i = 0; i < 60 && InterlockedCompareExchange(&g_StopWorker, 0, 0) == 0; ++i) {
        if (i > 0) {
            Sleep(150);
        }
        if (InterlockedCompareExchange(&g_StopWorker, 0, 0) != 0) {
            break;
        }

        if (InterlockedCompareExchange(&g_VTablesHooked, 0, 0) == 0) {
            TryHookDxgiViaDummySwapChain();
        }

        HWND tracked = ReadTrackedTargetHwnd();
        if (tracked && IsWindow(tracked)) {
            EnsureHwndSubclassed(tracked);
        }

        if (g_Header) {
            LONG seq = InterlockedCompareExchange(&g_Header->ConfigSequence, 0, 0);
            if (seq != g_LastAppliedConfigSeq && tracked && IsWindow(tracked)) {
                g_LastAppliedConfigSeq = seq;
                LONG virtW = 1920, virtH = 1080;
                ReadVirtualDimensions(virtW, virtH);
                PostMessageW(tracked, WM_CANDIED_SYNTH_RESIZE, 0, MAKELPARAM(virtW, virtH));
            }
        }
    }

    return 0;
}

bool InitializeSharedMapping() {
    wchar_t mapName[64];
    swprintf_s(mapName, L"Local\\CandiedViewport_%lu", GetCurrentProcessId());
    g_MapHandle = OpenFileMappingW(FILE_MAP_ALL_ACCESS, FALSE, mapName);
    if (!g_MapHandle) {
        return false;
    }

    void* view = MapViewOfFile(g_MapHandle, FILE_MAP_ALL_ACCESS, 0, 0, 0);
    if (!view) {
        CloseHandle(g_MapHandle);
        g_MapHandle = nullptr;
        return false;
    }

    CandiedViewportHeader* hdr = static_cast<CandiedViewportHeader*>(view);
    if (hdr->Magic != CANDIED_VIEWPORT_MAGIC || hdr->Version != CANDIED_VIEWPORT_VERSION) {
        UnmapViewOfFile(view);
        CloseHandle(g_MapHandle);
        g_MapHandle = nullptr;
        return false;
    }

    g_Header = hdr;
    g_PixelBuffer = static_cast<uint8_t*>(view) + sizeof(CandiedViewportHeader);
    g_LastAppliedConfigSeq = InterlockedCompareExchange(&g_Header->ConfigSequence, 0, 0);
    InterlockedExchange(&g_Header->ShimActive, 1);
    return true;
}

void ShutdownSharedMapping() {
    InterlockedExchange(&g_StopWorker, 1);
    if (g_WorkerThread) {
        WaitForSingleObject(g_WorkerThread, 500);
        CloseHandle(g_WorkerThread);
        g_WorkerThread = nullptr;
    }

    ReleaseCaptureResources();

    if (g_Header) {
        InterlockedExchange(&g_Header->ShimActive, 0);
        UnmapViewOfFile(g_Header);
        g_Header = nullptr;
        g_PixelBuffer = nullptr;
    }

    if (g_MapHandle) {
        CloseHandle(g_MapHandle);
        g_MapHandle = nullptr;
    }

    if (g_LocksInitialized) {
        DeleteCriticalSection(&g_HookLock);
        DeleteCriticalSection(&g_WndLock);
        DeleteCriticalSection(&g_CaptureLock);
        g_LocksInitialized = false;
    }
}

} // namespace

BOOL APIENTRY DllMain(HMODULE hModule, DWORD ul_reason_for_call, LPVOID) {
    if (ul_reason_for_call == DLL_PROCESS_ATTACH) {
        g_SelfModule = hModule;
        DisableThreadLibraryCalls(hModule);

        InitializeCriticalSection(&g_HookLock);
        InitializeCriticalSection(&g_WndLock);
        InitializeCriticalSection(&g_CaptureLock);
        g_LocksInitialized = true;

        EnsureCoreApiPointers();
        if (InitializeSharedMapping()) {
            HookAllLoadedProcessModules();
            g_WorkerThread = CreateThread(nullptr, 0, ShimWorkerThread, nullptr, 0, nullptr);
        }
    } else if (ul_reason_for_call == DLL_PROCESS_DETACH) {
        ShutdownSharedMapping();
    }

    return TRUE;
}
