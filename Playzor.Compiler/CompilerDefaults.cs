namespace Playzor.Compiler;

/// <summary>Names and file contents the compiler and its callers agree on.</summary>
public static class CompilerDefaults
{
    /// <summary>Name of the compiled assembly.</summary>
    public const string AssemblyName = "Try.UserComponents";

    /// <summary>Root namespace of the compiled components.</summary>
    public const string RootNamespace = "Try.UserComponents";

    /// <summary>File holding the usings shared by all razor files.</summary>
    public const string ImportsFileName = "_Imports.razor";

    /// <summary>Path of the component that is rendered.</summary>
    public const string MainComponentFilePath = "__Main.razor";

    internal const string DefaultImports =
        "@using System.ComponentModel.DataAnnotations\n" +
        "@using System.Linq\n" +
        "@using System.Net.Http\n" +
        "@using System.Net.Http.Json\n" +
        "@using Microsoft.AspNetCore.Components.Forms\n" +
        "@using Microsoft.AspNetCore.Components.Routing\n" +
        "@using Microsoft.AspNetCore.Components.Web\n" +
        "@using Microsoft.JSInterop\n" +
        "@using MudBlazor\n" +
        "@using Newtonsoft.Json\n" +
        "@using MudBlazor.Extensions\n" +
        "@using MudBlazor.Extensions.Components\n" +
        "@using MudBlazor.Extensions.Components.ObjectEdit";

    /// <summary>The namespaces of the default <c>_Imports.razor</c>, in its order.</summary>
    public static IReadOnlyList<string> Usings { get; } =
        Array.AsReadOnly(DefaultImports.Split('\n').Select(line => line["@using ".Length..]).ToArray());

    internal const string DefaultRazorFileContentFormat = "<h1>{0}</h1>";

    // used by Playzor.Core across packages: the signature stays (the constants are compiled into it)
    internal static readonly string DefaultCSharpFileContentFormat =
        @$"namespace {RootNamespace}
{{{{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using System.Threading.Tasks;

    public class {{0}}
    {{{{
    }}}}
}}}}
";
}
