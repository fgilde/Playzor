[![Playzor](https://raw.githubusercontent.com/fgilde/MudBlazor.Extensions/refs/heads/main/docs/playzor_logo.png)](https://playzor.net)

# Playzor.Blazor.Editor

The [Playzor](https://playzor.net) playground as a Blazor component: monaco editors for any number
of files, roslyn compiling in the browser, dockable panels for file tree, preview, errors and
console, and a tool bar whose built in buttons can be picked and extended.

Looking for the small iframe embed of the hosted playground instead?
That is [Playzor.Blazor](https://www.nuget.org/packages/Playzor.Blazor).

```razor
@using Playzor.Blazor.Editor.Components

<PlayzorEditor Height="@("100%")" DefaultSnippet="@("<h3>Hi</h3>")" />
```

## Setup

```csharp
// Program.cs
builder.Services.AddScoped(_ => new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) });
builder.Services.AddPlayzor();   // pass a MudEx configuration to let it add MudBlazor too
```

```html
<!-- index.html -->
<link href="_content/Playzor.Blazor.Editor/css/playzor-editor.css" rel="stylesheet" />
<script src="_content/Playzor.Blazor.Editor/lib/monaco-editor/min/vs/loader.js"></script>
<script src="_content/Playzor.Blazor.Editor/js/playzor-editor.js"></script>

<!-- only needed for popped out panels, and it has to run BEFORE blazor starts -->
<script src="_content/MudBlazor.Extensions/js/mudExPopoutEvents.js"></script>
```

Panels can be dragged into their own browser window. Blazor delivers dom events through the document
of the page it started in, so a panel over there would be dead without that last script: it records
the listeners and replays them into the popout window.

`playzor-editor.js` has to be the one of the same version as the assemblies. A script an update left in the browser's
cache lacks what the new editor calls, which then fails, for example with "The value 'Playzor.Preview.navigate' is not a
function." So give the address something that changes with the version (`js/playzor-editor.js?v=1.2.2`), or use the cache
busting your host has.

Two more things are needed, and the editor tells you when one is missing (not about the preview page with a
[`CompileHandler`](#compiling-on-the-host)):

* **A package proxy.** nuget.org answers without CORS headers, so a `.nupkg` cannot be fetched from
  the browser. Add [Playzor.Server](https://www.nuget.org/packages/Playzor.Server) and
  `app.MapPlayzorApi()` (not needed [without NuGet](#without-nuget)), or point the editor at a public playground:
  `AddPlayzor(o => o.BaseAddress = PlayzorApiOptions.PlayzorNet)`. The editor does not wait for its
  package search: the files are there at once, and when the search fails or times out the editor says
  so and goes on with the packages as `__Packages.ref` names them. The packages panel shows when the search has ended; it stays empty while `__Packages.ref` cannot be read.
* **A preview page.** The compiled component runs in a second WebAssembly instance. Reference
  [Playzor.UserComponents](https://www.nuget.org/packages/Playzor.UserComponents), follow its
  readme, then point `CompiledPreviewUrl` at that route.

### Without `AddPlayzor`

A host that cannot call `AddPlayzor` at its start, because the editor comes with a lazily loaded assembly, may leave it
out. The editor and its components then make their services themselves, without NuGet. MudBlazor and
MudBlazor.Extensions still have to be registered (`AddMudServicesWithExtensions()`), and the scripts and the stylesheet
above are needed as always. Do not call `ConfigurePlayzorCompiler` without `AddPlayzor`: the editor would mix your
options with its own (your `FrameworkBaseAddress` and reference roots are not used by its compiler), and unless you
turned NuGet off it fails at the start.

## Content

| Parameter | Default | Description |
|---|---|---|
| `Files` | – | Files to edit. A new collection replaces the whole session |
| `MainFile` | `__Main.razor` | File whose tab is always open and that cannot be renamed or deleted. Read once at the start. With another value no `__Main.razor` is added, and no file is made until something is typed. The compiler in the browser only knows `__Main.razor`; another main file is for `CompileHandler` |
| `FilesChanged` | – | Raised after edits, with the editor content pulled in |
| `OnFileSaved` | – | Raised with every file that is new or changed when the editor saves its state (run, add, rename, open, close, upload). Files you set count as saved. One call at a time. A handler that throws gets the file again with the next save. Use it to store files: `FilesChanged` hands over every file each time and cannot say what was deleted |
| `OnFileDeleted` | – | Raised with the path of a file that was deleted or renamed, which `FilesChanged` does not tell. A handler that throws is asked again with the next save |
| `DefaultSnippet` | MudEx sample | Content of the main file for a fresh session |
| `DefaultPackages` | MudBlazor + MudEx | Packages a fresh session starts with |
| `PersistState` | `true` | Keeps files, tabs and layout in local storage; the layout from the first save of the files on |
| `StateKey` | – | Storage prefix, so two editors do not share a session |
| `SnippetStore` | from DI | `IPlayzorSnippetStore` used by save and samples |
| `SnippetId` / `SnippetIdChanged` | – | Id of the loaded snippet, set after saving |

**When your host owns the files, set `PersistState="false"`.** It is on by default, also with `Files`: every save then puts
your files into the browser's local storage too, where they stay. An editor that starts with `Files` does not read them,
but one that starts without and gets its files later (`Files` or `SetFilesAsync`) offers the stored session over them.

**Changing files from your code:** a new `Content` on a `CodeFile` the editor already holds does not reach an open editor.
Hand in a new set through `Files` or `SetFilesAsync`.

**One call at a time:** every later save and run waits until `OnFileSaved` or `OnFileDeleted` is done, so a handler that
never returns blocks them all. Give the request a timeout.

**Timeouts in `OnFileSaved` and `OnFileDeleted`:** a handler that ends in an `OperationCanceledException` counts as
successful. Blazor swallows a cancelled handler of a component before the editor can see it, and the timeout of an
`HttpClient` is one (`TaskCanceledException`). Turn it into another exception, or the user's file is lost without a message:

```csharp
catch (OperationCanceledException e) { throw new TimeoutException("The draft was not stored.", e); }
```

## Other files

Next to razor and c# the editor holds text files: `.json`, `.css`, `.js`, `.md`, `.txt`, `.yml`, `.yaml`, `.html`, `.svg`,
`.xml` and `Dockerfile`, each highlighted as its language (`.txt` as plain text). They can be created, uploaded and
downloaded like the others. The compiler ignores them; a `CompileHandler` gets them.

## Changing single files from outside

`ApplyFileAsync(file, expected)` shows a text that comes from elsewhere, for example what a colleague stored. An open
editor keeps caret, scroll position and undo history, the file counts as stored (no `OnFileSaved`, no `FilesChanged`),
and a new file is added without a tab. `RemoveFileAsync(path, expected)` takes a file out the same way, without
`OnFileDeleted`; the tab of `MainFile` stays, empty. Local storage follows with the next save.

Pass as `expected` the text you think the editor holds, so that text typed meanwhile is kept. Without it the change
applies whatever was typed. For `RemoveFileAsync` a file that is not there is gone already, and `expected` is not compared.
Both answer `false`, and change nothing, when

* the editor holds another text than `expected` (compared by `CodeFilesHelper.IsSameText`, which ignores a byte order
  mark, line ends and, in a razor file, the line break between `@code` and its brace),
* the session was or is being replaced (`SetFilesAsync`, an upload, a sample),
* the editors cannot be read right now, or the editor is disposed.

An open packages panel does not read an applied `__Packages.ref`: the next install there overwrites it.

## Compiling on the host

With `CompileHandler` your code compiles, typically on a server with
[Playzor.Compiler](https://www.nuget.org/packages/Playzor.Compiler). Run hands it every file of the session as it is
(no `@page` line is added to the main file), shows the diagnostics and, when the result succeeded, loads
`CompiledPreviewUrl` into the preview. A newer run cancels the token of the one before.

```razor
@using System.Net.Http.Json
@using Playzor.Blazor.Editor.Components
@using Playzor.Compiler
@using Playzor.Core
@inject HttpClient Http

<PlayzorEditor Height="@("100%")"
               CompileHandler="CompileAsync"
               PreviewUrl="https://preview.example.com/my-app"
               CompiledPreviewUrl="https://preview.example.com/my-app" />

@code {
    private async Task<CompileResult> CompileAsync(IReadOnlyList<CodeFile> files, CancellationToken ct)
    {
        using var response = await Http.PostAsJsonAsync("api/compile", files, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<CompileResult>(ct);
    }
}
```

What is different in this mode:

* The assembly of the result is not handed to the preview. The page at `CompiledPreviewUrl` has to get it from your side.
* The editor does not check whether the preview page announced itself.
* The console panel and the live theme switch reach a preview on the same origin only.
* The address gets `dark=true` or `light=true` and a cache buster `_cb`, and `packages` unless NuGet is off. A relative
  address resolves against the base href of the page.
* `OnCompiled` gets a result without a `Compilation`.

Set `PreviewUrl`, the page shown before the first run, to the address of your preview page as well. Its default is
`/user-page`: a host without that page, whose server falls back to its own start page, shows itself inside the preview
until the first run.

### The preview page

The preview page is a Blazor WebAssembly app of its own that references
[Playzor.UserComponents](https://www.nuget.org/packages/Playzor.UserComponents) and whatever the compiled code may use.
The server compiles against its published `_framework` folder, so publish it with:

```xml
<PropertyGroup>
  <PublishTrimmed>false</PublishTrimmed>
  <WasmEnableWebcil>false</WasmEnableWebcil>
  <WasmFingerprintAssets>false</WasmFingerprintAssets>
</PropertyGroup>
```

It renders the main component itself. The stand-in of the package has that name until a compiled assembly takes its place
(leave `AssemblyName` and `RootNamespace` of the `CompileRequest` at their defaults):

```razor
@* App.razor of the preview app, with AddMudServicesWithExtensions() in its Program.cs *@
@using MudBlazor

<MudThemeProvider />
<MudPopoverProvider />
<Try.UserComponents.__Main />
```

`MudBlazor` and `AddMudServicesWithExtensions()` come from the `MudBlazor.Extensions` package, which the preview app
references; the default `Usings` of a `CompileRequest` need it too. Its `index.html` loads
`_content/MudBlazor/MudBlazor.min.css` and, for the popovers, `_content/MudBlazor/MudBlazor.min.js`, which the excerpt
below leaves out.

The assembly comes from your server, and the page takes it while blazor starts. Every run loads the page again, with a
`_cb` in its address:

```html
<!-- index.html of the preview app -->
<script src="_framework/blazor.webassembly.js" autostart="false"></script>
<script>
  Blazor.start({
    loadBootResource: function (type, name, defaultUri) {
      if (type === 'assembly' && name === 'Try.UserComponents.dll' && location.search.includes('_cb='))
        return fetch('/compiled/latest.dll', { cache: 'no-store' })
          .then(response => response.ok ? response : fetch(defaultUri));   // nothing compiled yet
      return defaultUri;
    }
  });
</script>
```

`/compiled/latest.dll` stands for wherever your server keeps the result of the compile, see the sample endpoint in the
[Playzor.Compiler readme](https://www.nuget.org/packages/Playzor.Compiler). The path is resolved on the preview's origin:
serve it there, or give the full address of your server and allow it with CORS. Where the path is missing and answers 404,
the preview keeps showing the empty stand-in. With a full address and no CORS the `fetch` itself fails, and the preview
does not start at all.

### Leaving the compiler out of the download

The browser needs no compiler then. A lazily loading host marks these five assemblies in the project file of the app and
never loads them:

```xml
<ItemGroup>
  <BlazorWebAssemblyLazyLoad Include="Microsoft.CodeAnalysis.wasm" />
  <BlazorWebAssemblyLazyLoad Include="Microsoft.CodeAnalysis.CSharp.wasm" />
  <BlazorWebAssemblyLazyLoad Include="Microsoft.CodeAnalysis.Razor.wasm" />
  <BlazorWebAssemblyLazyLoad Include="Microsoft.AspNetCore.Razor.Language.wasm" />
  <BlazorWebAssemblyLazyLoad Include="Microsoft.AspNetCore.Mvc.Razor.Extensions.wasm" />
</ItemGroup>
```

Write them out: a pattern like `Microsoft.CodeAnalysis*` does not work there. With `WasmEnableWebcil=false` the ending
is `.dll`. In a release publish of a small .NET 10 host the five are about 11.3 MB, 3.1 MB with brotli, that the browser
then does not download. `Playzor.Compiler` and `Playzor.Core` stay.

`AddPlayzor()` may stay, it loads none of the five. What needs them is compiling in the browser (an editor without
`CompileHandler`, `CompilationService`, `RazorCompiler`) and reading `CompilationDiagnostic.Severity` anywhere; use
`Level`. Read the compile result with System.Text.Json, as the sample above does: Newtonsoft.Json looks at every member
of a diagnostic, `Severity` included, and throws a `FileNotFoundException` for `Microsoft.CodeAnalysis` at the first one.

This works in a normal (trimmed) release build, not in an AOT build: with `RunAOTCompilation` and the assemblies left
out the app does not start in 1.2.0 (a .NET problem with lazily loaded assemblies in AOT builds is part of it), so an
AOT build keeps them.

## Without NuGet

```csharp
builder.Services.AddPlayzor().ConfigurePlayzorCompiler(o => o.NuGetEnabled = false);
```

No package is searched or downloaded, the packages button and panel are gone and no `__Packages.ref` is written. A
session that was stored while NuGet was on brings its `__Packages.ref` back as an ordinary file.

## Compiling against the host's assemblies

```csharp
builder.Services.AddPlayzor().ConfigurePlayzorCompiler(o =>
{
    o.AdditionalReferenceRoots.Add(typeof(MyComponent).Assembly);   // and everything it references
    o.FrameworkBaseAddress = "https://cdn.example.com/my-app/";    // only when not the app's own base address
});
```

The code still needs an `@using` for your namespaces, and the preview has to have the assemblies to run it.

The compiler in the browser loads plain dlls from `_framework/` below `FrameworkBaseAddress`, so the host project needs:

```xml
<PropertyGroup>
  <WasmEnableWebcil>false</WasmEnableWebcil>
  <WasmFingerprintAssets>false</WasmFingerprintAssets>
</PropertyGroup>
```

`AddPlayzor` takes the address from `NavigationManager.BaseUri`, which fits WebAssembly. A server that uses
`CompilationService` itself sets `FrameworkBaseAddress`.

## Tool bar and panels

| Parameter | Default | Description |
|---|---|---|
| `ToolButtons` | `All` | Flags: `Run`, `Save`, `Embed`, `Download`, `Upload`, `Samples`, `Packages`, `Panels`, `Layout`, `Theme`, plus `Standalone` and `None` |
| `Panels` | `All` | Flags: `Files`, `Preview`, `Errors`, `Console`, `Packages` |
| `PackagesInDialog` | `false` | Nuget buttons open the dialog instead of the packages panel |
| `ShowStatusBar` | `true` | Error counts, packages, preview reload |
| `ToolBarStartContent` | – | Before the first built in button |
| `ToolBarContent` | – | Between the built in buttons and the spacer |
| `HeaderContent` | – | Right hand side of the tool bar, after the menus |
| `StatusBarContent` | – | Right hand side of the status bar |
| `ChildContent` | – | Additional `MudExDockItem` panels, dockable like the built in ones |

`Save`, `Embed`, `Samples` and `Theme` need someone to answer: their button appears once the
matching event (`OnSaveRequested`, `OnEmbedRequested`, `OnSampleSelected` + `Samples`,
`DarkModeChanged`) is wired — or, for save and samples, once an `IPlayzorSnippetStore` is
registered. Ctrl+S, on a Mac also Cmd+S, saves and runs (Cmd+Shift+S and Cmd+Alt+S stay the browser's).
`ToolButtons="PlayzorToolButtons.Standalone"` gives you everything that works alone.

```razor
<PlayzorEditor ToolButtons="PlayzorToolButtons.Standalone | PlayzorToolButtons.Theme"
               DarkMode="@_dark" DarkModeChanged="@(d => _dark = d)">
    <ToolBarContent>
        <MudIconButton Icon="@Icons.Material.Outlined.Share" OnClick="@ShareAsync" />
    </ToolBarContent>
    <HeaderContent>
        <MudText Typo="Typo.h6" Class="ml-2">My playground</MudText>
    </HeaderContent>
    <ChildContent>
        <MudExDockItem Id="docs" Title="Docs" Direction="DockDirection.Right">
            <MyDocsPanel />
        </MudExDockItem>
    </ChildContent>
</PlayzorEditor>
```

## Preview, theme and layout

| Parameter | Default | Description |
|---|---|---|
| `PreviewUrl` | `/user-page` | Page shown before anything was compiled |
| `CompiledPreviewUrl` | `/__main` | Route of the compiled component |
| `CompileHandler` | – | Compiles instead of the browser, see [Compiling on the host](#compiling-on-the-host) |
| `PopoutUrl` | package page | Host page for popped out panels |
| `AutoRun` | `false` | Compiles once as soon as the editor is up |
| `DarkMode` / `DarkModeChanged` | `true` | Monaco theme; the app owns its own theme |
| `Culture` | ui culture | Two letter culture of the editor ui (`en`, `de`) |
| `InitialLayoutJson` | built in | dockview layout to start with; overrides a stored one, unless `RememberLayout` is set |
| `RememberLayout` | `false` | Keeps the layout in local storage, also without `PersistState` and with `Files` set, see below |
| `Height` / `ToolBarHeight` / `StatusBarHeight` | `100%` / `48px` / `26px` | Sizes |
| `OnCompiled` | – | Raised after every compilation with the result |

Methods: `TriggerCompileAsync()`, `TriggerCompileAsync(quiet)`, `GetFiles()`, `SetFilesAsync(files)`, `OpenFileAsync(path)`,
`ResetLayoutAsync()`, `ReloadPreview()`, `ApplyFileAsync(file, expected)`, `RemoveFileAsync(path, expected)`.

**A run the user did not start** (since 1.2.2), for example after your code changed a file:

```csharp
await _editor.ApplyFileAsync(file);
await _editor.TriggerCompileAsync(quiet: true);
```

It compiles as Run does, with the same diagnostics, preview and `OnCompiled`, but nothing covers the panels meanwhile,
so clicks and keys go on reaching them, and errors do not bring their panel to the front. With `CompileHandler` the
newer run cancels the older one as always; a quiet run that overtakes one of the user ends it for them, and the cover
stays until then. Without `CompileHandler` both run to their end.

With `RememberLayout` the editor starts with the first of these that there is: the layout of a restored session
(`PersistState`), the remembered one, `InitialLayoutJson`, the built in one. The remembered layout holds no tabs of
files other than the main one, so sessions with other files can share it under one `StateKey`. "Save layout" in the
layout menu is different: it stores the dock layout as it is, file paths included, also with `PersistState` off.

**What comes back after a reload.** The layout the user left, closed panels, sizes and popped out panels included: it
is stored without any further action. With `RememberLayout` it is kept from the first change on and the editor starts
with it. With `PersistState` alone it belongs to the stored session: it is kept from the first save of the session on
(for example a run, a change of the packages, or adding, renaming, deleting, opening, closing or uploading a file) and
comes back with that session, at once with `AutoRestoreState`, otherwise when the user restores it. A closed panel stays
closed; the panels menu and "Reset layout" bring it back. The exception is
`InitialLayoutJson` without `RememberLayout`: then every start uses that one, whatever the user closed or moved.

In an editor that shows neither menu (`ToolButtons` without `PlayzorToolButtons.Panels` and
`PlayzorToolButtons.Layout`) a layout with a closed panel is neither stored with the session nor remembered, so splitter
positions and tabs opened while a panel is closed are not kept either, and such a layout stored by an older version is
ignored at the next start. The packages panel does not count, it opens on demand.
