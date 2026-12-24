#nullable disable
namespace Playzor.Core
{
    /// <summary>Which compiler reported a <see cref="CompilationDiagnostic"/>.</summary>
    public enum CompilationDiagnosticKind
    {
        /// <summary>The C# compiler.</summary>
        CSharp = 0,

        /// <summary>The razor compiler.</summary>
        Razor = 1,
    }
}
