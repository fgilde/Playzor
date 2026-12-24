using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Playzor.Compiler;

namespace Playzor.Tests.Support;

/// <summary>The assemblies of the test run as references, except the ones named in <paramref name="without"/>.</summary>
internal sealed class TestReferences(params string[] without) : IReferenceSource
{
    private readonly Lazy<IReadOnlyList<MetadataReference>> _references = new(() => TestAssemblies.ByName
        .Where(a => !without.Contains(a.Key, StringComparer.OrdinalIgnoreCase))
        .Select(a => (MetadataReference)MetadataReference.CreateFromFile(a.Value))
        .ToArray());

    public ValueTask<IReadOnlyList<MetadataReference>> GetReferencesAsync(CancellationToken ct = default) => new(_references.Value);
}
