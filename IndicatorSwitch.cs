using System.Windows.Controls.Primitives;

namespace BioKeyReset;

// The command changes the hardware. Only its verified response may move the thumb.
public sealed class IndicatorSwitch : ToggleButton
{
    protected override void OnToggle() { }
}
