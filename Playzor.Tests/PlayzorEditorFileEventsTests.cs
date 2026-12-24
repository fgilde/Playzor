using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using MudBlazor.Extensions.Components;
using NUnit.Framework;
using Playzor.Blazor.Editor.Components;
using Playzor.Blazor.Editor.Core;
using Playzor.Compiler;
using Playzor.Core;
using Playzor.Core.Api;

namespace Playzor.Tests;

/// <summary>What the editor tells its host about single files.</summary>
[TestFixture]
public class PlayzorEditorFileEventsTests
{
    private const string Main = CoreConstants.MainComponentFilePath;
    private const string Packages = CoreConstants.PackageRef;

    private static CodeFile F(string path, string content) => new() { Path = path, Content = content };
    private static CodeFile[] Session(params CodeFile[] more) => [F(Main, "<h1>x</h1>"), F(Packages, "[]"), .. more];
    private static UploadableFile Upload(string name, string content = "x") => new() { FileName = name, Data = Encoding.UTF8.GetBytes(content) };

    private readonly List<string> _events = [];
    private Func<CodeFile, Task> _onSaved;

    [SetUp]
    public void SetUp()
    {
        _events.Clear();
        _onSaved = _ => Task.CompletedTask;
    }

    private Task<EditorHost> HostAsync(CodeFile[] files, Dictionary<string, object> more = null, ScriptRecorder js = null, Action onHandler = null, IPlayzorApi api = null)
    {
        var parameters = new Dictionary<string, object>
        {
            [nameof(PlayzorEditor.Files)] = files,
            [nameof(PlayzorEditor.OnFileSaved)] = EventCallback.Factory.Create<CodeFile>(this, async f =>
            {
                _events.Add($"saved {f.Path}={f.Content}");
                await _onSaved(f);
            }),
            [nameof(PlayzorEditor.OnFileDeleted)] = EventCallback.Factory.Create<string>(this, p => _events.Add($"deleted {p}")),
        };
        foreach (var (name, value) in more ?? [])
            parameters[name] = value;
        return EditorHost.CreateAsync((_, _) => { onHandler?.Invoke(); return Task.FromResult(new CompileResult(null, [])); }, parameters: parameters, js: js, api: api);
    }

    [Test]
    public async Task Files_the_host_sets_are_not_reported_and_an_edit_is_reported_once()
    {
        await using var host = await HostAsync(Session(F("old.json", "1")));
        await host.InvokeAsync(() => host.Editor.SetFilesAsync(Session(F("app.json", "{}"))));

        await host.RunAsync();
        Assert.That(_events, Is.Empty);

        host.Type("<h1>y</h1>");
        await host.RunAsync();
        await host.RunAsync();
        Assert.That(_events, Is.EqualTo(new[] { $"saved {Main}=<h1>y</h1>" }));
    }

    [Test]
    public async Task Files_the_editor_adds_are_reported_with_the_first_save_and_not_while_it_loads()
    {
        await using var host = await HostAsync([F(Main, "<h1>x</h1>")]);
        Assert.That(_events, Is.Empty);

        await host.InvokeAsync(() => host.Editor.SetFilesAsync([F("app.json", "{}")]));
        Assert.That(_events, Is.Empty);

        await host.RunAsync();
        Assert.That(_events.Select(e => e.Split('=')[0]), Is.EquivalentTo(new[] { $"saved {Main}", $"saved {Packages}" }));
    }

    [Test]
    public async Task An_added_a_renamed_and_a_deleted_file_are_reported()
    {
        var changed = 0;
        await using var host = await HostAsync(Session(), new() { [nameof(PlayzorEditor.FilesChanged)] = EventCallback.Factory.Create<IEnumerable<CodeFile>>(this, _ => changed++) });

        await host.InvokeAsync("HandleCreateFileAsync", "a.json");
        Assert.That(_events, Is.EqualTo(new[] { "saved a.json=" }));

        _events.Clear();
        changed = 0;
        await host.InvokeAsync("HandleRenameFileAsync", ("a.json", "b.json"));
        Assert.That(_events, Is.EqualTo(new[] { "deleted a.json", "saved b.json=" }));
        Assert.That(changed, Is.EqualTo(1), "a rename raises FilesChanged");

        _events.Clear();
        await host.InvokeAsync("HandleDeleteFileAsync", "b.json");
        Assert.That(_events, Is.EqualTo(new[] { "deleted b.json" }));
    }

    [Test]
    public async Task A_file_the_host_cannot_store_is_shown_and_reported_again_and_the_run_goes_on()
    {
        var runs = 0;
        await using var host = await HostAsync(Session(), onHandler: () => runs++);
        host.Type("<h1>y</h1>");
        _onSaved = _ => throw new InvalidOperationException("server");

        await host.RunAsync();
        Assert.That(runs, Is.EqualTo(1));
        Assert.That(host.Snackbar.ShownSnackbars.Single().Message, Does.Contain(Main));

        _onSaved = _ => Task.CompletedTask;
        await host.RunAsync();
        await host.RunAsync();
        Assert.That(_events, Has.Count.EqualTo(2));
        Assert.That(host.Snackbar.ShownSnackbars.Count(), Is.EqualTo(1));
    }

    [Test]
    public async Task Files_left_over_from_a_replaced_session_are_not_reported()
    {
        var first = new TaskCompletionSource();
        await using var host = await HostAsync([F(Main, "<h1>x</h1>")]);
        host.Type("<h1>y</h1>");
        _onSaved = _ => first.Task;
        var run = host.RunAsync(); // two files to report, the first one hangs
        Assert.That(_events, Has.Count.EqualTo(1));

        host.Type("<h1>other</h1>");
        await host.InvokeAsync(() => host.Editor.SetFilesAsync([F(Main, "<h1>other</h1>"), F(Packages, "[]")]));
        first.SetException(new InvalidOperationException("server"));
        await run;
        await host.RunAsync();

        Assert.That(_events, Has.Count.EqualTo(1), "they would end up among the files of the new session");
    }

    [Test]
    public async Task A_restored_session_is_reported_with_the_next_save_and_not_while_it_loads()
    {
        var stored = JsonSerializer.Serialize(Session(F("app.json", "{}")).ToDictionary(f => f.Path));
        var js = new ScriptRecorder();
        js.Answers["localStorage.getItem"] = args => (string)args[0] switch
        {
            var key when key == PlayzorStorageKeys.Default.Code => stored,
            var key when key == PlayzorStorageKeys.Default.OpenFiles => "[\"app.json\"]",
            _ => null
        };
        await using var host = await HostAsync(null, new() { [nameof(PlayzorEditor.PersistState)] = true }, js);
        Assert.That(host.Editor.HasStoredSession, Is.True);

        await host.InvokeAsync(host.Editor.RestoreStoredSessionAsync);
        Assert.That(_events, Is.Empty);

        await host.RunAsync();
        Assert.That(_events, Is.EquivalentTo(new[] { $"saved {Main}=<h1>x</h1>", $"saved {Packages}=[]", "saved app.json={}" }));
    }

    [Test]
    public async Task A_save_during_a_compile_in_the_browser_reports_the_main_file_as_the_user_wrote_it()
    {
        await using var host = await HostAsync(Session(F("app.json", "{}")), new() { [nameof(PlayzorEditor.CompileHandler)] = null });
        host.Type("<h1>y</h1>");
        await host.InvokeAsync(async () =>
        {
            var run = host.Editor.TriggerCompileAsync();
            while (!run.IsCompleted)
            {
                await host.Editor.OpenFileAsync("app.json");
                await Task.Yield();
            }
            await run;
        });
        Assert.That(_events, Is.EqualTo(new[] { $"saved {Main}=<h1>y</h1>" }));
    }

    [Test]
    public async Task An_upload_replaces_the_session_and_is_reported()
    {
        await using var host = await HostAsync(Session(F("app.json", "{}")));

        await host.InvokeAsync(() => host.Editor.TakeUploadAsync([Upload(Main, "<h1>up</h1>"), Upload(Packages, "[]"), Upload(@"data\b.json", "1")]));

        Assert.That(_events, Is.EqualTo(new[] { "deleted app.json", $"saved {Main}=<h1>up</h1>", "saved data/b.json=1" }));
        Assert.That(host.Snackbar.ShownSnackbars, Is.Empty);
    }

    [Test]
    public async Task An_upload_with_nothing_usable_leaves_the_session_and_names_the_files()
    {
        await using var host = await HostAsync(Session(F("app.json", "{}")));

        await host.InvokeAsync(() => host.Editor.TakeUploadAsync([Upload("LICENSE"), Upload("img/logo.png"), Upload("img/", "")]));

        Assert.That(host.Editor.GetFiles().Select(f => (f.Path, f.Content)), Is.EqualTo(new[] { (Main, "<h1>x</h1>"), (Packages, "[]"), ("app.json", "{}") }));
        Assert.That(_events, Is.Empty);
        var shown = host.Snackbar.ShownSnackbars.Single();
        Assert.That(shown.Severity, Is.EqualTo(Severity.Warning));
        Assert.That(shown.Message, Does.EndWith(": LICENSE, img/logo.png"), "a folder entry of a zip is no file");
    }

    [Test]
    public async Task A_save_during_a_slow_report_waits_and_reports_the_newest_text()
    {
        var first = new TaskCompletionSource();
        await using var host = await HostAsync(Session(F("b.json", "b0"), F("c.json", "c0")));
        host.Type("m1");
        host.Type("b.json", "b1");
        host.Type("c.json", "c1");
        _onSaved = _ => first.Task;
        var run = host.RunAsync();

        host.Type("b.json", "b2");
        var again = host.RunAsync();
        await host.InvokeAsync(() => { _ = host.InvokeAsync("HandleDeleteFileAsync", "c.json"); return Task.CompletedTask; });
        Assert.That(_events, Is.EqualTo(new[] { $"saved {Main}=m1" }), "one report at a time");

        first.SetResult();
        await run;
        await again;
        await host.RunAsync();
        Assert.That(_events.Last(e => e.Contains("b.json")), Is.EqualTo("saved b.json=b2"));
        Assert.That(_events.Last(e => e.Contains("c.json")), Is.EqualTo("deleted c.json"));
    }

    [Test]
    public async Task Opening_adding_and_deleting_a_file_report_what_was_typed()
    {
        await using var host = await HostAsync(Session(F("a.json", "1")));
        host.Type("m1");
        await host.InvokeAsync(() => host.Editor.OpenFileAsync("a.json"));
        Assert.That(_events, Is.EqualTo(new[] { $"saved {Main}=m1" }));

        host.Type("m2");
        await host.InvokeAsync("HandleCreateFileAsync", "b.json");
        Assert.That(_events.Skip(1), Is.EquivalentTo(new[] { $"saved {Main}=m2", "saved b.json=" }));

        _events.Clear();
        host.Type("m3");
        await host.InvokeAsync("HandleDeleteFileAsync", "b.json");
        Assert.That(_events, Is.EqualTo(new[] { "deleted b.json", $"saved {Main}=m3" }));
    }

    [Test]
    public async Task A_recreated_file_does_not_take_the_text_of_its_old_editor()
    {
        await using var host = await HostAsync(Session());
        await host.InvokeAsync("HandleCreateFileAsync", "b.json");
        host.Type("b.json", "old");
        await host.InvokeAsync("HandleDeleteFileAsync", "b.json");
        await host.InvokeAsync("HandleCreateFileAsync", "b.json");
        await host.RunAsync();
        Assert.That(_events, Is.EqualTo(new[] { "saved b.json=", "deleted b.json", "saved b.json=" }));

        host.Type("b.json", "old");
        await host.InvokeAsync("HandleRenameFileAsync", ("b.json", "c.json"));
        await host.InvokeAsync("HandleCreateFileAsync", "b.json");
        Assert.That(host.Editor.GetFiles().Single(f => f.Path == "b.json").Content, Is.Empty);
    }

    [Test]
    public async Task Installed_packages_are_not_undone_by_an_open_reference_file()
    {
        await using var host = await HostAsync(Session());
        host.Type(Packages, "[]");
        await host.InvokeAsync("HandlePackagesChangedAsync", new object[] { new[] { new NugetPackage { Id = "Some.Package", Version = "1.0.0" } } });
        await host.InvokeAsync(() => host.Editor.OpenFileAsync(Packages));
        Assert.That(_events.Single(), Does.StartWith($"saved {Packages}=").And.Contain("Some.Package"));
    }

    [Test]
    public async Task On_a_phone_opening_a_file_does_not_give_it_the_text_of_the_one_before()
    {
        await using var host = await HostAsync(Session(F("a.json", "<h1>x</h1>")));
        host.Monaco["playzor-editor-mobile"] = "typed";
        await host.InvokeAsync(() => host.Editor.OpenFileAsync("a.json"));
        Assert.That(_events, Is.EqualTo(new[] { $"saved {Main}=typed" }));
        await host.RunAsync();
        Assert.That(_events, Has.Count.EqualTo(1));
        Assert.That(host.Monaco["playzor-editor-mobile"], Is.EqualTo("<h1>x</h1>"));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Text_typed_into_the_old_session_does_not_reach_the_new_one(bool withOpenTab)
    {
        await using var host = await HostAsync(Session(F("a.json", "1")));
        if (withOpenTab)
            await host.InvokeAsync(() => host.Editor.OpenFileAsync("a.json"));
        host.Type("typed");
        host.Type("a.json", "typed");

        await host.InvokeAsync(() => host.Editor.SetFilesAsync(Session(F("a.json", "1"))));
        if (withOpenTab)
            await host.InvokeAsync(() => host.Editor.OpenFileAsync("a.json"));
        await host.RunAsync();

        Assert.That(_events, Is.Empty);
        Assert.That(host.Editor.GetFiles().Select(f => f.Content), Is.EqualTo(new[] { "<h1>x</h1>", "[]", "1" }));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task A_save_while_the_packages_are_looked_up_is_reported(bool restored)
    {
        const string packages = "[{\"id\":\"Some.Package\",\"version\":\"1.0.0\"}]";
        CodeFile[] session = [F(Main, "<h1>x</h1>"), F(Packages, packages)];
        var js = new ScriptRecorder();
        js.Answers["localStorage.getItem"] = args => (string)args[0] == PlayzorStorageKeys.Default.Code ? JsonSerializer.Serialize(session.ToDictionary(f => f.Path)) : null;
        var api = new HangingSearch();
        await using var host = await HostAsync(restored ? null : Session(), new() { [nameof(PlayzorEditor.PersistState)] = restored }, js, api: api);
        var replacing = host.InvokeAsync(() => restored ? host.Editor.RestoreStoredSessionAsync() : host.Editor.SetFilesAsync(session));
        await api.Asked.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.That(_events, Is.Empty);

        host.Type("typed");
        await host.InvokeAsync(() => host.Editor.OpenFileAsync(Main));
        Assert.That(_events, Does.Contain($"saved {Main}=typed"));

        api.Answer.SetResult(new NugetResponse { Data = [] });
        await replacing;
    }

    private sealed class HangingSearch : IPlayzorApi
    {
        public TaskCompletionSource Asked { get; } = new();
        public TaskCompletionSource<NugetResponse> Answer { get; } = new();
        public Task<System.IO.Stream> GetPackageAsync(string packageId, string version, System.Threading.CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<NugetResponse> SearchPackagesAsync(string searchString, int limit = 20, int skip = 0, System.Threading.CancellationToken cancellationToken = default)
        {
            Asked.TrySetResult();
            return Answer.Task;
        }
    }

    [Test]
    public async Task Reports_of_the_old_session_stop_before_its_tabs_are_closed()
    {
        var first = new TaskCompletionSource();
        await using var host = await HostAsync(Session(F("b.json", "b0")));
        await host.InvokeAsync(() => host.Editor.OpenFileAsync("b.json"));
        host.Type("m1");
        host.Type("b.json", "b1");
        _onSaved = _ => first.Task;
        var run = host.RunAsync();
        var waiting = host.RunAsync(); // its turn comes while the tabs close

        Task replacing = null;
        await host.InvokeAsync(() => { replacing = host.Editor.SetFilesAsync(Session()); return Task.CompletedTask; });
        Assert.That(replacing.IsCompleted, Is.False, "it waits for the tabs");
        first.SetResult();
        await run;
        await waiting;
        await replacing;
        Assert.That(_events, Is.EqualTo(new[] { $"saved {Main}=m1" }));
    }

    [Test]
    public async Task A_file_uploaded_twice_is_taken_once_and_named()
    {
        await using var host = await HostAsync(Session());

        await host.InvokeAsync(() => host.Editor.TakeUploadAsync([Upload(@"a\b.json", "1"), Upload("LICENSE"), Upload("a/b.json", "2"), Upload(Packages, "[]")]));

        Assert.That(host.Editor.GetFiles().Single(f => f.Path == "a/b.json").Content, Is.EqualTo("1"));
        Assert.That(host.Snackbar.ShownSnackbars.Single().Message, Does.EndWith(": LICENSE, a/b.json"));
    }

    [Test]
    public async Task Files_that_cannot_be_a_session_leave_the_open_one_alone()
    {
        await using var host = await HostAsync(Session(F("a.json", "1")));
        await host.InvokeAsync(() => host.Editor.OpenFileAsync("a.json"));
        Assert.ThrowsAsync<ArgumentException>(() => host.InvokeAsync(() => host.Editor.SetFilesAsync([F("x.json", "1"), F("x.json", "2")])));
        host.Type("a.json", "2");
        await host.RunAsync();
        Assert.That(_events, Is.EqualTo(new[] { "saved a.json=2" }));
    }

    /// <summary>
    /// The pitfall in the README: a component that is the receiver of its own callback swallows the cancellation.
    /// When this test fails, Blazor changed and the note can go.
    /// </summary>
    [Test]
    public async Task A_timeout_in_the_handler_of_a_component_is_out_of_sight()
    {
        await using var host = await HostAsync(Session());
        host.Editor.OnFileSaved = EventCallback.Factory.Create<CodeFile>(await host.AddAsync<Receiver>(), async f =>
        {
            _events.Add(f.Path);
            await Task.Yield();
            throw new TaskCanceledException("timeout");
        });
        host.Type("m1");
        await host.RunAsync();
        await host.RunAsync();
        Assert.That(_events, Has.Count.EqualTo(1));
        Assert.That(host.Snackbar.ShownSnackbars, Is.Empty);
    }

    private sealed class Receiver : ComponentBase;

    [Test]
    public async Task An_empty_upload_leaves_the_session_without_a_message()
    {
        await using var host = await HostAsync(Session(F("app.json", "{}")));

        await host.InvokeAsync(() => host.Editor.TakeUploadAsync([]));

        Assert.That(host.Editor.GetFiles().Select(f => f.Path), Does.Contain("app.json"));
        Assert.That(host.Snackbar.ShownSnackbars, Is.Empty);
    }

    [Test]
    public async Task An_upload_names_the_files_it_skipped()
    {
        await using var host = await HostAsync(Session());

        await host.InvokeAsync(() => host.Editor.TakeUploadAsync([Upload(Main, "<h1>up</h1>"), Upload("LICENSE")]));

        Assert.That(host.Editor.GetFiles().Single(f => f.Path == Main).Content, Is.EqualTo("<h1>up</h1>"));
        Assert.That(host.Snackbar.ShownSnackbars.Single().Message, Does.EndWith(": LICENSE"));
    }
}
