using System.IO;
using System.Linq;
using NUnit.Framework;
using Playzor.Blazor.Editor.Services;

namespace Playzor.Tests;

[TestFixture]
public class CodeFilesHelperTests
{
    [TestCase("a.css", "l1\nl2", "\uFEFFl1\r\nl2", true)]
    [TestCase("a.css", null, "", true)]
    [TestCase("a.css", "a", "a ", false)]
    [TestCase("a.css", "a", "A", false)]
    [TestCase("a.razor", "<b/>\n@code\n{\n}", "<b/>\r\n@code {\r\n}", true)]
    [TestCase("a.css", "@code\n{", "@code {", false, Description = "only a razor file is rewritten by its editor")]
    public void The_same_text_is_what_the_editor_does_not_tell_apart(string path, string left, string right, bool same)
    {
        Assert.That(CodeFilesHelper.IsSameText(path, left, right), Is.EqualTo(same));
        Assert.That(CodeFilesHelper.IsSameText(path, right, left), Is.EqualTo(same));
    }

    [TestCase("__Main.razor", "__Main.razor")]
    [TestCase("Components/Header.razor", "Components/Header.razor")]
    [TestCase(@"Components\Header.razor", "Components/Header.razor")]
    [TestCase("Services/My/Deep/Service.cs", "Services/My/Deep/Service.cs")]
    [TestCase("Header", "Header.razor")]
    [TestCase(" Components/Card.razor ", "Components/Card.razor")]
    [TestCase("app.json", "app.json")]
    [TestCase("wwwroot/css/site.css", "wwwroot/css/site.css")]
    [TestCase("docker-compose.yml", "docker-compose.yml")]
    [TestCase("Dockerfile", "Dockerfile")]
    [TestCase("api/Dockerfile", "api/Dockerfile")]
    [TestCase("api/dockerfile", "api/dockerfile")]
    [TestCase("DOCKERFILE", "DOCKERFILE")]
    [TestCase("my-assets/data.json", "my-assets/data.json")]
    [TestCase("Folder/File.txt", "Folder/File.txt")]
    public void NormalizeCodeFilePath_ValidPaths(string input, string expected)
    {
        var result = CodeFilesHelper.NormalizeCodeFilePath(input, out var error);
        Assert.That(error, Is.Null);
        Assert.That(result, Is.EqualTo(expected));
    }

    [TestCase("../evil.razor")]
    [TestCase("/rooted.razor")]
    [TestCase("a//b.razor")]
    [TestCase("bad-folder/File.razor")]
    [TestCase("Folder/lowercase.razor")]
    [TestCase("../x.json")]
    [TestCase("a//b.json")]
    [TestCase("/rooted.json")]
    [TestCase("bad name.json")]
    [TestCase("x.png")]
    [TestCase("my-assets/Card.razor")]
    [TestCase("")]
    [TestCase(null)]
    public void NormalizeCodeFilePath_InvalidPaths(string input)
    {
        var result = CodeFilesHelper.NormalizeCodeFilePath(input, out var error);
        Assert.That(error, Is.Not.Null.And.Not.Empty);
        Assert.That(result, Is.Null);
    }

    [Test]
    public void ValidateCodeFilesForSnippetCreation_AcceptsFolderPaths()
    {
        var files = new[]
        {
            new Playzor.Core.CodeFile { Path = "__Main.razor", Content = "<h1>hello world</h1>" },
            new Playzor.Core.CodeFile { Path = "Components/Card.razor", Content = "<div/>" },
        };
        Assert.That(CodeFilesHelper.ValidateCodeFilesForSnippetCreation(files), Is.Null);
    }

    [TestCase("Home.razor", "razor")]
    [TestCase("Calc.cs", "csharp")]
    [TestCase("app.json", "json")]
    [TestCase("__Packages.ref", "json")]
    [TestCase("site.css", "css")]
    [TestCase("x.js", "javascript")]
    [TestCase("README.md", "markdown")]
    [TestCase("a.yml", "yaml")]
    [TestCase("a.yaml", "yaml")]
    [TestCase("api/Dockerfile", "dockerfile")]
    [TestCase("dockerfile", "dockerfile")]
    [TestCase("DOCKERFILE", "dockerfile")]
    [TestCase("notes.txt", "plaintext")]
    [TestCase("logo.png", "plaintext")]
    public void GetEditorLanguage_FollowsThePath(string path, string expected) =>
        Assert.That(CodeFilesHelper.GetEditorLanguage(path), Is.EqualTo(expected));

    [TestCase("a.html", "html")]
    [TestCase("a.svg", "xml")]
    [TestCase("a.xml", "xml")]
    [TestCase("wwwroot/my-pages/Index.HTML", "html")]
    public void Markup_files_are_text(string path, string language)
    {
        Assert.That(new Playzor.Core.CodeFile { Path = path }.Type, Is.EqualTo(Playzor.Core.CodeFileType.Text));
        Assert.That(CodeFilesHelper.GetEditorLanguage(path), Is.EqualTo(language));
        Assert.That(CodeFilesHelper.IsUploadable(path), Is.True);
        Assert.That(CodeFilesHelper.NormalizeCodeFilePath(path, out var error), Is.EqualTo(path));
        Assert.That(error, Is.Null);
        Assert.That(Playzor.Core.CodeFile.Create(path).Content, Is.Empty);
    }

    [Test]
    public void ValidateCodeFilesForSnippetCreation_AcceptsTextFiles()
    {
        var files = new[]
        {
            new Playzor.Core.CodeFile { Path = "__Main.razor", Content = "<h1>hello world</h1>" },
            new Playzor.Core.CodeFile { Path = "data.json", Content = "{}" },
            new Playzor.Core.CodeFile { Path = "my-assets/site.css", Content = "x" },
            new Playzor.Core.CodeFile { Path = "api/Dockerfile", Content = "FROM x" },
        };
        Assert.That(CodeFilesHelper.ValidateCodeFilesForSnippetCreation(files), Is.Null);
    }

    [TestCase("../x.json")]
    [TestCase("a//b.json")]
    [TestCase("bad name.json")]
    public void ValidateCodeFilesForSnippetCreation_RefusesBadTextFilePaths(string path)
    {
        var files = new[]
        {
            new Playzor.Core.CodeFile { Path = "__Main.razor", Content = "<h1>hello world</h1>" },
            new Playzor.Core.CodeFile { Path = path, Content = "{}" },
        };
        Assert.That(CodeFilesHelper.ValidateCodeFilesForSnippetCreation(files), Is.Not.Null);
    }

    [TestCase("Dockerfile", true)]
    [TestCase("api/Dockerfile", true)]
    [TestCase(@"api\Dockerfile", true)]
    [TestCase("dockerfile", true)]
    [TestCase("api/DOCKERFILE", true)]
    [TestCase("app.json", true)]
    [TestCase("a.YAML", true)]
    [TestCase("Home.razor", true)]
    [TestCase("__Packages.ref", true)]
    [TestCase("notes", false)]
    [TestCase("LICENSE", false)]
    [TestCase("api/", false)]
    [TestCase("logo.png", false)]
    public void IsUploadable_FollowsTheName(string fileName, bool expected) =>
        Assert.That(CodeFilesHelper.IsUploadable(fileName), Is.EqualTo(expected));

    /// <summary>The upload dialog checks the extension before the editor sees a file.</summary>
    [Test]
    public void UploadExtensions_LetADockerfileThroughTheUploadDialog()
    {
        var extensions = CodeFilesHelper.UploadExtensions.ToArray();
        var dialog = new MudBlazor.Extensions.Core.MudExFileRestrictions { Extensions = extensions };
        Assert.That(dialog.IsExtensionAllowed(Path.GetExtension("Dockerfile")), Is.True);
        Assert.That(dialog.IsExtensionAllowed(".json"), Is.True);
        Assert.That(dialog.IsExtensionAllowed(".zip"), Is.True);
        Assert.That(dialog.IsExtensionAllowed(".png"), Is.False);
        // the dialog also maps every extension to a mime type
        Assert.That(() => extensions.Select(Nextended.Core.MimeType.GetMimeType).ToList(), Throws.Nothing);
    }
}
