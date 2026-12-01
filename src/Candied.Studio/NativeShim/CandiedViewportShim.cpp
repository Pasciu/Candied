#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <windowsx.h>
#include <tlhelp32.h>
#include <d3d11.h>
#include <dxgi1_2.h>
#include <stdio.h>
#include <string.h>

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
HWND g_SubclassedHwnd = nullptr;
WNDPROC g_OrigWndProc = nullptr;
LONG g_LastReportedVirtW = 0;
LONG g_LastReportedVirtH = 0;
LONG g_LastAppliedConfigSeq = 0;
bool g_AllowSyntheticResize = false;
bool g_InitialVirtualSizePosted = false;

thread_local int tls_InInternalDxgiCall = 0;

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
typedef HMODULE(WINAPI* PFN_LoadLibraryW)(LPCWSTR);
typedef HMODULE(WINAPI* PFN_LoadLibraryA)(LPCSTR);
typedef HMODULE(WINAPI* PFN_LoadLibraryExW)(LPCWSTR, HANDLE, DWORD);
typedef HMODULE(WINAPI* PFN_LoadLibraryExA)(LPCSTR, HANDLE, DWORD);

PFN_GetClientRect RealGetClientRect = nullptr;
PFN_ScreenToClient RealScreenToClient = nullptr;
PFN_ClientToScreen RealClientToScreen = nullptr;
PFN_ClipCursor RealClipCursor = nullptr;
PFN_LoadLibraryW RealLoadLibraryW = nullptr;
PFN_LoadLibraryA RealLoadLibraryA = nullptr;
PFN_LoadLibraryExW RealLoadLibraryExW = nullptr;
PFN_LoadLibraryExA RealLoadLibraryExA = nullptr;

// Original DXGI / D3D11 entry points
typedef HRESULT(WINAPI* PFN_CreateDXGIFactory)(REFIID, void**);
typedef HRESULT(WINAPI* PFN_CreateDXGIFactory1)(REFIID, void**);
typedef HRESULT(WINAPI* PFN_CreateDXGIFactory2)(UINT, REFIID, void**);
typedef HRESULT(WINAPI* PFN_D3D11CreateDeviceAndSwapChain)(
    IDXGIAdapter*, D3D_DRIVER_TYPE, HMODULE, UINT,
    const D3D_FEATURE_LEVEL*, UINT, UINT,
    const DXGI_SWAP_CHAIN_DESC*, IDXGISwapChain**,
    ID3D11Device**, D3D_FEATURE_LEVEL*, ID3D11DeviceContext**);

PFN_CreateDXGIFactory RealCreateDXGIFactory = nullptr;
PFN_CreateDXGIFactory1 RealCreateDXGIFactory1 = nullptr;
PFN_CreateDXGIFactory2 RealCreateDXGIFactory2 = nullptr;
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

void EnsureCoreApiPointers() {
    if (!RealLoadLibraryW) {
        HMODULE k32 = GetModuleHandleW(L"kernel32.dll");
        if (k32) {
            RealLoadLibraryW = reinterpret_cast<PFN_LoadLibraryW>(GetProcAddress(k32, "LoadLibraryW"));
            RealLoadLibraryA = reinterpret_cast<PFN_LoadLibraryA>(GetProcAddress(k32, "LoadLibraryA"));
            RealLoadLibraryExW = reinterpret_cast<PFN_LoadLibraryExW>(GetProcAddress(k32, "LoadLibraryExW"));
            RealLoadLibraryExA = reinterpret_cast<PFN_LoadLibraryExA>(GetProcAddress(k32, "LoadLibraryExA"));
        }
    }

    if (!RealGetClientRect) {
        HMODULE u32 = GetModuleHandleW(L"user32.dll");
        if (u32) {
            RealGetClientRect = reinterpret_cast<PFN_GetClientRect>(GetProcAddress(u32, "GetClientRect"));
            RealScreenToClient = reinterpret_cast<PFN_ScreenToClient>(GetProcAddress(u32, "ScreenToClient"));
            RealClientToScreen = reinterpret_cast<PFN_ClientToScreen>(GetProcAddress(u32, "ClientToScreen"));
            RealClipCursor = reinterpret_cast<PFN_ClipCursor>(GetProcAddress(u32, "ClipCursor"));
        }
    }

    if (!RealCreateDXGIFactory) {
        HMODULE dxgi = GetModuleHandleW(L"dxgi.dll");
        if (dxgi) {
            RealCreateDXGIFactory = reinterpret_cast<PFN_CreateDXGIFactory>(GetProcAddress(dxgi, "CreateDXGIFactory"));
            RealCreateDXGIFactory1 = reinterpret_cast<PFN_CreateDXGIFactory1>(GetProcAddress(dxgi, "CreateDXGIFactory1"));
            RealCreateDXGIFactory2 = reinterpret_cast<PFN_CreateDXGIFactory2>(GetProcAddress(dxgi, "CreateDXGIFactory2"));
        }
    }

    if (!RealD3D11CreateDeviceAndSwapChain) {
        HMODULE d3d11 = GetModuleHandleW(L"d3d11.dll");
        if (d3d11) {
            RealD3D11CreateDeviceAndSwapChain = reinterpret_cast<PFN_D3D11CreateDeviceAndSwapChain>(
                GetProcAddress(d3d11, "D3D11CreateDeviceAndSwapChain"));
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

    if (msg == WM_GETMINMAXINFO && lParam != 0) {
        LRESULT r = CallWindowProcW(orig, hwnd, msg, wParam, lParam);
        MINMAXINFO* mmi = reinterpret_cast<MINMAXINFO*>(lParam);
        if (mmi->ptMaxTrackSize.x < 4096) mmi->ptMaxTrackSize.x = 4096;
        if (mmi->ptMaxTrackSize.y < 4096) mmi->ptMaxTrackSize.y = 4096;
        return r;
    }

    if (IsVirtualizationActive() &&
        (msg == WM_MOUSEMOVE ||
         msg == WM_LBUTTONDOWN || msg == WM_LBUTTONUP || msg == WM_LBUTTONDBLCLK ||
         msg == WM_RBUTTONDOWN || msg == WM_RBUTTONUP || msg == WM_RBUTTONDBLCLK ||
         msg == WM_MBUTTONDOWN || msg == WM_MBUTTONUP || msg == WM_MBUTTONDBLCLK ||
         msg == WM_XBUTTONDOWN || msg == WM_XBUTTONUP || msg == WM_XBUTTONDBLCLK ||
         msg == WM_MOUSEHOVER)) {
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

void HandlePresentPreActions(IDXGISwapChain* pSwapChain) {
    if (tls_InInternalDxgiCall > 0 || !pSwapChain) {
        return;
    }

    if (g_Header) {
        InterlockedExchange(&g_Header->DxgiHooked, 1);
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

            if (g_Header) {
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
    if (SUCCEEDED(hr) && pDesc && tls_InInternalDxgiCall == 0) {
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
    if (SUCCEEDED(hr) && pDesc && tls_InInternalDxgiCall == 0) {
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

        if (outputHwnd && (IsTrackedHwnd(outputHwnd) || ReadTrackedTargetHwnd() == nullptr)) {
            LONG virtW = 1920, virtH = 1080;
            ReadVirtualDimensions(virtW, virtH);
            Width = static_cast<UINT>(virtW);
            Height = static_cast<UINT>(virtH);
            ReleaseCaptureResources();
        }
    }

    return OrigResizeBuffers(pSwapChain, BufferCount, Width, Height, NewFormat, SwapChainFlags);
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

        if (outputHwnd && (IsTrackedHwnd(outputHwnd) || ReadTrackedTargetHwnd() == nullptr)) {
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
            InterlockedExchange(&g_Header->DxgiHooked, 1);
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
    if (SUCCEEDED(hr) && ppSwapChain && *ppSwapChain) {
        HookSwapChainVTable(*ppSwapChain, true);
        if (g_Header && tls_InInternalDxgiCall == 0) {
            InterlockedExchange(&g_Header->DxgiHooked, 1);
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
            InterlockedExchange(&g_Header->DxgiHooked, 1);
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
    HMODULE mod = RealLoadLibraryW ? RealLoadLibraryW(lpLibFileName) : nullptr;
    if (mod) {
        EnsureCoreApiPointers();
        HookModuleIAT(mod);
    }
    return mod;
}

HMODULE WINAPI HookedLoadLibraryA(LPCSTR lpLibFileName) {
    if (!RealLoadLibraryA) EnsureCoreApiPointers();
    HMODULE mod = RealLoadLibraryA ? RealLoadLibraryA(lpLibFileName) : nullptr;
    if (mod) {
        EnsureCoreApiPointers();
        HookModuleIAT(mod);
    }
    return mod;
}

HMODULE WINAPI HookedLoadLibraryExW(LPCWSTR lpLibFileName, HANDLE hFile, DWORD dwFlags) {
    if (!RealLoadLibraryExW) EnsureCoreApiPointers();
    HMODULE mod = RealLoadLibraryExW ? RealLoadLibraryExW(lpLibFileName, hFile, dwFlags) : nullptr;
    if (mod && (dwFlags & (LOAD_LIBRARY_AS_DATAFILE | LOAD_LIBRARY_AS_DATAFILE_EXCLUSIVE | LOAD_LIBRARY_AS_IMAGE_RESOURCE)) == 0) {
        EnsureCoreApiPointers();
        HookModuleIAT(mod);
    }
    return mod;
}

HMODULE WINAPI HookedLoadLibraryExA(LPCSTR lpLibFileName, HANDLE hFile, DWORD dwFlags) {
    if (!RealLoadLibraryExA) EnsureCoreApiPointers();
    HMODULE mod = RealLoadLibraryExA ? RealLoadLibraryExA(lpLibFileName, hFile, dwFlags) : nullptr;
    if (mod && (dwFlags & (LOAD_LIBRARY_AS_DATAFILE | LOAD_LIBRARY_AS_DATAFILE_EXCLUSIVE | LOAD_LIBRARY_AS_IMAGE_RESOURCE)) == 0) {
        EnsureCoreApiPointers();
        HookModuleIAT(mod);
    }
    return mod;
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
    } else if (_stricmp(dllName, "kernel32.dll") == 0 ||
               _stricmp(dllName, "api-ms-win-core-libraryloader-l1-2-0.dll") == 0 ||
               _stricmp(dllName, "api-ms-win-core-libraryloader-l1-1-0.dll") == 0) {
        if (strcmp(funcName, "LoadLibraryW") == 0) return reinterpret_cast<void*>(HookedLoadLibraryW);
        if (strcmp(funcName, "LoadLibraryA") == 0) return reinterpret_cast<void*>(HookedLoadLibraryA);
        if (strcmp(funcName, "LoadLibraryExW") == 0) return reinterpret_cast<void*>(HookedLoadLibraryExW);
        if (strcmp(funcName, "LoadLibraryExA") == 0) return reinterpret_cast<void*>(HookedLoadLibraryExA);
    } else if (_stricmp(dllName, "dxgi.dll") == 0) {
        if (strcmp(funcName, "CreateDXGIFactory") == 0) return reinterpret_cast<void*>(HookedCreateDXGIFactory);
        if (strcmp(funcName, "CreateDXGIFactory1") == 0) return reinterpret_cast<void*>(HookedCreateDXGIFactory1);
        if (strcmp(funcName, "CreateDXGIFactory2") == 0) return reinterpret_cast<void*>(HookedCreateDXGIFactory2);
    } else if (_stricmp(dllName, "d3d11.dll") == 0) {
        if (strcmp(funcName, "D3D11CreateDeviceAndSwapChain") == 0) return reinterpret_cast<void*>(HookedD3D11CreateDeviceAndSwapChain);
    }

    return nullptr;
}

void HookModuleIAT(HMODULE mod) {
    if (!mod || IsSystemModulePath(mod)) {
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

            if (reinterpret_cast<void*>(iatThunk->u1.Function) == replacement) {
                continue;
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
    if (!dxgiMod || !d3d11Mod) {
        return;
    }

    EnsureCoreApiPointers();
    if (!RealD3D11CreateDeviceAndSwapChain) {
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
    // Give the process a moment to initialize graphics modules, then hook shared DXGI VTables
    // and ensure TargetHwnd becomes subclassed even before first Present if needed.
    for (int i = 0; i < 60 && InterlockedCompareExchange(&g_StopWorker, 0, 0) == 0; ++i) {
        Sleep(150);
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
