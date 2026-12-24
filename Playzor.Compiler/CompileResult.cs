using Microsoft.CodeAnalysis;
using Playzor.Core;

namespace Playzor.Compiler;

/// <summary>What came out of a compilation.</summary>
/// <param name="Assembly">The assembly, null when there are errors.</param>
/// <param name="Diagnostics">Errors and warnings.</param>
public sealed record CompileResult(byte[]? Assembly, IReadOnlyList<CompilationDiagnostic> Diagnostics)
{
    /// <summary>No diagnostic is an error. <see cref="RazorCompiler"/> returns an assembly exactly when this is true.</summary>
    public bool Succeeded => Diagnostics.All(d => d.Severity != DiagnosticSeverity.Error);
}
