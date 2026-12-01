# Module: Candied.Studio

## 1. Overview
`Candied.Studio` (`net9.0-windows`, WPF + Win32 Interop + Native C++ DXGI Shim) is a **100% pure, standalone 2-Tier Live Vision & Window Host Application**.

* **Namespace:** `Candied.Studio`
* **Dependencies:** `Candied.Primitives`, `Candied.Vision.Protocol`, `Candied.Vision` **ONLY**
* **Strict Isolation Invariant (Enforced by `Candied.ArchitectureTests`):**
  `Candied.Studio` has **ZERO** references to `Candied.Core`, `Candied.Infrastructure`, `Candied.Platforms.*`, decompilers (`ILSpy`), SQLite symbol indexes, or mod compilers. Its sole responsibility is hosting any PC game or emulator window cleanly inside a single embedded viewport, decoupling internal rendering resolution from live UI scaling, and providing 2-Tier live visual perception + Human–AI collaboration.

---

## 2. In-Process Virtual Viewport & Smooth GPU Scaling Pipeline

To eliminate resize stutter, swapchain reallocation freezes, and low-resolution distortion—while keeping **zero external/off-screen ghost windows** on the user's desktop—`Candied.Studio` decouples the hosted process's **internal rendering resolution** (default **`1920 × 1080`**) from the **Studio viewport size**:

1. **Dedicated Host Window Class (`CandiedViewportHost` in `TargetHwndHost`):**
   * Registers a custom Win32 window class (`style = 0`, `hbrBackground = BLACK_BRUSH`) instead of Win32 `"static"`, handling `WM_ERASEBKGND` and `WM_PAINT` with pure black fills so resizing never flashes white `COLOR_BTNFACE` stripes.
   * Respects WPF's `HwndHost.OnWindowPositionChanged` bounding box without overriding parent coordinates, snapping viewport dimensions to even physical device pixels (`UseLayoutRounding`, `SnapsToDevicePixels`).
   * Applies Windows DWM immersive dark chrome (`DWMWA_USE_IMMERSIVE_DARK_MODE`, `DWMWA_CAPTION_COLOR`, `DWMWA_BORDER_COLOR`) so the OS titlebar and window frame match the obsidian `#0E0E11` surface.
2. **Single-Pass Borderless Child Embedding (`Win32WindowEmbedder`):**
   * Strips both top-level `GWL_STYLE` (`WS_POPUP`, `WS_CAPTION`, `WS_BORDER`, `WS_DLGFRAME`, `WS_SYSMENU`, `WS_THICKFRAME`, `WS_MINIMIZEBOX`, `WS_MAXIMIZEBOX`) and `GWL_EXSTYLE` (`WS_EX_DLGMODALFRAME`, `WS_EX_WINDOWEDGE`, `WS_EX_CLIENTEDGE`, `WS_EX_STATICEDGE`, `WS_EX_APPWINDOW`, `WS_EX_TOOLWINDOW`) so zero non-client Win32 border bevels bleed around the hosted client surface.
   * Resizes the hosted child `HWND` edge-to-edge (`0, 0, clientW, clientH`) **without `SWP_NOCOPYBITS`**, using synchronous positioning when GPU virtual scaling is active so dragging Studio's window border scales seamlessly at 60/144 Hz.
3. **Universal Native Viewport Shim (`NativeShim/` -> `Candied.ViewportShim64.dll`, `Candied.ViewportShim32.dll`, `Candied.ShimInjector32.exe`):**
   * `Win32ProcessLauncher` launches targets `CREATE_SUSPENDED`, binds the process handle to `WindowsJobObject`, initializes the shared-memory IPC region (`Local\CandiedViewport_<pid>` via `ViewportShimSession`), and queues a startup APC (`LoadLibraryW`, routed via `Candied.ShimInjector32.exe` for WOW64 32-bit targets) before `ResumeThread`.
   * **SwapChain Resolution Lock & Hardware Stretching:** Hooks DXGI/D3D11 factory and `IDXGISwapChain` VTables (`CreateSwapChain`, `CreateSwapChainForHwnd`, `ResizeBuffers`, `ResizeTarget`, `GetDesc`/`GetDesc1`) so the backbuffer stays locked at the chosen internal resolution (`1920 × 1080` by default) with `DXGI_SCALING_STRETCH`. DWM hardware-scales the GPU surface directly into the physical `WS_CHILD` bounds on every frame with zero swapchain reallocations.
   * **Win32 Virtualization & Full 2D/3D Input Mapping:** Once DXGI is active (`DxgiHooked == 1`), `GetClientRect`, `ScreenToClient`, `ClientToScreen`, `ClipCursor`, and a subclassed `ShimWndProc` virtualize client bounds and translate physical mouse coordinates into virtual coordinates (while passing `RawInput` deltas directly for 3D camera control and locking `ClipCursor` inside Studio's physical stage). Studio's Tier 1 AI synthetic clicks use `WM_CANDIED_SYNTH_MOUSE` (`WM_APP + 0x3C1`) so virtual `1920 × 1080` coordinates are dispatched without double-scaling.
   * **Zero-Idle-Cost On-Demand GPU Frame Capture:** On `GET /screenshot` or `POST /clip` (when no Tier 2 sensor is attached), `ViewportShimSession.TryCaptureGpuFramePng` signals `CaptureRequestSeq` in shared memory; the next `Present()` resolves/copies the full-resolution backbuffer (`1920 × 1080`) into shared memory (`BGRA8`) for PNG encoding.
4. **Hot Resolution Switching & Automatic Deferred-Resize Fallback:**
   * Users can hot-switch the internal resolution (`1920 × 1080`, `1280 × 720`, `2560 × 1440`, `1440 × 1080` 4:3, `1024 × 768` 4:3) at runtime via Studio's toolbar (`ConfigSequence` triggers a single clean `WM_SIZE` inside the shimmed process and `POST /resize` on Tier 2 sensors).
   * Studio's stage view mode preserves exact internal aspect ratios (`Adatta proporzioni` with `#0E0E11` letterbox/pillarbox) or stretches edge-to-edge (`Riempi area (stira)`).
   * If a legacy OpenGL/GDI or protected executable does not trigger `DxgiHooked`, `TargetHostController` automatically falls back to **deferred resize** (`WM_ENTERSIZEMOVE` / `WM_EXITSIZEMOVE` + splitter drag), suspending `HWND` resizing during live drags and applying a single resize upon mouse release.
5. **Multi-Window Isolation & Full-Session Log Streaming (`Win32WindowLocator` & `TargetHostController`):**
   * `Win32WindowLocator` automatically ignores Windows console and IME auxiliary window classes (`ConsoleWindowClass`, `PseudoConsoleWindow`, `CASCADIA_HOSTING_WINDOW_CLASS`, `IME`, `MSCTFIME UI`), respects `WindowClassHint` (such as `UnityWndClass`) during slow plugin startups, and promotes `DxgiOutputHwnd` exposed by `Candied.ViewportShim` whenever an application opens a splash screen or auxiliary window before its GPU render window.
   * `TargetHostController.MonitorLogFileAsync` attaches immediately at process launch (even before `LogOutput.log` exists or gets truncated on startup), resetting on truncation/update so every startup and runtime log line streams live from line 1 into Studio's **`Log`** tab.

---

## 3. Two-Tier Live Vision & Local HTTP Server (`StudioHttpServer`)

Studio binds an ephemeral localhost HTTP server (`127.0.0.1:{studioPort}`, authenticated via `X-Candied-Studio-Token`) and writes `%APPDATA%/Candied/studio_session.json`:

* `GET /status`: Reports Studio window bounds, hosted process status, active `VisionTier` (`BaseWindow` vs `SensorBridge`), virtual internal resolution (`targetWidth × targetHeight`), physical stage panel dimensions (`panelWidth × panelHeight`), and sensor endpoint metadata.
* `POST /launch`: Accepts `{ targetPath, runnerPath?, extraArguments? }`, updates `recent_targets.json`, launches & embeds the target inside a Win32 Job Object (`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`), and brings Studio cleanly on screen.
* `POST /close`: Terminates the hosted process tree cleanly and disposes `ViewportShimSession`.
* `GET /screenshot`: Routes to Tier 2 `GET /screenshot` when connected, with automatic fallback to `ViewportShimSession` GPU backbuffer capture and Win32 `PrintWindow`/`BitBlt`.
* `POST /input`: Routes 3-channel `VisionInputRequest` (`pointer`, `keyboard`, `gamepad`) to Tier 2 virtual devices or Tier 1 Win32 messages (`WM_CANDIED_SYNTH_MOUSE` when virtualized, standard `WM_*` otherwise).
* `POST /human-task`: Opens a non-intrusive verification card inside the right-hand **`Sessione`** side panel (never overlaid on the game viewport) so the user can type notes/comments, attach screenshots, and confirm or report an issue.
* `POST /clip`: Composes a multi-frame PNG contact sheet from `FrameRingBuffer` (`PurePngContactSheetBuilder`), automatically pausing background frame sampling while `IsUserResizing` is active.

---

## 4. Minimalist Obsidian UI & Focus Handoff (`Themes/StudioTheme.xaml` & `MainWindow.xaml`)

* **Design System (`StudioTheme.xaml`):** Self-contained obsidian/zinc dark control templates for `Button`, `TextBox` (with `Tag` placeholder), `ComboBox`, slim `ScrollBar`/`ScrollViewer`, `TabControl`, `ListBox`, and crisp vector `Geometry` icons — eliminating all default white Windows Aero chrome and emoji clutter.
* **Single-Row Command Bar:** Target selector, smart file/ROM picker (prompting for an emulator executable only when a ROM extension is selected), contextual `Avvia` / `Riavvia` / `Ferma` controls, **Internal Resolution** selector (`1920 × 1080` default, `1280 × 720`, `2560 × 1440`, `1440 × 1080`, `1024 × 768`), **Viewport Fit Mode** (`Adatta proporzioni`, `Riempi area (stira)`), quick `Frame` / `Clip` capture, conditional `Isola input` toggle, and side-panel toggle.
* **4-Tab Collapsible Side Panel (`Sessione`, `Comandi`, `Log`, `Scena`):**
  1. **`Sessione`:** Dedicated Human–AI feedback composer (never overlaid on the game stage) with explicit Win32-to-WPF `SetFocus` keyboard handoff when clicking `TextBox` controls, `Ctrl+Enter` submission, standalone note saving (`latest_user_feedback.txt`), and latest frame/clip preview.
  2. **`Comandi`:** Live-synced view of the controls associated with the active application (`controls.json`), auto-refreshing when updated on disk by MCP `set-controls`, with one-click live dispatch (`Invia`), custom binding association (`Tastiera` / `Gamepad`), and entry removal.
  3. **`Log`:** Monospace runtime log stream fed live from line 1 of the target's log file (`LogOutput.log` + `[Host]` / `[SensorBridge]` events) with instant search, `Errori` filter toggle, copy, and clear actions.
  4. **`Scena`:** Live Tier 2 scene node inspector.
