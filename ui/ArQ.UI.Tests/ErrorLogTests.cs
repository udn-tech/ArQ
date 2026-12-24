using ArQ.UI.Core;

namespace ArQ.UI.Tests;

public sealed class ErrorLogTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "arqui-errorlog-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(dir))
            Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public void WritesTheWholeErrorWithTheVersionAndWhereItWasCaught()
    {
        // the folder does not exist yet
        var log = new ErrorLog(Path.Combine(dir, "work", "arq-ui-error.log"));
        try
        {
            throw new InvalidOperationException("outer", new IOException("inner"));
        }
        catch (InvalidOperationException e)
        {
            Assert.True(log.Write("window", e));
        }
        Assert.True(log.Write("app", null));
        var text = File.ReadAllText(log.Path);
        Assert.Contains($"ArQ UI {AppVersion.Version} [window] System.InvalidOperationException: outer", text);
        Assert.Contains("System.IO.IOException: inner", text);
        Assert.Contains(nameof(WritesTheWholeErrorWithTheVersionAndWhereItWasCaught), text);
        Assert.Contains("[app] unknown error", text);
    }

    [Fact]
    public void AFullLogIsKeptAsOneOlderCopy()
    {
        var log = new ErrorLog(Path.Combine(dir, "arq-ui-error.log"), maxBytes: 20);
        log.Write("first", "a long enough line");
        log.Write("second", "x");
        Assert.Contains("[first]", File.ReadAllText(log.Path + ".old"));
        var now = File.ReadAllText(log.Path);
        Assert.Contains("[second]", now);
        Assert.DoesNotContain("[first]", now);
    }

    [Fact]
    public void WritingNeverThrows()
    {
        Directory.CreateDirectory(dir);
        // the path is a folder
        Assert.False(new ErrorLog(dir).Write("window", new Exception("x")));
    }
}
