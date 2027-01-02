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
using MudBlazor.Extensions;
using Playzor.Blazor.Editor;
using Playzor.Blazor.Editor.Components;
using Playzor.Blazor.Editor.Core;
using Playzor.Compiler;
using Playzor.Core;
using Playzor.Core.Api;

#pragma warning disable BL0006 // a renderer of our own is the only way to run the component without its markup

namespace Playzor.Tests;

/// <summary>A page of the host with the editor and its real markup in it.</summary>
internal sealed class EditorPage : ComponentBase
{
    [Parameter] public Dictionary<string, object> Editor { get; set; }
    [Parameter] public Breakpoint Breakpoint { get; set; }

    public PlayzorEditor Instance { get; private set; }

    public void Render() => StateHasChanged();

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        builder.OpenComponent<MudPopoverProvider>(0);
        builder.CloseComponent();
        builder.OpenComponent<CascadingValue<Breakpoint>>(1);
        builder.AddComponentParameter(2, "Value", Breakpoint);
        builder.AddComponentParameter(3, "ChildContent", (RenderFragment)(b =>
        {
            b.OpenComponent<PlayzorEditor>(0);
            b.AddMultipleAttributes(1, Editor);
            b.AddComponentReferenceCapture(2, r => Instance = (PlayzorEditor)r);
            b.CloseComponent();
        }));
        builder.CloseComponent();
    }
}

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

    /// <summary>Done when the editor has started up.</summary>
    public Task Added { get; private set; } = Task.CompletedTask;

    /// <summary>The page around the editor when it was created with one.</summary>
    public EditorPage Page { get; private set; }

    public ScriptRecorder Js { get; private set; }
    public ISnackbar Snackbar => _services.GetRequiredService<ISnackbar>();
    public bool Loading => (bool)typeof(PlayzorEditor).GetProperty("Loading", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(Editor)!;

    public string PreviewError => (string)typeof(PlayzorEditor).GetField("_previewError", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(Editor);

    public static async Task<EditorHost> CreateAsync(Func<IReadOnlyList<CodeFile>, CancellationToken, Task<CompileResult>> handler,
        Action<CompileToAssemblyResult> onCompiled = null, Dictionary<string, object> parameters = null, ScriptRecorder js = null, IPlayzorApi api = null, Breakpoint? page = null, bool wait = true, bool monacoIsLoaded = false, IPlayzorSnippetStore store = null, bool nuGet = true, bool registered = true)
    {
        js ??= new ScriptRecorder();
        var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IJSRuntime>(js)
            .AddSingleton<NavigationManager, FixedNavigation>();
        if (registered)
            Register(services);
        else
            services.AddMudServicesWithExtensions((MudBlazor.Extensions.Options.MudExConfiguration _) => { }); // a host with MudBlazor that knows nothing of Playzor
        if (!nuGet)
            services.ConfigurePlayzorCompiler(o => o.NuGetEnabled = false);
        if (api != null)
            services.AddSingleton(api);
        if (store != null)
            services.AddSingleton(store);
        var host = new EditorHost(services.BuildServiceProvider()) { Js = js };
        js.Answers[PlayzorJs.Editor.GetValues] = _ => new Dictionary<string, string>(host.Monaco);
        js.Answers[PlayzorJs.Editor.SetValue] = js.Answers[PlayzorJs.Editor.ApplyValue] = args =>
        {
            if (host.Monaco.ContainsKey((string)args[0])) host.Monaco[(string)args[0]] = (string)args[1];
            return null;
        };
        if (monacoIsLoaded)
        {
            js.Answers[PlayzorJs.Editor.Create] = args =>
            {
                host.Monaco[(string)args[0]] = (string)args[1];
                return null;
            };
        }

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
        if (page is { } breakpoint)
        {
            host.Added = host._renderer.AddAsync<EditorPage>(new() { [nameof(EditorPage.Editor)] = all, [nameof(EditorPage.Breakpoint)] = breakpoint }, p => host.Page = p);
            host.Editor = host.Page.Instance;
        }
        else
        {
            host.Added = host._renderer.AddAsync<BareEditor>(all, e => host.Editor = e);
        }

        if (wait) await host.Added;

        // the markup hands the ids out; markers go to the editors that have one
        typeof(PlayzorEditor).GetMethod("EditorDomId", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(host.Editor, [CoreConstants.MainComponentFilePath]);
        return host;
    }

    /// <summary>What a host registers at its start. In a method of its own: a test without the compilers must not come by them.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void Register(IServiceCollection services) => services
        // the real compiler, on the assemblies of the disk
        .AddSingleton(CompilationServiceTests.Service())
        .AddSingleton(new HttpClient { BaseAddress = new Uri("https://localhost/") })
        .AddPlayzor(configureMudEx: _ => { });

    /// <summary>Gives the dock of a wide screen a script that takes every call and answers nothing; the test renderer loads none.</summary>
    public async Task<EditorHost> WithDockAsync()
    {
        (await FindAsync<MudBlazor.Extensions.Components.MudExDockLayout>())[0].JsReference = new SilentScript(DockCalls);
        return this;
    }

    /// <summary>What was asked of the script of <see cref="WithDockAsync"/>, without the options every render sends.</summary>
    public List<string> DockCalls { get; } = [];

    private sealed class SilentScript(List<string> calls) : IJSObjectReference
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object[] args)
        {
            if (identifier != "setOptions") calls.Add(identifier);
            return ValueTask.FromResult(default(TValue));
        }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object[] args) => InvokeAsync<TValue>(identifier, args);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>Another component next to the editor.</summary>
    public Task<T> AddAsync<T>() where T : IComponent => _renderer.AddAsync<T>([]);

    public Task RunAsync() => InvokeAsync(Editor.TriggerCompileAsync);

    /// <summary>A run of the host, or one of the user.</summary>
    public Task RunAsync(bool quiet) => InvokeAsync(() => Editor.TriggerCompileAsync(quiet));

    public Task InvokeAsync(Func<Task> action) => _renderer.Dispatcher.InvokeAsync(action);

    /// <summary>The components of a type that are rendered right now; with <paramref name="within"/> only those inside it.</summary>
    public Task<List<T>> FindAsync<T>(IComponent within = null) => _renderer.Dispatcher.InvokeAsync(() => _renderer.Find<T>(within));

    /// <summary>Calls a handler the markup binds to.</summary>
    public Task InvokeAsync(string handler, params object[] args) => InvokeAsync(() =>
        typeof(PlayzorEditor).GetMethod(handler, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(Editor, args) as Task ?? Task.CompletedTask);

    /// <summary>The live monaco instances and their text, by dom id. Nothing removes one: a dock may let go of them late.</summary>
    public Dictionary<string, string> Monaco { get; } = [];

    /// <summary>The user types into the main file.</summary>
    public void Type(string text) => Type(CoreConstants.MainComponentFilePath, text);

    /// <summary>The user types into the editor of a file.</summary>
    public void Type(string path, string text) => Monaco[
        (string)typeof(PlayzorEditor).GetMethod("EditorDomId", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(Editor, [path])!] = text;

    public async ValueTask DisposeAsync()
    {
        await _renderer.DisposeAsync();
        await _services.DisposeAsync();
    }
}

internal sealed class BareRenderer(IServiceProvider services) : Renderer(services, NullLoggerFactory.Instance)
{
    private readonly List<int> _roots = [];

    public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();

    public List<T> Find<T>(IComponent within)
    {
        var found = new List<T>();
        foreach (var root in _roots)
            Walk(root, within == null);
        return found;

        void Walk(int componentId, bool inside)
        {
            var frames = GetCurrentRenderTreeFrames(componentId);
            for (var i = 0; i < frames.Count; i++)
            {
                if (frames.Array[i].FrameType != RenderTreeFrameType.Component) continue;
                var component = frames.Array[i].Component;
                if (inside && component is T match) found.Add(match);
                Walk(frames.Array[i].ComponentId, inside || ReferenceEquals(component, within));
            }
        }
    }

    public Task<T> AddAsync<T>(Dictionary<string, object> parameters, Action<T> created = null) where T : IComponent => Dispatcher.InvokeAsync(async () =>
    {
        var component = (T)InstantiateComponent(typeof(T));
        created?.Invoke(component);
        var id = AssignRootComponentId(component);
        _roots.Add(id);
        await RenderRootComponentAsync(id, ParameterView.FromDictionary(parameters));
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

    /// <summary>Functions that answer when the task is done.</summary>
    public Dictionary<string, Func<object[], Task<object>>> Slow { get; } = [];

    public TResult Invoke<TResult>(string identifier, params object[] args)
    {
        Calls.Add((identifier, args));
        return Answers.TryGetValue(identifier, out var answer) ? (TResult)answer(args) : default;
    }

    public async ValueTask<TValue> InvokeAsync<TValue>(string identifier, object[] args) =>
        Slow.TryGetValue(identifier, out var slow) ? (TValue)await slow(args) : Invoke<TValue>(identifier, args);
    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object[] args) => InvokeAsync<TValue>(identifier, args);
}
