using System.Buffers.Binary;
using System.Text;

namespace ManagedWebEngine.Contracts.Tests.Media;

/// <summary>
/// Splits a fragmented MP4 a backend's muxer wrote at test time (#1205) into the segments of the segment mode: the
/// initialization segment (every box before the first moof) and two media segments, the first and the second half of its
/// moof+mdat fragments.
/// </summary>
internal static class FragmentedMp4
{
    public static (byte[] Init, byte[] First, byte[] Second) Split(byte[] file)
    {
        var boxes = new List<(string Type, int Start, int Size)>();
        for (var offset = 0; offset + 8 <= file.Length;)
        {
            var size = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(offset));
            Assert.True(size >= 8 && offset + size <= file.Length, $"A box at {offset} has the size {size}.");
            boxes.Add((Encoding.ASCII.GetString(file, offset + 4, 4), offset, size));
            offset += size;
        }

        var firstMoof = boxes.FindIndex(b => b.Type == "moof");
        Assert.True(firstMoof > 0, $"No moof box in the file: {string.Join(", ", boxes.Select(b => b.Type))}.");
        var fragments = new List<byte[]>();
        for (var i = firstMoof; i < boxes.Count; i++)
        {
            if (boxes[i].Type == "moof" && i + 1 < boxes.Count && boxes[i + 1].Type == "mdat")
            {
                fragments.Add(file.AsSpan(boxes[i].Start, boxes[i].Size + boxes[i + 1].Size).ToArray());
            }
        }

        Assert.True(fragments.Count >= 2, $"The file has {fragments.Count} fragment(s), at least 2 are needed.");
        var init = file.AsSpan(0, boxes[firstMoof].Start).ToArray();
        var half = (fragments.Count + 1) / 2;
        return (init, [.. fragments.Take(half).SelectMany(f => f)], [.. fragments.Skip(half).SelectMany(f => f)]);
    }
}
