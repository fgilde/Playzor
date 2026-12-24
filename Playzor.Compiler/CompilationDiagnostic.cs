#nullable disable
using System;

namespace Playzor.Core
{
    using Playzor.Compiler;
    using System.IO;
    using Microsoft.AspNetCore.Razor.Language;
    using Microsoft.CodeAnalysis;

    /// <summary>An error or a warning of a compilation. Two with the same values are equal.</summary>
    public class CompilationDiagnostic: IEquatable<CompilationDiagnostic>
    {
        /// <summary>True when all values are the same.</summary>
        public bool Equals(CompilationDiagnostic other)
        {
            return Code == other.Code && Severity == other.Severity && Description == other.Description && Line == other.Line && File == other.File && Kind == other.Kind;
        }

        /// <inheritdoc />
        public override bool Equals(object obj)
        {
            if (ReferenceEquals(null, obj)) return false;
            if (ReferenceEquals(this, obj)) return true;
            if (obj.GetType() != this.GetType()) return false;
            return Equals((CompilationDiagnostic)obj);
        }

        /// <inheritdoc />
        public override int GetHashCode() => HashCode.Combine(Code, (int)Severity, Description, Line, File, (int)Kind);

        /// <summary>Id of the diagnostic, such as <c>CS0029</c> or <c>RZ10012</c>.</summary>
        public string Code { get; set; }

        /// <summary>How bad it is; an error means there is no assembly.</summary>
        public DiagnosticSeverity Severity { get; set; }

        /// <summary>The message, in the current UI language as far as the compiler has it.</summary>
        public string Description { get; set; }

        /// <summary>The 1-based line in <see cref="File"/>; null when the diagnostic has no position there.</summary>
        public int? Line { get; set; }

        /// <summary>The file it is about; null when it is about none.</summary>
        public string File { get; set; }

        /// <summary>The compiler that reported it.</summary>
        public CompilationDiagnosticKind Kind { get; set; }

        /// <summary>Lines the compiler sees before the user's first line of __Main.razor.</summary>
        internal const int MainComponentInjectedLineCount = 3;

        internal static CompilationDiagnostic FromCSharpDiagnostic(Diagnostic diagnostic)
        {
            if (diagnostic == null)
            {
                return null;
            }

            var mappedLineSpan = diagnostic.Location.GetMappedLineSpan();
            var file = Path.GetFileName(mappedLineSpan.Path);
            var line = mappedLineSpan.StartLinePosition.Line + 1; // roslyn is 0-based

            if (file == CompilerDefaults.MainComponentFilePath)
            {
                // the main component is compiled with injected lines in front of the user code:
                // the two MudBlazor provider tags and the @page directive (the leading newline of
                // the provider block is eaten by TrimStart in CreateRazorProjectItem)
                line -= MainComponentInjectedLineCount;
            }

            return new CompilationDiagnostic
            {
                Kind = CompilationDiagnosticKind.CSharp,
                Code = diagnostic.Descriptor.Id,
                Severity = diagnostic.Severity,
                Description = diagnostic.GetMessage(),
                File = file,
                Line = line,
            };
        }

        internal static CompilationDiagnostic FromRazorDiagnostic(RazorDiagnostic diagnostic)
        {
            if (diagnostic == null)
            {
                return null;
            }

            return new CompilationDiagnostic
            {
                Kind = CompilationDiagnosticKind.Razor,
                Code = diagnostic.Id,
                Severity = (DiagnosticSeverity)diagnostic.Severity,
                Description = diagnostic.GetMessage(),
                File = Path.GetFileName(diagnostic.Span.FilePath),

                // Line = diagnostic.Span.LineIndex, // TODO: Find a way to calculate this
            };
        }
    }
}
