using System.IO;
using System.Threading.Tasks;
using NUnit.Framework;
using Playzor.Compiler;
using Playzor.Tests.Support;

namespace Playzor.Tests;

[TestFixture]
public class DirectoryReferenceSourceTests
{
    private string _dir;

    [SetUp]
    public void SetUp() => _dir = Directory.CreateTempSubdirectory("playzor-refs").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_dir, true);

    private void Copy(string name, string to = null) =>
        File.Copy(TestAssemblies.ByName[name], Path.Combine(to ?? _dir, name + ".dll"));

    [Test]
    public async Task Loads_the_managed_dlls_of_the_folder_once()
    {
        Copy("System.Runtime");
        Copy("System.Linq");
        File.WriteAllBytes(Path.Combine(_dir, "native.dll"), [1, 2, 3]);
        File.WriteAllText(Path.Combine(_dir, "notes.txt"), "x");
        Copy("System.Collections", Directory.CreateDirectory(Path.Combine(_dir, "sub")).FullName);

        var source = new DirectoryReferenceSource(_dir);
        var first = await source.GetReferencesAsync();

        Assert.That(first, Has.Count.EqualTo(2));
        Assert.That(await source.GetReferencesAsync(), Is.SameAs(first));
    }

    [Test]
    public async Task A_missing_folder_throws_and_is_not_remembered()
    {
        var missing = Path.Combine(_dir, "later");
        var source = new DirectoryReferenceSource(missing);

        Assert.That(async () => await source.GetReferencesAsync(), Throws.InstanceOf<DirectoryNotFoundException>());

        Directory.CreateDirectory(missing);
        Copy("System.Runtime", missing);

        Assert.That(await source.GetReferencesAsync(), Has.Count.EqualTo(1));
    }
}
