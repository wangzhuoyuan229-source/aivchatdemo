using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace ChatApp.UI.Controls;

public sealed class CutCornerBorder : Border
{
    protected override System.Type StyleKeyOverride => typeof(Border);

    protected override Size ArrangeOverride(Size finalSize)
    {
        const double cut = 8;
        var width = finalSize.Width;
        var height = finalSize.Height;
        var corner = System.Math.Min(cut, System.Math.Min(width, height));
        var outline = new StreamGeometry();
        using (var path = outline.Open())
        {
            path.BeginFigure(new Point(0, 0), true);
            path.LineTo(new Point(width, 0));
            path.LineTo(new Point(width, height - corner));
            path.LineTo(new Point(width - corner, height));
            path.LineTo(new Point(0, height));
            path.EndFigure(true);
        }
        Clip = outline;
        return base.ArrangeOverride(finalSize);
    }
}
