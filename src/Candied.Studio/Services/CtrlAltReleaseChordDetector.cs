namespace Candied.Studio.Services;

/// <summary>
/// Detects a standalone Left Ctrl + Left Alt release chord (used to unlock trapped 3D game cursors back to Studio UI)
/// without colliding with Right Alt (<c>AltGr</c>) or normal modifier+key combinations.
/// </summary>
internal sealed class CtrlAltReleaseChordDetector
{
    private bool _armed;
    private bool _cancelled;

    public bool Update(bool leftCtrlDown, bool leftAltDown, bool rightAltDown, bool anyOtherKeyDown)
    {
        if (rightAltDown || anyOtherKeyDown)
        {
            if (_armed || leftCtrlDown || leftAltDown)
            {
                _cancelled = true;
            }

            return false;
        }

        if (leftCtrlDown && leftAltDown)
        {
            if (!_cancelled)
            {
                _armed = true;
            }

            return false;
        }

        if (!leftCtrlDown && !leftAltDown)
        {
            bool triggered = _armed && !_cancelled;
            _armed = false;
            _cancelled = false;
            return triggered;
        }

        // Trigger promptly when either Left Ctrl or Left Alt lifts from a clean Left Ctrl + Left Alt hold.
        if (_armed && !_cancelled)
        {
            _armed = false;
            _cancelled = true;
            return true;
        }

        return false;
    }

    public void Reset()
    {
        _armed = false;
        _cancelled = false;
    }
}
