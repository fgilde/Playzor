using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using NUnit.Framework;
using Playzor.Compiler;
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

    // in a folder razor meets the file earlier, while the usings are collected
    [TestCase("Home.razor")]
    [TestCase("Pages/Home.razor")]
    public async Task Source_that_is_nested_too_deeply_is_an_error_of_the_result(string path)
    {
        const int depth = 2000;
        var source = string.Concat(Enumerable.Repeat("<div>", depth)) + string.Concat(Enumerable.Repeat("</div>", depth));
        var r = await RazorCompilerTests.Compiler.CompileAsync(Request((path, source)));
        Assert.That(r.Succeeded, Is.False);
        Assert.That(r.Assembly, Is.Null);
        Assert.That(r.Diagnostics.Select(d => (d.Code, d.Severity)), Is.EqualTo(new[] { ("PLZ0001", DiagnosticSeverity.Error) }));
    }
}
