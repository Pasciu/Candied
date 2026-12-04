using Candied.Vision.Models;

namespace Candied.Studio.Services;

/// <summary>
/// Pure state-transition and shared-memory flag policy governing Human vs Agent input ownership.
/// </summary>
internal static class InputOwnershipPolicy
{
    public const int ShimFlagHumanActive = 0x1;
    public const int ShimFlagAgentMode = 0x2;

    public static InputOwnershipMode ResolveInitialMode(bool launchedByAgent) =>
        launchedByAgent ? InputOwnershipMode.Agent : InputOwnershipMode.Human;

    public static bool CanAgentDispatchInput(InputOwnershipMode mode, bool isHumanTaskActive) =>
        mode == InputOwnershipMode.Agent && !isHumanTaskActive;

    public static bool IsHumanStageInputActive(
        InputOwnershipMode mode,
        bool isStudioForeground,
        bool isStageFocused) =>
        mode == InputOwnershipMode.Human && isStudioForeground && isStageFocused;

    public static int ComputeShimInputFlags(
        InputOwnershipMode mode,
        bool isStudioForeground,
        bool isStageFocused)
    {
        if (mode == InputOwnershipMode.Agent)
        {
            return ShimFlagAgentMode;
        }

        if (isStudioForeground && isStageFocused)
        {
            return ShimFlagHumanActive;
        }

        return 0;
    }

    public static string BuildInputStatusBadge(
        bool isRunning,
        InputOwnershipMode mode,
        bool isStudioForeground,
        bool isStageFocused)
    {
        if (!isRunning)
        {
            return string.Empty;
        }

        if (mode == InputOwnershipMode.Agent)
        {
            return "Input → Agente (stage bloccato)";
        }

        if (isStudioForeground && isStageFocused)
        {
            return "Input → Gioco · Ctrl+Alt per liberare";
        }

        return "Input → Studio · clicca sul gioco per giocare";
    }
}
