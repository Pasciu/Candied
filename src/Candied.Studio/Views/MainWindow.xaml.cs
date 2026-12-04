using System;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Candied.Studio.Native;
using Candied.Studio.Services;
using Candied.Studio.ViewModels;
using Candied.Vision.Hosting;

namespace Candied.Studio.Views;

public partial class MainWindow : Window
{
    private readonly MainWindowViewModel _viewModel;
    private readonly CtrlAltReleaseChordDetector _releaseChordDetector = new();
    private readonly ScreenshotHotkeyDetector _screenshotHotkeyDetector = new();
    private readonly DispatcherTimer _releaseChordTimer;
    private bool _logScrollPending;

    public MainWindow(MainWindowViewModel viewModel)
    {
        InitializeComponent();

        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        DataContext = _viewModel;

        _viewModel.GetContainerHwndFunc = () =>
        {
            if (GameHwndHost.ContainerHwnd == IntPtr.Zero)
            {
                UpdateLayout();
            }

            return GameHwndHost.ContainerHwnd;
        };

        _viewModel.GetContainerPixelSizeFunc = () =>
        {
            UpdateStageViewportSize();
            UpdateLayout();
            return GameHwndHost.GetCurrentPixelSize();
        };

        _viewModel.ViewportPresetChanged += OnViewportPresetOrSidebarChanged;
        _viewModel.RequestFocusFeedbackInput += FocusFeedbackNotesBox;
        _viewModel.RequestGameStageFocusChange += OnRequestGameStageFocusChange;

        GameHwndHost.IsAgentModeFunc = () => _viewModel.IsAgentMode;
        GameHwndHost.HostResized += (pxW, pxH) => _viewModel.OnHostResized(pxW, pxH);
        GameHwndHost.HostClicked += () =>
        {
            if (_viewModel.IsAgentMode)
            {
                return;
            }

            Keyboard.ClearFocus();
            _viewModel.SetGameStageFocused(true);
            FocusGameWindow();
        };

        _releaseChordTimer = new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(30)
        };
        _releaseChordTimer.Tick += OnReleaseChordTimerTick;
        _releaseChordTimer.Start();

        Activated += (_, _) => _viewModel.SetStudioForeground(true);
        Deactivated += (_, _) =>
        {
            _releaseChordDetector.Reset();
            _screenshotHotkeyDetector.Reset();
            _viewModel.SetStudioForeground(false);
            ReleaseGameFocusToStudio();
        };

        // Reclaim Win32 keyboard focus from any embedded WS_CHILD window whenever the user clicks a WPF TextBox!
        AddHandler(UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(OnAnyPreviewMouseLeftButtonDown), handledEventsToo: true);

        if (_viewModel.FilteredLogEntries is INotifyCollectionChanged notifyCollection)
        {
            notifyCollection.CollectionChanged += (_, _) =>
            {
                if (_logScrollPending)
                {
                    return;
                }

                _logScrollPending = true;
                Dispatcher.BeginInvoke(
                    System.Windows.Threading.DispatcherPriority.Background,
                    new Action(() =>
                    {
                        _logScrollPending = false;
                        try
                        {
                            if (LogsList.Items.Count > 0)
                            {
                                LogsList.ScrollIntoView(LogsList.Items[^1]);
                            }
                        }
                        catch
                        {
                        }
                    }));
            };
        }

        SourceInitialized += OnWindowSourceInitialized;
        Loaded += (_, _) =>
        {
            EnsureVisibleAndActive();
            UpdateStageViewportSize();
        };
        Closed += OnWindowClosed;
    }

    private void OnWindowSourceInitialized(object? sender, EventArgs e)
    {
        var helper = new WindowInteropHelper(this);
        if (helper.Handle != IntPtr.Zero)
        {
            Win32Native.ApplyDarkWindowChrome(helper.Handle);
            var source = HwndSource.FromHwnd(helper.Handle);
            source?.AddHook(WindowMessageHook);
        }
    }

    private IntPtr WindowMessageHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32Native.WM_ENTERSIZEMOVE)
        {
            _viewModel.SetUserResizing(true);
        }
        else if (msg == Win32Native.WM_EXITSIZEMOVE)
        {
            _viewModel.SetUserResizing(false);
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render, new Action(UpdateStageViewportSize));
        }

        return IntPtr.Zero;
    }

    private void OnAnyPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep)
        {
            if (_viewModel.IsGameStageFocused)
            {
                _viewModel.SetGameStageFocused(false);
                ReleaseGameFocusToStudio();
            }

            if (FindAncestorTextBox(dep) is TextBox textBox)
            {
                ReclaimWpfKeyboardFocus(textBox);
            }
        }
    }

    private void OnRequestGameStageFocusChange(bool shouldFocusGame)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OnRequestGameStageFocusChange(shouldFocusGame)));
            return;
        }

        if (shouldFocusGame)
        {
            FocusGameWindow();
        }
        else
        {
            ReleaseGameFocusToStudio();
        }
    }

    private void FocusGameWindow()
    {
        IntPtr studioHwnd = new WindowInteropHelper(this).Handle;
        IntPtr childHwnd = _viewModel.EmbeddedTargetHwnd;
        if (childHwnd != IntPtr.Zero)
        {
            Win32Native.FocusEmbeddedChildWindow(studioHwnd, childHwnd);
        }
    }

    private void ReleaseGameFocusToStudio()
    {
        IntPtr studioHwnd = new WindowInteropHelper(this).Handle;
        IntPtr childHwnd = _viewModel.EmbeddedTargetHwnd;
        Win32Native.ReleaseGameFocusToStudio(studioHwnd, childHwnd, _viewModel.IsAgentMode);
    }

    private void OnReleaseChordTimerTick(object? sender, EventArgs e)
    {
        if (_viewModel.IsRunning && _viewModel.IsStudioForeground)
        {
            bool f12Down = Win32Native.IsKeyPressedAsync(Win32Native.VK_F12);
            if (_screenshotHotkeyDetector.Update(f12Down, Environment.TickCount64))
            {
                _ = _viewModel.CaptureQuickScreenshotAsync();
            }
        }
        else
        {
            _screenshotHotkeyDetector.Reset();
        }

        if (!_viewModel.IsRunning || !_viewModel.IsHumanMode || !_viewModel.IsGameStageFocused || !_viewModel.IsStudioForeground)
        {
            _releaseChordDetector.Reset();
            return;
        }

        bool leftCtrl = Win32Native.IsKeyPressedAsync(Win32Native.VK_LCONTROL);
        bool leftAlt = Win32Native.IsKeyPressedAsync(Win32Native.VK_LMENU);
        bool rightAlt = Win32Native.IsKeyPressedAsync(Win32Native.VK_RMENU);
        bool otherKey = Win32Native.IsAnyNonCtrlAltKeyPressedAsync();

        if (_releaseChordDetector.Update(leftCtrl, leftAlt, rightAlt, otherKey))
        {
            _viewModel.SetGameStageFocused(false);
            ReleaseGameFocusToStudio();
            _viewModel.StatusText = "Cursore liberato verso Candied Studio (clicca sul gioco per rientrare)";
        }
    }

    private static TextBox? FindAncestorTextBox(DependencyObject? current)
    {
        while (current != null)
        {
            if (current is TextBox tb)
            {
                return tb;
            }

            current = current is Visual ? VisualTreeHelper.GetParent(current) : null;
        }

        return null;
    }

    private void ReclaimWpfKeyboardFocus(TextBox textBox)
    {
        var helper = new WindowInteropHelper(this);
        if (helper.Handle != IntPtr.Zero)
        {
            _ = Win32Native.SetFocus(helper.Handle);
        }

        Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Input,
            new Action(() =>
            {
                textBox.Focus();
                Keyboard.Focus(textBox);
            }));
    }

    private void FocusFeedbackNotesBox()
    {
        ReclaimWpfKeyboardFocus(FeedbackNotesTextBox);
    }

    private async void OnFeedbackTextBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            e.Handled = true;
            await _viewModel.SubmitFeedbackShortcutAsync();
        }
    }

    private async void OnNewControlBindingKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _viewModel.CanAddControlAction)
        {
            e.Handled = true;
            await _viewModel.AddCustomControlActionAsync();
        }
    }

    private void OnSplitterDragStarted(object sender, DragStartedEventArgs e)
    {
        _viewModel.SetUserResizing(true);
    }

    private void OnSplitterDragCompleted(object sender, DragCompletedEventArgs e)
    {
        _viewModel.SetUserResizing(false);
        UpdateStageViewportSize();
    }

    private void OnViewportPresetOrSidebarChanged()
    {
        SidebarColumn.Width = _viewModel.IsSidebarVisible
            ? new GridLength(310)
            : new GridLength(0);

        UpdateLayout();
        UpdateStageViewportSize();
    }

    private void OnStageContainerSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateStageViewportSize();
    }

    private void UpdateStageViewportSize()
    {
        if (StageContainer.ActualWidth <= 0 || StageContainer.ActualHeight <= 0)
        {
            return;
        }

        var dpi = VisualTreeHelper.GetDpi(this);
        string presetKey = _viewModel.SelectedViewportPreset?.Key ?? "auto_16_9";
        int internalW = _viewModel.SelectedInternalResolution?.Width ?? ViewportCalculator.ReferenceDesignWidth;
        int internalH = _viewModel.SelectedInternalResolution?.Height ?? ViewportCalculator.ReferenceDesignHeight;
        bool isFill = string.Equals(presetKey, "fill", StringComparison.OrdinalIgnoreCase);

        double padDip = isFill ? 0.0 : 16.0;
        double availDipW = Math.Max(64.0, StageContainer.ActualWidth - padDip);
        double availDipH = Math.Max(64.0, StageContainer.ActualHeight - padDip);

        var (dipW, dipH, pxW, pxH) = ViewportCalculator.CalculateStageViewport(
            availDipW,
            availDipH,
            dpi.DpiScaleX,
            dpi.DpiScaleY,
            presetKey,
            internalW,
            internalH);

        // Snap DIP dimensions strictly onto the physical device pixel grid so WPF never leaves 1px fractional edges!
        double snappedDipW = pxW / dpi.DpiScaleX;
        double snappedDipH = pxH / dpi.DpiScaleY;

        GameBezelBorder.Width = snappedDipW;
        GameBezelBorder.Height = snappedDipH;

        // TargetHwndHost.OnWindowPositionChanged automatically fires HostResized(actualClientW, actualClientH)
        // on the WPF Arrange pass immediately after GameBezelBorder resizes.
        if (!_viewModel.IsRunning)
        {
            _viewModel.OnHostResized(pxW, pxH);
        }
    }

    public void EnsureVisibleAndActive()
    {
        try
        {
            if (WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
            }

            var workArea = SystemParameters.WorkArea;
            if (Width > workArea.Width)
            {
                Width = Math.Max(MinWidth, workArea.Width - 40);
            }

            if (Height > workArea.Height)
            {
                Height = Math.Max(MinHeight, workArea.Height - 40);
            }

            if (double.IsNaN(Left) || Left < workArea.Left || Left + Width > workArea.Right)
            {
                Left = Math.Max(workArea.Left, Math.Min(Left, workArea.Right - Width));
                if (double.IsNaN(Left))
                {
                    Left = workArea.Left + Math.Max(0, (workArea.Width - Width) / 2);
                }
            }

            if (double.IsNaN(Top) || Top < workArea.Top || Top + Height > workArea.Bottom)
            {
                Top = Math.Max(workArea.Top, Math.Min(Top, workArea.Bottom - Height));
                if (double.IsNaN(Top))
                {
                    Top = workArea.Top + Math.Max(0, (workArea.Height - Height) / 2);
                }
            }

            var helper = new WindowInteropHelper(this);
            IntPtr hwnd = helper.EnsureHandle();
            Win32Native.ApplyDarkWindowChrome(hwnd);

            Win32Native.ShowWindow(hwnd, Win32Native.SW_SHOWNORMAL);
            Win32Native.ShowWindow(hwnd, Win32Native.SW_RESTORE);

            Win32Native.SetWindowPos(
                hwnd,
                Win32Native.HWND_TOP,
                0,
                0,
                0,
                0,
                Win32Native.SWP_NOMOVE | Win32Native.SWP_NOSIZE | Win32Native.SWP_SHOWWINDOW | Win32Native.SWP_FRAMECHANGED);

            Visibility = Visibility.Visible;
            Show();
            Activate();
            Win32Native.SetForegroundWindow(hwnd);
        }
        catch (Exception ex)
        {
            StudioLogger.Error($"EnsureVisibleAndActive encountered an error: {ex.Message}", ex);
        }
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _releaseChordTimer.Stop();
        _ = _viewModel.StopTargetAsync();
    }
}
