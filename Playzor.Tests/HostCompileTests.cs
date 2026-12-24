using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using NUnit.Framework;
using Playzor.Blazor.Editor.Services;
using Playzor.Compiler;
using Playzor.Core;

namespace Playzor.Tests;

[TestFixture]
public class HostCompileTests
{
    private static readonly IReadOnlyList<CodeFile> Files = [new CodeFile { Path = "Home.razor", Content = "<h1>x</h1>" }, new CodeFile { Path = "app.json", Content = "{}" }];
    private static readonly CompileResult Ok = new(null, []);

    [Test]
    public async Task Hands_the_files_over_untouched()
    {
        IReadOnlyList<CodeFile> seen = null;
        var result = await new HostCompile().RunAsync((files, _) => { seen = files; return Task.FromResult(Ok); }, Files);
        Assert.That(seen, Is.SameAs(Files));
        Assert.That(result, Is.SameAs(Ok));
    }

    [Test]
    public async Task A_newer_run_wins()
    {
        var host = new HostCompile();
        var slow = new TaskCompletionSource<CompileResult>();
        CancellationToken firstToken = default;
        var first = host.RunAsync((_, ct) => { firstToken = ct; return slow.Task; }, Files);
        var second = await host.RunAsync((_, _) => Task.FromResult(Ok), Files);
        slow.SetResult(new CompileResult(null, [new CompilationDiagnostic { Code = "OLD", Severity = DiagnosticSeverity.Error }]));
        Assert.That(firstToken.IsCancellationRequested, Is.True);
        Assert.That(await first, Is.Null);
        Assert.That(second, Is.SameAs(Ok));
    }

    [Test]
    public async Task An_overtaken_run_that_ends_first_leaves_the_newer_one_cancellable()
    {
        var host = new HostCompile();
        var slow = new TaskCompletionSource<CompileResult>();
        var first = host.RunAsync((_, _) => slow.Task, Files);
        var second = host.RunAsync(async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return Ok; }, Files);
        slow.SetException(new InvalidOperationException("too late to matter"));
        Assert.That(await first, Is.Null);
        host.Cancel();
        Assert.That(await second.WaitAsync(TimeSpan.FromSeconds(10)), Is.Null);
    }

    [Test]
    public void What_the_handler_throws_reaches_the_caller() =>
        Assert.That(async () => await new HostCompile().RunAsync((_, _) => throw new InvalidOperationException("server"), Files), Throws.InvalidOperationException);

    [Test]
    public void A_timeout_of_the_handler_is_not_a_cancelled_run() =>
        Assert.That(async () => await new HostCompile().RunAsync((_, _) => throw new TaskCanceledException("timeout"), Files), Throws.InstanceOf<TaskCanceledException>());

    [Test]
    public void A_handler_without_a_result_is_an_error() =>
        Assert.That(async () => await new HostCompile().RunAsync((_, _) => Task.FromResult<CompileResult>(null), Files), Throws.InvalidOperationException);

    [Test]
    public async Task A_cancelled_run_returns_null()
    {
        var host = new HostCompile();
        var run = host.RunAsync(async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return Ok; }, Files);
        host.Cancel();
        Assert.That(await run, Is.Null);
    }
}
