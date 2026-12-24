using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Playzor.Core;
using Playzor.Tests.Support;

namespace Playzor.Tests;

[TestFixture]
public class FrameworkReferenceSourceTests
{
    private static string Name(Uri uri) => Path.GetFileNameWithoutExtension(uri.AbsolutePath);

    [Test] public async Task Requests_go_to_the_configured_base_address()
    {
        var handler = new DiskFrameworkHandler();
        var source = new FrameworkReferenceSource(new HttpClient(handler), new PlayzorCompilerOptions { FrameworkBaseAddress = "https://app.test/sub" });
        Assert.That(await source.GetReferencesAsync(), Is.Not.Empty);
        Assert.That(handler.Requests.Select(u => u.AbsoluteUri), Has.All.StartsWith("https://app.test/sub/_framework/").And.All.EndsWith(".dll"));
    }

    [TestCase("https://app.test/")]
    [TestCase("https://app.test/sub/")]   // an app with <base href="/sub/">
    public async Task Falls_back_to_the_clients_base_address(string baseAddress)
    {
        var handler = new DiskFrameworkHandler();
        await new FrameworkReferenceSource(new HttpClient(handler) { BaseAddress = new Uri(baseAddress) }).GetReferencesAsync();
        Assert.That(handler.Requests.Select(u => u.AbsoluteUri), Has.All.StartsWith(baseAddress + "_framework/"));
    }

    [Test] public void Without_a_base_address_the_error_says_what_to_set() =>
        Assert.That(async () => await new FrameworkReferenceSource(new HttpClient(new DiskFrameworkHandler())).GetReferencesAsync(),
            Throws.InvalidOperationException.With.Message.Contains("FrameworkBaseAddress"));

    [Test] public async Task The_default_set_is_the_playground_roots_with_their_direct_references()
    {
        var handler = new DiskFrameworkHandler();
        await new FrameworkReferenceSource(new HttpClient(handler) { BaseAddress = new Uri("https://app.test/") }).GetReferencesAsync();
        var names = handler.Requests.Select(Name).ToList();
        Assert.That(names, Is.SupersetOf(new[] { "MudBlazor", "MudBlazor.Extensions", "Newtonsoft.Json", "FluentValidation", "Microsoft.AspNetCore.Components.Web", "System.Private.CoreLib" }));
        Assert.That(names, Has.None.EqualTo("Playzor.Blazor.Editor"));
        Assert.That(names, Is.Unique);
    }

    [Test] public async Task Additional_roots_bring_everything_they_reference()
    {
        var handler = new DiskFrameworkHandler();
        var options = new PlayzorCompilerOptions { FrameworkBaseAddress = "https://app.test/" };
        options.AdditionalReferenceRoots.Add(typeof(Playzor.Blazor.Editor.Components.PlayzorEditor).Assembly);
        await new FrameworkReferenceSource(new HttpClient(handler), options).GetReferencesAsync();
        // editor -> core -> compiler -> Microsoft.CodeAnalysis.Razor: three steps away
        Assert.That(handler.Requests.Select(Name), Is.SupersetOf(new[] { "Playzor.Blazor.Editor", "Playzor.Core", "Blazored.LocalStorage", "Microsoft.CodeAnalysis.Razor" }));
    }

    [Test] public async Task Assemblies_the_host_does_not_serve_are_left_out()
    {
        var handler = new DiskFrameworkHandler { Missing = { "FluentValidation" } };
        var references = await new FrameworkReferenceSource(new HttpClient(handler) { BaseAddress = new Uri("https://app.test/") }).GetReferencesAsync();
        Assert.That(references, Has.Count.EqualTo(handler.Requests.Count - 1));
    }

    [Test] public async Task Loads_once_and_a_failed_load_is_tried_again()
    {
        var handler = new DiskFrameworkHandler { Fail = true };
        var source = new FrameworkReferenceSource(new HttpClient(handler) { BaseAddress = new Uri("https://app.test/") });
        Assert.That(async () => await source.GetReferencesAsync(), Throws.InstanceOf<HttpRequestException>());
        handler.Fail = false;
        var first = await source.GetReferencesAsync();
        var requests = handler.Requests.Count;
        Assert.That(await source.GetReferencesAsync(), Is.SameAs(first));
        Assert.That(handler.Requests, Has.Count.EqualTo(requests));
        source.Reset();
        Assert.That(await source.GetReferencesAsync(), Is.Not.SameAs(first));
    }

    [Test] public async Task A_load_without_the_core_library_says_what_to_check_and_is_tried_again()
    {
        var handler = new DiskFrameworkHandler { Status = HttpStatusCode.NotFound };
        var source = new FrameworkReferenceSource(new HttpClient(handler) { BaseAddress = new Uri("https://app.test/sub/") });
        Assert.That(async () => await source.GetReferencesAsync(), Throws.InvalidOperationException
            .With.Message.Contains("https://app.test/sub/_framework/")
            .And.Message.Contains("WasmEnableWebcil=false")
            .And.Message.Contains("WasmFingerprintAssets=false"));
        handler.Status = null;
        Assert.That(await source.GetReferencesAsync(), Is.Not.Empty);
    }

    /// <summary>A single-page fallback answers an unknown path with 200 and its index.html.</summary>
    [TestCase("<!DOCTYPE html>")]
    [TestCase("")]
    public async Task A_web_page_for_the_core_library_counts_as_not_served_and_is_tried_again(string answer)
    {
        var handler = new DiskFrameworkHandler { Answers = { ["System.Private.CoreLib"] = System.Text.Encoding.UTF8.GetBytes(answer) } };
        var source = new FrameworkReferenceSource(new HttpClient(handler) { BaseAddress = new Uri("https://app.test/sub/") });
        Assert.That(async () => await source.GetReferencesAsync(), Throws.InvalidOperationException
            .With.Message.Contains("https://app.test/sub/_framework/")
            .And.Message.Contains("WasmEnableWebcil=false")
            .And.Message.Contains("WasmFingerprintAssets=false"));
        handler.Answers.Clear();
        Assert.That(await source.GetReferencesAsync(), Is.Not.Empty);
    }

    [Test] public async Task A_status_other_than_not_found_fails_the_load_and_is_tried_again()
    {
        var handler = new DiskFrameworkHandler { Status = HttpStatusCode.InternalServerError };
        var source = new FrameworkReferenceSource(new HttpClient(handler) { BaseAddress = new Uri("https://app.test/") });
        Assert.That(async () => await source.GetReferencesAsync(), Throws.InstanceOf<HttpRequestException>());
        handler.Status = null;
        Assert.That(await source.GetReferencesAsync(), Is.Not.Empty);
    }

    [Test] public async Task A_cancelled_caller_does_not_cancel_the_load_for_the_others()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new DiskFrameworkHandler { Gate = gate.Task };
        var source = new FrameworkReferenceSource(new HttpClient(handler) { BaseAddress = new Uri("https://app.test/") });
        using var cts = new CancellationTokenSource();
        var cancelled = source.GetReferencesAsync(cts.Token).AsTask();
        var other = source.GetReferencesAsync().AsTask();
        cts.Cancel();
        Assert.That(async () => await cancelled, Throws.InstanceOf<OperationCanceledException>());
        gate.SetResult();
        Assert.That(await other, Is.Not.Empty);
        Assert.That(handler.Requests, Is.Unique);   // one load for both
    }
}
