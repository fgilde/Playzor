using Playzor.Core;

namespace Playzor.Compiler;

/// <summary>What to compile.</summary>
/// <param name="Files">
/// Razor components (<c>.razor</c>), <c>_Imports.razor</c> files and classes (<c>.cs</c>); files of any other type are ignored.
/// </param>
public sealed record CompileRequest(IReadOnlyList<CodeFile> Files)
{
    /// <summary>Name of the assembly.</summary>
    public string AssemblyName { get; init; } = CompilerDefaults.AssemblyName;

    /// <summary>Namespace of the components in the root folder; a sub folder appends its name.</summary>
    public string RootNamespace { get; init; } = CompilerDefaults.RootNamespace;

    /// <summary>Namespaces every component sees. An <c>_Imports.razor</c> among the files adds to them.</summary>
    public IReadOnlyList<string> Usings { get; init; } = CompilerDefaults.Usings;

    /// <summary>
    /// Puts MudDialogProvider and MudSnackbarProvider in front of <c>__Main.razor</c>.
    /// For the playground preview; a server leaves it off.
    /// </summary>
    public bool AddUiProviders { get; init; }
}
