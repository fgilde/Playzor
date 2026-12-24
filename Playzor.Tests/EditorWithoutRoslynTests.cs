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
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Playzor.Blazor.Editor;
using Playzor.Blazor.Editor.Services;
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

    /// <summary>Every type <c>AddPlayzor</c> registers, as a service or as what makes it, with NuGet and without.</summary>
    private static IEnumerable<Type> NamedByAddPlayzor() => new[] { true, false }
        .SelectMany(nuGet => new ServiceCollection().AddPlayzor().ConfigurePlayzorCompiler(o => o.NuGetEnabled = nuGet))
        .SelectMany(d => new[] { d.ServiceType, d.ImplementationType, d.ImplementationInstance?.GetType() })
        .Where(type => type != null);

    [Test]
    public void No_field_of_the_diagnostic_is_a_roslyn_type()
    {
        // mono loads the types of all fields of a class, static ones too, and what the class derives from, as soon
        // as the class is named: by typeof, as a generic argument, in a registration. Nobody has to make an object
        // or read the field. So no type that the editor or AddPlayzor names may have a field of a compiler's type.
        // What is nested in such a type loads when it is used, and not before: there such a field may live
        var named = NamedByTheEditor().ToList();
        var registered = NamedByAddPlayzor().ToList();
        Assert.That(named, Is.SupersetOf(new[] { typeof(CompilationDiagnostic), typeof(CompileResult), typeof(CodeFile), typeof(CompileToAssemblyResult), typeof(CoreConstants) }));
        Assert.That(registered, Is.SupersetOf(new[] { typeof(NugetReferenceService), typeof(CompilationService), typeof(NuGetPackageSearcher), typeof(PlayzorLocalizer), typeof(PlayzorCompilerOptions) }));
        Assert.That(typeof(CompilationDiagnostic).GetFields(Hidden).Select(f => f.FieldType), Has.Member(typeof(CompilationDiagnosticLevel)), "the level is what is stored");

        var found = new List<string>();
        foreach (var type in named.Concat(registered).Distinct())
        {
            found.AddRange(Parents(type).Where(OfACompiler).Select(parent => $"{type.Name} is a {parent}"));

            foreach (var holder in Parents(type).Prepend(type).Where(t => !t.IsInterface))
            foreach (var field in holder.GetFields(Hidden | BindingFlags.Public | BindingFlags.DeclaredOnly))
                found.AddRange(Needed(field.FieldType).Where(OfACompiler).Select(t => $"{holder.Name}.{field.Name} needs {t}"));
        }

        Assert.That(found.Distinct(), Is.Empty);

        static bool OfACompiler(Type type) => IsCompiler(type.Assembly.GetName().Name);
        static IEnumerable<Type> Parents(Type type) => type.GetInterfaces().Concat(type.BaseType is { } parent ? Parents(parent).Prepend(parent) : []);

        // the type of a field comes with what it is made of and what it derives from, a struct of Playzor also with its own fields
        static IEnumerable<Type> Needed(Type type)
        {
            if (type.HasElementType)
                return Needed(type.GetElementType());

            var own = type.IsValueType && type.Assembly.GetName().Name.StartsWith("Playzor")
                ? type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).SelectMany(f => Needed(f.FieldType))
                : [];
            return type.GetGenericArguments().SelectMany(Needed).Concat(Parents(type)).Concat(own).Prepend(type);
        }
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

    private static JsonSerializerOptions Options(string name) => name switch
    {
        "default" => JsonSerializerOptions.Default,
        "web" => JsonSerializerOptions.Web,
        "names" => new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } },
        "camelNames" => new JsonSerializerOptions(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } },
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    private static readonly string[] AllOptions = ["default", "web", "names", "camelNames"];

    // the texts are those the type wrote before it had a level and a converter (1488f3e, taken from a run of it);
    // # is the severity, in the order of the levels
    [TestCase("default", """{"Code":"E1","Severity":#,"Description":"d","Line":4,"File":"a.cs","Kind":1}""", "Level", "0", "1", "2", "3")]
    [TestCase("web", """{"code":"E1","severity":#,"description":"d","line":4,"file":"a.cs","kind":1}""", "level", "0", "1", "2", "3")]
    [TestCase("names", """{"Code":"E1","Severity":#,"Description":"d","Line":4,"File":"a.cs","Kind":"Razor"}""", "Level", "\"Hidden\"", "\"Info\"", "\"Warning\"", "\"Error\"")]
    [TestCase("camelNames", """{"code":"E1","severity":#,"description":"d","line":4,"file":"a.cs","kind":"razor"}""", "level", "\"hidden\"", "\"info\"", "\"warning\"", "\"error\"")]
    public void A_diagnostic_is_written_as_before_and_with_its_level(string options, string before, string levelName, params string[] severities)
    {
        foreach (var level in Enum.GetValues<CompilationDiagnosticLevel>())
        {
            var diagnostic = new CompilationDiagnostic { Code = "E1", Level = level, Description = "d", Line = 4, File = "a.cs", Kind = CompilationDiagnosticKind.Razor };
            var old = before.Replace("#", severities[(int)level]);
            var added = $",\"{levelName}\":{severities[(int)level]}";

            var json = JsonSerializer.Serialize(diagnostic, Options(options));

            Assert.That(json, Does.Contain(added), "the level, as these options write an enum");
            Assert.That(json.Replace(added, ""), Is.EqualTo(old), "and all the rest as it was");

            // the two ends may be of different versions and have different options
            foreach (var reader in AllOptions)
            {
                Assert.That(JsonSerializer.Deserialize<CompilationDiagnostic>(json, Options(reader)), Is.EqualTo(diagnostic), $"{level} of now, read with {reader}");
                Assert.That(JsonSerializer.Deserialize<CompilationDiagnostic>(old, Options(reader)), Is.EqualTo(diagnostic), $"{level} of before, read with {reader}");
            }
        }
    }

    [TestCase("default", """{"Assembly":"AQ==","Diagnostics":[{"Code":"W1","Severity":2,"Description":null,"Line":null,"File":null,"Kind":0}],"Succeeded":true}""", ""","Level":2""")]
    [TestCase("web", """{"assembly":"AQ==","diagnostics":[{"code":"W1","severity":2,"description":null,"line":null,"file":null,"kind":0}],"succeeded":true}""", ""","level":2""")]
    [TestCase("names", """{"Assembly":"AQ==","Diagnostics":[{"Code":"W1","Severity":"Warning","Description":null,"Line":null,"File":null,"Kind":"CSharp"}],"Succeeded":true}""", ",\"Level\":\"Warning\"")]
    [TestCase("camelNames", """{"assembly":"AQ==","diagnostics":[{"code":"W1","severity":"warning","description":null,"line":null,"file":null,"kind":"cSharp"}],"succeeded":true}""", ",\"level\":\"warning\"")]
    public void A_result_is_written_as_before_and_with_the_level(string options, string before, string added)
    {
        var result = new CompileResult([1], [new() { Code = "W1", Level = CompilationDiagnosticLevel.Warning }]);

        var json = JsonSerializer.Serialize(result, Options(options));

        Assert.That(json, Does.Contain(added));
        Assert.That(json.Replace(added, ""), Is.EqualTo(before));
        foreach (var text in new[] { json, before })
        {
            var read = JsonSerializer.Deserialize<CompileResult>(text, Options(options));
            Assert.That(read.Assembly, Is.EqualTo(result.Assembly));
            Assert.That(read.Diagnostics, Is.EqualTo(result.Diagnostics));
            Assert.That(read.Succeeded, Is.True);
        }
    }

    [Test]
    public void The_names_of_an_enum_follow_the_options_also_when_read()
    {
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseUpper, Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseUpper) } };
        var diagnostic = new CompilationDiagnostic { Code = "E1", Level = CompilationDiagnosticLevel.Error, Kind = CompilationDiagnosticKind.CSharp };

        var json = JsonSerializer.Serialize(diagnostic, options);

        Assert.That(json, Is.EqualTo("""{"CODE":"E1","SEVERITY":"ERROR","LEVEL":"ERROR","DESCRIPTION":null,"LINE":null,"FILE":null,"KIND":"C_SHARP"}"""));
        Assert.That(JsonSerializer.Deserialize<CompilationDiagnostic>(json, options), Is.EqualTo(diagnostic));

        // a number is read also where the options want names only: the other end may write numbers
        var namesOnly = new JsonSerializerOptions { Converters = { new JsonStringEnumConverter(null, allowIntegerValues: false) } };
        Assert.That(() => JsonSerializer.Deserialize<CompilationDiagnosticLevel>("3", namesOnly), Throws.InstanceOf<JsonException>(), "these options alone refuse it");
        Assert.That(JsonSerializer.Deserialize<CompilationDiagnostic>("""{"Code":"E1","Severity":3,"Kind":0}""", namesOnly), Is.EqualTo(diagnostic));
        Assert.That(JsonSerializer.Deserialize<List<CompilationDiagnostic>>("[null]"), Is.EqualTo(new CompilationDiagnostic[] { null }));
    }

    private static CompileResult WarningAndError => new([1, 2],
    [
        new() { Code = "W1", Level = CompilationDiagnosticLevel.Warning, Description = "w", Line = 4, File = "a.razor", Kind = CompilationDiagnosticKind.Razor },
        new() { Code = "E1", Level = CompilationDiagnosticLevel.Error },
    ]);

    private const string WithNumbers = """{"Assembly":"AQI=","Diagnostics":[{"Code":"W1","Severity":2,"Level":2,"Description":"w","Line":4,"File":"a.razor","Kind":1},{"Code":"E1","Severity":3,"Level":3,"Description":null,"Line":null,"File":null,"Kind":0}],"Succeeded":false}""";

    private static void AssertSame(CompileResult read, CompileResult expected)
    {
        Assert.That(read.Assembly, Is.EqualTo(expected.Assembly));
        Assert.That(read.Diagnostics, Is.EqualTo(expected.Diagnostics));
        Assert.That(read.Succeeded, Is.EqualTo(expected.Succeeded));
    }

    [Test]
    public void A_generated_context_that_knows_the_result_only_writes_numbers()
    {
        // the generator does not look into a type with a converter, so such a context knows neither enum
        Assert.That(ResultOnlyContext.Default.Options.TryGetTypeInfo(typeof(CompilationDiagnosticLevel), out _), Is.False);

        var json = JsonSerializer.Serialize(WarningAndError, ResultOnlyContext.Default.CompileResult);

        Assert.That(json, Is.EqualTo(WithNumbers));
        AssertSame(JsonSerializer.Deserialize(json, ResultOnlyContext.Default.CompileResult), WarningAndError);

        // names, as another end may write them, are read all the same; what is no name of the enum is refused
        AssertSame(JsonSerializer.Deserialize(json.Replace(":2,", ":\"warning\",").Replace("\"Kind\":1", "\"Kind\":\"Razor\""), ResultOnlyContext.Default.CompileResult), WarningAndError);
        Assert.That(() => JsonSerializer.Deserialize(json.Replace("\"Level\":2", "\"Level\":\"fatal\""), ResultOnlyContext.Default.CompileResult), Throws.InstanceOf<JsonException>());
        Assert.That(() => JsonSerializer.Deserialize(json.Replace("\"Level\":2", "\"Level\":null"), ResultOnlyContext.Default.CompileResult), Throws.InstanceOf<JsonException>());
    }

    [Test]
    public void A_generated_context_for_the_diagnostic_alone_writes_numbers()
    {
        var diagnostic = WarningAndError.Diagnostics[0];

        var json = JsonSerializer.Serialize(diagnostic, DiagnosticOnlyContext.Default.CompilationDiagnostic);

        Assert.That(json, Is.EqualTo("""{"Code":"W1","Severity":2,"Level":2,"Description":"w","Line":4,"File":"a.razor","Kind":1}"""));
        Assert.That(JsonSerializer.Deserialize(json, DiagnosticOnlyContext.Default.CompilationDiagnostic), Is.EqualTo(diagnostic));
    }

    [Test]
    public void A_generated_context_that_knows_the_enums_writes_them_its_way()
    {
        var json = JsonSerializer.Serialize(WarningAndError, WithEnumsContext.Default.CompileResult);
        Assert.That(json, Is.EqualTo(WithNumbers), "numbers, when the context does not ask for names");
        AssertSame(JsonSerializer.Deserialize(json, WithEnumsContext.Default.CompileResult), WarningAndError);

        var names = JsonSerializer.Serialize(WarningAndError, WithEnumNamesContext.Default.CompileResult);
        Assert.That(names, Is.EqualTo("""{"assembly":"AQI=","diagnostics":[{"code":"W1","severity":"Warning","level":"Warning","description":"w","line":4,"file":"a.razor","kind":"Razor"},{"code":"E1","severity":"Error","level":"Error","description":null,"line":null,"file":null,"kind":"CSharp"}],"succeeded":false}"""));
        AssertSame(JsonSerializer.Deserialize(names, WithEnumNamesContext.Default.CompileResult), WarningAndError);
        AssertSame(JsonSerializer.Deserialize(json, WithEnumNamesContext.Default.CompileResult), WarningAndError);
    }

    [Test]
    public void The_converter_called_by_hand_with_options_no_serializer_has_seen()
    {
        // a serializer makes its options read-only and gives them a resolver before it calls a converter. Somebody who
        // calls the converter with new options has neither: such options know no type, so the enums are numbers,
        // also where the options ask for names. With a resolver, or once a serializer used them, they are names
        const string numbers = """{"Code":"W1","Severity":2,"Level":2,"Description":"w","Line":4,"File":"a.razor","Kind":1}""";
        const string names = """{"Code":"W1","Severity":"Warning","Level":"Warning","Description":"w","Line":4,"File":"a.razor","Kind":"Razor"}""";
        var used = new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } };
        JsonSerializer.Serialize(1, used);
        var diagnostic = WarningAndError.Diagnostics[0];

        foreach (var (options, expected) in new[]
                 {
                     (new JsonSerializerOptions(), numbers),
                     (new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } }, numbers),
                     (new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() }, TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver() }, names),
                     (used, names),
                 })
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
                new CompilationDiagnosticJsonConverter().Write(writer, diagnostic, options);

            Assert.That(System.Text.Encoding.UTF8.GetString(stream.ToArray()), Is.EqualTo(expected));
            foreach (var text in new[] { numbers, names })
            {
                var reader = new Utf8JsonReader(System.Text.Encoding.UTF8.GetBytes(text));
                reader.Read();
                Assert.That(new CompilationDiagnosticJsonConverter().Read(ref reader, typeof(CompilationDiagnostic), options), Is.EqualTo(diagnostic));
            }
        }
    }
}

/// <summary>Contexts as an app without reflection has them. The generator takes a type with a converter as it is and does not look at its properties.</summary>
[JsonSerializable(typeof(CompileResult))]
internal sealed partial class ResultOnlyContext : JsonSerializerContext;

[JsonSerializable(typeof(CompilationDiagnostic))]
internal sealed partial class DiagnosticOnlyContext : JsonSerializerContext;

[JsonSerializable(typeof(CompileResult))]
[JsonSerializable(typeof(CompilationDiagnosticLevel))]
[JsonSerializable(typeof(CompilationDiagnosticKind))]
internal sealed partial class WithEnumsContext : JsonSerializerContext;

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UseStringEnumConverter = true)]
[JsonSerializable(typeof(CompileResult))]
[JsonSerializable(typeof(CompilationDiagnosticLevel))]
[JsonSerializable(typeof(CompilationDiagnosticKind))]
internal sealed partial class WithEnumNamesContext : JsonSerializerContext;
