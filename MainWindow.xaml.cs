using System.Collections.Specialized;
using System.Windows;
using System.Windows.Threading;
using BioKeyReset.Services;
using BioKeyReset.ViewModels;

namespace BioKeyReset;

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
            if (_vm.IsIdle && _vm.IsOverviewPage && WindowState != WindowState.Minimized)
                _vm.RefreshServiceStatus();
        }
        statusTimer.Tick += (_, _) => UpdateStatus();
        Activated += (_, _) => UpdateStatus();
        Loaded += async (_, _) =>
        {
            statusTimer.Start();
            await _vm.RefreshAllAsync();
        };
        Closed += (_, _) => statusTimer.Stop();
        Closing += (_, e) =>
        {
            if (_vm.IsIdle) return;
            e.Cancel = true;
            _closeRequested = true;
            _vm.CancelIdentify();
        };
        _vm.PropertyChanged += (_, _) =>
        {
            if (!_closeRequested || !_vm.IsIdle) return;
            _closeRequested = false;
            Dispatcher.BeginInvoke(Close);
        };
    }

    private bool IsInView(MainViewModel.Area area)
    {
        FrameworkElement target = area switch
        {
            MainViewModel.Area.Service => ServiceBadge,
            MainViewModel.Area.Sensor => SensorMessage,
            MainViewModel.Area.Driver => DriverPanel,
            _ => HelloCount
        };
        if (!target.IsVisible || WindowState == WindowState.Minimized) return false;
        var bounds = target.TransformToAncestor(OverviewScroll).TransformBounds(new Rect(target.RenderSize));
        return bounds.Top >= 0 && bounds.Bottom <= OverviewScroll.ActualHeight;
    }

    private bool _closeRequested;

    private void OnLogsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                if (LogList.Items.Count > 0)
                {
                    LogList.ScrollIntoView(LogList.Items[^1]);
                }
            });
        }
    }
}
