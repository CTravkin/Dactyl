using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Dactyl.Models;
using Dactyl.Native;

namespace Dactyl;

public partial class HandMap : UserControl
{
    // The silhouette mirrors around x=102. The ten glyphs remain upright.
    private const string Outline = "M 70.0738 207 A 8 8 0 0 1 63.2170 203.1212 L 6.4105 108.6066 A 13 13 0 0 1 27.3652 93.3821 L 55.1727 125.3793 A 3 3 0 0 0 60.4141 123.0412 L 50.6098 44.1979 A 13 13 0 0 1 76.3840 40.7848 L 85.0146 102.2087 A 1.5000 1.5000 0 0 0 88 102 L 88 22 A 13 13 0 0 1 114 22 L 114 102 A 1.5000 1.5000 0 0 0 116.9922 102.1532 L 124.2940 31.0358 A 13 13 0 0 1 150.1660 33.6113 L 143.0069 107.8560 A 1.5000 1.5000 0 0 0 145.9591 108.3478 L 157.6410 59.3320 A 13 13 0 0 1 183.0578 64.7755 L 157.2375 200.4952 A 8 8 0 0 1 149.3785 207 Z";
    private static readonly Point[] Tips = [new(17.5528, 101.9097), new(63.5104, 42.5936), new(101.0000, 22.0000), new(137.2260, 32.3635), new(170.2868, 62.3459)];
    private readonly Dictionary<byte, Button> _tips = [];
    private byte _selection;
    private bool _picking;

    internal event Action<byte>? Chosen;

    public HandMap()
    {
        InitializeComponent();
        Draw(LeftPalm, true);
        Draw(RightPalm, false);
    }

    // The flat wrist edge runs from x=70.0738 to x=149.3785 in a 204-unit viewbox.
    private void AlignWristLabel(object sender, SizeChangedEventArgs e)
    {
        var palm = (Canvas)((Viewbox)sender).Child;
        double offset = ((70.0738 + 149.3785) / 2 - palm.Width / 2) * e.NewSize.Width / palm.Width;
        bool left = palm == LeftPalm;
        (left ? LeftLabel : RightLabel).RenderTransform = new TranslateTransform(left ? -offset : offset, 0);
    }

    private void Draw(Canvas palm, bool left)
    {
        var path = new Path { Data = Geometry.Parse(Outline), StrokeThickness = 1.4 };
        path.SetResourceReference(Shape.FillProperty, "SurfaceAltBrush");
        path.SetResourceReference(Shape.StrokeProperty, "TextSecondaryBrush");
        if (left) path.RenderTransform = new ScaleTransform(-1, 1, 102, 0);
        palm.Children.Add(path);
        for (int i = 0; i < Tips.Length; i++)
        {
            byte slot = (byte)((left ? 6 : 1) + i);
            var button = new Button { Style = (Style)FindResource("Tip") };
            Canvas.SetLeft(button, (left ? 204 - Tips[i].X : Tips[i].X) - 16);
            Canvas.SetTop(button, Tips[i].Y - 16);
            button.Click += (_, _) => Chosen?.Invoke(slot);
            button.MouseEnter += (_, _) => UpdatePoint(slot);
            button.MouseLeave += (_, _) => UpdatePoint(slot);
            button.IsKeyboardFocusedChanged += (_, _) => UpdatePoint(slot);
            _tips.Add(slot, button);
            palm.Children.Add(button);
        }
    }

    internal void Populate(IEnumerable<EnrolledFingerItem> records, bool picking, bool canEnroll = true)
    {
        _picking = picking;
        var occupied = records.Select(i => i.SubFactor).ToHashSet();
        foreach (var (slot, button) in _tips)
        {
            bool taken = occupied.Contains(slot);
            button.IsEnabled = taken || canEnroll;
            var name = WinBioNative.GetSubFactorName(slot);
            button.ToolTip = taken ? $"{name}\n{T("WinBioCode")} 0x{slot:X2}" : name;
            ToolTipService.SetShowOnDisabled(button, true);
            AutomationProperties.SetName(button, (string)button.ToolTip);
            if (taken)
            {
                var print = new FingerprintGlyph { Width = 21.2, Height = 21.2 };
                print.Disc.SetResourceReference(Shape.FillProperty, "SurfaceBrush");
                button.Content = print;
            }
            else
            {
                var plus = new Path
                {
                    Data = (Geometry)FindResource("TipPlus"), StrokeThickness = 1.6,
                    Width = 12, Height = 12, HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                plus.SetResourceReference(Shape.StrokeProperty, "AccentTextBrush");
                button.Content = new Border { CornerRadius = new CornerRadius(11), Child = plus };
            }
            UpdatePoint(slot);
        }
    }

    private void UpdatePoint(byte slot)
    {
        var button = _tips[slot];
        bool show = _selection == slot || (button.IsEnabled && IsEnabled && (button.IsMouseOver || button.IsKeyboardFocused));
        if (button.Content is FingerprintGlyph print)
        {
            if (_picking && IsEnabled)
            {
                print.Lines.SetResourceReference(Shape.StrokeProperty, show ? "FingerWarningBrush" : "TextSecondaryBrush");
                print.Disc.SetResourceReference(Shape.FillProperty, show ? "WarningBgBrush" : "SurfaceBrush");
            }
            return;
        }
        if (button.Content is not Border point) return;
        point.Width = point.Height = show ? 21.2 : 6;
        point.SetResourceReference(Border.BackgroundProperty, show ? "AccentBrush" : "TextSecondaryBrush");
        point.Child.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void Select(byte slot)
    {
        _selection = slot;
        foreach (var key in _tips.Keys) UpdatePoint(key);
    }

    internal void Highlight(byte slot)
    {
        foreach (var (key, button) in _tips)
            if (button.Content is FingerprintGlyph print) print.Highlight(key == slot);
    }
}
