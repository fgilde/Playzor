using System;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using NUnit.Framework;
using Playzor.Blazor.Editor;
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
}
