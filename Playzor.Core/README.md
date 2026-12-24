[![Playzor](https://raw.githubusercontent.com/fgilde/MudBlazor.Extensions/refs/heads/main/docs/playzor_logo.png)](https://playzor.net)

# Playzor.Core

Compiles Blazor components in the browser. This is the engine under
[Playzor.Blazor.Editor](https://www.nuget.org/packages/Playzor.Blazor.Editor) — use it directly
when you want the compiler without the editor ui. For a server, or any .NET process that is not a browser, there is
[Playzor.Compiler](https://www.nuget.org/packages/Playzor.Compiler).

```csharp
var result = await compilationService.CompileToAssemblyAsync(codeFiles, packages, updateStatus);
if (result.Diagnostics.All(d => d.Severity != DiagnosticSeverity.Error))
    LoadIntoPreview(result.AssemblyBytes);
```

## What is in it

| Type | Purpose |
|---|---|
| `CompilationService` | Compiles in the browser: Playzor.Compiler on the assemblies of the running app and the packages of the snippet |
| `PlayzorCompilerOptions` | `FrameworkBaseAddress`, `AdditionalReferenceRoots` (assemblies of your app the code may use), `NuGetEnabled` |
| `FrameworkReferenceSource` | The references of the running WebAssembly app, fetched over http. An `IReferenceSource` |
| `CodeFile`, `CodeFileType`, `CompilationDiagnostic`, `CompilationDiagnosticKind` | Files and diagnostics. They moved to [Playzor.Compiler](https://www.nuget.org/packages/Playzor.Compiler), with the same namespace and type forwards |
| `NugetReferenceService` | Resolves packages including their dependencies and picks the right target framework |
| `InlineCode` | Encodes a snippet into an url (deflate + base64url) — the format shared links use |
| `Brand` | Title, description, colors and default snippet per domain |

The browser compiler loads the plain dlls of the app, so the host project needs `WasmEnableWebcil=false` and
`WasmFingerprintAssets=false`.

## The server seam

`IPlayzorApi` is everything the browser cannot do on its own. In practice that is one thing:
downloading a `.nupkg`, because nuget.org answers without CORS headers.

```csharp
// own server, see the Playzor.Server package and its MapPlayzorApi()
new PlayzorApi(httpClient)

// no own server: borrow the public playground
new PlayzorApi(httpClient, PlayzorApiOptions.PlayzorNet)

// or your own index entirely
class MyApi : IPlayzorApi { … }
```

`IPlayzorSnippetStore` is the optional counterpart for saving, loading and listing snippets.
`PlayzorHttpSnippetStore` talks to the endpoints of the Playzor.Server package.

## Note on dependencies

`CompilationService` hands MudBlazor and MudBlazor.Extensions to the user code as ambient references and
usings, so a snippet can render mud components without declaring anything. That is why this
package depends on them.
