using System.Reflection.PortableExecutable;
using Microsoft.CodeAnalysis;

namespace Playzor.Compiler;

/// <summary>Every *.dll in the folder itself (no sub folders) that carries .NET metadata, loaded once.</summary>
public sealed class DirectoryReferenceSource : IReferenceSource
{
    private readonly string _directory;
    private readonly object _gate = new();
    private IReadOnlyList<MetadataReference>? _references;

    /// <summary>Reads the assemblies of <paramref name="directory"/> on the first call of <see cref="GetReferencesAsync"/>.</summary>
    /// <param name="directory">The folder, absolute or relative to the current directory.</param>
    public DirectoryReferenceSource(string directory) => _directory = Path.GetFullPath(directory);

    /// <inheritdoc />
    /// <exception cref="DirectoryNotFoundException">The folder does not exist; the next call looks again.</exception>
    public ValueTask<IReadOnlyList<MetadataReference>> GetReferencesAsync(CancellationToken ct = default)
    {
        // a throwing load leaves the field null, so it is tried again
        lock (_gate)
            return new(_references ??= Load(ct));
    }

    private IReadOnlyList<MetadataReference> Load(CancellationToken ct)
    {
        var references = new List<MetadataReference>();
        foreach (var path in Directory.EnumerateFiles(_directory, "*.dll"))
        {
            ct.ThrowIfCancellationRequested();
            if (IsManaged(path))
                references.Add(CreateReference(path));
        }

        return references.AsReadOnly();
    }

    /// <summary>
    /// <see cref="MetadataReference.CreateFromFile(string, MetadataReferenceProperties, DocumentationProvider)"/>, but messages
    /// about the assembly show its file name only: the folder is nothing for the people whose code is compiled.
    /// </summary>
    private static MetadataReference CreateReference(string path)
    {
        // read as a whole, so the file is closed again. Nobody disposes the metadata: it lives as long as the reference
        var module = ModuleMetadata.CreateFromStream(File.OpenRead(path), PEStreamOptions.PrefetchEntireImage);
        return AssemblyMetadata.Create(module).GetReference(display: Path.GetFileName(path));
    }

    private static bool IsManaged(string path)
    {
        using var reader = new PEReader(File.OpenRead(path));
        try
        {
            return reader.HasMetadata;
        }
        catch (BadImageFormatException)
        {
            return false;
        }
    }
}
