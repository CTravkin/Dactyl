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

        _vm.Logs.CollectionChanged += OnLogsChanged;

        SourceInitialized += (_, _) =>
            ThemeService.ApplyWindowTitleBarTheme(this, ThemeService.ResolveIsLight(_vm.ThemeMode));

        Loaded += async (_, _) => await _vm.RefreshAllAsync();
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
