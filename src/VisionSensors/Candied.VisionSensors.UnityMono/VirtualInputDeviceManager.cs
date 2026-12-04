using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Candied.Vision.Protocol;
using HarmonyLib;
using UnityEngine;

namespace Candied.VisionSensors.UnityMono;

public static class VirtualInputDeviceManager
{
    public const string VirtualMouseName = VirtualInputStateTracker.DefaultVirtualMouseName;
    public const string VirtualKeyboardName = VirtualInputStateTracker.DefaultVirtualKeyboardName;
    public const string VirtualGamepadName = VirtualInputStateTracker.DefaultVirtualGamepadName;

    public static VirtualInputStateTracker StateTracker { get; } = new VirtualInputStateTracker();

    private static bool _harmonyPatched;
    private static bool _sensorActive;
    private static bool _strictIsolationEnabled;

    private static bool _reflectionInitialized;
    private static Type? _inputSystemType;
    private static Type? _inputDeviceType;
    private static Type? _mouseType;
    private static Type? _keyboardType;
    private static Type? _gamepadType;
    private static Type? _mouseStateType;
    private static Type? _keyboardStateType;
    private static Type? _gamepadStateType;
    private static Type? _keyEnumType;
    private static Type? _gamepadButtonEnumType;
    private static Type? _inputUserType;
    private static Type? _pairingOptionsType;

    private static MethodInfo? _addDeviceMethod;
    private static MethodInfo? _disableDeviceMethod;
    private static MethodInfo? _enableDeviceMethod;
    private static MethodInfo? _makeCurrentMethod;
    private static MethodInfo? _queueMouseStateMethod;
    private static MethodInfo? _queueKeyboardStateMethod;
    private static MethodInfo? _queueGamepadStateMethod;
    private static ConstructorInfo? _keyboardStateArrayCtor;
    private static MethodInfo? _keyboardStateSetMethod;
    private static MethodInfo? _performPairingMethod;
    private static MethodInfo? _unpairDeviceMethod;

    private static PropertyInfo? _devicesProperty;
    private static PropertyInfo? _runInBackgroundProperty;
    private static PropertyInfo? _deviceNameProperty;
    private static PropertyInfo? _deviceEnabledProperty;
    private static PropertyInfo? _mouseCurrentProperty;
    private static PropertyInfo? _keyboardCurrentProperty;
    private static PropertyInfo? _gamepadCurrentProperty;
    private static PropertyInfo? _allUsersProperty;
    private static PropertyInfo? _userPairedDevicesProperty;

    private static FieldInfo? _mousePosField;
    private static FieldInfo? _mouseDeltaField;
    private static FieldInfo? _mouseBtnField;
    private static FieldInfo? _mouseClickCountField;

    private static FieldInfo? _gpButtonsField;
    private static FieldInfo? _gpLeftStickField;
    private static FieldInfo? _gpRightStickField;
    private static FieldInfo? _gpLeftTriggerField;
    private static FieldInfo? _gpRightTriggerField;

    private static Dictionary<string, object>? _inputSystemKeyLookup;
    private static Dictionary<string, int>? _gamepadButtonBitLookup;
    private static readonly HashSet<string> ActiveInputSystemKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    private static object? _virtualMouseDevice;
    private static object? _virtualKeyboardDevice;
    private static object? _virtualGamepadDevice;

    public static bool IsIsolated => _strictIsolationEnabled;
    public static bool IsStrictIsolationEnabled => _strictIsolationEnabled;

    public static void Initialize()
    {
        _sensorActive = true;
        try
        {
            Application.runInBackground = true;
        }
        catch
        {
        }

        EnsureReflectionInitialized();
        TryEnableInputSystemRunInBackground();

        if (_harmonyPatched) return;
        _harmonyPatched = true;

        try
        {
            var harmony = new Harmony("com.candied.visionsensor.virtualinput");

            Type? appType = CapabilitiesDetector.FindType("UnityEngine.Application");
            MethodInfo? isFocusedGetter = appType?.GetProperty("isFocused", BindingFlags.Public | BindingFlags.Static)?.GetGetMethod();
            if (isFocusedGetter != null)
            {
                harmony.Patch(
                    isFocusedGetter,
                    postfix: new HarmonyMethod(typeof(VirtualInputDeviceManager).GetMethod(nameof(ApplicationIsFocusedPostfix), BindingFlags.NonPublic | BindingFlags.Static)!));
            }

            Type? inputType = CapabilitiesDetector.FindType("UnityEngine.Input");
            if (inputType != null)
            {
                PatchStaticGetter(harmony, inputType, "mousePosition", nameof(InputMousePositionPostfix));
                PatchStaticGetter(harmony, inputType, "mousePresent", nameof(InputMousePresentPostfix));
                PatchStaticMethod(harmony, inputType, "GetMouseButton", new[] { typeof(int) }, nameof(InputGetMouseButtonPostfix));
                PatchStaticMethod(harmony, inputType, "GetMouseButtonDown", new[] { typeof(int) }, nameof(InputGetMouseButtonDownPostfix));
                PatchStaticMethod(harmony, inputType, "GetMouseButtonUp", new[] { typeof(int) }, nameof(InputGetMouseButtonUpPostfix));

                PatchStaticMethod(harmony, inputType, "GetKey", new[] { typeof(string) }, nameof(InputGetKeyStringPostfix));
                PatchStaticMethod(harmony, inputType, "GetKeyDown", new[] { typeof(string) }, nameof(InputGetKeyDownStringPostfix));
                PatchStaticMethod(harmony, inputType, "GetKeyUp", new[] { typeof(string) }, nameof(InputGetKeyUpStringPostfix));

                PatchStaticMethod(harmony, inputType, "GetKey", new[] { typeof(KeyCode) }, nameof(InputGetKeyCodePostfix));
                PatchStaticMethod(harmony, inputType, "GetKeyDown", new[] { typeof(KeyCode) }, nameof(InputGetKeyCodeDownPostfix));
                PatchStaticMethod(harmony, inputType, "GetKeyUp", new[] { typeof(KeyCode) }, nameof(InputGetKeyCodeUpPostfix));
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[Candied.VisionSensor] VirtualInput Harmony setup warning: " + ex.Message);
        }
    }

    public static void Shutdown()
    {
        _sensorActive = false;
        ReleaseIsolation();
    }

    public static bool EnableStrictIsolation(float screenX, float screenY)
    {
        _strictIsolationEnabled = true;
        int frame = SafeGetFrameCount();
        StateTracker.UpdateMouseState(screenX, screenY, 0, 0, frame);

        object? virtualMouse = EnsureVirtualDevicesReady(disablePhysicalDevices: true);
        MakeAllVirtualDevicesCurrent();
        if (virtualMouse != null)
        {
            QueueMouseStateOnDevice(virtualMouse, new Vector2(screenX, screenY), 0, 0);
        }

        if (_virtualKeyboardDevice != null)
        {
            QueueKeyboardStateOnDevice(_virtualKeyboardDevice);
        }

        if (_virtualGamepadDevice != null)
        {
            FlushGamepadStateToInputSystem();
        }

        return virtualMouse != null || CapabilitiesDetector.HasLegacyInput;
    }

    public static bool SetMouseState(float screenX, float screenY, ushort buttonsMask, ushort clickCount, int currentFrame = -1)
    {
        int frame = currentFrame >= 0 ? currentFrame : SafeGetFrameCount();
        StateTracker.UpdateMouseState(screenX, screenY, buttonsMask, clickCount, frame);

        object? virtualMouse = EnsureVirtualDevicesReady(disablePhysicalDevices: _strictIsolationEnabled);
        if (virtualMouse == null || _queueMouseStateMethod == null || _mouseStateType == null)
        {
            return false;
        }

        if (_makeCurrentMethod != null)
        {
            try { _makeCurrentMethod.Invoke(virtualMouse, null); } catch { }
        }

        QueueMouseStateOnDevice(virtualMouse, new Vector2(StateTracker.ScreenX, StateTracker.ScreenY), StateTracker.ButtonsMask, StateTracker.ClickCount);
        return true;
    }

    public static void CompleteTransientPointerInteraction()
    {
        if (_strictIsolationEnabled)
        {
            return;
        }

        StateTracker.SetIsolated(false);
        RestorePhysicalDevicesCurrentIfAvailable();
    }

    public static bool SetKeyState(string keyName, bool isDown)
    {
        if (string.IsNullOrEmpty(keyName))
        {
            return false;
        }

        string normalized = NormalizeKeyIdentifier(keyName);
        StateTracker.UpdateKeyState(normalized, isDown, SafeGetFrameCount());

        if (isDown)
        {
            ActiveInputSystemKeys.Add(normalized);
        }
        else
        {
            ActiveInputSystemKeys.Remove(normalized);
        }

        EnsureVirtualDevicesReady(disablePhysicalDevices: _strictIsolationEnabled);
        if (_virtualKeyboardDevice == null || _queueKeyboardStateMethod == null || _keyboardStateType == null)
        {
            return false;
        }

        if (_makeCurrentMethod != null)
        {
            try { _makeCurrentMethod.Invoke(_virtualKeyboardDevice, null); } catch { }
        }

        return QueueKeyboardStateOnDevice(_virtualKeyboardDevice);
    }

    public static bool SetGamepadButtonState(string buttonName, bool isDown)
    {
        StateTracker.UpdateGamepadButtonState(buttonName, isDown);
        return FlushGamepadStateToInputSystem();
    }

    public static bool SetGamepadStick(string stickName, float x, float y)
    {
        StateTracker.UpdateGamepadStick(stickName, x, y);
        return FlushGamepadStateToInputSystem();
    }

    public static bool ReleaseIsolation()
    {
        float lastX = StateTracker.ScreenX;
        float lastY = StateTracker.ScreenY;
        _strictIsolationEnabled = false;
        ActiveInputSystemKeys.Clear();
        StateTracker.SetIsolated(false);

        EnsureReflectionInitialized();
        if (_inputSystemType == null || _inputDeviceType == null)
        {
            return true;
        }

        try
        {
            if (_virtualMouseDevice != null)
            {
                QueueMouseStateOnDevice(_virtualMouseDevice, new Vector2(lastX, lastY), 0, 0);
                UnpairAndDisableVirtualDevice(_virtualMouseDevice);
            }

            if (_virtualKeyboardDevice != null)
            {
                QueueKeyboardStateOnDevice(_virtualKeyboardDevice);
                UnpairAndDisableVirtualDevice(_virtualKeyboardDevice);
            }

            if (_virtualGamepadDevice != null)
            {
                FlushGamepadStateToInputSystem();
                UnpairAndDisableVirtualDevice(_virtualGamepadDevice);
            }

            ReEnableAllPhysicalDevices();
            RestorePhysicalDevicesCurrentIfAvailable();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static void OnFrameUpdate()
    {
        if (!_strictIsolationEnabled)
        {
            return;
        }

        try
        {
            object? virtualMouse = EnsureVirtualDevicesReady(disablePhysicalDevices: true);
            if (virtualMouse != null && _queueMouseStateMethod != null && _mouseStateType != null)
            {
                QueueMouseStateOnDevice(virtualMouse, new Vector2(StateTracker.ScreenX, StateTracker.ScreenY), StateTracker.ButtonsMask, StateTracker.ClickCount);
            }
        }
        catch
        {
        }
    }

    private static bool FlushGamepadStateToInputSystem()
    {
        EnsureVirtualDevicesReady(disablePhysicalDevices: _strictIsolationEnabled);
        if (_virtualGamepadDevice == null || _queueGamepadStateMethod == null || _gamepadStateType == null)
        {
            return false;
        }

        try
        {
            if (_makeCurrentMethod != null)
            {
                _makeCurrentMethod.Invoke(_virtualGamepadDevice, null);
            }

            object state = Activator.CreateInstance(_gamepadStateType)!;
            uint mask = BuildGamepadButtonsBitmask(out float leftTrigger, out float rightTrigger);

            _gpButtonsField?.SetValue(state, mask);
            _gpLeftStickField?.SetValue(state, new Vector2(StateTracker.LeftStickX, StateTracker.LeftStickY));
            _gpRightStickField?.SetValue(state, new Vector2(StateTracker.RightStickX, StateTracker.RightStickY));
            _gpLeftTriggerField?.SetValue(state, leftTrigger);
            _gpRightTriggerField?.SetValue(state, rightTrigger);

            _queueGamepadStateMethod.Invoke(null, new object[] { _virtualGamepadDevice, state, -1.0 });
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static uint BuildGamepadButtonsBitmask(out float leftTrigger, out float rightTrigger)
    {
        leftTrigger = StateTracker.IsGamepadButtonHeld("LeftTrigger") || StateTracker.IsGamepadButtonHeld("LT") ? 1f : 0f;
        rightTrigger = StateTracker.IsGamepadButtonHeld("RightTrigger") || StateTracker.IsGamepadButtonHeld("RT") ? 1f : 0f;

        uint mask = 0;
        if (_gamepadButtonBitLookup == null)
        {
            return mask;
        }

        foreach (var kvp in _gamepadButtonBitLookup)
        {
            if (StateTracker.IsGamepadButtonHeld(kvp.Key))
            {
                mask |= 1u << kvp.Value;
            }
        }

        return mask;
    }

    private static bool QueueKeyboardStateOnDevice(object keyboardDevice)
    {
        if (_keyboardStateType == null || _queueKeyboardStateMethod == null || _keyEnumType == null || _inputSystemKeyLookup == null)
        {
            return false;
        }

        try
        {
            var matchedKeys = new List<object>();
            foreach (string heldKey in ActiveInputSystemKeys)
            {
                if (_inputSystemKeyLookup.TryGetValue(heldKey, out object? enumVal) && enumVal != null)
                {
                    matchedKeys.Add(enumVal);
                }
            }

            object? kbState = null;
            if (_keyboardStateArrayCtor != null)
            {
                Array typedArray = Array.CreateInstance(_keyEnumType, matchedKeys.Count);
                for (int i = 0; i < matchedKeys.Count; i++)
                {
                    typedArray.SetValue(matchedKeys[i], i);
                }

                kbState = _keyboardStateArrayCtor.Invoke(new object[] { typedArray });
            }
            else
            {
                kbState = Activator.CreateInstance(_keyboardStateType);
                if (kbState != null && _keyboardStateSetMethod != null)
                {
                    foreach (object keyEnum in matchedKeys)
                    {
                        _keyboardStateSetMethod.Invoke(kbState, new object[] { keyEnum, true });
                    }
                }
            }

            if (kbState == null)
            {
                return false;
            }

            _queueKeyboardStateMethod.Invoke(null, new object[] { keyboardDevice, kbState, -1.0 });
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static object? EnsureVirtualDevicesReady(bool disablePhysicalDevices)
    {
        EnsureReflectionInitialized();
        if (_inputSystemType == null || _inputDeviceType == null)
        {
            return null;
        }

        try
        {
            TryEnableInputSystemRunInBackground();

            if (_devicesProperty?.GetValue(null, null) is IEnumerable scanEnum)
            {
                foreach (object? dev in scanEnum)
                {
                    if (dev == null) continue;
                    string devName = (_deviceNameProperty?.GetValue(dev, null) as string) ?? string.Empty;
                    if (_mouseType != null && _mouseType.IsInstanceOfType(dev) && string.Equals(devName, VirtualMouseName, StringComparison.OrdinalIgnoreCase))
                    {
                        _virtualMouseDevice = dev;
                    }
                    else if (_keyboardType != null && _keyboardType.IsInstanceOfType(dev) && string.Equals(devName, VirtualKeyboardName, StringComparison.OrdinalIgnoreCase))
                    {
                        _virtualKeyboardDevice = dev;
                    }
                    else if (_gamepadType != null && _gamepadType.IsInstanceOfType(dev) && string.Equals(devName, VirtualGamepadName, StringComparison.OrdinalIgnoreCase))
                    {
                        _virtualGamepadDevice = dev;
                    }
                }
            }

            if (_virtualMouseDevice == null && _addDeviceMethod != null && _mouseType != null)
            {
                _virtualMouseDevice = _addDeviceMethod.Invoke(null, new object?[] { "Mouse", VirtualMouseName, null });
            }

            if (_virtualKeyboardDevice == null && _addDeviceMethod != null && _keyboardType != null)
            {
                _virtualKeyboardDevice = _addDeviceMethod.Invoke(null, new object?[] { "Keyboard", VirtualKeyboardName, null });
            }

            if (_virtualGamepadDevice == null && _addDeviceMethod != null && _gamepadType != null)
            {
                _virtualGamepadDevice = _addDeviceMethod.Invoke(null, new object?[] { "Gamepad", VirtualGamepadName, null });
            }

            if (disablePhysicalDevices && _devicesProperty?.GetValue(null, null) is IEnumerable enumerable)
            {
                foreach (object? dev in enumerable)
                {
                    if (dev == null) continue;
                    string devName = (_deviceNameProperty?.GetValue(dev, null) as string) ?? string.Empty;
                    bool isCandiedDevice =
                        string.Equals(devName, VirtualMouseName, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(devName, VirtualKeyboardName, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(devName, VirtualGamepadName, StringComparison.OrdinalIgnoreCase);

                    bool isKnownPhysicalInputDevice =
                        (_mouseType?.IsInstanceOfType(dev) == true) ||
                        (_keyboardType?.IsInstanceOfType(dev) == true) ||
                        (_gamepadType?.IsInstanceOfType(dev) == true);

                    if (!isCandiedDevice && isKnownPhysicalInputDevice)
                    {
                        UnpairDeviceFromAllUsers(dev);
                        bool isEnabled = _deviceEnabledProperty != null && (bool)(_deviceEnabledProperty.GetValue(dev, null) ?? false);
                        if (isEnabled && _disableDeviceMethod != null)
                        {
                            _disableDeviceMethod.Invoke(null, new object[] { dev, false });
                        }
                    }
                }
            }

            EnableAndPairVirtualDevice(_virtualMouseDevice);
            EnableAndPairVirtualDevice(_virtualKeyboardDevice);
            EnableAndPairVirtualDevice(_virtualGamepadDevice);

            return _virtualMouseDevice;
        }
        catch
        {
            return _mouseCurrentProperty?.GetValue(null, null);
        }
    }

    private static void MakeAllVirtualDevicesCurrent()
    {
        if (_makeCurrentMethod == null) return;
        foreach (object? dev in new[] { _virtualMouseDevice, _virtualKeyboardDevice, _virtualGamepadDevice })
        {
            if (dev == null) continue;
            try { _makeCurrentMethod.Invoke(dev, null); } catch { }
        }
    }

    private static void UnpairAndDisableVirtualDevice(object? device)
    {
        if (device == null) return;
        UnpairDeviceFromAllUsers(device);
        try
        {
            bool isEnabled = _deviceEnabledProperty != null && (bool)(_deviceEnabledProperty.GetValue(device, null) ?? false);
            if (isEnabled && _disableDeviceMethod != null)
            {
                _disableDeviceMethod.Invoke(null, new object[] { device, false });
            }
        }
        catch
        {
        }
    }

    private static void EnableAndPairVirtualDevice(object? device)
    {
        if (device == null) return;
        bool isEnabled = _deviceEnabledProperty == null || (bool)(_deviceEnabledProperty.GetValue(device, null) ?? true);
        if (!isEnabled && _enableDeviceMethod != null)
        {
            _enableDeviceMethod.Invoke(null, new object[] { device });
        }

        PairDeviceWithAllUsers(device);
    }

    private static void ReEnableAllPhysicalDevices()
    {
        if (_devicesProperty?.GetValue(null, null) is not IEnumerable enumerable)
        {
            return;
        }

        foreach (object? dev in enumerable)
        {
            if (dev == null) continue;
            string devName = (_deviceNameProperty?.GetValue(dev, null) as string) ?? string.Empty;
            bool isCandiedDevice =
                string.Equals(devName, VirtualMouseName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(devName, VirtualKeyboardName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(devName, VirtualGamepadName, StringComparison.OrdinalIgnoreCase);

            if (!isCandiedDevice)
            {
                bool isEnabled = _deviceEnabledProperty != null && (bool)(_deviceEnabledProperty.GetValue(dev, null) ?? false);
                if (!isEnabled && _enableDeviceMethod != null)
                {
                    _enableDeviceMethod.Invoke(null, new object[] { dev });
                }

                PairDeviceWithAllUsers(dev);
            }
        }
    }

    public static void RestorePhysicalDevicesCurrentIfAvailable()
    {
        if (_makeCurrentMethod == null || _devicesProperty?.GetValue(null, null) is not IEnumerable enumerable)
        {
            return;
        }

        var physicalDevices = new List<object>();
        foreach (object? dev in enumerable)
        {
            if (dev != null)
            {
                physicalDevices.Add(dev);
            }
        }

        RestoreFirstPhysicalOfType(_mouseType, physicalDevices);
        RestoreFirstPhysicalOfType(_keyboardType, physicalDevices);
        RestoreFirstPhysicalOfType(_gamepadType, physicalDevices);
    }

    private static void RestoreFirstPhysicalOfType(Type? deviceType, List<object> devices)
    {
        if (deviceType == null || _makeCurrentMethod == null)
        {
            return;
        }

        foreach (object dev in devices)
        {
            string devName = (_deviceNameProperty?.GetValue(dev, null) as string) ?? string.Empty;
            if (deviceType.IsInstanceOfType(dev) &&
                !string.Equals(devName, VirtualMouseName, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(devName, VirtualKeyboardName, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(devName, VirtualGamepadName, StringComparison.OrdinalIgnoreCase))
            {
                bool isEnabled = _deviceEnabledProperty == null || (bool)(_deviceEnabledProperty.GetValue(dev, null) ?? true);
                if (isEnabled)
                {
                    try { _makeCurrentMethod.Invoke(dev, null); } catch { }
                    break;
                }
            }
        }
    }

    private static void TryEnableInputSystemRunInBackground()
    {
        try
        {
            Application.runInBackground = true;
            if (_runInBackgroundProperty != null && _runInBackgroundProperty.CanWrite)
            {
                _runInBackgroundProperty.SetValue(null, true, null);
            }

            HostedWindowGuard.EnsureBackgroundBehaviorIgnoreFocus();
        }
        catch
        {
        }
    }

    private static void QueueMouseStateOnDevice(object mouseDevice, Vector2 screenPos, ushort buttonsMask, ushort clickCount)
    {
        if (_mouseStateType == null || _queueMouseStateMethod == null) return;

        object state = Activator.CreateInstance(_mouseStateType)!;
        _mousePosField?.SetValue(state, screenPos);
        _mouseDeltaField?.SetValue(state, Vector2.zero);
        _mouseBtnField?.SetValue(state, buttonsMask);
        _mouseClickCountField?.SetValue(state, clickCount);

        _queueMouseStateMethod.Invoke(null, new object[] { mouseDevice, state, -1.0 });
    }

    private static void PairDeviceWithAllUsers(object device)
    {
        if (_inputUserType == null || _allUsersProperty == null || _performPairingMethod == null || _pairingOptionsType == null) return;
        try
        {
            if (_allUsersProperty.GetValue(null, null) is IEnumerable usersEnum)
            {
                object noneOption = Enum.ToObject(_pairingOptionsType, 0);
                foreach (object? user in usersEnum)
                {
                    if (user == null) continue;
                    bool alreadyPaired = false;
                    if (_userPairedDevicesProperty?.GetValue(user, null) is IEnumerable pairedEnum)
                    {
                        foreach (object? p in pairedEnum)
                        {
                            if (ReferenceEquals(p, device))
                            {
                                alreadyPaired = true;
                                break;
                            }
                        }
                    }

                    if (!alreadyPaired)
                    {
                        _performPairingMethod.Invoke(null, new[] { device, user, noneOption });
                    }
                }
            }
        }
        catch
        {
        }
    }

    private static void UnpairDeviceFromAllUsers(object device)
    {
        if (_inputUserType == null || _allUsersProperty == null || _unpairDeviceMethod == null) return;
        try
        {
            if (_allUsersProperty.GetValue(null, null) is IEnumerable usersEnum)
            {
                foreach (object? user in usersEnum)
                {
                    if (user == null) continue;
                    bool isPaired = false;
                    if (_userPairedDevicesProperty?.GetValue(user, null) is IEnumerable pairedEnum)
                    {
                        foreach (object? p in pairedEnum)
                        {
                            if (ReferenceEquals(p, device))
                            {
                                isPaired = true;
                                break;
                            }
                        }
                    }

                    if (isPaired)
                    {
                        _unpairDeviceMethod.Invoke(user, new[] { device });
                    }
                }
            }
        }
        catch
        {
        }
    }

    private static void EnsureReflectionInitialized()
    {
        if (_reflectionInitialized) return;
        _reflectionInitialized = true;

        _inputSystemType = CapabilitiesDetector.FindType("UnityEngine.InputSystem.InputSystem");
        _inputDeviceType = CapabilitiesDetector.FindType("UnityEngine.InputSystem.InputDevice");
        _mouseType = CapabilitiesDetector.FindType("UnityEngine.InputSystem.Mouse");
        _keyboardType = CapabilitiesDetector.FindType("UnityEngine.InputSystem.Keyboard");
        _gamepadType = CapabilitiesDetector.FindType("UnityEngine.InputSystem.Gamepad");
        _mouseStateType = CapabilitiesDetector.FindType("UnityEngine.InputSystem.LowLevel.MouseState");
        _keyboardStateType = CapabilitiesDetector.FindType("UnityEngine.InputSystem.LowLevel.KeyboardState");
        _gamepadStateType = CapabilitiesDetector.FindType("UnityEngine.InputSystem.LowLevel.GamepadState");
        _keyEnumType = CapabilitiesDetector.FindType("UnityEngine.InputSystem.Key");
        _gamepadButtonEnumType = CapabilitiesDetector.FindType("UnityEngine.InputSystem.LowLevel.GamepadButton");
        _inputUserType = CapabilitiesDetector.FindType("UnityEngine.InputSystem.Users.InputUser");
        _pairingOptionsType = CapabilitiesDetector.FindType("UnityEngine.InputSystem.Users.InputUserPairingOptions");

        if (_inputSystemType != null)
        {
            _addDeviceMethod = _inputSystemType.GetMethod("AddDevice", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string), typeof(string), typeof(string) }, null);
            _devicesProperty = _inputSystemType.GetProperty("devices", BindingFlags.Public | BindingFlags.Static);
            _runInBackgroundProperty = _inputSystemType.GetProperty("runInBackground", BindingFlags.Public | BindingFlags.Static);

            if (_inputDeviceType != null)
            {
                _disableDeviceMethod = _inputSystemType.GetMethod("DisableDevice", BindingFlags.Public | BindingFlags.Static, null, new[] { _inputDeviceType, typeof(bool) }, null);
                _enableDeviceMethod = _inputSystemType.GetMethod("EnableDevice", BindingFlags.Public | BindingFlags.Static, null, new[] { _inputDeviceType }, null);
            }

            foreach (var m in _inputSystemType.GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                if (m.Name == "QueueStateEvent" && m.IsGenericMethod && m.GetParameters().Length == 3)
                {
                    if (_mouseStateType != null) _queueMouseStateMethod = m.MakeGenericMethod(new[] { _mouseStateType });
                    if (_keyboardStateType != null) _queueKeyboardStateMethod = m.MakeGenericMethod(new[] { _keyboardStateType });
                    if (_gamepadStateType != null) _queueGamepadStateMethod = m.MakeGenericMethod(new[] { _gamepadStateType });
                    break;
                }
            }
        }

        if (_keyboardStateType != null && _keyEnumType != null)
        {
            _keyboardStateArrayCtor = _keyboardStateType.GetConstructor(new[] { _keyEnumType.MakeArrayType() });
            _keyboardStateSetMethod = _keyboardStateType.GetMethod("Set", BindingFlags.Public | BindingFlags.Instance, null, new[] { _keyEnumType, typeof(bool) }, null);
            _inputSystemKeyLookup = BuildInputSystemKeyLookup(_keyEnumType);
        }

        if (_gamepadStateType != null)
        {
            _gpButtonsField = _gamepadStateType.GetField("buttons", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            _gpLeftStickField = _gamepadStateType.GetField("leftStick", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            _gpRightStickField = _gamepadStateType.GetField("rightStick", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            _gpLeftTriggerField = _gamepadStateType.GetField("leftTrigger", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            _gpRightTriggerField = _gamepadStateType.GetField("rightTrigger", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        }

        if (_gamepadButtonEnumType != null)
        {
            _gamepadButtonBitLookup = BuildGamepadButtonBitLookup(_gamepadButtonEnumType);
        }

        if (_inputUserType != null && _inputDeviceType != null)
        {
            _allUsersProperty = _inputUserType.GetProperty("all", BindingFlags.Public | BindingFlags.Static);
            _userPairedDevicesProperty = _inputUserType.GetProperty("pairedDevices", BindingFlags.Public | BindingFlags.Instance);
            _unpairDeviceMethod = _inputUserType.GetMethod("UnpairDevice", BindingFlags.Public | BindingFlags.Instance, null, new[] { _inputDeviceType }, null);

            if (_pairingOptionsType != null)
            {
                _performPairingMethod = _inputUserType.GetMethod("PerformPairingWithDevice", BindingFlags.Public | BindingFlags.Static, null, new[] { _inputDeviceType, _inputUserType, _pairingOptionsType }, null);
            }
        }

        if (_inputDeviceType != null)
        {
            _deviceNameProperty = _inputDeviceType.GetProperty("name", BindingFlags.Public | BindingFlags.Instance);
            _deviceEnabledProperty = _inputDeviceType.GetProperty("enabled", BindingFlags.Public | BindingFlags.Instance);
            _makeCurrentMethod = _inputDeviceType.GetMethod("MakeCurrent", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
        }

        if (_mouseType != null) _mouseCurrentProperty = _mouseType.GetProperty("current", BindingFlags.Public | BindingFlags.Static);
        if (_keyboardType != null) _keyboardCurrentProperty = _keyboardType.GetProperty("current", BindingFlags.Public | BindingFlags.Static);
        if (_gamepadType != null) _gamepadCurrentProperty = _gamepadType.GetProperty("current", BindingFlags.Public | BindingFlags.Static);

        if (_mouseStateType != null)
        {
            _mousePosField = _mouseStateType.GetField("position", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            _mouseDeltaField = _mouseStateType.GetField("delta", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            _mouseBtnField = _mouseStateType.GetField("buttons", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            _mouseClickCountField = _mouseStateType.GetField("clickCount", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        }
    }

    private static Dictionary<string, object> BuildInputSystemKeyLookup(Type keyEnumType)
    {
        var map = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in Enum.GetNames(keyEnumType))
        {
            object val = Enum.Parse(keyEnumType, name, true);
            map[name] = val;
        }

        void Alias(string alias, string target)
        {
            if (map.TryGetValue(target, out object? v))
            {
                map[alias] = v;
            }
        }

        Alias("return", "Enter");
        Alias("esc", "Escape");
        Alias("up", "UpArrow");
        Alias("down", "DownArrow");
        Alias("left", "LeftArrow");
        Alias("right", "RightArrow");
        Alias("shift", "LeftShift");
        Alias("ctrl", "LeftCtrl");
        Alias("control", "LeftCtrl");
        Alias("alt", "LeftAlt");
        Alias("del", "Delete");
        Alias("ins", "Insert");
        Alias("pgup", "PageUp");
        Alias("pgdn", "PageDown");

        for (int d = 0; d <= 9; d++)
        {
            string digitStr = d.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Alias(digitStr, "Digit" + digitStr);
            Alias("Alpha" + digitStr, "Digit" + digitStr);
        }

        return map;
    }

    private static Dictionary<string, int> BuildGamepadButtonBitLookup(Type gpBtnEnumType)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in Enum.GetNames(gpBtnEnumType))
        {
            int bit = Convert.ToInt32(Enum.Parse(gpBtnEnumType, name, true), System.Globalization.CultureInfo.InvariantCulture);
            map[name] = bit;
        }

        void Alias(string alias, string target)
        {
            if (map.TryGetValue(target, out int bit))
            {
                map[alias] = bit;
            }
        }

        Alias("A", "South");
        Alias("Cross", "South");
        Alias("B", "East");
        Alias("Circle", "East");
        Alias("X", "West");
        Alias("Square", "West");
        Alias("Y", "North");
        Alias("Triangle", "North");
        Alias("LB", "LeftShoulder");
        Alias("L1", "LeftShoulder");
        Alias("RB", "RightShoulder");
        Alias("R1", "RightShoulder");
        Alias("LT", "LeftTrigger");
        Alias("L2", "LeftTrigger");
        Alias("RT", "RightTrigger");
        Alias("R2", "RightTrigger");
        Alias("Back", "Select");
        Alias("View", "Select");
        Alias("Menu", "Start");
        Alias("Options", "Start");
        Alias("LeftStickPress", "LeftStick");
        Alias("L3", "LeftStick");
        Alias("RightStickPress", "RightStick");
        Alias("R3", "RightStick");
        return map;
    }

    private static string NormalizeKeyIdentifier(string raw)
    {
        string trimmed = raw.Trim();
        switch (trimmed.ToLowerInvariant())
        {
            case "enter": return "return";
            case "esc": return "escape";
            case "uparrow": return "up";
            case "downarrow": return "down";
            case "leftarrow": return "left";
            case "rightarrow": return "right";
            case "shift":
            case "leftshift": return "left shift";
            case "rightshift": return "right shift";
            case "ctrl":
            case "control":
            case "leftctrl": return "left ctrl";
            case "rightctrl": return "right ctrl";
            case "alt":
            case "leftalt": return "left alt";
            case "rightalt": return "right alt";
            default: return trimmed.ToLowerInvariant();
        }
    }

    private static string KeyCodeToNormalizedName(KeyCode code)
    {
        if (code >= KeyCode.A && code <= KeyCode.Z)
        {
            return ((char)('a' + (code - KeyCode.A))).ToString();
        }

        if (code >= KeyCode.Alpha0 && code <= KeyCode.Alpha9)
        {
            return ((char)('0' + (code - KeyCode.Alpha0))).ToString();
        }

        if (code >= KeyCode.F1 && code <= KeyCode.F12)
        {
            return "f" + (1 + (code - KeyCode.F1)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return code switch
        {
            KeyCode.Return or KeyCode.KeypadEnter => "return",
            KeyCode.Escape => "escape",
            KeyCode.Space => "space",
            KeyCode.Tab => "tab",
            KeyCode.Backspace => "backspace",
            KeyCode.Delete => "delete",
            KeyCode.UpArrow => "up",
            KeyCode.DownArrow => "down",
            KeyCode.LeftArrow => "left",
            KeyCode.RightArrow => "right",
            KeyCode.LeftShift => "left shift",
            KeyCode.RightShift => "right shift",
            KeyCode.LeftControl => "left ctrl",
            KeyCode.RightControl => "right ctrl",
            KeyCode.LeftAlt => "left alt",
            KeyCode.RightAlt => "right alt",
            _ => code.ToString().ToLowerInvariant()
        };
    }

    private static void PatchStaticGetter(Harmony harmony, Type targetType, string propName, string postfixMethodName)
    {
        MethodInfo? getter = targetType.GetProperty(propName, BindingFlags.Public | BindingFlags.Static)?.GetGetMethod();
        if (getter != null)
        {
            harmony.Patch(
                getter,
                postfix: new HarmonyMethod(typeof(VirtualInputDeviceManager).GetMethod(postfixMethodName, BindingFlags.NonPublic | BindingFlags.Static)!));
        }
    }

    private static void PatchStaticMethod(Harmony harmony, Type targetType, string methodName, Type[] paramTypes, string postfixMethodName)
    {
        MethodInfo? method = targetType.GetMethod(methodName, BindingFlags.Public | BindingFlags.Static, null, paramTypes, null);
        if (method != null)
        {
            harmony.Patch(
                method,
                postfix: new HarmonyMethod(typeof(VirtualInputDeviceManager).GetMethod(postfixMethodName, BindingFlags.NonPublic | BindingFlags.Static)!));
        }
    }

    private static int SafeGetFrameCount()
    {
        try { return Time.frameCount; } catch { return 0; }
    }

    private static void ApplicationIsFocusedPostfix(ref bool __result)
    {
        if (_sensorActive || StateTracker.IsIsolated)
        {
            __result = true;
        }
    }

    private static void InputMousePositionPostfix(ref Vector3 __result)
    {
        if (StateTracker.IsIsolated) __result = new Vector3(StateTracker.ScreenX, StateTracker.ScreenY, 0f);
    }

    private static void InputMousePresentPostfix(ref bool __result)
    {
        if (StateTracker.IsIsolated) __result = true;
    }

    private static void InputGetMouseButtonPostfix(int button, ref bool __result)
    {
        if (StateTracker.IsIsolated && button >= 0 && button <= 2) __result = StateTracker.IsButtonHeld(button);
    }

    private static void InputGetMouseButtonDownPostfix(int button, ref bool __result)
    {
        if (StateTracker.IsIsolated && button >= 0 && button <= 2) __result = StateTracker.IsButtonDownOnFrame(button, SafeGetFrameCount());
    }

    private static void InputGetMouseButtonUpPostfix(int button, ref bool __result)
    {
        if (StateTracker.IsIsolated && button >= 0 && button <= 2) __result = StateTracker.IsButtonUpOnFrame(button, SafeGetFrameCount());
    }

    private static void InputGetKeyStringPostfix(string name, ref bool __result)
    {
        if (!string.IsNullOrEmpty(name) && StateTracker.IsKeyHeld(NormalizeKeyIdentifier(name))) __result = true;
    }

    private static void InputGetKeyDownStringPostfix(string name, ref bool __result)
    {
        if (!string.IsNullOrEmpty(name) && StateTracker.IsKeyDownOnFrame(NormalizeKeyIdentifier(name), SafeGetFrameCount())) __result = true;
    }

    private static void InputGetKeyUpStringPostfix(string name, ref bool __result)
    {
        if (!string.IsNullOrEmpty(name) && StateTracker.IsKeyUpOnFrame(NormalizeKeyIdentifier(name), SafeGetFrameCount())) __result = true;
    }

    private static void InputGetKeyCodePostfix(KeyCode key, ref bool __result)
    {
        if (StateTracker.IsKeyHeld(KeyCodeToNormalizedName(key))) __result = true;
    }

    private static void InputGetKeyCodeDownPostfix(KeyCode key, ref bool __result)
    {
        if (StateTracker.IsKeyDownOnFrame(KeyCodeToNormalizedName(key), SafeGetFrameCount())) __result = true;
    }

    private static void InputGetKeyCodeUpPostfix(KeyCode key, ref bool __result)
    {
        if (StateTracker.IsKeyUpOnFrame(KeyCodeToNormalizedName(key), SafeGetFrameCount())) __result = true;
    }
}
