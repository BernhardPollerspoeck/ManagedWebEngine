using ManagedWebEngine.Css;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Layout.Paint;

/// <summary>The computed filter functions and blend modes as the display list's own types (#1238).</summary>
internal static class Effects
{
    public static IReadOnlyList<FilterOperation> Filters(IReadOnlyList<FilterFunction> functions)
    {
        if (functions.Count == 0)
        {
            return [];
        }

        var operations = new FilterOperation[functions.Count];
        for (var i = 0; i < functions.Count; i++)
        {
            var function = functions[i];
            operations[i] = function.Kind == FilterKind.DropShadow
                ? new FilterOperation(FilterOperationKind.DropShadow, function.Shadow.Blur)
                {
                    Offset = new Point(function.Shadow.OffsetX, function.Shadow.OffsetY),
                    Color = function.Shadow.Color,
                }
                : new FilterOperation((FilterOperationKind)function.Kind, function.Amount);
        }

        return operations;
    }

    public static PaintBlendMode Blend(BlendMode mode) => (PaintBlendMode)mode;
}
