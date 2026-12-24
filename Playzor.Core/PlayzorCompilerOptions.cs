using System.Collections.Generic;
using System.Reflection;

namespace Playzor.Core;

/// <summary>What a host can change about compiling in the browser.</summary>
public class PlayzorCompilerOptions
{
    /// <summary>
    /// Address the app is served from; "_framework/{name}.dll" is fetched below it.
    /// Null: AddPlayzor of Playzor.Blazor.Editor sets the base uri of the app; without it the HttpClient's BaseAddress counts.
    /// </summary>
    public string FrameworkBaseAddress { get; set; }

    /// <summary>Assemblies of the host a snippet may compile against, with everything they reference, transitively.</summary>
    public IList<Assembly> AdditionalReferenceRoots { get; } = new List<Assembly>();

    /// <summary>False: no package search and no package download, and the editor hides its packages ui.</summary>
    public bool NuGetEnabled { get; set; } = true;
}
