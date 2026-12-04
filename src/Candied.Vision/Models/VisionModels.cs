using System;
using System.Collections.Generic;

namespace Candied.Vision.Models;

public enum VisionTier
{
    None,
    BaseWindow,
    SensorBridge
}

public enum InputOwnershipMode
{
    Human,
    Agent
}

public sealed record VisionFrame(
    byte[] PngBytes,
    bool IsUniform,
    int Width,
    int Height,
    VisionTier SourceTier = VisionTier.SensorBridge
);

public sealed record VisionError(
    string Code,
    string Message,
    string Suggestion
);

public sealed record SceneGraphQuery(
    string? NameFilter = null,
    bool IncludeInactive = false,
    bool VisibleOnly = false,
    string? AttributeFilter = null,
    int MaxResults = 100
);

public sealed record RuntimeAssetsQuery(
    string? NameFilter = null,
    string? AssetType = null,
    int MaxResults = 50
);

public sealed record WindowLaunchSpec(
    string TargetName,
    string TargetPath,
    string? RunnerPath = null,
    string? ExtraArguments = null,
    string? WorkingDirectory = null,
    string? WindowClassHint = null,
    bool SupportsParentHwndFlag = false,
    string? LogFilePath = null,
    int TargetWidth = 1920,
    int TargetHeight = 1080
);

public sealed record StudioSessionInfo(
    int StudioPid,
    int StudioPort,
    string StudioToken,
    string? ActiveTargetName,
    int? TargetPid,
    int? SensorPort,
    string? SensorToken
);

public sealed record StudioWindowInfo(
    long Handle,
    bool IsVisible,
    string WindowState,
    string Visibility,
    int RectLeft,
    int RectTop,
    int RectRight,
    int RectBottom,
    int Width,
    int Height,
    bool IsWithinMonitor,
    bool IsResponding
);

public sealed record StudioStatusInfo(
    int StudioPid,
    bool IsRunning,
    string? ActiveTargetName,
    string? ActiveTargetPath,
    string? ActiveRunnerPath,
    int? TargetPid,
    int? SensorPort,
    string? EmbeddingMode,
    VisionTier ActiveVisionTier,
    bool IsSensorConnected,
    StudioWindowInfo? Window = null,
    int TargetWidth = 1920,
    int TargetHeight = 1080,
    int PanelWidth = 0,
    int PanelHeight = 0,
    InputOwnershipMode InputMode = InputOwnershipMode.Human
);

public sealed record RecentTargetEntry(
    string Name,
    string TargetPath,
    string? RunnerPath,
    string? ExtraArguments,
    DateTimeOffset LastUsedAtUtc
);

public enum HumanTaskOutcomeStatus
{
    Completed,
    ProblemReported,
    Cancelled,
    TimedOut,
    Waiting
}

public sealed record HumanTaskRequest(
    string Title,
    string Instructions,
    IReadOnlyList<string>? Checklist = null,
    int TimeoutSeconds = 90,
    bool AutoCaptureOnComplete = true,
    string? RequestId = null
);

public sealed record HumanTaskResult(
    HumanTaskOutcomeStatus Status,
    string? UserNotes,
    IReadOnlyList<byte[]> CapturedScreenshotsPng,
    VisionTier ActiveVisionTier,
    long ElapsedMs,
    string? RequestId = null
);

public enum ClipCaptureMode
{
    RecentHistory,
    LiveBurst
}

public sealed record ClipCaptureRequest(
    ClipCaptureMode Mode = ClipCaptureMode.RecentHistory,
    int DurationMs = 3000,
    int FrameCount = 6
);

public sealed record ClipFrameEntry(
    byte[] PngBytes,
    long OffsetMs,
    string Label
);

public sealed record ClipCaptureResult(
    byte[] ContactSheetPng,
    IReadOnlyList<ClipFrameEntry> Frames,
    int TileColumns,
    int Width,
    int Height,
    VisionTier SourceTier,
    long SpanMs
);

public enum VisualReviewOutcomeStatus
{
    Selected,
    Cancelled,
    TimedOut,
    Waiting
}

public sealed record VisualReviewChoice(
    string Id,
    string Label,
    bool IsPrimary = false,
    bool IsDestructive = false
);

public sealed record VisualReviewRequest(
    string Title,
    string Instructions,
    IReadOnlyList<string>? SummaryLines,
    byte[] PreviewImagePng,
    IReadOnlyList<VisualReviewChoice> Choices,
    int TimeoutSeconds = 90,
    string? ReviewId = null
);

public sealed record VisualReviewResult(
    VisualReviewOutcomeStatus Status,
    string? SelectedChoiceId,
    string? SelectedChoiceLabel,
    string? UserNotes,
    long ElapsedMs,
    string? ReviewId = null
);
