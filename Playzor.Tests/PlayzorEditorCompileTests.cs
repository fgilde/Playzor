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
}
