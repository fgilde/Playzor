# Proof scripts of the editor

What the unit tests cannot see: monaco, the dock and the preview. **No CI runs these**, they are run by hand, before a
release and after a change to `playzor-editor.js`, the file tree or the layout. They are part of no build and no package.

## In node, no host needed

```
node apply-value.cjs [path of a playzor-editor.js] [seed]
```

`Playzor.Editor.applyValue` on the text model of the monaco in this repository (`monaco-in-node.cjs` loads it): the text
is exactly the applied one, the caret stays with its line, the view where it is, undo and redo work, also in 20000 random
changes. The seed is printed. Ends with `ALL OK` or `n FAILED` and exits with 1 then.

```
node throttle.cjs [path of a playzor-editor.js]
```

The compile shortcut on a clock of the script: the first Ctrl+S compiles at once, one inside the second after it at the
end of that second, never two within one second, none after dispose. Ends like `apply-value.cjs`.

## In a browser

```
npm install
npx playwright install chromium
```

Screenshots, logs and downloads go to `out/`, or to the folder in the environment variable `PLAYZOR_OUT`. `lib.mjs` is
what the scripts share. Run one at a time: in parallel they abort each other's requests.

| Script | Proves | Host |
|---|---|---|
| `node x1-apply.mjs <name> [address]` | `ApplyFileAsync` while somebody types: caret, selection, view, undo, read only, line ends, time | host below |
| `node x1-tree.mjs <name> [address]` | files applied and removed from outside: highlight, tabs and collapsed folders of the tree | host below |
| `node x2-layout.mjs <port> <name> [part of a title]` | the layout after a reload is the one the user left: closed panels, sizes, pop-outs, offered session, NuGet off | host below |
| `node a1.mjs <name> <address>` | the playground as a whole: packages, layouts, pop-out, upload, download, share, small screen. Prints what it found and judges nothing: run it on the new build and on https://playzor.net and compare | TryMudEx |

The `x` scripts exit with 1 when a check fails. `[address]` is `http://localhost:5080/` when left out.

### The host

A WebAssembly app with the editor, its preview app and a server that compiles, as the
[readme of the editor](../../Playzor.Blazor.Editor/README.md#compiling-on-the-host) and the sample endpoint in the
[readme of the compiler](../../Playzor.Compiler/README.md) describe them. All on `localhost`: the app on a port (5080), the
preview app on the next one (5081), both served as published, and the server answers `api/compile` and
`/compiled/latest.dll` on both. The page of the app is this:

```razor
<div id="hostbar">
    <input id="h-path" @bind="_path" />
    <textarea id="h-content" @bind="_content"></textarea>
    <textarea id="h-expected" @bind="_expected"></textarea>
    <button id="h-apply" @onclick="@(async () => Show(await _editor.ApplyFileAsync(File, _expected)))">apply expected</button>
    <button id="h-apply-force" @onclick="@(async () => Show(await _editor.ApplyFileAsync(File)))">apply</button>
    <button id="h-remove" @onclick="@(async () => Show(await _editor.RemoveFileAsync(_path, _expected == "" ? null : _expected)))">remove</button>
    <button id="h-reset" @onclick="@(() => _editor.ResetLayoutAsync())">reset layout</button>
    <span id="h-result">@_result</span>
</div>
<PlayzorEditor @ref="_editor" CompileHandler="CompileAsync" PreviewUrl="@_preview" CompiledPreviewUrl="@_preview"
               StateKey="@Q("state")" PersistState="@(Q("persist") != "0")" AutoRestoreState="@(Q("restore") == "1")"
               RememberLayout="@(Q("remember") == "1")" />

@code {
    private PlayzorEditor _editor;
    private string _path = "", _content = "", _expected = "", _result = "", _preview;
    private int _n;
    private CodeFile File => new() { Path = _path, Content = _content };

    protected override void OnInitialized() => _preview = Q("preview") ?? "http://localhost:5081/";
    private void Show(bool applied) => _result = $"{++_n}:{applied}";   // another text after every call
    private string Q(string name) => HttpUtility.ParseQueryString(new Uri(Nav.Uri).Query)[name];
    // CompileAsync as in the readme of the editor
}
```

The editor fills the rest of the window. `?env=` is the environment the app starts in
(`Blazor.start({ environment: … })`): in `nuget` it calls `AddPlayzor()`, in `nonuget` also
`ConfigurePlayzorCompiler(o => o.NuGetEnabled = false)`, otherwise neither.
