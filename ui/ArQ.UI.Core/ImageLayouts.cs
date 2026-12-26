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

/// <summary>The made images in the main window: square thumbnails one below the other in the column at the right, as wide
/// as the column. The column scrolls up and down when they do not fit, never sideways.</summary>
public static class ThumbColumn
{
    /// <summary>The most images in the column. One more, and the oldest goes.</summary>
    public const int MaxImages = 60;

    /// <summary>The highest the images may be together, in device pixels: Windows does not place controls past 32767.</summary>
    public const int MostHeight = 32000;

    /// <summary>The smallest size of the small copy made for a thumbnail.</summary>
    public const int MinImagePixels = 272;

    /// <summary>One layout: Count thumbnails of Size × Size, each with Margin on every side, PadLeft and PadRight beside them
    /// (0 unless the column is wider than MostHeight lets them be), and whether the vertical scroll bar is shown.</summary>
    public readonly record struct Layout(int Size, int Margin, int PadLeft, int PadRight, bool Scroll, int Count)
    {
        /// <summary>The width the thumbnails take, padding included.</summary>
        public int Width => Size + 2 * Margin + PadLeft + PadRight;

        /// <summary>The height of all thumbnails.</summary>
        public int ContentHeight => Count * (Size + 2 * Margin);
    }

    /// <summary>The layout for count thumbnails in a column of width × height (inside the border). margin is the space on each
    /// side of a thumbnail and scrollBar the width of the vertical scroll bar (all in device pixels). The scroll bar is
    /// decided once from the full width, so showing it never makes it go away again (no flicker): when it is needed, the
    /// thumbnails take the width that is left.</summary>
    public static Layout Fit(int width, int height, int count, int margin, int scrollBar)
    {
        var full = Column(width, count, margin, scroll: false);
        return full.ContentHeight <= height ? full : Column(width - scrollBar, count, margin, scroll: true);
    }

    static Layout Column(int width, int count, int margin, bool scroll)
    {
        var size = Math.Clamp(width - 2 * margin, 1, MostHeight / MaxImages - 2 * margin);
        var left = Math.Max(0, width - size - 2 * margin);
        return new Layout(size, margin, left / 2, left - left / 2, scroll, count);
    }

    /// <summary>The long side of the small copy for a thumbnail of size: never smaller than the thumbnail (so a wide
    /// window does not blow up a small picture), rounded up to steps of 128 so it is not made again for every pixel
    /// of a resize.</summary>
    public static int ImagePixels(int size) => Math.Max(MinImagePixels, (Math.Max(1, size) + 127) / 128 * 128);
}
