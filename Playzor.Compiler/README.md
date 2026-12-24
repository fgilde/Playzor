[![Playzor](https://raw.githubusercontent.com/fgilde/MudBlazor.Extensions/refs/heads/main/docs/playzor_logo.png)](https://playzor.net)

# Playzor.Compiler

Compiles Blazor components from source text in any .NET 10 process: files in, an assembly and diagnostics on the lines
of those files out. It is the compiler of the [Playzor](https://playzor.net) playground without the browser and without
any ui dependency; where the references come from is an interface.

```csharp
using Playzor.Compiler;
using Playzor.Core;

var compiler = new RazorCompiler(new DirectoryReferenceSource("/app/runner-refs"));
var result = await compiler.CompileAsync(new CompileRequest(files) { AssemblyName = "MyApp", RootNamespace = "MyApp" }, timeout.Token);
if (result.Succeeded) Store(result.Assembly);
else foreach (var d in result.Diagnostics) Console.WriteLine($"{d.File}:{d.Line} {d.Code} {d.Description}");
```

`files` is a list of `CodeFile` (`new CodeFile { Path = "__Main.razor", Content = "<h1>Hi</h1>" }`).

`CompileRequest.Usings` defaults to what the playground preview has, `MudBlazor`, `MudBlazor.Extensions` and
`Newtonsoft.Json` among it. Either the folder of the references holds those assemblies too, or set `Usings` to the
namespaces it does hold; otherwise every component fails.

## Public types

| Type | Purpose |
|---|---|
| `RazorCompiler` | `CompileAsync(request, ct)`. Thread-safe, keeps nothing between calls |
| `CompileRequest` | `Files`, `AssemblyName`, `RootNamespace`, `Usings`, `AddUiProviders` (the dialog and snackbar provider in front of `__Main.razor`, for a preview) |
| `CompileResult` | `Assembly` (null when there are errors), `Diagnostics`, `Succeeded` |
| `IReferenceSource` | Where the references come from. Return the same list on every call once it is loaded |
| `DirectoryReferenceSource` | Every .NET assembly in a folder, without sub folders, loaded once |
| `CompilerDefaults` | Assembly name, root namespace, default usings, `__Main.razor` and `_Imports.razor` |
| `CodeFile`, `CodeFileType` | A file in memory; its extension says what it is |
| `CompilationDiagnostic`, `CompilationDiagnosticKind` | One error or warning with `File` and the 1-based `Line`; razor or C# |
| `CompilationDiagnosticLevel` | `Level` of a diagnostic. `Severity` is the same value as roslyn's type, and reading it needs roslyn |
| `CompilationDiagnosticJsonConverter` | System.Text.Json form of a diagnostic, applied by an attribute |

`CodeFile`, `CodeFileType`, `CompilationDiagnostic`, `CompilationDiagnosticKind`, `CompilationDiagnosticLevel` and
`CompilationDiagnosticJsonConverter` are in the namespace `Playzor.Core`, where the first four were before this package
existed; the rest is in `Playzor.Compiler`.

In json the enums of a diagnostic are written as the serializer options of the caller want them (numbers unless there is,
say, a `JsonStringEnumConverter`). A source generated context that does not declare the enums writes numbers. A number
and a name are both read.

## Good to know

* Files that are not `.razor` or `.cs` are ignored.
* `_Imports.razor` works per folder and adds to `Usings`.
* No analyzers and no source generators run, so `[GeneratedRegex]`, `[JsonSerializable]` contexts and `[LoggerMessage]`
  do not compile.
* The references must be untrimmed assemblies. Against trimmed ones ordinary async code fails with `CS0656`.
* Messages follow `CultureInfo.CurrentUICulture`.
* The work is CPU-bound, so a server calls it from `Task.Run` and passes its time limit as the token.
* Keep one compiler and one reference source for the life of the process.
* A folder becomes part of the namespace. One that is named like a root namespace (`System`, `Microsoft`, `MudBlazor`)
  hides that namespace and the compile fails with `CS0234`.
* **Compile foreign code in a process of its own.** Deeply nested source (thousands of parentheses, `!`, nested lambda
  blocks, components or `@if`) can overflow the stack inside razor or roslyn, which ends the process; no `catch` and no
  cancellation token helps. Where razor or roslyn notice it in time you get the error `PLZ0001` instead, which names no
  file.
* `CompileAsync` throws an `ArgumentException` for a request no compile can work with: two files with one path, a double
  quote, a control character or a line break in a path, a C# keyword in the root namespace.
