using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Components;
using NUnit.Framework;
using Playzor.Blazor.Editor.Components;
using Playzor.Compiler;
using Playzor.Core;

namespace Playzor.Tests;

[TestFixture]
public class PlayzorEditorSurfaceTests
{
    private static PropertyInfo Parameter(string name) => typeof(PlayzorEditor).GetProperty(name)
        is { } p && p.GetCustomAttribute<ParameterAttribute>() != null ? p : null;
    internal static IEnumerable<Type> Injected => typeof(PlayzorEditor).GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
        .Where(p => p.GetCustomAttribute<InjectAttribute>() != null).Select(p => p.PropertyType);

    [Test]
    public void CompileHandler_is_a_parameter() =>
        Assert.That(Parameter("CompileHandler")?.PropertyType, Is.EqualTo(typeof(Func<IReadOnlyList<CodeFile>, CancellationToken, Task<CompileResult>>)));

    [Test]
    public void File_events_are_parameters()
    {
        Assert.That(Parameter("OnFileSaved")?.PropertyType, Is.EqualTo(typeof(EventCallback<CodeFile>)));
        Assert.That(Parameter("OnFileDeleted")?.PropertyType, Is.EqualTo(typeof(EventCallback<string>)));
    }

    [Test]
    public void The_compiler_is_not_injected() => Assert.That(Injected, Has.None.EqualTo(typeof(CompilationService)));

    [Test]
    public void The_package_search_is_not_injected() => Assert.That(Injected, Has.None.EqualTo(typeof(NuGetPackageSearcher)));
}
