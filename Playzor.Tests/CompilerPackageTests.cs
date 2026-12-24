using System.Linq;
using System.Reflection;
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
}
