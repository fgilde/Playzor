using Microsoft.CodeAnalysis;

namespace Playzor.Compiler;

/// <summary>Where the references of a compilation come from.</summary>
public interface IReferenceSource
{
    /// <summary>
    /// The references to compile against. The same list instance on every call once loaded:
    /// roslyn caches its work per reference object.
    /// </summary>
    ValueTask<IReadOnlyList<MetadataReference>> GetReferencesAsync(CancellationToken ct = default);
}
