namespace SpaceBattle2026.Core;

public readonly record struct IntVector(int X, int Y);

internal sealed class Arena
{
    public Arena(int width, int height)
    {
        if (width <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "Battlefield width must be positive.");

        if (height <= 0)
            throw new ArgumentOutOfRangeException(nameof(height), "Battlefield height must be positive.");

        Width = width;
        Height = height;
    }

    public int Width { get; }
    public int Height { get; }

    public bool Contains(long x, long y) =>
        x >= 0 && x < Width && y >= 0 && y < Height;
}
