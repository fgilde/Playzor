using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using NUnit.Framework;
using Playzor.Compiler;
using Playzor.Core;
using Playzor.Tests.Support;

namespace Playzor.Tests;

[TestFixture]
public class RazorCompilerTests
{
    internal static readonly RazorCompiler Compiler = new(new TestReferences());
    internal static CompileRequest Request(params (string Path, string Content)[] files) =>
        new(files.Select(f => new CodeFile { Path = f.Path, Content = f.Content }).ToList());
    private const string Calc = "namespace Try.UserComponents; public static class Calc { public static int Two => 2; }";

    [Test] public async Task Compiles_a_component_and_a_class()
    {
        var r = await Compiler.CompileAsync(Request(("Home.razor", "<h1>@Calc.Two</h1>"), ("Calc.cs", Calc)));
        Assert.That(r.Succeeded, Is.True);
        Assert.That(TestAssembly.Name(r.Assembly), Is.EqualTo("Try.UserComponents"));
        Assert.That(TestAssembly.TypeNames(r.Assembly), Does.Contain("Try.UserComponents.Home").And.Contain("Try.UserComponents.Calc"));
    }

    [Test] public async Task Assembly_name_and_root_namespace_come_from_the_request()
    {
        var r = await Compiler.CompileAsync(Request(("Pages/Home.razor", "<h1>x</h1>")) with { AssemblyName = "Liebherr.Check", RootNamespace = "Liebherr.Check" });
        Assert.That(TestAssembly.Name(r.Assembly), Is.EqualTo("Liebherr.Check"));
        Assert.That(TestAssembly.TypeNames(r.Assembly), Does.Contain("Liebherr.Check.Pages.Home"));
    }

    [Test] public async Task Usings_are_ambient_and_can_be_replaced()
    {
        var files = Request(("Home.razor", "<MudText>@JsonConvert.SerializeObject(1)</MudText>"));
        var withDefaults = await Compiler.CompileAsync(files);
        Assert.That(withDefaults.Succeeded, Is.True);
        Assert.That(withDefaults.Diagnostics.Select(d => d.Code), Has.None.EqualTo("RZ10012"));   // MudText was bound as a component
        var without = await Compiler.CompileAsync(files with { Usings = [] });
        Assert.That(without.Diagnostics.Select(d => d.Code), Does.Contain("CS0103"));
    }

    [Test] public async Task An_imports_file_adds_to_the_usings_for_its_folder_and_below()
    {
        const string page = "<p>@(new StringBuilder().Append(1))</p>";
        Assert.That((await Compiler.CompileAsync(Request(("Home.razor", page), ("_Imports.razor", "@using System.Text")))).Succeeded, Is.True);
        Assert.That((await Compiler.CompileAsync(Request(("Pages/Home.razor", page), ("Pages/_Imports.razor", "@using System.Text")))).Succeeded, Is.True);
        Assert.That((await Compiler.CompileAsync(Request(("Home.razor", page), ("Pages/_Imports.razor", "@using System.Text")))).Succeeded, Is.False);
    }

    [Test] public async Task A_component_in_a_folder_is_usable_by_its_short_name()
    {
        var r = await Compiler.CompileAsync(Request(("Home.razor", "<Card />"), ("Components/Card.razor", "<p>c</p>")));
        Assert.That(r.Succeeded, Is.True);
        Assert.That(r.Diagnostics.Select(d => d.Code), Has.None.EqualTo("RZ10012"));
    }

    [TestCase("my-pages")]
    [TestCase("2024")]
    [TestCase("my pages")]
    [TestCase("my.pages")]
    [TestCase("public")]
    [TestCase("a/default/b-c")]
    public async Task A_folder_name_that_is_no_identifier_compiles(string folder)
    {
        var r = await Compiler.CompileAsync(Request(("__Main.razor", "<Card @ref=\"card\" />\n@code { Card card; }"), (folder + "/Card.razor", "<p>c</p>")));
        Assert.That(r.Diagnostics.Select(d => d.Code), Is.Empty);
        Assert.That(r.Succeeded, Is.True);
    }

    [TestCase("@using Foo\n<Card />")]
    [TestCase("<Foo.Card />")]
    public async Task A_component_with_its_own_namespace_can_be_alone_in_its_folder(string main)
    {
        var r = await Compiler.CompileAsync(Request(("__Main.razor", main), ("A/Card.razor", "@namespace Foo\n<p>c</p>")));
        Assert.That(r.Diagnostics.Select(d => d.Code), Is.Empty);
        Assert.That(TestAssembly.TypeNames(r.Assembly), Does.Contain("Foo.Card"));
    }

    [Test] public async Task A_folder_without_components_gets_no_using()
    {
        var r = await Compiler.CompileAsync(Request(("__Main.razor", "<h1>x</h1>"), ("assets/site.css", "x"), ("my-data/app.json", "{}")));
        Assert.That(r.Diagnostics.Select(d => d.Code), Is.Empty);   // a using without its namespace is CS0234
        Assert.That(r.Succeeded, Is.True);
    }

    [Test] public async Task Text_files_are_ignored_and_need_no_using()
    {
        var request = Request(("__Main.razor", "<h1>x</h1>"), ("api/Dockerfile", "FROM x"), ("assets/site.css", "x {"));
        Assert.That(request.Files.Skip(1).Select(f => f.Type), Has.All.EqualTo(CodeFileType.Text));   // inferred from the path
        var r = await Compiler.CompileAsync(request);
        Assert.That(r.Diagnostics, Is.Empty);
        Assert.That(r.Succeeded, Is.True);
    }

    [Test] public void Two_text_files_may_not_share_a_path() =>
        Assert.That(async () => await Compiler.CompileAsync(Request(("assets/site.css", "a"), (@"assets\site.css", "b"))),
            Throws.ArgumentException);

    [Test] public async Task Files_that_are_not_code_are_ignored()
    {
        var r = await Compiler.CompileAsync(Request(("Home.razor", "<h1>x</h1>"), ("app.json", "{ not json"), ("wwwroot/site.css", "x"),
            ("Dockerfile", "FROM x"), ("__Packages.ref", "[]"), ("notes", "x")));
        Assert.That(r.Succeeded, Is.True);
        Assert.That(r.Diagnostics, Is.Empty);
    }

    [Test] public async Task Provider_tags_go_in_front_of_the_main_file_on_request()
    {
        var r = await Compiler.CompileAsync(Request(("__Main.razor", "<h1>x</h1>")) with { AddUiProviders = true });
        Assert.That(r.Succeeded, Is.True);
    }

    [Test] public async Task Provider_tags_are_left_out_unless_requested()
    {
        var request = Request(("__Main.razor", "<h1>x</h1>"));   // nothing in it needs MudBlazor
        var without = await Compiler.CompileAsync(request);
        var with = await Compiler.CompileAsync(request with { AddUiProviders = true });
        Assert.That(TestAssembly.ReferencedAssemblies(without.Assembly), Has.None.EqualTo("MudBlazor"));
        Assert.That(TestAssembly.ReferencedAssemblies(with.Assembly), Does.Contain("MudBlazor"));
    }

    [Test] public async Task Compiles_against_a_folder_of_dlls()
    {
        var compiler = new RazorCompiler(new DirectoryReferenceSource(Path.GetDirectoryName(typeof(object).Assembly.Location)!));
        Assert.That((await compiler.CompileAsync(Request(("Calc.cs", Calc)))).Succeeded, Is.True);
    }

    [Test] public async Task The_result_survives_json()
    {
        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var r = await Compiler.CompileAsync(Request(("Home.razor", "<NoSuchThing />"), ("Calc.cs", Calc)));
        var copy = JsonSerializer.Deserialize<CompileResult>(JsonSerializer.Serialize(r, web), web);
        Assert.That(copy.Assembly, Is.EqualTo(r.Assembly));
        Assert.That(copy.Diagnostics, Is.EqualTo(r.Diagnostics));
        Assert.That(copy.Succeeded, Is.True);
    }
}
