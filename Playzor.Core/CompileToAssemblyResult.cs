namespace Playzor.Core
{
    using System.Collections.Generic;
    using System.Linq;
    using Microsoft.CodeAnalysis;

    public class CompileToAssemblyResult
    {
        // not a field of roslyn's type: a runtime may load the assembly of a field's type together with the type that
        // has the field. The editor makes one of these also when the host compiled and roslyn is not in the browser
        private object _compilation;

        public Compilation Compilation
        {
            get => (Compilation)_compilation;
            set => _compilation = value;
        }

        public IEnumerable<CompilationDiagnostic> Diagnostics { get; set; } = Enumerable.Empty<CompilationDiagnostic>();

        public byte[] AssemblyBytes { get; set; }
    }
}
