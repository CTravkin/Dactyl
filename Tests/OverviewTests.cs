using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Dactyl.Models;
using Dactyl.Native;
using Dactyl.Services;
using Dactyl.ViewModels;

namespace Dactyl.Diagnostics;

internal static class OverviewTests
{
    private static void CheckContrast(MainWindow window, Action<string, bool> check)
    {
        Color Read(string name)
        {
            var brush = (SolidColorBrush)window.FindResource(name + "Brush");
            var color = brush.Color;
            color.A = (byte)Math.Round(color.A * brush.Opacity);
            return color;
        }
        static double Luminance(Color c) => 0.2126 * c.ScR + 0.7152 * c.ScG + 0.0722 * c.ScB;
        static Color Over(Color paint, Color background)
        {
            byte Blend(byte front, byte back) => (byte)((front * paint.A + back * (255 - paint.A) + 127) / 255);
            return Color.FromRgb(Blend(paint.R, background.R), Blend(paint.G, background.G), Blend(paint.B, background.B));
        }

        foreach (var (text, fill) in new[] {
            ("TextPrimary", "Bg"), ("TextSecondary", "Surface"), ("TextSecondary", "Sidebar"),
            ("AccentText", "Accent"), ("AccentText", "AccentHover"), ("AccentText", "Danger"),
            ("AccentText", "DangerHover"), ("SuccessText", "SuccessBg"), ("WarningText", "WarningBg"),
            ("DangerText", "DangerBg") })
        {
            var background = Over(Read(fill), Read("Surface"));
            double bg = Luminance(background), fg = Luminance(Over(Read(text), background));
            double ratio = (Math.Max(fg, bg) + 0.05) / (Math.Min(fg, bg) + 0.05);
            check($"{text} on {fill} contrast {ratio:F2}", ratio >= 4.5);
        }
    }

    internal static void Run(MainWindow window, MainViewModel vm, Action<string, bool> test)
    {
        void Bind() => window.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
        void Check(string name, bool ok) => test($"{vm.ThemeMode} {name}", ok);
        Check("Biometric policy source", HelloSettings.Policy(1, 2, false).Managed &&
            !HelloSettings.Policy(0, 3, true).Managed && HelloSettings.Policy(0, 0, false).Value == "—" &&
            HelloSettings.Policy(1, 1, true).Key == "Allowed");
        Check("Refresh uses a system icon with an accessible label", window.RefreshIcon.Text == "\uE72C" &&
            window.RefreshIcon.FontFamily.Source.Contains("Segoe Fluent Icons") &&
            System.Windows.Automation.AutomationProperties.GetName(window.RefreshButton) == vm.RefreshText);
        Check("Default window size", window.Width == 900 && window.Height == 600);
        CheckContrast(window, Check);
        using (var iconStream = Application.GetResourceStream(new Uri("Dactyl.ico", UriKind.Relative)).Stream)
        {
            var frames = BitmapDecoder.Create(iconStream,
                BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnLoad).Frames;
            Check("App icon matches sidebar logo at every size", window.LogoTile.Fill is SolidColorBrush fill &&
                frames.Select(f => f.PixelWidth).Order().SequenceEqual(new[] { 16, 20, 24, 30, 32, 36, 40, 48, 60, 64, 80, 96, 128, 256 }) &&
                frames.All(frame =>
                {
                    var bitmap = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
                    var pixel = new byte[4];
                    bitmap.CopyPixels(new Int32Rect(frame.PixelWidth / 2, frame.PixelHeight / 16, 1, 1), pixel, 4, 0);
                    return frame.PixelWidth == frame.PixelHeight && Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]) == fill.Color;
                }));
        }
        var content = (FrameworkElement)window.Content;
        foreach (var width in new[] { 764, 1324 })
        {
            var size = new Size(width, 493);
            var origin = new Point(204 + Math.Max(0, width - 1028) / 2.0, 16);
            foreach (var (page, title, refresh) in new[]
            {
                ("Overview", window.OverviewTitle, window.RefreshButton),
                ("Fingers", window.Fingers.PageTitle, window.Fingers.FingerRefresh),
                ("Reset", window.MaintenanceTitle, window.MaintenanceRefresh),
                ("Log", window.LogTitle, window.LogRefresh)
            })
            {
                vm.ActivePage = page;
                Bind();
                content.InvalidateMeasure();
                content.Measure(size);
                content.Arrange(new Rect(size));
                content.UpdateLayout();
                var actual = title.TranslatePoint(new Point(), content);
                var right = refresh.TranslatePoint(new Point(refresh.ActualWidth, 0), content);
                Check($"{page} refresh at width {width}", refresh.Command == vm.RefreshCommand &&
                    Math.Abs(right.X - (width - 24 - Math.Max(0, width - 1028) / 2.0)) < 0.1 &&
                    System.Windows.Automation.AutomationProperties.GetName(refresh) == vm.RefreshText &&
                    right.Y == origin.Y + 12 && refresh.ActualHeight == 32 &&
                    (page == "Overview" ? refresh.ActualWidth >= 108 :
                        refresh.ActualWidth == 32 && (string)refresh.ToolTip == vm.RefreshText));
                if (refresh.Parent is StackPanel actions)
                {
                    var buttons = actions.Children.OfType<Button>().Where(b => b.Visibility == Visibility.Visible).ToArray();
                    if (page == "Log")
                        Check($"Log actions at width {width}", buttons.Length == 3 &&
                            buttons[0].Command == vm.CopyLogCommand && (string)buttons[0].Content == T("Copy") &&
                            buttons[1] == window.LogClear && window.LogClear.Command == vm.ClearLogCommand &&
                            window.LogClear.ActualWidth == 32 && window.LogClear.Content is TextBlock { Text: "\uEA99" } &&
                            (string)window.LogClear.ToolTip == T("ClearLog") &&
                            System.Windows.Automation.AutomationProperties.GetName(window.LogClear) == T("ClearLog") &&
                            buttons[2] == window.LogRefresh);
                    Check($"{page} button alignment at width {width}", buttons.All(b =>
                        b.ActualHeight == 32 && b.TranslatePoint(new Point(), content).Y == right.Y) &&
                        buttons.Zip(buttons.Skip(1)).All(pair => Math.Abs(pair.Second.TranslatePoint(new Point(), content).X -
                            pair.First.TranslatePoint(new Point(pair.First.ActualWidth, 0), content).X - 8) < 0.1));
                }
                Check($"{page} heading at width {width} ({actual}, {title.ActualHeight})", title.ActualHeight >= 32 && (actual - origin).Length < 0.1);
            }
            vm.IsSettingsPage = true;
            Bind();
            content.Measure(size);
            content.Arrange(new Rect(size));
            content.UpdateLayout();
            Check($"Settings heading at width {width}", (window.SettingsTitle.TranslatePoint(new Point(), content) - origin).Length < 0.1 &&
                window.SettingsTitle.Parent is DockPanel header && header.Children.Count == 2 && header.Children[1] == window.SettingsScroll);
            var logo = window.AppLogo;
            var titleCenter = window.AppTitle.TranslatePoint(new Point(0, window.AppTitle.ActualHeight / 2), logo);
            Check($"Dactyl aligned with logo at width {width}", window.AppTitle.FontSize == 20 &&
                Math.Abs(titleCenter.Y - logo.ActualHeight / 2) <= 0.5 && titleCenter.X > logo.ActualWidth);
            var card = window.AboutCard;
            var titleBottom = window.AboutTitle.TranslatePoint(new Point(0, window.AboutTitle.ActualHeight), card);
            var version = window.AboutVersion.TranslatePoint(new Point(), card);
            var github = window.GitHubButton;
            var copyright = window.CopyrightText;
            var credit = copyright.TranslatePoint(new Point(copyright.ActualWidth / 2, 0), card);
            Check($"About version below Dactyl at width {width}", window.AboutTitle.Text == "Dactyl" &&
                window.AboutVersion.Text == vm.AppVersion && version.X == titleBottom.X && version.Y > titleBottom.Y);
            Check($"GitHub button on the right at width {width}", github.Command == vm.OpenRepositoryCommand &&
                (string)github.Content == "GitHub" && (string)github.ToolTip == vm.RepositoryUrl &&
                github.TranslatePoint(new Point(), card).X > card.ActualWidth / 2);
            Check($"Copyright centered below card at width {width}", copyright.Text == "© 2026 Constantine Travkin" &&
                credit.Y > card.ActualHeight && Math.Abs(credit.X - card.ActualWidth / 2) <= 0.5);
            var nav = window.SettingsNav;
            Check($"Settings navigation inset at width {width}", nav.TranslatePoint(new Point(0, nav.ActualHeight), content) == new Point(12, size.Height - 12));
            Check($"Aligned settings at width {width}", window.LanguagePicker.ActualWidth == window.HomePagePicker.ActualWidth &&
                window.HomePagePicker.ActualWidth >= 198 && window.HomePagePicker.ActualWidth >= window.ThemeSwitcher.ActualWidth);
        }
        System.Diagnostics.ProcessStartInfo? request = null;
        vm.OpenRepository(info => request = info);
        Check("GitHub opens the repository via the default browser", request is
            { FileName: "https://github.com/CTravkin/Dactyl", UseShellExecute: true, Arguments: "" });
        vm.OpenRepository(_ => throw new System.ComponentModel.Win32Exception());
        Check("GitHub launch error is localized", vm.ShowToast && vm.ToastText == T("OpenRepositoryFailed"));
        vm.DismissCommand.Execute(null);
        Check("Overview identifies only this computer", window.ComputerSubtitle.Text == Environment.MachineName);
        Check("Scanner subtitle reflects missing device", window.ReaderSubtitle.Text == T("NoReader"));
        var driverActions = (StackPanel)window.ScannerDriverPanel.ContentTemplate.LoadContent();
        var driverButtons = ((Grid)driverActions.Children[0]).Children.OfType<Button>().ToArray();
        Check("Shared driver template", window.DriverPanel.ContentTemplate == window.ScannerDriverPanel.ContentTemplate);
        Check("Driver commands", driverButtons.Select(b => b.GetBindingExpression(Button.CommandProperty)?.ParentBinding.Path.Path)
            .SequenceEqual(new[] { nameof(vm.CheckDriversCommand), nameof(vm.InstallDriverCommand) }));
        foreach (var (header, details) in new[] { (window.SensorHeader, window.SensorDetails),
                     (window.Fingers.ServiceHeader, window.Fingers.Details) })
        {
            Check($"{header.Name} starts collapsed", details.Visibility == Visibility.Collapsed);
            header.IsChecked = true;
            Bind();
            Check($"{header.Name} expands", details.Visibility == Visibility.Visible);
            header.IsChecked = false;
            Bind();
            Check($"{header.Name} collapses", details.Visibility == Visibility.Collapsed);
        }
        Check("Scanner actions need a reader", !vm.TouchCommand.CanExecute(null) &&
            !vm.ResetOwnershipCommand.CanExecute(null) && !vm.ReadScannerCommand.CanExecute(null));
        Check("Scanner without WinBio details", vm.SampleCount == "—" && vm.SampleHint == null && vm.BuiltInStorage == "—");
        var unit = new WinBioNative.WINBIO_UNIT_SCHEMA { SensorSubType = 2, Capabilities = 0x46 };
        vm.SetSensorInfo(unit, EnrollmentGuide.Create(9, 4, 2, 1, 1, 1));
        Check("Scanner capabilities follow WinBio flags", vm.SensorKind == T("TouchSensor") &&
            vm.BuiltInStorage == T("Supported") && vm.Indicator == T("Supported") &&
            vm.Encryption == T("No") && vm.Processing == T("EssUnsupported") && vm.Matching == T("IsSupported"));
        Check("Enrollment areas on separate lines", vm.SampleCount == "9" &&
            vm.SampleHint?.Split('\n').Select(line => line.Split("  ").Last()).SequenceEqual(new[] { "4", "2", "1", "1", "1" }) == true);
        unit.SensorSubType = 1;
        vm.SetSensorInfo(unit, EnrollmentGuide.Create(9, 4, 2, 1, 1, 1));
        Check("Swipe instructions and sample counts", vm.SampleLabel == T("SwipeCount") &&
            vm.TouchHint == T("SwipeTestHint") && vm.SampleHint == null && vm.SampleCount == "9");
        unit.SensorSubType = 2;
        vm.SetSensorInfo(unit, EnrollmentGuide.Create(7));
        Check("Total without area data", vm.SampleCount == "7" && vm.SampleHint == null);
        vm.SetSensorInfo(null);
        CheckScrolling(window, vm, Check);
        vm.IsOverviewPage = true;
        Bind();
        Check("Sensor status badge", window.SensorMessage.Text == T("Unknown") &&
            window.SensorButton.Command == vm.RestartSensorCommand &&
            window.SensorMessage.Parent is Border badge && badge.Margin.Top == 8);
        Check("No reader card without a device", window.ScannerPanel.Visibility == Visibility.Collapsed);
        window.HelloCard.Command.Execute(window.HelloCard.CommandParameter);
        Check("Hello navigation blocked without a device", vm.IsOverviewPage);
        vm.IsFingersPage = true;
        vm.ReportDeletion(1, true);
        Bind();
        Check("Deleted fingerprint uses bottom-right toast", vm.ShowToast && !vm.ToastWarning &&
            window.ToastHost.Visibility == Visibility.Visible && window.ToastHost.HorizontalAlignment == HorizontalAlignment.Right &&
            window.ToastHost.VerticalAlignment == VerticalAlignment.Bottom && vm.ToastText == F("Removed", T("RightThumb")));
        var language = vm.Language;
        vm.Language = "ru";
        Check("Deletion toast follows language", vm.ToastText == F("Removed", T("RightThumb")));
        vm.Language = language;
        vm.DismissCommand.Execute(null);
        Check("Dismiss deletion toast", !vm.ShowToast && vm.ToastText == "");
        vm.ReportDeletion(0xF5, false);
        Check("Unconfirmed deletion warning", vm.ShowToast && vm.ToastWarning && vm.ToastText == T("RemovalUnconfirmed"));
        var deletion = vm.RunAsync(() => throw new WinBioFailure("WinBioDeleteTemplate",
            WinBioNative.E_ACCESSDENIED), MainViewModel.Area.Delete);
        Check("Deletion failure is localized", deletion.IsCompletedSuccessfully && vm.ShowToast && vm.ToastWarning &&
            vm.ToastText == T("RemovalFailed") && vm.Logs.Any(entry => entry.Message.Contains("WinBioDeleteTemplate")));
        vm.DismissCommand.Execute(null);
        window.ReaderCard.Command.Execute(window.ReaderCard.CommandParameter);
        Check("Reader navigation blocked without a device", !vm.IsResetPage);
        // RunAsync refreshes SCM after every operation. A real service stop
        // must not determine whether the next synthetic detector is exercised.
        int detections = 0;
        Task SimulateTouch(Func<CancellationToken, Task<bool>> detect)
        {
            vm.SetServiceStatus(AdvApi32Native.SERVICE_RUNNING, T("Running"));
            vm.IsResetPage = true;
            return vm.RunTouchTestAsync(token =>
            {
                detections++;
                return detect(token);
            });
        }
        vm.SetServiceStatus(AdvApi32Native.SERVICE_STOP_PENDING, T("Stopping"));
        foreach (bool selected in new[] { true, false })
        {
            var touch = SimulateTouch(_ => Task.FromResult(selected));
            Check($"Touch on selected reader {selected}", touch.IsCompletedSuccessfully && vm.IsIdle &&
                vm.TouchHint == T(selected ? "TouchDetected" : "OtherSensor") && vm.TouchAction == T("TestButton"));
        }
        var failedTouch = SimulateTouch(_ => throw new InvalidOperationException("test"));
        Check("Test failure stays local", failedTouch.IsCompletedSuccessfully && vm.IsIdle &&
            vm.TouchHint == T("TestFailed") && !vm.ShowToast);
        Check("All three synthetic touch detectors ran after service recovery", detections == 3);
        vm.Feedback(MainViewModel.Area.Service, "ServiceStarted");
        Bind();
        Check("Off-page result goes to toast", vm.ShowToast && window.ToastHost.Visibility == Visibility.Visible &&
            vm.ToastText == T("ServiceStarted"));
        vm.DismissCommand.Execute(null);
        var original = vm.InView;
        vm.InView = _ => true;
        vm.IsOverviewPage = true;
        vm.SetServiceStatus(AdvApi32Native.SERVICE_RUNNING, T("Running"));
        vm.Feedback(MainViewModel.Area.Service, "ServiceRestarted");
        Bind();
        Check("Inline notice replaces badge without duplicate toast",
            !vm.ShowToast && window.ServiceBadge.Text == T("ServiceRestarted"));
        vm.SetServiceStatus(0, "technical details");
        Check("Unknown status has hint", vm.ServiceText == T("Unknown") && vm.ServiceHint == T("UnknownState"));
        vm.InView = _ => false;
        vm.Feedback(MainViewModel.Area.Service, "ServiceFailed", true);
        Check("Offscreen warning", vm.ShowToast && vm.ToastWarning);
        vm.DismissCommand.Execute(null);
        vm.InView = original;
        vm.IsOverviewPage = true;
        foreach (var (area, button) in new[]
        {
            (MainViewModel.Area.Refresh, window.RefreshButton),
            (MainViewModel.Area.Service, window.ServiceButton),
            (MainViewModel.Area.Sensor, window.SensorButton),
            (MainViewModel.Area.Touch, window.TouchButton)
        })
        {
            var finish = new TaskCompletionSource();
            var running = vm.RunAsync(() => finish.Task, area);
            Bind();
            Check($"{area} shows button progress", ButtonProgress.GetIsActive(button));
            finish.SetResult();
            Bind();
            Check($"{area} clears button progress", running.IsCompletedSuccessfully && !ButtonProgress.GetIsActive(button));
        }
        var completed = vm.RunAsync(() => Task.CompletedTask, MainViewModel.Area.Refresh);
        Check("Ordinary refresh stays quiet", completed.IsCompletedSuccessfully && !vm.ShowToast && !vm.Refreshing);
        var unplugged = vm.RunAsync(() => throw new InvalidOperationException(T("Disconnected")),
            MainViewModel.Area.Sensor);
        Bind();
        Check("Disconnect hides reader and raises one toast", unplugged.IsCompletedSuccessfully &&
            !vm.HasDevice && window.ScannerPanel.Visibility == Visibility.Collapsed &&
            vm.ShowToast && vm.ToastText == T("Disconnected") && vm.WindowsHelloCountText == "—");
        vm.DismissCommand.Execute(null);

        var device = new BiometricDeviceInfo { DisplayName = "Another reader", DriverVersion = "1.0" };
        var reader = new BiometricDeviceInfo { DisplayName = "Test reader", InstanceId = @"USB\VID_047D&PID_8054\test", DevicePath = "path",
            SupportsSyna123Ioctls = true, DriverVersion = "1.0" };
        Check("Counter availability excludes unsupported devices and standard users",
            MainViewModel.CanReadStorage(reader, true) && !MainViewModel.CanReadStorage(reader, false) &&
            !MainViewModel.CanReadStorage(device, true) && !MainViewModel.CanReadStorage(null, true));
        var reset = ConfirmationDialog.MaintenanceDialog(reader, "ResetOwner");
        Check("Reset shows only the device name", reset.Reader.Text == reader.DisplayName &&
            reset.ReaderLine.Children[0] is TextBlock icon && icon.Text == "\uE928" && reset.Prompt.Text == T("OwnerPrompt"));
        Check("Reset starts blocked", reset.ResetPanel.Visibility == Visibility.Visible &&
            reset.Decline.IsDefault && !reset.Accept.IsEnabled);
        foreach (var text in new[] { "reset", "Reset", "rEsEt", "RESET ", " RESET", "RESET", "RESE", "" })
        {
            reset.ResetToken.Text = text;
            Check($"Reset token [{text}]", reset.Accept.IsEnabled == (text is "RESET" or "reset" or "Reset" or "rEsEt"));
        }
        reset.ResetToken.ApplyTemplate();
        reset.ResetPanel.Measure(new Size(406, double.PositiveInfinity));
        reset.ResetPanel.Arrange(new Rect(reset.ResetPanel.DesiredSize) { Width = 406 });
        Check("Reset input spans the panel", reset.ResetToken.ActualWidth == 406);
        Check("Reset input has a Fluent outline and a text host",
            reset.ResetToken.Template.FindName("Surface", reset.ResetToken) is Border frame &&
            frame.CornerRadius == new CornerRadius(4) &&
            reset.ResetToken.Template.FindName("PART_ContentHost", reset.ResetToken) is ScrollViewer);
        reset.ResetToken.Text = "ReSeT";
        var clearToken = (Button)reset.ResetToken.Template.FindName("ClearToken", reset.ResetToken);
        clearToken.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check("Clearing the token disables reset", reset.ResetToken.Text.Length == 0 && !reset.Accept.IsEnabled &&
            reset.Decline.IsDefault && !reset.Accept.IsDefault);
        reset.Close();
        foreach (string action in new[] { "Read", "Clear" })
        {
            var confirmation = ConfirmationDialog.MaintenanceDialog(reader, action);
            Check($"Separate {action} confirmation", confirmation.Decline.IsDefault &&
                confirmation.ResetPanel.Visibility == Visibility.Collapsed && confirmation.Accept.IsEnabled &&
                confirmation.Accept.Content.ToString() == T(action) && confirmation.Reader.Text == reader.DisplayName &&
                confirmation.Prompt.Text == T(action == "Read" ? "ReadPrompt" : "ErasePrompt"));
            confirmation.Close();
        }
        var restart = ConfirmationDialog.RestartDialog(null);
        Check("No technical service heading", restart.Title == T("RestartService") &&
            restart.ReaderLine.Visibility == Visibility.Collapsed && restart.Decline.IsDefault);
        restart.Close();
        var sensor = ConfirmationDialog.RestartDialog(device);
        Check("Reader from selected device", sensor.Reader.Text == device.DisplayName);
        sensor.Close();
        var offer = new DriverOffer("id", 1, "hw", "Driver 2.0.0.0", null, "Sample terms", false);
        var missing = offer with { MissingTerms = true, Terms = "" };
        vm.DriverOffers.Add(missing);
        vm.Offer = missing;
        Check("Hide unavailable install and keep manual check", !vm.CanShowInstall && vm.CanShowCheck &&
            !vm.InstallDriverCommand.CanExecute(missing));
        vm.DriverOffers.Add(offer);
        vm.Offer = offer;
        Check("Manual selection between packages", vm.MultipleOffers && vm.Offer == offer);
        vm.Offer = null;
        vm.DriverOffers.Clear();
        var dialog = ConfirmationDialog.InstallDialog(device, offer);
        Check("Terms in same window", dialog.Terms.Text == offer.Terms &&
            dialog.Agreement.Visibility == Visibility.Visible && dialog.Decline.IsCancel &&
            dialog.CurrentVersion.Text.EndsWith("1.0") && dialog.NextVersion.Text.EndsWith("2.0.0.0"));
        dialog.Close();
        var accepted = ConfirmationDialog.InstallDialog(device, offer with { Terms = "" });
        Check("No agreement when already accepted", accepted.Agreement.Visibility == Visibility.Collapsed);
        accepted.Close();
    }

    private static void CheckScrolling(MainWindow window, MainViewModel vm, Action<string, bool> check)
    {
        var content = (FrameworkElement)window.Content;
        void Layout()
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
            content.InvalidateMeasure();
            var size = new Size(764, 300);
            content.Measure(size);
            content.Arrange(new Rect(size));
            content.UpdateLayout();
        }

        bool IndicatorAtEdge(ScrollViewer viewport, bool bottom)
        {
            var bar = (ScrollBar)viewport.Template.FindName("PART_VerticalScrollBar", viewport);
            var track = (Track)bar.Template.FindName("PART_Track", bar);
            var thumb = track.Thumb;
            var line = (Border)thumb.Template.FindName("Indicator", thumb);
            var top = line.TranslatePoint(new Point(), viewport).Y;
            var gap = bottom ? viewport.ActualHeight - top - line.ActualHeight : top;
            return line.ActualWidth == 2 && thumb.ActualWidth == 16 && line.ActualHeight > 0 && Math.Abs(gap) < 0.01;
        }

        // Force overflow even for short pages and locales without changing the window minimum.
        foreach (var (page, title, viewport) in new[]
        {
            ("Overview", window.OverviewTitle, window.OverviewScroll),
            ("Fingers", window.Fingers.PageTitle, window.Fingers.Viewport),
            ("Reset", window.MaintenanceTitle, window.MaintenanceScroll),
            ("Settings", window.SettingsTitle, window.SettingsScroll)
        })
        {
            vm.ActivePage = page;
            var panel = (FrameworkElement)viewport.Content;
            var previous = panel.MinHeight;
            panel.MinHeight = 600;
            Layout();
            var atTop = IndicatorAtEdge(viewport, bottom: false);
            var y = title.TranslatePoint(new Point(), content).Y;
            viewport.ScrollToBottom();
            Layout();
            check($"{page} thin indicator reaches both edges", atTop && IndicatorAtEdge(viewport, bottom: true));
            check($"{page} scrolls below fixed heading", viewport.VerticalOffset > 0 &&
                title.TranslatePoint(new Point(), content).Y == y &&
                viewport.TranslatePoint(new Point(), content).Y >= y + title.ActualHeight &&
                (page != "Overview" || window.RefreshButton.TranslatePoint(new Point(), content).Y == y + 12));
            panel.MinHeight = previous;
            viewport.ScrollToTop();
            Layout();
        }

        var entry = new LogEntry { Message = new string('A', 2000) };
        vm.Logs.Add(entry);
        vm.ActivePage = "Log";
        Layout();
        var list = window.LogList;
        var log = (ScrollViewer)list.Template.FindName("PART_ScrollViewer", list);
        var bar = (ScrollBar)log.Template.FindName("PART_VerticalScrollBar", log);
        var top = window.LogTitle.TranslatePoint(new Point(), content).Y;
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
        Layout();
        check("Log opens at the end of a tall entry", log.ScrollableHeight > 0 &&
            Math.Abs(log.VerticalOffset - log.ScrollableHeight) < 0.01);
        log.ScrollToTop();
        Layout();
        check("Log allows scrolling back", log.VerticalOffset == 0);
        var incoming = new LogEntry { Message = "New event" };
        vm.Logs.Add(incoming);
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
        Layout();
        check("New events preserve history position", log.VerticalOffset == 0);
        vm.Logs.Remove(incoming);
        vm.ActivePage = "Overview";
        Layout();
        vm.ActivePage = "Log";
        Layout();
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
        Layout();
        check("Log returns to bottom without new entries", log.ScrollableHeight > 0 &&
            Math.Abs(log.VerticalOffset - log.ScrollableHeight) < 0.01);
        check("Log wraps unbroken text and scrolls inside the list", log.CanContentScroll &&
            log.VerticalOffset > 0 && log.ScrollableWidth == 0 && log.HorizontalScrollBarVisibility == ScrollBarVisibility.Disabled &&
            window.LogTitle.TranslatePoint(new Point(), content).Y == top && log.ActualHeight <= list.ActualHeight);
        check("Log uses the shared vertical scrollbar", bar.Template == window.FindResource("VerticalBar") &&
            bar.Visibility == Visibility.Visible && IndicatorAtEdge(log, bottom: true));
        vm.Logs.Add(incoming);
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
        Layout();
        check("New events follow a log at the end", Math.Abs(log.VerticalOffset - log.ScrollableHeight) < 0.01);
        vm.Logs.Remove(incoming);
        vm.Logs.Remove(entry);
    }
}
