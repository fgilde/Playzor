using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using MudBlazor;
using Playzor.Blazor.Editor;
using Playzor.Blazor.Editor.Components;
using Playzor.Blazor.Editor.Core;
using Playzor.Compiler;
using Playzor.Core;

#pragma warning disable BL0006 // a renderer of our own is the only way to run the component without its markup

namespace Playzor.Tests;

/// <summary>The editor without its markup: no dock, no monaco.</summary>
internal sealed class BareEditor : PlayzorEditor
{
    protected override void BuildRenderTree(RenderTreeBuilder builder) { }
}

internal sealed class EditorHost : IAsyncDisposable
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

    public string PreviewError => (string)typeof(PlayzorEditor).GetField("_previewError", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(Editor);

    public static async Task<EditorHost> CreateAsync(Func<IReadOnlyList<CodeFile>, CancellationToken, Task<CompileResult>> handler,
        Action<CompileToAssemblyResult> onCompiled = null, Dictionary<string, object> parameters = null, ScriptRecorder js = null)
    {
        js ??= new ScriptRecorder();
        var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IJSRuntime>(js)
            .AddSingleton<NavigationManager, FixedNavigation>()
            // the real compiler, on the assemblies of the disk
            .AddSingleton(CompilationServiceTests.Service())
            .AddSingleton(new HttpClient { BaseAddress = new Uri("https://localhost/") })
            .AddPlayzor(configureMudEx: _ => { });
        var host = new EditorHost(services.BuildServiceProvider()) { Js = js };
        var all = new Dictionary<string, object>
        {
            [nameof(PlayzorEditor.Files)] = new[] { new CodeFile { Path = CoreConstants.MainComponentFilePath, Content = "<h1>x</h1>" }, new CodeFile { Path = "app.json", Content = "{}" } },
            [nameof(PlayzorEditor.DefaultPackages)] = Array.Empty<INugetPackageReference>(),
            [nameof(PlayzorEditor.PersistState)] = false,
            [nameof(PlayzorEditor.CompiledPreviewUrl)] = "https://demo--preview.example.com/",
            [nameof(PlayzorEditor.CompileHandler)] = handler,
            [nameof(PlayzorEditor.OnCompiled)] = EventCallback.Factory.Create<CompileToAssemblyResult>(host, onCompiled ?? (_ => { })),
        };
        foreach (var (name, value) in parameters ?? [])
            all[name] = value;
        host.Editor = await host._renderer.AddAsync<BareEditor>(all);
        // the markup hands the ids out; markers go to the editors that have one
        typeof(PlayzorEditor).GetMethod("EditorDomId", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(host.Editor, [CoreConstants.MainComponentFilePath]);
        return host;
    }

    public Task RunAsync() => InvokeAsync(Editor.TriggerCompileAsync);

    public Task InvokeAsync(Func<Task> action) => _renderer.Dispatcher.InvokeAsync(action);

    /// <summary>Calls a handler the markup binds to.</summary>
    public Task InvokeAsync(string handler, params object[] args) => InvokeAsync(() =>
        (Task)typeof(PlayzorEditor).GetMethod(handler, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(Editor, args)!);

    /// <summary>What monaco holds for the main file from now on.</summary>
    public void Type(string text)
    {
        var id = (string)typeof(PlayzorEditor).GetMethod("EditorDomId", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(Editor, [CoreConstants.MainComponentFilePath])!;
        Js.Answers[PlayzorJs.Editor.GetValues] = _ => new Dictionary<string, string> { [id] = text };
    }

    public async ValueTask DisposeAsync()
    {
        await _renderer.DisposeAsync();
        await _services.DisposeAsync();
    }
}

internal sealed class BareRenderer(IServiceProvider services) : Renderer(services, NullLoggerFactory.Instance)
{
    public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();

    public Task<T> AddAsync<T>(Dictionary<string, object> parameters) where T : IComponent => Dispatcher.InvokeAsync(async () =>
    {
        var component = (T)InstantiateComponent(typeof(T));
        await RenderRootComponentAsync(AssignRootComponentId(component), ParameterView.FromDictionary(parameters));
        return component;
    });

    protected override void HandleException(Exception exception) => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(exception);
    protected override Task UpdateDisplayAsync(in RenderBatch renderBatch) => Task.CompletedTask;
}

internal sealed class FixedNavigation : NavigationManager
{
    public FixedNavigation() => Initialize("https://localhost/", "https://localhost/");
}

internal sealed class ScriptRecorder : IJSInProcessRuntime
{
    public List<(string Name, object[] Args)> Calls { get; } = [];

    /// <summary>What a function returns, by its name; the default of the type without an entry.</summary>
    public Dictionary<string, Func<object[], object>> Answers { get; } = [];

    public TResult Invoke<TResult>(string identifier, params object[] args)
    {
        Calls.Add((identifier, args));
        return Answers.TryGetValue(identifier, out var answer) ? (TResult)answer(args) : default;
    }

    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object[] args) => new(Invoke<TValue>(identifier, args));
    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object[] args) => InvokeAsync<TValue>(identifier, args);
}
