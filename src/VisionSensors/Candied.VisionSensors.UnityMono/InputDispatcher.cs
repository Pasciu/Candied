using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Candied.Vision.Protocol;
using UnityEngine;

namespace Candied.VisionSensors.UnityMono;

public static class InputDispatcher
{
    private const uint WM_ACTIVATE = 0x0006;
    private const uint WM_SETFOCUS = 0x0007;
    private const uint WM_KEYDOWN = 0x0100;
    private const uint WM_KEYUP = 0x0101;
    private const uint WM_MOUSEMOVE = 0x0200;
    private const uint WM_LBUTTONDOWN = 0x0201;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_RBUTTONDOWN = 0x0204;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint WM_MBUTTONDOWN = 0x0207;
    private const uint WM_MBUTTONUP = 0x0208;
    private static readonly IntPtr WA_ACTIVE = new IntPtr(1);
    private static readonly IntPtr MK_LBUTTON = new IntPtr(0x0001);
    private static readonly IntPtr MK_RBUTTON = new IntPtr(0x0002);
    private static readonly IntPtr MK_MBUTTON = new IntPtr(0x0010);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hWnd);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetClassNameW")]
    private static extern int GetClassName(IntPtr hWnd, [Out] char[] lpClassName, int nMaxCount);

    private static IntPtr _cachedHwnd = IntPtr.Zero;

    public static IntPtr FindUnityHwnd()
    {
        if (_cachedHwnd != IntPtr.Zero && IsWindow(_cachedHwnd))
        {
            return _cachedHwnd;
        }

        uint currentPid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
        IntPtr found = IntPtr.Zero;
        var buffer = new char[256];

        bool MatchesUnityWindow(IntPtr candidate)
        {
            uint threadId = GetWindowThreadProcessId(candidate, out uint pid);
            if (threadId == 0 || pid != currentPid)
            {
                return false;
            }

            int len = GetClassName(candidate, buffer, buffer.Length);
            return len > 0 && new string(buffer, 0, len) == "UnityWndClass";
        }

        _ = EnumWindows((topHwnd, topParam) =>
        {
            if (MatchesUnityWindow(topHwnd))
            {
                found = topHwnd;
                return false;
            }

            _ = EnumChildWindows(topHwnd, (childHwnd, childParam) =>
            {
                if (MatchesUnityWindow(childHwnd))
                {
                    found = childHwnd;
                    return false;
                }

                return true;
            }, IntPtr.Zero);

            return found == IntPtr.Zero;
        }, IntPtr.Zero);

        if (found != IntPtr.Zero)
        {
            _cachedHwnd = found;
        }

        return found;
    }

    public static void EnsureNativeUnityWindowActive()
    {
        try
        {
            Application.runInBackground = true;
            IntPtr hwnd = FindUnityHwnd();
            if (hwnd != IntPtr.Zero)
            {
                _ = SendMessage(hwnd, WM_ACTIVATE, WA_ACTIVE, IntPtr.Zero);
                _ = SendMessage(hwnd, WM_SETFOCUS, IntPtr.Zero, IntPtr.Zero);
            }
        }
        catch
        {
        }
    }

    public static IEnumerator DispatchCoroutine(
        VisionInputRequest request,
        string? methodOverride,
        Action<VisionInputResponse> onComplete)
    {
        string channel = request.Channel ?? VisionConstants.ChannelPointer;

        if (string.Equals(channel, VisionConstants.ChannelKeyboard, StringComparison.OrdinalIgnoreCase))
        {
            yield return DispatchKeyboardCoroutine(request, onComplete);
            yield break;
        }

        if (string.Equals(channel, VisionConstants.ChannelGamepad, StringComparison.OrdinalIgnoreCase))
        {
            yield return DispatchGamepadCoroutine(request, onComplete);
            yield break;
        }

        yield return DispatchPointerCoroutine(request, methodOverride, onComplete);
    }

    private static IEnumerator DispatchKeyboardCoroutine(
        VisionInputRequest request,
        Action<VisionInputResponse> onComplete)
    {
        string key = request.Key ?? string.Empty;
        if (string.IsNullOrEmpty(key))
        {
            onComplete(new VisionInputResponse
            {
                Success = false,
                Channel = VisionConstants.ChannelKeyboard,
                Action = request.Action ?? string.Empty,
                Message = "Missing 'key' for keyboard input."
            });
            yield break;
        }

        EnsureNativeUnityWindowActive();
        IntPtr hwnd = FindUnityHwnd();
        int vk = MapKeyToVk(key);
        string action = (request.Action ?? "press").Trim().ToLowerInvariant();
        int hold = Math.Max(1, request.HoldFrames);

        if (action == "down")
        {
            ApplyModifiers(request.Modifiers, isDown: true, hwnd);
            if (hwnd != IntPtr.Zero && vk > 0) _ = PostMessage(hwnd, WM_KEYDOWN, new IntPtr(vk), IntPtr.Zero);
            bool queued = VirtualInputDeviceManager.SetKeyState(key, true);
            yield return null;
            onComplete(new VisionInputResponse
            {
                Success = true,
                Channel = VisionConstants.ChannelKeyboard,
                Action = "down",
                Message = queued
                    ? "Keyboard key '" + key + "' pressed down via CandiedVirtualKeyboard."
                    : "Keyboard key '" + key + "' pressed down."
            });
            yield break;
        }

        if (action == "up")
        {
            bool queued = VirtualInputDeviceManager.SetKeyState(key, false);
            if (hwnd != IntPtr.Zero && vk > 0) _ = PostMessage(hwnd, WM_KEYUP, new IntPtr(vk), IntPtr.Zero);
            ApplyModifiers(request.Modifiers, isDown: false, hwnd);
            yield return null;
            onComplete(new VisionInputResponse
            {
                Success = true,
                Channel = VisionConstants.ChannelKeyboard,
                Action = "up",
                Message = queued
                    ? "Keyboard key '" + key + "' released via CandiedVirtualKeyboard."
                    : "Keyboard key '" + key + "' released."
            });
            yield break;
        }

        ApplyModifiers(request.Modifiers, isDown: true, hwnd);
        if (hwnd != IntPtr.Zero && vk > 0)
        {
            _ = PostMessage(hwnd, WM_KEYDOWN, new IntPtr(vk), IntPtr.Zero);
        }

        bool inputSystemQueued = VirtualInputDeviceManager.SetKeyState(key, true);
        for (int i = 0; i < hold; i++)
        {
            yield return null;
        }

        VirtualInputDeviceManager.SetKeyState(key, false);
        if (hwnd != IntPtr.Zero && vk > 0)
        {
            _ = PostMessage(hwnd, WM_KEYUP, new IntPtr(vk), IntPtr.Zero);
        }

        ApplyModifiers(request.Modifiers, isDown: false, hwnd);
        if (!VirtualInputDeviceManager.IsStrictIsolationEnabled)
        {
            VirtualInputDeviceManager.RestorePhysicalDevicesCurrentIfAvailable();
        }
        yield return null;

        onComplete(new VisionInputResponse
        {
            Success = true,
            Channel = VisionConstants.ChannelKeyboard,
            Action = request.Action ?? string.Empty,
            Message = inputSystemQueued
                ? "Keyboard key '" + key + "' dispatched via CandiedVirtualKeyboard + legacy/Win32."
                : "Keyboard key '" + key + "' dispatched."
        });
    }

    private static void ApplyModifiers(List<string>? modifiers, bool isDown, IntPtr hwnd)
    {
        if (modifiers == null || modifiers.Count == 0) return;
        for (int i = 0; i < modifiers.Count; i++)
        {
            string mod = modifiers[i];
            if (string.IsNullOrEmpty(mod)) continue;
            VirtualInputDeviceManager.SetKeyState(mod, isDown);
            int modVk = MapKeyToVk(mod);
            if (hwnd != IntPtr.Zero && modVk > 0)
            {
                _ = PostMessage(hwnd, isDown ? WM_KEYDOWN : WM_KEYUP, new IntPtr(modVk), IntPtr.Zero);
            }
        }
    }

    private static IEnumerator DispatchGamepadCoroutine(
        VisionInputRequest request,
        Action<VisionInputResponse> onComplete)
    {
        EnsureNativeUnityWindowActive();
        string action = (request.Action ?? "press").Trim().ToLowerInvariant();

        if (action == "stick")
        {
            bool stickQueued = VirtualInputDeviceManager.SetGamepadStick(
                request.Stick ?? "left",
                request.StickX ?? 0f,
                request.StickY ?? 0f);
            yield return null;
            onComplete(new VisionInputResponse
            {
                Success = true,
                Channel = VisionConstants.ChannelGamepad,
                Action = "stick",
                Message = stickQueued
                    ? "Gamepad stick updated via CandiedVirtualGamepad."
                    : "Gamepad stick state updated."
            });
            yield break;
        }

        string button = request.GamepadButton ?? "South";
        int hold = Math.Max(1, request.HoldFrames);
        IntPtr hwnd = FindUnityHwnd();
        int fallbackVk = MapGamepadToFallbackVk(button);

        if (action == "down")
        {
            bool gpDown = VirtualInputDeviceManager.SetGamepadButtonState(button, true);
            if (!gpDown && hwnd != IntPtr.Zero && fallbackVk > 0)
            {
                _ = PostMessage(hwnd, WM_KEYDOWN, new IntPtr(fallbackVk), IntPtr.Zero);
            }

            yield return null;
            onComplete(new VisionInputResponse
            {
                Success = true,
                Channel = VisionConstants.ChannelGamepad,
                Action = "down",
                Message = gpDown
                    ? "Gamepad button '" + button + "' pressed down via CandiedVirtualGamepad."
                    : "Gamepad button '" + button + "' fallback key pressed down."
            });
            yield break;
        }

        if (action == "up")
        {
            bool gpUp = VirtualInputDeviceManager.SetGamepadButtonState(button, false);
            if (!gpUp && hwnd != IntPtr.Zero && fallbackVk > 0)
            {
                _ = PostMessage(hwnd, WM_KEYUP, new IntPtr(fallbackVk), IntPtr.Zero);
            }

            yield return null;
            onComplete(new VisionInputResponse
            {
                Success = true,
                Channel = VisionConstants.ChannelGamepad,
                Action = "up",
                Message = gpUp
                    ? "Gamepad button '" + button + "' released via CandiedVirtualGamepad."
                    : "Gamepad button '" + button + "' fallback key released."
            });
            yield break;
        }

        bool queuedOnVirtualPad = VirtualInputDeviceManager.SetGamepadButtonState(button, true);
        if (!queuedOnVirtualPad && hwnd != IntPtr.Zero && fallbackVk > 0)
        {
            _ = PostMessage(hwnd, WM_KEYDOWN, new IntPtr(fallbackVk), IntPtr.Zero);
        }

        for (int i = 0; i < hold; i++)
        {
            yield return null;
        }

        VirtualInputDeviceManager.SetGamepadButtonState(button, false);
        if (!queuedOnVirtualPad && hwnd != IntPtr.Zero && fallbackVk > 0)
        {
            _ = PostMessage(hwnd, WM_KEYUP, new IntPtr(fallbackVk), IntPtr.Zero);
        }

        if (!VirtualInputDeviceManager.IsStrictIsolationEnabled)
        {
            VirtualInputDeviceManager.RestorePhysicalDevicesCurrentIfAvailable();
        }

        yield return null;
        onComplete(new VisionInputResponse
        {
            Success = true,
            Channel = VisionConstants.ChannelGamepad,
            Action = request.Action ?? string.Empty,
            Message = queuedOnVirtualPad
                ? "Gamepad button '" + button + "' dispatched via CandiedVirtualGamepad."
                : "Gamepad button '" + button + "' dispatched via fallback key."
        });
    }

    private static IEnumerator DispatchPointerCoroutine(
        VisionInputRequest request,
        string? methodOverride,
        Action<VisionInputResponse> onComplete)
    {
        EnsureNativeUnityWindowActive();

        if (!string.IsNullOrEmpty(request.TargetElementId))
        {
            var uiRes = UguiClickDispatcher.Click(request);
            yield return null;
            onComplete(uiRes);
            yield break;
        }

        float imageX = request.X ?? (Screen.width * 0.5f);
        float imageY = request.Y ?? (Screen.height * 0.5f);
        string action = (request.Action ?? "click").Trim().ToLowerInvariant();

        if (action == "release_isolation")
        {
            bool released = VirtualInputDeviceManager.ReleaseIsolation();
            yield return null;
            onComplete(new VisionInputResponse
            {
                Success = released,
                Channel = VisionConstants.ChannelPointer,
                Action = "release_isolation",
                HitPointX = imageX,
                HitPointY = imageY,
                Message = released ? "Physical input restored (strict AI isolation disabled)." : "Failed to release isolation."
            });
            yield break;
        }

        if (action == "isolate")
        {
            float targetY = Screen.height - imageY;
            bool isolated = VirtualInputDeviceManager.EnableStrictIsolation(imageX, targetY);
            yield return null;
            onComplete(new VisionInputResponse
            {
                Success = isolated,
                Channel = VisionConstants.ChannelPointer,
                Action = "isolate",
                HitPointX = imageX,
                HitPointY = imageY,
                Message = isolated ? "Strict virtual AI input isolation enabled." : "Virtual input isolation unavailable."
            });
            yield break;
        }

        string chosenMethod = methodOverride ?? request.Method ?? DetermineDefaultPointerMethod();
        if (string.Equals(chosenMethod, "legacy", StringComparison.OrdinalIgnoreCase))
        {
            int screenHeight = Screen.height;
            float screenY = screenHeight - imageY;
            VirtualInputDeviceManager.SetMouseState(imageX, screenY, 0, 0);
            yield return null;
            if (action != "move")
            {
                ushort mask = (ushort)(1 << request.Button);
                if (action == "down")
                {
                    VirtualInputDeviceManager.SetMouseState(imageX, screenY, mask, 1);
                }
                else if (action == "up")
                {
                    VirtualInputDeviceManager.SetMouseState(imageX, screenY, 0, 0);
                    VirtualInputDeviceManager.CompleteTransientPointerInteraction();
                }
                else
                {
                    VirtualInputDeviceManager.SetMouseState(imageX, screenY, mask, 1);
                    yield return null;
                    VirtualInputDeviceManager.SetMouseState(imageX, screenY, 0, 0);
                    VirtualInputDeviceManager.CompleteTransientPointerInteraction();
                }
            }
            else
            {
                VirtualInputDeviceManager.CompleteTransientPointerInteraction();
            }

            onComplete(UguiClickDispatcher.Click(request));
            yield break;
        }

        IntPtr uHwnd = FindUnityHwnd();
        int px = (int)Math.Round(imageX);
        int py = (int)Math.Round(imageY);
        IntPtr lParam = (IntPtr)(((py & 0xFFFF) << 16) | (px & 0xFFFF));

        if (string.Equals(chosenMethod, "postmessage", StringComparison.OrdinalIgnoreCase))
        {
            if (uHwnd == IntPtr.Zero)
            {
                onComplete(new VisionInputResponse
                {
                    Success = false,
                    Channel = VisionConstants.ChannelPointer,
                    Action = request.Action ?? string.Empty,
                    HitPointX = imageX,
                    HitPointY = imageY,
                    Message = "UnityWndClass HWND not found."
                });
                yield break;
            }

            PostWin32PointerAction(uHwnd, action, request.Button, lParam, out uint upMsg);
            if (action == "click" || action == "press")
            {
                for (int i = 0; i < Math.Max(1, request.HoldFrames); i++) yield return null;
                _ = PostMessage(uHwnd, upMsg, IntPtr.Zero, lParam);
            }

            yield return null;
            onComplete(new VisionInputResponse
            {
                Success = true,
                Channel = VisionConstants.ChannelPointer,
                Action = request.Action ?? string.Empty,
                HitPointX = imageX,
                HitPointY = imageY,
                Message = "Win32 PostMessage pointer action executed."
            });
            yield break;
        }

        // Default: InputSystem CandiedVirtualMouse (non-destructive shared mode unless strict isolation is enabled)
        int sh = Screen.height;
        float sx = imageX;
        float sy = sh - imageY;

        if (action == "move")
        {
            bool moved = false;
            for (int f = 0; f < 3; f++)
            {
                moved = VirtualInputDeviceManager.SetMouseState(sx, sy, 0, 0);
                yield return null;
            }

            if (uHwnd != IntPtr.Zero) _ = PostMessage(uHwnd, WM_MOUSEMOVE, IntPtr.Zero, lParam);
            VirtualInputDeviceManager.CompleteTransientPointerInteraction();

            onComplete(new VisionInputResponse
            {
                Success = moved,
                Channel = VisionConstants.ChannelPointer,
                Action = "move",
                HitPointX = imageX,
                HitPointY = imageY,
                Message = moved ? "Virtual mouse moved." : "Failed to move virtual mouse."
            });
            yield break;
        }

        bool provisioned = false;
        for (int f = 0; f < 3; f++)
        {
            provisioned = VirtualInputDeviceManager.SetMouseState(sx, sy, 0, 0);
            if (!provisioned) break;
            yield return null;
        }

        if (!provisioned)
        {
            onComplete(new VisionInputResponse
            {
                Success = false,
                Channel = VisionConstants.ChannelPointer,
                Action = request.Action ?? string.Empty,
                HitPointX = imageX,
                HitPointY = imageY,
                Message = "CandiedVirtualMouse unavailable in UnityEngine.InputSystem."
            });
            yield break;
        }

        ushort btnMask = (ushort)(1 << request.Button);
        if (action == "down")
        {
            VirtualInputDeviceManager.SetMouseState(sx, sy, btnMask, 1);
            if (uHwnd != IntPtr.Zero) PostWin32PointerAction(uHwnd, "down", request.Button, lParam, out _);
            yield return null;
            onComplete(new VisionInputResponse
            {
                Success = true,
                Channel = VisionConstants.ChannelPointer,
                Action = "down",
                HitPointX = imageX,
                HitPointY = imageY,
                Message = "Pointer down dispatched via CandiedVirtualMouse."
            });
            yield break;
        }

        if (action == "up")
        {
            VirtualInputDeviceManager.SetMouseState(sx, sy, 0, 0);
            if (uHwnd != IntPtr.Zero) PostWin32PointerAction(uHwnd, "up", request.Button, lParam, out _);
            yield return null;
            VirtualInputDeviceManager.CompleteTransientPointerInteraction();
            onComplete(new VisionInputResponse
            {
                Success = true,
                Channel = VisionConstants.ChannelPointer,
                Action = "up",
                HitPointX = imageX,
                HitPointY = imageY,
                Message = "Pointer up dispatched via CandiedVirtualMouse."
            });
            yield break;
        }

        if (uHwnd != IntPtr.Zero && !VirtualInputDeviceManager.IsStrictIsolationEnabled)
        {
            // Also notify IMGUI/OnGUI listeners without moving physical OS cursor
            PostWin32PointerAction(uHwnd, "down", request.Button, lParam, out uint win32UpMsg);
            for (int f = 0; f < Math.Max(1, request.HoldFrames); f++)
            {
                VirtualInputDeviceManager.SetMouseState(sx, sy, btnMask, 1);
                yield return null;
            }

            _ = PostMessage(uHwnd, win32UpMsg, IntPtr.Zero, lParam);
        }
        else
        {
            for (int f = 0; f < Math.Max(1, request.HoldFrames); f++)
            {
                VirtualInputDeviceManager.SetMouseState(sx, sy, btnMask, 1);
                yield return null;
            }
        }

        for (int f = 0; f < 2; f++)
        {
            VirtualInputDeviceManager.SetMouseState(sx, sy, 0, 0);
            yield return null;
        }

        VirtualInputDeviceManager.CompleteTransientPointerInteraction();

        string modeLabel = VirtualInputDeviceManager.IsStrictIsolationEnabled ? "isolated" : "shared";
        onComplete(new VisionInputResponse
        {
            Success = true,
            Channel = VisionConstants.ChannelPointer,
            Action = request.Action ?? string.Empty,
            HitPointX = imageX,
            HitPointY = imageY,
            Message = "Click dispatched via CandiedVirtualMouse (" + modeLabel + " mode, physical mouse preserved)."
        });
    }

    private static void PostWin32PointerAction(IntPtr hwnd, string action, int button, IntPtr lParam, out uint upMsg)
    {
        uint downMsg = button == 1 ? WM_RBUTTONDOWN : (button == 2 ? WM_MBUTTONDOWN : WM_LBUTTONDOWN);
        upMsg = button == 1 ? WM_RBUTTONUP : (button == 2 ? WM_MBUTTONUP : WM_LBUTTONUP);
        IntPtr wParam = button == 1 ? MK_RBUTTON : (button == 2 ? MK_MBUTTON : MK_LBUTTON);

        _ = PostMessage(hwnd, WM_MOUSEMOVE, IntPtr.Zero, lParam);
        if (action == "up")
        {
            _ = PostMessage(hwnd, upMsg, IntPtr.Zero, lParam);
        }
        else if (action != "move")
        {
            _ = PostMessage(hwnd, downMsg, wParam, lParam);
        }
    }

    private static string DetermineDefaultPointerMethod()
    {
        if (!string.IsNullOrEmpty(CapabilitiesDetector.ActivePointerMethod))
        {
            return CapabilitiesDetector.ActivePointerMethod;
        }

        if (CapabilitiesDetector.HasInputSystem) return "input_system";
        if (CapabilitiesDetector.HasLegacyInput) return "legacy";
        return "postmessage";
    }

    private static int MapKeyToVk(string key)
    {
        string trimmed = key.Trim();
        if (trimmed.Length == 1)
        {
            char c = char.ToUpperInvariant(trimmed[0]);
            if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) return c;
        }

        string lower = trimmed.ToLowerInvariant();
        if (lower.Length >= 2 && lower[0] == 'f' && int.TryParse(lower.Substring(1), out int fNum) && fNum >= 1 && fNum <= 12)
        {
            return 0x70 + (fNum - 1);
        }

        switch (lower)
        {
            case "enter":
            case "return": return 0x0D;
            case "escape":
            case "esc": return 0x1B;
            case "space": return 0x20;
            case "tab": return 0x09;
            case "backspace": return 0x08;
            case "delete":
            case "del": return 0x2E;
            case "insert":
            case "ins": return 0x2D;
            case "home": return 0x24;
            case "end": return 0x23;
            case "pageup":
            case "pgup": return 0x21;
            case "pagedown":
            case "pgdn": return 0x22;
            case "shift":
            case "leftshift": return 0xA0;
            case "rightshift": return 0xA1;
            case "ctrl":
            case "control":
            case "leftctrl": return 0xA2;
            case "rightctrl": return 0xA3;
            case "alt":
            case "leftalt": return 0xA4;
            case "rightalt": return 0xA5;
            case "uparrow":
            case "up": return 0x26;
            case "downarrow":
            case "down": return 0x28;
            case "leftarrow":
            case "left": return 0x25;
            case "rightarrow":
            case "right": return 0x27;
            default: return 0;
        }
    }

    private static int MapGamepadToFallbackVk(string button)
    {
        switch (button.Trim().ToLowerInvariant())
        {
            case "south":
            case "a":
            case "start": return 0x0D;
            case "east":
            case "b": return 0x1B;
            case "select": return 0x08;
            case "dpadup": return 0x26;
            case "dpaddown": return 0x28;
            case "dpadleft": return 0x25;
            case "dpadright": return 0x27;
            default: return 0;
        }
    }
}
