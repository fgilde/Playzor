using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Reflection;
using System.Runtime;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.CodeAnalysis;
using Microsoft.JSInterop;
using MudBlazor.Extensions.Components;
using Newtonsoft.Json;
using Playzor.Compiler;

namespace Playzor.Core;

/// <summary>
/// References of a running Blazor WebAssembly app, over http. Needs plain dlls under _framework:
/// WasmEnableWebcil=false and WasmFingerprintAssets=false in the host project.
/// </summary>
public sealed class FrameworkReferenceSource : IReferenceSource
{
    private static readonly string CoreLibrary = typeof(object).Assembly.GetName().Name; // System.Private.CoreLib

    private readonly HttpClient _httpClient;
    private readonly PlayzorCompilerOptions _options;
    private readonly object _gate = new();
    private Task<IReadOnlyList<MetadataReference>> _loading;

    /// <summary>Loads on the first call of <see cref="GetReferencesAsync"/>.</summary>
    /// <param name="httpClient">Fetches the assemblies.</param>
    /// <param name="options">Where from and which additional ones; null takes the defaults.</param>
    public FrameworkReferenceSource(HttpClient httpClient, PlayzorCompilerOptions options = null)
    {
        _httpClient = httpClient;
        _options = options ?? new PlayzorCompilerOptions();
    }

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">There is no base address to load from, or the core library is not served there.</exception>
    /// <exception cref="HttpRequestException">An assembly could not be fetched; the next call tries again.</exception>
    public ValueTask<IReadOnlyList<MetadataReference>> GetReferencesAsync(CancellationToken ct = default)
    {
        Task<IReadOnlyList<MetadataReference>> loading;
        lock (_gate)
        {
            // a failed load is not kept
            if (_loading is null || _loading.IsFaulted || _loading.IsCanceled)
                _loading = LoadAsync();
            loading = _loading;
        }

        // the load is shared: a caller's token only ends that caller's wait
        return new(loading.WaitAsync(ct));
    }

    /// <summary>Forgets what was loaded; the next call loads again.</summary>
    public void Reset()
    {
        lock (_gate)
            _loading = null;
    }

    private async Task<IReadOnlyList<MetadataReference>> LoadAsync()
    {
        var baseAddress = _options.FrameworkBaseAddress ?? _httpClient.BaseAddress?.AbsoluteUri
            ?? throw new InvalidOperationException(
                $"No address to load the framework assemblies from: set {nameof(PlayzorCompilerOptions)}.{nameof(PlayzorCompilerOptions.FrameworkBaseAddress)} or HttpClient.BaseAddress.");
        var framework = baseAddress.TrimEnd('/') + "/_framework/";

        var names = AssemblyNames().ToList();
        var references = await Task.WhenAll(names.Select(name => FetchAsync(framework + name + ".dll")));

        // nothing compiles without it: this is no trimmed host, but a wrong address or other file names
        if (references[names.IndexOf(CoreLibrary)] is null)
            throw new InvalidOperationException(
                $"{framework}{CoreLibrary}.dll is not served. Check that the app is served from this address ({nameof(PlayzorCompilerOptions)}.{nameof(PlayzorCompilerOptions.FrameworkBaseAddress)} or HttpClient.BaseAddress) and that its project sets WasmEnableWebcil=false and WasmFingerprintAssets=false.");

        return references.Where(r => r != null).ToList().AsReadOnly();
    }

    /// <summary>Null for an assembly the host does not serve (trimmed): the compile then says what is missing.
    /// Also null for a core library that is no assembly, as a host with a single-page fallback answers its index.html.</summary>
    private async Task<MetadataReference> FetchAsync(string url)
    {
        using var response = await _httpClient.GetAsync(url);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;

        response.EnsureSuccessStatusCode();
        var image = await response.Content.ReadAsByteArrayAsync();
        if (url.EndsWith("/" + CoreLibrary + ".dll", StringComparison.Ordinal) && !image.AsSpan().StartsWith("MZ"u8))
            return null;

        return MetadataReference.CreateFromImage(image);
    }

    private IEnumerable<string> AssemblyNames()
    {
        var roots = new[]
        {
            typeof(Console).Assembly, // System.Console
            typeof(Uri).Assembly, // System.Private.Uri
            typeof(AssemblyTargetedPatchBandAttribute).Assembly, // System.Private.CoreLib
            typeof(NavLink).Assembly, // Microsoft.AspNetCore.Components.Web
            typeof(IQueryable).Assembly, // System.Linq.Expressions
            typeof(HttpClientJsonExtensions).Assembly, // System.Net.Http.Json
            typeof(HttpClient).Assembly, // System.Net.Http
            typeof(IJSRuntime).Assembly, // Microsoft.JSInterop
            typeof(RequiredAttribute).Assembly, // System.ComponentModel.Annotations
            typeof(MudBlazor.MudButton).Assembly, // MudBlazor
            typeof(MudExIcon).Assembly, // MudBlazor.Extensions
            typeof(JsonConvert).Assembly, // Newtonsoft
            typeof(WebAssemblyHostBuilder).Assembly, // Microsoft.AspNetCore.Components.WebAssembly
            typeof(FluentValidation.AbstractValidator<>).Assembly,
        };

        return roots
            .SelectMany(assembly => assembly.GetReferencedAssemblies().Append(assembly.GetName()))
            .Select(name => name.Name)
            .Concat(Closure(_options.AdditionalReferenceRoots))
            .Distinct();
    }

    /// <summary>The names of the roots and of everything they reference; what does not load is left out.</summary>
    private static IEnumerable<string> Closure(IEnumerable<Assembly> roots)
    {
        var queue = new Queue<Assembly>(roots);
        var seen = queue.Select(a => a.GetName().Name).ToHashSet();
        var tried = new HashSet<string>(seen);
        while (queue.TryDequeue(out var assembly))
        {
            foreach (var reference in assembly.GetReferencedAssemblies())
            {
                if (!tried.Add(reference.Name))
                    continue;

                try
                {
                    queue.Enqueue(Assembly.Load(reference));
                    seen.Add(reference.Name);
                }
                catch (Exception e) when (e is FileNotFoundException or FileLoadException or BadImageFormatException)
                {
                    // trimmed away or not part of this platform
                }
            }
        }

        return seen;
    }
}
