using System.Numerics;

namespace ImageSharpClone;

/// <summary>An ordered pair of integer x- and y-coordinates.</summary>
public readonly record struct Point(int X, int Y)
{
    public static readonly Point Empty = default;

    public static Point operator +(Point p, Size s) => new(p.X + s.Width, p.Y + s.Height);

    public static Point operator -(Point p, Size s) => new(p.X - s.Width, p.Y - s.Height);

    public static implicit operator PointF(Point p) => new(p.X, p.Y);

    public override string ToString() => $"Point [ X={X}, Y={Y} ]";
}

/// <summary>An ordered pair of floating point x- and y-coordinates.</summary>
public readonly record struct PointF(float X, float Y)
{
    public static implicit operator Vector2(PointF p) => new(p.X, p.Y);

    public static implicit operator PointF(Vector2 v) => new(v.X, v.Y);
}

/// <summary>A pair of integers describing a width and a height.</summary>
public readonly record struct Size(int Width, int Height)
{
    public static readonly Size Empty = default;

    public static Size operator *(Size s, float f) => new((int)MathF.Round(s.Width * f), (int)MathF.Round(s.Height * f));

    public override string ToString() => $"Size [ Width={Width}, Height={Height} ]";
}

/// <summary>An axis aligned integer rectangle.</summary>
public readonly record struct Rectangle(int X, int Y, int Width, int Height)
{
    public static readonly Rectangle Empty = default;

    public Rectangle(Point location, Size size)
        : this(location.X, location.Y, size.Width, size.Height)
    {
    }

    public int Left => X;

    public int Top => Y;

    public int Right => X + Width;

    public int Bottom => Y + Height;

    public Point Location => new(X, Y);

    public Size Size => new(Width, Height);

    public bool IsEmpty => Width <= 0 || Height <= 0;

    public static Rectangle FromLTRB(int left, int top, int right, int bottom) => new(left, top, right - left, bottom - top);

    public bool Contains(int x, int y) => x >= X && x < Right && y >= Y && y < Bottom;

    public bool Contains(Rectangle r) => r.X >= X && r.Y >= Y && r.Right <= Right && r.Bottom <= Bottom;

    public bool IntersectsWith(Rectangle r) => r.X < Right && X < r.Right && r.Y < Bottom && Y < r.Bottom;

    public static Rectangle Intersect(Rectangle a, Rectangle b)
    {
        int x1 = Math.Max(a.X, b.X);
        int x2 = Math.Min(a.Right, b.Right);
        int y1 = Math.Max(a.Y, b.Y);
        int y2 = Math.Min(a.Bottom, b.Bottom);
        return x2 >= x1 && y2 >= y1 ? new Rectangle(x1, y1, x2 - x1, y2 - y1) : Empty;
    }

    public static Rectangle Union(Rectangle a, Rectangle b)
    {
        int x1 = Math.Min(a.X, b.X);
        int x2 = Math.Max(a.Right, b.Right);
        int y1 = Math.Min(a.Y, b.Y);
        int y2 = Math.Max(a.Bottom, b.Bottom);
        return new Rectangle(x1, y1, x2 - x1, y2 - y1);
    }

    public Rectangle Offset(int dx, int dy) => this with { X = X + dx, Y = Y + dy };

    public Rectangle Inflate(int dx, int dy) => new(X - dx, Y - dy, Width + (2 * dx), Height + (2 * dy));

    public override string ToString() => $"Rectangle [ X={X}, Y={Y}, Width={Width}, Height={Height} ]";
}
