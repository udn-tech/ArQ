using System.Reflection;
using System.Text.Json;
using ArQ.UI.Core;
using static ArQ.UI.Tests.FakeModels;

namespace ArQ.UI.WindowTests;

/// <summary>The box for the negative prompt in the main window: kept for each tab and sent with the
/// request.</summary>
public class NegativePromptTests
{
    [Fact]
    public void EachTabRemembersItsOwn() => WithModels((file, _) =>
    {
        using (var main = Open(file))
        {
            Assert.Equal(("", ""), (Box(main, edit: true).Text, Box(main, edit: false).Text));
            Box(main, edit: true).Text = "plants, lamp";
            Box(main, edit: false).Text = "text\r\nlogo";
            Call(main, "SaveSettings");
        }
        using (var again = Open(file))
            Assert.Equal(("plants, lamp", "text\r\nlogo"), (Box(again, edit: true).Text, Box(again, edit: false).Text));
    });

    [Fact]
    public void TheRequestHasWhatIsWritten() => WithModels((file, _) =>
    {
        using var main = Open(file);
        Find<TextBox>(main, "t2iPrompt").Text = "a room";
        Box(main, edit: true).Text = "the other tab";
        Assert.Equal("", ((GenerationRequest)Call(main, "BuildRequest")!).NegativePrompt);
        Box(main, edit: false).Text = " plants, lamp\r\n";
        Assert.Equal("plants, lamp", ((GenerationRequest)Call(main, "BuildRequest")!).NegativePrompt);
    });

    static TextBox Box(MainForm main, bool edit) => Find<TextBox>(main, edit ? "editNegative" : "t2iNegative");

    static T Find<T>(MainForm main, string name) where T : Control => (T)main.Controls.Find(name, true).Single();

    static object? Call(MainForm main, string method, params object[] args) =>
        typeof(MainForm).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(main, args);

    /// <summary>The main window with its models listed. It is not shown, so it starts no engine and opens no port.</summary>
    static MainForm Open(string file)
    {
        var main = new MainForm(new DataFolder(Path.GetDirectoryName(file)!));
        var scan = (Task)Call(main, "RescanAsync", false)!;
        for (var i = 0; i < 1000 && !scan.IsCompleted; i++)
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }
        scan.GetAwaiter().GetResult();
        return main;
    }

    static void WithModels(Action<string, string> test) => ImageViewerTests.OnWindowThread(() =>
    {
        var dir = Directory.CreateTempSubdirectory("arqui-negative-");
        try
        {
            var data = WithQwen21(dir.FullName);
            var file = Path.Combine(dir.FullName, "settings.json");
            File.WriteAllText(file, JsonSerializer.Serialize(new { language = "en", modelFolder = data }));
            test(file, data);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    });
}
