namespace Playzor.Core;

/// <summary>
/// How bad a <see cref="CompilationDiagnostic"/> is. Names and numbers are those of roslyn's <c>DiagnosticSeverity</c>,
/// in a type of this package: who only shows diagnostics, as a browser whose server compiled, needs no roslyn for it.
/// </summary>
public enum CompilationDiagnosticLevel
{
    /// <summary>Not shown to the user.</summary>
    Hidden = 0,

    /// <summary>A note.</summary>
    Info = 1,

    /// <summary>Suspicious, but there is an assembly.</summary>
    Warning = 2,

    /// <summary>Wrong; there is no assembly.</summary>
    Error = 3,
}
