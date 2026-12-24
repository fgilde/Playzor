using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using NUnit.Framework;
using Playzor.Blazor.Editor.Components;
using Playzor.Blazor.Editor.Core;
using Playzor.Compiler;
using Playzor.Core;
using Playzor.Core.Api;

namespace Playzor.Tests;

/// <summary>
/// The editor starts with its real markup while everything it asks answers late: what it shows, what the session
/// holds and what the host is said to have must be the same files in the end.
/// </summary>
[TestFixture]
public class PlayzorEditorStartTests
{
    private const string Main = CoreConstants.MainComponentFilePath;
    private const string Packages = CoreConstants.PackageRef;
    private const string Mine = "<h1>MINE</h1>";
    private const string SomePackage = "[{\"id\":\"Some.Package\",\"version\":\"1.0.0\"}]";
    private const string Floating = "[{\"id\":\"Some.Package\",\"version\":\"1.*\"}]";

    public enum Source { Files, StoredRestored, StoredOffered, DefaultSnippet }

    /// <summary>What <c>OnInitializedAsync</c> waits for, in this order.</summary>
    public enum Step { SampleNames, StoredFiles, StoredTabs, StoredLayout, PackageSearch, Done }

    /// <summary>How the package search of the start ends.</summary>
    public enum Search { Answers, Throws, TimesOut }

    private static CodeFile F(string path, string content) => new() { Path = path, Content = content };

    private sealed class SlowStart : IPlayzorSnippetStore, IPlayzorApi, IAsyncDisposable
    {
        private readonly Dictionary<Step, TaskCompletionSource> _steps = Enum.GetValues<Step>().ToDictionary(s => s, _ => new TaskCompletionSource());
        private readonly TaskCompletionSource _searchAsked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ScriptRecorder _js = new();
        private readonly string _domId;

        public List<string> Events { get; } = [];
        public bool SearchAsked => _searchAsked.Task.IsCompleted;

        /// <summary>Set: every package search from now on fails with it.</summary>
        public Exception SearchFails { get; set; }

        /// <summary>The reference file of the sample the store has.</summary>
        public string SamplePackages { get; set; } = "[]";
        public Dictionary<string, string> Storage { get; } = [];
        public EditorHost Host { get; private set; }
        public string Shown => Host.Monaco.GetValueOrDefault(_domId);
        public string Created => (string)Host.Js.Calls.First(c => c.Name == PlayzorJs.Editor.Create && (string)c.Args[0] == _domId).Args[1];
        public int Creations => Host.Js.Calls.Count(c => c.Name == PlayzorJs.Editor.Create && (string)c.Args[0] == _domId);

        /// <summary>The script calls that put text into the editor on screen.</summary>
        public IEnumerable<string> TextSet => Host.Js.Calls
            .Where(c => c.Name is PlayzorJs.Editor.SetValue or PlayzorJs.Editor.SetPendingValue && (string)c.Args[0] == _domId)
            .Select(c => $"{c.Name} {c.Args[1]}");

        public IEnumerable<Severity> Told => Host.Snackbar.ShownSnackbars.Select(s => s.Severity);
        public string FileContent(string path) => Host.Editor.GetFiles().Single(f => f.Path == path).Content;
        public IEnumerable<string> Installed => ((NugetPackage[])typeof(PlayzorEditor)
            .GetField("_installedPackages", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(Host.Editor)!).Select(p => p.Id);

        private SlowStart(Breakpoint screen) => _domId = screen == Breakpoint.Xs ? "playzor-editor-mobile" : "playzor-editor-ed-1";

        public static async Task<SlowStart> BeginAsync(Source source, Breakpoint screen, Dictionary<string, object> more = null, bool nuGet = true)
        {
            var start = new SlowStart(screen);
            if (source is Source.StoredRestored or Source.StoredOffered)
                start.Storage[PlayzorStorageKeys.Default.Code] = JsonSerializer.Serialize(new[] { F(Main, Mine), F(Packages, SomePackage) }.ToDictionary(f => f.Path));
            start._js.Slow["localStorage.getItem"] = async args =>
            {
                var key = (string)args[0];
                await start._steps[key == PlayzorStorageKeys.Default.Code ? Step.StoredFiles : key == PlayzorStorageKeys.Default.OpenFiles ? Step.StoredTabs : Step.StoredLayout].Task;
                return start.Storage.GetValueOrDefault(key);
            };
            start._js.Answers["localStorage.setItem"] = args =>
            {
                start.Storage[(string)args[0]] = (string)args[1];
                return null;
            };

            var parameters = new Dictionary<string, object>
            {
                [nameof(PlayzorEditor.Files)] = source == Source.Files ? new[] { F(Main, Mine), F(Packages, SomePackage) } : null,
                [nameof(PlayzorEditor.PersistState)] = source != Source.Files,
                [nameof(PlayzorEditor.AutoRestoreState)] = source == Source.StoredRestored,
                [nameof(PlayzorEditor.DefaultSnippet)] = source == Source.DefaultSnippet ? Mine : "<h1>default</h1>",
                [nameof(PlayzorEditor.DefaultPackages)] = new[] { new NugetPackage { Id = "Some.Package", Version = "1.0.0" } },
                [nameof(PlayzorEditor.OnFileSaved)] = EventCallback.Factory.Create<CodeFile>(start, f => start.Events.Add($"saved {f.Path}={f.Content}")),
                [nameof(PlayzorEditor.OnFileDeleted)] = EventCallback.Factory.Create<string>(start, p => start.Events.Add($"deleted {p}")),
            };
            foreach (var (name, value) in more ?? [])
                parameters[name] = value;
            start.Host = await EditorHost.CreateAsync((_, _) => Task.FromResult(new CompileResult(null, [])), parameters: parameters, js: start._js,
                api: start, page: screen, wait: false, monacoIsLoaded: true, store: start, nuGet: nuGet);
            return start;
        }

        /// <summary>Lets everything before this step answer.</summary>
        public async Task ReachAsync(Step step)
        {
            foreach (var before in Enum.GetValues<Step>().Where(s => s < step))
                _steps[before].TrySetResult();
            if (step == Step.Done)
                await Host.Added.WaitAsync(TimeSpan.FromSeconds(10));
            else
                await Task.Delay(30);
        }

        /// <summary>Lets everything before the package search answer and waits until the start asks it.</summary>
        public async Task ReachSearchAsync()
        {
            await ReachAsync(Step.PackageSearch);
            await _searchAsked.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }

        public Task SetFilesAsync(params CodeFile[] files) => Host.InvokeAsync(() => Host.Editor.SetFilesAsync(files));

        public Task RenderPageAsync() => Host.InvokeAsync(() => { Host.Page.Render(); return Task.CompletedTask; });

        /// <summary>The packages panels on screen.</summary>
        public Task<List<PackageReferences>> PanelsAsync() => Host.FindAsync<PackageReferences>();

        /// <summary>What the packages panel calls after an install or uninstall, with all packages it has then.</summary>
        public Task PanelChangesToAsync(params string[] ids) => Host.InvokeAsync("HandlePackagesChangedAsync",
            (object)ids.Select(id => new NugetPackage { Id = id, Version = "2.0.0" }).ToArray());

        /// <summary>The packages the reference file names.</summary>
        public IEnumerable<(string Id, string Version)> Named => Newtonsoft.Json.JsonConvert.DeserializeObject<NugetPackage[]>(FileContent(Packages)).Select(p => (p.Id, p.Version));

        /// <summary>The user types into the editor on screen, which has to be there.</summary>
        public void Type(string text)
        {
            Assert.That(Host.Monaco, Does.ContainKey(_domId), "there is an editor to type into");
            Host.Monaco[_domId] = text;
        }

        /// <summary>Every package search that waits ends like this.</summary>
        public void EndSearch(Search search)
        {
            if (search == Search.Throws)
                _steps[Step.PackageSearch].TrySetException(new System.Net.Http.HttpRequestException("offline"));
            else if (search == Search.TimesOut)
                _steps[Step.PackageSearch].TrySetCanceled(); // what a HttpClient does after its timeout
            else
                _steps[Step.PackageSearch].TrySetResult();
        }

        /// <summary>Every package search that waits ends like this, and the start with it.</summary>
        public Task EndSearchAsync(Search search)
        {
            EndSearch(search);
            return ReachAsync(Step.Done);
        }

        async Task<IReadOnlyList<string>> IPlayzorSnippetStore.GetSampleNamesAsync(CancellationToken cancellationToken)
        {
            await _steps[Step.SampleNames].Task;
            return [];
        }

        async Task<NugetResponse> IPlayzorApi.SearchPackagesAsync(string searchString, int take, int skip, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(searchString))
                throw new ArgumentException("Search string cannot be null or empty.", nameof(searchString)); // as PlayzorApi
            if (SearchFails != null)
                throw SearchFails;
            _searchAsked.TrySetResult();
            await _steps[Step.PackageSearch].Task;
            return new NugetResponse { Data = [new NugetPackage { Id = searchString, Version = "1.0.0", Versions = [new PackageVersion { Version = "0.9.0" }, new PackageVersion { Version = "1.0.0" }] }] };
        }

        Task<string> IPlayzorSnippetStore.SaveAsync(IEnumerable<CodeFile> files, CancellationToken cancellationToken) => throw new NotSupportedException();
        Task<IEnumerable<CodeFile>> IPlayzorSnippetStore.LoadAsync(string snippetId, CancellationToken cancellationToken) => throw new NotSupportedException();
        Task<IEnumerable<CodeFile>> IPlayzorSnippetStore.LoadSampleAsync(string sampleName, CancellationToken cancellationToken) =>
            Task.FromResult<IEnumerable<CodeFile>>([F(Main, "sample"), F(Packages, SamplePackages)]);
        Task<Stream> IPlayzorApi.GetPackageAsync(string packageId, string version, CancellationToken cancellationToken) => throw new NotSupportedException();

        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    [Test, Combinatorial]
    public async Task A_slow_start_ends_with_the_files_of_its_source(
        [Values] Source source, [Values(Breakpoint.Xs, Breakpoint.Lg)] Breakpoint screen)
    {
        var expected = source == Source.StoredOffered ? "<h1>default</h1>" : Mine;
        await using var start = await SlowStart.BeginAsync(source, screen);
        foreach (var step in Enum.GetValues<Step>())
        {
            await start.ReachAsync(step);
            await start.Host.InvokeAsync(() => { start.Host.Page.Render(); return Task.CompletedTask; });
        }

        Assert.That(start.Created, Is.EqualTo(expected), "an editor never starts on another text");
        Assert.That(start.Shown, Is.EqualTo(expected));
        Assert.That(start.Host.Editor.HasStoredSession, Is.EqualTo(source == Source.StoredOffered));

        await start.Host.RunAsync();
        Assert.That(start.Host.Editor.GetFiles().Single(f => f.Path == Main).Content, Is.EqualTo(expected));
        // the host has its own files and hears of the others once
        Assert.That(start.Events.Where(e => e.Contains(Main)), Is.EqualTo(source == Source.Files ? Array.Empty<string>() : [$"saved {Main}={expected}"]));
        start.Events.Clear();
        await start.Host.RunAsync();
        Assert.That(start.Events, Is.Empty);
    }

    [Test, Combinatorial]
    public async Task Files_the_host_sets_at_any_moment_of_the_start_win(
        [Values] Source source, [Values] Step step, [Values(Breakpoint.Xs, Breakpoint.Lg)] Breakpoint screen)
    {
        await using var start = await SlowStart.BeginAsync(source, screen);
        await start.ReachAsync(step);
        await start.SetFilesAsync(F(Main, "host"), F(Packages, "[]"), F("a.json", "1"));
        await start.Host.InvokeAsync(() => { start.Host.Page.Render(); return Task.CompletedTask; }); // with the parameters of before
        await start.ReachAsync(Step.Done);

        Assert.That(start.Shown, Is.EqualTo("host"));
        await start.Host.RunAsync();
        Assert.That(start.Host.Editor.GetFiles().Select(f => (f.Path, f.Content)), Is.EqualTo(new[] { (Main, "host"), (Packages, "[]"), ("a.json", "1") }));
        Assert.That(start.Events, Is.Empty);
        var restored = source == Source.StoredRestored && step >= Step.PackageSearch;
        Assert.That(start.Host.Editor.HasStoredSession, Is.EqualTo(source is Source.StoredOffered or Source.StoredRestored && !restored));
    }

    [Test, Combinatorial]
    public async Task A_run_during_the_start_waits_for_the_files(
        [Values] Source source, [Values(Step.SampleNames, Step.StoredFiles, Step.PackageSearch)] Step step,
        [Values(Breakpoint.Xs, Breakpoint.Lg)] Breakpoint screen)
    {
        await using var start = await SlowStart.BeginAsync(source, screen);
        await start.ReachAsync(step);
        var run = start.Host.RunAsync();
        await start.ReachAsync(Step.Done);
        await run;

        var expected = source == Source.StoredOffered ? "<h1>default</h1>" : Mine;
        Assert.That(start.Host.Editor.GetFiles().Single(f => f.Path == Main).Content, Is.EqualTo(expected));
        Assert.That(start.Events.Where(e => e.Contains(Main)), Is.EqualTo(source == Source.Files ? Array.Empty<string>() : [$"saved {Main}={expected}"]));
        Assert.That(start.Host.Editor.HasStoredSession, Is.EqualTo(source == Source.StoredOffered));
    }

    [Test]
    public async Task Starting_alone_does_not_overwrite_the_stored_session()
    {
        await using var start = await SlowStart.BeginAsync(Source.StoredOffered, Breakpoint.Lg);
        await start.ReachAsync(Step.Done);
        Assert.That(start.Storage[PlayzorStorageKeys.Default.Code], Does.Contain("MINE"));
    }

    [Test, Combinatorial]
    public async Task Files_without_a_main_file_or_its_text_are_shown_as_the_session_has_them(
        [Values] bool withMain, [Values(Breakpoint.Xs, Breakpoint.Lg)] Breakpoint screen)
    {
        CodeFile[] files = [F("a.json", "1"), F(Packages, "[]")];
        if (withMain)
            files = [F(Main, null), .. files];
        await using var start = await SlowStart.BeginAsync(Source.Files, screen, new() { [nameof(PlayzorEditor.Files)] = files });
        await start.ReachAsync(Step.Done);

        var expected = withMain ? "" : "<h1>default</h1>";
        Assert.That(start.Shown, Is.EqualTo(expected));
        await start.Host.RunAsync();
        Assert.That(start.Host.Editor.GetFiles().Single(f => f.Path == Main).Content, Is.EqualTo(expected));
        Assert.That(start.Events, Is.EqualTo(withMain ? Array.Empty<string>() : [$"saved {Main}={expected}"]));
    }

    [TestCase(Breakpoint.Xs)]
    [TestCase(Breakpoint.Lg)]
    public async Task A_sample_of_the_store_is_shown_and_reported(Breakpoint screen)
    {
        await using var start = await SlowStart.BeginAsync(Source.Files, screen);
        await start.ReachAsync(Step.Done);
        await start.Host.InvokeAsync("SelectSampleAsync", "x");
        Assert.That(start.Shown, Is.EqualTo("sample"));
        Assert.That(start.Host.Editor.GetFiles().Single(f => f.Path == Main).Content, Is.EqualTo("sample"));
        Assert.That(start.Events, Is.EqualTo(new[] { $"saved {Main}=sample", $"saved {Packages}=[]" }));
    }

    [Test, Combinatorial]
    public async Task The_editor_does_not_wait_for_the_package_search(
        [Values] Source source, [Values(Breakpoint.Xs, Breakpoint.Lg)] Breakpoint screen)
    {
        var expected = source == Source.StoredOffered ? "<h1>default</h1>" : Mine;
        await using var start = await SlowStart.BeginAsync(source, screen);
        await start.ReachSearchAsync();

        Assert.That(start.Shown, Is.EqualTo(expected), "without a render from outside");
        await start.RenderPageAsync();
        Assert.That(start.Shown, Is.EqualTo(expected));
        Assert.That(start.Created, Is.EqualTo(expected));
        Assert.That(start.Host.Editor.HasStoredSession, Is.EqualTo(source == Source.StoredOffered));
        Assert.That(start.Told, Is.Empty);
        Assert.That(start.Events, Is.Empty);

        // the search answers at last: the editor that is there stays as it is
        await start.EndSearchAsync(Search.Answers);
        await start.RenderPageAsync();
        Assert.That(start.Creations, Is.EqualTo(1));
        Assert.That(start.TextSet, Is.Empty);
        Assert.That(start.Shown, Is.EqualTo(expected));
    }

    [Test, Combinatorial]
    public async Task However_the_package_search_ends_the_files_stay_and_a_failure_is_told(
        [Values] Source source, [Values] Search search, [Values(Breakpoint.Xs, Breakpoint.Lg)] Breakpoint screen)
    {
        var expected = source == Source.StoredOffered ? "<h1>default</h1>" : Mine;
        await using var start = await SlowStart.BeginAsync(source, screen);
        await start.ReachSearchAsync();
        await start.EndSearchAsync(search);
        await start.RenderPageAsync();

        Assert.That(start.Created, Is.EqualTo(expected));
        Assert.That(start.Shown, Is.EqualTo(expected), "also the dock is there");
        Assert.That(start.Creations, Is.EqualTo(1));
        Assert.That(start.Told, Is.EqualTo(search == Search.Answers ? [] : new[] { Severity.Warning }));
        Assert.That(start.Installed, Is.EqualTo(new[] { "Some.Package" }), "the packages of the reference file stay installed");
        var packages = start.FileContent(Packages);

        await start.Host.RunAsync();
        Assert.That(start.FileContent(Main), Is.EqualTo(expected));
        Assert.That(start.FileContent(Packages), Is.EqualTo(packages));
        // the host has its own files and hears of the others once, as after a search that answered
        Assert.That(start.Events, Is.EqualTo(source == Source.Files ? [] : new[] { $"saved {Main}={expected}", $"saved {Packages}={packages}" }));
        start.Events.Clear();
        await start.Host.RunAsync();
        Assert.That(start.Events, Is.Empty);
        Assert.That(start.Told.Count(), Is.EqualTo(search == Search.Answers ? 0 : 1));
    }

    [Test, Combinatorial]
    public async Task Text_typed_while_the_package_search_waits_stays_and_is_reported_once(
        [Values] Search search, [Values(Breakpoint.Xs, Breakpoint.Lg)] Breakpoint screen)
    {
        await using var start = await SlowStart.BeginAsync(Source.Files, screen);
        await start.ReachSearchAsync();
        start.Type("typed");
        await start.RenderPageAsync();
        await start.EndSearchAsync(search);
        await start.RenderPageAsync();

        Assert.That(start.Shown, Is.EqualTo("typed"));
        Assert.That(start.TextSet, Is.Empty, "the end of the search puts no text into the editor");
        Assert.That(start.Creations, Is.EqualTo(1));

        await start.Host.RunAsync();
        await start.RenderPageAsync();
        Assert.That(start.Events, Is.EqualTo(new[] { $"saved {Main}=typed" }));
        Assert.That(start.FileContent(Main), Is.EqualTo("typed"));
        Assert.That(start.Shown, Is.EqualTo("typed"));
        // an editor that is up ignores a pending value, see playzor-editor.js
        Assert.That(start.TextSet, Has.None.StartsWith(PlayzorJs.Editor.SetValue + " "));
        start.Events.Clear();
        await start.Host.RunAsync();
        Assert.That(start.Events, Is.Empty);
    }

    /// <summary>The run waits for the packages as it does on a wide screen, and takes what is typed until it saves.</summary>
    [Test, Combinatorial]
    public async Task A_run_while_the_package_search_waits_reports_what_is_typed_until_it_saves(
        [Values] bool withCtrlS, [Values] Search search, [Values(Breakpoint.Xs, Breakpoint.Lg)] Breakpoint screen)
    {
        await using var start = await SlowStart.BeginAsync(Source.Files, screen);
        await start.ReachSearchAsync();
        start.Type("typed");
        var run = withCtrlS ? start.Host.RunAsync() : start.Host.InvokeAsync("CompileAsync");
        start.Type("typed more");
        await start.RenderPageAsync();
        Assert.That(start.Events, Is.Empty, "the run waits for the packages");

        await start.EndSearchAsync(search);
        await run;
        await start.RenderPageAsync();

        Assert.That(start.Shown, Is.EqualTo("typed more"));
        Assert.That(start.TextSet, Has.None.StartsWith(PlayzorJs.Editor.SetValue + " "));
        Assert.That(start.Creations, Is.EqualTo(1));
        Assert.That(start.Events, Is.EqualTo(new[] { $"saved {Main}=typed more" }));
        Assert.That(start.FileContent(Packages), Is.EqualTo(SomePackage));
        Assert.That(start.Installed, Is.EqualTo(new[] { "Some.Package" }));
        start.Events.Clear();
        await start.Host.RunAsync();
        Assert.That(start.Events, Is.Empty);
    }

    [TestCase(Breakpoint.Xs)]
    [TestCase(Breakpoint.Lg)]
    public async Task A_stored_session_restored_while_the_package_search_waits_is_shown_and_reported(Breakpoint screen)
    {
        await using var start = await SlowStart.BeginAsync(Source.StoredOffered, screen);
        await start.ReachSearchAsync();
        Assert.That(start.Shown, Is.EqualTo("<h1>default</h1>"));

        var restoring = start.Host.InvokeAsync(() => start.Host.Editor.RestoreStoredSessionAsync());
        await start.ReachAsync(Step.Done);
        await restoring;

        Assert.That(start.Shown, Is.EqualTo(Mine));
        Assert.That(start.Host.Editor.HasStoredSession, Is.False);
        await start.Host.RunAsync();
        Assert.That(start.FileContent(Main), Is.EqualTo(Mine));
        Assert.That(start.Events, Is.EqualTo(new[] { $"saved {Main}={Mine}", $"saved {Packages}={SomePackage}" }));
    }

    [Test, Combinatorial]
    public async Task The_auto_run_waits_for_the_package_search_and_also_runs_after_one_that_failed(
        [Values] Search search, [Values(Breakpoint.Xs, Breakpoint.Lg)] Breakpoint screen)
    {
        var compiled = 0;
        await using var start = await SlowStart.BeginAsync(Source.Files, screen, new()
        {
            [nameof(PlayzorEditor.AutoRun)] = true,
            [nameof(PlayzorEditor.OnCompiled)] = EventCallback.Factory.Create<CompileToAssemblyResult>(this, () => compiled++),
        });
        await start.ReachSearchAsync();
        await start.RenderPageAsync();
        await Task.Delay(700); // longer than the auto run gives monaco
        Assert.That(compiled, Is.Zero);

        await start.EndSearchAsync(search);
        for (var i = 0; i < 100 && compiled == 0; i++)
            await Task.Delay(50);
        Assert.That(compiled, Is.EqualTo(1));
        Assert.That(start.Events, Is.Empty);
    }

    /// <summary>Nothing can be looked up then, which is told like a search that failed.</summary>
    [Test, Combinatorial]
    public async Task A_reference_file_that_cannot_be_read_does_not_stop_the_start(
        [Values("not json", "null", "[null]", "[{}]", null)] string packages, [Values(Breakpoint.Xs, Breakpoint.Lg)] Breakpoint screen)
    {
        await using var start = await SlowStart.BeginAsync(Source.Files, screen, new() { [nameof(PlayzorEditor.Files)] = new[] { F(Main, Mine), F(Packages, packages) } });
        await start.ReachAsync(Step.Done);

        Assert.That(start.Shown, Is.EqualTo(Mine));
        Assert.That(start.Told, Is.EqualTo(new[] { Severity.Warning }));
        Assert.That(start.Installed, Is.Empty);
        await start.Host.RunAsync();
        Assert.That(start.FileContent(Packages), Is.EqualTo(packages));
        Assert.That(start.Events, Is.Empty);
    }

    [Test]
    public async Task Leaving_during_the_start_does_not_overwrite_the_stored_session()
    {
        var start = await SlowStart.BeginAsync(Source.StoredOffered, Breakpoint.Lg);
        await start.ReachAsync(Step.SampleNames);
        await start.DisposeAsync();
        await start.ReachSearchAsync();

        Assert.That(start.Storage[PlayzorStorageKeys.Default.Code], Does.Contain("MINE"));
    }

    [TestCase(Search.Throws)]
    [TestCase(Search.TimesOut)]
    public async Task A_package_search_that_fails_after_the_editor_is_gone_is_told_to_nobody(Search search)
    {
        var start = await SlowStart.BeginAsync(Source.Files, Breakpoint.Xs);
        await start.ReachSearchAsync();
        var snackbar = start.Host.Snackbar;
        await start.DisposeAsync();
        start.EndSearch(search);
        await Task.Delay(30);

        Assert.That(snackbar.ShownSnackbars, Is.Empty);
    }

    /// <summary>A session whose packages name no version (the defaults of the editor) or a floating one.</summary>
    private static Task<SlowStart> BeginWithAsync(bool floating, Breakpoint screen) => SlowStart.BeginAsync(Source.Files, screen, new()
    {
        [nameof(PlayzorEditor.Files)] = floating ? new[] { F(Main, Mine), F(Packages, Floating) } : [F(Main, Mine)],
        [nameof(PlayzorEditor.DefaultPackages)] = null, // those of CoreConstants
    });

    /// <summary>The panel writes the reference file from its list, so it is there when that list is, and it renders whatever the search left of it.</summary>
    [Test, Combinatorial]
    public async Task The_packages_panel_comes_with_the_end_of_the_search_and_renders_however_it_ended(
        [Values] bool floating, [Values] Search search, [Values(Breakpoint.Xs, Breakpoint.Lg)] Breakpoint screen)
    {
        await using var start = await BeginWithAsync(floating, screen);
        await start.ReachSearchAsync();
        await start.RenderPageAsync();
        Assert.That(start.Shown, Is.EqualTo(Mine));
        Assert.That(await start.PanelsAsync(), Is.Empty, "while the search waits");

        await start.EndSearchAsync(search);
        await start.RenderPageAsync();
        var panels = await start.PanelsAsync();
        Assert.That(panels.Count, Is.EqualTo(screen == Breakpoint.Lg ? 1 : 0), "a small screen has the dialog only");
        foreach (var panel in panels)
        {
            var menus = await start.Host.FindAsync<MudMenu>(panel);
            Assert.That(menus.Count, Is.EqualTo(start.Named.Count()), "every package of the reference file is shown");
            foreach (var menu in menus)
                await start.Host.InvokeAsync(() => menu.OpenMenuAsync(EventArgs.Empty));
        }

        await start.RenderPageAsync();
        Assert.That(start.Told, Is.EqualTo(search == Search.Answers ? [] : new[] { Severity.Warning }));
        Assert.That(start.Installed, Is.EqualTo(start.Named.Select(p => p.Id)));

        // the failure itself is nothing to report: the host hears what it hears after a search that answered
        var packages = start.FileContent(Packages);
        await start.Host.RunAsync();
        Assert.That(start.FileContent(Packages), Is.EqualTo(packages));
        Assert.That(start.Events, Is.EqualTo(floating ? [] : new[] { $"saved {Packages}={packages}" }));
        start.Events.Clear();
        await start.Host.RunAsync();
        await start.RenderPageAsync();
        Assert.That(start.Events, Is.Empty);
        Assert.That(start.Told.Count(), Is.EqualTo(search == Search.Answers ? 0 : 1));
    }

    [Test, Combinatorial]
    public async Task An_install_while_the_package_search_waits_is_not_possible(
        [Values] Search search, [Values(Breakpoint.Xs, Breakpoint.Lg)] Breakpoint screen)
    {
        await using var start = await SlowStart.BeginAsync(Source.Files, screen);
        await start.ReachSearchAsync();
        await start.RenderPageAsync();
        Assert.That(await start.PanelsAsync(), Is.Empty);
        await start.PanelChangesToAsync("New.One"); // the panel of before would have said so: it knew no package yet

        Assert.That(start.FileContent(Packages), Is.EqualTo(SomePackage));
        await start.EndSearchAsync(search);
        Assert.That(start.Installed, Is.EqualTo(new[] { "Some.Package" }));
        await start.Host.RunAsync();
        Assert.That(start.FileContent(Packages), Is.EqualTo(SomePackage));
        Assert.That(start.Events, Is.Empty);
    }

    [Test, Combinatorial]
    public async Task An_install_after_a_package_search_that_failed_keeps_the_packages_of_the_reference_file(
        [Values] bool floating, [Values(Search.Throws, Search.TimesOut)] Search search)
    {
        await using var start = await BeginWithAsync(floating, Breakpoint.Lg);
        await start.ReachSearchAsync();
        await start.EndSearchAsync(search);
        await start.RenderPageAsync();
        var named = start.Named.ToArray();
        Assert.That(named.Select(p => p.Version), floating ? Is.EqualTo(new[] { "1.*" }) : Is.All.Null);

        var panel = (await start.PanelsAsync()).Single();
        await start.Host.InvokeAsync(() => (Task)typeof(PackageReferences).GetMethod("Install", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(panel, [new NugetPackage { Id = "New.One" }, new PackageVersion { Version = "2.0.0" }])!);
        await start.RenderPageAsync();

        Assert.That(start.Named, Is.EqualTo(named.Append(("New.One", "2.0.0"))), "with the versions the file named");
        Assert.That(start.Installed, Is.EqualTo(start.Named.Select(p => p.Id)));
    }

    /// <summary>No list of packages can be made of such a file, so nothing may write one over it.</summary>
    [TestCase("not json")]
    [TestCase("null")]
    [TestCase(null)]
    public async Task A_reference_file_that_cannot_be_read_gets_no_packages_panel_and_keeps_its_text(string packages)
    {
        await using var start = await SlowStart.BeginAsync(Source.Files, Breakpoint.Lg, new() { [nameof(PlayzorEditor.Files)] = new[] { F(Main, Mine), F(Packages, packages) } });
        await start.ReachAsync(Step.Done);
        await start.RenderPageAsync();

        Assert.That(await start.PanelsAsync(), Is.Empty);
        await start.PanelChangesToAsync("New.One");
        Assert.That(start.FileContent(Packages), Is.EqualTo(packages));

        // as before this round: the dialog asks first, and does not open on what it cannot read
        Assert.That(async () => await start.Host.InvokeAsync("EditPackageReferencesAsync", false).WaitAsync(TimeSpan.FromSeconds(10)),
            Throws.InstanceOf<Newtonsoft.Json.JsonException>().Or.InstanceOf<ArgumentNullException>());
        Assert.That(start.FileContent(Packages), Is.EqualTo(packages));
        await start.Host.RunAsync();
        Assert.That(start.Events, Is.Empty);
    }

    [TestCase(Breakpoint.Xs)]
    [TestCase(Breakpoint.Lg)]
    public async Task The_package_dialog_does_not_open_when_its_search_fails(Breakpoint screen)
    {
        await using var start = await SlowStart.BeginAsync(Source.Files, screen);
        await start.ReachAsync(Step.Done);
        start.SearchFails = new System.Net.Http.HttpRequestException("offline");

        Assert.That(async () => await start.Host.InvokeAsync("EditPackageReferencesAsync", false).WaitAsync(TimeSpan.FromSeconds(10)),
            Throws.InstanceOf<System.Net.Http.HttpRequestException>());
        Assert.That(start.FileContent(Packages), Is.EqualTo(SomePackage));
        Assert.That(start.Told, Is.Empty);
    }

    [TestCase(Breakpoint.Xs)]
    [TestCase(Breakpoint.Lg)]
    public async Task A_sample_whose_package_search_fails_ends_in_the_message_of_the_sample(Breakpoint screen)
    {
        var compiled = 0;
        await using var start = await SlowStart.BeginAsync(Source.Files, screen, new()
        {
            [nameof(PlayzorEditor.OnCompiled)] = EventCallback.Factory.Create<CompileToAssemblyResult>(this, () => compiled++),
        });
        await start.ReachAsync(Step.Done);
        start.SearchFails = new System.Net.Http.HttpRequestException("offline");
        start.SamplePackages = Floating;

        await start.Host.InvokeAsync("SelectSampleAsync", "x");
        await start.RenderPageAsync();

        Assert.That(start.Told, Is.EqualTo(new[] { Severity.Error }));
        Assert.That(compiled, Is.Zero);
    }

    [TestCase(Breakpoint.Xs)]
    [TestCase(Breakpoint.Lg)]
    public async Task A_stored_session_restored_while_the_package_search_fails_throws_as_before(Breakpoint screen)
    {
        await using var start = await SlowStart.BeginAsync(Source.StoredOffered, screen);
        await start.ReachAsync(Step.Done);
        start.SearchFails = new System.Net.Http.HttpRequestException("offline");

        Assert.That(async () => await start.Host.InvokeAsync(() => start.Host.Editor.RestoreStoredSessionAsync()),
            Throws.InstanceOf<System.Net.Http.HttpRequestException>());
        await start.RenderPageAsync();
        Assert.That(start.Told, Is.Empty);
    }

    private const string PackagesKept = "not json";

    /// <summary>The packages file is one the host or the store has, or not there at all.</summary>
    private static CodeFile[] WithoutNuGet(bool withPackagesFile) => withPackagesFile ? [F(Main, Mine), F(Packages, PackagesKept)] : [F(Main, Mine)];

    private static async Task<SlowStart> BeginWithoutNuGetAsync(bool withPackagesFile, Breakpoint screen, Dictionary<string, object> more = null) =>
        await SlowStart.BeginAsync(Source.Files, screen, new(more ?? []) { [nameof(PlayzorEditor.Files)] = WithoutNuGet(withPackagesFile) }, nuGet: false);

    private static IEnumerable<string> Paths(SlowStart start) => start.Host.Editor.GetFiles().Select(f => f.Path);

    [Test, Combinatorial]
    public async Task Without_nuget_the_start_asks_and_waits_for_no_package_search(
        [Values] Source source, [Values(Breakpoint.Xs, Breakpoint.Lg)] Breakpoint screen)
    {
        var expected = source == Source.StoredOffered ? "<h1>default</h1>" : Mine;
        await using var start = await SlowStart.BeginAsync(source, screen, nuGet: false);
        await start.ReachAsync(Step.PackageSearch); // which never answers
        await start.Host.Added.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.That(start.Shown, Is.EqualTo(expected), "without a render from outside");
        await start.RenderPageAsync();
        await start.Host.RunAsync().WaitAsync(TimeSpan.FromSeconds(10));

        // those of the source and nothing the editor added
        var handedIn = source is Source.Files or Source.StoredRestored;
        Assert.That(Paths(start), Is.EqualTo(handedIn ? new[] { Main, Packages } : [Main]));
        Assert.That(start.Events, Is.EqualTo(source switch
        {
            Source.Files => Array.Empty<string>(),
            Source.StoredRestored => [$"saved {Main}={Mine}", $"saved {Packages}={SomePackage}"],
            _ => [$"saved {Main}={expected}"],
        }));
        Assert.That(start.SearchAsked, Is.False);
        Assert.That(start.Told, Is.Empty);
        Assert.That(start.Installed, Is.Empty);
        Assert.That(start.Creations, Is.EqualTo(1));
    }

    [TestCase(Breakpoint.Xs)]
    [TestCase(Breakpoint.Lg)]
    public async Task Without_nuget_the_auto_run_waits_for_the_files_only(Breakpoint screen)
    {
        var compiled = 0;
        await using var start = await BeginWithoutNuGetAsync(false, screen, new()
        {
            [nameof(PlayzorEditor.AutoRun)] = true,
            [nameof(PlayzorEditor.OnCompiled)] = EventCallback.Factory.Create<CompileToAssemblyResult>(this, () => compiled++),
        });
        Assert.That(compiled, Is.Zero);
        await start.ReachAsync(Step.PackageSearch);
        for (var i = 0; i < 100 && compiled == 0; i++)
            await Task.Delay(50);

        Assert.That(compiled, Is.EqualTo(1));
        Assert.That(start.SearchAsked, Is.False);
        Assert.That(start.Events, Is.Empty);
    }

    [Test, Combinatorial]
    public async Task Without_nuget_there_is_no_packages_ui([Values] bool nuGet, [Values] bool inDialog)
    {
        await using var start = await SlowStart.BeginAsync(Source.Files, Breakpoint.Lg, new() { [nameof(PlayzorEditor.PackagesInDialog)] = inDialog }, nuGet);
        await start.ReachAsync(Step.Done);
        await start.RenderPageAsync();

        var icons = await start.Host.FindAsync<MudIcon>();
        Assert.That(icons.Count(i => i.Icon == MudBlazor.Extensions.Core.MudExIcons.Custom.Brands.Nuget), nuGet ? Is.EqualTo(3) : Is.Zero, "tool bar, status bar and packages panel");
        var panels = await start.Host.FindAsync<MudBlazor.Extensions.Components.MudExDockItem>();
        Assert.That(panels.Select(p => p.Id), nuGet ? Does.Contain("packages") : Does.Not.Contain("packages").And.Contain("errors"));
        var menu = (IEnumerable<KeyValuePair<string, (string, string, PlayzorPanels)>>)typeof(PlayzorEditor)
            .GetProperty("AvailablePanels", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(start.Host.Editor)!;
        Assert.That(menu.Select(p => p.Key), nuGet ? Does.Contain("packages") : Does.Not.Contain("packages").And.Contain("errors"));
    }

    [Test]
    public async Task The_preview_address_carries_packages_only_with_nuget([Values] bool nuGet)
    {
        await using var start = await SlowStart.BeginAsync(Source.Files, Breakpoint.Lg, nuGet: nuGet);
        await start.ReachAsync(Step.Done);
        start.Host.Editor.ReloadPreview();
        var address = (string)start.Host.Js.Calls.Last(c => c.Name == PlayzorJs.Preview.Navigate).Args[1];
        Assert.That(address, nuGet ? Does.Contain("packages=") : Does.Not.Contain("packages"));
    }

    /// <summary>However a session comes in later, it has the files it was given.</summary>
    [Test, Combinatorial]
    public async Task Without_nuget_no_later_session_gets_a_packages_file_or_a_search(
        [Values] bool withPackagesFile, [Values(Breakpoint.Xs, Breakpoint.Lg)] Breakpoint screen)
    {
        await using var start = await SlowStart.BeginAsync(Source.StoredOffered, screen, nuGet: false);
        start.SearchFails = new System.Net.Http.HttpRequestException("offline");
        await start.ReachAsync(Step.Done);
        await start.SetFilesAsync(WithoutNuGet(withPackagesFile));
        await start.Host.RunAsync();
        Assert.That(Paths(start), Is.EqualTo(WithoutNuGet(withPackagesFile).Select(f => f.Path)));
        Assert.That(start.Events, Is.Empty);

        // nothing left that would write it
        await start.PanelChangesToAsync("New.One");
        await start.Host.InvokeAsync("EditPackageReferencesAsync", false).WaitAsync(TimeSpan.FromSeconds(10));
        await start.Host.RunAsync();
        Assert.That(start.Events, Is.Empty);

        await start.Host.InvokeAsync(() => start.Host.Editor.TakeUploadAsync([new() { FileName = Main, Data = "up"u8.ToArray() }]));
        Assert.That(Paths(start), Is.EqualTo(new[] { Main }));
        // a file of the session before that is gone is told like any other
        Assert.That(start.Events, Is.EquivalentTo(withPackagesFile ? new[] { $"saved {Main}=up", $"deleted {Packages}" } : [$"saved {Main}=up"]));

        await start.Host.InvokeAsync(() => start.Host.Editor.RestoreStoredSessionAsync());
        Assert.That(start.FileContent(Packages), Is.EqualTo(SomePackage), "the stored session has one");
        Assert.That(start.Told, Is.Empty);
        Assert.That(start.SearchAsked, Is.False);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Without_nuget_a_packages_file_of_the_host_is_a_file_like_any_other(bool shown)
    {
        await using var start = await BeginWithoutNuGetAsync(true, Breakpoint.Xs, new() { [nameof(PlayzorEditor.ShowHiddenFiles)] = shown });
        await start.ReachAsync(Step.Done);
        var names = (IEnumerable<string>)typeof(PlayzorEditor)
            .GetProperty("CodeFileNames", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(start.Host.Editor)!;
        Assert.That(names, Is.EqualTo(shown ? new[] { Main, Packages } : [Main]));

        await start.Host.RunAsync();
        Assert.That(start.FileContent(Packages), Is.EqualTo(PackagesKept));
        Assert.That(start.Events, Is.Empty);

        await start.Host.InvokeAsync(() => start.Host.Editor.OpenFileAsync(Packages));
        start.Type("mine");
        await start.Host.RunAsync();
        Assert.That(start.FileContent(Packages), Is.EqualTo("mine"));
        Assert.That(start.Events, Is.EqualTo(new[] { $"saved {Packages}=mine" }));

        start.Events.Clear();
        await start.Host.InvokeAsync("HandleDeleteFileAsync", Packages);
        await start.Host.RunAsync();
        Assert.That(Paths(start), Is.EqualTo(new[] { Main }));
        Assert.That(start.Events, Is.EqualTo(new[] { $"deleted {Packages}" }));
    }
}
