#nullable disable
namespace Playzor.Core
{
    /// <summary>What a <see cref="CodeFile"/> is to the compiler.</summary>
    public enum CodeFileType
    {
        /// <summary>A component or an <c>_Imports.razor</c>.</summary>
        Razor = 0,

        /// <summary>C# source.</summary>
        CSharp = 1,
        /// <summary>Any other file; it is not compiled.</summary>
        Hidden = 2,

        /// <summary>A text file the compiler ignores: json, css, js, md, txt, yml, yaml, html, svg, xml, Dockerfile.</summary>
        Text = 3,
    }
}
