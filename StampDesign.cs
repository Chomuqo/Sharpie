using System;
using System.Collections.Generic;
using System.Numerics;

namespace Sharpie;

internal sealed class StampDesign
{
    public byte[] Ink = [];
    public int InkSize;
    public string Slot = "Body";
    public float U = 0.5f;
    public float V = 0.5f;
    public float Scale = 0.18f;
    public bool Projected;
    public StampProjection Projection;
    public List<PosedSkin> Skins = [];
    public Vector3 Origin;
    public Vector3 Right;
    public Vector3 Down;
    public Vector3 Camera;
    public float HalfSize;
    public float StampPixels;
    public float ScreenX;
    public float ScreenY;

    public bool HasInk
    {
        get
        {
            for (var i = 3; i < Ink.Length; i += 4)
            {
                if (Ink[i] != 0)
                    return true;
            }

            return false;
        }
    }

    public StampDesign Copy()
    {
        var copy = new byte[Ink.Length];
        Buffer.BlockCopy(Ink, 0, copy, 0, Ink.Length);
        return new StampDesign
        {
            Ink = copy,
            InkSize = InkSize,
            Slot = Slot,
            U = U,
            V = V,
            Scale = Scale,
            Projected = Projected,
            Projection = Projection,
            Skins = Skins,
            Origin = Origin,
            Right = Right,
            Down = Down,
            Camera = Camera,
            HalfSize = HalfSize,
            StampPixels = StampPixels,
            ScreenX = ScreenX,
            ScreenY = ScreenY,
        };
    }
}

// Keep the ImGui viewport and camera from the click, even if baking runs next tick.
internal readonly record struct StampProjection(Matrix4x4 ViewProjection, Vector2 Size)
{
    public bool Project(Vector3 world, out Vector2 screen, out float clipW)
    {
        var clip = Vector4.Transform(new Vector4(world, 1f), ViewProjection);
        clipW = clip.W;
        screen = default;
        if (!(clipW > 0.00001f) || !float.IsFinite(clipW))
            return false;

        screen = new Vector2(1f + clip.X / clipW, 1f - clip.Y / clipW) * Size * 0.5f;
        return float.IsFinite(screen.X) && float.IsFinite(screen.Y);
    }
}
