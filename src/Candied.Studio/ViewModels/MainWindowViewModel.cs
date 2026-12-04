using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Candied.Studio.Services;
using Candied.Vision.Analysis;
using Candied.Vision.Controls;
using Candied.Vision.Hosting;
using Candied.Vision.Models;
using Candied.Vision.Ports;
using Candied.Vision.Protocol;
using Microsoft.Win32;

namespace Candied.Studio.ViewModels;

public sealed class MainWindowViewModel : INotifyPropertyChanged, IDisposable
{
    private static readonly HashSet<string> RomExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".iso", ".chd", ".bin", ".cue", ".gba", ".gbc", ".gb", ".nds", ".3ds", ".sfc", ".smc", ".nes", ".z64", ".n64", ".cso", ".rvz", ".wbfs"
    };

    private readonly ITargetHostController _controller;
    private readonly IVisionSensorClient _sensorClient;
    private readonly IGameControlProfileStore? _controlStore;
    private readonly IRecentTargetsStore? _recentTargetsStore;
    private readonly FrameRingBuffer? _ringBuffer;

    private string _selectedTargetPath = string.Empty;
    private string _selectedRunnerPath = string.Empty;
    private string _targetName = "Nessuna applicazione";
    private string _statusText = "Pronto";
    private string _embeddingMode = "Inattivo";
    private bool _isRunning;
    private bool _isBusy;
    private bool _isSidebarVisible;
    private int _selectedSidebarTabIndex;

    private RecentTargetEntry? _selectedRecentTarget;
    private InternalResolutionOption _selectedInternalResolution = InternalResolutionOption.DefaultResolutions[0];
    private ViewportPresetOption _selectedViewportPreset = ViewportPresetOption.DefaultPresets[0];
    private string _viewportResolutionBadge = "1920 × 1080";
    private string _activeSceneBadge = string.Empty;

    private string _visionStatusText = "Inattivo";
    private string _visionCapabilitiesText = string.Empty;
    private bool _isSensorConnected;
    private InputOwnershipMode _inputMode = InputOwnershipMode.Human;
    private bool _isGameStageFocused;
    private bool _isStudioForeground = true;
    private List<string> _activeCapabilities = new();

    private bool _hasScreenshot;
    private ImageSource? _screenshotImage;
    private bool _isUniformImage;
    private string _lastCaptureCaption = "Nessun frame acquisito";
    private byte[]? _lastScreenshotBytes;
    private int _lastScreenshotPixelWidth = 1920;
    private int _lastScreenshotPixelHeight = 1080;
    private IReadOnlyList<VisionUiElementDto> _lastUiElements = Array.Empty<VisionUiElementDto>();

    private string _sceneFilterText = string.Empty;
    private string _sceneSummaryText = "Avvia un'applicazione con sensore per ispezionare la scena.";

    private GameControlProfile? _activeControlProfile;
    private string _controlsSummaryText = "Nessun profilo caricato";
    private string _newControlActionName = string.Empty;
    private ControlChannelOption _selectedNewControlChannel = ControlChannelOption.DefaultChannels[0];
    private string _newControlBindingValue = string.Empty;
    private DateTime _lastControlProfileWriteUtc = DateTime.MinValue;

    private readonly List<StudioLogEntry> _allStructuredLogs = new();
    private string _logSearchText = string.Empty;
    private bool _onlyWarningsAndErrors;

    private CancellationTokenSource? _visionMonitorCts;
    private CancellationTokenSource? _sensorResizeDebounceCts;
    private int _targetInternalWidth = TargetHostController.DefaultTargetWidth;
    private int _targetInternalHeight = TargetHostController.DefaultTargetHeight;
    private int _lastSyncedSensorWidth;
    private int _lastSyncedSensorHeight;

    private bool _isHumanTaskActive;
    private string? _activeHumanTaskId;
    private System.Diagnostics.Stopwatch? _humanTaskStopwatch;
    private string _humanTaskTitle = string.Empty;
    private string _humanTaskInstructions = string.Empty;
    private string _humanTaskChecklistText = string.Empty;
    private string _humanTaskNotes = string.Empty;
    private string _feedbackConfirmationText = string.Empty;
    private readonly List<byte[]> _humanTaskEvidence = new();
    private TaskCompletionSource<HumanTaskResult>? _humanTaskTcs;
    private bool _humanTaskAutoCaptureOnComplete = true;
    private readonly Dictionary<string, HumanTaskResult> _completedHumanTasks = new(StringComparer.Ordinal);
    private readonly List<string> _completedHumanTaskOrder = new();
    private readonly object _humanTaskLock = new();
    private bool _isQuickScreenshotInFlight;

    private bool _isVisualReviewActive;
    private string? _activeVisualReviewId;
    private System.Diagnostics.Stopwatch? _visualReviewStopwatch;
    private string _visualReviewTitle = string.Empty;
    private string _visualReviewInstructions = string.Empty;
    private string _visualReviewSummaryText = string.Empty;
    private ImageSource? _visualReviewPreviewImage;
    private string _visualReviewNotes = string.Empty;
    private TaskCompletionSource<VisualReviewResult>? _visualReviewTcs;
    private readonly Dictionary<string, VisualReviewResult> _completedVisualReviews = new(StringComparer.Ordinal);
    private readonly List<string> _completedVisualReviewOrder = new();
    private readonly object _visualReviewLock = new();

    public Func<IntPtr>? GetContainerHwndFunc { get; set; }
    public Func<(int width, int height)>? GetContainerPixelSizeFunc { get; set; }
    public event Action? ViewportPresetChanged;
    public event Action? SessionStateChanged;
    public event Action? RequestFocusFeedbackInput;
    public event Action<bool>? RequestGameStageFocusChange;

    public ObservableCollection<RecentTargetEntry> RecentTargets { get; } = new();
    public IReadOnlyList<InternalResolutionOption> InternalResolutions { get; } = InternalResolutionOption.DefaultResolutions;
    public IReadOnlyList<ViewportPresetOption> ViewportPresets { get; } = ViewportPresetOption.DefaultPresets;
    public IReadOnlyList<ControlChannelOption> ControlChannelOptions { get; } = ControlChannelOption.DefaultChannels;

    public ObservableCollection<UiElementItemViewModel> UiElementItems { get; } = new();
    public ObservableCollection<SceneCameraItemViewModel> SceneCameras { get; } = new();
    public ObservableCollection<SceneNodeItemViewModel> SceneNodes { get; } = new();
    public ObservableCollection<ControlActionItemViewModel> ControlActions { get; } = new();
    public ObservableCollection<VisualReviewChoiceItemViewModel> VisualReviewChoices { get; } = new();

    public ObservableCollection<string> LogEntries { get; } = new();
    public ObservableCollection<StudioLogEntry> FilteredLogEntries { get; } = new();

    public RecentTargetEntry? SelectedRecentTarget
    {
        get => _selectedRecentTarget;
        set
        {
            if (ReferenceEquals(_selectedRecentTarget, value))
            {
                return;
            }

            _selectedRecentTarget = value;
            OnPropertyChanged();
            if (value != null && !string.Equals(SelectedTargetPath, value.TargetPath, StringComparison.OrdinalIgnoreCase))
            {
                _ = SelectTargetAsync(value.TargetPath, value.RunnerPath, value.ExtraArguments);
            }
        }
    }

    public InternalResolutionOption SelectedInternalResolution
    {
        get => _selectedInternalResolution;
        set
        {
            if (value == null || ReferenceEquals(_selectedInternalResolution, value))
            {
                return;
            }

            _selectedInternalResolution = value;
            _targetInternalWidth = value.Width;
            _targetInternalHeight = value.Height;
            _controller.SetInternalResolution(value.Width, value.Height);
            OnPropertyChanged();
            UpdateViewportBadge(_controller.LastPanelWidth, _controller.LastPanelHeight);
            ViewportPresetChanged?.Invoke();

            if (IsRunning && IsSensorConnected)
            {
                ScheduleDebouncedSensorResize(value.Width, value.Height, delayMs: 40);
            }
        }
    }

    public ViewportPresetOption SelectedViewportPreset
    {
        get => _selectedViewportPreset;
        set
        {
            if (value == null || ReferenceEquals(_selectedViewportPreset, value))
            {
                return;
            }

            _selectedViewportPreset = value;
            OnPropertyChanged();
            ViewportPresetChanged?.Invoke();
        }
    }

    public bool IsSidebarVisible
    {
        get => _isSidebarVisible;
        set
        {
            if (_isSidebarVisible == value)
            {
                return;
            }

            _isSidebarVisible = value;
            OnPropertyChanged();
            ViewportPresetChanged?.Invoke();
        }
    }

    public int SelectedSidebarTabIndex
    {
        get => _selectedSidebarTabIndex;
        set
        {
            if (_selectedSidebarTabIndex == value)
            {
                return;
            }

            _selectedSidebarTabIndex = value;
            OnPropertyChanged();
        }
    }

    public string ViewportResolutionBadge
    {
        get => _viewportResolutionBadge;
        set { _viewportResolutionBadge = value; OnPropertyChanged(); }
    }

    public string ActiveSceneBadge
    {
        get => _activeSceneBadge;
        set
        {
            _activeSceneBadge = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasActiveSceneBadge));
        }
    }

    public bool HasActiveSceneBadge => !string.IsNullOrWhiteSpace(_activeSceneBadge);

    public string SelectedTargetPath
    {
        get => _selectedTargetPath;
        set
        {
            _selectedTargetPath = value;
            OnPropertyChanged();
            UpdateCommandStates();
        }
    }

    public string SelectedRunnerPath
    {
        get => _selectedRunnerPath;
        set
        {
            _selectedRunnerPath = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasRunnerPath));
            OnPropertyChanged(nameof(RunnerBadgeText));
            UpdateCommandStates();
        }
    }

    public bool HasRunnerPath => !string.IsNullOrWhiteSpace(_selectedRunnerPath);
    public string RunnerBadgeText => HasRunnerPath ? Path.GetFileNameWithoutExtension(_selectedRunnerPath) : string.Empty;

    public string TargetName
    {
        get => _targetName;
        set { _targetName = value; OnPropertyChanged(); }
    }

    public string StatusText
    {
        get => _statusText;
        set { _statusText = value; OnPropertyChanged(); }
    }

    public string EmbeddingMode
    {
        get => _embeddingMode;
        set
        {
            _embeddingMode = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ConnectionSummaryText));
        }
    }

    public bool IsRunning
    {
        get => _isRunning;
        set
        {
            _isRunning = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsViewportVisible));
            OnPropertyChanged(nameof(IsVisualReviewStagePreviewVisible));
            OnPropertyChanged(nameof(IsEmptyStageVisible));
            OnPropertyChanged(nameof(ConnectionSummaryText));
            OnPropertyChanged(nameof(StatusDotHex));
            OnPropertyChanged(nameof(InputStatusBadge));
            OnPropertyChanged(nameof(HasInputStatusBadge));
            OnPropertyChanged(nameof(StageBorderHex));
            UpdateCommandStates();
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            _isBusy = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsViewportVisible));
            OnPropertyChanged(nameof(IsVisualReviewStagePreviewVisible));
            OnPropertyChanged(nameof(IsEmptyStageVisible));
            UpdateCommandStates();
        }
    }

    public bool IsViewportVisible => _isRunning || _isBusy;
    public bool IsVisualReviewStagePreviewVisible => !_isRunning && !_isBusy && _isVisualReviewActive && _visualReviewPreviewImage != null;
    public bool IsEmptyStageVisible => !_isRunning && !_isBusy && !IsVisualReviewStagePreviewVisible;

    public string VisionStatusText
    {
        get => _visionStatusText;
        set { _visionStatusText = value; OnPropertyChanged(); }
    }

    public string VisionCapabilitiesText
    {
        get => _visionCapabilitiesText;
        set { _visionCapabilitiesText = value; OnPropertyChanged(); }
    }

    public bool IsSensorConnected
    {
        get => _isSensorConnected;
        set
        {
            _isSensorConnected = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ConnectionSummaryText));
            OnPropertyChanged(nameof(StatusDotHex));
            UpdateCommandStates();
        }
    }

    public string ConnectionSummaryText => !IsRunning
        ? "Inattivo"
        : (IsSensorConnected ? "Sensore connesso" : "Finestra standard");

    public string StatusDotHex => !IsRunning
        ? "#52525B"
        : IsHumanTaskActive
            ? "#38BDF8"
            : (IsAgentMode ? "#38BDF8" : (IsSensorConnected ? "#10B981" : "#A1A1AA"));

    public InputOwnershipMode InputMode
    {
        get => _inputMode;
        private set
        {
            if (_inputMode == value)
            {
                return;
            }

            _inputMode = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsHumanMode));
            OnPropertyChanged(nameof(IsAgentMode));
            OnPropertyChanged(nameof(StatusDotHex));
            OnPropertyChanged(nameof(InputStatusBadge));
            OnPropertyChanged(nameof(HasInputStatusBadge));
            OnPropertyChanged(nameof(StageBorderHex));
        }
    }

    public bool IsHumanMode => _inputMode == InputOwnershipMode.Human;
    public bool IsAgentMode => _inputMode == InputOwnershipMode.Agent;
    public bool IsGameStageFocused => _isGameStageFocused;
    public bool IsStudioForeground => _isStudioForeground;

    public string InputStatusBadge =>
        InputOwnershipPolicy.BuildInputStatusBadge(IsRunning, _inputMode, _isStudioForeground, _isGameStageFocused);

    public bool HasInputStatusBadge => !string.IsNullOrWhiteSpace(InputStatusBadge);

    public string StageBorderHex => !IsRunning
        ? "#1E1E24"
        : (_inputMode == InputOwnershipMode.Agent
            ? "#1D4E73"
            : ((_isStudioForeground && _isGameStageFocused) ? "#10B981" : "#282830"));

    public bool IsHumanTaskActive
    {
        get => _isHumanTaskActive;
        set
        {
            _isHumanTaskActive = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsStandaloneFeedbackMode));
            OnPropertyChanged(nameof(HasPendingSidebarRequest));
            OnPropertyChanged(nameof(StatusDotHex));
            UpdateCommandStates();
        }
    }

    public bool IsVisualReviewActive
    {
        get => _isVisualReviewActive;
        set
        {
            _isVisualReviewActive = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasPendingSidebarRequest));
            OnPropertyChanged(nameof(IsVisualReviewStagePreviewVisible));
            OnPropertyChanged(nameof(IsEmptyStageVisible));
            UpdateCommandStates();
        }
    }

    public bool HasPendingSidebarRequest => _isHumanTaskActive || _isVisualReviewActive;

    public string VisualReviewTitle
    {
        get => _visualReviewTitle;
        set { _visualReviewTitle = value; OnPropertyChanged(); }
    }

    public string VisualReviewInstructions
    {
        get => _visualReviewInstructions;
        set { _visualReviewInstructions = value; OnPropertyChanged(); }
    }

    public string VisualReviewSummaryText
    {
        get => _visualReviewSummaryText;
        set
        {
            _visualReviewSummaryText = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasVisualReviewSummary));
        }
    }

    public bool HasVisualReviewSummary => !string.IsNullOrWhiteSpace(_visualReviewSummaryText);

    public ImageSource? VisualReviewPreviewImage
    {
        get => _visualReviewPreviewImage;
        set
        {
            _visualReviewPreviewImage = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsVisualReviewStagePreviewVisible));
            OnPropertyChanged(nameof(IsEmptyStageVisible));
        }
    }

    public string VisualReviewNotes
    {
        get => _visualReviewNotes;
        set { _visualReviewNotes = value; OnPropertyChanged(); }
    }

    public bool IsStandaloneFeedbackMode => !_isHumanTaskActive;

    public string HumanTaskTitle
    {
        get => _humanTaskTitle;
        set { _humanTaskTitle = value; OnPropertyChanged(); }
    }

    public string HumanTaskInstructions
    {
        get => _humanTaskInstructions;
        set { _humanTaskInstructions = value; OnPropertyChanged(); }
    }

    public string HumanTaskChecklistText
    {
        get => _humanTaskChecklistText;
        set
        {
            _humanTaskChecklistText = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasHumanTaskChecklist));
        }
    }

    public bool HasHumanTaskChecklist => !string.IsNullOrWhiteSpace(_humanTaskChecklistText);

    public string HumanTaskNotes
    {
        get => _humanTaskNotes;
        set
        {
            _humanTaskNotes = value;
            if (!string.IsNullOrEmpty(_feedbackConfirmationText))
            {
                _feedbackConfirmationText = string.Empty;
                OnPropertyChanged(nameof(FeedbackConfirmationText));
                OnPropertyChanged(nameof(HasFeedbackConfirmation));
            }

            OnPropertyChanged();
            UpdateCommandStates();
        }
    }

    public string FeedbackConfirmationText
    {
        get => _feedbackConfirmationText;
        set
        {
            _feedbackConfirmationText = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasFeedbackConfirmation));
        }
    }

    public bool HasFeedbackConfirmation => !string.IsNullOrWhiteSpace(_feedbackConfirmationText);

    public string AttachedFramesSummary => _humanTaskEvidence.Count == 0
        ? string.Empty
        : (_humanTaskEvidence.Count == 1 ? "1 frame allegato" : $"{_humanTaskEvidence.Count} frame allegati");

    public bool HasAttachedFrames => _humanTaskEvidence.Count > 0;

    public bool HasScreenshot
    {
        get => _hasScreenshot;
        set { _hasScreenshot = value; OnPropertyChanged(); }
    }

    public ImageSource? ScreenshotImage
    {
        get => _screenshotImage;
        set { _screenshotImage = value; OnPropertyChanged(); }
    }

    public bool IsUniformImage
    {
        get => _isUniformImage;
        set { _isUniformImage = value; OnPropertyChanged(); }
    }

    public string LastCaptureCaption
    {
        get => _lastCaptureCaption;
        set { _lastCaptureCaption = value; OnPropertyChanged(); }
    }

    public string SceneFilterText
    {
        get => _sceneFilterText;
        set { _sceneFilterText = value; OnPropertyChanged(); }
    }

    public string SceneSummaryText
    {
        get => _sceneSummaryText;
        set { _sceneSummaryText = value; OnPropertyChanged(); }
    }

    public string ControlsSummaryText
    {
        get => _controlsSummaryText;
        set { _controlsSummaryText = value; OnPropertyChanged(); }
    }

    public string NewControlActionName
    {
        get => _newControlActionName;
        set
        {
            _newControlActionName = value;
            OnPropertyChanged();
            UpdateCommandStates();
        }
    }

    public ControlChannelOption SelectedNewControlChannel
    {
        get => _selectedNewControlChannel;
        set
        {
            if (value == null || ReferenceEquals(_selectedNewControlChannel, value))
            {
                return;
            }

            _selectedNewControlChannel = value;
            OnPropertyChanged();
        }
    }

    public string NewControlBindingValue
    {
        get => _newControlBindingValue;
        set
        {
            _newControlBindingValue = value;
            OnPropertyChanged();
            UpdateCommandStates();
        }
    }

    public string LogSearchText
    {
        get => _logSearchText;
        set
        {
            _logSearchText = value;
            OnPropertyChanged();
            RebuildFilteredLogs();
        }
    }

    public bool OnlyWarningsAndErrors
    {
        get => _onlyWarningsAndErrors;
        set
        {
            _onlyWarningsAndErrors = value;
            OnPropertyChanged();
            RebuildFilteredLogs();
        }
    }

    public int LastScreenshotPixelWidth => _lastScreenshotPixelWidth;
    public int LastScreenshotPixelHeight => _lastScreenshotPixelHeight;

    public bool CanStart => !IsRunning && !IsBusy && !string.IsNullOrWhiteSpace(SelectedTargetPath);
    public bool CanStop => IsRunning && !IsBusy;
    public bool CanRestart => IsRunning && !IsBusy;
    public bool CanCaptureScreenshot => IsRunning && !IsBusy;
    public bool CanDispatchInput => IsRunning && !IsBusy;
    public bool CanInspectScene => IsRunning && !IsBusy && IsSensorConnected;
    public bool CanSwitchInputMode => IsRunning && !IsBusy;
    public bool CanSaveStandaloneNote => IsRunning || !string.IsNullOrWhiteSpace(HumanTaskNotes);
    public bool CanAddControlAction =>
        !string.IsNullOrWhiteSpace(NewControlActionName) &&
        !string.IsNullOrWhiteSpace(NewControlBindingValue) &&
        !string.IsNullOrWhiteSpace(TargetName) &&
        TargetName != "Nessuna applicazione" &&
        TargetName != "Non valido";

    public ICommand BrowseTargetCommand { get; }
    public ICommand ClearRunnerCommand { get; }
    public ICommand StartCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand RestartCommand { get; }
    public ICommand ToggleSidebarCommand { get; }
    public ICommand SetHumanModeCommand { get; }
    public ICommand SetAgentModeCommand { get; }
    public ICommand ClearLogsCommand { get; }
    public ICommand CopyLogsCommand { get; }
    public ICommand CaptureScreenshotCommand { get; }
    public ICommand CaptureClipPreviewCommand { get; }
    public ICommand InspectSceneCommand { get; }
    public ICommand ReloadControlsCommand { get; }
    public ICommand TriggerActionCommand { get; }
    public ICommand AddControlActionCommand { get; }
    public ICommand RemoveControlActionCommand { get; }
    public ICommand CaptureHumanEvidenceCommand { get; }
    public ICommand CompleteHumanTaskCommand { get; }
    public ICommand ReportHumanProblemCommand { get; }
    public ICommand SaveStandaloneNoteCommand { get; }
    public ICommand SelectVisualReviewChoiceCommand { get; }

    public MainWindowViewModel(
        ITargetHostController controller,
        IVisionSensorClient sensorClient,
        IGameControlProfileStore? controlStore = null,
        IRecentTargetsStore? recentTargetsStore = null,
        FrameRingBuffer? ringBuffer = null)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _sensorClient = sensorClient ?? throw new ArgumentNullException(nameof(sensorClient));
        _controlStore = controlStore;
        _recentTargetsStore = recentTargetsStore;
        _ringBuffer = ringBuffer;

        _controller.StatusChanged += OnControllerStatusChanged;
        _controller.LogReceived += OnControllerLogReceived;
        _controller.ProcessExited += OnControllerProcessExited;

        BrowseTargetCommand = new RelayCommand(_ => BrowseTarget());
        ClearRunnerCommand = new RelayCommand(_ =>
        {
            SelectedRunnerPath = string.Empty;
            if (!string.IsNullOrWhiteSpace(SelectedTargetPath))
            {
                _ = SelectTargetAsync(SelectedTargetPath, null);
            }
        });
        StartCommand = new RelayCommand(async _ => await StartTargetAsync(InputOwnershipMode.Human), _ => CanStart);
        StopCommand = new RelayCommand(async _ => await StopTargetAsync(), _ => CanStop);
        RestartCommand = new RelayCommand(async _ => await RestartTargetAsync(), _ => CanRestart);
        ToggleSidebarCommand = new RelayCommand(_ => IsSidebarVisible = !IsSidebarVisible);
        SetHumanModeCommand = new RelayCommand(async _ => await SetInputModeAsync(InputOwnershipMode.Human, focusGameStageIfHuman: true), _ => CanSwitchInputMode);
        SetAgentModeCommand = new RelayCommand(async _ => await SetInputModeAsync(InputOwnershipMode.Agent, focusGameStageIfHuman: false), _ => CanSwitchInputMode);
        ClearLogsCommand = new RelayCommand(_ => ClearLogs());
        CopyLogsCommand = new RelayCommand(_ => CopyLogsToClipboard());
        CaptureScreenshotCommand = new RelayCommand(async _ => await CaptureScreenshotAsync(), _ => CanCaptureScreenshot);
        CaptureClipPreviewCommand = new RelayCommand(async _ => await CaptureRecentClipPreviewAsync(), _ => CanCaptureScreenshot);
        InspectSceneCommand = new RelayCommand(async _ => await InspectSceneAsync(), _ => CanInspectScene);
        ReloadControlsCommand = new RelayCommand(async _ => await LoadControlProfileAsync());
        TriggerActionCommand = new RelayCommand(async param =>
        {
            if (param is string actionName && !string.IsNullOrWhiteSpace(actionName))
            {
                await TriggerSemanticActionAsync(actionName);
            }
        }, _ => CanDispatchInput);
        AddControlActionCommand = new RelayCommand(async _ => await AddCustomControlActionAsync(), _ => CanAddControlAction);
        RemoveControlActionCommand = new RelayCommand(async param =>
        {
            if (param is string actionName && !string.IsNullOrWhiteSpace(actionName))
            {
                await RemoveControlActionAsync(actionName);
            }
        });
        CaptureHumanEvidenceCommand = new RelayCommand(async _ => await CaptureHumanEvidenceSnapshotAsync(), _ => IsRunning);
        CompleteHumanTaskCommand = new RelayCommand(async _ => await FinishHumanTaskAsync(HumanTaskOutcomeStatus.Completed), _ => IsHumanTaskActive);
        ReportHumanProblemCommand = new RelayCommand(async _ => await FinishHumanTaskAsync(HumanTaskOutcomeStatus.ProblemReported), _ => IsHumanTaskActive);
        SaveStandaloneNoteCommand = new RelayCommand(async _ => await SaveStandaloneNoteAsync(), _ => CanSaveStandaloneNote);
        SelectVisualReviewChoiceCommand = new RelayCommand(param =>
        {
            if (param is string choiceId && !string.IsNullOrWhiteSpace(choiceId))
            {
                CompleteVisualReview(choiceId);
            }
        }, _ => IsVisualReviewActive);

        PopulateDefaultControlActions();

        if (_recentTargetsStore != null)
        {
            _ = LoadRecentTargetsAsync();
        }
    }

    public IntPtr EmbeddedTargetHwnd => _controller.EmbeddedTargetHwnd;

    public void SetUserResizing(bool isResizing)
    {
        _controller.IsUserResizing = isResizing;
        if (!isResizing && IsRunning && GetContainerPixelSizeFunc != null)
        {
            var (pxW, pxH) = GetContainerPixelSizeFunc();
            if (pxW > 0 && pxH > 0)
            {
                _controller.Resize(pxW, pxH);
            }
        }
    }

    public async Task LoadRecentTargetsAsync()
    {
        if (_recentTargetsStore == null)
        {
            return;
        }

        try
        {
            var items = await _recentTargetsStore.ListRecentAsync().ConfigureAwait(false);
            void ApplyRecent()
            {
                RecentTargets.Clear();
                foreach (var item in items)
                {
                    RecentTargets.Add(item);
                }

                if (_selectedRecentTarget == null && !string.IsNullOrEmpty(_selectedTargetPath))
                {
                    _selectedRecentTarget = RecentTargets.FirstOrDefault(r =>
                        string.Equals(r.TargetPath, _selectedTargetPath, StringComparison.OrdinalIgnoreCase));
                    OnPropertyChanged(nameof(SelectedRecentTarget));
                }
            }

            if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
            {
                Application.Current.Dispatcher.Invoke(ApplyRecent);
            }
            else
            {
                ApplyRecent();
            }
        }
        catch (Exception ex)
        {
            AddLog($"[Host] Errore caricamento recenti: {ex.Message}");
        }
    }

    public void BrowseTarget()
    {
        var dialog = new OpenFileDialog
        {
            Filter = "Applicazioni e ROM (*.exe;*.iso;*.chd;*.bin;*.cue;*.gba;*.nds;*.sfc;*.nes)|*.exe;*.iso;*.chd;*.bin;*.cue;*.gba;*.nds;*.sfc;*.nes|Tutti i file (*.*)|*.*",
            Title = "Seleziona applicazione o ROM"
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        string chosenPath = dialog.FileName;
        string ext = Path.GetExtension(chosenPath);
        string? runner = string.IsNullOrWhiteSpace(SelectedRunnerPath) ? null : SelectedRunnerPath;

        if (RomExtensions.Contains(ext) && string.IsNullOrWhiteSpace(runner))
        {
            var runnerDialog = new OpenFileDialog
            {
                Filter = "Emulatore (*.exe)|*.exe|Tutti i file (*.*)|*.*",
                Title = "Seleziona l'emulatore con cui aprire questa ROM"
            };

            if (runnerDialog.ShowDialog() == true)
            {
                runner = runnerDialog.FileName;
            }
        }
        else if (string.Equals(ext, ".exe", StringComparison.OrdinalIgnoreCase))
        {
            runner = null;
        }

        _ = SelectTargetAsync(chosenPath, runner);
    }

    public async Task SelectTargetAsync(string targetPath, string? runnerPath = null, string? extraArguments = null)
    {
        SelectedTargetPath = targetPath;
        SelectedRunnerPath = runnerPath ?? string.Empty;

        var res = _controller.SelectTarget(targetPath, runnerPath, extraArguments);
        if (res.IsSuccess)
        {
            TargetName = res.Value.TargetName;
            StatusText = $"Pronto · {res.Value.TargetName}";
            AddLog($"[Host] Selezionato: {res.Value.TargetName}");
            await LoadControlProfileAsync();
        }
        else
        {
            TargetName = "Non valido";
            StatusText = res.Error;
            AddLog($"[Host] {res.Error}");
        }
    }

    public async Task ApplyLaunchSpecAsync(WindowLaunchSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        SelectedTargetPath = spec.TargetPath;
        SelectedRunnerPath = spec.RunnerPath ?? string.Empty;
        TargetName = spec.TargetName;
        _controller.SelectLaunchSpec(spec);

        if (spec.TargetWidth >= 320 && spec.TargetHeight >= 180 &&
            (spec.TargetWidth != TargetHostController.DefaultTargetWidth ||
             spec.TargetHeight != TargetHostController.DefaultTargetHeight))
        {
            var match = InternalResolutions.FirstOrDefault(r => r.Width == spec.TargetWidth && r.Height == spec.TargetHeight);
            if (match != null)
            {
                SelectedInternalResolution = match;
            }
            else
            {
                _targetInternalWidth = spec.TargetWidth;
                _targetInternalHeight = spec.TargetHeight;
                _controller.SetInternalResolution(spec.TargetWidth, spec.TargetHeight);
            }
        }
        else
        {
            _controller.SetInternalResolution(_selectedInternalResolution.Width, _selectedInternalResolution.Height);
        }

        await LoadControlProfileAsync();
    }

    public async Task StartTargetAsync(InputOwnershipMode initialMode = InputOwnershipMode.Human)
    {
        if (GetContainerHwndFunc == null || GetContainerPixelSizeFunc == null)
        {
            return;
        }

        if (_controller.ActiveSpec == null && !string.IsNullOrWhiteSpace(SelectedTargetPath))
        {
            var sel = _controller.SelectTarget(SelectedTargetPath, string.IsNullOrWhiteSpace(SelectedRunnerPath) ? null : SelectedRunnerPath);
            if (sel.IsFailure)
            {
                StatusText = sel.Error;
                return;
            }

            TargetName = sel.Value.TargetName;
        }

        _controller.SetInternalResolution(_selectedInternalResolution.Width, _selectedInternalResolution.Height);

        InputMode = initialMode;
        _isGameStageFocused = initialMode == InputOwnershipMode.Human && _isStudioForeground;
        SyncInputStateToHost();

        IsBusy = true;
        _lastSyncedSensorWidth = 0;
        _lastSyncedSensorHeight = 0;
        ViewportPresetChanged?.Invoke();

        IntPtr hwnd = GetContainerHwndFunc();
        var (pxW, pxH) = GetContainerPixelSizeFunc();

        bool success = await _controller.LaunchAsync(hwnd, pxW, pxH);
        IsRunning = success;
        EmbeddingMode = _controller.EmbeddingMode;
        UpdateViewportBadge(pxW, pxH);
        IsBusy = false;

        if (success)
        {
            _ringBuffer?.Clear();
            VisionStatusText = "Connessione in corso...";
            ViewportPresetChanged?.Invoke();
            SessionStateChanged?.Invoke();
            StartSensorMonitoring();

            _isGameStageFocused = initialMode == InputOwnershipMode.Human && _isStudioForeground;
            SyncInputStateToHost();
            RequestGameStageFocusChange?.Invoke(_isGameStageFocused);

            if (_recentTargetsStore != null && _controller.ActiveSpec != null)
            {
                var spec = _controller.ActiveSpec;
                await _recentTargetsStore.RecordRecentAsync(new RecentTargetEntry(
                    spec.TargetName,
                    spec.TargetPath,
                    spec.RunnerPath,
                    spec.ExtraArguments,
                    DateTimeOffset.UtcNow));
                await LoadRecentTargetsAsync();
            }
        }
        else
        {
            InputMode = InputOwnershipMode.Human;
            _isGameStageFocused = false;
            SyncInputStateToHost();
        }
    }

    public async Task StopTargetAsync()
    {
        IsBusy = true;
        StopSensorMonitoring();
        CancelSensorResizeDebounce();
        await _controller.StopAsync();
        IsRunning = false;
        EmbeddingMode = "Inattivo";
        VisionStatusText = "Inattivo";
        VisionCapabilitiesText = string.Empty;
        ActiveSceneBadge = string.Empty;
        IsSensorConnected = false;
        InputMode = InputOwnershipMode.Human;
        _isGameStageFocused = false;
        SyncInputStateToHost();
        CancelActiveHumanTask(HumanTaskOutcomeStatus.Cancelled);
        _ringBuffer?.Clear();
        _activeCapabilities.Clear();
        IsBusy = false;
        SessionStateChanged?.Invoke();
    }

    public async Task RestartTargetAsync()
    {
        if (GetContainerHwndFunc == null || GetContainerPixelSizeFunc == null)
        {
            return;
        }

        var preservedMode = InputMode;
        IsBusy = true;
        StopSensorMonitoring();
        CancelSensorResizeDebounce();
        _lastSyncedSensorWidth = 0;
        _lastSyncedSensorHeight = 0;

        IntPtr hwnd = GetContainerHwndFunc();
        var (pxW, pxH) = GetContainerPixelSizeFunc();

        bool success = await _controller.RestartAsync(hwnd, pxW, pxH);
        IsRunning = success;
        EmbeddingMode = _controller.EmbeddingMode;
        UpdateViewportBadge(pxW, pxH);
        IsBusy = false;

        if (success)
        {
            _ringBuffer?.Clear();
            ViewportPresetChanged?.Invoke();
            SessionStateChanged?.Invoke();
            StartSensorMonitoring();

            InputMode = preservedMode;
            _isGameStageFocused = preservedMode == InputOwnershipMode.Human && _isStudioForeground;
            SyncInputStateToHost();
            RequestGameStageFocusChange?.Invoke(_isGameStageFocused);
        }
    }

    public void OnHostResized(int pixelWidth, int pixelHeight)
    {
        if (pixelWidth <= 0 || pixelHeight <= 0)
        {
            return;
        }

        UpdateViewportBadge(pixelWidth, pixelHeight);

        if (!IsRunning)
        {
            return;
        }

        _controller.Resize(pixelWidth, pixelHeight);
    }

    private void ScheduleDebouncedSensorResize(int pixelWidth, int pixelHeight, int delayMs)
    {
        if (!IsSensorConnected || !IsRunning)
        {
            return;
        }

        int evenW = Math.Max(320, pixelWidth & ~1);
        int evenH = Math.Max(180, pixelHeight & ~1);
        if (Math.Abs(evenW - _lastSyncedSensorWidth) <= 2 && Math.Abs(evenH - _lastSyncedSensorHeight) <= 2)
        {
            return;
        }

        CancelSensorResizeDebounce();
        var cts = new CancellationTokenSource();
        _sensorResizeDebounceCts = cts;
        var ct = cts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delayMs, ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested || !IsRunning || !IsSensorConnected || _controller.IsUserResizing)
                {
                    return;
                }

                string? baseUrl = _controller.ActiveSensorBaseUrl;
                string? token = _controller.ActiveSensorToken;
                if (string.IsNullOrEmpty(baseUrl) || string.IsNullOrEmpty(token))
                {
                    return;
                }

                var res = await _sensorClient.ResizeAsync(baseUrl, token, evenW, evenH, ct).ConfigureAwait(false);
                if (res.IsSuccess)
                {
                    _lastSyncedSensorWidth = evenW;
                    _lastSyncedSensorHeight = evenH;
                    _targetInternalWidth = evenW;
                    _targetInternalHeight = evenH;
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch
            {
            }
        }, ct);
    }

    private void CancelSensorResizeDebounce()
    {
        if (_sensorResizeDebounceCts != null)
        {
            _sensorResizeDebounceCts.Cancel();
            _sensorResizeDebounceCts.Dispose();
            _sensorResizeDebounceCts = null;
        }
    }

    private void UpdateViewportBadge(int pxW, int pxH)
    {
        int internalW = _targetInternalWidth > 0 ? _targetInternalWidth : TargetHostController.DefaultTargetWidth;
        int internalH = _targetInternalHeight > 0 ? _targetInternalHeight : TargetHostController.DefaultTargetHeight;
        ViewportResolutionBadge = pxW > 0 && pxH > 0 && (pxW != internalW || pxH != internalH)
            ? $"{internalW} × {internalH} (vista {pxW}×{pxH})"
            : $"{internalW} × {internalH}";
    }

    public async Task LoadControlProfileAsync()
    {
        if (_controlStore == null || string.IsNullOrWhiteSpace(TargetName) || TargetName == "Nessuna applicazione" || TargetName == "Non valido")
        {
            PopulateDefaultControlActions();
            return;
        }

        string profilePath = VisionConfigPaths.ResolveControlProfilePath(TargetName);
        if (File.Exists(profilePath))
        {
            _lastControlProfileWriteUtc = File.GetLastWriteTimeUtc(profilePath);
        }
        else
        {
            _lastControlProfileWriteUtc = DateTime.MinValue;
        }

        var loaded = await _controlStore.LoadProfileAsync(profilePath).ConfigureAwait(false);

        void ApplyLoaded()
        {
            _activeControlProfile = loaded;
            if (loaded != null && loaded.Actions.Count > 0)
            {
                ControlActions.Clear();
                foreach (var entry in loaded.Actions)
                {
                    ControlActions.Add(ControlActionItemViewModel.FromEntry(entry));
                }

                string countLabel = loaded.Actions.Count == 1 ? "1 comando" : $"{loaded.Actions.Count} comandi";
                ControlsSummaryText = $"{TargetName} · {countLabel}";
            }
            else
            {
                PopulateDefaultControlActions();
                ControlsSummaryText = $"{TargetName} · Comandi base";
            }
        }

        if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
        {
            Application.Current.Dispatcher.Invoke(ApplyLoaded);
        }
        else
        {
            ApplyLoaded();
        }
    }

    private void PopulateDefaultControlActions()
    {
        ControlActions.Clear();
        ControlActions.Add(new ControlActionItemViewModel("Confirm", "Conferma", "builtin", "base", "Tastiera · Enter  ·  Gamepad · South", IsRemovable: false));
        ControlActions.Add(new ControlActionItemViewModel("Cancel", "Indietro", "builtin", "base", "Tastiera · Escape  ·  Gamepad · East", IsRemovable: false));
        ControlActions.Add(new ControlActionItemViewModel("Pause", "Pausa / Menu", "builtin", "base", "Tastiera · Escape  ·  Gamepad · Start", IsRemovable: false));
        ControlsSummaryText = "Comandi base";
    }

    private async Task RefreshControlsIfChangedOnDiskAsync()
    {
        if (_controlStore == null || string.IsNullOrWhiteSpace(TargetName) || TargetName == "Nessuna applicazione" || TargetName == "Non valido")
        {
            return;
        }

        try
        {
            string profilePath = VisionConfigPaths.ResolveControlProfilePath(TargetName);
            DateTime currentWriteUtc = File.Exists(profilePath) ? File.GetLastWriteTimeUtc(profilePath) : DateTime.MinValue;
            if (currentWriteUtc != _lastControlProfileWriteUtc)
            {
                await LoadControlProfileAsync().ConfigureAwait(false);
            }
        }
        catch
        {
        }
    }

    public async Task TriggerSemanticActionAsync(string actionName)
    {
        if (!IsRunning || string.IsNullOrWhiteSpace(actionName))
        {
            return;
        }

        var resolved = ControlActionResolver.ResolveAction(
            actionName,
            _activeControlProfile,
            _activeCapabilities,
            _lastScreenshotPixelWidth,
            _lastScreenshotPixelHeight);

        if (resolved.IsFailure)
        {
            StatusText = resolved.Error.Message;
            return;
        }

        string? baseUrl = _controller.ActiveSensorBaseUrl;
        string? token = _controller.ActiveSensorToken;

        if (IsSensorConnected && !string.IsNullOrEmpty(baseUrl) && !string.IsNullOrEmpty(token))
        {
            var res = await _sensorClient.SendInputAsync(baseUrl, token, resolved.Value);
            if (res.IsSuccess)
            {
                StatusText = $"Comando inviato · {actionName}";
                AddLog($"[Comandi] {actionName} -> {res.Value.Message}");
                return;
            }
        }

        var fallback = await Task.Run(() => _controller.DispatchBaseWindowInput(resolved.Value));
        StatusText = fallback.Success
            ? $"Comando inviato · {actionName}"
            : $"Errore comando · {fallback.Message}";
        AddLog($"[Comandi] {actionName} -> {fallback.Message}");
    }

    public async Task AddCustomControlActionAsync()
    {
        if (_controlStore == null || !CanAddControlAction)
        {
            return;
        }

        string display = NewControlActionName.Trim();
        string bindingRaw = NewControlBindingValue.Trim();
        string id = BuildCompactActionId(display);

        InputChannel channel = SelectedNewControlChannel.Channel;
        var binding = channel == InputChannel.Gamepad
            ? new Candied.Vision.Controls.InputBinding(InputChannel.Gamepad, GamepadButton: bindingRaw, HoldFrames: 6)
            : new Candied.Vision.Controls.InputBinding(InputChannel.Keyboard, Key: bindingRaw, HoldFrames: 6);

        var newEntry = new ControlActionEntry(
            ActionName: id,
            DisplayName: display,
            Source: "user",
            Bindings: [binding]);

        string profilePath = VisionConfigPaths.ResolveControlProfilePath(TargetName);
        await _controlStore.MergeAndSaveActionsAsync(
            profilePath,
            TargetName,
            TargetName,
            [newEntry],
            overwriteHigherPrioritySources: true);

        NewControlActionName = string.Empty;
        NewControlBindingValue = string.Empty;
        await LoadControlProfileAsync();
        StatusText = $"Comando associato · {display} ({bindingRaw})";
    }

    public async Task RemoveControlActionAsync(string actionName)
    {
        if (_controlStore == null || string.IsNullOrWhiteSpace(actionName) || _activeControlProfile == null)
        {
            return;
        }

        var remaining = _activeControlProfile.Actions
            .Where(a => !string.Equals(a.ActionName, actionName, StringComparison.OrdinalIgnoreCase))
            .ToList();

        string profilePath = VisionConfigPaths.ResolveControlProfilePath(TargetName);
        var updated = new GameControlProfile(
            _activeControlProfile.TargetId,
            _activeControlProfile.TargetName,
            DateTimeOffset.UtcNow,
            remaining);

        await _controlStore.SaveProfileAsync(profilePath, updated);
        await LoadControlProfileAsync();
        StatusText = $"Comando rimosso · {actionName}";
    }

    private static string BuildCompactActionId(string displayName)
    {
        var sb = new StringBuilder(displayName.Length);
        bool capitalizeNext = true;
        foreach (char c in displayName)
        {
            if (char.IsLetterOrDigit(c))
            {
                sb.Append(capitalizeNext ? char.ToUpperInvariant(c) : c);
                capitalizeNext = false;
            }
            else
            {
                capitalizeNext = true;
            }
        }

        return sb.Length > 0 ? sb.ToString() : "CustomAction";
    }

    public void SetGameStageFocused(bool focused)
    {
        bool normalized = _inputMode == InputOwnershipMode.Human && _isStudioForeground && focused;
        if (_isGameStageFocused == normalized)
        {
            return;
        }

        _isGameStageFocused = normalized;
        SyncInputStateToHost();
    }

    public void SetStudioForeground(bool foreground)
    {
        if (_isStudioForeground == foreground && (foreground || !_isGameStageFocused))
        {
            return;
        }

        _isStudioForeground = foreground;
        if (!foreground)
        {
            _isGameStageFocused = false;
        }

        SyncInputStateToHost();
    }

    public async Task SetInputModeAsync(InputOwnershipMode mode, bool focusGameStageIfHuman = false)
    {
        InputMode = mode;
        _isGameStageFocused = mode == InputOwnershipMode.Human && focusGameStageIfHuman && _isStudioForeground;
        SyncInputStateToHost();

        void ApplyFocusChange()
        {
            if (mode == InputOwnershipMode.Agent)
            {
                RequestGameStageFocusChange?.Invoke(false);
            }
            else
            {
                RequestGameStageFocusChange?.Invoke(_isGameStageFocused);
            }
        }

        if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
        {
            Application.Current.Dispatcher.Invoke(ApplyFocusChange);
        }
        else
        {
            ApplyFocusChange();
        }

        await SyncOwnershipToSensorAsync(mode).ConfigureAwait(false);

        if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
        {
            Application.Current.Dispatcher.Invoke(() =>
            {
                StatusText = mode == InputOwnershipMode.Agent
                    ? "Controllo assegnato all'Agente AI"
                    : (_isGameStageFocused ? "Controllo al giocatore (stage attivo)" : "Controllo al giocatore");
                SessionStateChanged?.Invoke();
            });
        }
        else
        {
            StatusText = mode == InputOwnershipMode.Agent
                ? "Controllo assegnato all'Agente AI"
                : (_isGameStageFocused ? "Controllo al giocatore (stage attivo)" : "Controllo al giocatore");
            SessionStateChanged?.Invoke();
        }
    }

    private void SyncInputStateToHost()
    {
        _controller.UpdateInputState(_inputMode, _isStudioForeground, _isGameStageFocused);

        void NotifyBadges()
        {
            OnPropertyChanged(nameof(IsGameStageFocused));
            OnPropertyChanged(nameof(IsStudioForeground));
            OnPropertyChanged(nameof(InputStatusBadge));
            OnPropertyChanged(nameof(HasInputStatusBadge));
            OnPropertyChanged(nameof(StageBorderHex));
            UpdateCommandStates();
        }

        if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
        {
            Application.Current.Dispatcher.Invoke(NotifyBadges);
        }
        else
        {
            NotifyBadges();
        }
    }

    private async Task SyncOwnershipToSensorAsync(InputOwnershipMode mode)
    {
        string? baseUrl = _controller.ActiveSensorBaseUrl;
        string? token = _controller.ActiveSensorToken;
        if (!IsSensorConnected || string.IsNullOrEmpty(baseUrl) || string.IsNullOrEmpty(token))
        {
            return;
        }

        var req = new VisionInputRequest
        {
            Channel = VisionConstants.ChannelPointer,
            Action = mode == InputOwnershipMode.Agent ? "isolate" : "release_isolation",
            HoldFrames = 1
        };

        try
        {
            _ = await _sensorClient.SendInputAsync(baseUrl, token, req).ConfigureAwait(false);
        }
        catch
        {
        }
    }

    public async Task CaptureScreenshotAsync()
    {
        if (!IsRunning)
        {
            return;
        }

        byte[] bytes = await CaptureLiveFrameBytesAsync();
        if (bytes.Length > 0)
        {
            bool uniform = false;
            try
            {
                uniform = PurePngDecoder.IsUniformColor(bytes);
            }
            catch
            {
            }

            string? savedPath = TrySaveSnapshotToTargetFolder(bytes, "frame");
            ApplyCapturedFrame(bytes, uniform, savedPath);
        }
        else
        {
            StatusText = "Acquisizione frame non riuscita";
        }
    }

    private string? TrySaveSnapshotToTargetFolder(byte[] pngBytes, string prefix)
    {
        try
        {
            string dir = VisionConfigPaths.ResolveScreenshotsDirectory(string.IsNullOrWhiteSpace(TargetName) ? "Session" : TargetName);
            Directory.CreateDirectory(dir);
            string fileName = $"{prefix}_{DateTime.UtcNow.ToString("yyyyMMdd_HHmmssfff", CultureInfo.InvariantCulture)}.png";
            string fullPath = Path.Combine(dir, fileName);
            File.WriteAllBytes(fullPath, pngBytes);
            return fullPath;
        }
        catch
        {
            return null;
        }
    }

    private void ApplyCapturedFrame(byte[] pngBytes, bool isUniform, string? savedFilePath = null)
    {
        _lastScreenshotBytes = pngBytes;
        _ringBuffer?.RecordFrame(pngBytes);
        IsUniformImage = isUniform;

        try
        {
            var bmp = LoadBitmapFromBytes(pngBytes);
            _lastScreenshotPixelWidth = bmp.PixelWidth > 0 ? bmp.PixelWidth : 1920;
            _lastScreenshotPixelHeight = bmp.PixelHeight > 0 ? bmp.PixelHeight : 1080;
            ScreenshotImage = bmp;
            HasScreenshot = true;

            string fileLabel = savedFilePath != null ? $" · {Path.GetFileName(savedFilePath)}" : string.Empty;
            LastCaptureCaption = $"{_lastScreenshotPixelWidth} × {_lastScreenshotPixelHeight}{fileLabel}";
            StatusText = $"Frame acquisito ({_lastScreenshotPixelWidth} × {_lastScreenshotPixelHeight})";
        }
        catch (Exception ex)
        {
            StatusText = $"Errore immagine: {ex.Message}";
        }
    }

    public async Task InspectSceneAsync()
    {
        string? baseUrl = _controller.ActiveSensorBaseUrl;
        string? token = _controller.ActiveSensorToken;

        if (!IsSensorConnected || string.IsNullOrEmpty(baseUrl) || string.IsNullOrEmpty(token))
        {
            SceneSummaryText = "Sensore non connesso.";
            return;
        }

        var sceneInfoResult = await _sensorClient.GetSceneInfoAsync(baseUrl, token);
        if (sceneInfoResult.IsSuccess)
        {
            var s = sceneInfoResult.Value;
            ActiveSceneBadge = s.ActiveSceneName;
        }

        string? filter = string.IsNullOrWhiteSpace(_sceneFilterText) ? null : _sceneFilterText.Trim();
        var graphResult = await _sensorClient.InspectSceneAsync(baseUrl, token, new SceneGraphQuery(NameFilter: filter));
        if (graphResult.IsSuccess)
        {
            var data = graphResult.Value;
            SceneCameras.Clear();
            foreach (var cam in data.Cameras)
            {
                SceneCameras.Add(SceneCameraItemViewModel.FromDto(cam));
            }

            SceneNodes.Clear();
            foreach (var node in data.Nodes)
            {
                SceneNodes.Add(SceneNodeItemViewModel.FromDto(node));
            }

            SceneSummaryText = $"{SceneNodes.Count} oggetti · {SceneCameras.Count} camere";
        }
        else
        {
            SceneSummaryText = graphResult.Error.Message;
        }
    }

    private void StartSensorMonitoring()
    {
        StopSensorMonitoring();
        _visionMonitorCts = new CancellationTokenSource();
        var ct = _visionMonitorCts.Token;

        _ = Task.Run(async () =>
        {
            string? baseUrl = _controller.ActiveSensorBaseUrl;
            string? token = _controller.ActiveSensorToken;
            if (string.IsNullOrEmpty(baseUrl) || string.IsNullOrEmpty(token))
            {
                return;
            }

            bool connected = false;
            for (int i = 0; i < 30 && !ct.IsCancellationRequested && IsRunning; i++)
            {
                await Task.Delay(1000, ct);

                var helloResult = await _sensorClient.GetHelloAsync(baseUrl, token, ct);
                if (helloResult.IsSuccess)
                {
                    await RefreshSensorTelemetryAsync(baseUrl, token, helloResult.Value, isInitialHandshake: true, includeSceneQuery: true, ct);
                    connected = true;
                    break;
                }
            }

            if (!connected && IsRunning)
            {
                Application.Current?.Dispatcher.Invoke(() =>
                {
                    VisionStatusText = "Finestra standard";
                });
            }

            int tick = 0;
            while (!ct.IsCancellationRequested && IsRunning)
            {
                await Task.Delay(4000, ct);
                if (ct.IsCancellationRequested || !IsRunning)
                {
                    break;
                }

                await RefreshControlsIfChangedOnDiskAsync();

                if (connected)
                {
                    tick++;
                    var helloResult = await _sensorClient.GetHelloAsync(baseUrl, token, ct);
                    if (helloResult.IsSuccess)
                    {
                        await RefreshSensorTelemetryAsync(baseUrl, token, helloResult.Value, isInitialHandshake: false, includeSceneQuery: (tick % 2) == 0, ct);
                    }
                }
            }
        }, ct);
    }

    private async Task RefreshSensorTelemetryAsync(
        string baseUrl,
        string token,
        VisionHelloDto hello,
        bool isInitialHandshake,
        bool includeSceneQuery,
        CancellationToken ct)
    {
        var capResult = await _sensorClient.GetCapabilitiesAsync(baseUrl, token, ct);
        var sceneResult = includeSceneQuery
            ? await _sensorClient.GetSceneInfoAsync(baseUrl, token, ct)
            : Primitives.Result.Fail<VisionSceneInfoDto, VisionError>(new VisionError("SKIPPED", "Skipped", string.Empty));

        List<string> capsList = new();

        if (capResult.IsSuccess)
        {
            capsList = capResult.Value.Capabilities.ToList();
        }

        int desiredInternalW = _selectedInternalResolution.Width;
        int desiredInternalH = _selectedInternalResolution.Height;
        bool needsSensorResolutionSync =
            hello.ScreenWidth <= 0 ||
            hello.ScreenHeight <= 0 ||
            Math.Abs(hello.ScreenWidth - desiredInternalW) > 2 ||
            Math.Abs(hello.ScreenHeight - desiredInternalH) > 2;

        if (!needsSensorResolutionSync)
        {
            _lastSyncedSensorWidth = hello.ScreenWidth;
            _lastSyncedSensorHeight = hello.ScreenHeight;
        }

        string sceneBadge = _activeSceneBadge;
        if (sceneResult.IsSuccess && !string.IsNullOrWhiteSpace(sceneResult.Value.ActiveSceneName))
        {
            sceneBadge = sceneResult.Value.ActiveSceneName;
        }

        string engineDesc = string.IsNullOrWhiteSpace(hello.EngineName)
            ? "Sensore"
            : $"{hello.EngineName} {hello.EngineVariant}".Trim();

        void UpdateUi()
        {
            _activeCapabilities = capsList;
            VisionStatusText = $"{engineDesc} · {hello.ScreenWidth}×{hello.ScreenHeight}";
            IsSensorConnected = true;
            ActiveSceneBadge = sceneBadge;

            if (isInitialHandshake)
            {
                SessionStateChanged?.Invoke();
                AddLog($"[SensorBridge] Connesso ({engineDesc} {hello.EngineVersion})");

                if (needsSensorResolutionSync)
                {
                    ScheduleDebouncedSensorResize(desiredInternalW, desiredInternalH, delayMs: 80);
                }
            }
        }

        if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
        {
            Application.Current.Dispatcher.Invoke(UpdateUi);
        }
        else
        {
            UpdateUi();
        }

        if (isInitialHandshake)
        {
            await SyncOwnershipToSensorAsync(_inputMode).ConfigureAwait(false);
        }
    }

    private void StopSensorMonitoring()
    {
        _visionMonitorCts?.Cancel();
        _visionMonitorCts?.Dispose();
        _visionMonitorCts = null;
    }

    private static BitmapImage LoadBitmapFromBytes(byte[] bytes)
    {
        var bitmap = new BitmapImage();
        using var ms = new MemoryStream(bytes);
        ms.Position = 0;
        bitmap.BeginInit();
        bitmap.CreateOptions = BitmapCreateOptions.PreservePixelFormat;
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = ms;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    private void OnControllerStatusChanged(string status)
    {
        if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
        {
            Application.Current.Dispatcher.Invoke(() => StatusText = status);
        }
        else
        {
            StatusText = status;
        }
    }

    private void OnControllerLogReceived(string log)
    {
        AddLog(log);
    }

    private void OnControllerProcessExited(int exitCode)
    {
        void HandleExit()
        {
            IsRunning = false;
            EmbeddingMode = "Inattivo";
            VisionStatusText = "Inattivo";
            ActiveSceneBadge = string.Empty;
            IsSensorConnected = false;
            InputMode = InputOwnershipMode.Human;
            _isGameStageFocused = false;
            SyncInputStateToHost();
            _activeCapabilities.Clear();
        }

        if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
        {
            Application.Current.Dispatcher.Invoke(HandleExit);
        }
        else
        {
            HandleExit();
        }
    }

    public void AddLog(string entry)
    {
        void Append()
        {
            var structured = StudioLogEntry.Create(entry, DateTime.Now);

            if (LogEntries.Count > 1000)
            {
                LogEntries.RemoveAt(0);
            }

            LogEntries.Add(structured.FullText);

            if (_allStructuredLogs.Count > 1000)
            {
                _allStructuredLogs.RemoveAt(0);
            }

            _allStructuredLogs.Add(structured);

            if (structured.MatchesFilter(_logSearchText, _onlyWarningsAndErrors))
            {
                if (FilteredLogEntries.Count > 1000)
                {
                    FilteredLogEntries.RemoveAt(0);
                }

                FilteredLogEntries.Add(structured);
            }
        }

        if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
        {
            Application.Current.Dispatcher.Invoke(Append);
        }
        else
        {
            Append();
        }
    }

    public async Task<byte[]> CaptureLiveFrameBytesAsync(CancellationToken ct = default)
    {
        if (!IsRunning)
        {
            return Array.Empty<byte>();
        }

        string? baseUrl = _controller.ActiveSensorBaseUrl;
        string? token = _controller.ActiveSensorToken;
        if (IsSensorConnected && !string.IsNullOrEmpty(baseUrl) && !string.IsNullOrEmpty(token))
        {
            var shot = await _sensorClient.CaptureScreenshotAsync(baseUrl, token, ct).ConfigureAwait(false);
            if (shot.IsSuccess && shot.Value.PngBytes.Length > 0)
            {
                _ringBuffer?.RecordFrame(shot.Value.PngBytes);
                return shot.Value.PngBytes;
            }
        }

        byte[] ext = await Task.Run(() => _controller.CaptureExternalScreenshot(), ct).ConfigureAwait(false);
        if (ext.Length > 0)
        {
            _ringBuffer?.RecordFrame(ext);
        }

        return ext;
    }

    public async Task<HumanTaskResult> ExecuteHumanTaskAsync(HumanTaskRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        TaskCompletionSource<HumanTaskResult> tcs;
        System.Diagnostics.Stopwatch sw;
        string activeId;
        bool isNewCard = false;
        string? incomingId = string.IsNullOrWhiteSpace(request.RequestId) ? null : request.RequestId.Trim();

        lock (_humanTaskLock)
        {
            if (incomingId != null &&
                _completedHumanTasks.TryGetValue(incomingId, out var completed))
            {
                _completedHumanTasks.Remove(incomingId);
                return completed;
            }

            if (incomingId != null &&
                string.Equals(incomingId, _activeHumanTaskId, StringComparison.Ordinal) &&
                _humanTaskTcs != null &&
                _humanTaskStopwatch != null)
            {
                activeId = incomingId;
                tcs = _humanTaskTcs;
                sw = _humanTaskStopwatch;
            }
            else
            {
                isNewCard = true;
                activeId = incomingId ?? Guid.NewGuid().ToString("N")[..12];
                CancelActiveHumanTaskLocked(HumanTaskOutcomeStatus.Cancelled);
                tcs = new TaskCompletionSource<HumanTaskResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                sw = System.Diagnostics.Stopwatch.StartNew();
                _activeHumanTaskId = activeId;
                _humanTaskStopwatch = sw;
                _humanTaskTcs = tcs;
                _humanTaskEvidence.Clear();
                _humanTaskAutoCaptureOnComplete = request.AutoCaptureOnComplete;
            }
        }

        if (isNewCard)
        {
            await SetInputModeAsync(InputOwnershipMode.Human, focusGameStageIfHuman: false).ConfigureAwait(false);

            void ActivateSidePanelRequest()
            {
                HumanTaskTitle = string.IsNullOrWhiteSpace(request.Title) ? "Verifica richiesta" : request.Title.Trim();
                HumanTaskInstructions = request.Instructions ?? string.Empty;
                HumanTaskChecklistText = request.Checklist != null && request.Checklist.Count > 0
                    ? string.Join("\n", request.Checklist.Select(c => "· " + c))
                    : string.Empty;
                FeedbackConfirmationText = string.Empty;
                OnPropertyChanged(nameof(AttachedFramesSummary));
                OnPropertyChanged(nameof(HasAttachedFrames));

                IsSidebarVisible = true;
                SelectedSidebarTabIndex = 0;
                IsHumanTaskActive = true;
                StatusText = $"In attesa di riscontro · {HumanTaskTitle}";
                AddLog($"[Sessione] Richiesta: {HumanTaskTitle} (premi F12 per screenshot rapidi)");
            }

            if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
            {
                Application.Current.Dispatcher.Invoke(ActivateSidePanelRequest);
            }
            else
            {
                ActivateSidePanelRequest();
            }
        }

        int waitChunkSec = Math.Clamp(request.TimeoutSeconds <= 0 ? 90 : request.TimeoutSeconds, 5, 90);
        try
        {
            return await tcs.Task.WaitAsync(TimeSpan.FromSeconds(waitChunkSec), ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return BuildWaitingHumanTaskSnapshot(activeId, sw);
        }
        catch (OperationCanceledException)
        {
            return BuildWaitingHumanTaskSnapshot(activeId, sw);
        }
    }

    private HumanTaskResult BuildWaitingHumanTaskSnapshot(string requestId, System.Diagnostics.Stopwatch sw)
    {
        List<byte[]> evidenceCopy;
        lock (_humanTaskLock)
        {
            evidenceCopy = new List<byte[]>(_humanTaskEvidence);
        }

        string? draftNotes = string.IsNullOrWhiteSpace(_humanTaskNotes) ? null : _humanTaskNotes.Trim();
        var tier = IsSensorConnected ? VisionTier.SensorBridge : (IsRunning ? VisionTier.BaseWindow : VisionTier.None);
        return new HumanTaskResult(HumanTaskOutcomeStatus.Waiting, draftNotes, evidenceCopy, tier, sw.ElapsedMilliseconds, requestId);
    }

    public async Task CaptureQuickScreenshotAsync()
    {
        if (!IsRunning || _isQuickScreenshotInFlight)
        {
            return;
        }

        _isQuickScreenshotInFlight = true;
        try
        {
            byte[] bytes = await CaptureLiveFrameBytesAsync().ConfigureAwait(true);
            if (bytes.Length == 0)
            {
                StatusText = "[F12] Impossibile acquisire lo screenshot";
                return;
            }

            bool attachToSession;
            int evidenceCount = 0;
            lock (_humanTaskLock)
            {
                attachToSession = _isHumanTaskActive && _humanTaskTcs != null;
                if (attachToSession)
                {
                    _humanTaskEvidence.Add(bytes);
                    evidenceCount = _humanTaskEvidence.Count;
                }
            }

            string prefix = attachToSession ? "evidence_f12" : "shot_f12";
            string? saved = TrySaveSnapshotToTargetFolder(bytes, prefix);
            if (attachToSession)
            {
                OnPropertyChanged(nameof(AttachedFramesSummary));
                OnPropertyChanged(nameof(HasAttachedFrames));
            }

            ApplyCapturedFrame(bytes, PurePngDecoder.IsUniformColor(bytes), saved);
            string fileLabel = saved != null ? Path.GetFileName(saved) : "frame";
            StatusText = attachToSession
                ? $"[F12] Frame #{evidenceCount} allegato · {fileLabel}"
                : $"[F12] Screenshot salvato · {fileLabel}";
            AddLog($"[F12] Screenshot catturato ({fileLabel})");
        }
        catch (Exception ex)
        {
            AddLog($"[F12] Errore screenshot: {ex.Message}");
        }
        finally
        {
            _isQuickScreenshotInFlight = false;
        }
    }

    public async Task CaptureHumanEvidenceSnapshotAsync()
    {
        byte[] bytes = await CaptureLiveFrameBytesAsync().ConfigureAwait(true);
        if (bytes.Length == 0)
        {
            StatusText = "Impossibile acquisire il frame";
            return;
        }

        lock (_humanTaskLock)
        {
            _humanTaskEvidence.Add(bytes);
        }

        OnPropertyChanged(nameof(AttachedFramesSummary));
        OnPropertyChanged(nameof(HasAttachedFrames));
        string? saved = TrySaveSnapshotToTargetFolder(bytes, "evidence");
        ApplyCapturedFrame(bytes, PurePngDecoder.IsUniformColor(bytes), saved);
        RequestFocusFeedbackInput?.Invoke();
    }

    public async Task SaveStandaloneNoteAsync()
    {
        string noteText = (HumanTaskNotes ?? string.Empty).Trim();
        string? savedFramePath = null;

        if (IsRunning)
        {
            byte[] bytes = await CaptureLiveFrameBytesAsync().ConfigureAwait(true);
            if (bytes.Length > 0)
            {
                savedFramePath = TrySaveSnapshotToTargetFolder(bytes, "feedback");
                ApplyCapturedFrame(bytes, PurePngDecoder.IsUniformColor(bytes), savedFramePath);
            }
        }

        if (!string.IsNullOrEmpty(noteText))
        {
            try
            {
                string dir = VisionConfigPaths.ResolveScreenshotsDirectory(string.IsNullOrWhiteSpace(TargetName) ? "Session" : TargetName);
                Directory.CreateDirectory(dir);
                string noteFile = Path.Combine(dir, "latest_user_feedback.txt");
                string header = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}] Target: {TargetName}" +
                                (savedFramePath != null ? $" | Frame: {savedFramePath}" : string.Empty);
                File.AppendAllText(noteFile, header + Environment.NewLine + noteText + Environment.NewLine + Environment.NewLine);
            }
            catch
            {
            }

            AddLog($"[Nota utente] {noteText}");
        }

        HumanTaskNotes = string.Empty;
        lock (_humanTaskLock)
        {
            _humanTaskEvidence.Clear();
        }

        OnPropertyChanged(nameof(AttachedFramesSummary));
        OnPropertyChanged(nameof(HasAttachedFrames));
        FeedbackConfirmationText = savedFramePath != null ? "Nota e frame salvati per l'agente" : "Nota salvata";
        StatusText = FeedbackConfirmationText;
    }

    public async Task SubmitFeedbackShortcutAsync()
    {
        if (IsHumanTaskActive)
        {
            await FinishHumanTaskAsync(HumanTaskOutcomeStatus.Completed);
        }
        else if (CanSaveStandaloneNote)
        {
            await SaveStandaloneNoteAsync();
        }
    }

    private async Task FinishHumanTaskAsync(HumanTaskOutcomeStatus outcome)
    {
        bool shouldCaptureFinal;
        lock (_humanTaskLock)
        {
            if (_humanTaskTcs == null)
            {
                IsHumanTaskActive = false;
                return;
            }

            shouldCaptureFinal = (_humanTaskAutoCaptureOnComplete || _humanTaskEvidence.Count == 0) && IsRunning;
        }

        if (shouldCaptureFinal)
        {
            byte[] finalShot = await CaptureLiveFrameBytesAsync().ConfigureAwait(true);
            if (finalShot.Length > 0)
            {
                lock (_humanTaskLock)
                {
                    _humanTaskEvidence.Add(finalShot);
                }

                ApplyCapturedFrame(finalShot, PurePngDecoder.IsUniformColor(finalShot));
            }
        }

        string? notes = string.IsNullOrWhiteSpace(HumanTaskNotes) ? null : HumanTaskNotes.Trim();
        TaskCompletionSource<HumanTaskResult>? activeTcs;
        HumanTaskResult result;

        lock (_humanTaskLock)
        {
            activeTcs = _humanTaskTcs;
            if (activeTcs == null)
            {
                IsHumanTaskActive = false;
                return;
            }

            string? taskId = _activeHumanTaskId;
            long elapsedMs = _humanTaskStopwatch?.ElapsedMilliseconds ?? 0;
            var collected = new List<byte[]>(_humanTaskEvidence);
            var tier = IsSensorConnected ? VisionTier.SensorBridge : (IsRunning ? VisionTier.BaseWindow : VisionTier.None);

            result = new HumanTaskResult(outcome, notes, collected, tier, elapsedMs, taskId);
            if (!string.IsNullOrWhiteSpace(taskId))
            {
                StoreCompletedHumanTaskLocked(taskId, result);
            }

            _humanTaskTcs = null;
            _activeHumanTaskId = null;
            _humanTaskStopwatch = null;
            _humanTaskEvidence.Clear();
        }

        IsHumanTaskActive = false;
        HumanTaskNotes = string.Empty;
        OnPropertyChanged(nameof(AttachedFramesSummary));
        OnPropertyChanged(nameof(HasAttachedFrames));

        FeedbackConfirmationText = outcome == HumanTaskOutcomeStatus.Completed
            ? "Risposta inviata all'agente"
            : "Segnalazione inviata all'agente";
        StatusText = FeedbackConfirmationText;
        AddLog($"[Sessione] Risposta inviata ({outcome}){(notes != null ? $": {notes}" : string.Empty)}");

        activeTcs.TrySetResult(result);
        await SetInputModeAsync(InputOwnershipMode.Agent, focusGameStageIfHuman: false).ConfigureAwait(false);
    }

    private void CancelActiveHumanTask(HumanTaskOutcomeStatus reason)
    {
        lock (_humanTaskLock)
        {
            CancelActiveHumanTaskLocked(reason);
        }
    }

    private void CancelActiveHumanTaskLocked(HumanTaskOutcomeStatus reason)
    {
        var existing = _humanTaskTcs;
        if (existing != null)
        {
            string? draft = string.IsNullOrWhiteSpace(_humanTaskNotes) ? null : _humanTaskNotes.Trim();
            string? taskId = _activeHumanTaskId;
            long elapsedMs = _humanTaskStopwatch?.ElapsedMilliseconds ?? 0;
            var tier = IsSensorConnected ? VisionTier.SensorBridge : (IsRunning ? VisionTier.BaseWindow : VisionTier.None);
            var res = new HumanTaskResult(reason, draft, new List<byte[]>(_humanTaskEvidence), tier, elapsedMs, taskId);
            if (!string.IsNullOrWhiteSpace(taskId))
            {
                StoreCompletedHumanTaskLocked(taskId, res);
            }

            _humanTaskTcs = null;
            _activeHumanTaskId = null;
            _humanTaskStopwatch = null;
            _humanTaskEvidence.Clear();
            IsHumanTaskActive = false;
            existing.TrySetResult(res);
        }
    }

    private void StoreCompletedHumanTaskLocked(string taskId, HumanTaskResult result)
    {
        _completedHumanTasks[taskId] = result;
        _completedHumanTaskOrder.Add(taskId);
        while (_completedHumanTaskOrder.Count > 16)
        {
            string oldest = _completedHumanTaskOrder[0];
            _completedHumanTaskOrder.RemoveAt(0);
            _completedHumanTasks.Remove(oldest);
        }
    }

    public async Task<VisualReviewResult> ExecuteVisualReviewAsync(VisualReviewRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        TaskCompletionSource<VisualReviewResult> tcs;
        System.Diagnostics.Stopwatch sw;
        string reviewId;
        bool isNewCard = false;
        string? incomingId = string.IsNullOrWhiteSpace(request.ReviewId) ? null : request.ReviewId.Trim();

        lock (_visualReviewLock)
        {
            if (incomingId != null &&
                _completedVisualReviews.TryGetValue(incomingId, out var completed))
            {
                _completedVisualReviews.Remove(incomingId);
                return completed;
            }

            if (incomingId != null &&
                string.Equals(incomingId, _activeVisualReviewId, StringComparison.Ordinal) &&
                _visualReviewTcs != null &&
                _visualReviewStopwatch != null)
            {
                reviewId = incomingId;
                tcs = _visualReviewTcs;
                sw = _visualReviewStopwatch;
            }
            else
            {
                isNewCard = true;
                reviewId = incomingId ?? Guid.NewGuid().ToString("N")[..12];
                CancelActiveVisualReviewLocked(VisualReviewOutcomeStatus.Cancelled);
                tcs = new TaskCompletionSource<VisualReviewResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                sw = System.Diagnostics.Stopwatch.StartNew();
                _activeVisualReviewId = reviewId;
                _visualReviewStopwatch = sw;
                _visualReviewTcs = tcs;
            }
        }

        if (isNewCard)
        {
            void ActivateReviewCard()
            {
                VisualReviewTitle = string.IsNullOrWhiteSpace(request.Title) ? "Revisione Asset" : request.Title.Trim();
                VisualReviewInstructions = request.Instructions ?? string.Empty;
                VisualReviewSummaryText = request.SummaryLines != null && request.SummaryLines.Count > 0
                    ? string.Join("\n", request.SummaryLines)
                    : string.Empty;
                VisualReviewNotes = string.Empty;
                VisualReviewPreviewImage = request.PreviewImagePng.Length > 0
                    ? LoadBitmapFromBytes(request.PreviewImagePng)
                    : null;

                VisualReviewChoices.Clear();
                foreach (var c in request.Choices)
                {
                    VisualReviewChoices.Add(new VisualReviewChoiceItemViewModel(c.Id, c.Label, c.IsPrimary, c.IsDestructive));
                }

                IsSidebarVisible = true;
                SelectedSidebarTabIndex = 0;
                IsVisualReviewActive = true;
                StatusText = $"Revisione asset · {VisualReviewTitle}";
                AddLog($"[Sessione] Revisione asset: {VisualReviewTitle}");
            }

            if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
            {
                Application.Current.Dispatcher.Invoke(ActivateReviewCard);
            }
            else
            {
                ActivateReviewCard();
            }
        }

        int waitChunkSec = Math.Clamp(request.TimeoutSeconds <= 0 ? 90 : request.TimeoutSeconds, 5, 90);
        try
        {
            return await tcs.Task.WaitAsync(TimeSpan.FromSeconds(waitChunkSec), ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            string? draftNotes = string.IsNullOrWhiteSpace(_visualReviewNotes) ? null : _visualReviewNotes.Trim();
            return new VisualReviewResult(VisualReviewOutcomeStatus.Waiting, null, null, draftNotes, sw.ElapsedMilliseconds, reviewId);
        }
        catch (OperationCanceledException)
        {
            string? draftNotes = string.IsNullOrWhiteSpace(_visualReviewNotes) ? null : _visualReviewNotes.Trim();
            return new VisualReviewResult(VisualReviewOutcomeStatus.Waiting, null, null, draftNotes, sw.ElapsedMilliseconds, reviewId);
        }
    }

    private void CompleteVisualReview(string choiceId)
    {
        var choice = VisualReviewChoices.FirstOrDefault(c => string.Equals(c.Id, choiceId, StringComparison.OrdinalIgnoreCase));
        string? notes = string.IsNullOrWhiteSpace(VisualReviewNotes) ? null : VisualReviewNotes.Trim();

        TaskCompletionSource<VisualReviewResult>? activeTcs;
        VisualReviewResult result;
        lock (_visualReviewLock)
        {
            activeTcs = _visualReviewTcs;
            if (activeTcs == null)
            {
                IsVisualReviewActive = false;
                return;
            }

            string? reviewId = _activeVisualReviewId;
            long elapsedMs = _visualReviewStopwatch?.ElapsedMilliseconds ?? 0;
            result = new VisualReviewResult(
                VisualReviewOutcomeStatus.Selected,
                choice?.Id ?? choiceId,
                choice?.Label ?? choiceId,
                notes,
                elapsedMs,
                reviewId);

            if (!string.IsNullOrWhiteSpace(reviewId))
            {
                StoreCompletedVisualReviewLocked(reviewId, result);
            }

            _visualReviewTcs = null;
            _activeVisualReviewId = null;
            _visualReviewStopwatch = null;
        }

        IsVisualReviewActive = false;
        VisualReviewNotes = string.Empty;
        FeedbackConfirmationText = $"Scelta inviata: {choice?.Label ?? choiceId}";
        StatusText = FeedbackConfirmationText;
        AddLog($"[Sessione] Revisione asset completata ({choice?.Label ?? choiceId}){(notes != null ? $": {notes}" : string.Empty)}");

        activeTcs.TrySetResult(result);
    }

    private void CancelActiveVisualReview(VisualReviewOutcomeStatus reason)
    {
        lock (_visualReviewLock)
        {
            CancelActiveVisualReviewLocked(reason);
        }
    }

    private void CancelActiveVisualReviewLocked(VisualReviewOutcomeStatus reason)
    {
        var existing = _visualReviewTcs;
        if (existing != null)
        {
            string? draft = string.IsNullOrWhiteSpace(_visualReviewNotes) ? null : _visualReviewNotes.Trim();
            string? reviewId = _activeVisualReviewId;
            long elapsedMs = _visualReviewStopwatch?.ElapsedMilliseconds ?? 0;
            var result = new VisualReviewResult(reason, null, null, draft, elapsedMs, reviewId);
            if (!string.IsNullOrWhiteSpace(reviewId))
            {
                StoreCompletedVisualReviewLocked(reviewId, result);
            }

            _visualReviewTcs = null;
            _activeVisualReviewId = null;
            _visualReviewStopwatch = null;
            IsVisualReviewActive = false;
            existing.TrySetResult(result);
        }
    }

    private void StoreCompletedVisualReviewLocked(string reviewId, VisualReviewResult result)
    {
        _completedVisualReviews[reviewId] = result;
        _completedVisualReviewOrder.Add(reviewId);
        while (_completedVisualReviewOrder.Count > 16)
        {
            string oldest = _completedVisualReviewOrder[0];
            _completedVisualReviewOrder.RemoveAt(0);
            _completedVisualReviews.Remove(oldest);
        }
    }

    public async Task<ClipCaptureResult?> CaptureClipDataAsync(ClipCaptureRequest request, CancellationToken ct = default)
    {
        if (!IsRunning)
        {
            return null;
        }

        int frameCount = Math.Clamp(request.FrameCount <= 0 ? 6 : request.FrameCount, 2, 9);
        int durationMs = Math.Clamp(request.DurationMs <= 0 ? 3000 : request.DurationMs, 400, 10000);
        IReadOnlyList<ClipFrameEntry> frames = Array.Empty<ClipFrameEntry>();

        if (request.Mode == ClipCaptureMode.RecentHistory && _ringBuffer != null)
        {
            frames = _ringBuffer.SampleRecentFrames(durationMs, frameCount);
        }

        if (frames.Count < 2)
        {
            var liveFrames = new List<ClipFrameEntry>(frameCount);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            int stepDelay = Math.Max(80, durationMs / Math.Max(1, frameCount - 1));

            for (int i = 0; i < frameCount && !ct.IsCancellationRequested; i++)
            {
                if (i > 0)
                {
                    await Task.Delay(stepDelay, ct).ConfigureAwait(false);
                }

                byte[] png = await CaptureLiveFrameBytesAsync(ct).ConfigureAwait(false);
                if (png.Length > 0)
                {
                    long ms = sw.ElapsedMilliseconds;
                    string label = string.Create(CultureInfo.InvariantCulture, $"#{i + 1} +{ms / 1000.0:0.0}S");
                    liveFrames.Add(new ClipFrameEntry(png, ms, label));
                }
            }

            frames = liveFrames;
        }

        if (frames.Count == 0)
        {
            return null;
        }

        int cols = frames.Count <= 4 ? 2 : 3;
        var labeled = frames.Select(f => (f.PngBytes, f.Label)).ToList();
        byte[] sheetPng = PurePngContactSheetBuilder.BuildContactSheet(labeled, out int sheetW, out int sheetH, maxTileWidth: 480, columns: cols);
        if (sheetPng.Length == 0)
        {
            return null;
        }

        long spanMs = frames.Count >= 2 ? Math.Abs(frames[^1].OffsetMs - frames[0].OffsetMs) : 0;
        var tier = IsSensorConnected ? VisionTier.SensorBridge : VisionTier.BaseWindow;
        return new ClipCaptureResult(sheetPng, frames, cols, sheetW, sheetH, tier, spanMs);
    }

    public async Task CaptureRecentClipPreviewAsync()
    {
        if (!IsRunning)
        {
            return;
        }

        var clip = await CaptureClipDataAsync(new ClipCaptureRequest(ClipCaptureMode.RecentHistory, DurationMs: 3000, FrameCount: 6));
        if (clip != null && clip.ContactSheetPng.Length > 0)
        {
            string? savedPath = TrySaveSnapshotToTargetFolder(clip.ContactSheetPng, "clip");
            var bmp = LoadBitmapFromBytes(clip.ContactSheetPng);
            ScreenshotImage = bmp;
            HasScreenshot = true;
            string suffix = savedPath != null ? $" · {Path.GetFileName(savedPath)}" : string.Empty;
            LastCaptureCaption = $"Sequenza {clip.Frames.Count} frame ({clip.SpanMs / 1000.0:F1}s){suffix}";
            StatusText = LastCaptureCaption;
        }
        else
        {
            StatusText = "Impossibile generare la sequenza";
        }
    }

    public void ClearLogs()
    {
        void ClearCore()
        {
            LogEntries.Clear();
            _allStructuredLogs.Clear();
            FilteredLogEntries.Clear();
        }

        if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
        {
            Application.Current.Dispatcher.Invoke(ClearCore);
        }
        else
        {
            ClearCore();
        }
    }

    public void RebuildFilteredLogs()
    {
        void RebuildCore()
        {
            FilteredLogEntries.Clear();
            foreach (var item in _allStructuredLogs)
            {
                if (item.MatchesFilter(_logSearchText, _onlyWarningsAndErrors))
                {
                    FilteredLogEntries.Add(item);
                }
            }
        }

        if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
        {
            Application.Current.Dispatcher.Invoke(RebuildCore);
        }
        else
        {
            RebuildCore();
        }
    }

    private void CopyLogsToClipboard()
    {
        try
        {
            var sb = new StringBuilder();
            foreach (var item in FilteredLogEntries)
            {
                sb.AppendLine(item.FullText);
            }

            Clipboard.SetText(sb.ToString());
            StatusText = $"Copiate {FilteredLogEntries.Count} righe negli appunti";
        }
        catch (Exception ex)
        {
            StatusText = $"Errore copia: {ex.Message}";
        }
    }

    private static void UpdateCommandStates()
    {
        RelayCommand.RaiseCanExecuteChanged();
    }

    public void Dispose()
    {
        StopSensorMonitoring();
        CancelSensorResizeDebounce();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
