using System.Buffers.Binary;

namespace ArQ.UI.Core;

/// <summary>Reads the pixel size from a PNG, JPEG, WebP or BMP header (what sd.cpp decodes), without decoding.</summary>
public static class ImageInfo
{
    /// <summary>The size as it is stored, before the EXIF orientation is applied (what sd.cpp sees).</summary>
    public static ImageSize? Size(byte[] b)
    {
        if (b.Length >= 24 && b[0] == 0x89 && b[1] == 'P' && b[2] == 'N' && b[3] == 'G')
            return new ImageSize((int)BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(16)), (int)BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(20)));
        if (b.Length >= 4 && b[0] == 0xFF && b[1] == 0xD8)
            return Jpeg(b);
        if (b.Length >= 30 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P')
            return WebP(b);
        if (b.Length >= 26 && b[0] == 'B' && b[1] == 'M')
            return new ImageSize(BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(18)), Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(22))));
        return null;
    }

    /// <summary>The size as it is shown: width and height swap when the EXIF orientation turns the picture (5 to 8).</summary>
    public static ImageSize? UprightSize(byte[] b)
    {
        var size = Size(b);
        return size != null && ExifOrientation.SwapsSides(ExifOrientation.Read(b)) ? new ImageSize(size.Height, size.Width) : size;
    }

    static ImageSize? Jpeg(byte[] b)
    {
        var i = 2;
        while (i + 9 < b.Length)
        {
            if (b[i] != 0xFF)
            {
                i++;
                continue;
            }
            var marker = b[i + 1];
            if (marker == 0xFF)
            {
                i++;
                continue;
            }
            if (marker is 0xD8 or 0x01 or >= 0xD0 and <= 0xD7)
            {
                i += 2;
                continue;
            }
            var len = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(i + 2));
            // SOF0..SOF15 except DHT (C4), JPG (C8), DAC (CC)
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
                return new ImageSize(BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(i + 7)), BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(i + 5)));
            i += 2 + len;
        }
        return null;
    }

    static ImageSize? WebP(byte[] b)
    {
        var chunk = System.Text.Encoding.ASCII.GetString(b, 12, 4);
        switch (chunk)
        {
            case "VP8 ":
                return new ImageSize(BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(26)) & 0x3FFF, BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(28)) & 0x3FFF);
            case "VP8L":
                var bits = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(21));
                return new ImageSize((int)(bits & 0x3FFF) + 1, (int)((bits >> 14) & 0x3FFF) + 1);
            case "VP8X":
                return new ImageSize((b[24] | b[25] << 8 | b[26] << 16) + 1, (b[27] | b[28] << 8 | b[29] << 16) + 1);
            default:
                return null;
        }
    }
}

/// <summary>The EXIF orientation of a JPEG (phones and cameras store the picture as the sensor saw it and set this tag
/// to say how to turn it). sd.cpp (stb_image) ignores it, so ArQ UI turns the pixels itself before sending.</summary>
public static class ExifOrientation
{
    /// <summary>The tag value 1 to 8; 1 (as stored) when there is no tag, the file is not a JPEG or the value is broken.</summary>
    public static int Read(byte[] b)
    {
        if (b.Length < 4 || b[0] != 0xFF || b[1] != 0xD8)
            return 1;
        var i = 2;
        while (i + 4 <= b.Length)
        {
            if (b[i] != 0xFF)
                return 1;
            var marker = b[i + 1];
            if (marker == 0xFF)
            {
                i++;
                continue;
            }
            if (marker is 0xD8 or 0x01 or >= 0xD0 and <= 0xD7)
            {
                i += 2;
                continue;
            }
            // the image data starts (start of scan) or ends: no more metadata
            if (marker is 0xDA or 0xD9)
                return 1;
            var len = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(i + 2));
            if (len < 2 || i + 2 + len > b.Length)
                return 1;
            if (marker == 0xE1 && len >= 8 && b.AsSpan(i + 4, 6).SequenceEqual("Exif\0\0"u8))
            {
                var o = Tiff(b.AsSpan(i + 10, len - 8));
                if (o != 0)
                    return o;
            }
            i += 2 + len;
        }
        return 1;
    }

    /// <summary>The orientation from the TIFF block of an EXIF segment (IFD0, tag 0x0112); 0 when it is not there.</summary>
    static int Tiff(ReadOnlySpan<byte> t)
    {
        if (t.Length < 8)
            return 0;
        bool little;
        if (t[0] == 'I' && t[1] == 'I')
            little = true;
        else if (t[0] == 'M' && t[1] == 'M')
            little = false;
        else
            return 0;
        ushort U16(ReadOnlySpan<byte> s) => little ? BinaryPrimitives.ReadUInt16LittleEndian(s) : BinaryPrimitives.ReadUInt16BigEndian(s);
        uint U32(ReadOnlySpan<byte> s) => little ? BinaryPrimitives.ReadUInt32LittleEndian(s) : BinaryPrimitives.ReadUInt32BigEndian(s);
        if (U16(t[2..]) != 42)
            return 0;
        var ifd = U32(t[4..]);
        if (ifd < 8 || ifd + 2 > (uint)t.Length)
            return 0;
        var count = U16(t[(int)ifd..]);
        for (var n = 0; n < count; n++)
        {
            var e = (int)ifd + 2 + n * 12;
            if (e + 12 > t.Length)
                return 0;
            if (U16(t[e..]) != 0x0112)
                continue;
            // type SHORT (3), one value, kept in the first two bytes of the value field
            if (U16(t[(e + 2)..]) != 3)
                return 0;
            var v = U16(t[(e + 8)..]);
            return v is >= 1 and <= 8 ? v : 0;
        }
        return 0;
    }

    /// <summary>True for the orientations that turn the picture a quarter (5 to 8): the shown width is the stored height.</summary>
    public static bool SwapsSides(int orientation) => orientation is >= 5 and <= 8;

    /// <summary>How to make the picture upright, as GDI+ RotateFlip does it: turn clockwise by Degrees, then mirror left
    /// and right when FlipX. (0, false) for 1 and for unknown values.</summary>
    public static (int Degrees, bool FlipX) Turn(int orientation) => orientation switch
    {
        2 => (0, true),
        3 => (180, false),
        4 => (180, true),
        5 => (90, true),
        6 => (90, false),
        7 => (270, true),
        8 => (270, false),
        _ => (0, false),
    };

    /// <summary>The upright source for sd.cpp: the same bytes when there is nothing to turn (no tag, 1, not a JPEG),
    /// else what turn makes of them (the platform's decoder: turn the pixels by Turn(orientation) and encode a PNG).
    /// The size is the size of what is returned. When turning fails, the bytes are sent as they are.</summary>
    public static (byte[] Bytes, ImageSize? Size) Upright(byte[] bytes, Func<byte[], int, byte[]>? turn)
    {
        var o = Read(bytes);
        if (o == 1 || turn == null)
            return (bytes, ImageInfo.Size(bytes));
        try
        {
            var turned = turn(bytes, o);
            var size = ImageInfo.Size(turned);
            if (size != null)
                return (turned, size);
        }
        catch (Exception)
        {
            // GDI+ says OutOfMemoryException for a file it cannot read: fall back to the bytes as they are
        }
        return (bytes, ImageInfo.Size(bytes));
    }
}
