using System;
using System.Collections.Generic;
using System.Numerics;

namespace Sharpie;

internal sealed class InkCanvas
{
    public const int Size = 384;
    public static readonly Vector4[] Swatches =
    [
        new(1f, 0.24f, 0.71f, 1f),
        new(1f, 0.92f, 0.22f, 1f),
        new(0.20f, 0.85f, 0.95f, 1f),
        new(0.35f, 0.95f, 0.55f, 1f),
        new(1f, 1f, 1f, 1f),
        new(0.08f, 0.08f, 0.08f, 1f),
    ];

    public byte[] Pixels { get; } = new byte[Size * Size * 4];
    public bool Dirty { get; private set; } = true;
    public Vector4 Color = new(1f, 0.24f, 0.71f, 1f);
    public float Brush = 10f;
    public bool Eraser;
    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;

    private readonly Stack<byte[]> undo = new();
    private readonly Stack<byte[]> redo = new();
    private Vector2? last;
    private bool stroking;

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
        if (!HasInk)
            return;
        Remember();
        Array.Clear(Pixels);
        Dirty = true;
        last = null;
        stroking = false;
    }

    public void MarkClean() => Dirty = false;

    public void BeginStroke()
    {
        if (stroking)
            return;
        Remember();
        stroking = true;
        last = null;
    }

    public void EndStroke()
    {
        stroking = false;
        last = null;
    }

    public void Undo() => Swap(undo, redo);

    public void Redo() => Swap(redo, undo);

    public void StrokeTo(Vector2 point, bool erase)
    {
        point.X = Math.Clamp(point.X, 0f, Size - 1);
        point.Y = Math.Clamp(point.Y, 0f, Size - 1);
        if (last is Vector2 previous)
        {
            var delta = point - previous;
            var steps = Math.Max(1, (int)MathF.Ceiling(delta.Length()));
            for (var i = 1; i <= steps; i++)
                Dab(previous + delta * (i / (float)steps), erase);
        }
        else
        {
            Dab(point, erase);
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

    private void Remember()
    {
        var copy = new byte[Pixels.Length];
        Buffer.BlockCopy(Pixels, 0, copy, 0, Pixels.Length);
        undo.Push(copy);
        if (undo.Count > 24)
        {
            var kept = new Stack<byte[]>();
            for (var i = 0; i < 24; i++)
                kept.Push(undo.Pop());
            undo.Clear();
            while (kept.Count > 0)
                undo.Push(kept.Pop());
        }

        redo.Clear();
    }

    private void Swap(Stack<byte[]> from, Stack<byte[]> to)
    {
        if (from.Count == 0)
            return;
        var current = new byte[Pixels.Length];
        Buffer.BlockCopy(Pixels, 0, current, 0, Pixels.Length);
        to.Push(current);
        var previous = from.Pop();
        Buffer.BlockCopy(previous, 0, Pixels, 0, Pixels.Length);
        Dirty = true;
        last = null;
        stroking = false;
    }

    private void Dab(Vector2 point, bool erase)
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
                if (erase)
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
