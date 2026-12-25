namespace ArQ.UI.Core;

/// <summary>Which sd-server runs a model. The two are built from different sd.cpp versions and lie next to each other.</summary>
public enum QwenRuntime
{
    /// <summary>Qwen-Image 2512, Qwen-Image-Edit 2509 / 2511 and the AIO: sd-server.exe.</summary>
    Qwen25xx,

    /// <summary>Qwen-Image 2.1 and the models made from it: sd-server-qwen21.exe.</summary>
    Qwen21,
}

/// <summary>The models that share one number of steps (the window keeps the last one used for each).</summary>
public enum StepProfile
{
    Qwen25xx,
    Qwen21,
    Qwen21Turbo,

    /// <summary>The Qwen-Rapid-AIO after v11.</summary>
    RapidAio,
}

public static class Runtimes
{
    /// <summary>Steps of the Qwen-Image 2.1 workflow (KSampler euler / simple, cfg 1).</summary>
    public const int Steps21 = 25;

    /// <summary>Steps of the Qwen-Image 2.1 Turbo workflow: its sigmas are a fixed list of 8 steps.</summary>
    public const int StepsTurbo21 = 8;

    /// <summary>Steps of the Qwen-Rapid-AIO after v11 (euler_ancestral / beta, cfg 1).</summary>
    public const int StepsRapidAio = 4;

    /// <summary>The short name in the API: "25xx" or "2.1".</summary>
    public static string Key(QwenRuntime r) => r == QwenRuntime.Qwen21 ? "2.1" : "25xx";

    /// <summary>The word key of the runtime's name in the window.</summary>
    public static string WordKey(QwenRuntime r) => r == QwenRuntime.Qwen21 ? "runtime21" : "runtime25xx";

    public static bool IsTurboName(string name) => name.Contains("turbo", StringComparison.OrdinalIgnoreCase);

    public static StepProfile Profile(QwenRuntime r, string model) =>
        r == QwenRuntime.Qwen21 ? IsTurboName(model) ? StepProfile.Qwen21Turbo : StepProfile.Qwen21 :
        ModelScanner.IsNewRapidAio(model) ? StepProfile.RapidAio : StepProfile.Qwen25xx;

    public static StepProfile Profile(ModelFile? m) => m == null ? StepProfile.Qwen25xx : Profile(m.Runtime, m.Name);

    /// <summary>The steps a model starts with before the user changes them.</summary>
    public static int DefaultSteps(Mode mode, StepProfile p) => p switch
    {
        StepProfile.Qwen21 => Steps21,
        StepProfile.Qwen21Turbo => StepsTurbo21,
        StepProfile.RapidAio => StepsRapidAio,
        _ => mode == Mode.Edit ? 8 : 20,
    };
}
