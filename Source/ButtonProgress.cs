using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Dactyl;

// One inset line for every action. Only animate while the button is on screen.
public sealed class ButtonProgress : FrameworkElement
{
    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.RegisterAttached(
        "IsActive", typeof(bool), typeof(ButtonProgress), new PropertyMetadata(false));

    public static bool GetIsActive(DependencyObject target) => (bool)target.GetValue(IsActiveProperty);
    public static void SetIsActive(DependencyObject target, bool value) => target.SetValue(IsActiveProperty, value);

    private static readonly DependencyProperty PhaseProperty = DependencyProperty.Register(
        "Phase", typeof(double), typeof(ButtonProgress),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public ButtonProgress() => IsVisibleChanged += (_, _) => UpdateAnimation();

    private void UpdateAnimation()
    {
        bool animate = IsVisible && SystemParameters.ClientAreaAnimation;
        BeginAnimation(PhaseProperty, animate ? new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(850))
        {
            AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        } : null);
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (TemplatedParent is not Button button || ActualWidth <= 0) return;
        var brush = button.Foreground;
        double radius = ActualHeight / 2;
        dc.PushOpacity(0.22);
        dc.DrawRoundedRectangle(brush, null, new Rect(RenderSize), radius, radius);
        dc.Pop();
        double width = ActualWidth * 0.36;
        double offset = (ActualWidth - width) * (double)GetValue(PhaseProperty);
        dc.DrawRoundedRectangle(brush, null, new Rect(offset, 0, width, ActualHeight), radius, radius);
    }
}
