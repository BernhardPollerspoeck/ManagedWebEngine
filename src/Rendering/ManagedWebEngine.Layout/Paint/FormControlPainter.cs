using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Layout.Paint;

/// <summary>
/// The marks of form control widgets (#1155) as ordinary display items: the check mark of a checked checkbox and the select
/// arrow as lines, the dot of a checked radio button as a rounded rectangle. Drawn only with appearance: auto.
/// </summary>
internal static class FormControlPainter
{
    public static void PaintMarks(BoxFragment box, Rect borderBox, List<DisplayItem> items)
    {
        if (box.Node is not Dom.Element element || !FormControls.HasWidgetLook(box.Style))
        {
            return;
        }

        var kind = FormControls.KindOf(element);
        var content = new Rect(
            borderBox.X + box.Border.Left + box.Padding.Left,
            borderBox.Y + box.Border.Top + box.Padding.Top,
            Math.Max(0, borderBox.Width - box.Border.Left - box.Border.Right - box.Padding.Left - box.Padding.Right),
            Math.Max(0, borderBox.Height - box.Border.Top - box.Border.Bottom - box.Padding.Top - box.Padding.Bottom));
        var color = box.Style.Color;
        switch (kind)
        {
            case FormControlKind.Checkbox when element.HasAttribute(Dom.AttributeNames.Checked):
                var thickness = Math.Max(1.5f, content.Width / 7);
                var start = new Point(content.X + content.Width * 0.18f, content.Y + content.Height * 0.52f);
                var corner = new Point(content.X + content.Width * 0.42f, content.Y + content.Height * 0.76f);
                var end = new Point(content.X + content.Width * 0.82f, content.Y + content.Height * 0.26f);
                items.Add(new DrawLine(start, corner, thickness, color, LineStyle.Solid));
                items.Add(new DrawLine(corner, end, thickness, color, LineStyle.Solid));
                break;
            case FormControlKind.Radio when element.HasAttribute(Dom.AttributeNames.Checked):
                var inset = Math.Min(content.Width, content.Height) * 0.22f;
                var dot = new Rect(content.X + inset, content.Y + inset, content.Width - 2 * inset, content.Height - 2 * inset);
                var radius = new Size(dot.Width / 2, dot.Height / 2);
                items.Add(new FillRoundedRect(dot, new CornerRadii(radius, radius, radius, radius), color));
                break;
            case FormControlKind.DropDown:
                // A chevron centred in the one-em square at the end of the content box.
                var em = box.Style.FontSize;
                var centerX = content.X + content.Width - em / 2;
                var centerY = content.Y + content.Height / 2;
                var half = em * 0.25f;
                var left = new Point(centerX - half, centerY - half / 2);
                var tip = new Point(centerX, centerY + half / 2);
                var right = new Point(centerX + half, centerY - half / 2);
                items.Add(new DrawLine(left, tip, 1.5f, color, LineStyle.Solid));
                items.Add(new DrawLine(tip, right, 1.5f, color, LineStyle.Solid));
                break;
        }
    }

    /// <summary>The fragment of a fieldset's rendered legend (laid out in the gap of its top border), null for any other box.</summary>
    public static BoxFragment? RenderedLegend(BoxFragment box) =>
        box.Node is Dom.Element { IsHtml: true, LocalName: Dom.HtmlNames.Fieldset }
            ? box.Children.OfType<BoxFragment>().FirstOrDefault(c => c.Node is Dom.Element { IsHtml: true, LocalName: Dom.HtmlNames.Legend })
            : null;
}
