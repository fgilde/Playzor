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

    private Task<EditorHost> HostAsync(CodeFile[] files, Dictionary<string, object> more = null, ScriptRecorder js = null, Action onHandler = null)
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
        return EditorHost.CreateAsync((_, _) => { onHandler?.Invoke(); return Task.FromResult(new CompileResult(null, [])); }, parameters: parameters, js: js);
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
