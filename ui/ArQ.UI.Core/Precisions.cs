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

    /// <summary>The word of a precision in the window ("precision_auto"...).</summary>
    public static string WordKey(string p) => "precision_" + p;
}
