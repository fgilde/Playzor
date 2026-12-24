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

    public enum Source { Files, StoredRestored, StoredOffered, DefaultSnippet }

    /// <summary>What <c>OnInitializedAsync</c> waits for, in this order.</summary>
    public enum Step { SampleNames, StoredFiles, StoredTabs, StoredLayout, PackageSearch, Done }

    private static CodeFile F(string path, string content) => new() { Path = path, Content = content };

    private sealed class SlowStart : IPlayzorSnippetStore, IPlayzorApi, IAsyncDisposable
    {
        private readonly Dictionary<Step, TaskCompletionSource> _steps = Enum.GetValues<Step>().ToDictionary(s => s, _ => new TaskCompletionSource());
        private readonly ScriptRecorder _js = new();
        private readonly string _domId;

        public List<string> Events { get; } = [];
        public Dictionary<string, string> Storage { get; } = [];
        public EditorHost Host { get; private set; }
        public string Shown => Host.Monaco.GetValueOrDefault(_domId);
        public string Created => (string)Host.Js.Calls.First(c => c.Name == PlayzorJs.Editor.Create && (string)c.Args[0] == _domId).Args[1];

        private SlowStart(Breakpoint screen) => _domId = screen == Breakpoint.Xs ? "playzor-editor-mobile" : "playzor-editor-ed-1";

        public static async Task<SlowStart> BeginAsync(Source source, Breakpoint screen, Dictionary<string, object> more = null)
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
                api: start, page: screen, wait: false, monacoIsLoaded: true, store: start);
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

        public Task SetFilesAsync(params CodeFile[] files) => Host.InvokeAsync(() => Host.Editor.SetFilesAsync(files));

        async Task<IReadOnlyList<string>> IPlayzorSnippetStore.GetSampleNamesAsync(CancellationToken cancellationToken)
        {
            await _steps[Step.SampleNames].Task;
            return [];
        }

        async Task<NugetResponse> IPlayzorApi.SearchPackagesAsync(string searchString, int take, int skip, CancellationToken cancellationToken)
        {
            await _steps[Step.PackageSearch].Task;
            return new NugetResponse { Data = [new NugetPackage { Id = searchString, Version = "1.0.0" }] };
        }

        Task<string> IPlayzorSnippetStore.SaveAsync(IEnumerable<CodeFile> files, CancellationToken cancellationToken) => throw new NotSupportedException();
        Task<IEnumerable<CodeFile>> IPlayzorSnippetStore.LoadAsync(string snippetId, CancellationToken cancellationToken) => throw new NotSupportedException();
        Task<IEnumerable<CodeFile>> IPlayzorSnippetStore.LoadSampleAsync(string sampleName, CancellationToken cancellationToken) =>
            Task.FromResult<IEnumerable<CodeFile>>([F(Main, "sample"), F(Packages, "[]")]);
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
        [Values] Source source, [Values(Step.SampleNames, Step.StoredFiles, Step.PackageSearch)] Step step)
    {
        await using var start = await SlowStart.BeginAsync(source, Breakpoint.Lg);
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
}
