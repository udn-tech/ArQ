using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using ArQ.UI.Core;

namespace ArQ.UI.Tests;

public class SettingsTests
{
    [Fact]
    public void RoundTrip()
    {
        using var t = new TempDir();
        var path = Path.Combine(t.Path, "ArQ-UI", "settings.json");
        var s = AppSettings.Load(path);
        Assert.StartsWith("arq_", s.ApiKey);
        Assert.False(s.ApiEnabled);
        Assert.False(s.Fast); // off until the user turns it on
        Assert.Equal("16bit", s.Precision);
        Assert.Equal(8, s.Edit.Steps);
        s.Language = "en";
        s.ModelFolder = @"C:\path\to\StabilityMatrix\Data\Models";
        s.Edit.Model = "Qwen-Rapid-AIO-example.safetensors";
        s.Edit.Loras = [new("qwen_style_lora.safetensors", 0.7)];
        s.T2I.Size = "1344x768";
        s.T2I.Aspect = "16:9";
        s.Tab = "edit";
        s.ApiEnabled = true;
        s.ApiPort = 7999;
        Assert.Equal(("", ""), (s.Edit.NegativePrompt, s.T2I.NegativePrompt));
        s.Edit.NegativePrompt = "plants, lamp";
        s.Fast = true;
        s.Precision = "4bit";
        s.Save(path);
        var back = AppSettings.Load(path);
        Assert.Equal("en", back.Language);
        Assert.Equal(s.ModelFolder, back.ModelFolder);
        Assert.Equal(s.Edit.Model, back.Edit.Model);
        Assert.Equal(s.Edit.Loras, back.Edit.Loras);
        Assert.Equal("1344x768", back.T2I.Size);
        Assert.Equal("edit", back.Tab);
        Assert.True(back.ApiEnabled);
        Assert.Equal(7999, back.ApiPort);
        Assert.Equal(("plants, lamp", ""), (back.Edit.NegativePrompt, back.T2I.NegativePrompt));
        Assert.True(back.Fast);
        Assert.Equal("4bit", back.Precision);
        Assert.Equal(s.ApiKey, back.ApiKey);
    }

    /// <summary>The check box of v1.7.0 becomes "auto" when it was on, and is not written again.</summary>
    [Theory]
    [InlineData("{}", "16bit")]
    [InlineData("""{"auto8Bit": false}""", "16bit")]
    [InlineData("""{"auto8Bit": true}""", "auto")]
    [InlineData("""{"auto8Bit": true, "precision": "8bit"}""", "8bit")]
    [InlineData("""{"precision": "3bit"}""", "16bit")]
    public void TheOldCheckBoxBecomesThePrecision(string json, string expected)
    {
        using var t = new TempDir();
        var path = Path.Combine(t.Path, "settings.json");
        File.WriteAllText(path, json);
        var s = AppSettings.Load(path);
        Assert.Equal(expected, s.Precision);
        s.Save(path);
        Assert.DoesNotContain("auto8Bit", File.ReadAllText(path));
        Assert.Equal(expected, AppSettings.Load(path).Precision);
    }

    /// <summary>LoRAs, steps, text encoder and VAE are kept apart for the two runtimes; a file from before 2.1 gets the defaults.</summary>
    [Fact]
    public void Qwen21HasItsOwnValues()
    {
        using var t = new TempDir();
        var path = Path.Combine(t.Path, "settings.json");
        File.WriteAllText(path, """{"textEncoder": "te25.safetensors", "edit": {"steps": 6, "loras": [{"name": "a.safetensors", "weight": 1}]}}""");
        var s = AppSettings.Load(path);
        Assert.Equal((6, 25, 8), (s.Edit.StepsOf(StepProfile.Qwen25xx), s.Edit.StepsOf(StepProfile.Qwen21), s.Edit.StepsOf(StepProfile.Qwen21Turbo)));
        Assert.Equal(20, s.T2I.StepsOf(StepProfile.Qwen25xx));
        Assert.Empty(s.Edit.LorasOf(QwenRuntime.Qwen21));
        Assert.Equal(4, s.Edit.StepsOf(StepProfile.RapidAio));
        s.Edit.SetSteps(StepProfile.RapidAio, 5);
        s.Edit.SetSteps(StepProfile.Qwen21, 30);
        s.Edit.SetLoras(QwenRuntime.Qwen21, [new("b.safetensors", 0.5)]);
        s.TextEncoder21 = "te21.safetensors";
        s.Save(path);
        var back = AppSettings.Load(path);
        Assert.Equal((6, 30, 8), (back.Edit.Steps, back.Edit.Steps21, back.Edit.Steps21Turbo));
        Assert.Equal(5, back.Edit.StepsRapidAio);
        Assert.Equal("a.safetensors", back.Edit.LorasOf(QwenRuntime.Qwen25xx).Single().Name);
        Assert.Equal("b.safetensors", back.Edit.LorasOf(QwenRuntime.Qwen21).Single().Name);
        Assert.Equal(("te25.safetensors", "te21.safetensors"), (back.TextEncoder, back.TextEncoder21));
    }

    [Fact]
    public void BrokenFileGivesDefaults()
    {
        using var t = new TempDir();
        var path = Path.Combine(t.Path, "settings.json");
        File.WriteAllText(path, "{ not json");
        var s = AppSettings.Load(path);
        Assert.Equal(AppSettings.DefaultApiPort, s.ApiPort);
        // the first tab (text to image) when nothing is kept
        Assert.Equal("t2i", s.Tab);
    }

    [Fact]
    public void KeysAreRandom()
    {
        var a = AppSettings.NewKey();
        Assert.Matches("^arq_[A-Za-z0-9_-]{43}$", a);
        Assert.NotEqual(a, AppSettings.NewKey());
    }
}

public class WordsTests
{
    static readonly IReadOnlyDictionary<string, string> En = Localizer.Load("en");
    static readonly IReadOnlyDictionary<string, string> Ja = Localizer.Load("ja");

    [Fact]
    public void BothLanguagesHaveTheSameKeys()
    {
        Assert.Equal(En.Keys.Order(), Ja.Keys.Order());
    }

    [Fact]
    public void NoEmptyWordsAndTheSamePlaceholders()
    {
        foreach (var key in En.Keys)
        {
            if (key == "statusRunning")
                continue; // the progress line itself is shown
            Assert.False(string.IsNullOrWhiteSpace(En[key]), "en " + key);
            Assert.False(string.IsNullOrWhiteSpace(Ja[key]), "ja " + key);
            var pe = Regex.Matches(En[key], @"\{\d+\}").Select(m => m.Value).Order().ToList();
            var pj = Regex.Matches(Ja[key], @"\{\d+\}").Select(m => m.Value).Order().ToList();
            Assert.True(pe.SequenceEqual(pj), $"placeholders of {key}: {string.Join(",", pe)} vs {string.Join(",", pj)}");
        }
    }

    /// <summary>Every key the window uses is in the files (keys are the string literals given to T, Bind, AddRow,
    /// SetStatus, SetError, SetStatusCore and the engine/folder/kind/stage names).</summary>
    [Fact]
    public void EveryKeyTheWindowUsesExists()
    {
        var dir = Path.Combine(Repo.Root, "ui", "ArQ.UI");
        var source = string.Join("\n", Directory.GetFiles(dir, "*.cs").Select(File.ReadAllText));
        var keys = new HashSet<string>();
        foreach (var pattern in new[]
                 {
                     @"\bT\(""([A-Za-z.]+)""\s*[,)]", @"\bSetStatus\(""([A-Za-z.]+)""", @"\bSetError\(""([A-Za-z.]+)""",
                     @"\bSetStatusCore\(""([A-Za-z.]+)""", @"\bBind\([^;]*?,\s*""([A-Za-z.]+)""\)", @"\bAddRow\(\w+,\s*""([A-Za-z.]+)""",
                     @"\(""(engine[A-Za-z]+)""", @"""(folder(?:Sm|Comfy))""", @"\bstatusKey = ""([A-Za-z.]+)""",
                 })
            foreach (Match m in Regex.Matches(source, pattern))
                keys.Add(m.Groups[1].Value);
        foreach (var k in Enum.GetNames<ModelKind>())
            keys.Add("kind" + k);
        foreach (var stage in new[] { "queued", "waiting", "preparing", "conditioning", "sampling", "vae_encode", "vae_decode", "encoding" })
            keys.Add("stage." + stage);
        foreach (var problem in Enum.GetNames<UpdateProblem>())
            keys.Add("updateProblem" + problem);
        keys.UnionWith(["updateCheckFailed", "updateFailed"]);
        Assert.True(keys.Count > 80, $"only {keys.Count} keys found");
        var missing = keys.Where(k => !En.ContainsKey(k)).ToList();
        Assert.True(missing.Count == 0, "missing: " + string.Join(", ", missing));
    }

    [Fact]
    public void RecommendedTagAndMissingHint()
    {
        Assert.Equal("(Recommended max)", En["recommendedMax"]);
        Assert.Equal("（おすすめの上限）", Ja["recommendedMax"]);
        Assert.Contains("StabilityMatrix", Ja["missingHint"]);
        Assert.Contains("ダウンロードしてきてね", Ja["missingHint"]);
    }

    /// <summary>The line of this PC: the long side only, and that the memory limit is not for the user to set.</summary>
    [Fact]
    public void TheLimitsOfThisPc()
    {
        var en = new Localizer("en");
        Assert.Equal("GPU: Arc · VRAM 16GB · limit 14GB · recommended max: long side 1024", en.T("gpuInfo", "Arc", 16, 14, 1024));
        Assert.Equal("Main memory: 64GB · limit 51GB (set automatically, cannot be changed)", en.T("ramInfo", 64, 51));
        // the same numbers, and no more, in Japanese
        static string[] Numbers(string words) => Regex.Matches(words, @"\{\d\}").Select(m => m.Value).ToArray();
        Assert.Equal(["{0}", "{1}", "{2}", "{3}"], Numbers(Ja["gpuInfo"]));
        Assert.Equal(["{0}", "{1}"], Numbers(Ja["ramInfo"]));
    }

    [Theory]
    [InlineData("ja-JP", "ja")]
    [InlineData("ja", "ja")]
    [InlineData("en-US", "en")]
    [InlineData("fr-FR", "en")]
    [InlineData("zh-CN", "en")]
    public void DefaultLanguageFollowsWindows(string culture, string expected) =>
        Assert.Equal(expected, Localizer.DefaultLanguage(CultureInfo.GetCultureInfo(culture)));

    [Fact]
    public void SwitchingIsImmediate()
    {
        var l = new Localizer("ja");
        var changed = 0;
        l.Changed += () => changed++;
        Assert.Equal("生成", l.T("generate"));
        l.Language = "en";
        Assert.Equal("Generate", l.T("generate"));
        Assert.Equal(1, changed);
        Assert.Equal("Image 2/3", l.T("progressImage", 2, 3));
        l.Language = "xx";
        Assert.Equal("en", l.Language);
    }
}
