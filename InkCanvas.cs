using System;
using System.Numerics;

namespace Sharpie;

internal sealed class InkCanvas
{
    public const int Size = 384;

    public byte[] Pixels { get; } = new byte[Size * Size * 4];
    public bool Dirty { get; private set; } = true;
    public Vector4 Color = new(1f, 0.24f, 0.71f, 1f);
    public float Brush = 10f;
    public bool Eraser;

    private Vector2? last;

    public bool HasInk
    {
        get
        {
            for (var i = 3; i < Pixels.Length; i += 4)
            {
                if (Pixels[i] != 0)
                    return true;
            }

            return false;
        }
    }

    public void Clear()
    {
        Array.Clear(Pixels);
        Dirty = true;
        last = null;
    }

    public void MarkClean() => Dirty = false;

    public void BeginStroke() => last = null;

    public void StrokeTo(Vector2 point)
    {
        point.X = Math.Clamp(point.X, 0f, Size - 1);
        point.Y = Math.Clamp(point.Y, 0f, Size - 1);
        if (last is Vector2 previous)
        {
            var delta = point - previous;
            var steps = Math.Max(1, (int)MathF.Ceiling(delta.Length()));
            for (var i = 1; i <= steps; i++)
                Dab(previous + delta * (i / (float)steps));
        }
        else
        {
            Dab(point);
        }

        last = point;
        Dirty = true;
    }

    public byte[] CopyPixels()
    {
        var copy = new byte[Pixels.Length];
        Buffer.BlockCopy(Pixels, 0, copy, 0, Pixels.Length);
        return copy;
    }

    private void Dab(Vector2 point)
    {
        var radius = Math.Max(1f, Brush);
        var minX = Math.Max(0, (int)MathF.Floor(point.X - radius));
        var maxX = Math.Min(Size - 1, (int)MathF.Ceiling(point.X + radius));
        var minY = Math.Max(0, (int)MathF.Floor(point.Y - radius));
        var maxY = Math.Min(Size - 1, (int)MathF.Ceiling(point.Y + radius));
        var radiusSq = radius * radius;

        var b = (byte)Math.Clamp((int)(Color.Z * 255f), 0, 255);
        var g = (byte)Math.Clamp((int)(Color.Y * 255f), 0, 255);
        var r = (byte)Math.Clamp((int)(Color.X * 255f), 0, 255);

        for (var y = minY; y <= maxY; y++)
        {
            for (var x = minX; x <= maxX; x++)
            {
                var dx = x + 0.5f - point.X;
                var dy = y + 0.5f - point.Y;
                var distSq = dx * dx + dy * dy;
                if (distSq > radiusSq)
                    continue;

                var edge = 1f - MathF.Sqrt(distSq) / radius;
                var alpha = (byte)Math.Clamp((int)(edge * Color.W * 255f), 0, 255);
                var i = (y * Size + x) * 4;
                if (Eraser)
                {
                    var keep = 255 - alpha;
                    Pixels[i + 3] = (byte)(Pixels[i + 3] * keep / 255);
                    continue;
                }

                var srcA = alpha / 255f;
                var dstA = Pixels[i + 3] / 255f;
                var outA = srcA + dstA * (1f - srcA);
                if (outA <= 0f)
                    continue;

                Pixels[i] = Blend(Pixels[i], b, srcA, dstA, outA);
                Pixels[i + 1] = Blend(Pixels[i + 1], g, srcA, dstA, outA);
                Pixels[i + 2] = Blend(Pixels[i + 2], r, srcA, dstA, outA);
                Pixels[i + 3] = (byte)Math.Clamp((int)(outA * 255f), 0, 255);
            }
        }
    }

    private static byte Blend(byte dst, byte src, float srcA, float dstA, float outA)
    {
        var value = (src * srcA + dst * dstA * (1f - srcA)) / outA;
        return (byte)Math.Clamp((int)value, 0, 255);
    }
}
