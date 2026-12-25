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

An endpoint for a host that compiles for the editor's
[`CompileHandler`](https://www.nuget.org/packages/Playzor.Blazor.Editor). `List<CodeFile>` in and `CompileResult` out
bind without extra JSON options.

```csharp
using Playzor.Compiler;
using Playzor.Core;

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();
var compiler = new RazorCompiler(new DirectoryReferenceSource("/app/preview/wwwroot/_framework"));
byte[]? latest = null;   // one for everybody, a real host keeps one per user

app.MapPost("/api/compile", async (List<CodeFile> files, CancellationToken ct) =>
{
    using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
    limit.CancelAfter(TimeSpan.FromSeconds(30));   // cancels the compile, not at once
    var request = new CompileRequest(files) { AddUiProviders = true };   // for a preview
    var result = await Task.Run(() => compiler.CompileAsync(request, limit.Token), limit.Token);
    if (result.Succeeded) latest = result.Assembly;
    return result;
});

// for the preview page; the server only hands the assembly out, never load it into the server's process
app.MapGet("/compiled/latest.dll", () => latest is null ? Results.NotFound() : Results.Bytes(latest, "application/octet-stream"));

app.Run();
```

The sample compiles in the web server's process. For code of people you do not trust, compile in a process of its own,
see [Good to know](#good-to-know). The token is no hard limit: it is looked at between razor files and inside roslyn, not
while razor works on one file. A real host also puts the endpoint behind its sign-in and keeps the result per user or per
app; the sample does neither, so whoever reaches the `POST` decides what every preview runs.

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
* The references must be untrimmed assemblies. Against trimmed ones ordinary async code fails with `CS0656`. For a
  preview, take the published `wwwroot/_framework` folder of the preview app, built with `PublishTrimmed=false` (keeps
  the assemblies whole), `WasmEnableWebcil=false` (Webcil wraps them in `.wasm` files, and only `*.dll` is read) and
  `WasmFingerprintAssets=false` (keeps the plain file names, by which the preview page finds
  `Try.UserComponents.dll`).
* Messages follow `CultureInfo.CurrentUICulture`.
* The work is CPU-bound, so a server calls it from `Task.Run` and passes its time limit as the token.
* Keep one compiler and one reference source for the life of the process.
* A folder becomes part of the namespace. One that is named like a root namespace (`System`, `Microsoft`, `MudBlazor`)
  hides that namespace and the compile fails with `CS0234`.
* **Compile foreign code in a process of its own.** Deeply nested source (thousands of parentheses, `!`, nested lambda
  blocks, components or `@if`) can overflow the stack inside razor or roslyn, which ends the process; no `catch` and no
  cancellation token helps. Where razor or roslyn notice it in time you get the error `PLZ0001` instead, which names no
  file, or `CS8078` from the C# parser. On Linux, C# that is nested deeply enough usually ends the process and `PLZ0001`
  is the exception: only a separate process that the host can start again protects the host.
* How deep is too deep depends on the stack of the threads that compile: by default 1.5 MB on Windows and Alpine, on other
  Linux what `ulimit -s` says, usually 8 MB. Measured in a fresh process on .NET 10; code the runtime has optimised gets
  up to twice as deep:

  | Stack | Nested `<div>` in a `.razor` file | Nested parentheses in a `.cs` file |
  |---|---|---|
  | 1.5 MB (Windows) | `PLZ0001` from about 1,250, no overflow seen at the depths tried, up to 30,000 | overflow from about 1,600, `CS8078` can come before it |
  | 8 MB (Ubuntu) | `PLZ0001` from about 9,200, no overflow seen at the depths tried, up to 30,000 | overflow from about 9,400 |
* The package sets no bound on the number of files, the size of the source, memory, time, the size of the output or the
  number of diagnostics. That is the caller's job: a worker process it can stop and start again, and limits before and
  after the call. Never send the text of an exception to a user, it can name a folder of the server.
* The same request against the same references gives the same bytes, so a result can be hashed, compared and cached.
  `[assembly: AssemblyVersion("1.0.*")]` is an error for that reason (`CS8357`).
* `CompileAsync` throws an `ArgumentException` for a request no compile can work with: two files with one path, a double
  quote, a control character or a line break in a path, a C# keyword in the root namespace.
