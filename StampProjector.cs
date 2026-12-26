using System;
using System.Collections.Generic;
using System.Numerics;

namespace Sharpie;

internal static class StampProjector
{
    public static bool Bake(byte[] skin, int width, int height, StampDesign design, IReadOnlyList<PosedTri> triangles, IReadOnlyList<PosedTri> occluders)
    {
        if (!design.Projected || design.StampPixels < 2f || triangles.Count == 0)
            return false;

        var half = design.StampPixels * 0.5f;
        var depth = BuildDepth(occluders.Count > 0 ? occluders : triangles, design, half);
        var painted = false;

        foreach (var tri in triangles)
        {
            if (!design.Projection.Project(tri.A, out var sa, out var wa) || !design.Projection.Project(tri.B, out var sb, out var wb) || !design.Projection.Project(tri.C, out var sc, out var wc))
                continue;
            if (!OverlapsStamp(sa, sb, sc, design, half))
                continue;

            var minU = MathF.Min(tri.UvA.X, MathF.Min(tri.UvB.X, tri.UvC.X));
            var maxU = MathF.Max(tri.UvA.X, MathF.Max(tri.UvB.X, tri.UvC.X));
            var minV = MathF.Min(tri.UvA.Y, MathF.Min(tri.UvB.Y, tri.UvC.Y));
            var maxV = MathF.Max(tri.UvA.Y, MathF.Max(tri.UvB.Y, tri.UvC.Y));
            var x0 = Math.Clamp((int)MathF.Floor(minU * width), 0, width - 1);
            var x1 = Math.Clamp((int)MathF.Ceiling(maxU * width), 0, width - 1);
            var y0 = Math.Clamp((int)MathF.Floor(minV * height), 0, height - 1);
            var y1 = Math.Clamp((int)MathF.Ceiling(maxV * height), 0, height - 1);

            for (var y = y0; y <= y1; y++)
            {
                var v = (y + 0.5f) / height;
                for (var x = x0; x <= x1; x++)
                {
                    var u = (x + 0.5f) / width;
                    if (!Barycentric(new Vector2(u, v), tri.UvA, tri.UvB, tri.UvC, out var b0, out var b1, out var b2))
                        continue;

                    if (!PerspectiveScreen(b0, b1, b2, wa, wb, wc, sa, sb, sc, out var screen))
                        continue;

                    var stampU = (screen.X - design.ScreenX) / design.StampPixels + 0.5f;
                    var stampV = (screen.Y - design.ScreenY) / design.StampPixels + 0.5f;
                    if (stampU < 0f || stampU > 1f || stampV < 0f || stampV > 1f)
                        continue;

                    var world = tri.A * b0 + tri.B * b1 + tri.C * b2;
                    if (!Visible(screen, world, design, depth))
                        continue;

                    Sample(design.Ink, design.InkSize, stampU, stampV, out var b, out var g, out var r, out var a);
                    if (a == 0)
                        continue;

                    var i = (y * width + x) * 4;
                    var srcA = a / 255f;
                    skin[i] = Mix(skin[i], b, srcA);
                    skin[i + 1] = Mix(skin[i + 1], g, srcA);
                    skin[i + 2] = Mix(skin[i + 2], r, srcA);
                    skin[i + 3] = 255;
                    painted = true;
                }
            }
        }

        return painted;
    }

    public static bool BakeInk(byte[] ink, int width, int height, StampDesign design, IReadOnlyList<PosedTri> triangles, IReadOnlyList<PosedTri> occluders)
    {
        if (!design.Projected || design.StampPixels < 2f || triangles.Count == 0)
            return false;

        Array.Clear(ink);
        var half = design.StampPixels * 0.5f;
        var depth = BuildDepth(occluders.Count > 0 ? occluders : triangles, design, half);
        var painted = false;

        foreach (var tri in triangles)
        {
            if (!design.Projection.Project(tri.A, out var sa, out var wa) || !design.Projection.Project(tri.B, out var sb, out var wb) || !design.Projection.Project(tri.C, out var sc, out var wc))
                continue;
            if (!OverlapsStamp(sa, sb, sc, design, half))
                continue;

            var minU = MathF.Min(tri.UvA.X, MathF.Min(tri.UvB.X, tri.UvC.X));
            var maxU = MathF.Max(tri.UvA.X, MathF.Max(tri.UvB.X, tri.UvC.X));
            var minV = MathF.Min(tri.UvA.Y, MathF.Min(tri.UvB.Y, tri.UvC.Y));
            var maxV = MathF.Max(tri.UvA.Y, MathF.Max(tri.UvB.Y, tri.UvC.Y));
            var x0 = Math.Clamp((int)MathF.Floor(minU * width), 0, width - 1);
            var x1 = Math.Clamp((int)MathF.Ceiling(maxU * width), 0, width - 1);
            var y0 = Math.Clamp((int)MathF.Floor(minV * height), 0, height - 1);
            var y1 = Math.Clamp((int)MathF.Ceiling(maxV * height), 0, height - 1);

            for (var y = y0; y <= y1; y++)
            {
                var v = (y + 0.5f) / height;
                for (var x = x0; x <= x1; x++)
                {
                    var u = (x + 0.5f) / width;
                    if (!Barycentric(new Vector2(u, v), tri.UvA, tri.UvB, tri.UvC, out var b0, out var b1, out var b2))
                        continue;

                    if (!PerspectiveScreen(b0, b1, b2, wa, wb, wc, sa, sb, sc, out var screen))
                        continue;

                    var stampU = (screen.X - design.ScreenX) / design.StampPixels + 0.5f;
                    var stampV = (screen.Y - design.ScreenY) / design.StampPixels + 0.5f;
                    if (stampU < 0f || stampU > 1f || stampV < 0f || stampV > 1f)
                        continue;

                    var world = tri.A * b0 + tri.B * b1 + tri.C * b2;
                    if (!Visible(screen, world, design, depth))
                        continue;

                    Sample(design.Ink, design.InkSize, stampU, stampV, out var b, out var g, out var r, out var a);
                    if (a == 0)
                        continue;

                    var i = (y * width + x) * 4;
                    var srcA = a / 255f;
                    var dstA = ink[i + 3] / 255f;
                    var outA = srcA + dstA * (1f - srcA);
                    if (outA <= 0f)
                        continue;

                    ink[i] = MixOver(ink[i], dstA, b, srcA, outA);
                    ink[i + 1] = MixOver(ink[i + 1], dstA, g, srcA, outA);
                    ink[i + 2] = MixOver(ink[i + 2], dstA, r, srcA, outA);
                    ink[i + 3] = (byte)Math.Clamp((int)(outA * 255f), 0, 255);
                    painted = true;
                }
            }
        }

        return painted;
    }

    private static byte MixOver(byte dst, float dstA, byte src, float srcA, float outA)
        => (byte)Math.Clamp((int)((src * srcA + dst * dstA * (1f - srcA)) / outA), 0, 255);

    private static bool OverlapsStamp(Vector2 a, Vector2 b, Vector2 c, StampDesign design, float half)
    {
        var minX = MathF.Min(a.X, MathF.Min(b.X, c.X));
        var maxX = MathF.Max(a.X, MathF.Max(b.X, c.X));
        var minY = MathF.Min(a.Y, MathF.Min(b.Y, c.Y));
        var maxY = MathF.Max(a.Y, MathF.Max(b.Y, c.Y));
        return maxX >= design.ScreenX - half && minX <= design.ScreenX + half
            && maxY >= design.ScreenY - half && minY <= design.ScreenY + half;
    }

    private static DepthMap BuildDepth(IReadOnlyList<PosedTri> triangles, StampDesign design, float half)
    {
        var map = new DepthMap
        {
            MinX = (int)MathF.Floor(design.ScreenX - half) - 2,
            MinY = (int)MathF.Floor(design.ScreenY - half) - 2,
            Width = Math.Max(1, (int)MathF.Ceiling(half * 2f) + 4),
        };
        map.Height = map.Width;
        map.Values = new float[map.Width * map.Height];
        Array.Fill(map.Values, float.MaxValue);

        foreach (var tri in triangles)
        {
            if (!design.Projection.Project(tri.A, out var a, out var wa) || !design.Projection.Project(tri.B, out var b, out var wb) || !design.Projection.Project(tri.C, out var c, out var wc))
                continue;
            if (!OverlapsStamp(a, b, c, design, half + 2f))
                continue;

            Rasterize(map, a, b, c, wa, wb, wc, tri, design.Camera);
        }

        return map;
    }

    private static void Rasterize(DepthMap map, Vector2 a, Vector2 b, Vector2 c, float wa, float wb, float wc, PosedTri tri, Vector3 camera)
    {
        var x0 = Math.Clamp((int)MathF.Floor(MathF.Min(a.X, MathF.Min(b.X, c.X))) - map.MinX, 0, map.Width - 1);
        var x1 = Math.Clamp((int)MathF.Ceiling(MathF.Max(a.X, MathF.Max(b.X, c.X))) - map.MinX, 0, map.Width - 1);
        var y0 = Math.Clamp((int)MathF.Floor(MathF.Min(a.Y, MathF.Min(b.Y, c.Y))) - map.MinY, 0, map.Height - 1);
        var y1 = Math.Clamp((int)MathF.Ceiling(MathF.Max(a.Y, MathF.Max(b.Y, c.Y))) - map.MinY, 0, map.Height - 1);

        for (var y = y0; y <= y1; y++)
        {
            for (var x = x0; x <= x1; x++)
            {
                var point = new Vector2(map.MinX + x + 0.5f, map.MinY + y + 0.5f);
                if (!Barycentric(point, a, b, c, out var s0, out var s1, out var s2))
                    continue;
                if (!AffineWeights(s0, s1, s2, wa, wb, wc, out var b0, out var b1, out var b2))
                    continue;

                var world = tri.A * b0 + tri.B * b1 + tri.C * b2;
                var distance = Vector3.Distance(camera, world);
                var i = y * map.Width + x;
                if (distance < map.Values[i])
                    map.Values[i] = distance;
            }
        }
    }

    private static bool Visible(Vector2 screen, Vector3 world, StampDesign design, DepthMap depth)
    {
        var x = (int)MathF.Floor(screen.X) - depth.MinX;
        var y = (int)MathF.Floor(screen.Y) - depth.MinY;
        if ((uint)x >= (uint)depth.Width || (uint)y >= (uint)depth.Height)
            return false;

        var closest = depth.Values[y * depth.Width + x];
        if (closest == float.MaxValue)
            return true;

        var distance = Vector3.Distance(design.Camera, world);
        return distance <= closest + MathF.Max(0.012f, closest * 0.01f);
    }

    private static bool PerspectiveScreen(float b0, float b1, float b2, float wa, float wb, float wc, Vector2 sa, Vector2 sb, Vector2 sc, out Vector2 screen)
    {
        screen = default;
        if (MathF.Abs(wa) < 0.00001f || MathF.Abs(wb) < 0.00001f || MathF.Abs(wc) < 0.00001f)
            return false;

        // UV barycentrics are affine on the surface. Project before dividing by W.
        var i0 = b0 * wa;
        var i1 = b1 * wb;
        var i2 = b2 * wc;
        var sum = i0 + i1 + i2;
        if (MathF.Abs(sum) < 0.00001f)
            return false;

        screen = (sa * i0 + sb * i1 + sc * i2) / sum;
        return true;
    }

    private static bool AffineWeights(float s0, float s1, float s2, float wa, float wb, float wc, out float b0, out float b1, out float b2)
    {
        b0 = b1 = b2 = 0f;
        // Recover surface barycentrics from screen-space rasterization.
        var i0 = s0 / wa;
        var i1 = s1 / wb;
        var i2 = s2 / wc;
        var sum = i0 + i1 + i2;
        if (MathF.Abs(sum) < 0.00001f)
            return false;

        b0 = i0 / sum;
        b1 = i1 / sum;
        b2 = i2 / sum;
        return true;
    }

    private static bool Barycentric(Vector2 p, Vector2 a, Vector2 b, Vector2 c, out float u, out float v, out float w)
    {
        u = v = w = 0f;
        var v0 = b - a;
        var v1 = c - a;
        var v2 = p - a;
        var den = v0.X * v1.Y - v1.X * v0.Y;
        if (MathF.Abs(den) < 0.0000001f)
            return false;

        v = (v2.X * v1.Y - v1.X * v2.Y) / den;
        w = (v0.X * v2.Y - v2.X * v0.Y) / den;
        u = 1f - v - w;
        return u >= -0.001f && v >= -0.001f && w >= -0.001f;
    }

    private static void Sample(byte[] ink, int size, float u, float v, out byte b, out byte g, out byte r, out byte a)
    {
        var x = Math.Clamp(u, 0f, 1f) * (size - 1);
        var y = Math.Clamp(v, 0f, 1f) * (size - 1);
        var x0 = (int)x;
        var y0 = (int)y;
        var x1 = Math.Min(size - 1, x0 + 1);
        var y1 = Math.Min(size - 1, y0 + 1);
        var tx = x - x0;
        var ty = y - y0;
        b = Lerp(ink, size, x0, y0, x1, y1, tx, ty, 0);
        g = Lerp(ink, size, x0, y0, x1, y1, tx, ty, 1);
        r = Lerp(ink, size, x0, y0, x1, y1, tx, ty, 2);
        a = Lerp(ink, size, x0, y0, x1, y1, tx, ty, 3);
    }

    private static byte Lerp(byte[] ink, int size, int x0, int y0, int x1, int y1, float tx, float ty, int channel)
    {
        var c00 = ink[(y0 * size + x0) * 4 + channel];
        var c10 = ink[(y0 * size + x1) * 4 + channel];
        var c01 = ink[(y1 * size + x0) * 4 + channel];
        var c11 = ink[(y1 * size + x1) * 4 + channel];
        var top = c00 + (c10 - c00) * tx;
        var bot = c01 + (c11 - c01) * tx;
        return (byte)Math.Clamp((int)(top + (bot - top) * ty), 0, 255);
    }

    private static byte Mix(byte dst, byte src, float alpha)
        => (byte)Math.Clamp((int)(dst + (src - dst) * alpha), 0, 255);

    private sealed class DepthMap
    {
        public int MinX;
        public int MinY;
        public int Width;
        public int Height;
        public float[] Values = [];
    }
}
