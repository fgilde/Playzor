using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using NUnit.Framework;
using Playzor.Core;
using Playzor.Tests.Support;

namespace Playzor.Tests;

[TestFixture]
public class CompilationServiceTests
{
    private const string Page = "@page \"/__main\"\n";   // the editor puts this line in front of the main file

    internal static CompilationService Service(DiskFrameworkHandler handler = null) =>
        new(new HttpClient(handler ?? new DiskFrameworkHandler()) { BaseAddress = new Uri("http://app.test/") }, new NugetReferenceService(null, null));

    internal static Task<CompileToAssemblyResult> Compile(CompilationService service, params (string Path, string Content)[] files) =>
        service.CompileToAssemblyAsync(files.Select(f => new CodeFile { Path = f.Path, Content = f.Content }).ToList(), [], null);

    private static IEnumerable<CompilationDiagnostic> Errors(CompileToAssemblyResult r) => r.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error);

    [Test]
    public async Task Default_snippet_compiles()
    {
        var r = await Compile(Service(), ("__Main.razor", Page + CoreConstants.MainComponentDefaultFileContent));
        Assert.That(Errors(r), Is.Empty);
        Assert.That(r.AssemblyBytes, Is.Not.Null.And.Not.Empty);
    }

    [Test]
    public async Task Error_in_the_main_file_reports_the_users_line()
    {
        var r = await Compile(Service(), ("__Main.razor", Page + "<h1>x</h1>\n@code {\n    int X = \"no\";\n}"));
        var error = Errors(r).Single();
        Assert.That((error.Code, error.File, error.Line), Is.EqualTo(("CS0029", "__Main.razor", (int?)3)));
        Assert.That(r.AssemblyBytes, Is.Null.Or.Empty);
    }

    [Test]
    public async Task Component_in_a_folder_and_a_class_compile()
    {
        var r = await Compile(Service(),
            ("__Main.razor", Page + "<Card />\n<p>@Calc.Two</p>"),
            ("Components/Card.razor", "<p>card</p>"),
            ("Services/Calc.cs", "namespace Try.UserComponents { public static class Calc { public static int Two => 2; } }"),
            ("__Packages.ref", "[]"));
        Assert.That(Errors(r), Is.Empty);
        Assert.That(r.AssemblyBytes, Is.Not.Empty);
    }

    [Test]
    public async Task Imports_file_replaces_the_default_usings()
    {
        const string main = Page + "@code { string S = JsonConvert.SerializeObject(1); }";
        Assert.That(Errors(await Compile(Service(), ("__Main.razor", main))), Is.Empty);
        var replaced = await Compile(Service(), ("__Main.razor", main), ("_Imports.razor", "@using System.Text"));
        Assert.That(Errors(replaced).Select(d => d.Code), Does.Contain("CS0103"));
    }
}
