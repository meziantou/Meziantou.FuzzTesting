namespace Meziantou.FuzzTesting.Instrumentation;

/// <summary>Deterministic ids for blocks and comparison sites, so instrumenting the same assembly twice gives the same ids.</summary>
internal static class InstrumentationIds
{
    public const uint BlockSalt = 0x9E3779B9;
    public const uint ComparisonSalt = 0x85EBCA6B;
    public const uint StateSalt = 0xC2B2AE35;

    public static int Create(Guid mvid, int metadataToken, int ilOffset, uint salt)
    {
        Span<byte> bytes = stackalloc byte[16];
        mvid.TryWriteBytes(bytes);

        // FNV-1a over the inputs, then a murmur3 finalizer to spread the bits
        var hash = 2166136261u ^ salt;
        foreach (var b in bytes)
            hash = (hash ^ b) * 16777619u;

        hash = (hash ^ (uint)metadataToken) * 16777619u;
        hash = (hash ^ (uint)ilOffset) * 16777619u;

        hash ^= hash >> 16;
        hash *= 0x85EBCA6B;
        hash ^= hash >> 13;
        hash *= 0xC2B2AE35;
        hash ^= hash >> 16;
        return (int)hash;
    }
}
