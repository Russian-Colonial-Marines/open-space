using System.Linq;
using Content.Arcane.Shared.NanoGallery;

namespace Content.Arcane.Client.NanoGallery;

/// <summary>
/// Arranges gallery buttons as square, edge-to-edge tiles with a fixed gutter.
/// </summary>
internal sealed partial class NanoGalleryMosaic : Container
{
    private const float Gap = 3;

    protected override Vector2 MeasureOverride(Vector2 availableSize)
    {
        var width = float.IsFinite(availableSize.X) ? Math.Max(0, availableSize.X) : 360;
        var (columns, side) = TileMetrics(width);
        foreach (var child in Children)
            child.Measure(new Vector2(side));

        var rows = (ChildCount + columns - 1) / columns;
        var height = rows == 0 ? 0 : rows * side + (rows - 1) * Gap;
        return new Vector2(0, height);
    }

    protected override Vector2 ArrangeOverride(Vector2 finalSize)
    {
        var (columns, side) = TileMetrics(finalSize.X);
        var step = side + Gap;
        var i = 0;
        foreach (var child in Children)
        {
            child.Arrange(UIBox2.FromDimensions(new Vector2(i % columns * step, i / columns * step), new Vector2(side)));
            i++;
        }

        return finalSize;
    }

    internal static IEnumerable<IGrouping<DateTime?, PdaMediaEntry>> Sections(IEnumerable<PdaMediaEntry> entries) =>
        entries.GroupBy(item => item.SavedOn is { } saved ? new DateTime(saved.Year, saved.Month, 1) : (DateTime?) null)
            .OrderByDescending(section => section.Key);

    internal static (int Columns, float Side) TileMetrics(float width)
    {
        var columns = width >= 585 ? 4 : width >= 330 ? 3 : 2;
        return (columns, Math.Max(0, (width - (columns - 1) * Gap) / columns));
    }
}
