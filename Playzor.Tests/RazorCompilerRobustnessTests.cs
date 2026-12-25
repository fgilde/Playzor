using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using NUnit.Framework;
using Playzor.Compiler;
using Playzor.Core;
using Playzor.Tests.Support;

namespace Playzor.Tests;

[TestFixture]
public class RazorCompilerRobustnessTests
{
    private static CompileRequest Request(params (string Path, string Content)[] files) => RazorCompilerTests.Request(files);

    private sealed class CancellingReferences(CancellationTokenSource cts) : IReferenceSource
    {
        public async ValueTask<IReadOnlyList<MetadataReference>> GetReferencesAsync(CancellationToken ct = default)
        { var list = await new TestReferences().GetReferencesAsync(); cts.Cancel(); return list; }
    }

    private sealed class CountingReferences : IReferenceSource
    {
        public int Calls;
        public ValueTask<IReadOnlyList<MetadataReference>> GetReferencesAsync(CancellationToken ct = default)
        { Calls++; return new TestReferences().GetReferencesAsync(); }
    }

    private sealed class FixedReferences(IReadOnlyList<MetadataReference> references) : IReferenceSource
    {
        public ValueTask<IReadOnlyList<MetadataReference>> GetReferencesAsync(CancellationToken ct = default) => new(references);
    }

    /// <summary>An empty list that does something when the compiler reads it: a known point in the run.</summary>
    private sealed class ActingList<T>(Action onRead) : IReadOnlyList<T>
    {
        public int Count { get { onRead(); return 0; } }
        public T this[int index] => throw new ArgumentOutOfRangeException(nameof(index));
        public IEnumerator<T> GetEnumerator() { onRead(); return Enumerable.Empty<T>().GetEnumerator(); }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static readonly string TooDeep =
        string.Concat(Enumerable.Repeat("<div>", 2000)) + string.Concat(Enumerable.Repeat("</div>", 2000));

    /// <summary>
    /// Compiles <see cref="TooDeep"/> where it is too deep on every platform. The default stack does not do: it has 1.5 MB on
    /// Windows, but usually 8 MB on Linux, where the same source compiles. On this one razor stops at 400 to 800 levels,
    /// depending on how far the runtime has optimised it.
    /// </summary>
    private static Task<CompileResult> CompileOnSmallStack(CompileRequest request, CancellationToken ct = default)
    {
        Task<CompileResult> compile = null;
        var thread = new Thread(() => compile = RazorCompilerTests.Compiler.CompileAsync(request, ct), maxStackSize: 512 * 1024);
        thread.Start();
        thread.Join();
        Assert.That(compile.IsCompleted, Is.True, "The compile left the thread, so the size of its stack says nothing.");
        return compile;
    }

    [Test] public void A_cancelled_token_stops_before_any_work()
    {
        var references = new CountingReferences();
        Assert.That(async () => await new RazorCompiler(references).CompileAsync(Request(("Home.razor", "<h1>x</h1>")), new CancellationToken(true)),
            Throws.InstanceOf<OperationCanceledException>());
        Assert.That(references.Calls, Is.Zero);
    }

    [Test] public void Cancelling_while_the_references_load_stops_the_compile()
    {
        using var cts = new CancellationTokenSource();
        var compiler = new RazorCompiler(new CancellingReferences(cts));
        Assert.That(async () => await compiler.CompileAsync(Request(("Home.razor", "<h1>x</h1>")), cts.Token), Throws.InstanceOf<OperationCanceledException>());
    }

    [Test] public async Task Parallel_compiles_do_not_mix()
    {
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(() => RazorCompilerTests.Compiler.CompileAsync(
            Request(($"Page{i}.razor", $"<h1>{i}</h1>"), ($"C{i}.cs", $"namespace Try.UserComponents; public class C{i} {{ }}")) with { AssemblyName = $"A{i}" }))));
        for (var i = 0; i < 8; i++)
        {
            Assert.That(results[i].Succeeded, Is.True);
            Assert.That(TestAssembly.Name(results[i].Assembly), Is.EqualTo($"A{i}"));
            Assert.That(TestAssembly.TypeNames(results[i].Assembly).Where(n => n.StartsWith("Try.UserComponents.")),
                Is.EquivalentTo(new[] { $"Try.UserComponents.Page{i}", $"Try.UserComponents.C{i}" }));
        }
    }

    [Test] public async Task The_same_request_gives_the_same_bytes()
    {
        // what the compilers name themselves: an anonymous type, a closure, a state machine, the handlers and keys of razor
        var request = Request(
            ("__Main.razor", "<Card /><button @onclick=\"() => _n++\">@_n</button>\n@code { int _n; Func<int> F() { var a = new { N = _n }; return () => a.N; } }"),
            ("Components/Card.razor", "<p>c</p>"),
            ("Calc.cs", "namespace Try.UserComponents; public class Calc { public async System.Threading.Tasks.Task M() => await System.Threading.Tasks.Task.Yield(); }"));
        var first = await RazorCompilerTests.Compiler.CompileAsync(request);
        var second = await new RazorCompiler(new TestReferences()).CompileAsync(request);
        Assert.That(first.Succeeded, Is.True);
        Assert.That(second.Assembly, Is.EqualTo(first.Assembly));
    }

    [Test] public void Bad_requests_are_refused()
    {
        Assert.That(async () => await RazorCompilerTests.Compiler.CompileAsync(null), Throws.ArgumentNullException);
        Assert.That(async () => await RazorCompilerTests.Compiler.CompileAsync(new CompileRequest(null)), Throws.ArgumentNullException);
        Assert.That(async () => await RazorCompilerTests.Compiler.CompileAsync(Request(("A/B.cs", "class X {}"), (@"A\B.cs", "class Y {}"))),
            Throws.ArgumentException.With.Message.Contains("A/B.cs"));
    }

    // paths go into #pragma checksum and #line of the generated code; C# ends a line at the last three as well
    [TestCase("A\nB.razor")]
    [TestCase("A\rB.cs")]
    [TestCase("A\tB.razor")]
    [TestCase("A\0B.razor")]
    [TestCase("A\"B.razor")]
    [TestCase("A\u0085B.razor")]
    [TestCase("A\u2028B.razor")]
    [TestCase("A\u2029B.razor")]
    public void A_path_that_could_break_out_of_a_directive_is_refused(string path) =>
        Assert.That(async () => await RazorCompilerTests.Compiler.CompileAsync(Request((path, ""))),
            Throws.ArgumentException.With.Message.Contains(path));

    [TestCase("my.public")]
    [TestCase("class")]
    public void A_keyword_in_the_root_namespace_is_refused(string rootNamespace) =>
        Assert.That(async () => await RazorCompilerTests.Compiler.CompileAsync(Request(("Pages/Home.razor", "<h1>x</h1>")) with { RootNamespace = rootNamespace }),
            Throws.ArgumentException.With.Message.Contains(rootNamespace));

    [Test] public async Task A_keyword_folder_leaves_the_root_namespace_alone()
    {
        // "record" is a keyword only in some places, a namespace may have that name
        var r = await RazorCompilerTests.Compiler.CompileAsync(Request(("public/Home.razor", "<h1>x</h1>")) with { RootNamespace = "my.record" });
        Assert.That(r.Succeeded, Is.True);
        Assert.That(TestAssembly.TypeNames(r.Assembly), Does.Contain("my.record._public.Home"));
    }

    [Test] public void A_file_that_is_null_or_has_no_path_is_refused()
    {
        var good = new CodeFile { Path = "Home.razor", Content = "" };
        Assert.That(async () => await RazorCompilerTests.Compiler.CompileAsync(new CompileRequest([good, null])),
            Throws.ArgumentException.With.Message.Contains("Files[1]"));
        Assert.That(async () => await RazorCompilerTests.Compiler.CompileAsync(new CompileRequest([good, new CodeFile { Content = "" }])),
            Throws.ArgumentException.With.Message.Contains("Files[1]"));
    }

    // Without the check in front of the file razor would start on it and end in PLZ0001. In a folder razor meets it earlier.
    [TestCase("Home.razor")]
    [TestCase("Pages/Home.razor")]
    public void A_cancelled_compile_does_not_start_on_the_next_file(string path)
    {
        using var cts = new CancellationTokenSource();
        var request = Request((path, TooDeep)) with { Usings = new ActingList<string>(cts.Cancel) };
        Assert.That(async () => await CompileOnSmallStack(request, cts.Token), Throws.InstanceOf<OperationCanceledException>());
    }

    // in a folder razor meets the file earlier, while the usings are collected
    [TestCase("Home.razor")]
    [TestCase("Pages/Home.razor")]
    public async Task Source_that_is_nested_too_deeply_is_an_error_of_the_result(string path)
    {
        var r = await CompileOnSmallStack(Request((path, TooDeep)));
        Assert.That(r.Succeeded, Is.False);
        Assert.That(r.Assembly, Is.Null);
        Assert.That(r.Diagnostics.Select(d => (d.Code, d.Severity, d.Kind)),
            Is.EqualTo(new[] { ("PLZ0001", DiagnosticSeverity.Error, CompilationDiagnosticKind.Razor) }));
    }

    // No source does this safely: a little less nesting and the stack really overflows. So the references throw what Roslyn throws.
    [Test] public async Task Nesting_the_csharp_compiler_gives_up_on_is_an_error_of_the_csharp_compiler()
    {
        var compiler = new RazorCompiler(new FixedReferences(new ActingList<MetadataReference>(
            () => throw new AggregateException(new AggregateException(new InsufficientExecutionStackException())))));
        var r = await compiler.CompileAsync(Request(("A.cs", "class A { }")));
        Assert.That(r.Assembly, Is.Null);
        Assert.That(r.Diagnostics.Select(d => (d.Code, d.Severity, d.Kind)),
            Is.EqualTo(new[] { ("PLZ0001", DiagnosticSeverity.Error, CompilationDiagnosticKind.CSharp) }));
    }

    private static IEnumerable<TestCaseData> Exceptions()
    {
        var tooDeep = new InsufficientExecutionStackException();
        yield return new TestCaseData(tooDeep, true).SetArgDisplayNames("plain");
        yield return new TestCaseData(new AggregateException(tooDeep, new AggregateException(tooDeep)), true).SetArgDisplayNames("nested aggregate");
        yield return new TestCaseData(new AggregateException(tooDeep, new InvalidOperationException()), false).SetArgDisplayNames("mixed aggregate");
        yield return new TestCaseData(new AggregateException(), false).SetArgDisplayNames("empty aggregate");
        yield return new TestCaseData(new InvalidOperationException(), false).SetArgDisplayNames("another exception");
    }

    [TestCaseSource(nameof(Exceptions))]
    public void Only_a_stack_that_ran_short_means_nested_too_deeply(Exception exception, bool expected) =>
        Assert.That(RazorCompiler.IsNestedTooDeeply(exception), Is.EqualTo(expected));
}
