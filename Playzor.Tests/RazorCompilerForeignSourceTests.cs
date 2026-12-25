using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using NUnit.Framework;
using Playzor.Compiler;
using Playzor.Core;
using Playzor.Tests.Support;

namespace Playzor.Tests;

/// <summary>Source of people the host does not trust: it reaches nothing on the disk of the host.</summary>
[TestFixture]
public class RazorCompilerForeignSourceTests
{
    private const string OnDisk = "TextOnTheDiskOfTheHost";

    private string _dir;

    [SetUp] public void SetUp() => _dir = Directory.CreateTempSubdirectory("playzor-host").FullName;

    [TearDown] public void TearDown() => Directory.Delete(_dir, true);

    private static Task<CompileResult> CompileAsync(string path, string content) =>
        RazorCompilerTests.Compiler.CompileAsync(RazorCompilerTests.Request((path, content)));

    private string HostFile(string name, string content)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, content);
        return path;
    }

    private static void AssertRefused(CompileResult result, string code, string file, int line)
    {
        Assert.That(result.Assembly, Is.Null);
        Assert.That(result.Diagnostics.Select(d => (d.Code, d.Severity, d.File, d.Line)),
            Is.EqualTo(new[] { (code, DiagnosticSeverity.Error, file, (int?)line) }));
    }

    [TestCase("A.cs", "#r \"{0}\"\npublic class A {{ }}", 1)]
    [TestCase("A.razor", "@code {{\n#r \"{0}\"\n}}", 2)]
    public async Task A_reference_directive_is_refused(string path, string source, int line)
    {
        var library = Path.Combine(_dir, "library.dll");
        File.Copy(TestAssemblies.ByName["System.Linq"], library);
        AssertRefused(await CompileAsync(path, string.Format(source, library)), "CS7011", path, line);
    }

    [Test] public async Task A_reference_directive_loads_nothing()
    {
        var library = Path.Combine(_dir, "library.dll");
        File.Copy(typeof(NUnitAttribute).Assembly.Location, library);
        var compiler = new RazorCompiler(new TestReferences(Path.GetFileNameWithoutExtension(typeof(NUnitAttribute).Assembly.Location)));
        var r = await compiler.CompileAsync(RazorCompilerTests.Request(("A.cs", $"#r \"{library}\"\npublic class A : NUnit.Framework.NUnitAttribute {{ }}")));
        Assert.That(r.Assembly, Is.Null);
        Assert.That(r.Diagnostics.Select(d => d.Code), Is.EquivalentTo(new[] { "CS7011", "CS0234" }), "the type of the library stays unknown");
    }

    [Test] public async Task A_load_directive_is_refused_and_reads_no_file()
    {
        // read, it would add the errors of its text
        var script = HostFile("script.csx", OnDisk);
        AssertRefused(await CompileAsync("A.cs", $"#load \"{script}\"\npublic class A {{ }}"), "CS8097", "A.cs", 1);
    }

    [TestCase("A.cs", "public class A\n{ public unsafe int* P; }")]
    [TestCase("A.razor", "@code {\n unsafe void M() { int i = 0; int* p = &i; } }")]
    public async Task Unsafe_code_is_refused(string path, string source) =>
        AssertRefused(await CompileAsync(path, source), "CS0227", path, 2);

    [Test] public async Task An_included_documentation_file_is_not_read([Values] bool exists)
    {
        var doc = exists ? HostFile("doc.xml", $"<doc><member>{OnDisk}</member></doc>") : Path.Combine(_dir, "missing.xml");
        var r = await CompileAsync("A.cs", $"/// <include file='{doc}' path='doc/member'/>\npublic class A {{ }}");

        // the comment is not looked at: no error, also not one that tells whether the file is there
        Assert.That(r.Diagnostics, Is.Empty);
        Assert.That(r.Succeeded, Is.True);
        foreach (var encoding in new[] { Encoding.UTF8, Encoding.Unicode })
            Assert.That(r.Assembly.AsSpan().IndexOf(encoding.GetBytes(OnDisk)), Is.EqualTo(-1));
    }

    private static IEnumerable<TestCaseData> Paths()
    {
        foreach (var extension in new[] { ".cs", ".razor" })
        {
            yield return new TestCaseData((string _) => @"..\X" + extension).SetArgDisplayNames("parent" + extension);
            yield return new TestCaseData((string dir) => Path.GetRelativePath(Environment.CurrentDirectory, Path.Combine(dir, "X" + extension))).SetArgDisplayNames("relative to a file" + extension);
            yield return new TestCaseData((string dir) => Path.Combine(dir, "X" + extension)).SetArgDisplayNames("absolute" + extension);
            yield return new TestCaseData((string _) => "CON" + extension).SetArgDisplayNames("CON" + extension);
            yield return new TestCaseData((string _) => "NUL" + extension).SetArgDisplayNames("NUL" + extension);
        }
    }

    /// <summary>A path is a name and nothing else: none of these is refused, and none reaches the disk.</summary>
    [TestCaseSource(nameof(Paths))]
    public async Task A_path_does_not_reach_the_disk(Func<string, string> pathIn)
    {
        var path = pathIn(_dir);
        var before = new[] { "X.cs", "X.razor", "_Imports.razor" }.Select(name => HostFile(name, "@using " + OnDisk)).ToDictionary(file => file, File.GetLastWriteTimeUtc);
        var isRazor = path.EndsWith(".razor");

        var good = await CompileAsync(path, isRazor ? "<p>sent</p>" : "public class Sent { }");
        Assert.That(good.Diagnostics, Is.Empty, "neither the file nor the imports next to it are read");
        Assert.That(TestAssembly.TypeNames(good.Assembly).Select(n => n.Split('.')[^1]),
            Is.EquivalentTo(new[] { "<Module>", isRazor ? Path.GetFileNameWithoutExtension(path.Split('\\', '/')[^1]) : "Sent" }));

        var bad = await CompileAsync(path, isRazor ? "<p>sent</p>\n@code { int N = \"no\"; }" : "public class Sent\n{ int N = \"no\"; }");
        AssertRefused(bad, "CS0029", path, 2);

        Assert.That(Directory.GetFiles(_dir), Is.EquivalentTo(before.Keys), "nothing is written");
        foreach (var (file, written) in before)
            Assert.That((File.ReadAllText(file), File.GetLastWriteTimeUtc(file)), Is.EqualTo(("@using " + OnDisk, written)));
    }
}
