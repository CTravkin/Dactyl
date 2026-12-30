using System.Windows;

namespace Dactyl;

public static class Elevation
{
    public static readonly DependencyProperty ShowShieldProperty = DependencyProperty.RegisterAttached(
        "ShowShield", typeof(bool), typeof(Elevation), new PropertyMetadata(false));

    public static bool GetShowShield(DependencyObject target) => (bool)target.GetValue(ShowShieldProperty);
    public static void SetShowShield(DependencyObject target, bool value) => target.SetValue(ShowShieldProperty, value);
}
