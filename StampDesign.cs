using System;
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
