using System.Buffers.Binary;
using System.Text;

namespace ManagedWebEngine.Images.Skia.Avif;

/// <summary>
/// The parts of an AVIF file (ISOBMFF: ISO/IEC 14496-12, HEIF ISO/IEC 23008-12, AV1 Image File Format) the decoder needs:
/// the brands of <c>ftyp</c>, the items of <c>meta</c> (<c>pitm</c>, <c>iloc</c>, <c>iinf</c>, <c>iref</c>, <c>idat</c>,
/// <c>iprp</c> with <c>ipco</c> and <c>ipma</c>) and, for an image sequence without a primary item, the first sample of
/// its first colour track. Broken boxes throw <see cref="InvalidDataException"/>.
/// </summary>
internal sealed class AvifContainer
{
    private readonly Dictionary<uint, AvifItem> _items = [];

    private AvifContainer()
    {
    }

    public uint? PrimaryItemId { get; private set; }

    public bool HasSequence => FirstSample is not null;

    /// <summary>The first sample of the first colour track of an image sequence (avis), with its sample entry's properties.</summary>
    public AvifItem? FirstSample { get; private set; }

    public AvifItem? PrimaryItem => PrimaryItemId is { } id && _items.TryGetValue(id, out var item) ? item : null;

    public AvifItem? Item(uint id) => _items.GetValueOrDefault(id);

    /// <summary>The alpha auxiliary image of <paramref name="item"/>: an item with an auxl reference to it and an alpha auxC.</summary>
    public AvifItem? AlphaOf(AvifItem item) =>
        _items.Values.FirstOrDefault(i => i.AuxiliaryFor == item.Id && i.AuxiliaryType is "urn:mpeg:mpegB:cicp:systems:auxiliary:alpha" or "urn:mpeg:hevc:2015:auxid:1");

    /// <summary>True when the bytes start with an ftyp box whose major or compatible brands name avif or avis.</summary>
    public static bool HasAvifBrand(ReadOnlySpan<byte> data)
    {
        if (data.Length < 16 || !data.Slice(4, 4).SequenceEqual("ftyp"u8))
        {
            return false;
        }

        var size = BinaryPrimitives.ReadUInt32BigEndian(data);
        if (size < 16 || size > data.Length)
        {
            return false;
        }

        if (IsAvifBrand(data.Slice(8, 4)))
        {
            return true;
        }

        for (var offset = 16; offset + 4 <= size; offset += 4)
        {
            if (IsAvifBrand(data.Slice(offset, 4)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsAvifBrand(ReadOnlySpan<byte> brand) => brand.SequenceEqual("avif"u8) || brand.SequenceEqual("avis"u8);

    /// <summary>Reads the file. Null when it is not AVIF (no avif or avis brand); throws on a broken AVIF file.</summary>
    public static AvifContainer? Read(ReadOnlySpan<byte> data)
    {
        if (!HasAvifBrand(data))
        {
            return null;
        }

        var container = new AvifContainer();
        foreach (var box in Boxes(data, 0, data.Length))
        {
            if (box.Type == "meta")
            {
                container.ReadMeta(data, box.Body(data)[4..], box.BodyStart + 4);
            }
            else if (box.Type == "moov")
            {
                container.FirstSample ??= ReadFirstSample(data, box.BodyStart, box.End);
            }
        }

        return container;
    }

    /// <summary>The bytes of an item: its extents in the file (construction method 0) or in idat (method 1).</summary>
    public byte[] ItemData(ReadOnlySpan<byte> file, AvifItem item)
    {
        var total = 0L;
        foreach (var extent in item.Extents)
        {
            total += extent.Length;
        }

        if (total <= 0 || total > Array.MaxLength)
        {
            throw new InvalidDataException("The item has no data.");
        }

        var source = item.ConstructionMethod switch
        {
            0 => file,
            1 => _idat is { } idat ? file.Slice(idat.Start, idat.Length) : throw new InvalidDataException("idat is missing."),
            _ => throw new InvalidDataException("Unsupported construction method."),
        };
        var result = new byte[total];
        var position = 0;
        foreach (var (offset, length) in item.Extents)
        {
            if (offset < 0 || length < 0 || offset + length > source.Length)
            {
                throw new InvalidDataException("An item extent lies outside the file.");
            }

            source.Slice((int)offset, (int)length).CopyTo(result.AsSpan(position));
            position += (int)length;
        }

        return result;
    }

    private (int Start, int Length)? _idat;

    private void ReadMeta(ReadOnlySpan<byte> file, ReadOnlySpan<byte> meta, int metaStart)
    {
        var properties = new List<AvifProperty>();
        var associations = new List<(uint Item, List<int> Indexes)>();
        foreach (var box in Boxes(file, metaStart, metaStart + meta.Length))
        {
            var body = box.Body(file);
            switch (box.Type)
            {
                case "pitm":
                    PrimaryItemId = body[0] == 0 ? ReadU16(body, 4) : ReadU32(body, 4);
                    break;
                case "iloc":
                    ReadIloc(body);
                    break;
                case "iinf":
                    ReadIinf(file, box);
                    break;
                case "iref":
                    ReadIref(file, box);
                    break;
                case "idat":
                    _idat = (box.BodyStart, box.End - box.BodyStart);
                    break;
                case "iprp":
                    foreach (var child in Boxes(file, box.BodyStart, box.End))
                    {
                        if (child.Type == "ipco")
                        {
                            foreach (var property in Boxes(file, child.BodyStart, child.End))
                            {
                                properties.Add(ReadProperty(property.Type, property.Body(file)));
                            }
                        }
                        else if (child.Type == "ipma")
                        {
                            associations.AddRange(ReadIpma(child.Body(file)));
                        }
                    }

                    break;
            }
        }

        foreach (var (itemId, indexes) in associations)
        {
            var item = ItemOrNew(itemId);
            foreach (var index in indexes)
            {
                if (index > 0 && index <= properties.Count)
                {
                    item.Properties.Add(properties[index - 1]);
                }
            }
        }
    }

    private AvifItem ItemOrNew(uint id)
    {
        if (!_items.TryGetValue(id, out var item))
        {
            item = new AvifItem(id);
            _items[id] = item;
        }

        return item;
    }

    private void ReadIloc(ReadOnlySpan<byte> body)
    {
        var version = body[0];
        var position = 4;
        var sizes = ReadU16(body, position);
        position += 2;
        var offsetSize = sizes >> 12;
        var lengthSize = (sizes >> 8) & 0xF;
        var baseOffsetSize = (sizes >> 4) & 0xF;
        var indexSize = version is 1 or 2 ? sizes & 0xF : 0;
        uint count;
        if (version < 2)
        {
            count = ReadU16(body, position);
            position += 2;
        }
        else
        {
            count = ReadU32(body, position);
            position += 4;
        }

        for (var i = 0u; i < count; i++)
        {
            uint id;
            if (version < 2)
            {
                id = ReadU16(body, position);
                position += 2;
            }
            else
            {
                id = ReadU32(body, position);
                position += 4;
            }

            var item = ItemOrNew(id);
            if (version is 1 or 2)
            {
                item.ConstructionMethod = ReadU16(body, position) & 0xF;
                position += 2;
            }

            position += 2; // data_reference_index
            var baseOffset = ReadSized(body, ref position, baseOffsetSize);
            var extents = ReadU16(body, position);
            position += 2;
            for (var e = 0; e < extents; e++)
            {
                ReadSized(body, ref position, indexSize);
                var offset = ReadSized(body, ref position, offsetSize);
                var length = ReadSized(body, ref position, lengthSize);
                item.Extents.Add((checked((long)(baseOffset + offset)), checked((long)length)));
            }
        }
    }

    private void ReadIinf(ReadOnlySpan<byte> file, Box iinf)
    {
        var body = iinf.Body(file);
        var start = iinf.BodyStart + (body[0] == 0 ? 6 : 8);
        foreach (var infe in Boxes(file, start, iinf.End))
        {
            if (infe.Type != "infe")
            {
                continue;
            }

            var entry = infe.Body(file);
            var version = entry[0];
            if (version < 2)
            {
                continue;
            }

            var position = 4;
            uint id;
            if (version == 2)
            {
                id = ReadU16(entry, position);
                position += 2;
            }
            else
            {
                id = ReadU32(entry, position);
                position += 4;
            }

            position += 2; // item_protection_index
            ItemOrNew(id).Type = Encoding.ASCII.GetString(Slice(entry, position, 4));
        }
    }

    private void ReadIref(ReadOnlySpan<byte> file, Box iref)
    {
        var wide = iref.Body(file)[0] != 0;
        foreach (var reference in Boxes(file, iref.BodyStart + 4, iref.End))
        {
            var body = reference.Body(file);
            var position = 0;
            var from = wide ? ReadU32(body, position) : ReadU16(body, position);
            position += wide ? 4 : 2;
            var count = ReadU16(body, position);
            position += 2;
            for (var i = 0; i < count; i++)
            {
                var to = wide ? ReadU32(body, position) : ReadU16(body, position);
                position += wide ? 4 : 2;
                switch (reference.Type)
                {
                    case "dimg":
                        ItemOrNew(from).DerivedFrom.Add(to);
                        break;
                    case "auxl":
                        ItemOrNew(from).AuxiliaryFor = to;
                        break;
                }
            }
        }
    }

    private static IEnumerable<(uint Item, List<int> Indexes)> ReadIpma(ReadOnlySpan<byte> body)
    {
        var version = body[0];
        var wideIndex = (body[3] & 1) != 0;
        var count = ReadU32(body, 4);
        var position = 8;
        var result = new List<(uint, List<int>)>();
        for (var i = 0u; i < count; i++)
        {
            uint id;
            if (version < 1)
            {
                id = ReadU16(body, position);
                position += 2;
            }
            else
            {
                id = ReadU32(body, position);
                position += 4;
            }

            var associations = Slice(body, position, 1)[0];
            position++;
            var indexes = new List<int>();
            for (var a = 0; a < associations; a++)
            {
                if (wideIndex)
                {
                    indexes.Add(ReadU16(body, position) & 0x7FFF);
                    position += 2;
                }
                else
                {
                    indexes.Add(Slice(body, position, 1)[0] & 0x7F);
                    position++;
                }
            }

            result.Add((id, indexes));
        }

        return result;
    }

    private static AvifProperty ReadProperty(string type, ReadOnlySpan<byte> body) => type switch
    {
        "ispe" => new AvifProperty.Ispe((int)Math.Min(ReadU32(body, 4), int.MaxValue), (int)Math.Min(ReadU32(body, 8), int.MaxValue)),
        "colr" => ReadColr(body),
        "irot" => new AvifProperty.Irot(Slice(body, 0, 1)[0] & 3),
        "imir" => new AvifProperty.Imir(Slice(body, 0, 1)[0] & 1),
        "clap" => new AvifProperty.Clap(
            ReadU32(body, 0), ReadU32(body, 4), ReadU32(body, 8), ReadU32(body, 12),
            (int)ReadU32(body, 16), ReadU32(body, 20), (int)ReadU32(body, 24), ReadU32(body, 28)),
        "auxC" => new AvifProperty.AuxC(Encoding.ASCII.GetString(body[4..]).TrimEnd('\0').Split('\0')[0]),
        _ => new AvifProperty.Other(type),
    };

    private static AvifProperty ReadColr(ReadOnlySpan<byte> body)
    {
        var kind = Encoding.ASCII.GetString(Slice(body, 0, 4));
        return kind == "nclx"
            ? new AvifProperty.Nclx(ReadU16(body, 4), ReadU16(body, 6), ReadU16(body, 8), (Slice(body, 10, 1)[0] & 0x80) != 0)
            : new AvifProperty.Other("colr-" + kind);
    }

    /// <summary>The first sample of the first track whose sample entry is av01 and that is no auxiliary (alpha) track.</summary>
    private static AvifItem? ReadFirstSample(ReadOnlySpan<byte> file, int start, int end)
    {
        foreach (var trak in Boxes(file, start, end))
        {
            if (trak.Type != "trak" || Find(file, trak, "tref") is { } tref && Find(file, tref, "auxl") is not null)
            {
                continue;
            }

            var stbl = Find(file, trak, "mdia") is { } mdia && Find(file, mdia, "minf") is { } minf ? Find(file, minf, "stbl") : null;
            if (stbl is not { } table || Find(file, table, "stsd") is not { } stsd || Find(file, table, "stsz") is not { } stsz)
            {
                continue;
            }

            // stsd: full box, entry count, then the sample entries; a VisualSampleEntry has 78 bytes before its child boxes.
            var entries = Boxes(file, stsd.BodyStart + 8, stsd.End).ToList();
            if (entries.Count == 0 || entries[0].Type != "av01")
            {
                continue;
            }

            var entry = entries[0];
            var sample = new AvifItem(0) { Type = "av01" };
            var visual = entry.Body(file);
            sample.Properties.Add(new AvifProperty.Ispe(ReadU16(visual, 24), ReadU16(visual, 26)));
            foreach (var child in Boxes(file, entry.BodyStart + 78, entry.End))
            {
                if (child.Type == "colr")
                {
                    sample.Properties.Add(ReadColr(child.Body(file)));
                }
            }

            var sizes = stsz.Body(file);
            var size = ReadU32(sizes, 4);
            if (size == 0)
            {
                size = ReadU32(sizes, 12);
            }

            long offset;
            if (Find(file, table, "stco") is { } stco)
            {
                offset = ReadU32(stco.Body(file), 8);
            }
            else if (Find(file, table, "co64") is { } co64)
            {
                offset = (long)BinaryPrimitives.ReadUInt64BigEndian(Slice(co64.Body(file), 8, 8));
            }
            else
            {
                continue;
            }

            sample.Extents.Add((offset, size));
            return sample;
        }

        return null;
    }

    private static Box? Find(ReadOnlySpan<byte> file, Box parent, string type)
    {
        foreach (var child in Boxes(file, parent.BodyStart, parent.End))
        {
            if (child.Type == type)
            {
                return child;
            }
        }

        return null;
    }

    private static List<Box> Boxes(ReadOnlySpan<byte> file, int start, int end)
    {
        var boxes = new List<Box>();
        var position = start;
        while (position + 8 <= end)
        {
            long size = ReadU32(file, position);
            var type = Encoding.ASCII.GetString(file.Slice(position + 4, 4));
            var header = 8;
            if (size == 1)
            {
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(Slice(file, position + 8, 8));
                header = 16;
            }
            else if (size == 0)
            {
                size = end - position;
            }

            if (size < header || position + size > end)
            {
                throw new InvalidDataException($"The box {type} runs past its parent.");
            }

            boxes.Add(new Box(type, position + header, (int)(position + size)));
            position += (int)size;
        }

        return boxes;
    }

    private static ulong ReadSized(ReadOnlySpan<byte> data, ref int position, int size)
    {
        ulong value = size switch
        {
            0 => 0,
            4 => ReadU32(data, position),
            8 => BinaryPrimitives.ReadUInt64BigEndian(Slice(data, position, 8)),
            _ => throw new InvalidDataException("Unsupported field size in iloc."),
        };
        position += size;
        return value;
    }

    private static ushort ReadU16(ReadOnlySpan<byte> data, int position) => BinaryPrimitives.ReadUInt16BigEndian(Slice(data, position, 2));

    private static uint ReadU32(ReadOnlySpan<byte> data, int position) => BinaryPrimitives.ReadUInt32BigEndian(Slice(data, position, 4));

    private static ReadOnlySpan<byte> Slice(ReadOnlySpan<byte> data, int position, int length) =>
        position >= 0 && length >= 0 && position <= data.Length - length ? data.Slice(position, length) : throw new InvalidDataException("A box is too short.");

    private readonly record struct Box(string Type, int BodyStart, int End)
    {
        public ReadOnlySpan<byte> Body(ReadOnlySpan<byte> file) => file[BodyStart..End];
    }
}

/// <summary>An item of the meta box (or the first sample of a sequence): its type, data, properties and references.</summary>
internal sealed class AvifItem(uint id)
{
    public uint Id { get; } = id;

    public string Type { get; set; } = "";

    public int ConstructionMethod { get; set; }

    public List<(long Offset, long Length)> Extents { get; } = [];

    /// <summary>In the order of the item's associations in ipma.</summary>
    public List<AvifProperty> Properties { get; } = [];

    /// <summary>The tiles of a grid item (dimg references), in row-major order.</summary>
    public List<uint> DerivedFrom { get; } = [];

    public uint? AuxiliaryFor { get; set; }

    public string? AuxiliaryType => Properties.OfType<AvifProperty.AuxC>().FirstOrDefault()?.Urn;

    public T? Property<T>() where T : AvifProperty => Properties.OfType<T>().FirstOrDefault();
}

internal abstract record AvifProperty
{
    public sealed record Ispe(int Width, int Height) : AvifProperty;

    /// <summary>colr of type nclx: colour primaries, transfer characteristics, matrix coefficients, full range.</summary>
    public sealed record Nclx(int Primaries, int Transfer, int Matrix, bool FullRange) : AvifProperty;

    /// <summary>Rotation by 90 × <see cref="Angle"/> degrees anticlockwise.</summary>
    public sealed record Irot(int Angle) : AvifProperty;

    /// <summary>Axis 0: top and bottom exchanged; 1: left and right exchanged.</summary>
    public sealed record Imir(int Axis) : AvifProperty;

    public sealed record Clap(uint WidthN, uint WidthD, uint HeightN, uint HeightD, int HorizOffN, uint HorizOffD, int VertOffN, uint VertOffD) : AvifProperty;

    public sealed record AuxC(string Urn) : AvifProperty;

    public sealed record Other(string Type) : AvifProperty;
}
