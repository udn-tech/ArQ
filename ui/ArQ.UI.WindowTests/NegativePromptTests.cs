using System.Reflection;
using System.Text.Json;
using ArQ.UI.Core;
using static ArQ.UI.Tests.FakeModels;

namespace ArQ.UI.WindowTests;

/// <summary>The box for the negative prompt in the main window: kept for each tab, sent with the request, and the line under
/// it says when it makes a step take longer.</summary>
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
    public void TheLineSaysWhenItTakesLonger() => WithModels((file, _) =>
    {
        using var main = Open(file);
        var words = new Localizer("en");
        foreach (var (edit, model, lora, slower) in new[]
        {
            (false, "qwen_image_2.1_bf16.safetensors", "", true),
            (false, "qwen_image_2512_fp8_e4m3fn.safetensors", "", false),
            (false, "qwen_image_2512_fp8_e4m3fn.safetensors", Lightning, true),
            (true, "qwen_image_2.1_bf16.safetensors", "", true),
            (true, "qwen_image_edit_2511_bf16.safetensors", "", false),
            (true, "qwen_image_edit_2511_bf16.safetensors", Lightning, true),
            (true, "Qwen-Rapid-AIO-example.safetensors", "", true),
        })
        {
            Pick(main, edit, model);
            var loras = Find<LoraEditor>(main, edit ? "editLoras" : "t2iLoras");
            loras.Value = lora.Length > 0 ? [new LoraChoice(lora, 1)] : [];
            Box(main, edit).Text = " ";
            var note = Find<Label>(main, edit ? "editNegativeNote" : "t2iNegativeNote");
            var r = new GenerationRequest
            {
                Mode = edit ? Mode.Edit : Mode.T2I, Model = model, Loras = loras.Value, Steps = (int)Find<NumericUpDown>(main, edit ? "editSteps" : "t2iSteps").Value, ModelIsCheckpoint = model.Contains("AIO"),
                Runtime = model.Contains("2.1") ? QwenRuntime.Qwen21 : QwenRuntime.Qwen25xx,
            };
            var cfg = WorkflowBuilder.NegativeCfg(r).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
            var weak = WorkflowBuilder.NegativeIsWeak(r) ? words.T("negativeWeak") : "";
            Assert.Equal(slower && !model.Contains("2.1"), weak.Length > 0);
            Assert.Equal(slower ? words.T("negativeEmptySlower", cfg) + weak : words.T("negativeEmpty"), note.Text);
            Assert.Equal(SystemColors.GrayText, note.ForeColor);
            Box(main, edit).Text = "plants";
            Assert.Equal(slower ? words.T("negativeSlower", cfg) + weak : words.T("negativeSame"), note.Text);
            Assert.Equal(slower ? Color.DarkOrange : SystemColors.GrayText, note.ForeColor);
        }
    });

    /// <summary>With the words left as they are, the line follows the steps and the LoRAs too.</summary>
    [Fact]
    public void TheNoteFollowsTheStepsAndTheLoras() => WithModels((file, _) =>
    {
        using var main = Open(file);
        var words = new Localizer("en");
        var note = Find<Label>(main, "editNegativeNote");
        var steps = Find<NumericUpDown>(main, "editSteps");
        Box(main, edit: true).Text = "plants";
        Pick(main, edit: true, "qwen_image_2.1_bf16.safetensors");
        steps.Value = WorkflowBuilder.NegativeSteps21;
        Assert.Equal(words.T("negativeSlower", "4"), note.Text);
        steps.Value = WorkflowBuilder.NegativeSteps21 - 1;
        Assert.Equal(words.T("negativeSlower", "2") + words.T("negativeWeak"), note.Text);
        steps.Value = 8;
        Assert.Equal(words.T("negativeSlower", "1.5") + words.T("negativeWeak"), note.Text);

        Pick(main, edit: true, "qwen_image_edit_2511_bf16.safetensors");
        Assert.Equal(words.T("negativeSame"), note.Text);
        var loras = Find<LoraEditor>(main, "editLoras");
        loras.SetAvailable([Lightning]);
        typeof(LoraEditor).GetMethod("AddPicked", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(loras, null); // the "Add" button
        Assert.Equal(words.T("negativeSlower", "2") + words.T("negativeWeak"), note.Text);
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

    const string Lightning = "Qwen-Image-Edit-2511-Lightning-4steps-V1.0-bf16.safetensors";

    static TextBox Box(MainForm main, bool edit) => Find<TextBox>(main, edit ? "editNegative" : "t2iNegative");

    static T Find<T>(MainForm main, string name) where T : Control => (T)main.Controls.Find(name, true).Single();

    static object? Call(MainForm main, string method, params object[] args) =>
        typeof(MainForm).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(main, args);

    static void Pick(MainForm main, bool edit, string model)
    {
        var list = Find<ComboBox>(main, edit ? "editModel" : "t2iModel");
        list.SelectedIndex = list.Items.Cast<ModelFile>().ToList().FindIndex(m => m.Name == model);
        Assert.Equal(model, (list.SelectedItem as ModelFile)?.Name);
    }

    /// <summary>The main window with its models listed. It is not shown, so it starts no engine and opens no port.</summary>
    static MainForm Open(string file)
    {
        var main = new MainForm(file);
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
            Safetensors(Path.Combine(data, "Models", "Lora", Lightning), QwenLoraKey);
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
