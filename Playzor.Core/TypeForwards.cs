using System.Runtime.CompilerServices;
using Playzor.Core;

// these types moved to Playzor.Compiler; assemblies built against Playzor.Core still find them
[assembly: TypeForwardedTo(typeof(CodeFile))]
[assembly: TypeForwardedTo(typeof(CodeFileType))]
[assembly: TypeForwardedTo(typeof(CompilationDiagnostic))]
[assembly: TypeForwardedTo(typeof(CompilationDiagnosticKind))]
