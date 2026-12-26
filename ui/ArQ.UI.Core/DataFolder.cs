using System.Text.RegularExpressions;

namespace ArQ.UI.Core;

/// <summary>Where ArQ UI keeps what it writes, apart from the made images: the folder "data" in the folder of ArQ UI, so that
/// it goes away with that folder. The zip of a release has no such folder, and an update does not touch it.</summary>
public sealed class DataFolder(string root)
{
    public const string Name = "data";

    readonly Lazy<string> problem = new(() => Probe(root));

    public static DataFolder In(string appDir) => new(Path.Combine(Path.GetFullPath(appDir), Name));

    public string Root { get; } = root;
    public string Settings => Path.Combine(Root, "settings.json");
    public string EngineLog => Path.Combine(Root, "sd-server.log");
    public string ErrorLog => Path.Combine(Root, "arq-ui-error.log");

    /// <summary>What sd-server reads ahead (--arq-preload).</summary>
    public string Preload => Path.Combine(Root, "preload.json");

    /// <summary>The only folder sd-server may save to. ArQ UI gets the images over HTTP, so nothing comes here.</summary>
    public string Output => Path.Combine(Root, "output");

    /// <summary>Why nothing can be written here, or empty. Looked at once, when it is first asked for.</summary>
    public string Problem => problem.Value;

    public bool CanWrite => Problem.Length == 0;

    /// <summary>Makes a folder in it. False when that did not work.</summary>
    public bool TryMake(string folder)
    {
        try
        {
            Directory.CreateDirectory(Path.Combine(Root, folder));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // an administrator can make folders where files are refused, so a file is tried
    static string Probe(string root)
    {
        try
        {
            Directory.CreateDirectory(root);
            using var file = new FileStream(Path.Combine(root, ".write-test"), FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            file.WriteByte(0);
            return "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return e.Message;
        }
    }
}

/// <summary>Where ArQ UI kept the same files up to v1.12, %LOCALAPPDATA%\ArQ-UI, and where sd-server kept its cache up to
/// v1.13.0, %LOCALAPPDATA%\ArQ\mod-cache. Only read, and cleaned up by name.</summary>
public sealed partial class OldDataFolder(string local)
{
    readonly string root = Path.Combine(local, "ArQ-UI");
    readonly string engine = Path.Combine(local, "ArQ");

    static readonly string[] Files =
    [
        "settings.json", "settings.json.tmp",
        "work/sd-server.log", "work/preload.json", "work/arq-ui-error.log", "work/arq-ui-error.log.old",
    ];

    static readonly string[] Folders = ["work/output", "work", "."];

    public static OldDataFolder Default() =>
        new(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    public string Settings => Path.Combine(root, "settings.json");

    /// <summary>Deletes the files ArQ UI made there, and the folders that are empty then. Anything else stays, and so does
    /// what cannot be deleted now: the next start tries again. The files of ArQ UI stay until the data folder has settings,
    /// and as long as it cannot be written; the cache is of no more use in either case.</summary>
    public void CleanUp(DataFolder data)
    {
        CleanUpEngineCache();
        if (!data.CanWrite || (File.Exists(Settings) && !File.Exists(data.Settings)))
            return;
        foreach (var file in Files)
            Try(() => File.Delete(Path.Combine(root, file)));
        foreach (var folder in Folders)
            Try(() => Directory.Delete(Path.GetFullPath(Path.Combine(root, folder)))); // refused unless it is empty
    }

    void CleanUpEngineCache()
    {
        var cache = Path.Combine(engine, EngineLaunch.ModCache);
        string[] files = [];
        Try(() => files = Directory.GetFiles(cache));
        foreach (var file in files.Where(f => EngineCacheFile().IsMatch(Path.GetFileName(f))))
            Try(() => File.Delete(file));
        Try(() => Directory.Delete(cache));
        Try(() => Directory.Delete(engine));
    }

    /// <summary>The names sd-server gives (file_of and save in arq_mod_file.hpp of patches/0001).</summary>
    [GeneratedRegex(@"\A[0-9a-f]{16}\.arqmod(\.part)?\z")]
    private static partial Regex EngineCacheFile();

    static void Try(Action delete)
    {
        try
        {
            delete();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}
