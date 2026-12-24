using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Blazored.LocalStorage;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using MudBlazor;
using MudBlazor.Extensions.Components;
using NUnit.Framework;
using Playzor.Blazor.Editor;
using Playzor.Blazor.Editor.Components;
using Playzor.Blazor.Editor.Core;
using Playzor.Blazor.Editor.Services;
using Playzor.Compiler;
using Playzor.Core;
using Playzor.Tests.Support;

namespace Playzor.Tests;

[TestFixture]
public class PlayzorServicesTests
{
    private sealed class Navigation : NavigationManager { public Navigation() => Initialize("https://app.test/sub/", "https://app.test/sub/builder"); }

    [Test]
    public void Compiler_options_are_one_instance_whatever_the_order()
    {
        var services = new ServiceCollection();
        services.ConfigurePlayzorCompiler(o => o.NuGetEnabled = false);
        services.AddPlayzor();
        services.ConfigurePlayzorCompiler(o => o.AdditionalReferenceRoots.Add(typeof(PlayzorServicesTests).Assembly));
        Assert.That(services.Count(d => d.ServiceType == typeof(PlayzorCompilerOptions)), Is.EqualTo(1));
        var options = services.BuildServiceProvider().GetRequiredService<PlayzorCompilerOptions>();
        Assert.That(options.NuGetEnabled, Is.False);
        Assert.That(options.AdditionalReferenceRoots, Has.Count.EqualTo(1));
    }

    [Test]
    public void Without_nuget_the_compiler_needs_neither_an_http_client_nor_the_package_services()
    {
        var services = new ServiceCollection();
        services.AddPlayzor().ConfigurePlayzorCompiler(o => o.NuGetEnabled = false);
        services.AddSingleton<NavigationManager>(new Navigation());
        using var scope = services.BuildServiceProvider().CreateScope();
        Assert.That(scope.ServiceProvider.GetRequiredService<CompilationService>(), Is.Not.Null);
        Assert.That(scope.ServiceProvider.GetRequiredService<PlayzorCompilerOptions>().FrameworkBaseAddress, Is.EqualTo("https://app.test/sub/"));
    }

    [TestCase(null, "https://app.test/sub/_framework/")]
    [TestCase("https://cdn.test/app/", "https://cdn.test/app/_framework/")]
    public async Task The_compiler_loads_from_the_app_whatever_address_the_http_client_has(string configured, string expected)
    {
        var handler = new DiskFrameworkHandler();
        var services = new ServiceCollection();
        services.AddPlayzor().ConfigurePlayzorCompiler(o =>
        {
            o.NuGetEnabled = false;
            o.FrameworkBaseAddress = configured;
        });
        services.AddSingleton<NavigationManager>(new Navigation());
        services.AddSingleton(new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") });
        using var scope = services.BuildServiceProvider().CreateScope();

        var result = await CompilationServiceTests.Compile(scope.ServiceProvider.GetRequiredService<CompilationService>(), ("__Main.razor", "<h1>x</h1>"));

        Assert.That(result.AssemblyBytes, Is.Not.Null.And.Not.Empty);
        Assert.That(handler.Requests.Select(r => r.AbsoluteUri), Is.Not.Empty.And.All.StartsWith(expected));
    }

    [Test]
    public async Task With_nuget_the_compiler_gets_the_package_service()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IJSRuntime>(new ScriptRecorder());
        services.AddSingleton<NavigationManager>(new Navigation());
        services.AddSingleton(new HttpClient());
        services.AddPlayzor(configureMudEx: _ => { });
        await using var scope = services.BuildServiceProvider().CreateAsyncScope();
        Assert.That(scope.ServiceProvider.GetRequiredService<CompilationService>().NugetReferenceService,
            Is.Not.Null.And.SameAs(scope.ServiceProvider.GetRequiredService<NugetReferenceService>()));
    }

    [Test]
    public void Options_the_host_registered_as_an_instance_are_taken_and_others_are_refused()
    {
        var own = new PlayzorCompilerOptions();
        var services = new ServiceCollection();
        services.AddSingleton(own);
        services.AddPlayzor().ConfigurePlayzorCompiler(o => o.NuGetEnabled = false);
        Assert.That(own.NuGetEnabled, Is.False);

        var byFactory = new ServiceCollection();
        byFactory.AddSingleton(_ => new PlayzorCompilerOptions());
        Assert.That(() => byFactory.ConfigurePlayzorCompiler(_ => { }), Throws.InvalidOperationException);
    }

    /// <summary>What a Blazor app has that never heard of Playzor.</summary>
    private static ServiceCollection Unregistered()
    {
        var services = new ServiceCollection();
        services.AddScoped<IJSRuntime, ScriptRecorder>();
        services.AddScoped<NavigationManager, Navigation>();
        return services;
    }

    [Test]
    public void Services_come_without_registration()
    {
        using var host = Unregistered().BuildServiceProvider();

        var localizer = PlayzorServices.Get<PlayzorLocalizer>(host);
        Assert.That(PlayzorServices.Get<PlayzorLocalizer>(host), Is.SameAs(localizer));
        Assert.That(PlayzorServices.Get<IJSInProcessRuntime>(host), Is.SameAs(host.GetRequiredService<IJSRuntime>()), "the script runtime is the host's");
        Assert.That(PlayzorServices.Get<ILocalStorageService>(host), Is.Not.Null);
        Assert.That(PlayzorServices.Get<CompilationService>(host), Is.SameAs(PlayzorServices.Get<CompilationService>(host)));
        Assert.That(PlayzorServices.Get<PlayzorCompilerOptions>(host).FrameworkBaseAddress, Is.EqualTo("https://app.test/sub/"), "the address is the host's");

        var with = Unregistered();
        with.AddPlayzor();
        using var registered = with.BuildServiceProvider();
        Assert.That(PlayzorServices.Get<PlayzorLocalizer>(registered), Is.SameAs(registered.GetRequiredService<PlayzorLocalizer>()));
        Assert.That(PlayzorServices.Get<PlayzorCompilerOptions>(registered), Is.SameAs(registered.GetRequiredService<PlayzorCompilerOptions>()));
    }

    [Test]
    public void What_the_host_registered_itself_is_taken_and_the_rest_comes_along()
    {
        var own = new PlayzorLocalizer();
        var services = Unregistered();
        services.AddSingleton(own);
        using var host = services.BuildServiceProvider();

        Assert.That(PlayzorServices.Get<PlayzorLocalizer>(host), Is.SameAs(own));
        Assert.That(PlayzorServices.Get<ILocalStorageService>(host), Is.Not.Null);
    }

    [Test]
    public void Every_scope_of_the_host_has_services_of_its_own()
    {
        using var host = Unregistered().BuildServiceProvider();
        using var one = host.CreateScope();
        using var other = host.CreateScope();

        var localizer = PlayzorServices.Get<PlayzorLocalizer>(one.ServiceProvider);
        var compiler = PlayzorServices.Get<CompilationService>(one.ServiceProvider);

        Assert.That(PlayzorServices.Get<PlayzorLocalizer>(one.ServiceProvider), Is.SameAs(localizer));
        Assert.That(PlayzorServices.Get<PlayzorLocalizer>(other.ServiceProvider), Is.Not.SameAs(localizer));
        Assert.That(PlayzorServices.Get<CompilationService>(other.ServiceProvider), Is.Not.SameAs(compiler));
        Assert.That(PlayzorServices.Get<PlayzorCompilerOptions>(other.ServiceProvider), Is.Not.SameAs(PlayzorServices.Get<PlayzorCompilerOptions>(one.ServiceProvider)));
        Assert.That(PlayzorServices.Get<IJSInProcessRuntime>(one.ServiceProvider), Is.SameAs(one.ServiceProvider.GetRequiredService<IJSRuntime>()));
        Assert.That(PlayzorServices.Get<IJSInProcessRuntime>(other.ServiceProvider), Is.SameAs(other.ServiceProvider.GetRequiredService<IJSRuntime>()));
    }

    [Test]
    public void The_services_of_a_host_go_with_it()
    {
        var (host, services) = Leave();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.That(host.IsAlive, Is.False, "the host's provider");
        Assert.That(services.IsAlive, Is.False, "what the editor made for it");

        [MethodImpl(MethodImplOptions.NoInlining)]
        static (WeakReference Host, WeakReference Services) Leave()
        {
            var root = Unregistered().BuildServiceProvider();
            var scope = root.CreateScope();
            var localizer = PlayzorServices.Get<PlayzorLocalizer>(scope.ServiceProvider);
            scope.Dispose();
            root.Dispose();
            return (new WeakReference(scope.ServiceProvider), new WeakReference(localizer));
        }
    }

    [Test]
    public async Task Without_registration_there_is_no_nuget()
    {
        using (var host = Unregistered().BuildServiceProvider())
            Assert.That(PlayzorServices.Get<PlayzorCompilerOptions>(host).NuGetEnabled, Is.False);

        var js = new ScriptRecorder();
        await using var editor = await EditorHost.CreateAsync((_, _) => Task.FromResult(new CompileResult(null, [])), js: js,
            page: Breakpoint.Lg, monacoIsLoaded: true, registered: false);
        await editor.RunAsync();

        var icons = await editor.FindAsync<MudIcon>();
        Assert.That(icons.Count(i => i.Icon == MudBlazor.Extensions.Core.MudExIcons.Custom.Brands.Nuget), Is.Zero, "tool bar, status bar and packages panel");
        var panels = await editor.FindAsync<MudExDockItem>();
        Assert.That(panels.Select(p => p.Id), Does.Not.Contain("packages").And.Contain("errors"));
        Assert.That(await editor.FindAsync<PackageReferences>(), Is.Empty);
        Assert.That(editor.Editor.GetFiles().Select(f => f.Path), Has.None.EqualTo(CoreConstants.PackageRef));
        Assert.That(js.Calls.Single(c => c.Name == PlayzorJs.Preview.Navigate).Args[1], Does.Not.Contain("packages"));
    }

    [Test]
    public void No_component_injects_a_service_of_AddPlayzor()
    {
        var registered = new ServiceCollection().AddPlayzor().Select(d => d.ServiceType).ToHashSet();
        Assert.That(registered, Is.SupersetOf(new[]
        {
            typeof(IJSInProcessRuntime), typeof(ILocalStorageService), typeof(PlayzorLocalizer), typeof(NuGetPackageSearcher),
            typeof(CompilationService), typeof(PlayzorCompilerOptions),
        }));

        var injected = new List<string>();
        foreach (var component in typeof(PlayzorEditor).Assembly.GetTypes().Where(t => typeof(IComponent).IsAssignableFrom(t)))
        {
            // the private ones of the base types too
            for (var type = component; type != null; type = type.BaseType)
            {
                injected.AddRange(type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                    .Where(p => p.GetCustomAttribute<InjectAttribute>() != null && registered.Contains(p.PropertyType))
                    .Select(p => $"{component.Name}: {p.PropertyType.Name} {p.Name}"));
            }
        }

        Assert.That(typeof(PlayzorEditor).Assembly.GetTypes().Count(t => typeof(IComponent).IsAssignableFrom(t)), Is.GreaterThanOrEqualTo(6));
        Assert.That(injected, Is.Empty);
    }

    [Test]
    public async Task An_editor_renders_without_registration([Values(Breakpoint.Xs, Breakpoint.Lg)] Breakpoint screen)
    {
        IReadOnlyList<CodeFile> compiled = null;
        var js = new ScriptRecorder();
        await using var host = await EditorHost.CreateAsync((files, _) =>
        {
            compiled = files;
            return Task.FromResult(new CompileResult(null, [new() { Code = "E1", Level = CompilationDiagnosticLevel.Error, Line = 1, File = CoreConstants.MainComponentFilePath, Description = "E1" }]));
        }, js: js, page: screen, monacoIsLoaded: true, registered: false);

        Assert.That(host.Monaco.Values, Is.EqualTo(new[] { "<h1>x</h1>" }), "the editor of the main file is there, with its text");
        if (screen == Breakpoint.Lg)
            await host.WithDockAsync(); // an error opens the error list
        host.Monaco[host.Monaco.Keys.Single()] = "typed";
        await host.RunAsync();

        Assert.That(compiled.Single(f => f.Path == CoreConstants.MainComponentFilePath).Content, Is.EqualTo("typed"));
        Assert.That(host.Editor.Diagnostics.Select(d => d.Code), Is.EqualTo(new[] { "E1" }));
        Assert.That(host.Snackbar.ShownSnackbars, Is.Empty);
        var markers = System.Text.Json.JsonSerializer.SerializeToElement(js.Calls.Last(c => c.Name == PlayzorJs.Editor.SetMarkers).Args[1]);
        Assert.That(markers.EnumerateArray().Select(m => m.GetProperty("severity").GetString()), Is.EqualTo(new[] { "error" }));
        if (screen == Breakpoint.Lg) // a small screen has no error list
            Assert.That((await host.FindAsync<ErrorList>()).Single().Diagnostics.Select(d => d.Code), Is.EqualTo(new[] { "E1" }));
    }
}
