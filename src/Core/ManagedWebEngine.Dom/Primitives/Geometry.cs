namespace ManagedWebEngine.Primitives;

/// <summary>A point in CSS px.</summary>
public readonly record struct Point(float X, float Y);

/// <summary>A size in CSS px.</summary>
public readonly record struct Size(float Width, float Height);

/// <summary>A rectangle in CSS px.</summary>
public readonly record struct Rect(float X, float Y, float Width, float Height);

/// <summary>Four edges: margins, borders, padding.</summary>
public readonly record struct Edges(float Top, float Right, float Bottom, float Left);

/// <summary>The radii of the four corners of a box.</summary>
public readonly record struct CornerRadii(Size TopLeft, Size TopRight, Size BottomRight, Size BottomLeft);

/// <summary>A size in device pixels.</summary>
public readonly record struct PixelSize(int Width, int Height);

/// <summary>An sRGB colour with straight alpha.</summary>
public readonly record struct Color(byte R, byte G, byte B, byte A);
