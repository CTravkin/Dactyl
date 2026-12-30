using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Dactyl.Services;
using Dactyl.ViewModels;

namespace Dactyl;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;

    public MainWindow() : this(ThemeService.LoadSettings())
    {
    }

    public MainWindow(AppSettings settings, Action<AppSettings>? save = null)
    {
        Strings.Apply(settings.Language);
        InitializeComponent();
        _vm = new MainViewModel(settings, mode => ThemeService.ApplyTheme(mode, this), save);
        DataContext = _vm;
        _vm.InView = IsInView;

        _vm.Logs.CollectionChanged += OnLogsChanged;

        SourceInitialized += (_, _) =>
            ThemeService.ApplyWindowTitleBarTheme(this, ThemeService.ResolveIsLight(_vm.ThemeMode));

        // Windows can stop the idle service while the overview is open.
        var statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        void UpdateStatus()
        {
            if (_vm.TestingTouch) _vm.RefreshServiceStatus();
            if (_vm.IsIdle)
            {
                _vm.RefreshServiceStatus();
                _vm.RefreshSensorStatus();
            }
        }
        statusTimer.Tick += async (_, _) =>
        {
            if (OwnedWindows.Count > 0) return;
            UpdateStatus();
            await _vm.CheckReaderPresenceAsync();
        };
        Activated += (_, _) =>
        {
            UpdateStatus();
            if (!_closeRequested) _vm.SetFocused(true);
        };
        Deactivated += (_, _) => _vm.SetFocused(false);
        // The native frame can be resized while Windows creates the title bar.
        var initialHeight = Height;
        ContentRendered += RestoreInitialHeight;
        void RestoreInitialHeight(object? sender, EventArgs args)
        {
            ContentRendered -= RestoreInitialHeight;
            if (WindowState == WindowState.Normal && Height < initialHeight && SystemParameters.WorkArea.Height >= initialHeight)
                Height = initialHeight;
        }

        Loaded += async (_, _) =>
        {
            statusTimer.Start();
            await _vm.RefreshAllAsync();
        };
        Closed += (_, _) =>
        {
            statusTimer.Stop();
            _vm.StopPolling();
        };
        Closing += (_, e) =>
        {
            _vm.SetFocused(false);
            if (_vm.IsIdle && !_vm.IsIdentifying) return;
            e.Cancel = true;
            _closeRequested = true;
        };
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.IsLogPage)) QueueLogScroll();
            if (!_closeRequested || !_vm.IsIdle || _vm.IsIdentifying) return;
            _closeRequested = false;
            Dispatcher.BeginInvoke(Close);
        };
    }

    private void OnSensorPanelVisibility(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false)
        {
            SensorHeader.IsChecked = false;
            SensorDetails.ScrollToTop();
        }
    }

    private bool IsInView(MainViewModel.Area area)
    {
        if (area == MainViewModel.Area.Service && _vm.IsFingersPage)
            return Fingers.IsVisible && WindowState != WindowState.Minimized;
        if (area == MainViewModel.Area.Sensor && _vm.IsResetPage)
            return ScannerStatus.IsVisible && WindowState != WindowState.Minimized;
        var viewport = _vm.IsResetPage && area == MainViewModel.Area.Driver ? MaintenanceScroll : OverviewScroll;
        FrameworkElement target = area switch
        {
            MainViewModel.Area.Service => ServiceBadge,
            MainViewModel.Area.Sensor => SensorMessage,
            MainViewModel.Area.Driver => _vm.IsResetPage ? ScannerDriverPanel : DriverPanel,
            _ => HelloCount
        };
        if (!target.IsVisible || WindowState == WindowState.Minimized) return false;
        var bounds = target.TransformToAncestor(viewport).TransformBounds(new Rect(target.RenderSize));
        return bounds.Top >= 0 && bounds.Bottom <= viewport.ActualHeight;
    }

    private bool _closeRequested;

    private void OnLogsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (!_vm.IsLogPage || e.Action != NotifyCollectionChangedAction.Add) return;
        // Follow new events only while the user is already at the end of the log.
        if (LogList.Template?.FindName("PART_ScrollViewer", LogList) is ScrollViewer viewport &&
            viewport.ScrollableHeight - viewport.VerticalOffset > 0.5) return;
        QueueLogScroll();
    }

    private bool _logScrollQueued;

    private void QueueLogScroll()
    {
        if (!_vm.IsLogPage || _logScrollQueued) return;
        _logScrollQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            _logScrollQueued = false;
            if (_vm.IsLogPage && LogList.Items.Count > 0 &&
                LogList.Template.FindName("PART_ScrollViewer", LogList) is ScrollViewer viewport)
                viewport.ScrollToBottom();
        });
    }
}
