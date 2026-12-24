using ArQ.UI.Core;

namespace ArQ.UI.Tests;

public class ImageInfoTests
{
    [Fact]
    public void Png() =>
        Assert.Equal(new ImageSize(4, 3), ImageInfo.Size(Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAQAAAADCAIAAAA7ljmRAAAAEklEQVR4nGP8z4AATEhsPBwAM9EBBRbIa6wAAAAASUVORK5CYII=")));

    [Fact]
    public void Jpeg()
    {
        // SOI, APP0 (16 bytes), SOF0 with height 480 and width 640
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 0, 0, 1, 0, 1, 0, 0,
            0xFF, 0xC0, 0x00, 0x11, 0x08, 0x01, 0xE0, 0x02, 0x80, 0x03, 1, 0x22, 0, 2, 0x11, 1, 3, 0x11, 1, 0xFF, 0xD9];
        Assert.Equal(new ImageSize(640, 480), ImageInfo.Size(jpeg));
    }

    [Fact]
    public void Bmp()
    {
        var bmp = new byte[54];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BitConverter.GetBytes(1920).CopyTo(bmp, 18);
        BitConverter.GetBytes(-1080).CopyTo(bmp, 22);
        Assert.Equal(new ImageSize(1920, 1080), ImageInfo.Size(bmp));
    }

    [Fact]
    public void WebPExtended()
    {
        var w = new byte[30];
        "RIFF"u8.ToArray().CopyTo(w, 0);
        "WEBPVP8X"u8.ToArray().CopyTo(w, 8);
        // canvas 1280 x 720 (stored minus one, 24-bit little endian)
        w[24] = (1279 & 0xFF); w[25] = 1279 >> 8; w[27] = (719 & 0xFF); w[28] = 719 >> 8;
        Assert.Equal(new ImageSize(1280, 720), ImageInfo.Size(w));
        Assert.Null(ImageInfo.Size([1, 2, 3]));
    }
}
