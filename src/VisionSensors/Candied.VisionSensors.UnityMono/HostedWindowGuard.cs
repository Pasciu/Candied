using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace Candied.VisionSensors.UnityMono;

internal static class HostedWindowGuard
{
    private const string HarmonyId = "com.candied.visionsensor.hostedwindowguard";

    private static Harmony? _harmony;
    private static bool _active;
    private static PropertyInfo? _settingsProperty;
    private static PropertyInfo? _backgroundBehaviorProperty;
    private static object? _ignoreFocusValue;

    internal static void EnsureBackgroundBehaviorIgnoreFocus()
    {
        if (!_active)
        {
            return;
        }

        try
        {
            if (_settingsProperty == null || _backgroundBehaviorProperty == null || _ignoreFocusValue == null)
            {
                Type? inputSystemType = CapabilitiesDetector.FindType("UnityEngine.InputSystem.InputSystem");
                Type? inputSettingsType = CapabilitiesDetector.FindType("UnityEngine.InputSystem.InputSettings");
                Type? bgEnumType = CapabilitiesDetector.FindType("UnityEngine.InputSystem.InputSettings+BackgroundBehavior");
                if (inputSystemType == null || inputSettingsType == null || bgEnumType == null)
                {
                    return;
                }

                _settingsProperty = inputSystemType.GetProperty("settings", BindingFlags.Public | BindingFlags.Static);
                _backgroundBehaviorProperty = inputSettingsType.GetProperty("backgroundBehavior", BindingFlags.Public | BindingFlags.Instance);
                _ignoreFocusValue = Enum.Parse(bgEnumType, "IgnoreFocus", true);
            }

            object? settingsObj = _settingsProperty?.GetValue(null, null);
            if (settingsObj != null && _backgroundBehaviorProperty != null && _backgroundBehaviorProperty.CanWrite && _ignoreFocusValue != null)
            {
                object? current = _backgroundBehaviorProperty.GetValue(settingsObj, null);
                if (current == null || !string.Equals(current.ToString(), "IgnoreFocus", StringComparison.OrdinalIgnoreCase))
                {
                    _backgroundBehaviorProperty.SetValue(settingsObj, _ignoreFocusValue, null);
                }
            }
        }
        catch
        {
        }
    }

    internal static void Initialize()
    {
        _active = true;
        EnsureBackgroundBehaviorIgnoreFocus();
        if (_harmony != null)
        {
            return;
        }

        try
        {
            Type? screenType = CapabilitiesDetector.FindType("UnityEngine.Screen");
            Type? inputSettingsType = CapabilitiesDetector.FindType("UnityEngine.InputSystem.InputSettings");
            if (screenType == null && inputSettingsType == null)
            {
                return;
            }

            var harmony = new Harmony(HarmonyId);

            if (screenType != null)
            {
                MethodInfo? setResolutionPrefix = typeof(HostedWindowGuard).GetMethod(
                    nameof(SetResolutionPrefix),
                    BindingFlags.NonPublic | BindingFlags.Static);

                if (setResolutionPrefix != null)
                {
                    MethodInfo[] methods = screenType.GetMethods(BindingFlags.Public | BindingFlags.Static);
                    foreach (MethodInfo method in methods)
                    {
                        if (string.Equals(method.Name, "SetResolution", StringComparison.Ordinal))
                        {
                            harmony.Patch(method, prefix: new HarmonyMethod(setResolutionPrefix));
                        }
                    }
                }

                PropertyInfo? fullScreenProp = screenType.GetProperty("fullScreen", BindingFlags.Public | BindingFlags.Static);
                MethodInfo? fullScreenSetter = fullScreenProp?.GetSetMethod();
                MethodInfo? setFullScreenPrefix = typeof(HostedWindowGuard).GetMethod(
                    nameof(SetFullScreenPrefix),
                    BindingFlags.NonPublic | BindingFlags.Static);

                if (fullScreenSetter != null && setFullScreenPrefix != null)
                {
                    harmony.Patch(fullScreenSetter, prefix: new HarmonyMethod(setFullScreenPrefix));
                }

                PropertyInfo? fullScreenModeProp = screenType.GetProperty("fullScreenMode", BindingFlags.Public | BindingFlags.Static);
                MethodInfo? fullScreenModeSetter = fullScreenModeProp?.GetSetMethod();
                MethodInfo? setFullScreenModePrefix = typeof(HostedWindowGuard).GetMethod(
                    nameof(SetFullScreenModePrefix),
                    BindingFlags.NonPublic | BindingFlags.Static);

                if (fullScreenModeSetter != null && setFullScreenModePrefix != null)
                {
                    harmony.Patch(fullScreenModeSetter, prefix: new HarmonyMethod(setFullScreenModePrefix));
                }
            }

            if (inputSettingsType != null)
            {
                PropertyInfo? bgProp = inputSettingsType.GetProperty("backgroundBehavior", BindingFlags.Public | BindingFlags.Instance);
                MethodInfo? bgSetter = bgProp?.GetSetMethod();
                MethodInfo? bgPrefix = typeof(HostedWindowGuard).GetMethod(
                    nameof(SetBackgroundBehaviorPrefix),
                    BindingFlags.NonPublic | BindingFlags.Static);

                if (bgSetter != null && bgPrefix != null)
                {
                    harmony.Patch(bgSetter, prefix: new HarmonyMethod(bgPrefix));
                }
            }

            _harmony = harmony;
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[Candied.VisionSensor] HostedWindowGuard Harmony setup warning: " + ex.Message);
        }
    }

    internal static void Shutdown()
    {
        _active = false;
        if (_harmony == null)
        {
            return;
        }

        try
        {
            _harmony.UnpatchSelf();
        }
        catch
        {
        }

        _harmony = null;
    }

    private static bool SetResolutionPrefix(object[]? __args)
    {
        if (!_active || __args == null || __args.Length < 3)
        {
            return true;
        }

        object? modeArg = __args[2];
        if (modeArg is bool fs)
        {
            return !fs;
        }

        if (modeArg != null && modeArg.GetType().IsEnum)
        {
            return string.Equals(modeArg.ToString(), "Windowed", StringComparison.OrdinalIgnoreCase);
        }

        return true;
    }

    private static bool SetFullScreenPrefix(object[]? __args)
    {
        if (!_active || __args == null || __args.Length < 1)
        {
            return true;
        }

        return !(__args[0] is bool fs && fs);
    }

    private static bool SetFullScreenModePrefix(object[]? __args)
    {
        if (!_active || __args == null || __args.Length < 1 || __args[0] == null)
        {
            return true;
        }

        return string.Equals(__args[0].ToString(), "Windowed", StringComparison.OrdinalIgnoreCase);
    }

    private static bool SetBackgroundBehaviorPrefix(object[]? __args)
    {
        if (!_active || __args == null || __args.Length < 1 || __args[0] == null)
        {
            return true;
        }

        return string.Equals(__args[0].ToString(), "IgnoreFocus", StringComparison.OrdinalIgnoreCase);
    }
}
