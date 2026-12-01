using System;
using System.Collections.Generic;

namespace Candied.Studio.Services;

public interface IWindowLocator
{
    IntPtr FindChildWindow(IntPtr containerHwnd, string? windowClassHint = null, bool strictHintMatch = false);
    IntPtr FindWindowForProcessTree(int rootProcessId, string? windowClassHint = null, bool strictHintMatch = false);
    IReadOnlySet<int> GetProcessTreeIds(int rootProcessId);
}
