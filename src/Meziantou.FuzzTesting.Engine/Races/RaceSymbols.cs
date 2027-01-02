using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace Meziantou.FuzzTesting.Engine.Races;

/// <summary>Finds the lines of the source code in the symbols of the assemblies.</summary>
internal sealed class RaceSymbols : IDisposable
{
    private readonly Dictionary<string, MetadataReaderProvider?> _modules = new(StringComparer.Ordinal);

    public void Dispose()
    {
        foreach (var module in _modules.Values)
        {
            module?.Dispose();
        }
    }

    /// <summary>Returns the line of an instruction, or nothing when the assembly has no symbols.</summary>
    public (string? File, int Line) Find(string module, int token, int offset)
    {
        if (!_modules.TryGetValue(module, out var provider))
        {
            provider = Open(module);
            _modules.Add(module, provider);
        }

        if (provider is null)
            return default;

        try
        {
            var reader = provider.GetMetadataReader();
            var method = (MethodDefinitionHandle)MetadataTokens.EntityHandle(token);
            SequencePoint? found = null;
            foreach (var point in reader.GetMethodDebugInformation(method).GetSequencePoints())
            {
                if (point.Offset > offset)
                    break;

                if (!point.IsHidden)
                {
                    found = point;
                }
            }

            return found is { } value ? (reader.GetString(reader.GetDocument(value.Document).Name), value.StartLine) : default;
        }
        catch (Exception ex) when (ex is BadImageFormatException or InvalidCastException or ArgumentException)
        {
            return default;
        }
    }

    private static MetadataReaderProvider? Open(string module)
    {
        try
        {
            using var stream = File.OpenRead(module);
            using var assembly = new PEReader(stream);
            return assembly.TryOpenAssociatedPortablePdb(module, path => File.Exists(path) ? new MemoryStream(File.ReadAllBytes(path)) : null, out var provider, out _) ? provider : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
