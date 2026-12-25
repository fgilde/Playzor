using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.PortableExecutable;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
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

    [Test]
    public async Task A_diagnostic_about_an_assembly_does_not_name_the_folder()
    {
        Copy("System.Private.CoreLib");
        Copy("System.Runtime");
        Copy("System.Linq");

        // CS0009: the header says there is metadata, and there is none
        var broken = File.ReadAllBytes(TestAssemblies.ByName["System.Collections"]);
        int metadata;
        using (var pe = new PEReader(new MemoryStream(broken)))
            metadata = pe.PEHeaders.MetadataStartOffset;
        broken.AsSpan(metadata, 16).Clear();
        File.WriteAllBytes(Path.Combine(_dir, "Broken.dll"), broken);

        var r = await new RazorCompiler(new DirectoryReferenceSource(_dir)).CompileAsync(RazorCompilerTests.Request(("A.cs", "public class A { }")));

        Assert.That(r.Diagnostics.Select(d => d.Code), Does.Contain("CS0009"));
        Assert.That(r.Diagnostics.Select(d => d.Description), Has.Some.Contains("Broken.dll").And.None.Contains(_dir));
    }

    [Test]
    public async Task A_loaded_assembly_is_not_locked()
    {
        Copy("System.Runtime");
        await new DirectoryReferenceSource(_dir).GetReferencesAsync();
        Assert.That(() => File.Delete(Path.Combine(_dir, "System.Runtime.dll")), Throws.Nothing);
    }

    /// <summary>Lets the calls in together and keeps what each got.</summary>
    private sealed class Together(IReferenceSource source, int calls) : IReferenceSource
    {
        private readonly Barrier _barrier = new(calls);
        public ConcurrentBag<IReadOnlyList<MetadataReference>> Lists { get; } = [];

        public async ValueTask<IReadOnlyList<MetadataReference>> GetReferencesAsync(CancellationToken ct = default)
        {
            Assert.That(_barrier.SignalAndWait(TimeSpan.FromSeconds(30), ct), Is.True);
            var list = await source.GetReferencesAsync(ct);
            Lists.Add(list);
            return list;
        }
    }

    [Test]
    public async Task Two_first_compiles_at_once_load_the_folder_once()
    {
        Copy("System.Private.CoreLib");
        Copy("System.Runtime");
        var source = new Together(new DirectoryReferenceSource(_dir), 2);
        var compiler = new RazorCompiler(source);

        var results = await Task.WhenAll(new[] { "A", "B" }.Select(name => Task.Run(() =>
            compiler.CompileAsync(RazorCompilerTests.Request((name + ".cs", $"public class {name} {{ }}"))))));

        Assert.That(results.Select(r => r.Succeeded), Is.All.True);
        Assert.That(source.Lists, Has.Count.EqualTo(2));
        Assert.That(source.Lists.Distinct().Count(), Is.EqualTo(1), "one list for both");
    }
}
