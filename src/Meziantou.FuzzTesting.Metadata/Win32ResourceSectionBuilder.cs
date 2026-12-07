using System.Buffers.Binary;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Meziantou.FuzzTesting.Metadata;

/// <summary>Copies the native resources (<c>.rsrc</c>) of an image, relocating the RVAs of the resource data entries.</summary>
internal sealed class Win32ResourceSectionBuilder : ResourceSectionBuilder
{
    private readonly byte[] _data;
    private readonly int _originalRva;
    private readonly List<int> _dataEntryOffsets;

    private Win32ResourceSectionBuilder(byte[] data, int originalRva, List<int> dataEntryOffsets)
    {
        _data = data;
        _originalRva = originalRva;
        _dataEntryOffsets = dataEntryOffsets;
    }

    /// <summary>Reads the resource directory. Returns <see langword="null"/> when the image has none.</summary>
    /// <exception cref="BadImageFormatException">The resource tree is malformed or its data is outside the section.</exception>
    public static Win32ResourceSectionBuilder? TryCreate(PEReader peReader)
    {
        var directory = peReader.PEHeaders.PEHeader!.ResourceTableDirectory;
        if (directory.RelativeVirtualAddress == 0 || directory.Size == 0)
            return null;

        // The block goes from the directory to the end of the section: the data entries usually follow the tree
        var block = peReader.GetSectionData(directory.RelativeVirtualAddress);
        if (block.Length < directory.Size)
            throw new BadImageFormatException("The resource directory is larger than its section");

        var data = block.GetContent().ToArray();
        var entries = new List<int>();
        var visited = new HashSet<int>();
        Walk(0, depth: 0);

        // Trim to what the tree uses, so padding of the original section isn't copied
        var end = directory.Size;
        foreach (var entry in entries)
        {
            var rva = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(entry));
            var size = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(entry + 4));
            var start = rva - directory.RelativeVirtualAddress;
            if (start < 0 || size < 0 || (long)start + size > data.Length)
                throw new BadImageFormatException($"Resource data at RVA 0x{rva:X8} is outside the resource section");

            end = Math.Max(end, start + size);
        }

        return new Win32ResourceSectionBuilder(data.AsSpan(0, end).ToArray(), directory.RelativeVirtualAddress, entries);

        void Walk(int offset, int depth)
        {
            if (depth > 8 || !visited.Add(offset) || offset < 0 || offset + 16 > data.Length)
                throw new BadImageFormatException("Malformed resource directory");

            var named = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset + 12));
            var ids = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset + 14));
            for (var i = 0; i < named + ids; i++)
            {
                var entry = offset + 16 + (i * 8);
                if (entry + 8 > data.Length)
                    throw new BadImageFormatException("Malformed resource directory");

                var target = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(entry + 4));
                if ((target & 0x8000_0000) != 0)
                {
                    Walk((int)(target & 0x7FFF_FFFF), depth + 1);
                }
                else
                {
                    if (target + 16 > data.Length)
                        throw new BadImageFormatException("Malformed resource data entry");

                    entries.Add((int)target);
                }
            }
        }
    }

    protected override void Serialize(BlobBuilder builder, SectionLocation location)
    {
        var copy = (byte[])_data.Clone();
        foreach (var entry in _dataEntryOffsets)
        {
            var rva = BinaryPrimitives.ReadInt32LittleEndian(copy.AsSpan(entry));
            BinaryPrimitives.WriteInt32LittleEndian(copy.AsSpan(entry), rva - _originalRva + location.RelativeVirtualAddress);
        }

        builder.WriteBytes(copy);
    }
}
