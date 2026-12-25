using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;
using Playzor.Compiler;
using Playzor.Core;

namespace Playzor.Tests;

[TestFixture]
public class CompilerPackageTests
{
    private static readonly Assembly Compiler = typeof(CompilerDefaults).Assembly;

    [Test] public void Moved_types_keep_their_names_and_are_forwarded_from_core()
    {
        var forwarded = typeof(CoreConstants).Assembly.GetForwardedTypes();
        foreach (var type in new[] { typeof(CodeFile), typeof(CodeFileType), typeof(CompilationDiagnostic), typeof(CompilationDiagnosticKind) })
        {
            Assert.That(type.Assembly, Is.SameAs(Compiler));
            Assert.That(type.Namespace, Is.EqualTo("Playzor.Core"));
            Assert.That(forwarded, Does.Contain(type));
        }
    }

    [Test] public void The_compiler_assembly_references_no_ui()
    {
        string[] banned = ["MudBlazor", "Microsoft.AspNetCore.Components", "Microsoft.JSInterop", "Nextended", "Newtonsoft"];
        var names = Compiler.GetReferencedAssemblies().Select(a => a.Name);
        Assert.That(names.Where(n => banned.Any(n.StartsWith)), Is.Empty);
    }

    [Test] public void Core_constants_carry_the_values_they_had()
    {
        Assert.That(CoreConstants.MainComponentFilePath, Is.EqualTo("__Main.razor"));
        Assert.That(CoreConstants.ImportsFileName, Is.EqualTo("_Imports.razor"));
        Assert.That(CompilationService.DefaultRootNamespace, Is.EqualTo("Try.UserComponents"));
        Assert.That(CoreConstants.DefaultImports.Split('\n').Select(l => l.Trim()), Is.EqualTo(CompilerDefaults.Usings.Select(u => "@using " + u)));
        Assert.That(CompilerDefaults.Usings, Has.Count.EqualTo(13).And.Contain("MudBlazor.Extensions.Components.ObjectEdit"));
        Assert.That(CodeFile.Create("Card.razor").Content, Is.EqualTo("<h1>Card</h1>"));
        Assert.That(CodeFile.Create("_Imports.razor").Content, Is.EqualTo(CoreConstants.DefaultImports));
        Assert.That(CodeFile.Create("Foo.cs").Content, Does.Contain("namespace Try.UserComponents").And.Contain("public class Foo"));
    }

    /// <summary>
    /// A Playzor.Core of an older version runs with a newer Playzor.Compiler and calls these three internals: a changed
    /// signature is a MissingMethodException there, and nothing in this repository would notice.
    /// </summary>
    [Test] public void What_core_uses_of_the_internals_keeps_its_signature()
    {
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic, statics = BindingFlags.Static | BindingFlags.NonPublic;

        var compile = typeof(RazorCompiler).GetMethod("CompileWithCompilationAsync", instance, [typeof(CompileRequest), typeof(CancellationToken)]);
        Assert.That(compile?.ReturnType, Is.EqualTo(typeof(Task<ValueTuple<CompileResult, CSharpCompilation>>)));

        var normalize = typeof(RazorCompiler).GetMethod("NormalizePath", statics, [typeof(string)]);
        Assert.That(normalize?.ReturnType, Is.EqualTo(typeof(string)));

        var format = typeof(CompilerDefaults).GetField("DefaultCSharpFileContentFormat", statics);
        Assert.That(format?.FieldType, Is.EqualTo(typeof(string)));
        Assert.That(format!.IsLiteral, Is.False, "a constant is no field at run time");
    }

    [Test] public void The_release_packs_and_pushes_every_package()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Playzor.slnx")))
            root = root.Parent!;

        var packable = XDocument.Load(Path.Combine(root.FullName, "Playzor.slnx")).Descendants("Project")
            .Select(p => (string)p.Attribute("Path"))
            .Where(path => !XDocument.Load(Path.Combine(root.FullName, path)).Descendants("IsPackable").Any(e => e.Value.Trim() == "false"))
            .Select(Path.GetFileNameWithoutExtension)
            .ToList();
        var loops = Regex.Matches(File.ReadAllText(Path.Combine(root.FullName, ".github", "workflows", "playzor_publish.yml")), "for project in (.+?); do");

        Assert.That(packable, Is.Not.Empty);
        Assert.That(loops, Has.Count.EqualTo(2), "one packs, one pushes");
        foreach (Match loop in loops)
            Assert.That(loop.Groups[1].Value.Split(' '), Is.EquivalentTo(packable));
    }
}
