using System.Drawing;

namespace ArQ.UI.Core;

/// <summary>How the image window shows an edit: the result alone, the source and the result side by side, or both in
/// one frame with a divider that is dragged left and right (the source left of it, the result right of it).</summary>
public enum CompareMode
{
    Single,
    SideBySide,
    Slide,
}

/// <summary>The parts of the image window for each way to compare, and the geometry of the sliding divider.
/// The window (ArQ.UI.ImageViewer) builds what Parts says; the names are its Control.Name values.</summary>
public static class CompareView
{
    /// <summary>The first way, before the user picks one.</summary>
    public const CompareMode Default = CompareMode.SideBySide;

    public static readonly CompareMode[] Modes = [CompareMode.Single, CompareMode.SideBySide, CompareMode.Slide];

    /// <summary>The value kept in settings.json.</summary>
    public static string Key(CompareMode mode) => mode switch
    {
        CompareMode.Single => "single",
        CompareMode.Slide => "slide",
        _ => "side",
    };

    public static CompareMode Parse(string? key) => key switch
    {
        "single" => CompareMode.Single,
        "slide" => CompareMode.Slide,
        _ => Default,
    };

    /// <summary>The words key of each mode button.</summary>
    public static string WordKey(CompareMode mode) => mode switch
    {
        CompareMode.Single => "viewerModeSingle",
        CompareMode.Slide => "viewerModeSlide",
        _ => "viewerModeSide",
    };

    /// <summary>The name of each mode button.</summary>
    public static string ButtonName(CompareMode mode) => mode switch
    {
        CompareMode.Single => "viewerModeSingle",
        CompareMode.Slide => "viewerModeSlide",
        _ => "viewerModeSide",
    };

    /// <summary>The switch is only for an edit (a T2I image has nothing to compare with).</summary>
    public static bool ShowsSwitch(bool hasSource) => hasSource;

    /// <summary>The controls the window shows, by name. Without a source (T2I) it is the result alone and no switch.</summary>
    public static string[] Parts(CompareMode mode, bool hasSource)
    {
        if (!hasSource)
            return ["viewerResultCaption", "viewerResult"];
        return mode switch
        {
            CompareMode.Single => ["viewerCompare", "viewerResultCaption", "viewerResult"],
            CompareMode.Slide => ["viewerCompare", "viewerSourceCaption", "viewerResultCaption", "viewerSlider"],
            _ => ["viewerCompare", "viewerSourceCaption", "viewerSource", "viewerResultCaption", "viewerResult"],
        };
    }

    /// <summary>Where an image of imageSize is drawn in box, as large as fits with its own ratio, in the middle
    /// (PictureBoxSizeMode.Zoom).</summary>
    public static Rectangle Fit(Rectangle box, Size imageSize)
    {
        if (box.Width <= 0 || box.Height <= 0 || imageSize.Width <= 0 || imageSize.Height <= 0)
            return new Rectangle(box.X, box.Y, 0, 0);
        var scale = Math.Min(box.Width / (double)imageSize.Width, box.Height / (double)imageSize.Height);
        var w = Math.Clamp((int)Math.Round(imageSize.Width * scale), 1, box.Width);
        var h = Math.Clamp((int)Math.Round(imageSize.Height * scale), 1, box.Height);
        return new Rectangle(box.X + (box.Width - w) / 2, box.Y + (box.Height - h) / 2, w, h);
    }

    /// <summary>The divider is kept as a share of the result's width (0 = all result, 1 = all source), so it stays at
    /// the same place in the picture when the window changes size.</summary>
    public static double ClampSplit(double split) => double.IsNaN(split) ? 0.5 : Math.Clamp(split, 0, 1);

    /// <summary>The share for a mouse x over the picture (dragging past either end stops at the end).</summary>
    public static double SplitAt(Rectangle picture, int x) =>
        picture.Width <= 0 ? 0.5 : ClampSplit((x - picture.Left) / (double)picture.Width);

    /// <summary>The x of the divider in the picture: from picture.Left (split 0) to picture.Right (split 1).</summary>
    public static int DividerX(Rectangle picture, double split) =>
        picture.Left + (int)Math.Round(ClampSplit(split) * picture.Width);
}

/// <summary>Going from one made image to the next in the image window: which image is next to the shown one, and where
/// and when the round arrows at its two sides are shown. Sizes are in logical pixels (scaled with the DPI by the
/// window). A step is -1 (to the older one, at the left) or +1 (to the newer one, at the right), as the thumbnails are
/// laid out.</summary>
public static class ViewerSteps
{
    /// <summary>The size of a round arrow.</summary>
    public const int ArrowSize = 40;

    /// <summary>The space kept free at each side of the pictures. The arrows are drawn in it (and in the padding of the
    /// window), never over a picture, so they cannot get in the way of the sliding divider at the ends.</summary>
    public const int Gutter = 36;

    /// <summary>How near to a side of the window the mouse must be for the arrow of that side.</summary>
    public const int Zone = 120;

    /// <summary>The image one step from current in images (oldest first, as the thumbnails), or null when there is none:
    /// it does not go round at the ends. Only the oldest images leave the list, so one that is no longer in it comes
    /// before all that are.</summary>
    public static T? Neighbour<T>(IReadOnlyList<T> images, T current, int step) where T : class
    {
        var at = -1;
        for (var i = 0; i < images.Count && at < 0; i++)
            if (ReferenceEquals(images[i], current))
                at = i;
        var to = at + Math.Sign(step);
        return to >= 0 && to < images.Count && to != at ? images[to] : null;
    }

    /// <summary>The side the mouse is near: -1 left, +1 right, 0 neither. band is the part of the window with the
    /// pictures, over its whole width; the sides never meet in a narrow one.</summary>
    public static int Side(Rectangle band, Point mouse, int zone)
    {
        if (!band.Contains(mouse))
            return 0;
        zone = Math.Min(zone, band.Width / 3);
        return mouse.X < band.Left + zone ? -1 : mouse.X >= band.Right - zone ? 1 : 0;
    }

    /// <summary>Where the arrow of a side is drawn. space is the free width at that side of the pictures. It is in the
    /// middle of the window's height, not of the pictures': the pictures get higher and lower with the length of the
    /// prompt, and the arrow must stay under the mouse while it is pressed again and again.</summary>
    public static Rectangle Arrow(Rectangle band, int space, int windowHeight, int size, int step)
    {
        var inset = Math.Max(0, (space - size) / 2);
        var x = step < 0 ? band.Left + inset : band.Right - inset - size;
        var y = Math.Clamp((windowHeight - size) / 2, band.Top, Math.Max(band.Top, band.Bottom - size));
        return new Rectangle(x, y, size, size);
    }
}

/// <summary>The made images in the main window: rows of square thumbnails that wrap at the width of the box and
/// fill it with no gap at the right, scrolling up and down (never sideways) when they do not fit.</summary>
public static class ThumbGrid
{
    /// <summary>The thumbnail size aimed at, in logical pixels (scaled with the DPI by the window).</summary>
    public const int Target = 136;

    /// <summary>The smallest size of the small copy made for a thumbnail.</summary>
    public const int MinImagePixels = 272;

    /// <summary>One layout: Columns thumbnails of Size × Size per row, each with Margin on every side, PadLeft and
    /// PadRight around the rows (the few pixels that do not divide by the columns), and whether the vertical scroll bar
    /// is shown (then the rows are ScrollBar narrower).</summary>
    public readonly record struct Layout(int Columns, int Size, int Margin, int PadLeft, int PadRight, bool Scroll, int Rows)
    {
        /// <summary>The width the rows take, padding included.</summary>
        public int Width => Columns * (Size + 2 * Margin) + PadLeft + PadRight;

        /// <summary>The height of all rows.</summary>
        public int ContentHeight => Rows * (Size + 2 * Margin);
    }

    /// <summary>The layout for count thumbnails in a box of width × height (inside the border). target is the aimed-at
    /// size, margin the space on each side of a thumbnail and scrollBar the width of the vertical scroll bar (all in
    /// device pixels). As many columns of target as fit; the width is then shared out so the rows end at the right
    /// edge. The scroll bar is decided once from the full width, so showing it never makes it go away again (no
    /// flicker): when it is needed, the rows are laid out in the width that is left.</summary>
    public static Layout Fit(int width, int height, int count, int target, int margin, int scrollBar)
    {
        var full = Columns(width, count, target, margin, scroll: false);
        if (count == 0 || full.ContentHeight <= height)
            return full;
        return Columns(Math.Max(1, width - scrollBar), count, target, margin, scroll: true);
    }

    static Layout Columns(int width, int count, int target, int margin, bool scroll)
    {
        width = Math.Max(1, width);
        var cell = Math.Max(1, target + 2 * margin);
        var columns = Math.Max(1, width / cell);
        var size = Math.Max(1, width / columns - 2 * margin);
        var left = Math.Max(0, width - columns * (size + 2 * margin));
        var rows = count == 0 ? 0 : (count + columns - 1) / columns;
        return new Layout(columns, size, margin, left / 2, left - left / 2, scroll, rows);
    }

    /// <summary>The height of the image row: the rest of the window below the other rows, but at least min (one row of
    /// thumbnails; below that the window scrolls).</summary>
    public static int RowHeight(int clientHeight, int padding, int otherRows, int min) =>
        Math.Max(min, clientHeight - padding - otherRows);

    /// <summary>The long side of the small copy for a thumbnail of size: never smaller than the thumbnail (so a wide
    /// window does not blow up a small picture), rounded up to steps of 128 so it is not made again for every pixel
    /// of a resize.</summary>
    public static int ImagePixels(int size) => Math.Max(MinImagePixels, (Math.Max(1, size) + 127) / 128 * 128);
}
