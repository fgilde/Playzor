using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using NUnit.Framework;
using Playzor.Compiler;
using Playzor.Core;
using Playzor.Tests.Support;

namespace Playzor.Tests;

[TestFixture]
public class RazorCompilerDiagnosticsTests
{
    private static readonly RazorCompiler Compiler = RazorCompilerTests.Compiler;
    private static CompileRequest Request(params (string Path, string Content)[] files) => RazorCompilerTests.Request(files);
    private static (string Code, string File, int? Line) Key(CompilationDiagnostic d) => (d.Code, d.File, d.Line);
    private static IEnumerable<CompilationDiagnostic> Errors(CompileResult r) => r.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error);
    private const string Broken = "<p>card</p>\n\n@code {\n    int X = \"no\";\n}";

    [Test] public async Task CSharp_error_in_a_component_names_file_and_line()
    {
        var r = await Compiler.CompileAsync(Request(("Components/Card.razor", Broken)));
        Assert.That(Errors(r).Select(Key), Is.EqualTo(new[] { ("CS0029", "Components/Card.razor", (int?)4) }));
        Assert.That(Errors(r).Single().Kind, Is.EqualTo(CompilationDiagnosticKind.CSharp));
        Assert.That(r.Succeeded, Is.False);
        Assert.That(r.Assembly, Is.Null);
    }

    [Test] public async Task Path_is_reported_as_it_was_sent()
    {
        var r = await Compiler.CompileAsync(Request((@"Components\Card.razor", Broken)));
        Assert.That(Errors(r).Select(Key), Is.EqualTo(new[] { ("CS0029", @"Components\Card.razor", (int?)4) }));
    }

    [Test] public async Task CSharp_error_in_a_class_names_file_and_line()
    {
        var r = await Compiler.CompileAsync(Request(("Services/Calc.cs", "namespace App;\npublic class Calc {\n    int X = \"no\";\n}")));
        Assert.That(Errors(r).Select(Key), Is.EqualTo(new[] { ("CS0029", "Services/Calc.cs", (int?)3) }));
    }

    [Test] public async Task Line_endings_and_leading_blank_lines_do_not_shift_the_line()
    {
        var r = await Compiler.CompileAsync(Request(("Home.razor", "\r\n\r\n<h1>x</h1>\r\n@code {\r\n    int X = \"no\";\r\n}")));
        Assert.That(Errors(r).Select(Key), Is.EqualTo(new[] { ("CS0029", "Home.razor", (int?)5) }));
    }

    [Test] public async Task Razor_error_names_file_and_line_and_nothing_is_emitted()
    {
        var r = await Compiler.CompileAsync(Request(("Pages/Bad.razor", "<h1>x</h1>\n<p>\n@code {\n")));
        var error = Errors(r).First(d => d.Code == "RZ1006");
        Assert.That((error.File, error.Line, error.Kind), Is.EqualTo(("Pages/Bad.razor", (int?)3, CompilationDiagnosticKind.Razor)));
        Assert.That(r.Assembly, Is.Null);
    }

    [Test] public async Task Razor_diagnostic_without_a_position_still_names_the_file()
    {
        var r = await Compiler.CompileAsync(Request(("index.razor", "<h1>x</h1>")));
        Assert.That(r.Diagnostics.Select(Key), Does.Contain(("RZ10011", "index.razor", (int?)null)));
    }

    [Test] public async Task Error_in_the_imports_file_is_reported_once_against_it()
    {
        var r = await Compiler.CompileAsync(Request(("Home.razor", "<h1>x</h1>"), ("Components/Card.razor", "<p>c</p>"),
            ("_Imports.razor", "@using System.Text\n@using Nope.Missing")));
        Assert.That(Errors(r).Select(Key), Is.EqualTo(new[] { ("CS0246", "_Imports.razor", (int?)2) }));
    }

    [Test] public async Task Emit_errors_come_back_as_diagnostics()
    {
        // without Microsoft.CSharp the binder is content and only emitting fails (CS0656)
        var compiler = new RazorCompiler(new TestReferences("Microsoft.CSharp"));
        var r = await compiler.CompileAsync(Request(("D.cs", "namespace App;\npublic class D {\n    public object M(dynamic d) => d.Foo();\n}")));
        Assert.That(Errors(r).Select(Key), Does.Contain(("CS0656", "D.cs", (int?)3)));
        Assert.That(r.Assembly, Is.Null);
    }

    [Test] public async Task Source_generators_do_not_run()
    {
        var r = await Compiler.CompileAsync(Request(("R.cs",
            "using System.Text.RegularExpressions;\nnamespace App;\npublic partial class R {\n    [GeneratedRegex(\"a+\")]\n    private static partial Regex A();\n}")));
        Assert.That(Errors(r).Select(d => d.Code), Does.Contain("CS8795"));   // nobody wrote the other half
    }

    [Test] public async Task Provider_lines_do_not_shift_the_main_file()
    {
        var r = await Compiler.CompileAsync(Request(("__Main.razor", "<h1>x</h1>\n@code {\n    int X = \"no\";\n}"), ("Components/Card.razor", Broken)) with { AddUiProviders = true });
        Assert.That(Errors(r).Select(Key), Is.EquivalentTo(new[] { ("CS0029", "__Main.razor", (int?)3), ("CS0029", "Components/Card.razor", (int?)4) }));
    }

    [Test] public async Task Diagnostic_on_a_provider_line_has_no_line()
    {
        // without the usings nobody knows the two provider tags, the user's own tag is on line 1
        var r = await Compiler.CompileAsync(Request(("__Main.razor", "<NoSuchThing />")) with { AddUiProviders = true, Usings = [] });
        Assert.That(r.Diagnostics.Select(Key), Is.EquivalentTo(new[]
            { ("RZ10012", "__Main.razor", (int?)null), ("RZ10012", "__Main.razor", null), ("RZ10012", "__Main.razor", 1) }));
    }

    [Test] public async Task Warnings_are_reported_and_do_not_fail_the_build()
    {
        var r = await Compiler.CompileAsync(Request(("Home.razor", "<NoSuchThing />")));
        Assert.That(r.Succeeded, Is.True);
        Assert.That(r.Diagnostics.Select(Key), Does.Contain(("RZ10012", "Home.razor", (int?)1)));
    }

    [Test] public async Task Razor_error_in_the_imports_file_is_reported_once_against_it()
    {
        // razor repeats it for every component, each time with the position in the imports file
        var r = await Compiler.CompileAsync(Request(("Home.razor", "<h1>x</h1>"), ("Components/Card.razor", "<p>c</p>"),
            ("_Imports.razor", "@using System.Text\n@inherits")));
        Assert.That(Errors(r).Select(d => (d.File, d.Line, d.Kind)), Is.EqualTo(new[] { ("_Imports.razor", (int?)2, CompilationDiagnosticKind.Razor) }));
    }
}
