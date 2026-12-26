using System.Reflection;
using System.Text.Json;
using ArQ.UI.Core;

namespace ArQ.UI.WindowTests;

/// <summary>The main window: all of it is seen when it opens, the made images stand in the column at the right, and the
/// boxes are as high as their lines. The window is not shown, so it starts no engine and opens no port.</summary>
public class WindowLayoutTests
{
    [Theory]
    [InlineData("ja", 1600, 1000)]
    [InlineData("en", 1600, 1000)]
    [InlineData("ja", 1366, 728)]
    [InlineData("en", 1366, 728)]
    [InlineData("ja", 1280, 720)]
    [InlineData("en", 1280, 720)]
    public void EverythingFitsWhenItOpens(string language, int width, int height) => WithWindow(language, width, height, main =>
    {
        Assert.True(main.WorkingArea!().Contains(main.Bounds), $"{main.Bounds}");
        AssertColumn(main);
        AssertRowsFit(main);
        AssertNotCut(main);
        // the other language, and back
        var list = Find<ComboBox>(main, "language");
        foreach (var i in new[] { 1 - list.SelectedIndex, list.SelectedIndex })
        {
            list.SelectedIndex = i;
            AssertRowsFit(main);
            AssertNotCut(main);
        }
        // the narrowest window
        main.Width = main.MinimumSize.Width;
        AssertColumn(main);
        AssertNotCut(main);
    });

    [Fact]
    public void TheBoxesHaveTheirLinesAndOneWidth() => WithWindow("en", 1600, 1000, main =>
    {
        foreach (var tab in new[] { "t2i", "edit" })
        {
            OpenTab(main, tab);
            var (prompt, negative) = (Find<TextBox>(main, tab + "Prompt"), Find<TextBox>(main, tab + "Negative"));
            AssertLines(prompt, WindowPlan.PromptLines);
            AssertLines(negative, WindowPlan.NegativeLines);
            Assert.Equal(prompt.Width, negative.Width);
            // narrower and back (a window cannot get wider than the screen the tests run on)
            main.MinimumSize = Size.Empty;
            var (wide, before) = (main.Width, prompt.Width);
            main.Width = wide - 100;
            Assert.InRange(prompt.Width, before - 100, before - 50);
            Assert.Equal(prompt.Width, negative.Width);
            main.Width = wide;
            Assert.Equal((before, before), (prompt.Width, negative.Width));
        }
    });

    [Fact]
    public void TheEdgeMakesThePromptHigherAndBack() => WithWindow("en", 1600, 1000, main =>
    {
        var (prompt, edge, tabs) = (Find<TextBox>(main, "t2iPrompt"), Find<Panel>(main, "t2iPromptEdge"), Find<TabControl>(main, "tabs"));
        var (height, tabsHeight, size, other) = (prompt.Height, tabs.Height, main.Size, Find<TextBox>(main, "editPrompt").Height);
        Assert.Equal(Cursors.SizeNS, edge.Cursor);
        Drag(edge, 400);
        Assert.Equal(height + 400, prompt.Height);
        Assert.InRange(tabs.Height, tabsHeight + 200, tabsHeight + 400);
        Assert.Equal((size, other), (main.Size, Find<TextBox>(main, "editPrompt").Height));
        AssertColumn(main);
        Drag(edge, -150);
        Assert.Equal(height + 250, prompt.Height);
        // not under its five lines
        Drag(edge, -900);
        Assert.Equal((height, tabsHeight), (prompt.Height, tabs.Height));
    });

    [Theory]
    [InlineData("ja", "t2i")]
    [InlineData("en", "t2i")]
    [InlineData("ja", "video")] // the tab open last
    [InlineData("en", "video")]
    public void TheListsOfAVideoShowTheirWholeWords(string language, string tab) => WithWindow(language, 1600, 1000, main =>
    {
        Find<TabControl>(main, "tabs").SelectedTab = Find<TabPage>(main, "videoTab");
        Application.DoEvents();
        foreach (var name in new[] { "videoWay", "videoSeconds", "videoSize", "videoShape" })
        {
            var list = Find<ComboBox>(main, name);
            var words = list.Items.Cast<object>().Max(i => TextRenderer.MeasureText(list.GetItemText(i), list.Font).Width);
            var room = list.Width - SystemInformation.GetVerticalScrollBarWidthForDpi(list.DeviceDpi);
            Assert.True(words <= room, $"{name}: {words} in {room}");
        }
    }, tab);

    [Theory]
    [InlineData("ja")]
    [InlineData("en")]
    public void TheDetailsOfAVideoUnfoldInsideTheTab(string language) => WithWindow(language, 1600, 1000, main =>
    {
        var tabs = Find<TabControl>(main, "tabs");
        tabs.SelectedTab = Find<TabPage>(main, "videoTab");
        var page = tabs.SelectedTab!;
        foreach (var open in new[] { true, false })
        {
            Find<CheckBox>(main, "videoDetails").Checked = open;
            Application.DoEvents();
            Assert.True(Find<VideoTab>(main, "videoRows").Bottom <= page.ClientSize.Height, $"{open}: {Find<VideoTab>(main, "videoRows").Bounds} in {page.ClientSize}");
            AssertRowsFit(main);
        }
    });

    [Fact]
    public void TheLoraListShowsThreeWholeRows() => WithWindow("en", 1600, 1000, main =>
    {
        foreach (var tab in new[] { "t2i", "edit" })
        {
            OpenTab(main, tab);
            var editor = Find<LoraEditor>(main, tab + "Loras");
            var list = (ListView)editor.Controls.Find("loraList", true).Single();
            editor.Value = [new("a", 1), new("b", 1), new("c", 1), new("d", 1)];
            Assert.InRange(list.ClientSize.Height, list.GetItemRect(2).Bottom, list.GetItemRect(3).Bottom - 1);
            Assert.True(list.Bottom <= editor.ClientSize.Height, $"{list.Bounds} in {editor.ClientSize}");
        }
    });

    [Fact]
    public void TheImagesStandInOneColumnTheNewestLast() => WithWindow("en", 1600, 1000, main =>
    {
        var column = Find<FlowLayoutPanel>(main, "thumbs");
        var size = main.Size;
        using var picture = new Bitmap(64, 48);
        using var png = new MemoryStream();
        picture.Save(png, System.Drawing.Imaging.ImageFormat.Png);
        var made = Enumerable.Range(1, ThumbColumn.MaxImages + 2).Select(i => new GeneratedImage($"{i}.png", i, 64, 48, 1, png.ToArray())).ToList();
        foreach (var image in made)
            Call(main, "AddThumb", image);
        var shown = column.Controls.Cast<Control>().ToList();
        Assert.Equal(made.Skip(2), shown.Select(c => (GeneratedImage)c.Tag!));
        Assert.Single(shown.Select(c => c.Left).Distinct());
        Assert.All(shown.Zip(shown.Skip(1)), p => Assert.True(p.Second.Top >= p.First.Bottom));
        Assert.All(shown, c => Assert.True(c.Left >= 0 && c.Right <= column.ClientSize.Width, $"{c.Bounds} in {column.ClientSize}"));
        Assert.Equal(size, main.Size);
        AssertColumn(main);
        AssertRowsFit(main);
    });

    /// <summary>The made images take the right side of the window from its top to its bottom, the rows the rest.</summary>
    static void AssertColumn(MainForm main)
    {
        var column = Find<Panel>(main, "thumbsColumn");
        Assert.Equal((0, main.ClientSize.Height, main.ClientSize.Width), (column.Top, column.Height, column.Right));
        Assert.True(Rows(main).Right <= column.Left);
        for (Control c = Find<FlowLayoutPanel>(main, "thumbs"); c != main; c = c.Parent!)
            Assert.NotSame(Rows(main), c);
    }

    static void AssertRowsFit(MainForm main)
    {
        var rows = Rows(main);
        var height = rows.GetRowHeights()[..^1].Sum() + rows.Padding.Vertical;
        Assert.True(height <= main.ClientSize.Height, $"rows {height} in {main.ClientSize}");
        var generate = Find<Button>(main, "generate");
        var bottom = generate.Bottom;
        for (var c = generate.Parent; c != main; c = c!.Parent)
            bottom += c!.Top;
        Assert.True(bottom <= main.ClientSize.Height, $"Generate ends at {bottom} in {main.ClientSize}");
    }

    /// <summary>The parts of the lines next to each other end inside their line.</summary>
    static void AssertNotCut(MainForm main)
    {
        void Whole(Control part) =>
            Assert.True(part.Parent!.ClientRectangle.Contains(part.Bounds), $"{part.Name} {part.Bounds} in {part.Parent.ClientSize}");
        foreach (var name in new[] { "vae", "fast", "precision", "generate", "stop", "outputOpen", "updateCheck", "language" })
            Whole(main.Controls.Find(name, true).Single());
        foreach (var tab in new[] { "t2i", "edit" })
        {
            OpenTab(main, tab);
            Whole(Find<ComboBox>(main, tab + "Model"));
            Whole(Find<LoraEditor>(main, tab + "Loras").Controls.Find("loraRemove", true).Single());
        }
        Find<TabControl>(main, "tabs").SelectedTab = Find<TabPage>(main, "videoTab");
        Application.DoEvents();
        foreach (var name in new[] { "videoWay", "videoImageBrowse", "videoImageClear", "videoSeconds", "videoSize", "videoShape", "videoOutcome", "videoDetails", "videoPrompt" })
            Whole(main.Controls.Find(name, true).Single());
        AssertRowsFit(main);
    }

    static void AssertLines(TextBox box, int lines)
    {
        box.Text = string.Join("\r\n", Enumerable.Repeat("gjp", lines + 1));
        int Top(int line) => box.GetPositionFromCharIndex(box.GetFirstCharIndexFromLine(line)).Y;
        var line = Top(1) - Top(0);
        Assert.InRange(box.ClientSize.Height, Top(0) + lines * line, Top(0) + (lines + 1) * line - 1);
    }

    /// <summary>Only an opened tab has its size, and a LoRA list whose rows can be measured.</summary>
    static void OpenTab(MainForm main, string tab)
    {
        Find<TabControl>(main, "tabs").SelectedIndex = tab == "t2i" ? 0 : 1;
        foreach (var part in Find<LoraEditor>(main, tab + "Loras").Controls.Find("loraList", true))
            _ = part.Handle;
        Application.DoEvents();
    }

    static void Drag(Panel edge, int dy)
    {
        void Mouse(string what, int y) =>
            typeof(Control).GetMethod(what, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(edge, [new MouseEventArgs(MouseButtons.Left, 1, 5, y, 0)]);
        Mouse("OnMouseDown", 2);
        var end = edge.PointToScreen(new Point(5, 2)).Y + dy;
        Mouse("OnMouseMove", edge.PointToClient(new Point(5, end)).Y);
        Mouse("OnMouseUp", 2);
    }

    static TableLayoutPanel Rows(MainForm main) =>
        (TableLayoutPanel)typeof(MainForm).GetField("root", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(main)!;

    static object? Call(MainForm main, string method, params object[] args) =>
        typeof(MainForm).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(main, args);

    static T Find<T>(MainForm main, string name) where T : Control => (T)main.Controls.Find(name, true).Single();

    /// <summary>The window as it opens on a screen of this size (at 96 DPI; larger with a higher DPI).</summary>
    static void WithWindow(string language, int width, int height, Action<MainForm> test, string tab = "t2i") => ImageViewerTests.OnWindowThread(() =>
    {
        Application.EnableVisualStyles(); // as in Program: the lists and the boxes are drawn a little differently without
        var dir = Directory.CreateTempSubdirectory("arqui-layout-");
        try
        {
            var file = Path.Combine(dir.FullName, "settings.json");
            File.WriteAllText(file, JsonSerializer.Serialize(new { language, tab, modelFolder = dir.FullName, outputFolder = dir.FullName }));
            using var main = new MainForm(new DataFolder(Path.GetDirectoryName(file)!));
            _ = main.Handle; // without it nothing is fitted later on
            _ = Find<TabControl>(main, "tabs").Handle;
            var work = new Rectangle(0, 0, main.LogicalToDeviceUnits(width), main.LogicalToDeviceUnits(height));
            main.WorkingArea = () => work;
            main.OpenAtContent();
            test(main);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    });
}
