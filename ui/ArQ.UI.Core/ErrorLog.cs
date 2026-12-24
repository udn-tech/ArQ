using System.Globalization;
using System.Text;

namespace ArQ.UI.Core;

/// <summary>A text file with the errors nobody caught: when, the version, where it was caught and the whole exception.
/// Writing never throws. Past MaxBytes the file is kept as one older copy (.old) and a new one begins. A stack overflow
/// cannot be caught by any code: only the Windows event log (Application) has it.</summary>
public sealed class ErrorLog(string path, long maxBytes = ErrorLog.MaxBytes)
{
    public const long MaxBytes = 1024 * 1024;

    readonly object gate = new();

    public string Path { get; } = path;

    /// <summary>%LOCALAPPDATA%\ArQ-UI\work\arq-ui-error.log, next to the engine log.</summary>
    public static string DefaultPath() => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ArQ-UI", "work", "arq-ui-error.log");

    public static string Format(DateTime time, string where, object? error) =>
        string.Create(CultureInfo.InvariantCulture, $"{time:yyyy-MM-dd HH:mm:ss.fff} ArQ UI {AppVersion.Version} [{where}] {error ?? "unknown error"}")
        + Environment.NewLine;

    /// <summary>True when it was written.</summary>
    public bool Write(string where, object? error)
    {
        try
        {
            lock (gate)
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                if (File.Exists(Path) && new FileInfo(Path).Length > maxBytes)
                    File.Move(Path, Path + ".old", overwrite: true);
                File.AppendAllText(Path, Format(DateTime.Now, where, error), Encoding.UTF8);
            }
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
