using ArQ.UI.Core;

namespace ArQ.UI.WindowTests;

/// <summary>The check box of the fast mode in the main window: off at first, and kept in the settings file.</summary>
public class FastModeTests
{
    [Fact]
    public void TheCheckBoxIsRememberedWhenTheWindowOpensAgain() => ImageViewerTests.OnWindowThread(() =>
    {
        var dir = Directory.CreateTempSubdirectory("arqui-fast-");
        var file = Path.Combine(dir.FullName, "settings.json");
        try
        {
            foreach (var (before, after) in new[] { (false, true), (true, false), (false, false) })
            {
                // the window is not shown, so it starts no engine and opens no port
                using var main = new MainForm(file);
                var box = (CheckBox)main.Controls.Find("fast", true).Single();
                Assert.Equal(before, box.Checked);
                Assert.NotEqual("", box.Text);
                box.Checked = after;
                if (before != after)
                    Assert.Equal(after, AppSettings.Load(file).Fast);
            }
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    });
}
