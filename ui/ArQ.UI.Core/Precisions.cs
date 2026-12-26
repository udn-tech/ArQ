namespace ArQ.UI.Core;

/// <summary>The precision sd-server holds the weights of a model in (the option "precision" of sd-server, arq_weights.hpp).
/// 16bit: as in the file. auto: the same while memory is enough, 8bit when it is not. The others: always that small.
/// Weights are never made larger than in the file, and the files never change.</summary>
public static class Precisions
{
    public const string Auto = "auto";
    public const string Default = "16bit";

    /// <summary>In the order of the list in the window.</summary>
    public static readonly string[] All = [Auto, Default, "8bit", "5bit", "4bit"];

    public static bool IsKnown(string? p) => p != null && All.Contains(p);

    /// <summary>16, 8, 5 or 4; for auto what it falls back to.</summary>
    public static int Bits(string p) => p == Auto ? 8 : int.Parse(p[..^3], System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The bytes of <paramref name="values"/> weights as sd-server packs them: Q8_0 34 bytes for 32 values,
    /// Q5_K 176 and Q4_K 144 for 256.</summary>
    public static long PackedBytes(long values, int bits) => bits switch
    {
        8 => values * 34 / 32,
        5 => values * 176 / 256,
        4 => values * 144 / 256,
        _ => values * 2,
    };

    /// <summary>Whether the smaller weights save enough to be made (the same rule as sd-server).</summary>
    public static bool Worth(long small, long large) => small <= large / 10 * 9;

    /// <summary>The word of a precision in the window ("precision_auto"...).</summary>
    public static string WordKey(string p) => "precision_" + p;
}
