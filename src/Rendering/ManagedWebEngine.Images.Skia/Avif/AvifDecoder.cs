using System.Buffers.Binary;

namespace ManagedWebEngine.Images.Skia.Avif;

/// <summary>
/// Decodes AVIF still images (a single image or a grid, with its alpha auxiliary image, clean aperture, rotation and mirror)
/// and the first frame of an image sequence into BGRA8 premultiplied. The container is read in managed code
/// (<see cref="AvifContainer"/>), AV1 is decoded by dav1d (<see cref="Dav1d"/>), and YUV (4:0:0, 4:2:0, 4:2:2, 4:4:4; 8, 10
/// and 12 bit; limited or full range) becomes RGB with the matrix coefficients of the nclx colr (BT.601, BT.709, BT.2020,
/// identity) or else of the AV1 sequence header. ICC profiles are not applied, as for Skia's formats. A broken file is null.
/// </summary>
internal static class AvifDecoder
{
    /// <summary>The engine's limit of a decoded image: its BGRA pixels must fit into one array.</summary>
    private static readonly long MaxPixels = Array.MaxLength / 4;

    public static ImageInfo? Probe(ReadOnlySpan<byte> data)
    {
        try
        {
            if (AvifContainer.Read(data) is not { } container || Image(container) is not { } image)
            {
                return null;
            }

            var (width, height) = image.Property<AvifProperty.Ispe>() is { } ispe ? (ispe.Width, ispe.Height) : (0, 0);
            if (image.Property<AvifProperty.Clap>() is { } clap && CleanAperture(clap, width, height) is { } crop)
            {
                (width, height) = (crop.Width, crop.Height);
            }

            if (image.Property<AvifProperty.Irot>() is { Angle: 1 or 3 })
            {
                (width, height) = (height, width);
            }

            return width > 0 && height > 0 ? new ImageInfo("avif", width, height, container.PrimaryItem is null && container.HasSequence) : null;
        }
        catch (Exception exception) when (IsBrokenData(exception))
        {
            return null;
        }
    }

    public static Bitmap? Decode(ReadOnlySpan<byte> data)
    {
        try
        {
            return DecodeImage(data);
        }
        catch (Exception exception) when (IsBrokenData(exception))
        {
            return null;
        }
    }

    private static bool IsBrokenData(Exception exception) =>
        exception is InvalidDataException or OverflowException or ArgumentException or IndexOutOfRangeException or OutOfMemoryException;

    // The primary item, or the first sample of the sequence when the file has no primary item.
    private static AvifItem? Image(AvifContainer container) => container.PrimaryItem ?? container.FirstSample;

    private static Bitmap? DecodeImage(ReadOnlySpan<byte> data)
    {
        if (AvifContainer.Read(data) is not { } container || Image(container) is not { } image)
        {
            return null;
        }

        if (Plane(container, data, image, alpha: false) is not { } colour)
        {
            return null;
        }

        if (container.PrimaryItem is not null && container.AlphaOf(image) is { } alphaItem)
        {
            if (Plane(container, data, alphaItem, alpha: true) is not { } alpha || alpha.Width != colour.Width || alpha.Height != colour.Height)
            {
                return null;
            }

            for (var i = 0; i < alpha.Width * alpha.Height; i++)
            {
                colour.Pixels[(i * 4) + 3] = alpha.Pixels[i * 4];
            }
        }

        if (image.Property<AvifProperty.Clap>() is { } clap && CleanAperture(clap, colour.Width, colour.Height) is { } crop)
        {
            colour = colour.Crop(crop.X, crop.Y, crop.Width, crop.Height);
        }

        if (image.Property<AvifProperty.Irot>() is { Angle: > 0 } irot)
        {
            colour = colour.Rotate(irot.Angle);
        }

        if (image.Property<AvifProperty.Imir>() is { } imir)
        {
            colour = colour.Mirror(imir.Axis);
        }

        return colour.ToPremultipliedBitmap();
    }

    // An item as BGRA (alpha: the alpha image's samples in every channel): an av01 item, or a grid of av01 tiles.
    private static Rgba? Plane(AvifContainer container, ReadOnlySpan<byte> data, AvifItem item, bool alpha)
    {
        if (item.Type == "av01")
        {
            return Tile(container.ItemData(data, item), item.Property<AvifProperty.Nclx>(), alpha);
        }

        if (item.Type != "grid")
        {
            return null;
        }

        var grid = container.ItemData(data, item);
        if (grid.Length < 8 || grid[0] != 0)
        {
            return null;
        }

        var rows = grid[2] + 1;
        var columns = grid[3] + 1;
        var wide = (grid[1] & 1) != 0;
        var width = wide ? (long)BinaryPrimitives.ReadUInt32BigEndian(grid.AsSpan(4)) : BinaryPrimitives.ReadUInt16BigEndian(grid.AsSpan(4));
        var height = wide
            ? (grid.Length >= 12 ? (long)BinaryPrimitives.ReadUInt32BigEndian(grid.AsSpan(8)) : throw new InvalidDataException("The grid is too short."))
            : BinaryPrimitives.ReadUInt16BigEndian(grid.AsSpan(6));
        if (width <= 0 || height <= 0 || width * height > MaxPixels || item.DerivedFrom.Count != rows * columns)
        {
            return null;
        }

        var output = new Rgba((int)width, (int)height);
        var nclx = item.Property<AvifProperty.Nclx>();
        for (var index = 0; index < item.DerivedFrom.Count; index++)
        {
            if (container.Item(item.DerivedFrom[index]) is not { Type: "av01" } tileItem
                || Tile(container.ItemData(data, tileItem), tileItem.Property<AvifProperty.Nclx>() ?? nclx, alpha) is not { } tile)
            {
                return null;
            }

            // Every tile has the same size; the tiles cover the output, and what lies past its right and bottom edge is cut.
            output.Paste(tile, (index % columns) * tile.Width, (index / columns) * tile.Height);
        }

        return output;
    }

    private static Rgba? Tile(byte[] obus, AvifProperty.Nclx? nclx, bool alpha)
    {
        if (Dav1d.Decode(obus, MaxPixels) is not { } picture)
        {
            return null;
        }

        return alpha ? ToAlpha(picture) : ToRgba(picture, nclx?.Matrix ?? picture.Matrix);
    }

    private static Rgba ToAlpha(YuvPicture picture)
    {
        var output = new Rgba(picture.Width, picture.Height);
        var (offset, scale) = LumaRange(picture.BitDepth, picture.FullRange);
        var luma = picture.Planes[0];
        for (var i = 0; i < luma.Length; i++)
        {
            output.Pixels[i * 4] = ToByte((luma[i] - offset) * scale);
        }

        return output;
    }

    private static Rgba ToRgba(YuvPicture picture, int matrix)
    {
        var output = new Rgba(picture.Width, picture.Height);
        var (lumaOffset, lumaScale) = LumaRange(picture.BitDepth, picture.FullRange);
        var chromaOffset = 1 << (picture.BitDepth - 1);
        var max = (1 << picture.BitDepth) - 1;
        var chromaScale = picture.FullRange ? 1f / max : 1f / (224 << (picture.BitDepth - 8));
        var (kr, kb) = Coefficients(matrix);
        var kg = 1f - kr - kb;
        var shiftX = picture.Layout is 1 or 2 ? 1 : 0;
        var shiftY = picture.Layout == 1 ? 1 : 0;
        var y = picture.Planes[0];
        for (var row = 0; row < picture.Height; row++)
        {
            for (var column = 0; column < picture.Width; column++)
            {
                var luma = (y[(row * picture.Width) + column] - lumaOffset) * lumaScale;
                float r, g, b;
                if (picture.Layout == 0)
                {
                    r = g = b = luma;
                }
                else
                {
                    var chroma = ((row >> shiftY) * picture.ChromaWidth) + (column >> shiftX);
                    var cb = (picture.Planes[1][chroma] - chromaOffset) * chromaScale;
                    var cr = (picture.Planes[2][chroma] - chromaOffset) * chromaScale;
                    if (matrix == 0)
                    {
                        // Identity (GBR): Y holds green, U blue and V red.
                        g = luma;
                        r = (picture.Planes[2][chroma] - lumaOffset) * lumaScale;
                        b = (picture.Planes[1][chroma] - lumaOffset) * lumaScale;
                    }
                    else
                    {
                        r = luma + (2 * (1 - kr) * cr);
                        b = luma + (2 * (1 - kb) * cb);
                        g = (luma - (kr * r) - (kb * b)) / kg;
                    }
                }

                var pixel = ((row * picture.Width) + column) * 4;
                output.Pixels[pixel] = ToByte(b);
                output.Pixels[pixel + 1] = ToByte(g);
                output.Pixels[pixel + 2] = ToByte(r);
                output.Pixels[pixel + 3] = 255;
            }
        }

        return output;
    }

    private static (int Offset, float Scale) LumaRange(int bitDepth, bool fullRange) =>
        fullRange ? (0, 1f / ((1 << bitDepth) - 1)) : (16 << (bitDepth - 8), 1f / (219 << (bitDepth - 8)));

    // Kr and Kb of the CICP matrix coefficients (ITU-T H.273); unspecified and the rest fall back to BT.601, as libavif does.
    private static (float Kr, float Kb) Coefficients(int matrix) => matrix switch
    {
        1 => (0.2126f, 0.0722f),
        4 => (0.30f, 0.11f),
        7 => (0.212f, 0.087f),
        9 or 10 => (0.2627f, 0.0593f),
        _ => (0.299f, 0.114f),
    };

    private static byte ToByte(float value) => (byte)Math.Clamp((int)MathF.Round(value * 255f), 0, 255);

    // The clean aperture (HEIF 6.5.9): a centred crop window moved by the offsets; null when it is not a whole-pixel crop inside the image.
    private static (int X, int Y, int Width, int Height)? CleanAperture(AvifProperty.Clap clap, int width, int height)
    {
        if (clap.WidthD == 0 || clap.HeightD == 0 || clap.HorizOffD == 0 || clap.VertOffD == 0)
        {
            return null;
        }

        var cropWidth = (double)clap.WidthN / clap.WidthD;
        var cropHeight = (double)clap.HeightN / clap.HeightD;
        var x = ((width - 1) / 2.0) + ((double)clap.HorizOffN / clap.HorizOffD) - ((cropWidth - 1) / 2.0);
        var y = ((height - 1) / 2.0) + ((double)clap.VertOffN / clap.VertOffD) - ((cropHeight - 1) / 2.0);
        if (cropWidth != Math.Floor(cropWidth) || cropHeight != Math.Floor(cropHeight) || x != Math.Floor(x) || y != Math.Floor(y)
            || x < 0 || y < 0 || cropWidth < 1 || cropHeight < 1 || x + cropWidth > width || y + cropHeight > height)
        {
            return null;
        }

        return ((int)x, (int)y, (int)cropWidth, (int)cropHeight);
    }

    /// <summary>Straight (not premultiplied) BGRA pixels while the image is assembled.</summary>
    private sealed class Rgba(int width, int height)
    {
        public int Width { get; } = width;

        public int Height { get; } = height;

        public byte[] Pixels { get; } = new byte[(long)width * height * 4];

        public void Paste(Rgba tile, int left, int top)
        {
            for (var row = 0; row < tile.Height && top + row < Height; row++)
            {
                var columns = Math.Min(tile.Width, Width - left);
                if (columns <= 0)
                {
                    return;
                }

                tile.Pixels.AsSpan(row * tile.Width * 4, columns * 4).CopyTo(Pixels.AsSpan((((top + row) * Width) + left) * 4));
            }
        }

        public Rgba Crop(int x, int y, int width, int height)
        {
            var result = new Rgba(width, height);
            for (var row = 0; row < height; row++)
            {
                Pixels.AsSpan((((y + row) * Width) + x) * 4, width * 4).CopyTo(result.Pixels.AsSpan(row * width * 4));
            }

            return result;
        }

        /// <summary>Rotates by 90 × <paramref name="angle"/> degrees anticlockwise.</summary>
        public Rgba Rotate(int angle)
        {
            var result = angle == 2 ? new Rgba(Width, Height) : new Rgba(Height, Width);
            for (var y = 0; y < Height; y++)
            {
                for (var x = 0; x < Width; x++)
                {
                    var (targetX, targetY) = angle switch
                    {
                        1 => (y, Width - 1 - x),
                        2 => (Width - 1 - x, Height - 1 - y),
                        _ => (Height - 1 - y, x),
                    };
                    Pixels.AsSpan(((y * Width) + x) * 4, 4).CopyTo(result.Pixels.AsSpan(((targetY * result.Width) + targetX) * 4));
                }
            }

            return result;
        }

        /// <summary>Axis 0 exchanges top and bottom, axis 1 left and right.</summary>
        public Rgba Mirror(int axis)
        {
            var result = new Rgba(Width, Height);
            for (var y = 0; y < Height; y++)
            {
                for (var x = 0; x < Width; x++)
                {
                    var (targetX, targetY) = axis == 0 ? (x, Height - 1 - y) : (Width - 1 - x, y);
                    Pixels.AsSpan(((y * Width) + x) * 4, 4).CopyTo(result.Pixels.AsSpan(((targetY * Width) + targetX) * 4));
                }
            }

            return result;
        }

        public Bitmap ToPremultipliedBitmap()
        {
            for (var i = 0; i < Pixels.Length; i += 4)
            {
                var alpha = Pixels[i + 3];
                if (alpha != 255)
                {
                    Pixels[i] = (byte)(((Pixels[i] * alpha) + 127) / 255);
                    Pixels[i + 1] = (byte)(((Pixels[i + 1] * alpha) + 127) / 255);
                    Pixels[i + 2] = (byte)(((Pixels[i + 2] * alpha) + 127) / 255);
                }
            }

            return new Bitmap(Width, Height, Width * 4, Pixels);
        }
    }
}
