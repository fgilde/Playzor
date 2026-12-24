using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using NUnit.Framework;
using Playzor.Blazor.Editor.Components;
using Playzor.Core;

namespace Playzor.Tests;

[TestFixture]
public class CodeEditorTests
{
    [Test]
    public void An_editor_that_could_not_start_is_disposed_without_a_second_error() =>
        // without a synchronous script runtime the start throws; the renderer disposes the component all the same
        Assert.That(() => new CodeEditor().Dispose(), Throws.Nothing);

    [TestCase(CodeFileType.Text, "@code\n{", "@code\n{", "plaintext")]
    [TestCase(CodeFileType.Text, null, "", "plaintext")]
    [TestCase(CodeFileType.CSharp, "class A;", "class A;", "csharp")]
    [TestCase(CodeFileType.Razor, "@code\n{", "@code {", "razor")]
    [TestCase(CodeFileType.Razor, null, CoreConstants.MainComponentDefaultFileContent, "razor")]
    public async Task Without_a_language_the_type_decides(CodeFileType type, string code, string shown, string language)
    {
        var js = new ScriptRecorder();
        await using var services = new ServiceCollection().AddSingleton<IJSInProcessRuntime>(js).BuildServiceProvider();
        await using var renderer = new BareRenderer(services);

        await renderer.AddAsync<CodeEditor>(new Dictionary<string, object> { [nameof(CodeEditor.Code)] = code, [nameof(CodeEditor.CodeFileType)] = type });

        var create = js.Calls.Single(c => c.Name == Blazor.Editor.Core.PlayzorJs.Editor.Create);
        Assert.That(create.Args.Skip(1).Take(2), Is.EqualTo(new[] { shown, language }));
    }
}
