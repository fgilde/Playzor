using NUnit.Framework;
using Playzor.Core;

namespace Playzor.Tests;

[TestFixture]
public class CodeFileTests
{
    [TestCase("Home.razor", CodeFileType.Razor)]
    [TestCase("Services/Calc.cs", CodeFileType.CSharp)]
    [TestCase("__Packages.ref", CodeFileType.Hidden)]
    [TestCase("logo.png", CodeFileType.Hidden)]
    [TestCase("notes", CodeFileType.Hidden)]
    [TestCase("app.json", CodeFileType.Text)]
    [TestCase("wwwroot/site.css", CodeFileType.Text)]
    [TestCase("x.js", CodeFileType.Text)]
    [TestCase("README.md", CodeFileType.Text)]
    [TestCase("notes.txt", CodeFileType.Text)]
    [TestCase("docker-compose.yml", CodeFileType.Text)]
    [TestCase("a.YAML", CodeFileType.Text)]
    [TestCase("Dockerfile", CodeFileType.Text)]
    [TestCase("api/Dockerfile", CodeFileType.Text)]
    [TestCase("dockerfile", CodeFileType.Text)]
    [TestCase("api/DOCKERFILE", CodeFileType.Text)]
    public void Type_follows_the_path(string path, CodeFileType expected) =>
        Assert.That(new CodeFile { Path = path }.Type, Is.EqualTo(expected));

    [Test]
    public void A_new_text_file_starts_empty() => Assert.That(CodeFile.Create("app.json").Content, Is.Empty);
}
