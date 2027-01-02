using System.Runtime.CompilerServices;
using System.Text;
using Blazored.LocalStorage;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.JSInterop;
using MudBlazor;
using MudBlazor.Extensions;
using MudBlazor.Extensions.Components;
using MudBlazor.Extensions.Components.Base;
using MudBlazor.Extensions.Core;
using MudBlazor.Extensions.Helper;
using MudBlazor.Extensions.Options;
using MudBlazor.Extensions.Services;
using Newtonsoft.Json;
using Nextended.Blazor.Models;
using Nextended.Core.Extensions;
using Playzor.Blazor.Editor.Services;
using Playzor.Compiler;
using Playzor.Core;
using Playzor.Core.Api;

namespace Playzor.Blazor.Editor.Components;

/// <summary>
/// The Playzor playground: monaco editors for any number of files, roslyn compilation in the
/// browser, dockable panels for file tree, preview, errors and console, and a tool bar whose
/// built in buttons can be picked and extended.
/// <para>
/// Compiling produces an assembly that a second webassembly instance runs, so the host has to
/// serve a page that renders the compiled component and point <see cref="PreviewUrl"/> at it.
/// </para>
/// </summary>
public partial class PlayzorEditor : MudExBaseComponent<PlayzorEditor>
{
    private const string MainComponentCodePrefix = "@page \"/__main\"\n";
    private const int MaxPackagesInStatusBar = 4;
    private const int MaxSkippedFilesInMessage = 10;

    [Inject] private IDialogService DialogService { get; set; }
    [Inject] private ISnackbar Snackbar { get; set; }
    [Inject] private MudExFileService FileService { get; set; }
    [Inject] private IServiceProvider Services { get; set; }

    // of AddPlayzor, which a host with the editor in a lazily loaded assembly cannot call: not injected, but taken
    // when the editor starts, see PlayzorServices
    private IJSInProcessRuntime JsRuntime { get; set; }
    private ILocalStorageService Storage { get; set; }
    private PlayzorLocalizer PlayzorLocalizer { get; set; }

    #region Parameters

    /// <summary>
    /// Dom id prefix of this editor. Has to be unique when several editors live on one page,
    /// because the monaco instances, the dock layout and the preview frame derive their ids from it.
    /// </summary>
    [Parameter]
    public string Id { get; set; } = "playzor-editor";

    /// <summary>
    /// The files to edit. When null the editor starts with a single main file containing
    /// <see cref="DefaultSnippet"/>. Assigning a new collection replaces the whole session.
    /// </summary>
    [Parameter]
    public IEnumerable<CodeFile> Files { get; set; }

    /// <summary>
    /// Raised whenever files were added, removed, renamed or compiled, with the current content
    /// of every editor pulled in.
    /// </summary>
    [Parameter]
    public EventCallback<IEnumerable<CodeFile>> FilesChanged { get; set; }

    /// <summary>
    /// Raised once per file whose content is new or changed since it was last reported, whenever the editor saves its
    /// state: on run (before the compile), when a file is added, renamed, opened or its tab closed, after an upload.
    /// What <see cref="Files"/> or <see cref="SetFilesAsync"/> handed in counts as reported. When the handler throws,
    /// the user is told and the file is reported again with the next save. One call at a time: a save that comes
    /// while the handler still works waits for it, and so does a run.
    /// <para>
    /// Let a request that timed out throw something else than an <see cref="OperationCanceledException"/>: Blazor
    /// takes that for a handler that ended well.
    /// </para>
    /// </summary>
    [Parameter]
    public EventCallback<CodeFile> OnFileSaved { get; set; }

    /// <summary>
    /// Raised with the path of a file that is gone: deleted, or renamed (the new name follows through
    /// <see cref="OnFileSaved"/>). A handler that throws is asked again with the next save.
    /// </summary>
    [Parameter]
    public EventCallback<string> OnFileDeleted { get; set; }

    /// <summary>
    /// Path of the file whose tab is always open and that can be neither renamed nor deleted in the file tree. Read
    /// once, when the editor starts. With another value than the default no <c>__Main.razor</c> is added to the
    /// files. A main file that is not among the files has its tab all the same, empty: no file is made for it until
    /// something is typed there. The compiler in the browser knows <c>__Main.razor</c> only; another main file is
    /// for a host that compiles with <see cref="CompileHandler"/>.
    /// </summary>
    [Parameter]
    public string MainFile { get; set; } = CoreConstants.MainComponentFilePath;

    /// <summary>Content of the main file for a fresh session.</summary>
    [Parameter]
    public string DefaultSnippet { get; set; } = CoreConstants.MainComponentDefaultFileContent;

    /// <summary>Packages a fresh session starts with.</summary>
    [Parameter]
    public IEnumerable<INugetPackageReference> DefaultPackages { get; set; } = CoreConstants.DefaultPackages;

    /// <summary>Which built in tool bar buttons to render.</summary>
    [Parameter]
    public PlayzorToolButtons ToolButtons { get; set; } = PlayzorToolButtons.All;

    /// <summary>Which dock panels the editor brings along.</summary>
    [Parameter]
    public PlayzorPanels Panels { get; set; } = PlayzorPanels.All;

    /// <summary>Shows the status bar with error counts, packages and the preview reload.</summary>
    [Parameter]
    public bool ShowStatusBar { get; set; } = true;

    /// <summary>Shows generated and internal files (the package reference file) in the file tree.</summary>
    [Parameter]
    public bool ShowHiddenFiles { get; set; }

    /// <summary>
    /// Page shown in the preview panel before anything was compiled. Served by the host, usually a
    /// start screen explaining that the code has to run first.
    /// </summary>
    [Parameter]
    public string PreviewUrl { get; set; } = "/user-page";

    /// <summary>
    /// Route of the compiled component. The editor loads it into the preview iframe after every
    /// successful compilation and appends the packages plus the theme as query parameters.
    /// </summary>
    [Parameter]
    public string CompiledPreviewUrl { get; set; } = "/__main";

    /// <summary>
    /// Compiles on the host's side. When set, Run calls it with every file of the session, untouched, instead of
    /// the in-browser compiler, shows its diagnostics and reloads the preview at <see cref="CompiledPreviewUrl"/>
    /// when the result succeeded. A newer run cancels the one before, and so does disposing the editor.
    /// </summary>
    [Parameter]
    public Func<IReadOnlyList<CodeFile>, CancellationToken, Task<CompileResult>> CompileHandler { get; set; }

    /// <summary>
    /// Host page for popped out panels. Ships with the package; dockview clones the stylesheets of
    /// the opener into it and moves the panel's dom node over.
    /// </summary>
    [Parameter]
    public string PopoutUrl { get; set; } = "_content/Playzor.Blazor.Editor/popout.html";

    /// <summary>
    /// Opens the nuget management in a dialog instead of the dock panel. Also the fallback when
    /// <see cref="PlayzorPanels.Packages"/> is not among the <see cref="Panels"/>.
    /// </summary>
    [Parameter]
    public bool PackagesInDialog { get; set; }

    /// <summary>Compiles once as soon as the editor is up.</summary>
    [Parameter]
    public bool AutoRun { get; set; }

    /// <summary>
    /// Keeps files, open tabs and the dock layout in local storage across reloads. The layout belongs to the stored
    /// files, so it is kept from the first save of the session on (<see cref="RememberLayout"/> keeps it from the first change on).
    /// The layout comes back as the user left it, closed panels, sizes and popped out panels included; a closed panel comes back
    /// from the panels menu and from "Reset layout". The layout of the session is not used when <see cref="InitialLayoutJson"/>
    /// is set without <see cref="RememberLayout"/>. Without the panels and the layout button in <see cref="ToolButtons"/> a
    /// layout with a closed panel is not kept.
    /// </summary>
    [Parameter]
    public bool PersistState { get; set; } = true;

    /// <summary>
    /// Loads a stored session right away instead of offering it. Off by default: a playground that
    /// opens with somebody's half finished experiment instead of its sample is a confusing greeting,
    /// and the session is one click away as long as it exists.
    /// </summary>
    [Parameter]
    public bool AutoRestoreState { get; set; }

    /// <summary>
    /// Prefix of the local storage keys. Give two editors in one app different prefixes so they do
    /// not share their session.
    /// </summary>
    [Parameter]
    public string StateKey { get; set; }

    /// <summary>
    /// Keeps the dock layout in local storage under <see cref="StateKey"/> and starts with it, also when
    /// <see cref="PersistState"/> is off and when <see cref="Files"/> is set. Only the layout: never the content of a
    /// file, and not the tabs of files other than the main one, so sessions with other files can share it. A stored
    /// layout that cannot be read or has no main tab is not used. A panel the user closed stays closed (the panels
    /// menu and <see cref="ResetLayoutAsync"/> bring it back; without the panels and the layout button in
    /// <see cref="ToolButtons"/> such a layout is not kept); a panel in it that this editor does not show
    /// (<see cref="Panels"/>, no NuGet) is left out. A session restored with <see cref="PersistState"/> brings its own
    /// layout, the tabs of its open files included; what this editor does not show is left out of that one too.
    /// </summary>
    [Parameter]
    public bool RememberLayout { get; set; }

    /// <summary>
    /// Dock layout to start with. Overrides a stored layout, and when it is null the editor uses
    /// its own default (files and editor side by side, errors and console below, preview right).
    /// With <see cref="RememberLayout"/> it is only the first layout and the one <see cref="ResetLayoutAsync"/>
    /// brings back: the layout of a restored session (<see cref="PersistState"/>) comes first, then the remembered
    /// one, then this.
    /// </summary>
    [Parameter]
    public string InitialLayoutJson { get; set; }

    /// <summary>
    /// Names offered by the samples button. Left empty the editor asks a registered
    /// <see cref="IPlayzorSnippetStore"/>, and without one the button is not rendered.
    /// </summary>
    [Parameter]
    public IEnumerable<string> Samples { get; set; }

    /// <summary>
    /// Raised with the picked sample name. A registered store loads it by itself; this is how a
    /// host without one answers, for example by navigating to its own sample route.
    /// </summary>
    [Parameter]
    public EventCallback<string> OnSampleSelected { get; set; }

    /// <summary>
    /// Backend for saving and loading snippets. Overrides a registered
    /// <see cref="IPlayzorSnippetStore"/> for this editor.
    /// </summary>
    [Parameter]
    public IPlayzorSnippetStore SnippetStore { get; set; }

    /// <summary>Id of the snippet currently loaded, set by the store after saving.</summary>
    [Parameter]
    public string SnippetId { get; set; }

    /// <summary>Raised when saving produced a new snippet id.</summary>
    [Parameter]
    public EventCallback<string> SnippetIdChanged { get; set; }

    /// <summary>Dark or light monaco theme. The surrounding app owns the actual theme.</summary>
    [Parameter]
    public bool DarkMode { get; set; } = true;

    /// <summary>Raised by the theme button. Without a handler the button is not rendered.</summary>
    [Parameter]
    public EventCallback<bool> DarkModeChanged { get; set; }

    /// <summary>Two letter culture of the editor ui. Ignored when <see cref="MudExBaseComponent{T}.Localizer"/> is set.</summary>
    [Parameter]
    public string Culture { get; set; }

    /// <summary>Height of the editor, 100% by default so it fills its container.</summary>
    [Parameter]
    public MudExSize<double> Height { get; set; } = new(100, CssUnit.Percentage);

    /// <summary>Height of the tool bar.</summary>
    [Parameter]
    public MudExSize<double> ToolBarHeight { get; set; } = new(48, CssUnit.Pixels);

    /// <summary>Height of the status bar.</summary>
    [Parameter]
    public MudExSize<double> StatusBarHeight { get; set; } = new(26, CssUnit.Pixels);

    /// <summary>Content on the right hand side of the tool bar, after the built in menus.</summary>
    [Parameter]
    public RenderFragment HeaderContent { get; set; }

    /// <summary>Content between the built in buttons and the spacer.</summary>
    [Parameter]
    public RenderFragment ToolBarContent { get; set; }

    /// <summary>Content before the first built in button.</summary>
    [Parameter]
    public RenderFragment ToolBarStartContent { get; set; }

    /// <summary>Content on the right hand side of the status bar, before the package list.</summary>
    [Parameter]
    public RenderFragment StatusBarContent { get; set; }

    /// <summary>
    /// Additional <see cref="MudExDockItem"/> panels. They join the dock layout like the built in
    /// ones, so the user can move, stack and pop them out.
    /// </summary>
    [Parameter]
    public RenderFragment ChildContent { get; set; }

    /// <summary>Raised after every compilation, successful or not.</summary>
    [Parameter]
    public EventCallback<CompileToAssemblyResult> OnCompiled { get; set; }

    /// <summary>
    /// Raised by the save button with the current files. Saving or sharing is up to the host,
    /// and without a handler the button is not rendered.
    /// </summary>
    [Parameter]
    public EventCallback<IEnumerable<CodeFile>> OnSaveRequested { get; set; }

    /// <summary>
    /// Raised by the embed button with the current files. Without a handler the button is not rendered.
    /// </summary>
    [Parameter]
    public EventCallback<IEnumerable<CodeFile>> OnEmbedRequested { get; set; }

    #endregion

    #region Public api

    /// <summary>All files of the current session, with the editor content pulled in.</summary>
    public IEnumerable<CodeFile> GetFiles()
    {
        CollectAllEditorContent();
        return CodeFiles.Values.ToList();
    }

    /// <summary>
    /// Replaces the whole session with the given files. They count as stored: <see cref="OnFileSaved"/> and
    /// <see cref="OnFileDeleted"/> report only what changes from here on. Of calls that overlap the last one wins.
    /// </summary>
    public Task SetFilesAsync(IEnumerable<CodeFile> files) => ReplaceSessionAsync(files, fromHost: true);

    /// <summary>
    /// Replaces the whole session. Files that do not come from the host, or that the editor adds, are reported
    /// with the next save; nothing is reported while the files are being swapped.
    /// </summary>
    /// <returns>False when a later replacement overtook this one; the session is the later one's then.</returns>
    private async Task<bool> ReplaceSessionAsync(IEnumerable<CodeFile> files, bool fromHost = false)
    {
        // before anything is touched: it throws when a path is there twice
        var session = files?.ToDictionary(f => f.Path, f => f) ?? new Dictionary<string, CodeFile>();

        var replacement = ++_replacements;
        _swappingFiles++;
        try
        {
            if (fromHost)
            {
                _fileReports.Stop();
                _hostFiles = session.Values.ToList();
            }

            _sessionStored = false;
            await ResetOpenEditorsAsync();
            if (replacement != _replacements) return false;

            // session, baseline and what the editors show change together, here only
            CodeFiles = session;
            if (_hostFiles != null)
            {
                // of the host's last call, also when an upload or a sample overtook it: that is what the host has
                _fileReports.Reset(_hostFiles);
                _hostFiles = null;
            }

            EnsureMainComponent();
            EnsureReferenceFile();
            _blankMain = null; // what was typed into the tab of a main file that was none belongs to the files before
            _activeCodeFile = MainOrBlank;
            CodeFileNames = GetCodeFileNames();
            ShowFilesInEditors();
            StateHasChanged();
        }
        finally
        {
            _swappingFiles--;
        }

        // asks the package search; the user can already edit and save meanwhile
        var installed = await GetInstalledAsync();
        if (replacement != _replacements) return false;

        _installedPackages = installed;
        _packagesKnown = true;
        StateHasChanged();
        return true;
    }

    /// <summary>
    /// Shows a text that comes from outside, for example what somebody else stored: the file gets it, an open editor
    /// of the file shows it with caret, scroll position and undo history kept, and it counts as stored, so neither
    /// <see cref="OnFileSaved"/> nor <see cref="FilesChanged"/> is raised for it. A file the editor does not have is
    /// added; no tab is opened for it. The call waits for a report to the host that is under way (called from a
    /// handler of that report it does not wait) and, while the editor starts, for its files.
    /// </summary>
    /// <param name="file">Path and text; the editor keeps a copy.</param>
    /// <param name="expected">
    /// The text the caller thinks the editor holds, compared by <see cref="CodeFilesHelper.IsSameText"/>; a file that
    /// is not there holds the empty text. Null: applied whatever the editor holds.
    /// </param>
    /// <returns>
    /// False, and nothing changed: the editor holds a text other than <paramref name="expected"/> (somebody typed
    /// meanwhile), or the session was replaced or is being replaced (<see cref="SetFilesAsync"/>, an upload, a
    /// sample), or the editors cannot be read right now (their script did not answer), or the editor is disposed.
    /// </returns>
    public Task<bool> ApplyFileAsync(CodeFile file, string expected = null)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentException.ThrowIfNullOrEmpty(file.Path, nameof(file));

        var (path, text) = (file.Path, file.Content);
        return ChangeFromOutsideAsync(editors =>
        {
            var held = FileOfTab(path);
            if (expected != null && !CodeFilesHelper.IsSameText(path, GetFile(path)?.Content, expected)) return false;

            // the editors first: when the script fails, nothing has changed and nothing counts as stored
            var applied = new CodeFile { Path = path, Content = text };
            foreach (var (domId, shown, content) in editors)
            {
                if (ReferenceEquals(shown, held) && !FileChangeTracker.IsSameText(applied, content))
                    JsRuntime.InvokeVoid(PlayzorJs.Editor.ApplyValue, domId, CodeEditor.TextToShow(applied));
            }

            // the file as it is, when there is one: the active file and the open tabs point to it
            held ??= applied;
            held.Content = text;
            CodeFiles[path] = held;
            _fileReports.Stored(held);
            return true;
        });
    }

    /// <summary>
    /// Takes a file out that was deleted outside: its tab closes, and neither <see cref="OnFileDeleted"/> nor
    /// <see cref="FilesChanged"/> is raised for it. The tab of <see cref="MainFile"/> stays, empty; the file is then
    /// in no <see cref="GetFiles"/> and in no report until something is typed into it. A file the editor does not
    /// have is gone already: true. It waits as <see cref="ApplyFileAsync"/> does.
    /// </summary>
    /// <param name="path">Path of the file.</param>
    /// <param name="expected">The text the caller thinks the editor holds; null: removed whatever the editor holds.</param>
    /// <returns>False, and nothing changed: as <see cref="ApplyFileAsync"/>.</returns>
    public Task<bool> RemoveFileAsync(string path, string expected = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        return ChangeFromOutsideAsync(editors =>
        {
            var file = GetFile(path);
            if (file != null && expected != null && !CodeFilesHelper.IsSameText(path, file.Content, expected)) return false;

            if (path == _mainFile)
            {
                foreach (var (domId, shown, content) in editors)
                {
                    if (shown.Path == path && !string.IsNullOrEmpty(content))
                        JsRuntime.InvokeVoid(PlayzorJs.Editor.ApplyValue, domId, string.Empty);
                }

                CodeFiles.Remove(path);
                _blankMain = null;
                if (_activeCodeFile?.Path == path) _activeCodeFile = MainOrBlank;
            }
            else
            {
                CodeFiles.Remove(path);
                _editorDomIds.Remove(path); // see HandleDeleteFileAsync
                var idx = _openFiles.IndexOf(path);
                if (idx >= 0) _openFiles[idx] = null;
                if (_activeCodeFile?.Path == path) Activate(MainOrBlank);
            }

            _fileReports.Gone(path);
            return true;
        });
    }

    /// <summary>
    /// A change of one file that comes from the host, in the queue of the reports to it: nothing is typed, saved or
    /// reported between what <paramref name="change"/> compares and what it sets.
    /// </summary>
    /// <param name="change">Runs with the text of the editors collected, gets them, and waits for nothing.</param>
    private async Task<bool> ChangeFromOutsideAsync(Func<List<(string DomId, CodeFile File, string Content)>, bool> change)
    {
        // meant for the files of now: a replacement that is under way, or that comes while this waits, takes them away
        if (ReplacingSession) return false;
        var replacement = _replacements;

        await _filesKnown.Task; // as a run: the start has the files first
        return await _fileReports.ApplyAsync(() =>
        {
            if (_disposed || replacement != _replacements) return false;

            // editors that cannot be read may hold what was typed: nothing is compared with older text and nothing is overwritten
            if (CollectAllEditorContent() is not { } editors || !change(editors)) return false;

            CodeFileNames = GetCodeFileNames();
            StateHasChanged(); // an editor that is still loading takes the text as its start
            return true;
        });
    }

    /// <summary>Compiles the current files and reloads the preview. Bound to the run button and ctrl+s.</summary>
    [JSInvokable]
    public Task TriggerCompileAsync() => TriggerCompileAsync(quiet: false);

    /// <summary>
    /// As <see cref="TriggerCompileAsync()"/>. With <paramref name="quiet"/> for a run the user did not start: the files,
    /// the diagnostics, the preview and <see cref="OnCompiled"/> are the same, but nothing covers the panels meanwhile and
    /// errors do not bring their panel to the front.
    /// </summary>
    public async Task TriggerCompileAsync(bool quiet)
    {
        await CompileFilesAsync(quiet);
        StateHasChanged();
    }

    /// <summary>Diagnostics of the last compilation.</summary>
    public IReadOnlyCollection<CompilationDiagnostic> Diagnostics { get; private set; } = Array.Empty<CompilationDiagnostic>();

    #endregion

    private IStringLocalizer L => Localizer ?? PlayzorLocalizer;

    private IDictionary<string, CodeFile> CodeFiles { get; set; } = new Dictionary<string, CodeFile>();
    private IList<string> CodeFileNames { get; set; } = new List<string>();

    private MudExDockLayout _dock;

    /// <summary>The dock as the markup creates it: again after every visit to the small screen.</summary>
    private MudExDockLayout Dock
    {
        set
        {
            _dock = value;
            _ = WatchNewDockAsync(value);
        }
    }

    private DotNetObjectReference<PlayzorEditor> _dotNetRef;
    private CodeFile _activeCodeFile;
    private IEnumerable<CodeFile> _lastFilesParameter;
    private NugetPackage[] _installedPackages = Array.Empty<NugetPackage>();
    private string _initialLayoutJson;
    private PlayzorStorageKeys _keys = PlayzorStorageKeys.Default;
    private bool _autoRunDone;
    private bool _compiledOnce;
    private bool _sessionKnown; // the start has the files of the session: editors may start, the state may be stored
    private bool _ready; // and the package search has ended as well
    private bool _packagesKnown; // the installed packages are those of the reference file, by a lookup or as the file names them

    /// <summary>The panel writes the reference file from its list, so not before that list holds the packages of the file.</summary>
    private bool PackagesPanelMayWrite => _nuGetEnabled && _ready && _packagesKnown;
    private IPlayzorSnippetStore _resolvedStore;
    private IReadOnlyList<string> _storeSamples = Array.Empty<string>();
    private string _previewError;

    /// <summary>How long the preview has to announce itself.</summary>
    internal TimeSpan PreviewLoadTime { get; set; } = TimeSpan.FromSeconds(4);

    private NuGetPackageSearcher _packageSearch;

    /// <summary>
    /// <see cref="PlayzorCompilerOptions.NuGetEnabled"/> of the host; off in a host that did not register Playzor.
    /// When off nothing is looked up and the reference file is neither added nor read: one that the host hands in
    /// is a file like any other.
    /// </summary>
    private bool _nuGetEnabled;

    private string _mainFile = CoreConstants.MainComponentFilePath; // MainFile as the start found it
    private CodeFile _blankMain;

    /// <summary>
    /// The main file, or what its tab holds while there is none: no text, and no file of the session until
    /// <see cref="CollectAllEditorContent"/> finds something typed there.
    /// </summary>
    private CodeFile MainOrBlank => GetFile(_mainFile) ?? (_blankMain ??= new CodeFile { Path = _mainFile, Content = string.Empty });

    /// <summary>The file a tab shows: the main tab has one also while there is no main file.</summary>
    private CodeFile FileOfTab(string path) => path == _mainFile ? MainOrBlank : GetFile(path);

    /// <summary>What the select of small screens offers: they have no tabs, so the main file is there also while it is none.</summary>
    private IEnumerable<string> MobileFileNames => CodeFiles.ContainsKey(_mainFile) ? CodeFileNames : CodeFileNames.Prepend(_mainFile);

    /// <summary>The files are being replaced (<see cref="ReplaceSessionAsync"/>); the start is no replacement.</summary>
    private bool ReplacingSession => _swappingFiles > (_sessionKnown ? 0 : 1);

    private readonly HostCompile _hostCompile = new();
    private readonly FileReports _fileReports = new();
    private IReadOnlyList<CodeFile> _hostFiles; // set by the host, not yet the session
    private int _replacements;
    private int _swappingFiles = 1; // above 0 nothing is reported or collected; starting up counts
    private readonly TaskCompletionSource _filesKnown = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _disposed;

    // additionally opened files (never the main file). Entries are append-only; closed files
    // become null tombstones so positional blazor diffing never re-maps a dockview-adopted node
    // to a different file.
    private readonly List<string> _openFiles = new();
    private readonly Dictionary<string, string> _editorDomIds = new();
    private int _editorDomIdCounter;

    private bool Loading { get; set; }
    private string LoaderText { get; set; }

    private string DockId => $"{Id}-dock";
    private string PreviewFrameId => $"{Id}-preview";
    private string MobileEditorId => $"{Id}-mobile";
    private string EditorTheme => DarkMode ? "vs-dark" : "default";
    private string MainEditorPanelId => EditorPanelId(_mainFile);
    private int ErrorsCount => Diagnostics.Count(d => d.Level == CompilationDiagnosticLevel.Error);
    private int WarningsCount => Diagnostics.Count(d => d.Level == CompilationDiagnosticLevel.Warning);

    private bool HasButton(PlayzorToolButtons button) => ToolButtons.HasFlag(button) && (_nuGetEnabled || button != PlayzorToolButtons.Packages);
    private bool HasPanel(PlayzorPanels panel) => Panels.HasFlag(panel) && (_nuGetEnabled || panel != PlayzorPanels.Packages);

    private static string EditorPanelId(string path) => "ed:" + path;
    private static string FileTitle(string path) => path.Contains('/') ? path[(path.LastIndexOf('/') + 1)..] : path;
    private CodeFile GetFile(string path) => path != null && CodeFiles.TryGetValue(path, out var f) ? f : null;

    private string EditorDomId(string path)
    {
        if (!_editorDomIds.TryGetValue(path, out var id))
        {
            id = $"{Id}-ed-{++_editorDomIdCounter}";
            _editorDomIds[path] = id;
        }

        return id;
    }

    #region Styles and classes

    private string ClassStr() => MudExCssBuilder.From("playzor-editor").AddClass(Class).ToString();

    private string StyleStr() => MudExStyleBuilder.Default
        .WithHeight(Height)
        .WithStyle(Style)
        .Style;

    private string ToolBarClassStr() => MudExCssBuilder.From("playzor-editor-toolbar").ToString();

    private string ToolBarStyleStr() => MudExStyleBuilder.Default
        .WithHeight(ToolBarHeight)
        .Style;

    private string StatusBarClassStr() => MudExCssBuilder.From("playzor-editor-statusbar")
        .AddClass("has-errors", ErrorsCount > 0)
        .AddClass("has-warnings", ErrorsCount == 0 && WarningsCount > 0)
        .ToString();

    private string StatusBarStyleStr() => MudExStyleBuilder.Default
        .WithHeight(StatusBarHeight)
        .WithFontSize(12, CssUnit.Pixels)
        .Style;

    private string DockContainerStyleStr() => MudExStyleBuilder.Default
        .WithHeight(100, CssUnit.Percentage)
        .WithWidth(100, CssUnit.Percentage)
        .Style;

    #endregion

    #region Lifecycle

    /// <inheritdoc />
    protected override async Task OnInitializedAsync()
    {
        // before the first await: whatever the host sets from here on wins over what the start still finds
        var replacements = _replacements;
        _lastFilesParameter = Files;
        if (!string.IsNullOrWhiteSpace(MainFile))
            _mainFile = MainFile;

        // all services now, as [Inject] had them: the container may be gone when the start gets to use them
        JsRuntime = PlayzorServices.Get<IJSInProcessRuntime>(Services);
        Storage = PlayzorServices.Get<ILocalStorageService>(Services);
        PlayzorLocalizer = PlayzorServices.Get<PlayzorLocalizer>(Services);
        _nuGetEnabled = PlayzorServices.Get<PlayzorCompilerOptions>(Services).NuGetEnabled;
        if (_nuGetEnabled) // the package services only then
            _packageSearch = PlayzorServices.Get<NuGetPackageSearcher>(Services);

        _keys = new PlayzorStorageKeys(StateKey ?? string.Empty);
        if (Culture != null)
            PlayzorLocalizer.Culture = Culture;

        _resolvedStore = Services.GetService(typeof(IPlayzorSnippetStore)) as IPlayzorSnippetStore;
        if (Store != null && Samples?.Any() != true)
        {
            try
            {
                _storeSamples = await Store.GetSampleNamesAsync();
            }
            catch
            {
                _storeSamples = Array.Empty<string>(); // a store without samples is fine
            }
        }

        var remembered = RememberLayout ? await ReadRememberedLayoutAsync() : null;
        var restored = await LoadStateAsync(replacements);
        EnsureMainComponent();

        if (!restored)
        {
            // the default layout knows the fixed panels only, so restored editor tabs would end up
            // without a dock panel — they belong to a stored layout
            _openFiles.Clear();
            _initialLayoutJson = remembered ?? FirstLayout();
        }

        _activeCodeFile ??= MainOrBlank;
        EnsureReferenceFile();
        CodeFileNames = GetCodeFileNames();
        _swappingFiles--;
        _filesKnown.TrySetResult();

        // no editor before this point: it would start on a text that is not the session's, and the next save would
        // take that for the user's. The dock must not mount either: it reads the initial layout once, and blazor
        // renders a component before its async initialization finished. Neither waits for the package search, which
        // may answer late or never
        _sessionKnown = true;
        StateHasChanged();

        replacements = _replacements;
        var installed = await GetInstalledForStartAsync();
        if (replacements == _replacements && installed != null)
        {
            _installedPackages = installed;
            _packagesKnown = true;
        }

        _ready = true;

        await base.OnInitializedAsync();
    }

    /// <inheritdoc />
    protected override async Task OnParametersSetAsync()
    {
        if (!ReferenceEquals(_lastFilesParameter, Files) && Files != null)
        {
            _lastFilesParameter = Files;
            await SetFilesAsync(Files);
        }

        if (Culture != null && PlayzorLocalizer.Culture != Culture)
            PlayzorLocalizer.Culture = Culture;

        await base.OnParametersSetAsync();
    }

    /// <inheritdoc />
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            _dotNetRef ??= DotNetObjectReference.Create(this);
            JsRuntime.InvokeVoid(PlayzorJs.Initialize, _dotNetRef);
        }

        // the first render happens before OnInitializedAsync finished. Waiting for _ready and not
        // merely for content matters: the installed packages are resolved at the end of it, and a
        // compile without them fails on every snippet that references one.
        if (AutoRun && !_autoRunDone && _ready && CodeFiles.Any())
        {
            _autoRunDone = true;
            await Task.Delay(500); // give monaco a moment to hand its content over
            await CompileAsync();
        }

        await base.OnAfterRenderAsync(firstRender);
    }

    /// <inheritdoc />
    public override async ValueTask DisposeAsync()
    {
        _disposed = true;
        _filesKnown.TrySetResult();
        _hostCompile.Cancel();
        try
        {
            JsRuntime.InvokeVoid(PlayzorJs.Dock.Unwatch, DockId);
        }
        catch
        {
            // the circuit may already be gone
        }

        try
        {
            JsRuntime.InvokeVoid(PlayzorJs.Dispose);
        }
        catch
        {
            // the circuit may already be gone
        }

        _dotNetRef?.Dispose();
        await base.DisposeAsync();
    }

    #endregion

    #region State

    /// <summary>What was found in local storage: applied right away, or offered.</summary>
    private sealed record StoredSession(Dictionary<string, CodeFile> Files, List<string> OpenFiles, string Layout);

    private StoredSession _storedSession;

    /// <summary>
    /// The session on screen is the one in storage: it was restored, or saved since. Before that the layout in storage
    /// is that of other files (an offered session), or of none, and the one on screen must not take its place.
    /// </summary>
    private bool _sessionStored;

    /// <summary>True while a stored session was found and neither restored nor dismissed.</summary>
    public bool HasStoredSession => _storedSession != null;

    /// <param name="replacements">The number of replacements when the start began; the host has set files when it is another.</param>
    private async Task<bool> LoadStateAsync(int replacements)
    {
        if (Files != null)
        {
            if (replacements != _replacements) return false;

            CodeFiles = Files.ToDictionary(f => f.Path, f => f);
            _fileReports.Reset(CodeFiles.Values);
            return false;
        }

        if (!PersistState)
            return false;

        try
        {
            var stored = await Storage.GetItemAsync<Dictionary<string, CodeFile>>(_keys.Code);
            if (stored?.Any() != true)
                return false;

            var openFiles = (await Storage.GetItemAsync<List<string>>(_keys.OpenFiles) ?? new List<string>())
                .Where(f => f != null && f != _mainFile && stored.ContainsKey(f))
                .Distinct()
                .ToList();

            // with RememberLayout InitialLayoutJson is the first layout only: the one of the session comes before it,
            // and when the session has none, the start goes on to the remembered one
            var layout = RememberLayout || InitialLayoutJson == null
                ? WithShownPanels(await Storage.GetItemAsStringAsync(_keys.Layout), openFiles, needsMainTab: true) is { } own && !HasPanelClosedForGood(own) ? own : null
                : HostLayout(openFiles);
            if (string.IsNullOrWhiteSpace(layout) || layout == "{}")
                layout = null;
            // a file whose tab the layout does not have would count as open and could not be opened any more
            if (DockLayoutJson.PanelIds(layout) is { } panels)
                openFiles.RemoveAll(f => !panels.Contains(EditorPanelId(f)));

            if (!AutoRestoreState || replacements != _replacements)
            {
                // keep it aside and let the user decide — the default snippet, or what the host has set, greets them meanwhile
                _storedSession = new StoredSession(stored, openFiles, layout);
                return false;
            }

            CodeFiles = stored;
            _sessionStored = true;
            _openFiles.AddRange(openFiles);
            _initialLayoutJson = layout;

            return _initialLayoutJson != null;
        }
        catch
        {
            _initialLayoutJson = null;
            return false;
        }
    }

    /// <summary>Applies the session that was found in storage but not loaded.</summary>
    public async Task RestoreStoredSessionAsync()
    {
        var session = _storedSession;
        if (session == null) return;
        _storedSession = null;

        if (!await ReplaceSessionAsync(session.Files.Values)) return;
        _sessionStored = session.Layout != null; // without one the save below takes the layout on screen along

        foreach (var path in session.OpenFiles)
            await OpenTabAsync(path);

        // after the panels exist, otherwise the layout would describe panels that are not there yet
        await ApplyLayoutAsync(session.Layout);

        // the host hears of the files with the next save
        await StoreStateAsync();
        StateHasChanged();
    }

    /// <summary>Hides the offer. The session stays until the next save overwrites it.</summary>
    private void DismissStoredSession()
    {
        _storedSession = null;
        StateHasChanged();
    }

    private async ValueTask SaveStateAsync(bool notifyHost = true)
    {
        CollectAllEditorContent();

        // first: a full local storage must not cost the host its files
        await ReportFileChangesAsync();
        await StoreStateAsync();

        if (notifyHost && FilesChanged.HasDelegate)
            await FilesChanged.InvokeAsync(CodeFiles.Values.ToList());
    }

    private async Task StoreStateAsync()
    {
        // while starting up it would overwrite the stored session, perhaps before it was read
        if (!PersistState || !_sessionKnown) return;

        await Storage.SetItemAsync(_keys.Code, CodeFiles);
        await Storage.SetItemAsync(_keys.OpenFiles, _openFiles.Where(f => f != null).ToList());

        if (_sessionStored) return;
        _sessionStored = true;
        // the first save takes the layout on screen along; one in storage belongs to other files
        if (await ReadLayoutAsync() is not { } layout || !await StoreSessionLayoutAsync(layout))
            await Storage.RemoveItemAsync(_keys.Layout);
    }

    /// <summary>Tells the host about every file it has not got yet, after the reports before.</summary>
    private Task ReportFileChangesAsync()
        => _swappingFiles > 0 || !(OnFileSaved.HasDelegate || OnFileDeleted.HasDelegate)
            ? Task.CompletedTask
            : _fileReports.RunAsync(
                () => _swappingFiles > 0 ? null : CodeFiles.Values,
                file => OnFileSaved.InvokeAsync(file),
                path => OnFileDeleted.InvokeAsync(path),
                (path, e) =>
                {
                    Snackbar.Add(L["Could not save {0}.", path], Severity.Error);
                    Console.WriteLine(e.Message);
                });

    /// <summary>Adds the default main file when it is missing. Another <see cref="MainFile"/> is the host's: no file is made for it.</summary>
    private void EnsureMainComponent()
    {
        if (_mainFile == CoreConstants.MainComponentFilePath && !CodeFiles.ContainsKey(CoreConstants.MainComponentFilePath))
        {
            CodeFiles[CoreConstants.MainComponentFilePath] = new CodeFile
            {
                Path = CoreConstants.MainComponentFilePath,
                Content = DefaultSnippet ?? CoreConstants.MainComponentDefaultFileContent
            };
        }
    }

    private List<string> GetCodeFileNames() => !ShowHiddenFiles
        ? CodeFiles.Where(c => c.Value.Type != CodeFileType.Hidden).Select(c => c.Key).ToList()
        : CodeFiles.Keys.ToList();

    /// <summary>Pulls the current text of every live monaco instance back into the code files.</summary>
    /// <returns>The editors as they were read; null when they could not be read, so the files may lack what was typed.</returns>
    private List<(string DomId, CodeFile File, string Content)> CollectAllEditorContent()
    {
        if (_swappingFiles > 0) return null; // the text is that of the files on their way out

        var editors = LiveEditors();
        foreach (var (_, file, content) in editors ?? [])
        {
            file.Content = content;

            // the tab of a main file that is none: a file with the first character
            if (file.Path == _mainFile && !string.IsNullOrEmpty(content) && CodeFiles.TryAdd(_mainFile, file))
                CodeFileNames = GetCodeFileNames();
        }

        return editors;
    }

    /// <summary>
    /// Puts the files into the live monaco instances: the only way text gets into them. A render does not do it, see
    /// <see cref="CodeEditor.CodeIsStartOnly"/>, so call this after every change that did not come from an editor.
    /// </summary>
    private void ShowFilesInEditors()
    {
        foreach (var (domId, file, content) in LiveEditors() ?? [])
        {
            if (!FileChangeTracker.IsSameText(file, content))
                JsRuntime.InvokeVoid(PlayzorJs.Editor.SetValue, domId, CodeEditor.TextToShow(file));
        }
    }

    /// <summary>The monaco instances that are up, with their file and the text they hold; null when the script did not answer.</summary>
    private List<(string DomId, CodeFile File, string Content)> LiveEditors()
    {
        var editors = new List<(string, CodeFile, string)>();
        if (_disposed) return editors; // another editor may have the ids by now

        Dictionary<string, string> values;
        try
        {
            values = JsRuntime.Invoke<Dictionary<string, string>>(PlayzorJs.Editor.GetValues);
        }
        catch
        {
            return null;
        }

        foreach (var (domId, content) in values ?? new Dictionary<string, string>())
        {
            var file = domId == MobileEditorId ? _activeCodeFile : FileOfTab(_editorDomIds.FirstOrDefault(kv => kv.Value == domId).Key);
            if (file != null)
                editors.Add((domId, file, content));
        }

        return editors;
    }

    #endregion

    #region Compile and preview

    private Task CompileAsync() => CompileFilesAsync(quiet: false);

    /// <summary>Loading belongs to the runs that are not quiet: a quiet one neither sets nor clears it.</summary>
    private async Task CompileFilesAsync(bool quiet)
    {
        await _filesKnown.Task; // ctrl+s works before the start is through
        if (_disposed) return;

        CollectAllEditorContent();
        await EnsureInstalledPackagesAsync();
        await SaveStateAsync();
        if (!quiet)
        {
            Loading = true;
            LoaderText = L["Processing"];
        }

        await Task.Delay(10); // ensure rendering has time to be called
        if (_disposed) return;

        if (CompileHandler != null)
            await CompileOnHostAsync(quiet);
        else
            await CompileInBrowserAsync(quiet);
    }

    /// <summary>Lets <see cref="CompileHandler"/> compile the files as they are; the lines of its diagnostics are the user's.</summary>
    private async Task CompileOnHostAsync(bool quiet)
    {
        // it overtakes a run the user waits for, so it ends that one for them: with its overlay and its errors
        if (Loading) quiet = false;

        if (!quiet)
        {
            // the run this one overtakes may just have taken the overlay away
            Loading = true;
            StateHasChanged();
        }

        CompileToAssemblyResult compilationResult = null;
        var succeeded = false;
        try
        {
            var result = await _hostCompile.RunAsync(CompileHandler, CodeFiles.Values.ToList());
            if (result == null)
                return; // overtaken: the newer run owns the state, the overlay included

            Diagnostics = Sorted(result.Diagnostics);
            succeeded = result.Succeeded;
            compilationResult = new CompileToAssemblyResult { AssemblyBytes = result.Assembly, Diagnostics = result.Diagnostics };
        }
        catch (Exception e)
        {
            ReportCompileFailure(e);
        }

        if (!quiet) Loading = false;
        StateHasChanged();
        PublishDiagnosticMarkers();

        if (succeeded)
        {
            _compiledOnce = true;
            ReloadPreview();
        }

        await FinishCompileAsync(compilationResult, quiet);
    }

    /// <summary>
    /// Compiles with roslyn, here in the browser. The only place that asks for the <see cref="CompilationService"/>,
    /// and never part of another method: a host with a <see cref="CompileHandler"/> does not get here and so does
    /// not need the roslyn assemblies in the browser.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private async Task CompileInBrowserAsync(bool quiet)
    {
        CompileToAssemblyResult compilationResult = null;
        try
        {
            // the preview page needs a route on the main file. On a copy: a save during the compile must not see it
            var files = CodeFiles.Values.Select(f => f.Path != CoreConstants.MainComponentFilePath ? f : new CodeFile
            {
                Path = f.Path,
                Content = MainComponentCodePrefix + f.Content.Replace(MainComponentCodePrefix, "")
            }).ToList();

            compilationResult = await PlayzorServices.Get<CompilationService>(Services).CompileToAssemblyAsync(
                files,
                _installedPackages,
                UpdateLoaderTextAsync);

            Diagnostics = Sorted(compilationResult.Diagnostics);
        }
        catch (Exception e)
        {
            ReportCompileFailure(e);
        }
        finally
        {
            if (!quiet) Loading = false;
            StateHasChanged();
        }

        PublishDiagnosticMarkers();

        if (compilationResult?.AssemblyBytes?.Length > 0)
        {
            // make sure the dll is stored before the preview reloads
            await JsRuntime.InvokeVoidAsync(PlayzorJs.CodeExecution.UpdateUserComponentsDll, compilationResult.AssemblyBytes);
            _compiledOnce = true;
            ReloadPreview();
            _ = VerifyPreviewAsync();
        }

        await FinishCompileAsync(compilationResult, quiet);
    }

    private static List<CompilationDiagnostic> Sorted(IEnumerable<CompilationDiagnostic> diagnostics)
        => diagnostics.OrderByDescending(x => x.Level).ThenBy(x => x.Code).ToList();

    private void ReportCompileFailure(Exception e)
    {
        Console.WriteLine(e.Message);
        Snackbar.Add(L["Error while compiling the code."], Severity.Error);
    }

    /// <summary>Tells the host about the run, with null when it failed, and shows the errors unless it was quiet.</summary>
    private async Task FinishCompileAsync(CompileToAssemblyResult compilationResult, bool quiet)
    {
        if (OnCompiled.HasDelegate)
            await OnCompiled.InvokeAsync(compilationResult);

        if (!quiet && ErrorsCount > 0)
            await ShowErrorsPanelAsync();
    }

    private Task UpdateLoaderTextAsync(string loaderText)
    {
        LoaderText = loaderText;
        StateHasChanged();
        return Task.Delay(10); // ensure rendering has time to be called
    }

    /// <summary>Pushes the compiler diagnostics into the monaco editors as inline squiggles.</summary>
    private void PublishDiagnosticMarkers()
    {
        var byFile = Diagnostics
            .Where(d => !string.IsNullOrEmpty(d.File))
            .GroupBy(d => d.File)
            .ToDictionary(g => g.Key, g => g.ToList());

        foreach (var (path, domId) in _editorDomIds)
        {
            var markers = byFile.TryGetValue(path, out var list)
                ? list.Select(d => new
                {
                    line = d.Line ?? 1,
                    column = 0,
                    endLine = d.Line ?? 1,
                    endColumn = 0,
                    message = $"{d.Code}: {d.Description}",
                    severity = d.Level == CompilationDiagnosticLevel.Error ? "error"
                        : d.Level == CompilationDiagnosticLevel.Warning ? "warning" : "info",
                }).ToArray()
                : Array.Empty<object>();

            JsRuntime.InvokeVoid(PlayzorJs.Editor.SetMarkers, domId, markers);
        }
    }

    /// <summary>Reloads the preview iframe with the current packages and theme.</summary>
    public void ReloadPreview()
    {
        if (!HasPanel(PlayzorPanels.Preview)) return;

        var packageParam = _nuGetEnabled ? JsonConvert.SerializeObject(_installedPackages, CoreConstants.PackageSerializerSettings) : null;
        var target = _compiledOnce ? CompiledPreviewUrl : PreviewUrl;
        // the preview page reads dark/light from its url, so it follows the editor theme on load
        var url = PreviewAddress.Compose(target, packageParam, DarkMode, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        JsRuntime.InvokeVoid(PlayzorJs.Preview.Navigate, PreviewFrameId, url);
    }

    /// <summary>
    /// The compiled component runs in a page the host has to serve, and a missing route just shows
    /// an empty frame. The preview script announces itself on load, so when nothing announces after
    /// a run something about that page is wrong and the editor says which part to check.
    /// </summary>
    private async Task VerifyPreviewAsync()
    {
        var startedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await Task.Delay(PreviewLoadTime);

        bool loaded;
        try
        {
            loaded = await JsRuntime.InvokeAsync<bool>(PlayzorJs.Preview.LoadedSince, startedAt);
        }
        catch
        {
            return; // the editor is gone, nothing to report to
        }

        _previewError = loaded
            ? null
            : string.Format(L["The preview at {0} did not load. The host has to serve that route with the compiled component, reference Playzor.UserComponents and include playzor-preview.js on the page."].Value,
                CompiledPreviewUrl);

        StateHasChanged();
    }

    private async Task ToggleDarkModeAsync()
    {
        DarkMode = !DarkMode;
        await DarkModeChanged.InvokeAsync(DarkMode);
        // the preview is a separate wasm instance and only reads the theme from its url on load
        JsRuntime.InvokeVoid(PlayzorJs.Preview.PushTheme, DarkMode);
    }

    #endregion

    #region Files

    /// <summary>Opens a file as an editor tab and activates it.</summary>
    public async Task OpenFileAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !CodeFiles.ContainsKey(path)) return;

        await OpenTabAsync(path);
        await SaveStateAsync(false);
    }

    private async Task OpenTabAsync(string path)
    {
        if (!CodeFiles.TryGetValue(path, out var file)) return;

        Activate(file);

        if (path != _mainFile && !_openFiles.Contains(path))
        {
            _openFiles.Add(path);
            StateHasChanged();
            await Task.Delay(60); // let blazor render + observer pick up the panel
        }

        if (_dock != null)
            await _dock.ActivatePanelAsync(EditorPanelId(path), highlight: true);
    }

    /// <summary>Makes a file the active one, which the editor of small screens shows in place of the one before.</summary>
    private void Activate(CodeFile file)
    {
        CollectAllEditorContent();
        _activeCodeFile = file;
        ShowFilesInEditors();
    }

    private void OpenFileMobile(string path)
    {
        if (FileOfTab(path) is { } file)
            Activate(file);
    }

    private async Task HandleCreateFileAsync(string path)
    {
        AddCodeFile(CodeFile.Create(path));
        CodeFileNames = GetCodeFileNames();
        await OpenFileAsync(path);
    }

    private async Task HandleCreateFromTemplateAsync(CodeFile file)
    {
        AddCodeFile(file.Content == null ? CodeFile.Create(file.Path) : file);
        CodeFileNames = GetCodeFileNames();
        await OpenFileAsync(file.Path);
    }

    private async Task HandleRenameFileAsync((string OldPath, string NewPath) rename)
    {
        if (rename.OldPath == _mainFile) return;
        if (!CodeFiles.TryGetValue(rename.OldPath, out var oldFile)) return;

        // the tree refuses the name of a file that is there, and cannot know the text typed into the empty tab of a
        // main file that is none: collecting it makes it a file, which the rename must not overwrite
        var free = !CodeFiles.ContainsKey(rename.NewPath);
        CollectAllEditorContent();
        if (free && CodeFiles.ContainsKey(rename.NewPath))
        {
            Snackbar.Add(L["File '{0}' already exists.", rename.NewPath], Severity.Error);
            return;
        }

        CodeFiles.Remove(rename.OldPath);
        _editorDomIds.Remove(rename.OldPath); // see HandleDeleteFileAsync
        CodeFiles[rename.NewPath] = new CodeFile { Path = rename.NewPath, Content = oldFile.Content };

        // close the old panel (tombstone) and open the renamed file
        var idx = _openFiles.IndexOf(rename.OldPath);
        if (idx >= 0) _openFiles[idx] = null;
        if (_activeCodeFile?.Path == rename.OldPath) _activeCodeFile = CodeFiles[rename.NewPath];
        ShowFilesInEditors(); // the new name may be that of an open file

        CodeFileNames = GetCodeFileNames();
        StateHasChanged();
        await Task.Delay(60);
        await OpenFileAsync(rename.NewPath);
        await SaveStateAsync();
    }

    private async Task HandleDeleteFileAsync(string path)
    {
        if (path == _mainFile) return;

        CodeFiles.Remove(path);
        // a new file of this name gets an id of its own, so the text of the old editor cannot reach it
        _editorDomIds.Remove(path);
        var idx = _openFiles.IndexOf(path);
        if (idx >= 0) _openFiles[idx] = null;
        if (_activeCodeFile?.Path == path) Activate(MainOrBlank);

        CodeFileNames = GetCodeFileNames();
        await SaveStateAsync();
    }

    private CodeFile AddCodeFile(CodeFile codeFile)
    {
        // a main file that was none has its tab already: what was typed there is the file, and an empty tab shows the new one
        if (codeFile.Path == _mainFile)
            CollectAllEditorContent();
        if (CodeFiles.TryAdd(codeFile.Path, codeFile) && codeFile.Path == _mainFile)
            ShowFilesInEditors();
        CodeFileNames = GetCodeFileNames();
        _ = SaveStateAsync();
        return codeFile;
    }

    /// <summary>Disposes all dynamic editor panels and clears tombstones (before a full content swap).</summary>
    private async Task ResetOpenEditorsAsync()
    {
        if (_openFiles.Count == 0) return;
        _openFiles.Clear();
        // the main file keeps its editor; ids are not used twice, an old editor may live a moment longer
        foreach (var path in _editorDomIds.Keys.Where(p => p != _mainFile).ToList())
            _editorDomIds.Remove(path);
        StateHasChanged();
        await Task.Delay(60); // let dispose-signals reach the dock before new content renders
        WatchLayout(); // it was not the user who closed these tabs
    }

    private async Task OpenDiagnosticAsync(CompilationDiagnostic diagnostic)
    {
        if (string.IsNullOrEmpty(diagnostic?.File)) return;

        await OpenFileAsync(diagnostic.File);
        await Task.Delay(100);
        if (diagnostic.Line.HasValue)
            await JsRuntime.InvokeVoidAsync(PlayzorJs.Editor.SetSelection, EditorDomId(diagnostic.File), diagnostic.Line.Value);
    }

    #endregion

    #region Tool bar actions

    private async Task RequestSaveAsync()
    {
        CollectAllEditorContent();
        var files = CodeFiles.Values.ToList();

        // a registered store saves on its own, otherwise the host answers through the event
        if (Store != null && !OnSaveRequested.HasDelegate)
        {
            try
            {
                SnippetId = await Store.SaveAsync(files);
                await SnippetIdChanged.InvokeAsync(SnippetId);
                Snackbar.Add($"{L["Snippet saved"]}: {SnippetId}", Severity.Success);
            }
            catch (Exception e)
            {
                Snackbar.Add(L["Could not save the snippet."], Severity.Error);
                Console.WriteLine(e.Message);
            }

            return;
        }

        await OnSaveRequested.InvokeAsync(files);
    }

    private async Task RequestEmbedAsync()
    {
        CollectAllEditorContent();
        await OnEmbedRequested.InvokeAsync(CodeFiles.Values.ToList());
    }

    private async Task DownloadAsync()
    {
        CollectAllEditorContent();
        var fileName = await DialogService.PromptAsync(L["Download"], L["Enter file name"], $"playzor_{Guid.NewGuid().ToFormattedId()}.zip",
            icon: Icons.Material.Filled.Archive, canConfirm: s => !string.IsNullOrEmpty(s));
        if (string.IsNullOrEmpty(fileName)) return;

        var stream = CodeFiles.Values.ToZipArchive();
        await JsRuntime.InvokeVoidAsync("MudBlazorExtensions.downloadFile", new
        {
            Url = await FileService.CreateDataUrlAsync(stream.ToArray(), "application/zip", true),
            FileName = fileName,
            MimeType = "application/zip"
        });
    }

    private async Task UploadAsync()
    {
        var parameters = new DialogParameters
        {
            { nameof(MudExMessageDialog.Buttons), MudExDialogResultAction.OkCancel(L["Upload"]) },
            { nameof(MudExMessageDialog.Icon), Icons.Material.Filled.FileUpload }
        };

        var res = await DialogService.ShowComponentInDialogAsync<MudExUploadEdit<UploadableFile>>(L["Upload"],
            L["Upload content files as zip or separate"],
            uploadEdit =>
            {
                uploadEdit.MinHeight = 250;
                uploadEdit.MaxHeight = 250;
                uploadEdit.ExternalProviderRendering = ExternalProviderRendering.ActionButtonsNewLine;
                uploadEdit.ItemIsVisibleFunc = f => CodeFilesHelper.IsUploadable(f.FileName)
                                                    && (ShowHiddenFiles || new CodeFile { Path = f.FileName }.Type != CodeFileType.Hidden);
                uploadEdit.Style = MudExStyleBuilder.Default.WithMarginBottom(20, CssUnit.Pixels).WithHeight(400, CssUnit.Pixels).WithOverflow("auto").Style;
                uploadEdit.AutoExtractArchive = true;
                uploadEdit.Extensions = CodeFilesHelper.UploadExtensions.ToArray();
            }, parameters, options =>
            {
                options.Resizeable = true;
                options.FullWidth = true;
                options.MaxWidth = MaxWidth.Medium;
            });

        if (res.DialogResult.Canceled) return;

        await TakeUploadAsync(res.Component.UploadRequests);
    }

    /// <summary>
    /// Replaces the session with the uploaded files the editor can hold and names the others. With none left the
    /// session stays.
    /// </summary>
    internal async Task TakeUploadAsync(IEnumerable<UploadableFile> uploads)
    {
        var files = new Dictionary<string, CodeFile>();
        var skipped = new List<string>();
        foreach (var upload in uploads.Where(f => f.FileName?.EndsWith('/') != true)) // a zip also lists its folders
        {
            var path = upload.FileName?.Replace('\\', '/');
            if (!CodeFilesHelper.IsUploadable(path) || !files.TryAdd(path, new CodeFile { Path = path, Content = Encoding.UTF8.GetString(upload.Data) }))
                skipped.Add(upload.FileName);
        }

        if (skipped.Count > 0)
        {
            var names = string.Join(", ", skipped.Take(MaxSkippedFilesInMessage));
            if (skipped.Count > MaxSkippedFilesInMessage)
                names += $", … (+{skipped.Count - MaxSkippedFilesInMessage})";
            Snackbar.Add(L["Not uploaded, because not supported or there twice: {0}", names], Severity.Warning);
        }

        if (files.Count == 0) return;

        if (await ReplaceSessionAsync(files.Values))
            await SaveStateAsync();
    }

    private async Task ShowSamplesAsync()
    {
        var buttons = MudExDialogResultAction.OkCancel(L["Open sample"]);
        buttons.Last().Color = Color.Primary;

        var res = await DialogService.ShowComponentInDialogAsync<MudExList<string>>(L["Samples"], L["Select sample to open"],
            list =>
            {
                list.Style = MudExStyleBuilder.Default.WithMaxHeight(85, CssUnit.ViewportHeight).WithOverflow("auto").Style;
                list.MultiSelection = false;
                list.ItemCollection = AvailableSamples.Select(s => s.Replace("_", " ")).ToArray();
                list.Clickable = true;
                list.SearchBox = true;
                list.SearchBoxVariant = Variant.Outlined;
                list.OnDoubleClick = EventCallback.Factory.Create<ListItemClickEventArgs<string>>(this, args => SelectSampleAsync(args.ItemValue));
                list.SearchBoxBackgroundColor = "var(--mud-palette-surface)";
            }, dlg =>
            {
                dlg.Icon = Icons.Material.Filled.Folder;
                dlg.Buttons = buttons;
            }, SamplesDialogOptions());

        var value = res.Component.SelectedValue;
        if (!res.DialogResult.Canceled && !string.IsNullOrEmpty(value))
            await SelectSampleAsync(value);
    }

    /// <summary>The store to use: the parameter wins over a registered one.</summary>
    private IPlayzorSnippetStore Store => SnippetStore ?? _resolvedStore;

    /// <summary>Samples offered by the button: the parameter wins, otherwise the store is asked.</summary>
    private IEnumerable<string> AvailableSamples => Samples?.Any() == true ? Samples : _storeSamples;

    private async Task SelectSampleAsync(string sample)
    {
        var name = sample?.Replace(" ", "_");
        if (string.IsNullOrEmpty(name)) return;

        // a registered store loads on its own, otherwise the host answers through the event
        if (Store != null && Samples?.Any() != true)
        {
            try
            {
                if (await ReplaceSessionAsync(await Store.LoadSampleAsync(name)))
                    await CompileAsync();
            }
            catch (Exception e)
            {
                Snackbar.Add(L["Could not load the sample."], Severity.Error);
                Console.WriteLine(e.Message);
            }
        }

        await OnSampleSelected.InvokeAsync(name);
    }

    private static DialogOptionsEx SamplesDialogOptions() => new()
    {
        CloseButton = true,
        BackdropClick = true,
        DragMode = MudDialogDragMode.Simple,
        Position = DialogPosition.CenterLeft,
        Animations = new[] { AnimationType.FadeIn, AnimationType.SlideIn },
        AnimationDuration = TimeSpan.FromMilliseconds(500),
        DisablePositionMargin = true,
        MaxWidth = MaxWidth.Small,
        FullHeight = true,
        Resizeable = true
    };

    #endregion

    #region Packages

    /// <summary>Both nuget buttons end up here — see <see cref="PackagesInDialog"/>.</summary>
    private Task EditPackagesAsync(bool fromBottom = false)
        => PackagesInDialog || !HasPanel(PlayzorPanels.Packages)
            ? EditPackageReferencesAsync(fromBottom)
            : ShowPackagesPanelAsync();

    private async Task EditPackageReferencesAsync(bool fromBottom)
    {
        if (!_nuGetEnabled) return;

        _installedPackages = await GetInstalledAsync();
        _packagesKnown = true;
        var dialog = await DialogService.ShowComponentInDialogAsync<PackageReferences>(L["Manage Nuget packages"], "",
            cmp => cmp.InstalledPackages = _installedPackages,
            new DialogParameters { { nameof(MudExMessageDialog.Icon), MudExIcons.Custom.Brands.ColorFull.Nuget } },
            (fromBottom ? DialogOptionsEx.SlideInFromBottom : DialogOptionsEx.SlideInFromTop).SetProperties(o =>
            {
                o.Resizeable = true;
                o.FullHeight = true;
                o.FullWidth = true;
                o.MaxWidth = MaxWidth.ExtraLarge;
                o.MaxHeight = MaxHeight.Medium;
            }));

        SetPackages(dialog.Component.SelectedPackages);
    }

    /// <summary>
    /// The packages panel has no ok button, so every install and uninstall is written through right
    /// away. The compiler picks the file up on the next run.
    /// </summary>
    private async Task HandlePackagesChangedAsync(NugetPackage[] packages)
    {
        if (!PackagesPanelMayWrite) return;

        SetPackages(packages ?? Array.Empty<NugetPackage>());
        await SaveStateAsync(false);
        StateHasChanged();
    }

    private void SetPackages(NugetPackage[] packages)
    {
        CollectAllEditorContent();
        _installedPackages = packages;
        EnsureReferenceFile().Content = JsonConvert.SerializeObject(_installedPackages, CoreConstants.PackageSerializerSettings);
        ShowFilesInEditors(); // the reference file may be open
    }

    /// <summary>
    /// A compile with a stale package list fails on every snippet that references one, and the list
    /// can be stale: a host may trigger the compile right after handing new files over, before the
    /// component got to process them. Costs nothing while the list already covers the file.
    /// </summary>
    private async Task EnsureInstalledPackagesAsync()
    {
        if (!_nuGetEnabled) return;

        try
        {
            var wanted = JsonConvert.DeserializeObject<List<NugetPackage>>(EnsureReferenceFile().Content);
            if (wanted?.Any(w => _installedPackages.All(p => p.Id != w.Id)) != true)
                return;

            _installedPackages = await GetInstalledAsync();
            _packagesKnown = true;
        }
        catch
        {
            // a broken reference file is the compiler's problem to report, not ours
        }
    }

    /// <summary>The reference file, added when the session has none; null without NuGet.</summary>
    private CodeFile EnsureReferenceFile()
        => !_nuGetEnabled ? null : CodeFiles.Values.FirstOrDefault(c => c.Path == CoreConstants.PackageRef)
           ?? AddCodeFile(new CodeFile
           {
               Path = CoreConstants.PackageRef,
               Content = JsonConvert.SerializeObject(DefaultPackages ?? CoreConstants.DefaultPackages, CoreConstants.PackageSerializerSettings)
           });

    private async Task<NugetPackage[]> GetInstalledAsync()
    {
        if (!_nuGetEnabled) return [];

        var refFile = EnsureReferenceFile();
        var tasks = JsonConvert.DeserializeObject<List<NugetPackage>>(refFile.Content)
            .Select(x => _packageSearch.SearchForPackagesAsync(x.Id, 1));
        var results = await Task.WhenAll(tasks);
        return results.SelectMany(r => r.Data).ToArray();
    }

    /// <summary>
    /// The lookup of the start, which a failing or timed out package search must not end: the user is told, and the
    /// packages come back as the reference file names them, so none counts as uninstalled. Null when the file
    /// cannot be read. Every other caller of <see cref="GetInstalledAsync"/> gets its exception.
    /// </summary>
    private async Task<NugetPackage[]> GetInstalledForStartAsync()
    {
        if (!_nuGetEnabled) return [];

        var references = EnsureReferenceFile().Content;
        try
        {
            return await GetInstalledAsync();
        }
        catch (Exception e)
        {
            Console.WriteLine(e.Message);
            if (!_disposed)
                Snackbar.Add(L["Could not look up the NuGet packages."], Severity.Warning);

            try
            {
                return JsonConvert.DeserializeObject<NugetPackage[]>(references).Where(p => p?.Id != null).ToArray();
            }
            catch
            {
                return null;
            }
        }
    }

    private static string TrimmedPackageText(NugetPackage package, int maxChars = 35)
    {
        var text = $"{package.Id} {package.Version}";
        return text.Length > maxChars ? text.Substring(0, maxChars - 3) + "..." : text;
    }

    #endregion

    #region Dock panels

    private static readonly Dictionary<string, (string Title, string Direction, PlayzorPanels Panel)> StaticPanels = new()
    {
        ["files"] = ("Files", "left", PlayzorPanels.Files),
        ["preview"] = ("Preview", "right", PlayzorPanels.Preview),
        ["errors"] = ("Errors", "below", PlayzorPanels.Errors),
        ["console"] = ("Console", "below", PlayzorPanels.Console),
        ["packages"] = ("Packages", "below", PlayzorPanels.Packages),
    };

    /// <summary>Panels that share the bottom stack with the errors panel.</summary>
    private static bool StacksWithErrors(string id) => id is "console" or "packages";

    private IEnumerable<KeyValuePair<string, (string Title, string Direction, PlayzorPanels Panel)>> AvailablePanels
        => StaticPanels.Where(p => HasPanel(p.Value.Panel));

    /// <summary>Panel ids dockview currently holds — refreshed when the panels menu opens.</summary>
    private HashSet<string> _openPanels = new();

    private bool IsPanelOpen(string id) => _openPanels.Contains(id);

    private async Task RefreshOpenPanelsAsync()
    {
        if (_dock == null) return;
        try
        {
            var ids = await _dock.GetPanelIdsAsync();
            _openPanels = ids?.ToHashSet() ?? new HashSet<string>();
            StateHasChanged();
        }
        catch
        {
            // dock not ready yet
        }
    }

    private async Task TogglePanelAsync(string id)
    {
        if (_dock == null || !StaticPanels.TryGetValue(id, out var meta)) return;

        if (_openPanels.Contains(id))
        {
            await _dock.RemovePanelAsync(id);
        }
        else
        {
            await _dock.AddPanelAsync(JsonConvert.SerializeObject(new
            {
                id,
                title = L[meta.Title].Value,
                direction = meta.Direction,
                stackWith = StacksWithErrors(id) && HasPanel(PlayzorPanels.Errors) ? "errors" : null,
                canClose = id != "preview",
                canPopout = true,
            }));
            await _dock.ActivatePanelAsync(id, highlight: true);
        }

        await RefreshOpenPanelsAsync();
    }

    private async Task PopoutPanelAsync(string id)
    {
        if (_dock == null) return;
        if (!_openPanels.Contains(id)) await TogglePanelAsync(id);

        var ok = await _dock.PopoutPanelAsync(id, PopoutUrl);
        if (!ok)
            Snackbar.Add(L["Could not open a window — check your popup blocker."], Severity.Warning);
    }

    private Task ShowErrorsPanelAsync() => ShowPanelAsync("errors", PlayzorPanels.Errors);

    private Task ShowPackagesPanelAsync() => ShowPanelAsync("packages", PlayzorPanels.Packages);

    /// <summary>Brings a panel to the front, opening it when the user closed it before.</summary>
    private async Task ShowPanelAsync(string id, PlayzorPanels panel)
    {
        if (_dock == null || !HasPanel(panel)) return;
        await RefreshOpenPanelsAsync();
        if (!_openPanels.Contains(id)) await TogglePanelAsync(id);
        else await _dock.ActivatePanelAsync(id, highlight: true);
    }

    private void HandlePanelRemoved(string panelId)
    {
        // a layout restore tears every panel down before rebuilding — those removals are
        // not the user closing a file, so they must not tombstone the open files
        if (_restoringLayout) return;
        if (panelId?.StartsWith("ed:") != true) return; // the layout without it is stored by HandleLayoutChangedAsync

        var path = panelId[3..];
        var idx = _openFiles.IndexOf(path);
        if (idx >= 0)
        {
            _openFiles[idx] = null; // tombstone — component dispose signals removePanelById (idempotent here)
            CollectAllEditorContent();
            _ = SaveStateAsync(false);
            StateHasChanged();
        }
    }

    private void HandlePanelMoved(DockviewMovePanelEvent e) => EnsureEditorAlive(e?.PanelId);

    private void HandleActivePanelChanged(string panelId)
    {
        if (panelId?.StartsWith("ed:") == true && FileOfTab(panelId[3..]) is { } file)
            Activate(file);
        EnsureEditorAlive(panelId);
    }

    /// <summary>
    /// Monaco is created on the first render of a <see cref="CodeEditor"/> and never again, so an
    /// editor whose dom did not survive a move between panels or windows would stay empty for good.
    /// </summary>
    private void EnsureEditorAlive(string panelId)
    {
        if (panelId?.StartsWith("ed:") != true) return;
        try { JsRuntime.InvokeVoid(PlayzorJs.Editor.Ensure, EditorDomId(panelId[3..])); }
        catch { /* the script may not be up yet, the first render creates the editor anyway */ }
    }

    #endregion

    #region Layouts

    private Dictionary<string, string> _namedLayouts = new();
    private bool _restoringLayout;

    /// <summary>Has a dock that was just created report its layout, as soon as its script is up.</summary>
    private async Task WatchNewDockAsync(MudExDockLayout dock)
    {
        if (dock == null) return;
        await dock.WaitReferenceCreatedAsync();
        if (ReferenceEquals(dock, _dock))
            WatchLayout();
    }

    /// <summary>
    /// Has the dock report its layout to <see cref="HandleLayoutChangedAsync"/> after every change from here on. What
    /// changed until now is not reported any more, so this also ends a change that is not the user's.
    /// </summary>
    private void WatchLayout()
    {
        if (_disposed || _dock?.JsReference == null) return;
        try
        {
            _dotNetRef ??= DotNetObjectReference.Create(this);
            JsRuntime.InvokeVoid(PlayzorJs.Dock.Watch, DockId, _dock.JsReference, _dotNetRef);
        }
        catch
        {
            // layout persistence is best effort
        }
    }

    /// <summary>Called by the script of the editor when the user has changed the layout of the dock.</summary>
    [JSInvokable]
    public async Task HandleLayoutChangedAsync(string layoutJson)
    {
        if (_disposed || _restoringLayout || !DockLayoutJson.IsComplete(layoutJson)) return;
        try
        {
            await StoreLayoutAsync(layoutJson);
        }
        catch
        {
            // layout persistence is best effort
        }
    }

    /// <summary>The layout of the dock right now; null when there is none to store.</summary>
    private async Task<string> ReadLayoutAsync()
    {
        if (_dock == null || _restoringLayout) return null;
        try
        {
            var json = await _dock.SaveLayoutAsync();
            return DockLayoutJson.IsComplete(json) ? json : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Stores a layout of the dock: with the session as it is, and for <see cref="RememberLayout"/> without its files.</summary>
    private async Task StoreLayoutAsync(string json)
    {
        await StoreSessionLayoutAsync(json);
        await StoreRememberedLayoutAsync(json);
    }

    /// <summary>The only place that writes the layout of the session.</summary>
    /// <returns>False when it is not to be stored: the session on screen is not the stored one, or a closed panel would never come back.</returns>
    private async Task<bool> StoreSessionLayoutAsync(string json)
    {
        if (!PersistState || !_sessionStored || HasPanelClosedForGood(json)) return false;

        await Storage.SetItemAsStringAsync(_keys.Layout, json);
        // the two are read together: a tab without its file or a file without its tab would be a dead one
        await Storage.SetItemAsync(_keys.OpenFiles, _openFiles.Where(f => f != null).ToList());
        return true;
    }

    /// <summary>The main tab in a remembered layout, whatever the main file of the session is called.</summary>
    private const string RememberedMainPanelId = "ed:main";

    /// <summary>For sessions with other files: without the tabs of files, and the main tab without the name of its file.</summary>
    private async Task StoreRememberedLayoutAsync(string json)
    {
        if (RememberLayout && WithShownPanels(json, [], needsMainTab: true) is { } shown && !HasPanelClosedForGood(shown)
            && DockLayoutJson.Rename(shown, MainEditorPanelId, RememberedMainPanelId, title: null) is { } remembered)
            await Storage.SetItemAsStringAsync(_keys.RememberedLayout, remembered);
    }

    /// <summary>The layout <see cref="RememberLayout"/> stored, for the main file of this session; null when there is none to use.</summary>
    private async Task<string> ReadRememberedLayoutAsync()
    {
        try
        {
            var remembered = DockLayoutJson.Rename(await Storage.GetItemAsStringAsync(_keys.RememberedLayout), RememberedMainPanelId, MainEditorPanelId, FileTitle(_mainFile));
            return WithShownPanels(remembered, [], needsMainTab: true) is { } shown && !HasPanelClosedForGood(shown) ? shown : null;
        }
        catch
        {
            return null; // no storage: start as without it
        }
    }

    /// <summary>The layout the editor starts with when it has none in storage.</summary>
    private string FirstLayout() => HostLayout([]) ?? BuildDefaultLayoutJson();

    /// <summary><see cref="InitialLayoutJson"/>, which needs no main tab. One that cannot be read goes to the dock as it is: it arranges the panels itself then.</summary>
    private string HostLayout(IReadOnlyCollection<string> openFiles) =>
        DockLayoutJson.PanelIds(InitialLayoutJson) == null ? InitialLayoutJson : WithShownPanels(InitialLayoutJson, openFiles);

    /// <summary>
    /// A layout, wherever it comes from, without what the dock could fill with nothing: the panels of the editor that
    /// this one does not show (<see cref="Panels"/>, no NuGet) and the tabs of files that are not open. A panel that is
    /// missing was closed, the panels menu has it. What else is there is a panel of the host (ChildContent) and stays.
    /// </summary>
    /// <returns>Null when the layout cannot be read, when nothing is left of it, or when it lacks a main tab it needs.</returns>
    private string WithShownPanels(string layoutJson, IReadOnlyCollection<string> openFiles, bool needsMainTab = false)
    {
        var shown = DockLayoutJson.Without(layoutJson, id => id.StartsWith("ed:")
            ? id != MainEditorPanelId && !openFiles.Contains(id[3..])
            : StaticPanels.TryGetValue(id, out var own) && !HasPanel(own.Panel));
        return needsMainTab && !(DockLayoutJson.IsComplete(shown) && DockLayoutJson.PanelIds(shown).Contains(MainEditorPanelId)) ? null : shown;
    }

    /// <summary>
    /// A closed panel comes back from the panels menu or from the reset in the layout menu. An editor that has neither
    /// keeps no layout with a panel closed: it would be closed at every start (packages: opened on demand).
    /// </summary>
    private bool HasPanelClosedForGood(string layoutJson) =>
        !HasButton(PlayzorToolButtons.Panels) && !HasButton(PlayzorToolButtons.Layout)
        && AvailablePanels.Any(p => p.Value.Panel != PlayzorPanels.Packages && DockLayoutJson.PanelIds(layoutJson)?.Contains(p.Key) != true);

    private async Task LoadNamedLayoutsAsync()
    {
        try
        {
            _namedLayouts = await Storage.GetItemAsync<Dictionary<string, string>>(_keys.NamedLayouts) ?? new Dictionary<string, string>();
        }
        catch
        {
            _namedLayouts = new Dictionary<string, string>();
        }
    }

    private async Task SaveNamedLayoutAsync()
    {
        if (_dock == null) return;

        var name = await DialogService.PromptAsync(L["Save layout"], L["Name for this layout"], string.Empty,
            icon: Icons.Material.Outlined.Bookmark, canConfirm: s => !string.IsNullOrWhiteSpace(s));
        if (string.IsNullOrWhiteSpace(name)) return;

        var json = await _dock.SaveLayoutAsync();
        if (string.IsNullOrWhiteSpace(json) || json == "{}") return;

        _namedLayouts[name.Trim()] = json;
        await Storage.SetItemAsync(_keys.NamedLayouts, _namedLayouts);
        Snackbar.Add($"{L["Layout saved"]}: {name}", Severity.Success);
    }

    private async Task ApplyNamedLayoutAsync(string name)
    {
        if (!_namedLayouts.TryGetValue(name, out var json)) return;

        if (WithShownPanels(json, _openFiles, needsMainTab: true) is { } shown)
            await ApplyLayoutAsync(shown);
        else
            Snackbar.Add(L["This layout does not fit the files on screen."], Severity.Warning);
    }

    private async Task ApplyLayoutAsync(string json, bool persist = true)
    {
        if (_dock == null || string.IsNullOrWhiteSpace(json)) return;

        _restoringLayout = true;
        try
        {
            await _dock.RestoreLayoutAsync(json);
            await Task.Delay(100); // let the teardown events pass while the guard is up
            WatchLayout(); // and drop the report of them
        }
        finally
        {
            _restoringLayout = false;
        }

        if (persist) await StoreLayoutAsync(json);
        await RefreshOpenPanelsAsync();
    }

    private async Task DeleteNamedLayoutAsync(string name)
    {
        if (!_namedLayouts.Remove(name)) return;
        await Storage.SetItemAsync(_keys.NamedLayouts, _namedLayouts);
        StateHasChanged();
    }

    /// <summary>Puts the panels back to the layout the editor starts with, without reloading the page.</summary>
    public async Task ResetLayoutAsync()
    {
        if (PersistState && _sessionStored) // else they are those of an offered session
        {
            await Storage.RemoveItemAsync(_keys.Layout);
            await Storage.RemoveItemAsync(_keys.OpenFiles);
        }

        if (RememberLayout)
            await Storage.RemoveItemAsync(_keys.RememberedLayout);

        CollectAllEditorContent();
        // extra editor tabs have to go before the restore: the default layout has no panel for them
        await ResetOpenEditorsAsync();
        await ApplyLayoutAsync(FirstLayout(), persist: false);
    }

    /// <summary>
    /// Files and editor side by side, errors/console under them, preview full height on the right.
    /// Written out as a dockview layout instead of relying on the declarative panel order, because
    /// that order can only place panels relative to the whole grid — never below a single panel.
    /// dockview flips the orientation per level (root horizontal, its branches vertical, …) and
    /// scales the sizes to the container, so they are ratios rather than pixels.
    /// </summary>
    private string BuildDefaultLayoutJson()
    {
        object Leaf(string groupId, int size, params string[] views) => new
        {
            type = "leaf",
            size,
            data = new { id = groupId, views, activeView = views[0] }
        };

        object Branch(int size, params object[] children) => new { type = "branch", size, data = children };

        object Panel(string id, string title) => new { id, title, renderer = "always" };

        var panels = new Dictionary<string, object>
        {
            [MainEditorPanelId] = Panel(MainEditorPanelId, FileTitle(_mainFile))
        };

        var bottomViews = new List<string>();
        if (HasPanel(PlayzorPanels.Errors)) bottomViews.Add("errors");
        if (HasPanel(PlayzorPanels.Console)) bottomViews.Add("console");

        var topRow = new List<object>();
        if (HasPanel(PlayzorPanels.Files))
        {
            topRow.Add(Leaf("2", 250, "files"));
            panels["files"] = Panel("files", L["Files"].Value);
        }
        topRow.Add(Leaf("1", 570, MainEditorPanelId));

        var leftColumn = new List<object> { Branch(500, topRow.ToArray()) };
        if (bottomViews.Any())
        {
            leftColumn.Add(Leaf("3", 300, bottomViews.ToArray()));
            foreach (var view in bottomViews)
                panels[view] = Panel(view, L[view == "errors" ? "Errors" : "Console"].Value);
        }

        var root = new List<object> { Branch(820, leftColumn.ToArray()) };
        if (HasPanel(PlayzorPanels.Preview))
        {
            root.Add(Leaf("4", 580, "preview"));
            panels["preview"] = Panel("preview", L["Preview"].Value);
        }

        return JsonConvert.SerializeObject(new
        {
            grid = new { width = 1400, height = 800, orientation = "HORIZONTAL", root = Branch(800, root.ToArray()) },
            panels,
            activeGroup = "1",
        });
    }

    #endregion
}
