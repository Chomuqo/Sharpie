using System;

namespace Sharpie;

internal sealed class UvInk
{
    public string Author = "";
    public string Version = "";
    public string Group = "";
    public string Slot = "";
    public string Path = "";
    public int Width;
    public int Height;
    public int X;
    public int Y;
    public int W;
    public int H;
    public byte[] Pixels = [];

    public bool Matches(string slot, string path)
        => Path.Equals(path, StringComparison.OrdinalIgnoreCase)
            || Slot.Equals(slot, StringComparison.OrdinalIgnoreCase);

    public static UvInk? Crop(string author, string slot, string path, byte[] ink, int width, int height)
    {
        var minX = width;
        var minY = height;
        var maxX = -1;
        var maxY = -1;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                if (ink[(y * width + x) * 4 + 3] == 0)
                    continue;
                if (x < minX) minX = x;
                if (y < minY) minY = y;
                if (x > maxX) maxX = x;
                if (y > maxY) maxY = y;
            }
        }

        if (maxX < minX)
            return null;

        minX = Math.Max(0, minX - 1);
        minY = Math.Max(0, minY - 1);
        maxX = Math.Min(width - 1, maxX + 1);
        maxY = Math.Min(height - 1, maxY + 1);
        var w = maxX - minX + 1;
        var h = maxY - minY + 1;
        var pixels = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            Buffer.BlockCopy(ink, ((minY + y) * width + minX) * 4, pixels, y * w * 4, w * 4);
        }

        return new UvInk
        {
            Author = author,
            Slot = slot,
            Path = path,
            Width = width,
            Height = height,
            X = minX,
            Y = minY,
            W = w,
            H = h,
            Pixels = pixels,
        };
    }

    public static void Composite(byte[] skin, int width, int height, UvInk ink)
    {
        if (ink.W <= 0 || ink.H <= 0 || ink.Pixels.Length < ink.W * ink.H * 4 || ink.Width <= 0 || ink.Height <= 0)
            return;

        if (ink.Width == width && ink.Height == height)
        {
            for (var y = 0; y < ink.H; y++)
            {
                var destY = ink.Y + y;
                if ((uint)destY >= (uint)height)
                    continue;
                for (var x = 0; x < ink.W; x++)
                {
                    var destX = ink.X + x;
                    if ((uint)destX >= (uint)width)
                        continue;
                    Blend(skin, width, destX, destY, ink.Pixels, (y * ink.W + x) * 4);
                }
            }

            return;
        }

        for (var y = 0; y < height; y++)
        {
            var v = (y + 0.5f) / height;
            var srcY = v * ink.Height - ink.Y;
            if (srcY < 0f || srcY >= ink.H)
                continue;
            for (var x = 0; x < width; x++)
            {
                var u = (x + 0.5f) / width;
                var srcX = u * ink.Width - ink.X;
                if (srcX < 0f || srcX >= ink.W)
                    continue;
                Sample(ink, srcX, srcY, out var b, out var g, out var r, out var a);
                if (a == 0)
                    continue;
                Blend(skin, width, x, y, b, g, r, a);
            }
        }
    }

    private static void Blend(byte[] skin, int width, int x, int y, byte[] src, int i)
        => Blend(skin, width, x, y, src[i], src[i + 1], src[i + 2], src[i + 3]);

    private static void Blend(byte[] skin, int width, int x, int y, byte b, byte g, byte r, byte a)
    {
        var i = (y * width + x) * 4;
        var srcA = a / 255f;
        skin[i] = Mix(skin[i], b, srcA);
        skin[i + 1] = Mix(skin[i + 1], g, srcA);
        skin[i + 2] = Mix(skin[i + 2], r, srcA);
        skin[i + 3] = 255;
    }

    private static void Sample(UvInk ink, float x, float y, out byte b, out byte g, out byte r, out byte a)
    {
        var x0 = Math.Clamp((int)x, 0, ink.W - 1);
        var y0 = Math.Clamp((int)y, 0, ink.H - 1);
        var x1 = Math.Min(ink.W - 1, x0 + 1);
        var y1 = Math.Min(ink.H - 1, y0 + 1);
        var tx = x - x0;
        var ty = y - y0;
        b = Lerp(ink, x0, y0, x1, y1, tx, ty, 0);
        g = Lerp(ink, x0, y0, x1, y1, tx, ty, 1);
        r = Lerp(ink, x0, y0, x1, y1, tx, ty, 2);
        a = Lerp(ink, x0, y0, x1, y1, tx, ty, 3);
    }

    private static byte Lerp(UvInk ink, int x0, int y0, int x1, int y1, float tx, float ty, int channel)
    {
        var c00 = ink.Pixels[(y0 * ink.W + x0) * 4 + channel];
        var c10 = ink.Pixels[(y0 * ink.W + x1) * 4 + channel];
        var c01 = ink.Pixels[(y1 * ink.W + x0) * 4 + channel];
        var c11 = ink.Pixels[(y1 * ink.W + x1) * 4 + channel];
        var top = c00 + (c10 - c00) * tx;
        var bot = c01 + (c11 - c01) * tx;
        return (byte)Math.Clamp((int)(top + (bot - top) * ty), 0, 255);
    }

    private static byte Mix(byte dst, byte src, float alpha)
        => (byte)Math.Clamp((int)(dst + (src - dst) * alpha), 0, 255);
}
