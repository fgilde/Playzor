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

    [Test]
    public async Task Error_in_a_folder_component_names_its_path()
    {
        var r = await Compile(Service(), ("__Main.razor", Page + "<h1>x</h1>"), ("Components/Card.razor", "<p>c</p>\n@code {\n    int X = \"no\";\n}"));
        var error = Errors(r).Single();
        Assert.That((error.Code, error.File, error.Line), Is.EqualTo(("CS0029", "Components/Card.razor", (int?)3)));
    }

    [Test]
    public async Task Emit_errors_are_reported()
    {
        var service = Service(new DiskFrameworkHandler { Missing = { "Microsoft.CSharp" } });
        var r = await Compile(service, ("__Main.razor", Page + "<h1>x</h1>"), ("D.cs", "namespace App;\npublic class D {\n    public object M(dynamic d) => d.Foo();\n}"));
        Assert.That(Errors(r).Select(d => d.Code), Does.Contain("CS0656"));
        Assert.That(r.AssemblyBytes, Is.Null.Or.Empty);
    }

    [Test]
    public async Task Without_nuget_no_package_service_is_needed()
    {
        var service = new CompilationService(new HttpClient(new DiskFrameworkHandler()), null,
            new PlayzorCompilerOptions { NuGetEnabled = false, FrameworkBaseAddress = "http://app.test/" });
        var statuses = new List<string>();
        var r = await service.CompileToAssemblyAsync([new CodeFile { Path = "__Main.razor", Content = Page + "<h1>x</h1>" }],
            [new NugetPackage { Id = "Humanizer", Version = "2.14.1" }], s => { statuses.Add(s); return Task.CompletedTask; });
        Assert.That(r.AssemblyBytes, Is.Not.Empty);
        Assert.That(r.Compilation, Is.Not.Null);
        Assert.That(statuses, Is.EqualTo(new[] { "Compiling Assembly" }));
    }

    [Test]
    public async Task An_unreadable_framework_assembly_is_loaded_again_once()
    {
        CodeFile[] files = [new() { Path = "__Main.razor", Content = Page + "<h1>x</h1>" }];
        var retried = await Service(new DiskFrameworkHandler { CorruptOnce = { "FluentValidation" } }).CompileToAssemblyAsync(files, [], null);
        Assert.That(Errors(retried), Is.Empty);
        Assert.That(retried.AssemblyBytes, Is.Not.Empty);

        var notRetried = await Service(new DiskFrameworkHandler { CorruptOnce = { "FluentValidation" } }).CompileToAssemblyAsync(files, [], null, retryOnInMemoryError: false);
        Assert.That(Errors(notRetried).Select(d => d.Code), Does.Contain("CS0009"));
    }

    [Test]
    public async Task An_error_in_the_page_line_has_no_line_of_the_users_file()
    {
        var r = await Compile(Service(), ("__Main.razor", "@page \"no-slash\"\n<h1>x</h1>"));
        var error = Errors(r).First();
        Assert.That((error.File, error.Line), Is.EqualTo(("__Main.razor", (int?)null)));
    }
}
