using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace ArQ.UI.Core;

/// <summary>The words of the window, from Lang/en.json and Lang/ja.json (embedded). Switching takes effect at once.</summary>
public sealed class Localizer
{
    public static readonly string[] Languages = ["en", "ja"];

    /// <summary>The name of each language in itself (for the switch).</summary>
    public static readonly IReadOnlyDictionary<string, string> NativeNames = new Dictionary<string, string>
    {
        ["en"] = "English",
        ["ja"] = "日本語",
    };

    readonly Dictionary<string, IReadOnlyDictionary<string, string>> tables = [];
    string language = "en";

    public event Action? Changed;

    public Localizer(string language)
    {
        foreach (var l in Languages)
            tables[l] = Load(l);
        Language = language;
    }

    public string Language
    {
        get => language;
        set
        {
            var v = Languages.Contains(value) ? value : "en";
            if (v == language)
                return;
            language = v;
            Changed?.Invoke();
        }
    }

    /// <summary>Japanese when Windows shows Japanese, English otherwise.</summary>
    public static string DefaultLanguage(CultureInfo uiCulture) =>
        uiCulture.TwoLetterISOLanguageName == "ja" ? "ja" : "en";

    public static IReadOnlyDictionary<string, string> Load(string lang)
    {
        var asm = typeof(Localizer).Assembly;
        using var s = asm.GetManifestResourceStream($"ArQ.UI.Lang.{lang}.json")
                      ?? throw new InvalidOperationException($"no language file {lang}.json");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(s) ?? [];
    }

    public string T(string key)
    {
        if (tables[language].TryGetValue(key, out var v))
            return v;
        return tables["en"].TryGetValue(key, out var e) ? e : key;
    }

    public string T(string key, params object?[] args) => string.Format(CultureInfo.InvariantCulture, T(key), args);
}
