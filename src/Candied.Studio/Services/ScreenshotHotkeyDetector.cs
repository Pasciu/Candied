namespace Candied.Studio.Services;

/// <summary>
/// Detects a rising-edge global F12 press with debounce cooldown so holding the key
/// captures a single automatic screenshot without stealing game input focus or altering Ctrl+Alt.
/// </summary>
internal sealed class ScreenshotHotkeyDetector
{
    private readonly long _cooldownMs;
    private bool _wasPressed;
    private long _lastTriggerTickMs = long.MinValue;

    public ScreenshotHotkeyDetector(long cooldownMs = 400)
    {
        _cooldownMs = cooldownMs < 0 ? 0 : cooldownMs;
    }

    public bool Update(bool isKeyDown, long nowTickMs)
    {
        if (!isKeyDown)
        {
            _wasPressed = false;
            return false;
        }

        if (_wasPressed)
        {
            return false;
        }

        _wasPressed = true;
        if (_lastTriggerTickMs != long.MinValue && (nowTickMs - _lastTriggerTickMs) < _cooldownMs)
        {
            return false;
        }

        _lastTriggerTickMs = nowTickMs;
        return true;
    }

    public void Reset()
    {
        _wasPressed = false;
    }
}
