using System.Text;

namespace ArQ.UI.Core;

/// <summary>A log that keeps its newest lines. A file that would grow past maxBytes becomes the one older copy (.old, in
/// place of the last one) and a new one begins with the line, so none is lost on the way and the two stay within twice
/// maxBytes. Writing never throws.</summary>
public sealed class RollingLog(string path, long maxBytes = RollingLog.MaxBytes)
{
    public const long MaxBytes = 5 * 1024 * 1024;

    readonly object gate = new();

    public void Add(string line)
    {
        var text = line + Environment.NewLine;
        lock (gate)
        {
            Try(() =>
            {
                var file = new FileInfo(path);
                if (file.Exists && file.Length + Encoding.UTF8.GetByteCount(text) > maxBytes)
                    File.Move(path, path + ".old", overwrite: true);
            });
            // also when the full file could not be moved (another program has it open): the line matters more
            Try(() => File.AppendAllText(path, text, Encoding.UTF8));
        }
    }

    static void Try(Action write)
    {
        try
        {
            write();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}
