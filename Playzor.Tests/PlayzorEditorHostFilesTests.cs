using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using MudBlazor;
using MudBlazor.Extensions.Components;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Playzor.Blazor.Editor.Components;
using Playzor.Blazor.Editor.Core;
using Playzor.Compiler;
using Playzor.Core;
using Playzor.Core.Api;

namespace Playzor.Tests;

/// <summary>What a host puts into the running editor: its main file, single files from outside, and the layout it keeps.</summary>
[TestFixture]
public class PlayzorEditorHostFilesTests
{
    private const string Main = CoreConstants.MainComponentFilePath;
    private const string Packages = CoreConstants.PackageRef;
    private const string Index = "Pages/Index.razor";
    private const string Mobile = "playzor-editor-mobile";
    private const string MainTab = "playzor-editor-ed-1";

    private static CodeFile F(string path, string content) => new() { Path = path, Content = content };
    private static CodeFile[] Session(params CodeFile[] more) => [F(Main, "<h1>x</h1>"), F(Packages, "[]"), .. more];

    /// <summary>The dom id of the editor a file has on this screen: the one editor of a small screen, or its tab.</summary>
    private static string Dom(Breakpoint screen, string tab = MainTab) => screen == Breakpoint.Xs ? Mobile : tab;

    private readonly List<string> _events = [];
    private Func<CodeFile, Task> _onSaved;
    private Func<string, Task> _onDeleted;

    [SetUp]
    public void SetUp()
    {
        _events.Clear();
        _onSaved = _ => Task.CompletedTask;
        _onDeleted = _ => Task.CompletedTask;
    }

    private Task<EditorHost> HostAsync(CodeFile[] files, Dictionary<string, object> more = null, ScriptRecorder js = null, Breakpoint? page = null,
        bool wait = true, IPlayzorSnippetStore store = null, IPlayzorApi api = null, bool nuGet = true)
    {
        var parameters = new Dictionary<string, object>
        {
            [nameof(PlayzorEditor.Files)] = files,
            [nameof(PlayzorEditor.OnFileSaved)] = EventCallback.Factory.Create<CodeFile>(this, async f =>
            {
                _events.Add($"saved {f.Path}={f.Content}");
                await _onSaved(f);
            }),
            [nameof(PlayzorEditor.OnFileDeleted)] = EventCallback.Factory.Create<string>(this, async p =>
            {
                _events.Add($"deleted {p}");
                await _onDeleted(p);
            }),
        };
        foreach (var (name, value) in more ?? [])
            parameters[name] = value;
        return EditorHost.CreateAsync((_, _) => Task.FromResult(new CompileResult(null, [])), parameters: parameters, js: js, api: api, page: page,
            wait: wait, monacoIsLoaded: page != null, store: store, nuGet: nuGet);
    }

    /// <summary>Starts a call of the host and hands back its answer; the call has run up to its first wait then.</summary>
    private static Task<bool> Call(EditorHost host, Func<Task<bool>> call)
    {
        var answer = new TaskCompletionSource<bool>();
        _ = host.InvokeAsync(async () =>
        {
            try { answer.SetResult(await call()); }
            catch (Exception e) { answer.SetException(e); }
        });
        return answer.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private static Task<bool> Apply(EditorHost host, CodeFile file, string expected = null) => Call(host, () => host.Editor.ApplyFileAsync(file, expected));
    private static Task<bool> Remove(EditorHost host, string path, string expected = null) => Call(host, () => host.Editor.RemoveFileAsync(path, expected));

    private static T Field<T>(EditorHost host, string name) =>
        (T)typeof(PlayzorEditor).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host.Editor);

    private static string Active(EditorHost host) => Field<CodeFile>(host, "_activeCodeFile")?.Path;

    private static string Content(EditorHost host, string path) => host.Editor.GetFiles().SingleOrDefault(f => f.Path == path)?.Content;
    private static IEnumerable<string> Paths(EditorHost host) => host.Editor.GetFiles().Select(f => f.Path);

    /// <summary>The script calls that put text into an editor that is up.</summary>
    private static IEnumerable<string> TextSet(EditorHost host, string name) => host.Js.Calls.Where(c => c.Name == name).Select(c => $"{c.Args[0]} {c.Args[1]}");

    /// <summary>The user picks a file in the select of a small screen.</summary>
    private static Task PickAsync(EditorHost host, string path) => host.InvokeAsync(() =>
    {
        typeof(PlayzorEditor).GetMethod("OpenFileMobile", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(host.Editor, [path]);
        host.Page.Render();
        return Task.CompletedTask;
    });

    /// <summary>The user brings a file on screen: its tab, or the one editor of a small screen.</summary>
    private static Task ShowAsync(EditorHost host, Breakpoint screen, string path) =>
        screen == Breakpoint.Xs ? PickAsync(host, path) : host.InvokeAsync(() => host.Editor.OpenFileAsync(path));

    /// <summary>The files the select of a small screen offers.</summary>
    private static IEnumerable<string> Select(EditorHost host) =>
        (IEnumerable<string>)typeof(PlayzorEditor).GetProperty("MobileFileNames", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host.Editor)!;

    private static async Task<IEnumerable<string>> TabsAsync(EditorHost host) => (await host.FindAsync<MudExDockItem>()).Select(i => i.Id);

    /// <summary>What the script of the dock answers; the test renderer loads none.</summary>
    private sealed class Dock : IJSObjectReference
    {
        public string Layout { get; set; } = "{}";
        public List<(string Name, object[] Args)> Calls { get; } = [];

        /// <summary>What else happens while the dock puts a layout back.</summary>
        public Func<Task> WhileRestoring { get; set; }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object[] args)
        {
            Calls.Add((identifier, args));
            if (identifier == "fromJSON" && WhileRestoring != null)
                return new ValueTask<TValue>(Restore());
            var panels = JObject.Parse(Layout)["panels"] as JObject;
            if (identifier == "addPanelByOptions" && panels != null)
            {
                // as dockview: the panel, and a group of its own for it
                var id = (string)JObject.Parse((string)args[0])["id"];
                var layout = (JObject)panels.Parent!.Parent!;
                panels[id!] = new JObject { ["id"] = id, ["contentComponent"] = id, ["title"] = id };
                ((JArray)layout["grid"]!["root"]!["data"]!).Add(JObject.Parse(Leaf("added", 100, id)));
                Layout = layout.ToString(Newtonsoft.Json.Formatting.None);
            }

            return ValueTask.FromResult(identifier switch
            {
                "toJSON" => (TValue)(object)Layout,
                "getPanelIds" => (TValue)(object)(panels?.Properties().Select(p => p.Name).ToArray() ?? []),
                _ => default,
            });

            async Task<TValue> Restore()
            {
                await WhileRestoring();
                return default;
            }
        }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object[] args) => InvokeAsync<TValue>(identifier, args);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static async Task<Dock> DockAsync(EditorHost host, string layout = "{}")
    {
        var dock = new Dock { Layout = layout };
        (await host.FindAsync<MudExDockLayout>()).Single().JsReference = dock;
        return dock;
    }

    #region Main file

    [Test]
    public async Task Another_main_file_adds_no_main_component()
    {
        await using var host = await HostAsync([F(Index, "<h1>i</h1>"), F("app.json", "{}")], new() { [nameof(PlayzorEditor.MainFile)] = Index }, nuGet: false);
        Assert.That(Paths(host), Is.EqualTo(new[] { Index, "app.json" }));

        await host.RunAsync();
        Assert.That(Paths(host), Is.EqualTo(new[] { Index, "app.json" }));
        Assert.That(_events, Is.Empty);
    }

    [Test]
    public async Task The_default_main_file_is_unchanged()
    {
        await using var host = await HostAsync([F("app.json", "{}")]);
        Assert.That(Paths(host), Does.Contain(Main));
        Assert.That(Content(host, Main), Is.EqualTo(CoreConstants.MainComponentDefaultFileContent));
    }

    public enum Start { Files, Default, Restored, Offered, SetFiles }

    /// <summary>Every way the start and a replacement add <c>__Main.razor</c> today, with another main file that is not among the files.</summary>
    [Test, Combinatorial]
    public async Task With_another_main_file_no_way_in_makes_a_main_file([Values] Start start, [Values(Breakpoint.Xs, Breakpoint.Lg)] Breakpoint screen)
    {
        CodeFile[] files = [F("app.json", "{}"), F("a.css", "a")];
        var js = new ScriptRecorder();
        js.Answers["localStorage.getItem"] = args => start is Start.Restored or Start.Offered && (string)args[0] == PlayzorStorageKeys.Default.Code
            ? JsonSerializer.Serialize(files.ToDictionary(f => f.Path)) : null;
        await using var host = await HostAsync(start is Start.Files or Start.SetFiles ? files : null, new()
        {
            [nameof(PlayzorEditor.MainFile)] = Index,
            [nameof(PlayzorEditor.PersistState)] = start is Start.Restored or Start.Offered,
            [nameof(PlayzorEditor.AutoRestoreState)] = start != Start.Offered,
        }, js, screen, nuGet: false);
        if (start == Start.SetFiles)
            await host.InvokeAsync(() => host.Editor.SetFilesAsync([F("b.css", "b")]));
        if (start == Start.Offered)
        {
            Assert.That(Paths(host), Is.Empty, "the default session until the offer is taken");
            await host.InvokeAsync(host.Editor.RestoreStoredSessionAsync);
        }

        var expected = start switch { Start.Default => [], Start.SetFiles => ["b.css"], _ => new[] { "app.json", "a.css" } };
        Assert.That(Paths(host), Is.EqualTo(expected), "no main file is made, by neither name");
        Assert.That(host.Monaco[Dom(screen)], Is.Empty, "its tab is there, empty");
        Assert.That(Active(host), Is.EqualTo(Index));
        if (screen == Breakpoint.Xs)
            Assert.That(Select(host), Is.EqualTo(expected.Prepend(Index)), "a small screen has no tabs: the select offers it");
        else
            Assert.That(await TabsAsync(host), Does.Contain("ed:" + Index).And.None.EqualTo("ed:" + Main));

        await host.RunAsync();
        Assert.That(Paths(host), Is.EqualTo(expected));
        Assert.That(_events.Where(e => e.Contains(Index) || e.Contains(Main)), Is.Empty);

        host.Monaco[Dom(screen)] = "typed";
        await host.RunAsync();
        await host.RunAsync();
        Assert.That(Content(host, Index), Is.EqualTo("typed"), "the first character makes it a file");
        Assert.That(_events.Where(e => e.Contains(Index)), Is.EqualTo(new[] { $"saved {Index}=typed" }));
    }

    [TestCase(Breakpoint.Xs, false)]
    [TestCase(Breakpoint.Lg, false)]
    [TestCase(Breakpoint.Xs, true)]
    [TestCase(Breakpoint.Lg, true)]
    public async Task Text_in_the_tab_of_a_main_file_that_is_none_does_not_reach_the_next_session(Breakpoint screen, bool saved)
    {
        await using var host = await HostAsync([F("app.json", "{}")], new() { [nameof(PlayzorEditor.MainFile)] = Index }, page: screen, nuGet: false);
        host.Monaco[Dom(screen)] = "typed";
        if (saved)
            await host.RunAsync(); // the text made it a file of the session before
        _events.Clear();

        await host.InvokeAsync(() => host.Editor.SetFilesAsync([F("b.css", "b")]));
        await host.RunAsync();

        Assert.That(Paths(host), Is.EqualTo(new[] { "b.css" }));
        Assert.That(host.Monaco[Dom(screen)], Is.Empty);
        Assert.That(_events, Is.Empty);
    }

    [Test]
    public async Task The_main_file_of_the_host_cannot_be_renamed_or_deleted_and_the_default_one_can()
    {
        await using var host = await HostAsync([F(Index, "<h1>i</h1>"), F(Main, "<h1>m</h1>")], new() { [nameof(PlayzorEditor.MainFile)] = Index }, page: Breakpoint.Lg, nuGet: false);
        Assert.That((await host.FindAsync<FileTree>()).Single().MainFile, Is.EqualTo(Index), "the tree offers no rename and no delete for it");

        await host.InvokeAsync("HandleDeleteFileAsync", Index);
        await host.InvokeAsync("HandleRenameFileAsync", (Index, "Pages/Other.razor"));
        Assert.That(Paths(host), Is.EqualTo(new[] { Index, Main }));

        await host.InvokeAsync("HandleDeleteFileAsync", Main);
        Assert.That(Paths(host), Is.EqualTo(new[] { Index }));
        Assert.That(_events, Is.EqualTo(new[] { $"deleted {Main}" }));
    }

    /// <summary>Its tab is up already and empty: it shows the text the new file starts with, and a save does not empty the file.</summary>
    [TestCase(Breakpoint.Xs)]
    [TestCase(Breakpoint.Lg)]
    public async Task A_main_file_made_in_the_tree_shows_its_text_in_the_tab_that_was_empty(Breakpoint screen)
    {
        await using var host = await HostAsync([F("app.json", "{}")], new() { [nameof(PlayzorEditor.MainFile)] = Index }, page: screen, nuGet: false);
        if (screen == Breakpoint.Lg) await DockAsync(host);

        await host.InvokeAsync("HandleCreateFromTemplateAsync", F(Index, "<h1>template</h1>"));
        await host.RunAsync();

        Assert.That(host.Monaco[Dom(screen)], Is.EqualTo("<h1>template</h1>"));
        Assert.That(Content(host, Index), Is.EqualTo("<h1>template</h1>"));
        Assert.That(_events, Is.EqualTo(new[] { $"saved {Index}=<h1>template</h1>" }));
    }

    /// <summary>What was typed into the tab is the file already: as with every file that exists, the tree adds no second one.</summary>
    [TestCase(Breakpoint.Xs)]
    [TestCase(Breakpoint.Lg)]
    public async Task A_main_file_made_in_the_tree_does_not_take_the_text_typed_into_its_tab(Breakpoint screen)
    {
        await using var host = await HostAsync([F("app.json", "{}")], new() { [nameof(PlayzorEditor.MainFile)] = Index }, page: screen, nuGet: false);
        if (screen == Breakpoint.Lg) await DockAsync(host);
        host.Monaco[Dom(screen)] = "typed";

        await host.InvokeAsync("HandleCreateFromTemplateAsync", F(Index, "<h1>template</h1>"));
        await host.RunAsync();

        Assert.That(host.Monaco[Dom(screen)], Is.EqualTo("typed"));
        Assert.That(Content(host, Index), Is.EqualTo("typed"));
        Assert.That(_events, Is.EqualTo(new[] { $"saved {Index}=typed" }));
    }

    /// <summary>The tree cannot know the text: it is no file until it is collected. The editor then has a file of that name.</summary>
    [TestCase(Breakpoint.Xs)]
    [TestCase(Breakpoint.Lg)]
    public async Task Renaming_a_file_to_a_main_file_that_is_none_is_refused_when_text_was_typed_into_its_tab(Breakpoint screen)
    {
        await using var host = await HostAsync([F("Old.razor", "old")], new() { [nameof(PlayzorEditor.MainFile)] = Index }, page: screen, nuGet: false);
        if (screen == Breakpoint.Lg) await DockAsync(host);
        host.Monaco[Dom(screen)] = "typed";

        await host.InvokeAsync("HandleRenameFileAsync", ("Old.razor", Index));
        await host.RunAsync();

        Assert.That(host.Editor.GetFiles().Select(f => $"{f.Path}={f.Content}"), Is.EquivalentTo(new[] { $"{Index}=typed", "Old.razor=old" }));
        Assert.That(host.Monaco[Dom(screen)], Is.EqualTo("typed"));
        Assert.That(TextSet(host, PlayzorJs.Editor.SetValue), Is.Empty, "the undo history of the tab stays");
        Assert.That(_events, Is.EqualTo(new[] { $"saved {Index}=typed" }));
        Assert.That(host.Snackbar.ShownSnackbars.Select(s => s.Severity), Is.EqualTo(new[] { Severity.Error }));
    }

    [TestCase(Breakpoint.Xs)]
    [TestCase(Breakpoint.Lg)]
    public async Task Renaming_a_file_to_a_main_file_that_is_none_puts_it_into_the_empty_tab(Breakpoint screen)
    {
        await using var host = await HostAsync([F("Old.razor", "old")], new() { [nameof(PlayzorEditor.MainFile)] = Index }, page: screen, nuGet: false);
        if (screen == Breakpoint.Lg) await DockAsync(host);

        await host.InvokeAsync("HandleRenameFileAsync", ("Old.razor", Index));
        await host.RunAsync();

        Assert.That(host.Editor.GetFiles().Select(f => $"{f.Path}={f.Content}"), Is.EqualTo(new[] { $"{Index}=old" }));
        Assert.That(host.Monaco[Dom(screen)], Is.EqualTo("old"));
        Assert.That(host.Snackbar.ShownSnackbars, Is.Empty);
    }

    [Test]
    public async Task The_tab_of_a_main_file_that_is_none_can_be_the_active_one()
    {
        await using var host = await HostAsync([F("app.json", "{}")], new() { [nameof(PlayzorEditor.MainFile)] = Index }, page: Breakpoint.Lg, nuGet: false);
        await DockAsync(host);
        await host.InvokeAsync(() => host.Editor.OpenFileAsync("app.json"));
        Assert.That(Active(host), Is.EqualTo("app.json"));

        await host.InvokeAsync(() => { typeof(PlayzorEditor).GetMethod("HandleActivePanelChanged", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(host.Editor, ["ed:" + Index]); return Task.CompletedTask; });
        Assert.That(Active(host), Is.EqualTo(Index));
        Assert.That(Paths(host), Is.EqualTo(new[] { "app.json" }));
    }

    #endregion

    #region Apply

    [Test]
    public async Task An_applied_file_is_shown_and_counts_as_stored()
    {
        await using var host = await HostAsync(Session(F("a.css", "a")));
        await host.InvokeAsync(() => host.Editor.OpenFileAsync("a.css"));
        host.Type("a.css", "a");

        Assert.That(await Apply(host, F("a.css", "x")), Is.True);

        Assert.That(Content(host, "a.css"), Is.EqualTo("x"));
        Assert.That(host.Monaco.Values, Does.Contain("x"), "the open editor shows it");
        Assert.That(TextSet(host, PlayzorJs.Editor.ApplyValue).Single(), Does.EndWith(" x"));
        Assert.That(TextSet(host, PlayzorJs.Editor.SetValue), Is.Empty, "it would take the caret and the undo history");
        await host.RunAsync();
        Assert.That(_events, Is.Empty);
    }

    [Test]
    public async Task A_file_the_editor_did_not_have_is_added_and_counts_as_stored()
    {
        var mine = F("new.css", "n");
        await using var host = await HostAsync(Session());

        Assert.That(await Apply(host, mine), Is.True);
        mine.Content = "changed by the host afterwards";
        await host.RunAsync();

        Assert.That(Content(host, "new.css"), Is.EqualTo("n"));
        Assert.That(_events, Is.Empty);
        Assert.That(Field<List<string>>(host, "_openFiles"), Is.Empty, "no tab is opened for it");
    }

    [Test]
    public async Task Applying_leaves_other_unsaved_files_to_be_reported()
    {
        await using var host = await HostAsync(Session(F("a.css", "a"), F("b.css", "b")));
        host.Type("b.css", "typed");

        Assert.That(await Apply(host, F("a.css", "x")), Is.True);
        await host.RunAsync();

        Assert.That(_events, Is.EqualTo(new[] { "saved b.css=typed" }));
    }

    [Test]
    public async Task Applying_over_typed_text_is_refused()
    {
        await using var host = await HostAsync(Session(F("a.css", "a")));
        host.Type("a.css", "ab");

        Assert.That(await Apply(host, F("a.css", "x"), expected: "a"), Is.False);

        Assert.That(Content(host, "a.css"), Is.EqualTo("ab"));
        Assert.That(host.Monaco.Values, Does.Contain("ab").And.None.EqualTo("x"));
        await host.RunAsync();
        Assert.That(_events, Is.EqualTo(new[] { "saved a.css=ab" }));
    }

    [TestCase("\uFEFFl1\r\nl2", "l1\nl2")]
    [TestCase("l1\nl2", "\uFEFFl1\r\nl2")]
    public async Task Applying_takes_an_expected_text_that_differs_in_line_ends_and_byte_order_mark_only(string expected, string held)
    {
        await using var host = await HostAsync(Session(F("a.css", held)));
        host.Type("a.css", held.TrimStart('\uFEFF').Replace("\r\n", "\n")); // as monaco hands it back

        Assert.That(await Apply(host, F("a.css", "x"), expected), Is.True);
        Assert.That(Content(host, "a.css"), Is.EqualTo("x"));
    }

    [Test]
    public async Task Applying_expects_no_text_of_a_file_that_is_not_there()
    {
        await using var host = await HostAsync(Session());
        Assert.That(await Apply(host, F("gone.css", "x"), expected: "a"), Is.False, "the user deleted it meanwhile");
        Assert.That(await Apply(host, F("gone.css", "x"), expected: ""), Is.True);
    }

    [Test]
    public async Task Applying_waits_for_a_running_report()
    {
        var held = new TaskCompletionSource();
        await using var host = await HostAsync(Session(F("a.css", "a")));
        host.Type("m1");
        _onSaved = _ => held.Task;
        var run = host.RunAsync();

        var apply = Apply(host, F("a.css", "x"));
        Assert.That(apply.IsCompleted, Is.False);
        Assert.That(Content(host, "a.css"), Is.EqualTo("a"));

        held.SetResult();
        await run;
        Assert.That(await apply, Is.True);
        await host.RunAsync();
        Assert.That(Content(host, "a.css"), Is.EqualTo("x"));
        Assert.That(_events, Is.EqualTo(new[] { $"saved {Main}=m1" }), "no second report");
    }

    [Test]
    public async Task A_handler_may_apply_without_waiting_for_itself()
    {
        EditorHost host = null;
        var applied = false;
        _onDeleted = async _ => applied = await host.Editor.ApplyFileAsync(F("a.css", "of the server"));
        await using (host = await HostAsync(Session(F("a.css", "a"))))
        {
            await host.InvokeAsync("HandleDeleteFileAsync", "a.css").WaitAsync(TimeSpan.FromSeconds(5));

            Assert.That(applied, Is.True);
            Assert.That(Content(host, "a.css"), Is.EqualTo("of the server"));
            await host.RunAsync();
            Assert.That(_events, Is.EqualTo(new[] { "deleted a.css" }), "neither handler is called again for it");
        }
    }

    [Test]
    public async Task A_file_applied_by_a_handler_is_not_told_by_the_report_that_runs()
    {
        EditorHost host = null;
        _onSaved = async f =>
        {
            if (f.Path == Main)
                await host.Editor.ApplyFileAsync(F("z.css", "of the server"));
        };
        await using (host = await HostAsync(Session(F("z.css", "z"))))
        {
            host.Type("m1");
            host.Type("z.css", "typed");
            await host.RunAsync().WaitAsync(TimeSpan.FromSeconds(10));
            await host.RunAsync();

            Assert.That(_events, Is.EqualTo(new[] { $"saved {Main}=m1" }), "the report had z.css on its list when the handler applied it");
            Assert.That(Content(host, "z.css"), Is.EqualTo("of the server"));
        }
    }

    /// <summary>The second save is in the queue before the apply: it reports what was typed until its turn, then the apply has its own.</summary>
    [Test, Combinatorial]
    public async Task Applying_behind_a_save_that_waits_comes_after_it([Values(Breakpoint.Xs, Breakpoint.Lg)] Breakpoint screen, [Values(null, "t2", "t1")] string expected)
    {
        var held = new TaskCompletionSource();
        await using var host = await HostAsync(Session(), page: screen);
        _onSaved = f => f.Content == "t1" ? held.Task : Task.CompletedTask;
        host.Monaco[Dom(screen)] = "t1";
        var first = host.RunAsync();
        host.Monaco[Dom(screen)] = "t2";
        var second = host.RunAsync();

        var apply = Apply(host, F(Main, "applied"), expected);
        Assert.That(apply.IsCompleted, Is.False);
        Assert.That(host.Monaco[Dom(screen)], Is.EqualTo("t2"));

        held.SetResult();
        await first;
        await second;
        var taken = expected != "t1";
        Assert.That(await apply, Is.EqualTo(taken));
        await host.RunAsync();

        Assert.That(_events, Is.EqualTo(new[] { $"saved {Main}=t1", $"saved {Main}=t2" }), "what was typed went to the host before, the applied text does not");
        Assert.That(host.Monaco[Dom(screen)], Is.EqualTo(taken ? "applied" : "t2"));
        Assert.That(Content(host, Main), Is.EqualTo(taken ? "applied" : "t2"));
    }

    [TestCase(Breakpoint.Xs)]
    [TestCase(Breakpoint.Lg)]
    public async Task A_file_without_an_editor_shows_what_was_applied_when_it_comes_on_screen(Breakpoint screen)
    {
        await using var host = await HostAsync(Session(F("a.css", "a")), page: screen);
        if (screen == Breakpoint.Lg) await DockAsync(host);

        Assert.That(await Apply(host, F("a.css", "x")), Is.True);
        Assert.That(TextSet(host, PlayzorJs.Editor.ApplyValue), Is.Empty, "no editor shows it right now");
        Assert.That(host.Monaco[Dom(screen)], Is.EqualTo("<h1>x</h1>"), "the file on screen is another");

        await ShowAsync(host, screen, "a.css");
        Assert.That(host.Monaco[Dom(screen, "playzor-editor-ed-2")], Is.EqualTo("x"));
        await host.RunAsync();
        Assert.That(_events, Is.Empty);

        // and now it is the file on screen
        host.Monaco[Dom(screen, "playzor-editor-ed-2")] = "x";
        Assert.That(await Apply(host, F("a.css", "y"), expected: "x"), Is.True);
        Assert.That(host.Monaco[Dom(screen, "playzor-editor-ed-2")], Is.EqualTo("y"));
        Assert.That(TextSet(host, PlayzorJs.Editor.ApplyValue), Is.EqualTo(new[] { $"{Dom(screen, "playzor-editor-ed-2")} y" }));
        await host.RunAsync();
        Assert.That(_events, Is.Empty);
        Assert.That(Content(host, Main), Is.EqualTo("<h1>x</h1>"), "on a small screen the one editor is not taken for the main file");
    }

    [Test, Combinatorial]
    public async Task Applying_during_the_start_waits_for_the_files([Values(Breakpoint.Xs, Breakpoint.Lg)] Breakpoint screen, [Values(null, "<h1>x</h1>", "other")] string expected)
    {
        var store = new SlowStore();
        await using var host = await HostAsync(Session(), page: screen, wait: false, store: store);
        Assert.That(host.Monaco, Is.Empty, "no editor before the files are known");

        var apply = Apply(host, F(Main, "applied"), expected);
        Assert.That(apply.IsCompleted, Is.False);

        store.Names.SetResult();
        await host.Added.WaitAsync(TimeSpan.FromSeconds(10));
        var taken = expected != "other";
        Assert.That(await apply, Is.EqualTo(taken));

        Assert.That(host.Monaco[Dom(screen)], Is.EqualTo(taken ? "applied" : "<h1>x</h1>"));
        Assert.That(TextSet(host, PlayzorJs.Editor.SetValue), Is.Empty);
        await host.RunAsync();
        Assert.That(Content(host, Main), Is.EqualTo(taken ? "applied" : "<h1>x</h1>"));
        Assert.That(_events, Is.Empty);
    }

    [Test]
    public async Task Applying_to_an_editor_that_left_during_the_start_changes_nothing()
    {
        var store = new SlowStore();
        var host = await HostAsync(Session(), wait: false, store: store);
        var apply = Apply(host, F(Main, "applied"));
        var remove = Remove(host, Main);

        await host.DisposeAsync();
        store.Names.SetResult();

        Assert.That(await apply, Is.False);
        Assert.That(await remove, Is.False);
    }

    [TestCase(Breakpoint.Xs)]
    [TestCase(Breakpoint.Lg)]
    public async Task A_render_after_applying_sets_no_text(Breakpoint screen)
    {
        await using var host = await HostAsync(Session(), page: screen);
        host.Monaco[Dom(screen)] = "typed";

        Assert.That(await Apply(host, F(Main, "applied")), Is.True);
        await host.InvokeAsync(() => { host.Page.Render(); return Task.CompletedTask; });
        Assert.That(host.Monaco[Dom(screen)], Is.EqualTo("applied"), "no older text returns");

        host.Monaco[Dom(screen)] = "applied and more";
        await host.InvokeAsync(() => { host.Page.Render(); return Task.CompletedTask; });
        await host.RunAsync();
        await host.InvokeAsync(() => { host.Page.Render(); return Task.CompletedTask; });

        Assert.That(host.Monaco[Dom(screen)], Is.EqualTo("applied and more"));
        Assert.That(TextSet(host, PlayzorJs.Editor.SetValue), Is.Empty);
        Assert.That(TextSet(host, PlayzorJs.Editor.ApplyValue), Is.EqualTo(new[] { $"{Dom(screen)} applied" }), "one push, by the apply");
        Assert.That(_events, Is.EqualTo(new[] { $"saved {Main}=applied and more" }));
    }

    [Test]
    public async Task An_editor_that_is_still_loading_starts_with_what_was_applied()
    {
        await using var host = await EditorHost.CreateAsync((_, _) => Task.FromResult(new CompileResult(null, [])),
            parameters: new() { [nameof(PlayzorEditor.Files)] = Session() }, page: Breakpoint.Xs); // monaco does not come up

        Assert.That(await Apply(host, F(Main, "applied")), Is.True);

        Assert.That(host.Js.Calls.Last(c => c.Name == PlayzorJs.Editor.SetPendingValue).Args, Is.EqualTo(new object[] { Mobile, "applied" }));
    }

    [Test]
    public async Task An_applied_text_the_editor_shows_already_is_not_pushed()
    {
        await using var host = await HostAsync(Session(F("a.razor", "<b/>\n@code\n{\n}")));
        host.Type("a.razor", "<b/>\n@code {\n}");

        Assert.That(await Apply(host, F("a.razor", "\uFEFF<b/>\r\n@code\r\n{\r\n}")), Is.True);

        Assert.That(TextSet(host, PlayzorJs.Editor.ApplyValue), Is.Empty);
        await host.RunAsync();
        Assert.That(_events, Is.Empty);
    }

    [Test]
    public async Task Applying_needs_a_file_with_a_path()
    {
        await using var host = await HostAsync(Session());
        Assert.That(() => host.Editor.ApplyFileAsync(null), Throws.InstanceOf<ArgumentException>());
        Assert.That(() => host.Editor.ApplyFileAsync(F(null, "x")), Throws.InstanceOf<ArgumentException>());
        Assert.That(() => host.Editor.RemoveFileAsync(""), Throws.InstanceOf<ArgumentException>());
    }

    #endregion

    #region Remove

    [Test]
    public async Task A_removed_file_is_gone_without_a_report()
    {
        await using var host = await HostAsync(Session(F("a.css", "a")));
        await host.InvokeAsync(() => host.Editor.OpenFileAsync("a.css"));
        host.Type("a.css", "typed");

        Assert.That(await Remove(host, "a.css"), Is.True);

        Assert.That(Paths(host), Is.EqualTo(new[] { Main, Packages }));
        Assert.That(Field<List<string>>(host, "_openFiles"), Has.None.EqualTo("a.css"), "its tab is closed");
        await host.RunAsync();
        Assert.That(Paths(host), Is.EqualTo(new[] { Main, Packages }), "the text of its editor does not bring it back");
        Assert.That(_events, Is.Empty);
    }

    [Test]
    public async Task A_file_applied_again_after_it_was_removed_has_the_applied_text_and_not_that_of_its_closed_tab()
    {
        await using var host = await HostAsync(Session(F("a.css", "a")));
        await host.InvokeAsync(() => host.Editor.OpenFileAsync("a.css"));
        host.Type("a.css", "typed");
        Assert.That(await Remove(host, "a.css"), Is.True);

        Assert.That(await Apply(host, F("a.css", "again")), Is.True);
        await host.RunAsync();

        Assert.That(Content(host, "a.css"), Is.EqualTo("again"));
        Assert.That(_events, Is.Empty);
    }

    [Test]
    public async Task Removing_a_file_that_is_not_there_is_done()
    {
        await using var host = await HostAsync(Session(F("a.css", "a")));
        _onDeleted = _ => throw new InvalidOperationException("server");
        await host.InvokeAsync("HandleDeleteFileAsync", "a.css");
        Assert.That(_events, Is.EqualTo(new[] { "deleted a.css" }));

        Assert.That(await Remove(host, "a.css", expected: "a"), Is.True);
        await host.RunAsync();
        Assert.That(_events, Has.Count.EqualTo(1), "the deletion that failed is not told again: the host says the file is gone");
    }

    [TestCase(Breakpoint.Xs)]
    [TestCase(Breakpoint.Lg)]
    public async Task A_removed_main_file_is_no_file_until_it_is_typed(Breakpoint screen)
    {
        await using var host = await HostAsync(Session(F("app.json", "{}")), page: screen);
        host.Monaco[Dom(screen)] = "<h1>typed</h1>";

        Assert.That(await Remove(host, Main), Is.True);

        Assert.That(Paths(host), Is.EqualTo(new[] { Packages, "app.json" }));
        Assert.That(host.Monaco[Dom(screen)], Is.Empty, "its tab stays, empty");
        Assert.That(Active(host), Is.EqualTo(Main));
        if (screen == Breakpoint.Lg)
            Assert.That(await TabsAsync(host), Does.Contain("ed:" + Main));
        else
            Assert.That(Select(host), Does.Contain(Main));
        await host.RunAsync();
        Assert.That(Paths(host), Is.EqualTo(new[] { Packages, "app.json" }));
        Assert.That(_events, Is.Empty);

        host.Monaco[Dom(screen)] = "x";
        await host.RunAsync();
        await host.RunAsync();
        Assert.That(Content(host, Main), Is.EqualTo("x"));
        Assert.That(_events, Is.EqualTo(new[] { $"saved {Main}=x" }));
    }

    [TestCase(Breakpoint.Xs)]
    [TestCase(Breakpoint.Lg)]
    public async Task Removing_the_file_on_screen_lands_on_a_file_that_exists(Breakpoint screen)
    {
        await using var host = await HostAsync(Session(F("a.css", "a")), page: screen);
        if (screen == Breakpoint.Lg) await DockAsync(host);
        await ShowAsync(host, screen, "a.css");
        Assert.That(Active(host), Is.EqualTo("a.css"));

        Assert.That(await Remove(host, "a.css"), Is.True);
        await host.InvokeAsync(() => { host.Page.Render(); return Task.CompletedTask; });

        Assert.That(Active(host), Is.EqualTo(Main));
        if (screen == Breakpoint.Lg)
        {
            Assert.That(await TabsAsync(host), Has.None.EqualTo("ed:a.css"));
            Assert.That((await host.FindAsync<FileTree>()).Single().ActivePath, Is.EqualTo(Main));
        }
        else
        {
            Assert.That((await host.FindAsync<MudSelect<string>>()).Single().Value, Is.EqualTo(Main));
            Assert.That(Select(host), Is.EqualTo(new[] { Main }));
            Assert.That(host.Monaco[Mobile], Is.EqualTo("<h1>x</h1>"), "the one editor shows the file the select names");
        }

        await host.RunAsync();
        Assert.That(Paths(host), Is.EqualTo(new[] { Main, Packages }));
        Assert.That(Content(host, Main), Is.EqualTo("<h1>x</h1>"));
        Assert.That(_events, Is.Empty);
    }

    [TestCase(Breakpoint.Xs)]
    [TestCase(Breakpoint.Lg)]
    public async Task Removing_over_typed_text_is_refused(Breakpoint screen)
    {
        await using var host = await HostAsync(Session(F("a.css", "a")), page: screen);
        if (screen == Breakpoint.Lg) await DockAsync(host);
        await ShowAsync(host, screen, "a.css");
        var dom = Dom(screen, "playzor-editor-ed-2");
        host.Monaco[dom] = "typed";

        Assert.That(await Remove(host, "a.css", expected: "a"), Is.False);
        await host.InvokeAsync(() => { host.Page.Render(); return Task.CompletedTask; });

        Assert.That(Active(host), Is.EqualTo("a.css"));
        Assert.That(host.Monaco[dom], Is.EqualTo("typed"));
        if (screen == Breakpoint.Lg)
            Assert.That(await TabsAsync(host), Does.Contain("ed:a.css"));
        else
            Assert.That((await host.FindAsync<MudSelect<string>>()).Single().Value, Is.EqualTo("a.css"));
        await host.RunAsync();
        Assert.That(_events, Is.EqualTo(new[] { "saved a.css=typed" }));
    }

    #endregion

    #region A replaced session

    public enum Moment { BeforeTheReplacement, WhileTabsClose }

    /// <summary>
    /// A call that waits while the session is replaced was meant for the files before: it answers false, and the new
    /// session keeps the files the host has set.
    /// </summary>
    [Test, Combinatorial]
    public async Task Applying_or_removing_while_the_session_is_replaced_changes_nothing([Values] bool remove, [Values] Moment moment)
    {
        var held = new TaskCompletionSource();
        await using var host = await HostAsync(Session(F("a.css", "a")));
        await host.InvokeAsync(() => host.Editor.OpenFileAsync("a.css")); // so the replacement waits for its tab
        Task<bool> Change() => remove ? Remove(host, "a.css") : Apply(host, F("a.css", "x"));

        Task<bool> change = null;
        Task replacing = null;
        if (moment == Moment.BeforeTheReplacement)
        {
            host.Type("m1");
            _onSaved = _ => held.Task;
            var run = host.RunAsync();
            change = Change(); // behind the report
            await host.InvokeAsync(() => { replacing = host.Editor.SetFilesAsync(Session(F("a.css", "new"))); return Task.CompletedTask; });
            held.SetResult();
            await run;
        }
        else
        {
            await host.InvokeAsync(() =>
            {
                replacing = host.Editor.SetFilesAsync(Session(F("a.css", "new")));
                Assert.That(replacing.IsCompleted, Is.False, "it waits for the tab");
                change = Change();
                return Task.CompletedTask;
            });
        }

        Assert.That(await change, Is.False);
        await replacing;
        _events.Clear();
        await host.RunAsync();

        Assert.That(host.Editor.GetFiles().Select(f => (f.Path, f.Content)), Is.EqualTo(new[] { (Main, "<h1>x</h1>"), (Packages, "[]"), ("a.css", "new") }));
        Assert.That(_events, Is.Empty);
    }

    /// <summary>The handler said what the host has before it failed: that stands, there is nothing left to report again.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public async Task A_handler_that_applies_or_removes_its_own_file_and_then_fails_is_not_asked_again(bool remove)
    {
        await using var host = await HostAsync(Session(F("a.css", "a")));
        await host.InvokeAsync(() => host.Editor.OpenFileAsync("a.css"));
        _onSaved = async f =>
        {
            if (remove) await host.Editor.RemoveFileAsync(f.Path);
            else await host.Editor.ApplyFileAsync(F(f.Path, "server"));
            throw new InvalidOperationException("after it told what the host has");
        };
        host.Type("a.css", "typed");
        await host.RunAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.That(_events, Is.EqualTo(new[] { "saved a.css=typed" }));
        Assert.That(host.Snackbar.ShownSnackbars.Select(s => s.Severity), Is.EqualTo(new[] { Severity.Error }), "the user hears that the handler failed");

        _onSaved = _ => Task.CompletedTask;
        await host.RunAsync();
        await host.RunAsync();

        Assert.That(_events, Has.Count.EqualTo(1));
        Assert.That(Content(host, "a.css"), Is.EqualTo(remove ? null : "server"));
    }

    /// <summary>An editor that cannot be read may hold typed text: the host tries again.</summary>
    [Test, Combinatorial]
    public async Task Applying_or_removing_changes_nothing_when_the_editors_cannot_be_read([Values] bool remove, [Values("a", null)] string expected)
    {
        await using var host = await HostAsync(Session(F("a.css", "a")));
        await host.InvokeAsync(() => host.Editor.OpenFileAsync("a.css"));
        host.Type("a.css", "typed");
        var read = host.Js.Answers[PlayzorJs.Editor.GetValues];
        host.Js.Answers[PlayzorJs.Editor.GetValues] = _ => throw new InvalidOperationException("script");

        Assert.That(remove ? await Remove(host, "a.css", expected) : await Apply(host, F("a.css", "x"), expected), Is.False);

        Assert.That(TextSet(host, PlayzorJs.Editor.ApplyValue), Is.Empty);
        Assert.That(Field<List<string>>(host, "_openFiles"), Does.Contain("a.css"));
        host.Js.Answers[PlayzorJs.Editor.GetValues] = read;
        await host.RunAsync();
        Assert.That(Content(host, "a.css"), Is.EqualTo("typed"));
        Assert.That(_events, Is.EqualTo(new[] { "saved a.css=typed" }));
    }

    [Test]
    public async Task Applying_after_a_replacement_changes_the_new_session()
    {
        await using var host = await HostAsync(Session(F("a.css", "a")));
        await host.InvokeAsync(() => host.Editor.SetFilesAsync(Session(F("a.css", "new"))));

        Assert.That(await Apply(host, F("a.css", "x"), expected: "new"), Is.True);
        await host.RunAsync();

        Assert.That(Content(host, "a.css"), Is.EqualTo("x"));
        Assert.That(_events, Is.Empty);
    }

    #endregion

    #region The reference file

    private sealed class CountingSearch : IPlayzorApi
    {
        public int Asked { get; private set; }
        public Task<System.IO.Stream> GetPackageAsync(string packageId, string version, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<NugetResponse> SearchPackagesAsync(string searchString, int limit = 20, int skip = 0, CancellationToken cancellationToken = default)
        {
            Asked++;
            return Task.FromResult(new NugetResponse { Data = [new NugetPackage { Id = searchString, Version = "1.0.0" }] });
        }
    }

    [Test]
    public async Task The_reference_file_is_applied_and_removed_as_any_file_and_asks_no_package_search()
    {
        const string some = "[{\"id\":\"Some.Package\",\"version\":\"1.0.0\"}]";
        var api = new CountingSearch();
        await using var host = await HostAsync(Session(), api: api);
        Assert.That(api.Asked, Is.Zero);

        Assert.That(await Apply(host, F(Packages, some), expected: "[]"), Is.True);
        Assert.That(Content(host, Packages), Is.EqualTo(some));
        Assert.That(Field<NugetPackage[]>(host, "_installedPackages"), Is.Empty, "the packages panel keeps its list until the next lookup");
        Assert.That(api.Asked, Is.Zero);

        Assert.That(await Remove(host, Packages), Is.True);
        Assert.That(Paths(host), Is.EqualTo(new[] { Main }));
        Assert.That(api.Asked, Is.Zero);
        Assert.That(_events, Is.Empty);
    }

    #endregion

    #region Layout

    private const string Key = "playzor.apps.layout.remembered.v1";

    private static string Leaf(string group, int size, params string[] views) =>
        $"{{\"type\":\"leaf\",\"data\":{{\"views\":[{string.Join(",", views.Select(v => $"\"{v}\""))}],\"activeView\":\"{views[^1]}\",\"id\":\"{group}\"}},\"size\":{size}}}";

    /// <summary>A layout as dockview writes it: every panel in <paramref name="leaves"/> is one of its panels.</summary>
    private static string Layout(string active, params string[] leaves)
    {
        var ids = leaves.SelectMany(l => JObject.Parse(l)["data"]!["views"]!.Select(v => (string)v));
        var panels = string.Join(",", ids.Select(id => $"\"{id}\":{{\"id\":\"{id}\",\"contentComponent\":\"{id}\",\"title\":\"{id[(id.LastIndexOf(':') + 1)..]}\"}}"));
        return $"{{\"grid\":{{\"root\":{{\"type\":\"branch\",\"data\":[{string.Join(",", leaves)}],\"size\":800}},\"width\":1400,\"height\":800,\"orientation\":\"HORIZONTAL\"}},\"panels\":{{{panels}}},\"activeGroup\":\"{active}\"}}";
    }

    /// <summary>The panels the editor shows from the start, next to the main tab.</summary>
    private static string[] Fixed => [Leaf("2", 250, "files"), Leaf("3", 300, "errors", "console"), Leaf("4", 580, "preview")];

    private static readonly string First = Layout("1", Leaf("1", 111, "ed:" + Main), Leaf("4", 580, "preview"));
    private static readonly string Remembered = Layout("1", [Leaf("1", 777, "ed:main"), .. Fixed]);
    private static readonly string WithAppJson = Layout("1", [Leaf("1", 570, "ed:" + Main, "ed:app.json"), .. Fixed]);

    private static Dictionary<string, object> Remembering(Dictionary<string, object> more = null)
    {
        var parameters = new Dictionary<string, object>
        {
            [nameof(PlayzorEditor.RememberLayout)] = true,
            [nameof(PlayzorEditor.StateKey)] = "apps",
            [nameof(PlayzorEditor.InitialLayoutJson)] = First,
        };
        foreach (var (name, value) in more ?? [])
            parameters[name] = value;
        return parameters;
    }

    /// <summary>A browser's local storage, with everything that was written to it.</summary>
    private static (ScriptRecorder Js, Dictionary<string, string> Storage) Browser(string remembered = null)
    {
        var js = new ScriptRecorder();
        var storage = new Dictionary<string, string>();
        if (remembered != null) storage[Key] = remembered;
        js.Answers["localStorage.getItem"] = args => storage.GetValueOrDefault((string)args[0]);
        js.Answers["localStorage.setItem"] = args => { storage[(string)args[0]] = (string)args[1]; return null; };
        js.Answers["localStorage.removeItem"] = args => { storage.Remove((string)args[0]); return null; };
        return (js, storage);
    }

    private static IEnumerable<string> Written(ScriptRecorder js) =>
        js.Calls.Where(c => c.Name is "localStorage.setItem" or "localStorage.removeItem" or "localStorage.clear").Select(c => c.Args.Length > 0 ? (string)c.Args[0] : c.Name);

    private static async Task<string> StartLayoutAsync(EditorHost host) => (await host.FindAsync<MudExDockLayout>()).Single().InitialLayoutJson;

    [Test]
    public void The_key_of_the_remembered_layout_is_under_the_state_key() =>
        Assert.That(new PlayzorStorageKeys("apps").RememberedLayout, Is.EqualTo(Key));

    [Test]
    public async Task Remembering_the_layout_stores_no_file()
    {
        var (js, storage) = Browser();
        await using var host = await HostAsync([F(Main, "<h1>secret</h1>"), F(Packages, "[]"), F("app.json", "{\"secret\":1}")], Remembering(), js, Breakpoint.Lg);
        await DockAsync(host, WithAppJson);

        await host.InvokeAsync(() => host.Editor.OpenFileAsync("app.json"));
        await ReportAsync(host);
        host.Monaco[MainTab] = "<h1>secret typed</h1>";
        await host.RunAsync();
        await host.InvokeAsync("HandlePanelMoved", new DockviewMovePanelEvent("files", "2", "3", 0));
        await ReportAsync(host);

        Assert.That(Written(js).Distinct(), Is.EqualTo(new[] { Key }), "the layout and nothing else");
        Assert.That(storage.Values, Has.None.Contains("secret"));
    }

    [Test]
    public async Task A_stored_layout_names_no_file()
    {
        var (js, storage) = Browser();
        await using var host = await HostAsync(Session(F("app.json", "{}"), F("b.css", "b")), Remembering(), js, Breakpoint.Lg);
        // the second tab next to the main one, a third in a group of its own
        await DockAsync(host, Layout("5", [Leaf("1", 570, "ed:" + Main, "ed:app.json"), Leaf("5", 300, "ed:b.css"), .. Fixed]));

        await host.InvokeAsync(() => host.Editor.OpenFileAsync("app.json"));
        await ReportAsync(host);

        var stored = storage[Key];
        Assert.That(stored, Does.Contain("\"ed:main\""));
        Assert.That(stored, Does.Not.Contain(Main).And.Not.Contain("app.json").And.Not.Contain("b.css"));
        var layout = JObject.Parse(stored);
        var groups = layout.Descendants().OfType<JObject>().Where(o => o["views"] is JArray).ToList();
        Assert.That(groups.Select(g => string.Join(" ", g["views"]!.Select(v => (string)v))), Is.EqualTo(new[] { "ed:main", "files", "errors console", "preview" }), "no group is left empty");
        Assert.That(groups.Select(g => (string)g["activeView"]), Is.EqualTo(new[] { "ed:main", "files", "console", "preview" }));
        Assert.That(((JObject)layout["panels"]!).Properties().Select(p => p.Name), Is.EquivalentTo(new[] { "ed:main", "files", "errors", "console", "preview" }));
        Assert.That(layout["panels"]!["ed:main"]!.ToObject<Dictionary<string, string>>(), Is.EquivalentTo(new Dictionary<string, string> { ["id"] = "ed:main", ["contentComponent"] = "ed:main" }));
        Assert.That(layout["activeGroup"], Is.Null, "the group that had the focus is gone");
    }

    /// <summary>
    /// A layout as dockview writes it with a panel popped out and one floating: both groups are outside the grid, and
    /// the grid keeps a hidden group without views as the place the popped out panel returns to.
    /// </summary>
    private static string WithGroupsOutsideTheGrid(string main)
    {
        static JObject Outside(string id, string view, string returnsTo = null)
        {
            var group = new JObject { ["data"] = JObject.Parse(Leaf(id, 0, view))["data"], ["position"] = new JObject { ["left"] = 10, ["top"] = 10, ["width"] = 300, ["height"] = 200 } };
            if (returnsTo != null) group["gridReferenceGroup"] = returnsTo;
            return group;
        }

        var layout = JObject.Parse(Layout("1", Leaf("1", 570, main, "ed:app.json"), Leaf("2", 250, "files"), Leaf("3", 300, "errors")));
        ((JArray)layout["grid"]!["root"]!["data"]!).Add(JObject.Parse("{\"type\":\"leaf\",\"data\":{\"views\":[],\"id\":\"4\"},\"size\":580,\"visible\":false}"));
        foreach (var id in new[] { "preview", "console", "ed:b.css", "ed:c.css" })
            layout["panels"]![id] = new JObject { ["id"] = id, ["contentComponent"] = id, ["title"] = id };
        layout["floatingGroups"] = new JArray(Outside("7", "console"), Outside("8", "ed:b.css"));
        layout["popoutGroups"] = new JArray(Outside("9", "preview", returnsTo: "4"), Outside("10", "ed:c.css", returnsTo: "1"));
        return layout.ToString(Newtonsoft.Json.Formatting.None);
    }

    private static IEnumerable<string> Groups(JToken layout) =>
        (layout as JContainer)?.DescendantsAndSelf().OfType<JObject>().Where(o => o["views"] is JArray).Select(g => $"{(string)g["id"]}:{string.Join(" ", g["views"]!.Select(v => (string)v))}") ?? [];

    [Test]
    public async Task Groups_outside_the_grid_are_remembered_and_the_place_a_popped_out_panel_returns_to_stays()
    {
        var (js, storage) = Browser();
        await using (var host = await HostAsync(Session(F("app.json", "{}"), F("b.css", "b"), F("c.css", "c")), Remembering(), js, Breakpoint.Lg))
        {
            await DockAsync(host, WithGroupsOutsideTheGrid("ed:" + Main));
            await host.InvokeAsync(() => host.Editor.OpenFileAsync("app.json"));
            await ReportAsync(host);
        }

        var stored = JObject.Parse(storage[Key]);
        Assert.That(Groups(stored["grid"]), Is.EqualTo(new[] { "1:ed:main", "2:files", "3:errors", "4:" }), "the group without views was not emptied here: it stays");
        Assert.That(Groups(stored["floatingGroups"]), Is.EqualTo(new[] { "7:console" }), "the one that held the tab of a file only is gone");
        Assert.That(Groups(stored["popoutGroups"]), Is.EqualTo(new[] { "9:preview" }));
        Assert.That((string)stored["popoutGroups"]![0]!["gridReferenceGroup"], Is.EqualTo("4"));

        await using var next = await HostAsync(Session(), Remembering(), js, Breakpoint.Lg);
        var start = JObject.Parse(await StartLayoutAsync(next));
        Assert.That(Groups(start["grid"]), Is.EqualTo(new[] { $"1:ed:{Main}", "2:files", "3:errors", "4:" }));
        Assert.That(Groups(start["floatingGroups"]).Concat(Groups(start["popoutGroups"])), Is.EqualTo(new[] { "7:console", "9:preview" }));
    }

    [Test]
    public async Task The_main_tab_is_remembered_in_a_group_outside_the_grid_too()
    {
        var floating = JObject.Parse(Layout("2", [.. Fixed]));
        floating["panels"]!["ed:" + Main] = new JObject { ["id"] = "ed:" + Main, ["contentComponent"] = "ed:" + Main, ["title"] = Main };
        floating["floatingGroups"] = new JArray(new JObject { ["data"] = JObject.Parse(Leaf("7", 0, "ed:" + Main))["data"], ["position"] = new JObject() });
        var (js, storage) = Browser();
        await using var host = await HostAsync(Session(F("app.json", "{}")), Remembering(), js, Breakpoint.Lg);
        await DockAsync(host, floating.ToString(Newtonsoft.Json.Formatting.None));

        await host.InvokeAsync(() => host.Editor.OpenFileAsync("app.json"));
        await ReportAsync(host);

        Assert.That(Groups(JObject.Parse(storage[Key])["floatingGroups"]), Is.EqualTo(new[] { "7:ed:main" }));
    }

    private static int Size(string layout) => (int)JObject.Parse(layout)["grid"]!["root"]!["data"]![0]!["size"];

    /// <summary>A session stored by <c>PersistState</c>, with a layout of its own (555) or none.</summary>
    private static (ScriptRecorder Js, Dictionary<string, string> Storage) BrowserWithSession(bool ownLayout, bool remembered)
    {
        var keys = new PlayzorStorageKeys("apps");
        var (js, storage) = Browser(remembered ? Remembered : null);
        storage[keys.Code] = JsonSerializer.Serialize(new[] { F(Main, "<h1>stored</h1>") }.ToDictionary(f => f.Path));
        if (ownLayout) storage[keys.Layout] = Layout("1", [Leaf("1", 555, "ed:" + Main), .. Fixed]);
        return (js, storage);
    }

    private static Dictionary<string, object> Restoring(bool offered, bool remembering = true) => Remembering(new()
    {
        [nameof(PlayzorEditor.RememberLayout)] = remembering,
        [nameof(PlayzorEditor.PersistState)] = true,
        [nameof(PlayzorEditor.AutoRestoreState)] = !offered,
    });

    /// <summary>First is <c>InitialLayoutJson</c> (111), remembered 777, the session's own 555.</summary>
    [TestCase(true, true, 555)]
    [TestCase(true, false, 555)]
    [TestCase(false, true, 777)]
    [TestCase(false, false, 111)]
    public async Task A_restored_session_starts_with_its_own_layout_then_the_remembered_one_then_the_first(bool ownLayout, bool remembered, int expected)
    {
        var (js, _) = BrowserWithSession(ownLayout, remembered);
        await using var host = await HostAsync(null, Restoring(offered: false), js, Breakpoint.Lg);

        Assert.That(Content(host, Main), Is.EqualTo("<h1>stored</h1>"));
        Assert.That(Size(await StartLayoutAsync(host)), Is.EqualTo(expected));
    }

    [TestCase(true, true, 555)]
    [TestCase(true, false, 555)]
    [TestCase(false, true, null)]
    [TestCase(false, false, null)]
    public async Task A_session_taken_from_the_offer_brings_its_own_layout_and_otherwise_the_dock_stays(bool ownLayout, bool remembered, int? applied)
    {
        var (js, storage) = BrowserWithSession(ownLayout, remembered);
        // with every file it needs: a missing one would be added and saved on the way, and the layout with it
        storage[Keys.Code] = JsonSerializer.Serialize(new[] { F(Main, "<h1>stored</h1>"), F(Packages, "[]") }.ToDictionary(f => f.Path));
        if (!ownLayout) storage[Keys.Layout] = "not json"; // one that cannot be used is none
        await using var host = await HostAsync(null, Restoring(offered: true), js, Breakpoint.Lg);
        Assert.That(Size(await StartLayoutAsync(host)), Is.EqualTo(remembered ? 777 : 111), "until the offer is taken: as without a stored session");

        var dock = await DockAsync(host, ConsoleClosed); // the user closed a panel meanwhile
        await host.InvokeAsync(host.Editor.RestoreStoredSessionAsync);

        Assert.That(Content(host, Main), Is.EqualTo("<h1>stored</h1>"));
        Assert.That(dock.Calls.Where(c => c.Name == "fromJSON").Select(c => (int?)Size((string)c.Args[0])), Is.EqualTo(applied == null ? [] : new[] { applied }),
            "without a layout of its own the dock keeps the remembered or the first one it started with, and what the user did to it since");
        Assert.That(storage[Keys.Layout], ownLayout ? Does.Contain("555") : Is.EqualTo(ConsoleClosed), "what is on screen is there after a reload");
    }

    [Test]
    public async Task Without_remembering_the_first_layout_comes_before_that_of_a_restored_session_as_ever([Values] bool offered)
    {
        var (js, _) = BrowserWithSession(ownLayout: true, remembered: true);
        await using var host = await HostAsync(null, Restoring(offered, remembering: false), js, Breakpoint.Lg);
        Assert.That(await StartLayoutAsync(host), Is.EqualTo(First));
        if (!offered) return;

        var dock = await DockAsync(host);
        await host.InvokeAsync(host.Editor.RestoreStoredSessionAsync);
        Assert.That(dock.Calls.Where(c => c.Name == "fromJSON").Select(c => (string)c.Args[0]), Is.EqualTo(new[] { First }));
    }

    [Test]
    public async Task A_stored_layout_wins_and_a_reset_brings_the_first_one_back()
    {
        var (js, storage) = Browser(Remembered);
        await using var host = await HostAsync(Session(), Remembering(), js, Breakpoint.Lg);

        var start = JObject.Parse(await StartLayoutAsync(host));
        Assert.That((int)start["grid"]!["root"]!["data"]![0]!["size"], Is.EqualTo(777), "the stored one, although Files and InitialLayoutJson are set");
        Assert.That(start.ToString(), Does.Not.Contain("ed:main"));
        Assert.That(start["panels"]!["ed:" + Main]!.ToObject<Dictionary<string, string>>(), Is.EquivalentTo(new Dictionary<string, string>
        {
            ["id"] = "ed:" + Main, ["contentComponent"] = "ed:" + Main, ["title"] = Main,
        }));
        Assert.That(Written(js), Is.Empty, "reading it writes nothing");

        var dock = await DockAsync(host);
        await host.InvokeAsync(host.Editor.ResetLayoutAsync);

        Assert.That(storage, Is.Empty, "the stored one is removed");
        Assert.That(dock.Calls.Single(c => c.Name == "fromJSON").Args, Is.EqualTo(new object[] { First }));
    }

    [Test]
    public async Task A_stored_layout_is_for_sessions_with_another_main_file_too()
    {
        var (js, _) = Browser(Remembered);
        await using var host = await HostAsync([F(Index, "<h1>i</h1>")], Remembering(new() { [nameof(PlayzorEditor.MainFile)] = Index }), js, Breakpoint.Lg, nuGet: false);

        var panel = JObject.Parse(await StartLayoutAsync(host))["panels"]!["ed:" + Index]!;
        Assert.That((string)panel["title"], Is.EqualTo("Index.razor"));
        Assert.That(await TabsAsync(host), Does.Contain("ed:" + Index));
    }

    private static IEnumerable<TestCaseData> LayoutsToDrop()
    {
        yield return new TestCaseData("not json").SetName("{m}(not json)");
        yield return new TestCaseData("{}").SetName("{m}(empty)");
        yield return new TestCaseData("[1]").SetName("{m}(an array)");
        yield return new TestCaseData(Layout("4", Fixed)).SetName("{m}(no main tab)");
        yield return new TestCaseData(Remembered.Replace("\"views\":[\"ed:main\"]", "\"views\":[]")).SetName("{m}(the main tab in no group)");
        yield return new TestCaseData(Remembered.Replace("\"root\"", "\"trunk\"")).SetName("{m}(no grid)");
    }

    [TestCaseSource(nameof(LayoutsToDrop))]
    public async Task A_stored_layout_that_cannot_be_used_is_dropped(string remembered)
    {
        var (js, _) = Browser(remembered);
        await using var host = await HostAsync(Session(), Remembering(), js, Breakpoint.Lg);
        Assert.That(await StartLayoutAsync(host), Is.EqualTo(First));
    }

    private static IEnumerable<string> PanelsOf(string layout) => ((JObject)JObject.Parse(layout)["panels"]!).Properties().Select(p => p.Name);

    [Test]
    public async Task A_layout_with_closed_panels_is_remembered()
    {
        var (js, storage) = Browser(Remembered);
        await using var host = await HostAsync(Session(F("app.json", "{}")), Remembering(), js, Breakpoint.Lg);
        await DockAsync(host, Layout("1", Leaf("1", 570, "ed:" + Main), Leaf("2", 250, "files"), Leaf("4", 580, "preview"))); // errors and console closed

        await host.InvokeAsync(() => host.Editor.OpenFileAsync("app.json"));
        await ReportAsync(host);

        Assert.That(PanelsOf(storage[Key]), Is.EquivalentTo(new[] { "ed:main", "files", "preview" }));
    }

    /// <summary>A remembered layout in which the user closed one panel: every other fixed panel in a group of its own.</summary>
    private static string Without(string closed) =>
        Layout("1", [Leaf("1", 777, "ed:main"), .. new[] { "files", "errors", "console", "preview" }.Where(p => p != closed).Select((p, i) => Leaf($"{i + 2}", 300, p))]);

    /// <summary>What the panels menu of the tool bar lists.</summary>
    private static IEnumerable<string> PanelsMenu(EditorHost host) =>
        ((System.Collections.IEnumerable)typeof(PlayzorEditor).GetProperty("AvailablePanels", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host.Editor)!)
        .Cast<object>().Select(entry => (string)entry.GetType().GetProperty("Key")!.GetValue(entry));

    /// <summary>The packages panel is closed in every layout until it is asked for.</summary>
    [TestCase("files")]
    [TestCase("preview")]
    [TestCase("errors")]
    [TestCase("console")]
    [TestCase("packages")]
    public async Task A_panel_closed_in_the_remembered_layout_comes_back_from_the_panels_menu_and_is_remembered_again(string closed)
    {
        var (js, storage) = Browser(Without(closed));
        await using var host = await HostAsync(Session(), Remembering(), js, Breakpoint.Lg);
        var start = await StartLayoutAsync(host);
        Assert.That(start, Does.Contain("777"), "the layout with the closed panel is the one to start with");
        Assert.That(PanelsOf(start), Has.None.EqualTo(closed));
        Assert.That(PanelsMenu(host), Does.Contain(closed));

        var dock = await DockAsync(host, start);
        await host.InvokeAsync("TogglePanelAsync", closed);
        await ReportAsync(host);

        Assert.That(dock.Calls.Where(c => c.Name == "addPanelByOptions").Select(c => (string)JObject.Parse((string)c.Args[0])["id"]), Is.EqualTo(new[] { closed }));
        Assert.That(PanelsOf(storage[Key]), Does.Contain(closed).And.Contain("ed:main"));
    }

    /// <summary>A host that turned both menus off left the user no way to a closed panel: such a layout would be a dead end at every start.</summary>
    [Test]
    public async Task Without_the_panels_and_the_layout_menu_a_layout_with_a_closed_panel_is_neither_used_nor_remembered()
    {
        var noMenus = Remembering(new() { [nameof(PlayzorEditor.ToolButtons)] = PlayzorToolButtons.All & ~(PlayzorToolButtons.Panels | PlayzorToolButtons.Layout) });
        var (js, storage) = Browser(Without("files"));
        await using (var host = await HostAsync(Session(F("app.json", "{}")), noMenus, js, Breakpoint.Lg))
        {
            Assert.That(await StartLayoutAsync(host), Is.EqualTo(First));

            await DockAsync(host, Layout("1", Leaf("1", 570, "ed:" + Main), Leaf("2", 250, "files"), Leaf("3", 300, "errors"), Leaf("4", 580, "preview"))); // console closed
            await host.InvokeAsync(() => host.Editor.OpenFileAsync("app.json"));
            await ReportAsync(host);
            Assert.That(storage[Key], Is.EqualTo(Without("files")));

            await DockAsync(host, WithAppJson);
            await host.InvokeAsync(() => host.Editor.OpenFileAsync("app.json"));
            await ReportAsync(host);
            Assert.That(PanelsOf(storage[Key]), Is.EquivalentTo(new[] { "ed:main", "files", "errors", "console", "preview" }), "a layout with every panel is remembered");
        }

        await using var next = await HostAsync(Session(), noMenus, js, Breakpoint.Lg);
        Assert.That(await StartLayoutAsync(next), Does.Contain("570"), "and used");
    }

    [TestCase(PlayzorToolButtons.Panels)]
    [TestCase(PlayzorToolButtons.Layout)]
    public async Task With_one_of_the_two_menus_a_layout_with_a_closed_panel_is_used(PlayzorToolButtons menu)
    {
        var (js, _) = Browser(Without("files"));
        await using var host = await HostAsync(Session(), Remembering(new() { [nameof(PlayzorEditor.ToolButtons)] = PlayzorToolButtons.Run | menu }), js, Breakpoint.Lg);
        Assert.That(await StartLayoutAsync(host), Does.Contain("777"));
    }

    [Test]
    public async Task A_reset_brings_the_panels_closed_in_the_remembered_layout_back()
    {
        var (js, storage) = Browser(Layout("1", Leaf("1", 777, "ed:main"))); // everything closed that can be
        await using var host = await HostAsync(Session(), Remembering(new() { [nameof(PlayzorEditor.InitialLayoutJson)] = null }), js, Breakpoint.Lg);
        Assert.That(PanelsOf(await StartLayoutAsync(host)), Is.EqualTo(new[] { "ed:" + Main }));

        var dock = await DockAsync(host);
        await host.InvokeAsync(host.Editor.ResetLayoutAsync);

        Assert.That(PanelsOf((string)dock.Calls.Single(c => c.Name == "fromJSON").Args[0]), Is.EquivalentTo(new[] { "ed:" + Main, "files", "errors", "console", "preview" }));
        Assert.That(storage, Is.Empty);
    }

    /// <summary>The editor cannot know the panels a host puts into the dock (ChildContent): it leaves them where they are.</summary>
    [Test]
    public async Task A_panel_of_the_host_stays_in_the_remembered_layout()
    {
        var (js, storage) = Browser();
        await using (var host = await HostAsync(Session(F("app.json", "{}")), Remembering(), js, Breakpoint.Lg))
        {
            await DockAsync(host, Layout("1", [Leaf("1", 570, "ed:" + Main, "ed:app.json"), Leaf("9", 200, "publish"), .. Fixed]));
            await host.InvokeAsync(() => host.Editor.OpenFileAsync("app.json"));
            await ReportAsync(host);
        }

        Assert.That(PanelsOf(storage[Key]), Does.Contain("publish"));

        await using var next = await HostAsync(Session(), Remembering(), js, Breakpoint.Lg);
        Assert.That(PanelsOf(await StartLayoutAsync(next)), Is.EquivalentTo(new[] { "ed:" + Main, "publish", "files", "errors", "console", "preview" }));
    }

    [Test]
    public async Task A_stored_layout_need_not_have_a_panel_the_editor_does_not_show()
    {
        var (js, _) = Browser(Layout("1", Leaf("1", 777, "ed:main"), Leaf("4", 580, "preview")));
        await using var host = await HostAsync(Session(), Remembering(new() { [nameof(PlayzorEditor.Panels)] = PlayzorPanels.Preview }), js, Breakpoint.Lg);
        Assert.That(await StartLayoutAsync(host), Does.Contain("777"));
    }

    /// <summary>The dock has nothing to put into such a panel, it would stand there empty: the layout is used without it.</summary>
    [Test]
    public async Task A_stored_layout_is_used_without_a_panel_the_editor_does_not_show()
    {
        var (js, _) = Browser(Remembered);
        await using var host = await HostAsync(Session(), Remembering(new() { [nameof(PlayzorEditor.Panels)] = PlayzorPanels.All & ~PlayzorPanels.Console }), js, Breakpoint.Lg);

        var start = await StartLayoutAsync(host);
        Assert.That(start, Does.Contain("777").And.Not.Contain("console"));
        Assert.That(PanelsOf(start), Is.EquivalentTo(new[] { "ed:" + Main, "files", "errors", "preview" }));
        var group = JObject.Parse(start).Descendants().OfType<JObject>().Single(o => (string)o["id"] == "3" && o["views"] != null);
        Assert.That(group["views"]!.Select(v => (string)v), Is.EqualTo(new[] { "errors" }));
        Assert.That((string)group["activeView"], Is.EqualTo("errors"), "console was the tab in front");
    }

    /// <summary>Without NuGet the editor has no packages panel: one that was open when the layout was remembered goes, a closed one changes nothing.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public async Task A_stored_layout_is_used_without_the_packages_panel_when_there_is_no_nuget(bool packagesWereOpen)
    {
        var stored = packagesWereOpen
            ? Layout("1", Leaf("1", 777, "ed:main"), Leaf("2", 250, "files"), Leaf("3", 300, "errors", "console"), Leaf("5", 200, "packages"), Leaf("4", 580, "preview"))
            : Remembered;
        var (js, _) = Browser(stored);
        await using var host = await HostAsync(Session(), Remembering(), js, Breakpoint.Lg, nuGet: false);

        var start = await StartLayoutAsync(host);
        Assert.That(start, Does.Contain("777").And.Not.Contain("packages"));
        Assert.That(PanelsOf(start), Is.EquivalentTo(new[] { "ed:" + Main, "files", "errors", "console", "preview" }));
        Assert.That(JObject.Parse(start).Descendants().OfType<JObject>().Where(o => o["views"] != null).Select(o => (string)o["id"]), Is.EqualTo(new[] { "1", "2", "3", "4" }), "no group is left empty");
    }

    [Test]
    public async Task Without_remembering_a_stored_layout_is_neither_read_nor_written()
    {
        var (js, _) = Browser(Remembered);
        await using var host = await HostAsync(Session(F("app.json", "{}")), Remembering(new() { [nameof(PlayzorEditor.RememberLayout)] = false }), js, Breakpoint.Lg);
        await DockAsync(host, First);

        await host.InvokeAsync(() => host.Editor.OpenFileAsync("app.json"));
        await ReportAsync(host);
        await host.InvokeAsync(host.Editor.ResetLayoutAsync);

        Assert.That(await StartLayoutAsync(host), Is.EqualTo(First));
        Assert.That(js.Calls.Select(c => c.Name), Has.None.StartsWith("localStorage."));
    }

    [Test]
    public async Task With_a_stored_session_the_remembered_layout_is_kept_next_to_its_own()
    {
        var mine = WithAppJson;
        var (js, storage) = Browser();
        await using var host = await HostAsync(null, Remembering(new() { [nameof(PlayzorEditor.PersistState)] = true }), js, Breakpoint.Lg);
        await DockAsync(host, mine);
        await host.InvokeAsync("HandleCreateFileAsync", "app.json");
        await ReportAsync(host);

        var keys = new PlayzorStorageKeys("apps");
        Assert.That(storage[keys.Layout], Is.EqualTo(mine), "as without remembering: with its tabs");
        Assert.That(storage[Key], Does.Contain("ed:main").And.Not.Contain("app.json"));
    }

    /// <summary>With <c>PersistState</c> off the layout is all the editor may write, whatever happens and whenever.</summary>
    [Test, Combinatorial]
    public async Task Remembering_the_layout_writes_nothing_else_at_any_moment([Values(Breakpoint.Xs, Breakpoint.Lg)] Breakpoint screen, [Values] bool leavesDuringTheStart)
    {
        var (js, storage) = Browser();
        var store = new SlowStore();
        var host = await HostAsync(Session(F("app.json", "{\"secret\":1}")), Remembering(), js, screen, wait: false, store: store);
        if (leavesDuringTheStart)
        {
            await host.DisposeAsync();
            store.Names.SetResult();
            await Task.Delay(50);
            Assert.That(Written(js), Is.Empty);
            return;
        }

        var run = host.RunAsync(); // ctrl+s before the files are known
        store.Names.SetResult();
        await host.Added.WaitAsync(TimeSpan.FromSeconds(10));
        await run;
        Assert.That(Written(js), Is.Empty, "the start and a run write nothing");

        if (screen == Breakpoint.Lg)
            await DockAsync(host, WithAppJson);
        host.Monaco[Dom(screen)] = "<h1>secret typed</h1>";
        await host.InvokeAsync(() => host.Editor.OpenFileAsync("app.json"));
        await ReportAsync(host);
        await host.InvokeAsync("HandleCreateFileAsync", "new.css");
        await host.InvokeAsync("HandleRenameFileAsync", ("new.css", "other.css"));
        await host.InvokeAsync("HandleDeleteFileAsync", "other.css");
        Assert.That(await Apply(host, F("app.json", "{\"secret\":2}")), Is.True);
        Assert.That(await Remove(host, "app.json"), Is.True);
        await host.InvokeAsync(() => host.Editor.SetFilesAsync(Session(F("app.json", "{\"secret\":3}"))));
        await host.RunAsync();
        await host.DisposeAsync();

        Assert.That(Written(js).Distinct(), screen == Breakpoint.Lg ? Is.EqualTo(new[] { Key }) : Is.Empty, "a small screen has no dock");
        foreach (var file in new[] { "secret", "app.json", "css" })
            Assert.That(storage.Values, Has.None.Contains(file));
    }

    /// <summary>What the script reports when the layout of the dock has changed and the hand is off it.</summary>
    private static Task ChangedAsync(EditorHost host, string layout) => host.InvokeAsync(() => host.Editor.HandleLayoutChangedAsync(layout));

    /// <summary>The report of the script after what the user did just now.</summary>
    private static async Task ReportAsync(EditorHost host)
    {
        if ((await host.FindAsync<MudExDockLayout>()).SingleOrDefault()?.JsReference is Dock dock)
            await ChangedAsync(host, dock.Layout);
    }

    private static Dictionary<string, object> Persisting(bool session, bool remember, Dictionary<string, object> more = null) =>
        Remembering(new(more ?? []) { [nameof(PlayzorEditor.PersistState)] = session, [nameof(PlayzorEditor.RememberLayout)] = remember, [nameof(PlayzorEditor.AutoRestoreState)] = true });

    private static readonly PlayzorStorageKeys Keys = new("apps");

    [Test, Combinatorial]
    public async Task A_panel_the_user_closes_is_gone_from_the_stored_layouts([Values("files", "preview", "errors", "console", "packages")] string closed, [Values] bool session, [Values] bool remember)
    {
        var (js, storage) = BrowserWithSession(ownLayout: false, remembered: false);
        var parameters = Persisting(session, remember, new() { [nameof(PlayzorEditor.InitialLayoutJson)] = null });
        await using var host = await HostAsync(null, parameters, js, Breakpoint.Lg);
        string[] all = ["files", "preview", "errors", "console", "packages"];
        string[] left = [.. all.Where(p => p != closed)];
        await DockAsync(host, Layout("1", [Leaf("1", 570, "ed:" + Main), .. left.Select((p, i) => Leaf($"{i + 2}", 300, p))]));

        await host.InvokeAsync(() => { typeof(PlayzorEditor).GetMethod("HandlePanelRemoved", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(host.Editor, [closed]); return Task.CompletedTask; });
        await ChangedAsync(host, Layout("1", [Leaf("1", 570, "ed:" + Main), .. left.Select((p, i) => Leaf($"{i + 2}", 300, p))]));

        Assert.That(storage.ContainsKey(Keys.Layout), Is.EqualTo(session));
        Assert.That(storage.ContainsKey(Key), Is.EqualTo(remember));
        if (session) Assert.That(PanelsOf(storage[Keys.Layout]), Is.EquivalentTo(left.Append("ed:" + Main)));
        if (remember) Assert.That(PanelsOf(storage[Key]), Is.EquivalentTo(left.Append("ed:main")));
        if (!session && !remember) Assert.That(Written(js), Is.Empty);

        await using var next = await HostAsync(null, parameters, js, Breakpoint.Lg);
        string[] first = ["files", "preview", "errors", "console"];
        Assert.That(PanelsOf(await StartLayoutAsync(next)), Is.EquivalentTo((session || remember ? left : first).Append("ed:" + Main)), "after a reload");
    }

    [Test]
    public async Task A_layout_being_put_back_stores_nothing_of_what_it_tears_down()
    {
        var (js, storage) = Browser();
        await using var host = await HostAsync(Session(), Remembering(), js, Breakpoint.Lg);
        var dock = await DockAsync(host, WithAppJson);
        dock.WhileRestoring = async () =>
        {
            await ChangedAsync(host, Layout("1", Leaf("1", 570, "ed:" + Main)));
            await host.InvokeAsync("HandlePanelMoved", new DockviewMovePanelEvent("files", "2", "3", 0));
        };

        await host.InvokeAsync(host.Editor.ResetLayoutAsync);

        Assert.That(dock.Calls.Select(c => c.Name), Does.Contain("fromJSON"));
        Assert.That(storage, Is.Empty);
        Assert.That(js.Calls.Last(c => c.Name.StartsWith("Playzor.Dock.")).Name, Is.EqualTo(PlayzorJs.Dock.Watch), "the changes of the restore that are not reported yet are dropped");

        await ChangedAsync(host, WithAppJson);
        Assert.That(storage.Keys, Is.EqualTo(new[] { Key }), "what the user does afterwards is stored");
    }

    [Test]
    public async Task Tabs_that_close_because_the_host_sets_other_files_are_no_change_of_the_user()
    {
        var (js, _) = Browser();
        await using var host = await HostAsync(Session(F("app.json", "{}")), Remembering(), js, Breakpoint.Lg);
        await DockAsync(host, WithAppJson);
        await host.InvokeAsync(() => host.Editor.OpenFileAsync("app.json"));
        await ReportAsync(host);
        Assert.That(js.Calls.Select(c => c.Name), Has.None.EqualTo(PlayzorJs.Dock.Watch));

        await host.InvokeAsync(() => host.Editor.SetFilesAsync(Session()));

        Assert.That(js.Calls.Count(c => c.Name == PlayzorJs.Dock.Watch), Is.EqualTo(1), "the watch starts anew, and what it had not reported yet is dropped");
    }

    /// <summary>While the window of a popped out panel opens, the dock lists the panel and no group has it: put back, it would be gone.</summary>
    [Test]
    public async Task A_layout_with_a_panel_on_its_way_is_not_stored()
    {
        var (js, _) = BrowserWithSession(ownLayout: false, remembered: false);
        await using var host = await HostAsync(null, Persisting(true, true), js, Breakpoint.Lg);
        var halfway = JObject.Parse(WithAppJson);
        halfway["panels"]!["packages"] = new JObject { ["id"] = "packages", ["contentComponent"] = "packages" };
        await DockAsync(host, halfway.ToString(Newtonsoft.Json.Formatting.None));

        await ChangedAsync(host, halfway.ToString(Newtonsoft.Json.Formatting.None));
        await host.InvokeAsync("HandlePanelMoved", new DockviewMovePanelEvent("files", "2", "3", 0));
        await ReportAsync(host);

        Assert.That(Written(js), Is.Empty);
    }

    [Test]
    public async Task A_disposed_editor_stores_no_layout()
    {
        var (js, _) = Browser();
        var host = await HostAsync(null, Persisting(true, true), js, Breakpoint.Lg);
        var editor = host.Editor;
        await host.DisposeAsync();

        await editor.HandleLayoutChangedAsync(WithAppJson);

        Assert.That(Written(js), Is.Empty);
        Assert.That(js.Calls.Select(c => c.Name), Does.Contain(PlayzorJs.Dock.Unwatch));
    }

    [TestCase(PlayzorJs.Dispose, PlayzorJs.Dock.Unwatch)]
    [TestCase(PlayzorJs.Dock.Unwatch, PlayzorJs.Dispose)]
    public async Task A_script_that_fails_while_disposing_does_not_keep_the_other_one_from_running(string failing, string other)
    {
        var (js, _) = Browser();
        var host = await HostAsync(null, Persisting(true, true), js, Breakpoint.Lg);
        js.Answers[failing] = _ => throw new JSException("gone");

        await host.DisposeAsync();

        Assert.That(js.Calls.Select(c => c.Name), Does.Contain(other));
    }

    /// <summary>The layout in storage belongs to the files next to it: with the default snippet on screen it is that of the offered session.</summary>
    [Test]
    public async Task The_layout_of_an_offered_session_stays_until_another_session_is_stored()
    {
        var (js, storage) = BrowserWithSession(ownLayout: true, remembered: false);
        await using var host = await HostAsync(null, Persisting(true, false, new() { [nameof(PlayzorEditor.InitialLayoutJson)] = null }), js, Breakpoint.Lg);
        await using var offering = await HostAsync(null, Remembering(new() { [nameof(PlayzorEditor.PersistState)] = true, [nameof(PlayzorEditor.InitialLayoutJson)] = null }), js, Breakpoint.Lg);
        var mine = Layout("1", Leaf("1", 222, "ed:" + Main), Leaf("4", 580, "preview"));
        await DockAsync(offering, mine);

        await ChangedAsync(offering, mine);
        Assert.That(Size(storage[Keys.Layout]), Is.EqualTo(555));
        Assert.That(storage, Does.ContainKey(Key), "the remembered one belongs to no session");

        await offering.RunAsync();
        Assert.That(Size(storage[Keys.Layout]), Is.EqualTo(222), "stored with the files it belongs to");
        await ChangedAsync(offering, Layout("1", Leaf("1", 333, "ed:" + Main)));
        Assert.That(Size(storage[Keys.Layout]), Is.EqualTo(333));

        await ChangedAsync(host, Layout("1", Leaf("1", 444, "ed:" + Main)));
        Assert.That(Size(storage[Keys.Layout]), Is.EqualTo(444), "a restored session is the stored one");
    }

    private static readonly string ConsoleClosed = Layout("1", Leaf("1", 222, "ed:" + Main), Leaf("2", 250, "files"), Leaf("3", 300, "errors"), Leaf("4", 580, "preview"));

    /// <summary>What the user does to the layout on the greeting, whichever way the editor hears of it, is not done to the offered session.</summary>
    [TestCase("moved")]
    [TestCase("toggled")]
    [TestCase("saved layout")]
    [TestCase("reset")]
    public async Task No_way_to_change_the_layout_changes_that_of_an_offered_session(string way)
    {
        var (js, storage) = BrowserWithSession(ownLayout: true, remembered: false);
        storage[Keys.OpenFiles] = "[\"app.json\"]";
        storage[Keys.NamedLayouts] = JsonSerializer.Serialize(new Dictionary<string, string> { ["mine"] = ConsoleClosed });
        await using var host = await HostAsync(null, Remembering(new() { [nameof(PlayzorEditor.PersistState)] = true }), js, Breakpoint.Lg);
        await DockAsync(host, ConsoleClosed);

        switch (way)
        {
            case "moved":
                await host.InvokeAsync("HandlePanelMoved", new DockviewMovePanelEvent("files", "2", "3", 0));
                break;
            case "toggled":
                await host.InvokeAsync("TogglePanelAsync", "console");
                break;
            case "saved layout":
                await host.InvokeAsync("LoadNamedLayoutsAsync");
                await host.InvokeAsync("ApplyNamedLayoutAsync", "mine");
                break;
            default:
                await host.InvokeAsync(host.Editor.ResetLayoutAsync);
                break;
        }

        await ReportAsync(host);

        Assert.That(host.Editor.HasStoredSession, Is.True);
        Assert.That(storage.GetValueOrDefault(Keys.Layout), Does.Contain("555"));
        Assert.That(storage.GetValueOrDefault(Keys.OpenFiles), Is.EqualTo("[\"app.json\"]"));
        Assert.That(PanelsOf(storage[Key]), Does.Contain("ed:main"), "the remembered one is the user's own");
    }

    private static Dictionary<string, object> NoMenus(bool remember = false) =>
        Persisting(true, remember, new() { [nameof(PlayzorEditor.ToolButtons)] = PlayzorToolButtons.All & ~(PlayzorToolButtons.Panels | PlayzorToolButtons.Layout), [nameof(PlayzorEditor.InitialLayoutJson)] = null });

    [TestCase("closed")]
    [TestCase("moved")]
    [TestCase("opened")]
    public async Task Without_the_panels_and_the_layout_menu_a_closed_panel_is_not_stored_with_the_session_either(string way)
    {
        var (js, storage) = BrowserWithSession(ownLayout: true, remembered: false);
        storage[Keys.Code] = JsonSerializer.Serialize(Session(F("app.json", "{}")).ToDictionary(f => f.Path));
        await using (var host = await HostAsync(null, NoMenus(), js, Breakpoint.Lg))
        {
            var dock = await DockAsync(host, ConsoleClosed);
            if (way == "moved") await host.InvokeAsync("HandlePanelMoved", new DockviewMovePanelEvent("files", "2", "3", 0));
            if (way == "opened") await host.InvokeAsync(() => host.Editor.OpenFileAsync("app.json"));
            await ReportAsync(host);
            Assert.That(Size(storage[Keys.Layout]), Is.EqualTo(555));

            await using var next = await HostAsync(null, NoMenus(), js, Breakpoint.Lg);
            Assert.That(PanelsOf(await StartLayoutAsync(next)), Does.Contain("console"));
            Assert.That(await TabsAsync(next), Has.None.EqualTo("ed:app.json"), "a file without a tab in the layout could never be opened");

            dock.Layout = WithAppJson;
            await ReportAsync(host);
        }

        Assert.That(Size(storage[Keys.Layout]), Is.EqualTo(570), "with every panel there it is stored");
    }

    [Test]
    public async Task Without_the_panels_and_the_layout_menu_a_session_stored_with_a_closed_panel_starts_with_the_first_layout()
    {
        var (js, storage) = BrowserWithSession(ownLayout: false, remembered: false);
        storage[Keys.Layout] = ConsoleClosed;

        await using var host = await HostAsync(null, NoMenus(), js, Breakpoint.Lg);

        Assert.That(PanelsOf(await StartLayoutAsync(host)), Does.Contain("console"));
    }

    /// <summary>A session is its files: before they are stored there is none a layout could belong to.</summary>
    [Test]
    public async Task The_layout_of_the_session_starts_with_its_first_save([Values] bool remember, [Values] bool restores)
    {
        var (js, storage) = Browser();
        var parameters = Persisting(true, remember, new() { [nameof(PlayzorEditor.InitialLayoutJson)] = null });
        parameters[nameof(PlayzorEditor.AutoRestoreState)] = restores;
        await using (var visit = await HostAsync(null, parameters, js, Breakpoint.Lg))
        {
            await DockAsync(visit, ConsoleClosed);
            await visit.InvokeAsync("HandlePanelMoved", new DockviewMovePanelEvent("files", "2", "3", 0));
            await ReportAsync(visit);
            Assert.That(storage.Keys, Is.EquivalentTo(remember ? new[] { Key } : []));
        }

        await using var host = await HostAsync(null, parameters, js, Breakpoint.Lg);
        Assert.That(host.Editor.HasStoredSession, Is.False, "a layout is no session to offer");
        Assert.That(PanelsOf(await StartLayoutAsync(host)).Contains("console"), Is.EqualTo(!remember));
        await DockAsync(host, ConsoleClosed);
        await host.RunAsync();
        Assert.That(storage, Does.ContainKey(Keys.Code));
        Assert.That(storage.GetValueOrDefault(Keys.Layout), Is.EqualTo(ConsoleClosed), "the first save takes the layout on screen along");
    }

    /// <summary>Console closed on the first visit, reload, run, reload: it was there when the user left.</summary>
    [Test]
    public async Task A_layout_without_a_session_never_comes_back()
    {
        var (js, storage) = Browser();
        var parameters = Persisting(true, false, new() { [nameof(PlayzorEditor.InitialLayoutJson)] = null });
        await using (var visit = await HostAsync(null, parameters, js, Breakpoint.Lg))
        {
            await DockAsync(visit, ConsoleClosed);
            await ReportAsync(visit);
        }

        storage[Keys.Layout] = ConsoleClosed; // as the version before stored it
        await using (var host = await HostAsync(null, parameters, js, Breakpoint.Lg))
        {
            var start = await StartLayoutAsync(host);
            Assert.That(PanelsOf(start), Does.Contain("console"));
            await DockAsync(host, start);
            await host.RunAsync();
        }

        await using var next = await HostAsync(null, parameters, js, Breakpoint.Lg);
        Assert.That(PanelsOf(await StartLayoutAsync(next)), Does.Contain("console"));
    }

    /// <summary>Nothing to store in place of the layout before: that one belongs to other files.</summary>
    [TestCase(Breakpoint.Xs)]
    [TestCase(Breakpoint.Lg)]
    public async Task The_first_save_without_a_layout_to_read_takes_the_one_before_away(Breakpoint screen)
    {
        var (js, storage) = BrowserWithSession(ownLayout: true, remembered: false);
        await using var host = await HostAsync(null, Remembering(new() { [nameof(PlayzorEditor.PersistState)] = true, [nameof(PlayzorEditor.RememberLayout)] = false }), js, screen);

        await host.RunAsync();

        Assert.That(storage, Does.ContainKey(Keys.Code).And.Not.ContainKey(Keys.Layout));
    }

    [Test]
    public async Task A_session_taken_from_the_offer_is_the_stored_one()
    {
        var (js, storage) = BrowserWithSession(ownLayout: true, remembered: false);
        // with every file it needs: a missing one would be added and saved on the way
        storage[Keys.Code] = JsonSerializer.Serialize(new[] { F(Main, "<h1>stored</h1>"), F(Packages, "[]") }.ToDictionary(f => f.Path));
        await using var host = await HostAsync(null, Remembering(new() { [nameof(PlayzorEditor.PersistState)] = true }), js, Breakpoint.Lg);
        await DockAsync(host); // the dock has nothing to say yet: windows of the layout are opening

        await host.InvokeAsync(host.Editor.RestoreStoredSessionAsync);
        Assert.That(Size(storage[Keys.Layout]), Is.EqualTo(555), "its layout stays with it");

        await ChangedAsync(host, ConsoleClosed);
        Assert.That(Size(storage[Keys.Layout]), Is.EqualTo(222));
    }

    [TestCase("no json")]
    [TestCase(null)]
    public async Task A_saved_layout_that_cannot_be_used_says_so(string saved)
    {
        var (js, storage) = Browser();
        storage[Keys.NamedLayouts] = JsonSerializer.Serialize(new Dictionary<string, string> { ["mine"] = saved ?? Layout("1", [Leaf("1", 570, "ed:Other.razor"), .. Fixed]) });
        await using var host = await HostAsync(Session(), Remembering(), js, Breakpoint.Lg);
        var dock = await DockAsync(host);

        await host.InvokeAsync("LoadNamedLayoutsAsync");
        await host.InvokeAsync("ApplyNamedLayoutAsync", "mine");

        Assert.That(dock.Calls.Select(c => c.Name), Has.None.EqualTo("fromJSON"));
        Assert.That(host.Snackbar.ShownSnackbars.Count(), Is.EqualTo(1));
    }

    private static readonly string WithDeadPanels = Layout("5",
        Leaf("1", 555, "ed:" + Main, "ed:app.json", "ed:gone.css"), Leaf("5", 200, "packages"), Leaf("2", 250, "files"), Leaf("3", 300, "console", "errors"), Leaf("4", 580, "preview"), Leaf("9", 200, "publish"));

    private static void AssertNoDeadPanels(string layout, params string[] tabs)
    {
        Assert.That(PanelsOf(layout), Is.EquivalentTo(new[] { "ed:" + Main, "files", "errors", "preview", "publish" }.Concat(tabs)));
        Assert.That(Groups(JObject.Parse(layout)), Is.EqualTo(new[] { "1:" + string.Join(" ", tabs.Prepend("ed:" + Main)), "2:files", "3:errors", "4:preview", "9:publish" }));
        Assert.That(JObject.Parse(layout)["activeGroup"], Is.Null);
        Assert.That(Size(layout), Is.EqualTo(555), "the rest stays");
    }

    /// <summary>No NuGet, and a host without the console: the dock could fill those panels with nothing.</summary>
    [Test, Combinatorial]
    public async Task A_layout_from_any_source_shows_no_panel_the_editor_does_not_have([Values("session", "offered", "first", "reset", "saved")] string source, [Values] bool remember)
    {
        var (js, storage) = Browser();
        var parameters = Persisting(true, remember, new() { [nameof(PlayzorEditor.Panels)] = PlayzorPanels.All & ~PlayzorPanels.Console });
        parameters[nameof(PlayzorEditor.AutoRestoreState)] = source != "offered";
        parameters[nameof(PlayzorEditor.InitialLayoutJson)] = source is "first" or "reset" ? WithDeadPanels : null;
        if (source is "session" or "offered")
        {
            storage[Keys.Code] = JsonSerializer.Serialize(Session(F("app.json", "{}")).ToDictionary(f => f.Path));
            storage[Keys.OpenFiles] = "[\"app.json\"]";
            storage[Keys.Layout] = WithDeadPanels;
        }

        await using var host = await HostAsync(null, parameters, js, Breakpoint.Lg, nuGet: false);
        if (source is "session" or "first")
        {
            AssertNoDeadPanels(await StartLayoutAsync(host), source == "session" ? ["ed:app.json"] : []);
            return;
        }

        var dock = await DockAsync(host);
        if (source == "saved")
        {
            storage[Keys.NamedLayouts] = JsonSerializer.Serialize(new Dictionary<string, string> { ["mine"] = WithDeadPanels });
            await host.InvokeAsync("LoadNamedLayoutsAsync");
            await host.InvokeAsync("ApplyNamedLayoutAsync", "mine");
        }
        else
        {
            await host.InvokeAsync(source == "reset" ? host.Editor.ResetLayoutAsync : host.Editor.RestoreStoredSessionAsync);
        }

        AssertNoDeadPanels((string)dock.Calls.Single(c => c.Name == "fromJSON").Args[0], source == "offered" ? ["ed:app.json"] : []);
    }

    [TestCase("no json")]
    [TestCase("{\"grid\":{},\"panels\":{}}")]
    [TestCase("main tab in no group")]
    [TestCase(null)]
    public async Task A_layout_of_a_session_that_cannot_be_used_is_dropped(string stored)
    {
        if (stored == "main tab in no group") stored = Layout("1", [Leaf("1", 570, "ed:" + Main), .. Fixed]).Replace($"\"views\":[\"ed:{Main}\"]", "\"views\":[]");
        var (js, storage) = BrowserWithSession(ownLayout: true, remembered: true);
        storage[Keys.Layout] = stored ?? Layout("4", Fixed); // no main tab

        await using var host = await HostAsync(null, Persisting(true, true), js, Breakpoint.Lg);

        Assert.That(Size(await StartLayoutAsync(host)), Is.EqualTo(777), "as a session without a layout: the remembered one");
    }

    [Test]
    public async Task A_first_layout_of_which_nothing_is_left_gives_way_to_the_built_in_one()
    {
        await using var host = await HostAsync(Session(), new() { [nameof(PlayzorEditor.InitialLayoutJson)] = Layout("4", Leaf("4", 580, "packages")) }, page: Breakpoint.Lg, nuGet: false);

        Assert.That(PanelsOf(await StartLayoutAsync(host)), Is.EquivalentTo(new[] { "ed:" + Main, "files", "errors", "console", "preview" }));
    }

    /// <summary>A host may show the preview alone: its own layout needs no main tab.</summary>
    [Test]
    public async Task The_first_layout_of_the_host_need_not_have_the_main_tab()
    {
        var preview = Layout("4", Leaf("4", 580, "preview"));
        await using var host = await HostAsync(Session(), new() { [nameof(PlayzorEditor.InitialLayoutJson)] = preview }, page: Breakpoint.Lg);

        Assert.That(await StartLayoutAsync(host), Is.EqualTo(preview));
    }

    #endregion

    private sealed class SlowStore : IPlayzorSnippetStore
    {
        public TaskCompletionSource Names { get; } = new();

        public async Task<IReadOnlyList<string>> GetSampleNamesAsync(CancellationToken cancellationToken = default)
        {
            await Names.Task;
            return [];
        }

        public Task<string> SaveAsync(IEnumerable<CodeFile> files, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IEnumerable<CodeFile>> LoadAsync(string snippetId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IEnumerable<CodeFile>> LoadSampleAsync(string sampleName, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
