using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using MudBlazor;

namespace Playzor.Blazor.Editor.Services;

/// <summary>
/// The services of <see cref="PlayzorServiceCollectionExtensions.AddPlayzor"/> for the components of this package,
/// also in a host that did not call it. Blazor fills <c>[Inject]</c> from the container built at start, and an editor
/// in a lazily loaded assembly cannot be registered then.
/// </summary>
internal static class PlayzorServices
{
    /// <summary>
    /// What the editor made for a host, by the provider the components of that host get injected: the one scope of a
    /// WebAssembly app, the scope of a circuit on a server. So every user has services of their own, as with
    /// <c>AddPlayzor</c>. The table keeps neither side alive: an entry goes with its provider.
    /// </summary>
    private static readonly ConditionalWeakTable<IServiceProvider, ServiceProvider> Own = new();

    /// <summary>The service of the host when it registered one, otherwise the editor's own for this host.</summary>
    /// <param name="host">The provider a component got injected.</param>
    internal static T Get<T>(IServiceProvider host) where T : notnull
        => host.GetService<T>() ?? Own.GetValue(host, Build).GetRequiredService<T>();

    /// <summary>
    /// Everything of <c>AddPlayzor</c>, without NuGet: the package search needs an api the host would have had to
    /// set up. What only a host has is asked from it, when it is needed.
    /// </summary>
    private static ServiceProvider Build(IServiceProvider host)
    {
        var services = new ServiceCollection();
        services.AddSingleton(_ => host.GetRequiredService<IJSRuntime>());
        services.AddSingleton(_ => host.GetRequiredService<NavigationManager>());
        services.AddSingleton(_ => host.GetRequiredService<ISnackbar>());
        services.AddSingleton(_ => host.GetRequiredService<IDialogService>());
        services.AddPlayzor().ConfigurePlayzorCompiler(o => o.NuGetEnabled = false);
        return services.BuildServiceProvider();
    }
}
