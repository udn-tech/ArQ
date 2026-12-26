using ArQ.UI.Core;

namespace ArQ.UI.WindowTests;

/// <summary>The check box of the fast mode and the list of precisions in the main window: kept in the settings file, and
/// each on its own.</summary>
public class FastModeTests
{
    [Fact]
    public void TheFastModeIsRememberedWhenTheWindowOpensAgain() => WithSettings(file =>
    {
        foreach (var (before, after) in new[] { (false, true), (true, false), (false, false) })
        {
            // the window is not shown, so it starts no engine and opens no port
            using var main = new MainForm(new DataFolder(Path.GetDirectoryName(file)!));
            var box = Find<CheckBox>(main, "fast");
            Assert.Equal(before, box.Checked);
            Assert.NotEqual("", box.Text);
            box.Checked = after;
            if (before == after)
                continue;
            var saved = AppSettings.Load(file);
            Assert.Equal((after, "16bit"), (saved.Fast, saved.Precision));
        }
    });

    [Fact]
    public void ThePrecisionIsRememberedWhenTheWindowOpensAgain() => WithSettings(file =>
    {
        foreach (var (before, after) in new[] { ("16bit", "4bit"), ("4bit", "auto"), ("auto", "8bit"), ("8bit", "5bit"), ("5bit", "16bit"), ("16bit", "16bit") })
        {
            using var main = new MainForm(new DataFolder(Path.GetDirectoryName(file)!));
            var list = Find<ComboBox>(main, "precision");
            var words = list.Items.Cast<object>().Select(list.GetItemText).ToArray();
            Assert.Equal(Precisions.All.Length, words.Length);
            Assert.Equal(["16", "8", "5", "4"], words.Skip(1).Select(w => new string(w!.Where(char.IsDigit).ToArray())));
            Assert.Equal(before, Precisions.All[list.SelectedIndex]);
            list.SelectedIndex = Array.IndexOf(Precisions.All, after);
            if (before == after)
                continue;
            var saved = AppSettings.Load(file);
            Assert.Equal((after, false), (saved.Precision, saved.Fast));
        }
    });

    [Theory]
    [InlineData("true", "auto")]
    [InlineData("false", "16bit")]
    public void TheCheckBoxOfTheOlderVersionPicksTheItem(string was, string expected) => WithSettings(file =>
    {
        File.WriteAllText(file, $$"""{"auto8Bit": {{was}}}""");
        using var main = new MainForm(new DataFolder(Path.GetDirectoryName(file)!));
        Assert.Equal(expected, Precisions.All[Find<ComboBox>(main, "precision").SelectedIndex]);
    });

    [Theory]
    [InlineData("ja")]
    [InlineData("en")]
    public void BothAreOnOneLine(string language) => WithSettings(file =>
    {
        File.WriteAllText(file, $$"""{"language": "{{language}}"}""");
        using var main = new MainForm(new DataFolder(Path.GetDirectoryName(file)!)) { WorkingArea = () => new Rectangle(0, 0, 4000, 3000) };
        main.OpenAtContent();
        main.Width = main.MinimumSize.Width;
        var (box, list) = (Find<CheckBox>(main, "fast"), Find<ComboBox>(main, "precision"));
        Assert.Same(box.Parent, list.Parent);
        Assert.True(box.Right < list.Left);
        Assert.InRange(box.Top + box.Height / 2, list.Top, list.Bottom);
        Assert.True(list.Right <= list.Parent!.ClientSize.Width, $"{list.Bounds} in {list.Parent.ClientSize}");
    });

    static T Find<T>(MainForm main, string name) where T : Control => (T)main.Controls.Find(name, true).Single();

    static void WithSettings(Action<string> test) => ImageViewerTests.OnWindowThread(() =>
    {
        var dir = Directory.CreateTempSubdirectory("arqui-fast-");
        try
        {
            test(Path.Combine(dir.FullName, "settings.json"));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    });
}
