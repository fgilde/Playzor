using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using MudBlazor;
using NUnit.Framework;
using Playzor.Blazor.Editor;
using Playzor.Blazor.Editor.Components;
using Playzor.Blazor.Editor.Core;
using Playzor.Compiler;
using Playzor.Core;

#pragma warning disable BL0006 // a renderer of our own is the only way to run the component without its markup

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

    /// <summary>The editor without its markup: no dock, no monaco.</summary>
    private sealed class BareEditor : PlayzorEditor
    {
        protected override void BuildRenderTree(RenderTreeBuilder builder) { }
    }

    private sealed class EditorHost : IAsyncDisposable
    {
        private readonly ServiceProvider _services;
        private readonly BareRenderer _renderer;

        private EditorHost(ServiceProvider services)
        {
            _services = services;
            _renderer = new BareRenderer(services);
        }

        public PlayzorEditor Editor { get; private set; }
        public ScriptRecorder Js { get; private set; }
        public ISnackbar Snackbar => _services.GetRequiredService<ISnackbar>();
        public bool Loading => (bool)typeof(PlayzorEditor).GetProperty("Loading", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(Editor)!;

        public static async Task<EditorHost> CreateAsync(Func<IReadOnlyList<CodeFile>, CancellationToken, Task<CompileResult>> handler,
            Action<CompileToAssemblyResult> onCompiled = null)
        {
            var js = new ScriptRecorder();
            var services = new ServiceCollection()
                .AddLogging()
                .AddSingleton<IJSRuntime>(js)
                .AddSingleton<NavigationManager, FixedNavigation>()
                // the real compiler, on the assemblies of the disk
                .AddSingleton(CompilationServiceTests.Service())
                .AddSingleton(new HttpClient { BaseAddress = new Uri("https://localhost/") })
                .AddPlayzor(configureMudEx: _ => { });
            var host = new EditorHost(services.BuildServiceProvider()) { Js = js };
            host.Editor = await host._renderer.AddAsync(new Dictionary<string, object>
            {
                [nameof(PlayzorEditor.Files)] = new[] { new CodeFile { Path = Main, Content = "<h1>x</h1>" }, new CodeFile { Path = "app.json", Content = "{}" } },
                [nameof(PlayzorEditor.DefaultPackages)] = Array.Empty<INugetPackageReference>(),
                [nameof(PlayzorEditor.PersistState)] = false,
                [nameof(PlayzorEditor.CompiledPreviewUrl)] = "https://demo--preview.example.com/",
                [nameof(PlayzorEditor.CompileHandler)] = handler,
                [nameof(PlayzorEditor.OnCompiled)] = EventCallback.Factory.Create<CompileToAssemblyResult>(host, onCompiled ?? (_ => { })),
            });
            // the markup hands the ids out; markers go to the editors that have one
            typeof(PlayzorEditor).GetMethod("EditorDomId", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(host.Editor, [Main]);
            return host;
        }

        public Task RunAsync() => _renderer.Dispatcher.InvokeAsync(Editor.TriggerCompileAsync);

        public async ValueTask DisposeAsync()
        {
            await _renderer.DisposeAsync();
            await _services.DisposeAsync();
        }
    }

    private sealed class BareRenderer(IServiceProvider services) : Renderer(services, NullLoggerFactory.Instance)
    {
        public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();

        public Task<PlayzorEditor> AddAsync(Dictionary<string, object> parameters) => Dispatcher.InvokeAsync(async () =>
        {
            var editor = (PlayzorEditor)InstantiateComponent(typeof(BareEditor));
            await RenderRootComponentAsync(AssignRootComponentId(editor), ParameterView.FromDictionary(parameters));
            return editor;
        });

        protected override void HandleException(Exception exception) => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(exception);
        protected override Task UpdateDisplayAsync(in RenderBatch renderBatch) => Task.CompletedTask;
    }

    private sealed class FixedNavigation : NavigationManager
    {
        public FixedNavigation() => Initialize("https://localhost/", "https://localhost/");
    }

    private sealed class ScriptRecorder : IJSInProcessRuntime
    {
        public List<(string Name, object[] Args)> Calls { get; } = [];

        public TResult Invoke<TResult>(string identifier, params object[] args)
        {
            Calls.Add((identifier, args));
            return default;
        }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object[] args) => new(Invoke<TValue>(identifier, args));
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object[] args) => InvokeAsync<TValue>(identifier, args);
    }
}
