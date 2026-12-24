using System.Drawing;
using System.Text.RegularExpressions;
using ArQ.UI.Core;

namespace ArQ.UI.Tests;

public class ExifOrientationTests
{
    [Theory]
    [InlineData(6, false)]
    [InlineData(8, false)]
    [InlineData(6, true)]
    [InlineData(8, true)]
    public void PortraitPhotoIsTall(int orientation, bool bigEndian)
    {
        var jpeg = Photos.Jpeg(640, 480, orientation, bigEndian);
        Assert.Equal(orientation, ExifOrientation.Read(jpeg));
        // the stored size stays what sd.cpp would see; the shown size is portrait
        Assert.Equal(new ImageSize(640, 480), ImageInfo.Size(jpeg));
        Assert.Equal(new ImageSize(480, 640), ImageInfo.UprightSize(jpeg));
    }

    [Theory]
    [InlineData(6)]
    [InlineData(8)]
    public void UprightTurnsAndSendsThePortrait(int orientation)
    {
        var jpeg = Photos.Jpeg(640, 480, orientation);
        var turns = new List<int>();
        var (bytes, size) = ExifOrientation.Upright(jpeg, (b, o) =>
        {
            turns.Add(o);
            return Photos.TurnedPng(b, o);
        });
        Assert.Equal([orientation], turns);
        Assert.Equal(new ImageSize(480, 640), size);
        Assert.Equal(new ImageSize(480, 640), ImageInfo.Size(bytes));
    }

    [Fact]
    public void NoTagOrOneKeepsTheSameBytes()
    {
        foreach (var jpeg in new[] { Photos.Jpeg(640, 480, null), Photos.Jpeg(640, 480, 1) })
        {
            var (bytes, size) = ExifOrientation.Upright(jpeg, (_, _) => throw new InvalidOperationException("must not turn"));
            Assert.Same(jpeg, bytes);
            Assert.Equal(new ImageSize(640, 480), size);
            Assert.Equal(new ImageSize(640, 480), ImageInfo.UprightSize(jpeg));
        }
        // not a JPEG, broken, a bad value
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAQAAAADCAIAAAA7ljmRAAAAEklEQVR4nGP8z4AATEhsPBwAM9EBBRbIa6wAAAAASUVORK5CYII=");
        Assert.Equal(1, ExifOrientation.Read(png));
        Assert.Equal(1, ExifOrientation.Read([0xFF, 0xD8, 0xFF, 0xE1, 0x00]));
        Assert.Equal(1, ExifOrientation.Read(Photos.Jpeg(640, 480, 9)));
        var (same, _) = ExifOrientation.Upright(png, (_, _) => throw new InvalidOperationException());
        Assert.Same(png, same);
    }

    [Fact]
    public void TurnFailureSendsTheBytesAsTheyAre()
    {
        var jpeg = Photos.Jpeg(640, 480, 6);
        var (bytes, size) = ExifOrientation.Upright(jpeg, (_, _) => throw new OutOfMemoryException("GDI+ cannot read it"));
        Assert.Same(jpeg, bytes);
        Assert.Equal(new ImageSize(640, 480), size);
    }

    /// <summary>Turn says what GDI+ RotateFlip does (turn clockwise, then mirror left and right); following it must
    /// give the EXIF meaning of each orientation for every pixel.</summary>
    [Fact]
    public void TurnMatchesTheExifMeaning()
    {
        const int w = 3, h = 2;
        // where a stored pixel (x, y) is shown, by the EXIF definition (CIPA DC-008)
        (int, int) Exif(int o, int x, int y) => o switch
        {
            1 => (x, y),
            2 => (w - 1 - x, y),
            3 => (w - 1 - x, h - 1 - y),
            4 => (x, h - 1 - y),
            5 => (y, x),
            6 => (h - 1 - y, x),
            7 => (h - 1 - y, w - 1 - x),
            8 => (y, w - 1 - x),
            _ => throw new ArgumentException(),
        };
        (int, int) Gdi(int o, int x, int y)
        {
            var (degrees, flip) = ExifOrientation.Turn(o);
            var (nx, ny, nw) = degrees switch
            {
                0 => (x, y, w),
                90 => (h - 1 - y, x, h),
                180 => (w - 1 - x, h - 1 - y, w),
                270 => (y, w - 1 - x, h),
                _ => throw new ArgumentException(),
            };
            return flip ? (nw - 1 - nx, ny) : (nx, ny);
        }
        for (var o = 1; o <= 8; o++)
        {
            for (var x = 0; x < w; x++)
                for (var y = 0; y < h; y++)
                    Assert.Equal(Exif(o, x, y), Gdi(o, x, y));
            Assert.Equal(o >= 5, ExifOrientation.SwapsSides(o));
        }
    }
}

public class CompareViewTests
{
    [Fact]
    public void PartsChangeWithTheMode()
    {
        Assert.Equal(["viewerCompare", "viewerResultCaption", "viewerResult"], CompareView.Parts(CompareMode.Single, true));
        Assert.Equal(["viewerCompare", "viewerSourceCaption", "viewerSource", "viewerResultCaption", "viewerResult"],
            CompareView.Parts(CompareMode.SideBySide, true));
        var slide = CompareView.Parts(CompareMode.Slide, true);
        Assert.Contains("viewerSlider", slide);
        Assert.DoesNotContain("viewerSource", slide);
        Assert.DoesNotContain("viewerResult", slide);
        Assert.Contains("viewerSourceCaption", slide);
        // every mode has its own button with words in both languages
        foreach (var m in CompareView.Modes)
        {
            Assert.True(Localizer.Load("en").ContainsKey(CompareView.WordKey(m)));
            Assert.True(Localizer.Load("ja").ContainsKey(CompareView.WordKey(m)));
        }
        Assert.Equal(3, CompareView.Modes.Select(CompareView.ButtonName).Distinct().Count());
    }

    [Fact]
    public void T2IHasNoSwitch()
    {
        Assert.False(CompareView.ShowsSwitch(hasSource: false));
        Assert.True(CompareView.ShowsSwitch(hasSource: true));
        foreach (var m in CompareView.Modes)
            Assert.Equal(["viewerResultCaption", "viewerResult"], CompareView.Parts(m, hasSource: false));
    }

    [Fact]
    public void ModeIsKeptInTheSettings()
    {
        using var t = new TempDir();
        var path = Path.Combine(t.Path, "settings.json");
        var s = AppSettings.Load(path);
        // side by side until the user picks another
        Assert.Equal("side", s.ViewerCompare);
        Assert.Equal(CompareMode.SideBySide, CompareView.Parse(s.ViewerCompare));
        foreach (var m in CompareView.Modes)
        {
            s.ViewerCompare = CompareView.Key(m);
            s.Save(path);
            Assert.Equal(m, CompareView.Parse(AppSettings.Load(path).ViewerCompare));
        }
        s.ViewerCompare = "zoom";
        s.Save(path);
        Assert.Equal("side", AppSettings.Load(path).ViewerCompare);
    }

    [Fact]
    public void SourceIsFittedIntoTheResultFrame()
    {
        var box = new Rectangle(10, 20, 800, 600);
        // a portrait result in a wide box: full height, in the middle
        var frame = CompareView.Fit(box, new Size(768, 1024));
        Assert.Equal(600, frame.Height);
        Assert.Equal(450, frame.Width);
        Assert.Equal(10 + (800 - 450) / 2, frame.X);
        // a source of another size (larger, nearly the same ratio) stays inside the same frame
        var inner = CompareView.Fit(frame, new Size(3000, 4032));
        Assert.True(frame.Contains(inner));
        Assert.True(inner.Width >= frame.Width - 2 || inner.Height >= frame.Height - 2);
    }

    [Fact]
    public void DividerStaysInsideAndKeepsItsShare()
    {
        var frame = new Rectangle(100, 0, 400, 300);
        // dragged past either end: it stops at the end
        Assert.Equal(0, CompareView.SplitAt(frame, -500));
        Assert.Equal(1, CompareView.SplitAt(frame, 5000));
        Assert.Equal(frame.Left, CompareView.DividerX(frame, CompareView.SplitAt(frame, -500)));
        Assert.Equal(frame.Right, CompareView.DividerX(frame, CompareView.SplitAt(frame, 5000)));
        Assert.Equal(0.5, CompareView.ClampSplit(double.NaN));
        // the window grows: the divider stays at the same place in the picture
        var split = CompareView.SplitAt(frame, 200);
        Assert.Equal(0.25, split);
        var larger = new Rectangle(50, 0, 800, 600);
        Assert.Equal(50 + 200, CompareView.DividerX(larger, split));
    }
}

public class ViewerStepsTests
{
    [Fact]
    public void StepsFollowTheThumbnailsAndStopAtTheEnds()
    {
        string a = "a", b = "b", c = "c";
        string[] images = [a, b, c];
        Assert.Same(b, ViewerSteps.Neighbour(images, a, 1));
        Assert.Same(c, ViewerSteps.Neighbour(images, b, 1));
        Assert.Same(a, ViewerSteps.Neighbour(images, b, -1));
        // no going round
        Assert.Null(ViewerSteps.Neighbour(images, a, -1));
        Assert.Null(ViewerSteps.Neighbour(images, c, 1));
        Assert.Null(ViewerSteps.Neighbour(images, b, 0));
        // one image alone, none at all
        Assert.Null(ViewerSteps.Neighbour([a], a, -1));
        Assert.Null(ViewerSteps.Neighbour([a], a, 1));
        Assert.Null(ViewerSteps.Neighbour([], a, -1));
        Assert.Null(ViewerSteps.Neighbour([], a, 1));
    }

    [Fact]
    public void TheListMayChangeWhileAnImageIsShown()
    {
        string a = "a", b = "b", c = "c";
        var images = new List<string> { a, b };
        Assert.Null(ViewerSteps.Neighbour(images, b, 1));
        images.Add(c);
        Assert.Same(c, ViewerSteps.Neighbour(images, b, 1));
        // the shown one was the oldest and went: the oldest that is left comes next, nothing before it
        images.Remove(a);
        Assert.Same(b, ViewerSteps.Neighbour(images, a, 1));
        Assert.Null(ViewerSteps.Neighbour(images, a, -1));
        images.Remove(b);
        Assert.Same(c, ViewerSteps.Neighbour(images, a, 1));
    }

    /// <summary>Two images with the same values are still two images.</summary>
    [Fact]
    public void ImagesAreToldApartByThemselvesNotTheirValues()
    {
        byte[] png = [1];
        var one = new GeneratedImage("x.png", 1, 8, 8, 4, png);
        var two = one with { };
        Assert.Equal(one, two);
        Assert.Same(two, ViewerSteps.Neighbour([one, two], one, 1));
        Assert.Null(ViewerSteps.Neighbour([one, two], two, 1));
    }

    [Fact]
    public void OnlyTheSideNearTheMouse()
    {
        var band = new Rectangle(0, 50, 900, 500);
        Assert.Equal(-1, ViewerSteps.Side(band, new Point(0, 300), 120));
        Assert.Equal(-1, ViewerSteps.Side(band, new Point(119, 50), 120));
        Assert.Equal(0, ViewerSteps.Side(band, new Point(120, 300), 120));
        Assert.Equal(0, ViewerSteps.Side(band, new Point(450, 300), 120));
        Assert.Equal(0, ViewerSteps.Side(band, new Point(779, 300), 120));
        Assert.Equal(1, ViewerSteps.Side(band, new Point(780, 300), 120));
        Assert.Equal(1, ViewerSteps.Side(band, new Point(899, 549), 120));
        // outside: past the sides, over the switch, over the buttons
        foreach (var p in new[] { new Point(-1, 300), new Point(900, 300), new Point(10, 49), new Point(890, 550) })
            Assert.Equal(0, ViewerSteps.Side(band, p, 120));
        // a narrow window keeps a middle without arrows
        Assert.Equal(0, ViewerSteps.Side(new Rectangle(0, 0, 90, 90), new Point(45, 45), 120));
        Assert.Equal(0, ViewerSteps.Side(Rectangle.Empty, Point.Empty, 120));
    }

    [Theory]
    [InlineData(100)]
    [InlineData(125)]
    [InlineData(150)]
    [InlineData(200)]
    public void ArrowsStayInTheFreeSpaceBesideThePictures(int percent)
    {
        int Scaled(int v) => v * percent / 100;
        var band = new Rectangle(1, 60, Scaled(900), Scaled(500));
        var space = Scaled(12 + ViewerSteps.Gutter);
        var size = Scaled(ViewerSteps.ArrowSize);
        var pictures = Rectangle.FromLTRB(band.Left + space, band.Top, band.Right - space, band.Bottom);
        foreach (var step in new[] { -1, 1 })
        {
            var arrow = ViewerSteps.Arrow(band, space, Scaled(700), size, step);
            Assert.True(band.Contains(arrow));
            Assert.False(pictures.IntersectsWith(arrow));
            Assert.Equal(step, ViewerSteps.Side(band, new Point(arrow.Left + size / 2, arrow.Top + size / 2), Scaled(ViewerSteps.Zone)));
        }
    }

    [Fact]
    public void ArrowsKeepTheirHeightWhenThePromptGetsLonger()
    {
        var a = ViewerSteps.Arrow(new Rectangle(0, 50, 900, 500), 48, 700, 40, 1);
        var b = ViewerSteps.Arrow(new Rectangle(0, 50, 900, 420), 48, 700, 40, 1);
        Assert.Equal(a, b);
        // but never outside the pictures' part, however little is left of it
        Assert.Equal(160, ViewerSteps.Arrow(new Rectangle(0, 50, 900, 150), 48, 700, 40, 1).Top);
        Assert.Equal(50, ViewerSteps.Arrow(new Rectangle(0, 50, 900, 10), 48, 700, 40, 1).Top);
    }
}

public class ThumbGridTests
{
    [Theory]
    [InlineData(1000, 3)]
    [InlineData(977, 3)]
    [InlineData(1500, 4)]
    [InlineData(2000, 6)]
    [InlineData(141, 3)]
    [InlineData(100, 3)]
    public void ColumnsFillTheWidthExactly(int width, int margin)
    {
        var target = ThumbGrid.Target;
        var g = ThumbGrid.Fit(width, 2000, 5, target, margin, 17);
        Assert.False(g.Scroll);
        // as many columns of about 136 as fit, and the rows end at the right edge (the rest is split as padding)
        Assert.Equal(Math.Max(1, width / (target + 2 * margin)), g.Columns);
        Assert.Equal(width, g.Width);
        Assert.InRange(g.PadLeft + g.PadRight, 0, g.Columns - 1);
        Assert.InRange(Math.Abs(g.PadLeft - g.PadRight), 0, 1);
        if (width >= target + 2 * margin)
            Assert.InRange(g.Size, target, 2 * target + 2 * margin);
    }

    [Fact]
    public void WrapsAndScrollsDownNeverSideways()
    {
        // 30 images in a box 1000 wide: 7 columns, 5 rows, more than 400 high, so the scroll bar is taken off the width
        var g = ThumbGrid.Fit(1000, 400, 30, 136, 3, 17);
        Assert.True(g.Scroll);
        Assert.Equal(1000 - 17, g.Width);
        Assert.Equal((983 / 142), g.Columns);
        Assert.Equal((30 + g.Columns - 1) / g.Columns, g.Rows);
        Assert.True(g.ContentHeight > 400);
        // what fits needs no scroll bar and takes the whole width
        var few = ThumbGrid.Fit(1000, 400, 7, 136, 3, 17);
        Assert.False(few.Scroll);
        Assert.Equal(1, few.Rows);
        Assert.Equal(1000, few.Width);
    }

    [Fact]
    public void ScrollBarDecidedFromTheFullWidth()
    {
        // rows that do not fit at the full width keep the scroll bar even if the narrower rows would just fit
        // (otherwise the bar would come and go)
        for (var height = 100; height < 1200; height += 7)
            for (var count = 1; count <= 60; count += 3)
            {
                var g = ThumbGrid.Fit(990, height, count, 136, 3, 17);
                var full = ThumbGrid.Fit(990, int.MaxValue, count, 136, 3, 17);
                Assert.Equal(full.ContentHeight > height, g.Scroll);
                Assert.Equal(g.Scroll ? 990 - 17 : 990, g.Width);
            }
    }

    [Fact]
    public void ImageRowTakesTheRest()
    {
        // window 940 inside, padding 16, the other rows 600: the images get the other 324
        Assert.Equal(324, ThumbGrid.RowHeight(940, 16, 600, 170));
        // never under one row of thumbnails (the window scrolls instead)
        Assert.Equal(170, ThumbGrid.RowHeight(700, 16, 600, 170));
    }

    [Theory]
    [InlineData(100)]
    [InlineData(136)]
    [InlineData(272)]
    [InlineData(273)]
    [InlineData(500)]
    [InlineData(1900)]
    public void SmallCopyIsNeverSmallerThanTheThumbnail(int size)
    {
        var px = ThumbGrid.ImagePixels(size);
        Assert.True(px >= size);
        Assert.True(px >= ThumbGrid.MinImagePixels);
        Assert.Equal(0, px % 128 == 0 || px == ThumbGrid.MinImagePixels ? 0 : 1);
    }

    /// <summary>The window lays the images out with ThumbGrid: rows that wrap, the last row of the window filled.</summary>
    [Fact]
    public void WindowWrapsTheImagesAndFillsTheRest()
    {
        var source = File.ReadAllText(Path.Combine(Repo.Root, "ui", "ArQ.UI", "MainForm.cs"));
        Assert.Matches(@"FlowLayoutPanel thumbs = new\(\) \{[^}]*WrapContents = true", source);
        Assert.Contains("ThumbGrid.Fit(", source);
        Assert.Contains("ThumbGrid.RowHeight(", source);
        Assert.Contains("ThumbGrid.ImagePixels(", source);
        // no fixed 272 copies and no scrolling to the right end any more
        Assert.DoesNotMatch(new Regex(@"Thumbnail\(img\.Png, 272\)"), source);
        Assert.DoesNotContain("DisplayRectangle.Width, 0", source);
    }
}
