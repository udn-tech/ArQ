using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ArQ.UI.Core;

public sealed class TabSettings
{
    public string Model { get; set; } = "";
    public string Prompt { get; set; } = "";
    public string NegativePrompt { get; set; } = "";
    public List<LoraChoice> Loras { get; set; } = [];
    public int Steps { get; set; }

    /// <summary>The same for the Qwen-Image 2.1 models: a LoRA fits one of the two, and the steps differ (25, Turbo 8).</summary>
    public List<LoraChoice> Loras21 { get; set; } = [];

    public int Steps21 { get; set; } = Runtimes.Steps21;
    public int Steps21Turbo { get; set; } = Runtimes.StepsTurbo21;

    /// <summary>The steps of the Qwen-Rapid-AIO after v11 (its LoRAs are the 25xx ones).</summary>
    public int StepsRapidAio { get; set; } = Runtimes.StepsRapidAio;

    public int Count { get; set; } = 1;
    public string Seed { get; set; } = "";

    /// <summary>Edit: the long side. 0 = the recommended one.</summary>
    public int LongSide { get; set; }

    /// <summary>T2I: the ratio and the size ("1024x1024"). Empty = the recommended one.</summary>
    public string Aspect { get; set; } = "1:1";

    public string Size { get; set; } = "";

    /// <summary>Edit: the last source image.</summary>
    public string SourceImage { get; set; } = "";

    public List<LoraChoice> LorasOf(QwenRuntime r) => r == QwenRuntime.Qwen21 ? Loras21 : Loras;

    public void SetLoras(QwenRuntime r, List<LoraChoice> loras)
    {
        if (r == QwenRuntime.Qwen21)
            Loras21 = loras;
        else
            Loras = loras;
    }

    public int StepsOf(StepProfile p) => p switch
    {
        StepProfile.Qwen21 => Steps21,
        StepProfile.Qwen21Turbo => Steps21Turbo,
        StepProfile.RapidAio => StepsRapidAio,
        _ => Steps,
    };

    public void SetSteps(StepProfile p, int steps)
    {
        if (p == StepProfile.Qwen21)
            Steps21 = steps;
        else if (p == StepProfile.Qwen21Turbo)
            Steps21Turbo = steps;
        else if (p == StepProfile.RapidAio)
            StepsRapidAio = steps;
        else
            Steps = steps;
    }
}

/// <summary>The video tab. The choices are kept by their names in the API (Videos.Key).</summary>
public sealed class VideoSettings
{
    public string Prompt { get; set; } = "";
    public string NegativePrompt { get; set; } = "";

    /// <summary>The last start image. Empty: from text.</summary>
    public string SourceImage { get; set; } = "";

    public string Way { get; set; } = Videos.Key(Videos.DefaultWay);
    public string Shape { get; set; } = Videos.Key(VideoShape.Wide);
    public string Size { get; set; } = Videos.Key(Videos.DefaultSize);
    public int Seconds { get; set; } = Videos.DefaultSeconds;

    /// <summary>Fast mode for videos, apart from the one of the images: the video changes a little. Off until the user turns it on.</summary>
    public bool Fast { get; set; }

    public string Seed { get; set; } = "";
    public int Count { get; set; } = 1;

    /// <summary>The detailed settings are open.</summary>
    public bool Details { get; set; }

    /// <summary>How long videos take on this PC, as a share of the time measured on an Arc Pro B50 (VideoTime).</summary>
    public double Pace { get; set; } = 1;

    public void Normalize()
    {
        Way = Videos.Key(Videos.ParseWay(Way) ?? Videos.DefaultWay);
        Shape = Videos.Key(Videos.ParseShape(Shape) ?? VideoShape.Wide);
        Size = Videos.Key(Videos.ParseSize(Size) ?? Videos.DefaultSize);
        if (!Videos.Seconds.Contains(Seconds))
            Seconds = Videos.DefaultSeconds;
        Count = Math.Clamp(Count, 1, 100);
        Pace = double.IsFinite(Pace) && Pace > 0 ? Math.Clamp(Pace, VideoTime.MinPace, VideoTime.MaxPace) : 1;
    }
}

/// <summary>What ArQ UI remembers between runs (settings.json in the data folder).</summary>
public sealed class AppSettings
{
    public string Language { get; set; } = "";
    public string ModelFolder { get; set; } = "";
    public string TextEncoder { get; set; } = "";
    public string Vae { get; set; } = "";

    /// <summary>The text encoder and VAE for the Qwen-Image 2.1 models.</summary>
    public string TextEncoder21 { get; set; } = "";
    public string Vae21 { get; set; } = "";
    public string OutputFolder { get; set; } = "";
    /// <summary>The work tab open last: "t2i" (the first tab, the default), "edit" or "video".</summary>
    public string Tab { get; set; } = "t2i";
    public TabSettings Edit { get; set; } = new() { Steps = 8 };
    public TabSettings T2I { get; set; } = new() { Steps = 20 };
    public VideoSettings Video { get; set; } = new();
    public bool ApiEnabled { get; set; }
    public int ApiPort { get; set; } = DefaultApiPort;
    public string ApiKey { get; set; } = "";
    public int EnginePort { get; set; } = EngineLaunch.DefaultPort;
    /// <summary>Fast mode, for both tabs: some steps are estimated from the ones before, so the image changes a little.
    /// False (the default): the same image as always.</summary>
    public bool Fast { get; set; }
    /// <summary>For both tabs: the precision of the weights, one of <see cref="Precisions.All"/>. 16bit (the default): as they
    /// are in the file.</summary>
    public string Precision { get; set; } = "";
    /// <summary>The check box of v1.7.0, only read: on becomes the precision "auto".</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Auto8Bit { get; set; }
    /// <summary>How the image window compares an edit with its source: "single", "side" (the default) or "slide".</summary>
    public string ViewerCompare { get; set; } = CompareView.Key(CompareView.Default);

    public const int DefaultApiPort = 7870;

    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static AppSettings Load(string path) => Read(path) ?? new AppSettings().Normalized();

    /// <summary>The settings kept in the data folder, or else the ones of the version before (null: do not look there).
    /// Inherited: they are the old ones, not yet written to the data folder.</summary>
    public static (AppSettings Settings, bool Inherited) Load(DataFolder data, OldDataFolder? old)
    {
        if (old != null && !File.Exists(data.Settings) && Read(old.Settings) is { } before)
            return (before, true);
        return (Load(data.Settings), false);
    }

    /// <summary>Null when there is no file, or none that can be read.</summary>
    static AppSettings? Read(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Json);
                if (s != null)
                    return s.Normalized();
            }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
        }
        return null;
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Fills what is missing (a key, sane numbers).</summary>
    public AppSettings Normalized()
    {
        Edit ??= new TabSettings();
        T2I ??= new TabSettings();
        Video ??= new VideoSettings();
        Video.Normalize();
        Edit.Loras ??= [];
        T2I.Loras ??= [];
        foreach (var (tab, mode) in new[] { (Edit, Mode.Edit), (T2I, Mode.T2I) })
        {
            tab.Loras21 ??= [];
            foreach (var p in Enum.GetValues<StepProfile>())
                if (tab.StepsOf(p) < 1)
                    tab.SetSteps(p, Runtimes.DefaultSteps(mode, p));
        }
        Edit.Count = Math.Clamp(Edit.Count, 1, 100);
        T2I.Count = Math.Clamp(T2I.Count, 1, 100);
        if (ApiPort is < 1024 or > 65535)
            ApiPort = DefaultApiPort;
        if (EnginePort is < 1024 or > 65535)
            EnginePort = EngineLaunch.DefaultPort;
        if (string.IsNullOrEmpty(ApiKey))
            ApiKey = NewKey();
        if (Tab is not ("edit" or "t2i" or "video"))
            Tab = "t2i";
        if (!Precisions.IsKnown(Precision))
            Precision = Auto8Bit == true ? Precisions.Auto : Precisions.Default;
        Auto8Bit = null;
        ViewerCompare = CompareView.Key(CompareView.Parse(ViewerCompare));
        return this;
    }

    /// <summary>A new API key: "arq_" and 32 random bytes in URL-safe base64.</summary>
    public static string NewKey() =>
        "arq_" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
