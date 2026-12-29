using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace BioKeyReset;

public sealed class DetailsToggle : ToggleButton
{
    protected override void OnMouseEnter(MouseEventArgs e)
    {
        base.OnMouseEnter(e);
        SetResourceReference(BackgroundProperty, "HoverBrush");
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        ClearValue(BackgroundProperty);
    }

    protected override void OnClick()
    {
        ClearValue(BackgroundProperty);
        base.OnClick();
    }
}
