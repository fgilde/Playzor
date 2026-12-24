#nullable disable
using System;

namespace Playzor.Core
{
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
    }
}
