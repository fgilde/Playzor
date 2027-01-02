using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using NUnit.Framework;
using Playzor.Blazor.Editor.Components;
using Playzor.Blazor.Editor.Core;
using Playzor.Compiler;
using Playzor.Core;

namespace Playzor.Tests;

/// <summary>What Run does in the editor, with its markup left out and the script replaced by a recorder.</summary>
[TestFixture]
public class PlayzorEditorCompileTests
{
    private const string Main = CoreConstants.MainComponentFilePath;

    private static CompilationDiagnostic Diagnostic(string code, DiagnosticSeverity severity, int line, string file = Main) =>
        new() { Code = code, Severity = severity, Line = line, File = file, Description = code };

    [Test]
    public async Task The_handler_gets_every_file_as_the_user_wrote_it()
    {
        IReadOnlyList<(string Path, string Content)> seen = null;
        await using var host = await EditorHost.CreateAsync((files, _) =>
        {
            seen = files.Select(f => (f.Path, f.Content)).ToList();
            return Task.FromResult(new CompileResult(null, []));
        });

        await host.RunAsync();

        Assert.That(seen, Does.Contain((Main, "<h1>x</h1>")));
        Assert.That(seen, Does.Contain(("app.json", "{}")));
        Assert.That(seen.Select(f => f.Path), Is.EquivalentTo(host.Editor.GetFiles().Select(f => f.Path)));
    }

    [Test]
    public async Task A_success_loads_the_address_of_the_host_and_hands_no_assembly_over()
    {
        CompileToAssemblyResult raised = null;
        await using var host = await EditorHost.CreateAsync((_, _) => Task.FromResult(new CompileResult([1, 2], [Diagnostic("W", DiagnosticSeverity.Warning, 1)])),
            r => raised = r);

        await host.RunAsync();

        var navigation = host.Js.Calls.Single(c => c.Name == PlayzorJs.Preview.Navigate);
        Assert.That(navigation.Args[0], Is.EqualTo("playzor-editor-preview"));
        Assert.That(navigation.Args[1], Does.Match(@"^https://demo--preview\.example\.com/\?packages=%5B%5D&dark=true&_cb=\d+$"));
        Assert.That(host.Js.Calls.Select(c => c.Name), Has.None.EqualTo(PlayzorJs.CodeExecution.UpdateUserComponentsDll));
        Assert.That(host.Js.Calls.Select(c => c.Name), Has.None.EqualTo(PlayzorJs.ReloadIframe));
        Assert.That(raised.AssemblyBytes, Is.EqualTo(new byte[] { 1, 2 }));
        Assert.That(raised.Diagnostics.Single().Code, Is.EqualTo("W"));
        Assert.That(host.Loading, Is.False);
    }

    [Test]
    public async Task Diagnostics_keep_the_line_of_the_handler_and_leave_the_preview_alone()
    {
        await using var host = await EditorHost.CreateAsync((_, _) => Task.FromResult(new CompileResult(null,
            [Diagnostic("W1", DiagnosticSeverity.Warning, 2), Diagnostic("E2", DiagnosticSeverity.Error, 3), Diagnostic("E1", DiagnosticSeverity.Error, 1)])));

        await host.RunAsync();

        Assert.That(host.Editor.Diagnostics.Select(d => (d.Code, d.Line)), Is.EqualTo(new (string, int?)[] { ("E1", 1), ("E2", 3), ("W1", 2) }));
        var markers = JsonSerializer.SerializeToElement(host.Js.Calls.Last(c => c.Name == PlayzorJs.Editor.SetMarkers).Args[1]);
        Assert.That(markers.EnumerateArray().Select(m => m.GetProperty("line").GetInt32()), Is.EqualTo(new[] { 1, 3, 2 }));
        Assert.That(host.Js.Calls.Select(c => c.Name), Has.None.EqualTo(PlayzorJs.Preview.Navigate));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task A_failing_handler_is_reported_and_the_diagnostics_stay(bool throws)
    {
        var results = new Queue<Func<Task<CompileResult>>>([
            () => Task.FromResult(new CompileResult(null, [Diagnostic("E1", DiagnosticSeverity.Error, 1)])),
            () => throws ? throw new HttpRequestException("server") : Task.FromResult<CompileResult>(null)]);
        var raised = new List<CompileToAssemblyResult>();
        await using var host = await EditorHost.CreateAsync((_, _) => results.Dequeue()(), raised.Add);

        await host.RunAsync();
        await host.RunAsync();

        Assert.That(host.Snackbar.ShownSnackbars.Single().Severity, Is.EqualTo(Severity.Error));
        Assert.That(host.Editor.Diagnostics.Single().Code, Is.EqualTo("E1"));
        Assert.That(raised, Has.Count.EqualTo(2).And.ItemAt(1).Null, "a run that failed raises OnCompiled with null, as in the browser");
        Assert.That(host.Loading, Is.False);
    }

    [Test]
    public async Task An_overtaken_run_changes_nothing()
    {
        var first = new TaskCompletionSource<CompileResult>();
        var second = new TaskCompletionSource<CompileResult>();
        var started = new SemaphoreSlim(0);
        var pending = new Queue<Task<CompileResult>>([first.Task, second.Task]);
        var raised = 0;
        await using var host = await EditorHost.CreateAsync((_, _) => { started.Release(); return pending.Dequeue(); }, _ => raised++);

        var firstRun = host.RunAsync();
        Assert.That(await started.WaitAsync(TimeSpan.FromSeconds(10)), Is.True);
        var secondRun = host.RunAsync();
        Assert.That(await started.WaitAsync(TimeSpan.FromSeconds(10)), Is.True);

        first.SetResult(new CompileResult(null, [Diagnostic("OLD", DiagnosticSeverity.Error, 1)]));
        await firstRun;
        Assert.That(host.Editor.Diagnostics, Is.Empty);
        Assert.That(host.Loading, Is.True, "the newer run still works");
        Assert.That(raised, Is.Zero);

        second.SetResult(new CompileResult(null, [Diagnostic("NEW", DiagnosticSeverity.Error, 1)]));
        await secondRun;
        Assert.That(host.Editor.Diagnostics.Single().Code, Is.EqualTo("NEW"));
        Assert.That(host.Loading, Is.False);
        Assert.That(raised, Is.EqualTo(1));
    }

    [Test]
    public async Task Disposing_the_editor_cancels_the_run()
    {
        var started = new TaskCompletionSource<CancellationToken>();
        var host = await EditorHost.CreateAsync(async (_, ct) => { started.SetResult(ct); await Task.Delay(Timeout.Infinite, ct); return null; });
        var run = host.RunAsync();
        var token = await started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await host.DisposeAsync();

        Assert.That(token.IsCancellationRequested, Is.True);
        await run.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Test]
    public async Task Disposing_the_editor_before_the_auto_run_starts_calls_no_handler()
    {
        var calls = 0;
        var host = await EditorHost.CreateAsync((_, _) => { calls++; return Task.FromResult(new CompileResult(null, [])); });
        host.Editor.AutoRun = true;
        var afterRender = host.InvokeAsync("OnAfterRenderAsync", false); // waits for monaco

        await host.DisposeAsync();
        await afterRender.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.That(calls, Is.Zero);
    }

    [Test]
    public async Task Disposing_the_editor_while_a_run_saves_calls_no_handler()
    {
        var calls = 0;
        var saving = new TaskCompletionSource();
        var host = await EditorHost.CreateAsync((_, _) => { calls++; return Task.FromResult(new CompileResult(null, [])); }, parameters: new()
        {
            [nameof(PlayzorEditor.FilesChanged)] = EventCallback.Factory.Create<IEnumerable<CodeFile>>(this, () => saving.Task)
        });
        var run = host.RunAsync();

        await host.DisposeAsync();
        saving.SetResult();
        await run.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.That(calls, Is.Zero);
    }

    /// <summary>A preview on another origin cannot announce itself, so asking for it would always report a failure.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public async Task Only_a_compile_in_the_browser_checks_whether_the_preview_loaded(bool onHost)
    {
        await using var host = await EditorHost.CreateAsync(onHost ? (_, _) => Task.FromResult(new CompileResult([1], [])) : null);
        host.Editor.PreviewLoadTime = TimeSpan.FromMilliseconds(1);

        await host.RunAsync();
        Assert.That(host.Js.Calls.Select(c => c.Name), Does.Contain(PlayzorJs.Preview.Navigate));

        if (onHost)
            await Task.Delay(300);
        else
            Assert.That(() => host.PreviewError, Is.Not.Null.After(5000, 20));
        Assert.That(host.PreviewError == null, Is.EqualTo(onHost));
        Assert.That(host.Js.Calls.Any(c => c.Name == PlayzorJs.Preview.LoadedSince), Is.EqualTo(!onHost));
    }

    [Test]
    public async Task Without_a_handler_the_editor_compiles_itself_and_hands_the_assembly_over()
    {
        await using var host = await EditorHost.CreateAsync(null);

        await host.RunAsync();

        Assert.That(host.Editor.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error), Is.Empty);
        var names = host.Js.Calls.Select(c => c.Name).ToList();
        Assert.That(names, Does.Contain(PlayzorJs.CodeExecution.UpdateUserComponentsDll));
        Assert.That(names.IndexOf(PlayzorJs.Preview.Navigate), Is.GreaterThan(names.IndexOf(PlayzorJs.CodeExecution.UpdateUserComponentsDll)));
        Assert.That(host.Editor.GetFiles().Single(f => f.Path == Main).Content, Is.EqualTo("<h1>x</h1>"));
    }

    /// <summary>With the real markup: what lies over the panels while the handler works, and what comes to the front after it.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public async Task Only_a_run_of_the_user_covers_the_panels_and_shows_its_errors(bool quiet)
    {
        var answer = new TaskCompletionSource<CompileResult>();
        var started = new SemaphoreSlim(0);
        var raised = new List<CompileToAssemblyResult>();
        await using var host = await EditorHost.CreateAsync((_, _) => { started.Release(); return answer.Task; }, raised.Add, page: Breakpoint.Lg, monacoIsLoaded: true);
        await host.WithDockAsync();

        var run = host.RunAsync(quiet);
        Assert.That(await started.WaitAsync(TimeSpan.FromSeconds(10)), Is.True);
        Assert.That((await CoverAsync()).Visible, Is.EqualTo(!quiet));

        host.DockCalls.Clear();
        answer.SetResult(new CompileResult(null, [Diagnostic("E1", DiagnosticSeverity.Error, 1)]));
        await run;

        Assert.That(host.DockCalls, quiet ? Is.Empty : Is.Not.Empty, "no panel takes the place of the one in use");
        Assert.That((await CoverAsync()).Visible, Is.False);
        Assert.That((await host.FindAsync<ErrorList>()).Single().Diagnostics.Single().Code, Is.EqualTo("E1"));
        Assert.That(host.Js.Calls.Select(c => c.Name), Does.Contain(PlayzorJs.Editor.SetMarkers));
        Assert.That(raised.Single().Diagnostics.Single().Code, Is.EqualTo("E1"));

        async Task<MudOverlay> CoverAsync() => (await host.FindAsync<MudOverlay>()).Single(o => o.Absolute);
    }

    [Test]
    public async Task A_quiet_run_ends_like_one_of_the_user()
    {
        var results = new Queue<Func<Task<CompileResult>>>([
            () => Task.FromResult(new CompileResult([1, 2], [Diagnostic("W", DiagnosticSeverity.Warning, 1)])),
            () => throw new HttpRequestException("server")]);
        var raised = new List<CompileToAssemblyResult>();
        await using var host = await EditorHost.CreateAsync((_, _) => results.Dequeue()(), raised.Add);

        await host.RunAsync(quiet: true);
        Assert.That(host.Js.Calls.Single(c => c.Name == PlayzorJs.Preview.Navigate).Args[1], Does.StartWith("https://demo--preview.example.com/"));
        Assert.That(raised.Single().AssemblyBytes, Is.EqualTo(new byte[] { 1, 2 }));

        await host.RunAsync(quiet: true);
        Assert.That(host.Snackbar.ShownSnackbars.Single().Severity, Is.EqualTo(Severity.Error));
        Assert.That(raised, Has.Count.EqualTo(2).And.ItemAt(1).Null);
        Assert.That(host.Editor.Diagnostics.Single().Code, Is.EqualTo("W"));
    }

    /// <summary>The newer run wins whoever started it, and the cover stays until the user has the result they wait for.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public async Task A_run_of_the_user_keeps_its_cover_when_a_quiet_one_overlaps(bool quietFirst)
    {
        var answers = new[] { new TaskCompletionSource<CompileResult>(), new TaskCompletionSource<CompileResult>() };
        var tokens = new List<CancellationToken>();
        var started = new SemaphoreSlim(0);
        var raised = 0;
        await using var host = await EditorHost.CreateAsync((_, ct) => { tokens.Add(ct); started.Release(); return answers[tokens.Count - 1].Task; }, _ => raised++,
            page: Breakpoint.Lg, monacoIsLoaded: true);
        await host.WithDockAsync();

        var first = host.RunAsync(quietFirst);
        Assert.That(await started.WaitAsync(TimeSpan.FromSeconds(10)), Is.True);
        Assert.That(host.Loading, Is.EqualTo(!quietFirst));
        var second = host.RunAsync(!quietFirst);
        Assert.That(await started.WaitAsync(TimeSpan.FromSeconds(10)), Is.True);
        Assert.That(tokens[0].IsCancellationRequested, Is.True, "one compile at a time");

        answers[0].SetResult(new CompileResult(null, [Diagnostic("OLD", DiagnosticSeverity.Error, 1)]));
        await first;
        Assert.That(host.Loading, Is.True);
        Assert.That(raised, Is.Zero);

        host.DockCalls.Clear();
        answers[1].SetResult(new CompileResult(null, [Diagnostic("NEW", DiagnosticSeverity.Error, 1)]));
        await second;
        Assert.That(host.Loading, Is.False);
        Assert.That(host.DockCalls, Is.Not.Empty, "the user sees the errors of the run they wait for");
        Assert.That(host.Editor.Diagnostics.Single().Code, Is.EqualTo("NEW"));
        Assert.That(raised, Is.EqualTo(1));
    }

    [Test]
    public async Task A_quiet_run_that_ends_while_one_of_the_user_begins_leaves_its_cover()
    {
        var quiet = new TaskCompletionSource<CompileResult>();
        var pending = new Queue<Task<CompileResult>>([quiet.Task, Task.FromResult(new CompileResult(null, []))]);
        var covered = new List<bool>();
        EditorHost host = null;
        host = await EditorHost.CreateAsync((_, _) => pending.Dequeue(), _ => covered.Add(host.Loading));
        await using var _ = host;

        var first = host.RunAsync(quiet: true);
        Assert.That(() => pending.Count, Is.EqualTo(1).After(10000, 5));
        var second = host.RunAsync(quiet: false);
        // between its cover and its compile; on a machine too slow for that moment the quiet run is overtaken and raises nothing
        await host.InvokeAsync(async () =>
        {
            while (!host.Loading && !second.IsCompleted) await Task.Yield();
            quiet.TrySetResult(new CompileResult(null, []));
        });
        await Task.WhenAll(first, second);

        Assert.That(covered.SkipLast(1), Is.All.True);
        Assert.That(covered.Last(), Is.False);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Without_a_handler_a_quiet_run_covers_nothing_either(bool quiet)
    {
        await using var host = await EditorHost.CreateAsync(null);

        var covered = false;
        await host.InvokeAsync(async () =>
        {
            var run = host.Editor.TriggerCompileAsync(quiet);
            while (!run.IsCompleted)
            {
                covered |= host.Loading;
                await Task.Delay(1);
            }
            await run;
        });

        Assert.That(covered, Is.EqualTo(!quiet));
        Assert.That(host.Loading, Is.False);
        Assert.That(host.Js.Calls.Select(c => c.Name), Does.Contain(PlayzorJs.Preview.Navigate));
    }

    /// <summary>The compiler in the browser takes every run; each ends, and only the one of the user has a cover to take away.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public async Task Overlapping_runs_without_a_handler_leave_no_cover(bool quietFirst)
    {
        var raised = 0;
        await using var host = await EditorHost.CreateAsync(null, _ => raised++);

        await Task.WhenAll(host.RunAsync(quietFirst), host.RunAsync(!quietFirst));

        Assert.That(raised, Is.EqualTo(2));
        Assert.That(host.Loading, Is.False);
    }

    /// <summary>Blazor finds the method of the shortcut by its name and refuses a call with another number of arguments.</summary>
    [Test]
    public void The_shortcut_calls_the_run_without_arguments()
    {
        var invokable = typeof(PlayzorEditor).GetMethods().Single(m => m.Name == nameof(PlayzorEditor.TriggerCompileAsync) && m.IsDefined(typeof(Microsoft.JSInterop.JSInvokableAttribute), false));
        Assert.That(invokable.GetParameters(), Is.Empty);
    }
}
