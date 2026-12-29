using System.Windows.Controls;
using System.Windows.Shapes;

namespace BioKeyReset;

public partial class FingerprintGlyph : UserControl
{
    public FingerprintGlyph() => InitializeComponent();

    internal void Highlight(bool matched) =>
        Lines.SetResourceReference(Shape.StrokeProperty, matched ? "SuccessTextBrush" : "TextSecondaryBrush");
}
