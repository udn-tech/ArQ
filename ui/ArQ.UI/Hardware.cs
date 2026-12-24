using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using ArQ.UI.Core;
using Microsoft.Win32;

namespace ArQ.UI;

/// <summary>Main memory and (when sd-server cannot list devices) the Intel GPU from the registry.</summary>
public static class Hardware
{
    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX buffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetPhysicallyInstalledSystemMemory(out ulong kilobytes);

    static MEMORYSTATUSEX? Status()
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        return GlobalMemoryStatusEx(ref m) ? m : null;
    }

    /// <summary>The memory Windows can use (GiB).</summary>
    public static double UsableRamGiB() => Status() is { } m ? m.ullTotalPhys / MemoryPlan.GiB : 16;

    /// <summary>The memory free now (GiB, ullAvailPhys: free and standby pages), for the --max-ram limit.</summary>
    public static double AvailableRamGiB() => Status() is { } m ? m.ullAvailPhys / MemoryPlan.GiB : 8;

    /// <summary>The installed memory (GB as sold), for display.</summary>
    public static int InstalledRamGB()
    {
        if (GetPhysicallyInstalledSystemMemory(out var kb))
            return (int)Math.Round(kb / 1024.0 / 1024.0);
        return MemoryPlan.NominalGB(UsableRamGiB());
    }

    /// <summary>The first Intel Arc GPU in the display adapters, with its memory.</summary>
    public static GpuInfo? IntelGpuFromRegistry()
    {
        try
        {
            using var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (cls == null)
                return null;
            foreach (var sub in cls.GetSubKeyNames().Where(n => n.Length == 4 && n.All(char.IsDigit)).Order())
            {
                using var k = cls.OpenSubKey(sub);
                var desc = k?.GetValue("DriverDesc") as string;
                if (desc == null || !desc.Contains("Intel", StringComparison.OrdinalIgnoreCase))
                    continue;
                var size = k!.GetValue("HardwareInformation.qwMemorySize");
                var bytes = size switch
                {
                    long l => l,
                    byte[] b when b.Length >= 8 => BitConverter.ToInt64(b, 0),
                    _ => 0L,
                };
                if (bytes > 0)
                    return new GpuInfo(desc, bytes / MemoryPlan.GiB);
            }
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
        }
        return null;
    }
}

/// <summary>Small pictures: thumbnails for the window and JPEG previews for MCP.</summary>
public static class ImageCodec
{
    public static Image Thumbnail(byte[] bytes, int size)
    {
        using var ms = new MemoryStream(bytes);
        using var src = Image.FromStream(ms);
        return Scale(src, size);
    }

    /// <summary>The whole image, copied so that it does not need the stream (for the image window).</summary>
    public static Image Load(byte[] bytes)
    {
        using var ms = new MemoryStream(bytes);
        using var src = Image.FromStream(ms);
        return new Bitmap(src);
    }

    public static Image Scale(Image src, int maxSide)
    {
        var scale = Math.Min(1.0, maxSide / (double)Math.Max(src.Width, src.Height));
        var w = Math.Max(1, (int)Math.Round(src.Width * scale));
        var h = Math.Max(1, (int)Math.Round(src.Height * scale));
        var bmp = new Bitmap(w, h);
        using var g = Graphics.FromImage(bmp);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.DrawImage(src, 0, 0, w, h);
        return bmp;
    }

    /// <summary>The picture turned upright for an EXIF orientation (ExifOrientation.Turn), as a PNG. GDI+ does not apply
    /// the tag when it reads a JPEG, and the copy drops the tag, so the PNG shows the same way everywhere.</summary>
    public static byte[] Turn(byte[] bytes, int orientation)
    {
        var (degrees, flipX) = ExifOrientation.Turn(orientation);
        var type = (degrees, flipX) switch
        {
            (0, true) => RotateFlipType.RotateNoneFlipX,
            (90, false) => RotateFlipType.Rotate90FlipNone,
            (90, true) => RotateFlipType.Rotate90FlipX,
            (180, false) => RotateFlipType.Rotate180FlipNone,
            (180, true) => RotateFlipType.Rotate180FlipX,
            (270, false) => RotateFlipType.Rotate270FlipNone,
            (270, true) => RotateFlipType.Rotate270FlipX,
            _ => RotateFlipType.RotateNoneFlipNone,
        };
        using var ms = new MemoryStream(bytes);
        using var src = Image.FromStream(ms);
        // 24-bit RGB like the photo (no alpha channel added); the size is given so the file's DPI does not scale it
        using var bmp = new Bitmap(src.Width, src.Height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(bmp))
        {
            // a pixel-for-pixel copy (no smoothing at one-to-one)
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            var all = new Rectangle(0, 0, src.Width, src.Height);
            g.DrawImage(src, all, all, GraphicsUnit.Pixel);
        }
        bmp.RotateFlip(type);
        using var outMs = new MemoryStream();
        bmp.Save(outMs, ImageFormat.Png);
        return outMs.ToArray();
    }

    /// <summary>A JPEG at most 1024 px on the long side (the full PNG is in the output folder).</summary>
    public static (byte[] Bytes, string MimeType) Preview(byte[] png)
    {
        using var ms = new MemoryStream(png);
        using var src = Image.FromStream(ms);
        using var small = Scale(src, 1024);
        var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
        using var p = new EncoderParameters(1);
        p.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 85L);
        using var outMs = new MemoryStream();
        small.Save(outMs, codec, p);
        return (outMs.ToArray(), "image/jpeg");
    }
}

public enum FirewallState
{
    Unknown,
    Off,
    Allowed,
    Blocked,
    NoRule,
}

/// <summary>Whether Windows Defender Firewall lets other PCs reach ArQ UI (reads the rules; changes nothing).</summary>
public static class Firewall
{
    const int Inbound = 1;
    const int ActionBlock = 0;
    const int ActionAllow = 1;

    public static FirewallState Check(string exePath, int port)
    {
        try
        {
            var type = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
            if (type == null)
                return FirewallState.Unknown;
            dynamic policy = Activator.CreateInstance(type)!;
            int profiles = policy.CurrentProfileTypes;
            var enabled = false;
            foreach (var bit in new[] { 1, 2, 4 })
                if ((profiles & bit) != 0 && (bool)policy.FirewallEnabled[bit])
                    enabled = true;
            if (!enabled)
                return FirewallState.Off;
            var allowed = false;
            var blocked = false;
            foreach (dynamic rule in policy.Rules)
            {
                try
                {
                    if ((int)rule.Direction != Inbound || !(bool)rule.Enabled || ((int)rule.Profiles & profiles) == 0)
                        continue;
                    string? app = rule.ApplicationName;
                    string? ports = rule.LocalPorts;
                    var forApp = app != null && string.Equals(Path.GetFullPath(app), exePath, StringComparison.OrdinalIgnoreCase);
                    var forPort = app == null && ports != null && ports.Split(',').Any(x => x.Trim() == port.ToString());
                    if (!forApp && !forPort)
                        continue;
                    if ((int)rule.Action == ActionBlock)
                        blocked = true;
                    else if ((int)rule.Action == ActionAllow)
                        allowed = true;
                }
                catch (Exception)
                {
                }
            }
            return blocked ? FirewallState.Blocked : allowed ? FirewallState.Allowed : FirewallState.NoRule;
        }
        catch (Exception)
        {
            return FirewallState.Unknown;
        }
    }
}
