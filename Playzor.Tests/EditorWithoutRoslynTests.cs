using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using MudBlazor;
using NUnit.Framework;
using Playzor.Blazor.Editor.Components;
using Playzor.Blazor.Editor.Core;
using Playzor.Compiler;
using Playzor.Core;

namespace Playzor.Tests;

/// <summary>
/// A host that compiles on its server does not serve the compilers to the browser. The editor must not ask for
/// them then, and a diagnostic says how bad it is without a type of roslyn.
/// </summary>
[TestFixture]
public class EditorWithoutRoslynTests
{
    private const string Main = CoreConstants.MainComponentFilePath;
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic;

    private static CodeFile F(string path, string content) => new() { Path = path, Content = content };

    private static bool IsCompiler(string assembly) =>
        assembly.StartsWith("Microsoft.CodeAnalysis") || assembly.StartsWith("Microsoft.AspNetCore.Razor") || assembly.StartsWith("Microsoft.AspNetCore.Mvc.Razor");

    /// <summary>Playzor and these tests a second time, where no compiler can be loaded; everything else is that of the test run.</summary>
    private sealed class WithoutCompilers : AssemblyLoadContext
    {
        private readonly string _folder = Path.GetDirectoryName(typeof(EditorWithoutRoslynTests).Assembly.Location);

        public WithoutCompilers() : base("without compilers")
        {
            Tests = LoadFromAssemblyPath(typeof(EditorWithoutRoslynTests).Assembly.Location).GetType(typeof(EditorWithoutRoslynTests).FullName!, throwOnError: true);
        }

        /// <summary>This fixture, as the context has it.</summary>
        public Type Tests { get; }

        /// <summary>The assemblies the code in the context needed, a failed load included.</summary>
        public ConcurrentQueue<string> Asked { get; } = [];

        public object Run(string method, params object[] args) => Tests.GetMethod(method, Hidden)!.Invoke(null, args);

        protected override Assembly Load(AssemblyName name)
        {
            Asked.Enqueue(name.Name);
            if (IsCompiler(name.Name))
                throw new FileNotFoundException($"{name.Name} is not served.", name.Name + ".dll");

            return name.Name!.StartsWith("Playzor.") ? LoadFromAssemblyPath(Path.Combine(_folder, name.Name + ".dll")) : null;
        }
    }

    [Test]
    public async Task With_a_host_that_compiles_no_roslyn_is_loaded([Values(Breakpoint.Xs, Breakpoint.Lg)] Breakpoint screen)
    {
        var context = new WithoutCompilers();

        Exception failed = null;
        try
        {
            await (Task)context.Run(nameof(UseTheEditorAsync), screen);
        }
        catch (Exception e)
        {
            failed = e; // the reason first, when it is a compiler that was asked for
        }

        Assert.That(context.Asked.Where(IsCompiler), Is.Empty, failed?.ToString());
        Assert.That(failed, Is.Null);
        Assert.That(context.Asked, Does.Contain("Playzor.Blazor.Editor").And.Contain("Playzor.Compiler").And.Contain("Playzor.Core"), "the editor of the context ran");
    }

    [Test]
    public void The_severity_of_roslyn_needs_roslyn()
    {
        var context = new WithoutCompilers();

        Assert.That(() => context.Run(nameof(ReadTheSeverity)), Throws.InstanceOf<FileNotFoundException>().Or.InnerException.InstanceOf<FileNotFoundException>());
        Assert.That(context.Asked.Where(IsCompiler).Distinct(), Is.EqualTo(new[] { "Microsoft.CodeAnalysis" }), "the context notices what asks for a compiler");
    }

    private static bool ReadTheSeverity() => new CompilationDiagnostic().Severity == DiagnosticSeverity.Error;

    /// <summary>What a user does in the editor of a host that compiles: on both screens, with every file kind, to the end.</summary>
    private static async Task UseTheEditorAsync(Breakpoint screen)
    {
        // as the answer of the host's server comes over the wire
        const string answer = """
            {"assembly":null,"diagnostics":[
              {"code":"W1","severity":2,"level":2,"description":"w","line":2,"file":"__Main.razor","kind":1},
              {"code":"E2","severity":3,"level":3,"description":"e","line":3,"file":"__Main.razor","kind":1},
              {"code":"E1","severity":3,"level":3,"description":"e","line":1,"file":"a.css","kind":0}]}
            """;
        var js = new ScriptRecorder();
        var host = await EditorHost.CreateAsync((_, _) => Task.FromResult(JsonSerializer.Deserialize<CompileResult>(answer, JsonSerializerOptions.Web)),
            parameters: new()
            {
                [nameof(PlayzorEditor.Files)] = new[] { F(Main, "<h1>x</h1>"), F("a.css", "a"), F("b.html", "<p/>"), F("Calc.cs", "class Calc;") },
                [nameof(PlayzorEditor.RememberLayout)] = true,
            }, js: js, page: screen, monacoIsLoaded: true, registered: false);
        await using (host)
        {
            if (screen == Breakpoint.Lg)
                await host.WithDockAsync(); // the errors open the error list
            host.Monaco[host.Monaco.Keys.Single()] = "typed";
            await host.RunAsync();

            Assert.That(host.Editor.Diagnostics.Select(d => (d.Code, d.Level, d.Kind)), Is.EqualTo(new[]
            {
                ("E1", CompilationDiagnosticLevel.Error, CompilationDiagnosticKind.CSharp), ("E2", CompilationDiagnosticLevel.Error, CompilationDiagnosticKind.Razor),
                ("W1", CompilationDiagnosticLevel.Warning, CompilationDiagnosticKind.Razor),
            }));
            Assert.That(host.Snackbar.ShownSnackbars, Is.Empty, "nothing failed on the way");
            var markers = JsonSerializer.SerializeToElement(js.Calls.Last(c => c.Name == PlayzorJs.Editor.SetMarkers).Args[1]);
            Assert.That(markers.EnumerateArray().Select(m => m.GetProperty("severity").GetString()), Is.EqualTo(new[] { "error", "warning" }));
            Assert.That((int)typeof(PlayzorEditor).GetProperty("ErrorsCount", Hidden)!.GetValue(host.Editor)!, Is.EqualTo(2));
            Assert.That((int)typeof(PlayzorEditor).GetProperty("WarningsCount", Hidden)!.GetValue(host.Editor)!, Is.EqualTo(1));

            if (screen == Breakpoint.Lg) // a small screen has no error list
            {
                await host.InvokeAsync("ShowErrorsPanelAsync");
                var list = (await host.FindAsync<ErrorList>()).Single();
                await host.InvokeAsync(() => (Task)typeof(ErrorList).GetMethod("CopyAsync", Hidden)!.Invoke(list, null)!);
                Assert.That(js.Calls.Last(c => c.Name == "navigator.clipboard.writeText").Args[0],
                    Is.EqualTo(string.Join(Environment.NewLine, "Error E1: e (a.css:1)", "Error E2: e (__Main.razor:3)", "Warning W1: w (__Main.razor:2)")));

                // a click on the error opens its file at its line
                await host.InvokeAsync(() => (Task)typeof(ErrorList).GetMethod("Goto", Hidden)!.Invoke(list, [host.Editor.Diagnostics.First()])!);
                Assert.That(js.Calls.Last(c => c.Name == PlayzorJs.Editor.SetSelection).Args[1], Is.EqualTo(1));
            }

            Assert.That(await CallAsync(host, () => host.Editor.ApplyFileAsync(F("b.html", "<p>applied</p>"))), Is.True);
            Assert.That(await CallAsync(host, () => host.Editor.RemoveFileAsync("Calc.cs")), Is.True);
            await host.InvokeAsync(() => host.Editor.SetFilesAsync([F(Main, "<h1>y</h1>"), F("c.svg", "<svg/>")]));
            await host.RunAsync();

            Assert.That(host.Editor.GetFiles().Select(f => f.Path), Is.EquivalentTo(new[] { Main, "c.svg" }));
            Assert.That(host.Snackbar.ShownSnackbars, Is.Empty);
        }
    }

    private static async Task<bool> CallAsync(EditorHost host, Func<Task<bool>> call)
    {
        var answer = false;
        await host.InvokeAsync(async () => answer = await call());
        return answer;
    }

    [Test]
    public void The_editor_references_no_compiler() =>
        // so none of its types can have a field, a base type, a local or an attribute of one
        Assert.That(typeof(PlayzorEditor).Assembly.GetReferencedAssemblies().Select(a => a.Name).Where(IsCompiler), Is.Empty);

    /// <summary>Every type of Playzor.Core and Playzor.Compiler that the assembly of the editor names anywhere.</summary>
    private static IEnumerable<Type> NamedByTheEditor()
    {
        using var file = new PEReader(File.OpenRead(typeof(PlayzorEditor).Assembly.Location));
        var metadata = file.GetMetadataReader();
        foreach (var reference in metadata.TypeReferences.Select(metadata.GetTypeReference).Where(r => r.ResolutionScope.Kind == HandleKind.AssemblyReference))
        {
            var assembly = metadata.GetString(metadata.GetAssemblyReference((AssemblyReferenceHandle)reference.ResolutionScope).Name);
            if (assembly is "Playzor.Core" or "Playzor.Compiler")
                yield return Assembly.Load(assembly).GetType($"{metadata.GetString(reference.Namespace)}.{metadata.GetString(reference.Name)}".TrimStart('.'), throwOnError: true);
        }
    }

    /// <summary>Made by the compiler of the browser only, which has roslyn: the editor names them, and nothing but that compiler looks into them.</summary>
    private static readonly Type[] OfTheBrowserCompiler = [typeof(CompilationService), typeof(NugetReferenceService)];

    [Test]
    public void No_field_of_the_diagnostic_is_a_roslyn_type()
    {
        // a runtime may load the assembly of a field's type, and of what a type derives from, together with the type
        // itself, also when nothing reads the field: so none of what the editor uses when the host compiles has one
        var named = NamedByTheEditor().ToList();
        Assert.That(named, Is.SupersetOf(new[] { typeof(CompilationDiagnostic), typeof(CompileResult), typeof(CodeFile), typeof(CompileToAssemblyResult), typeof(CoreConstants) }));
        Assert.That(typeof(CompilationDiagnostic).GetFields(Hidden).Select(f => f.FieldType), Has.Member(typeof(CompilationDiagnosticLevel)), "the level is what is stored");

        var found = new List<string>();
        foreach (var type in named)
        {
            found.AddRange(Parents(type).Where(OfACompiler).Select(parent => $"{type.Name} is a {parent}"));
            if (OfTheBrowserCompiler.Contains(type)) continue;

            foreach (var holder in WithNested(type))
            foreach (var field in holder.GetFields(Hidden | BindingFlags.Public | BindingFlags.DeclaredOnly))
            {
                // the type of a field comes with what it is made of and what it derives from
                var mentioned = Mentioned(field.FieldType).ToList();
                found.AddRange(mentioned.Concat(mentioned.SelectMany(Parents)).Where(OfACompiler).Select(t => $"{holder.Name}.{field.Name} needs {t}"));
            }
        }

        Assert.That(found, Is.Empty);

        static bool OfACompiler(Type type) => IsCompiler(type.Assembly.GetName().Name);
        static IEnumerable<Type> Parents(Type type) => type.GetInterfaces().Concat(type.BaseType is { } parent ? Parents(parent).Prepend(parent) : []);
        static IEnumerable<Type> WithNested(Type type) => type.GetNestedTypes(Hidden | BindingFlags.Public).SelectMany(WithNested).Prepend(type);
        static IEnumerable<Type> Mentioned(Type type) =>
            type.HasElementType ? Mentioned(type.GetElementType()) : type.GetGenericArguments().SelectMany(Mentioned).Prepend(type);
    }

    [TestCase(DiagnosticSeverity.Hidden)]
    [TestCase(DiagnosticSeverity.Info)]
    [TestCase(DiagnosticSeverity.Warning)]
    [TestCase(DiagnosticSeverity.Error)]
    public void Severity_and_level_say_the_same(DiagnosticSeverity severity)
    {
        var level = Enum.Parse<CompilationDiagnosticLevel>(severity.ToString());
        var bySeverity = new CompilationDiagnostic { Code = "X", Severity = severity };
        var byLevel = new CompilationDiagnostic { Code = "X", Level = level };

        Assert.That((int)level, Is.EqualTo((int)severity), "the same name is the same number");
        Assert.That(bySeverity.Level, Is.EqualTo(level));
        Assert.That(byLevel.Severity, Is.EqualTo(severity));
        Assert.That(byLevel, Is.EqualTo(bySeverity));
        Assert.That(byLevel.GetHashCode(), Is.EqualTo(bySeverity.GetHashCode()));

        var another = new CompilationDiagnostic { Code = "X", Level = (CompilationDiagnosticLevel)(((int)level + 1) % 4) };
        Assert.That(another, Is.Not.EqualTo(byLevel));
        Assert.That(another.GetHashCode(), Is.Not.EqualTo(byLevel.GetHashCode()));
    }

    [Test]
    public void Every_severity_has_its_level() =>
        Assert.That(Enum.GetNames<CompilationDiagnosticLevel>(), Is.EqualTo(Enum.GetNames<DiagnosticSeverity>()));

    [TestCase(CompilationDiagnosticLevel.Error, false)]
    [TestCase(CompilationDiagnosticLevel.Warning, true)]
    [TestCase(CompilationDiagnosticLevel.Info, true)]
    [TestCase(CompilationDiagnosticLevel.Hidden, true)]
    public void Only_an_error_makes_a_result_fail(CompilationDiagnosticLevel level, bool succeeded) =>
        Assert.That(new CompileResult(null, [new() { Level = level }]).Succeeded, Is.EqualTo(succeeded));

    /// <summary>The diagnostic as it was before it had a level: what an older server writes and an older client reads.</summary>
    private sealed class OldDiagnostic
    {
        public string Code { get; set; }
        public DiagnosticSeverity Severity { get; set; }
        public string Description { get; set; }
        public int? Line { get; set; }
        public string File { get; set; }
        public CompilationDiagnosticKind Kind { get; set; }
    }

    private sealed record OldResult(byte[] Assembly, IReadOnlyList<OldDiagnostic> Diagnostics);

    private static JsonSerializerOptions Wire(bool web) => web ? JsonSerializerOptions.Web : JsonSerializerOptions.Default;

    [Test]
    public void A_diagnostic_is_written_with_its_severity_and_its_level([Values] bool web)
    {
        var json = JsonSerializer.Serialize(new CompilationDiagnostic { Code = "E1", Level = CompilationDiagnosticLevel.Error, Description = "d", Line = 4, File = "a.cs", Kind = CompilationDiagnosticKind.Razor }, Wire(web));

        var written = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json).ToDictionary(p => p.Key, p => p.Value.ToString());
        var expected = new Dictionary<string, string> { ["Code"] = "E1", ["Severity"] = "3", ["Level"] = "3", ["Description"] = "d", ["Line"] = "4", ["File"] = "a.cs", ["Kind"] = "1" };
        Assert.That(written, Is.EquivalentTo(web ? expected.ToDictionary(p => p.Key.ToLowerInvariant(), p => p.Value) : expected));
    }

    [Test]
    public void An_older_client_reads_what_is_written_now([Values] bool web, [Values] DiagnosticSeverity severity)
    {
        var json = JsonSerializer.Serialize(new CompileResult([1], [new() { Code = "X1", Level = Enum.Parse<CompilationDiagnosticLevel>(severity.ToString()), Description = "d", Line = 4, File = "a.cs", Kind = CompilationDiagnosticKind.Razor }]), Wire(web));

        var read = JsonSerializer.Deserialize<OldResult>(json, Wire(web));

        var diagnostic = read.Diagnostics.Single();
        Assert.That((diagnostic.Code, diagnostic.Severity, diagnostic.Description, diagnostic.Line, diagnostic.File, diagnostic.Kind),
            Is.EqualTo(("X1", severity, "d", (int?)4, "a.cs", CompilationDiagnosticKind.Razor)));
        Assert.That(read.Assembly, Is.EqualTo(new byte[] { 1 }));
    }

    [Test]
    public void What_an_older_server_wrote_is_read([Values] bool web, [Values] DiagnosticSeverity severity)
    {
        var json = JsonSerializer.Serialize(new OldResult(null, [new() { Code = "X1", Severity = severity, Description = "d", Line = 4, File = "a.cs", Kind = CompilationDiagnosticKind.Razor }, new()]), Wire(web));
        Assert.That(json, Does.Not.Contain("evel"));

        var read = JsonSerializer.Deserialize<CompileResult>(json, Wire(web));

        Assert.That(read.Diagnostics, Is.EqualTo(new[]
        {
            new CompilationDiagnostic { Code = "X1", Severity = severity, Description = "d", Line = 4, File = "a.cs", Kind = CompilationDiagnosticKind.Razor },
            new CompilationDiagnostic(),
        }));
        Assert.That(read.Diagnostics[0].Level.ToString(), Is.EqualTo(severity.ToString()));
        Assert.That(read.Succeeded, Is.EqualTo(severity != DiagnosticSeverity.Error));
    }

    [Test]
    public void A_result_comes_back_as_it_was_written([Values] bool web)
    {
        var result = new CompileResult(null,
        [
            new() { Code = "E1", Level = CompilationDiagnosticLevel.Error, Description = "d", Line = 4, File = "a.cs", Kind = CompilationDiagnosticKind.Razor },
            new() { Code = "W1", Level = CompilationDiagnosticLevel.Warning },
            new(),
        ]);

        var read = JsonSerializer.Deserialize<CompileResult>(JsonSerializer.Serialize(result, Wire(web)), Wire(web));

        Assert.That(read.Diagnostics, Is.EqualTo(result.Diagnostics));
        Assert.That(read.Assembly, Is.Null);
    }

    [TestCase("""{"severity":"Error","kind":"razor"}""", CompilationDiagnosticLevel.Error, CompilationDiagnosticKind.Razor, Description = "names, as a server with string enums writes them")]
    [TestCase("""{"LEVEL":2,"column":{"from":[1,{"a":null}]},"Kind":1}""", CompilationDiagnosticLevel.Warning, CompilationDiagnosticKind.Razor, Description = "any case, and what is not known is skipped")]
    [TestCase("""{"Severity":1,"Line":null,"Code":null}""", CompilationDiagnosticLevel.Info, CompilationDiagnosticKind.CSharp)]
    [TestCase("{}", CompilationDiagnosticLevel.Hidden, CompilationDiagnosticKind.CSharp)]
    public void A_diagnostic_is_read_however_it_was_written(string json, CompilationDiagnosticLevel level, CompilationDiagnosticKind kind) =>
        Assert.That(JsonSerializer.Deserialize<CompilationDiagnostic>(json), Is.EqualTo(new CompilationDiagnostic { Level = level, Kind = kind }));

    [TestCase("""{"level":"fatal"}""")]
    [TestCase("""{"kind":"basic"}""")]
    [TestCase("[]")]
    public void What_is_no_diagnostic_is_refused(string json) =>
        Assert.That(() => JsonSerializer.Deserialize<CompilationDiagnostic>(json), Throws.InstanceOf<JsonException>());

    [Test]
    public void The_names_follow_the_options_and_the_numbers_stay()
    {
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseUpper, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
        var diagnostic = new CompilationDiagnostic { Code = "E1", Level = CompilationDiagnosticLevel.Error, Kind = CompilationDiagnosticKind.Razor };

        var json = JsonSerializer.Serialize(diagnostic, options);

        Assert.That(json, Is.EqualTo("""{"CODE":"E1","SEVERITY":3,"LEVEL":3,"DESCRIPTION":null,"LINE":null,"FILE":null,"KIND":1}"""));
        Assert.That(JsonSerializer.Deserialize<CompilationDiagnostic>(json, options), Is.EqualTo(diagnostic));
        Assert.That(JsonSerializer.Deserialize<List<CompilationDiagnostic>>("[null]"), Is.EqualTo(new CompilationDiagnostic[] { null }));
    }
}
