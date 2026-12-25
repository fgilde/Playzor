using Microsoft.AspNetCore.Razor.Language;
using Microsoft.AspNetCore.Razor.Language.Intermediate;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Razor;
using Playzor.Core;

namespace Playzor.Compiler;

/// <summary>
/// Compiles razor components and classes to an assembly.
/// Thread-safe, keeps no state between calls; meant to live as long as its reference source.
/// </summary>
public sealed class RazorCompiler
{
    private const string UiProviders =
        "<MudDialogProvider FullWidth=\"true\" MaxWidth=\"MaxWidth.ExtraSmall\" />\n" +
        "<MudSnackbarProvider/>\n";

    private const string NestedTooDeeplyCode = "PLZ0001";

    private static readonly CSharpParseOptions ParseOptions = new(LanguageVersion.Preview);

    private static readonly CSharpCompilationOptions CompilationOptions = new(
        OutputKind.DynamicallyLinkedLibrary,
        optimizationLevel: OptimizationLevel.Release,
        deterministic: true,
        concurrentBuild: !OperatingSystem.IsBrowser(),
        // Visual Studio disables these two as well
        specificDiagnosticOptions:
        [
            new("CS1701", ReportDiagnostic.Suppress),
            new("CS1702", ReportDiagnostic.Suppress),
        ]);

    private static readonly RazorConfiguration Configuration =
        RazorConfiguration.Create(RazorLanguageVersion.Latest, configurationName: "Blazor", extensions: []);

    private readonly IReferenceSource _references;

    /// <summary>A compiler that resolves types from <paramref name="references"/>.</summary>
    public RazorCompiler(IReferenceSource references) => _references = references;

    /// <summary>Compiles the files of <paramref name="request"/>. What is wrong with them is in the diagnostics of the result.</summary>
    /// <remarks>
    /// The work is CPU-bound. The compiler starts no thread of its own and keeps the calling one busy, Roslyn also uses the
    /// thread pool: a server calls this from <c>Task.Run</c> with its time limit as <paramref name="ct"/>.
    /// Source that is nested too deeply is the error <c>PLZ0001</c> where razor or Roslyn notice it in time; where they do not,
    /// the stack overflows and ends the process, so a server compiles foreign code in a process of its own.
    /// </remarks>
    /// <exception cref="ArgumentNullException">The request or its files are null.</exception>
    /// <exception cref="ArgumentException">
    /// A file or its path is null, two files have the same path, a path contains a control character, a line break or a double quote,
    /// or a part of the root namespace is a C# keyword.
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled.</exception>
    public async Task<CompileResult> CompileAsync(CompileRequest request, CancellationToken ct = default) =>
        (await CompileWithCompilationAsync(request, ct).ConfigureAwait(false)).Result;

    /// <summary>Also hands out the final compilation; null when an error ended the run before it.</summary>
    // used by Playzor.Core across packages: the signature stays
    internal async Task<(CompileResult Result, CSharpCompilation? Compilation)> CompileWithCompilationAsync(CompileRequest request, CancellationToken ct)
    {
        var files = CheckRequest(request);
        ct.ThrowIfCancellationRequested();
        var references = await _references.GetReferencesAsync(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        var stage = CompilationDiagnosticKind.Razor;
        try
        {
            return Compile(request, files, references, ref stage, ct);
        }
        catch (Exception e) when (IsNestedTooDeeply(e))
        {
            return (new CompileResult(null, [new CompilationDiagnostic
            {
                Kind = stage,
                Code = NestedTooDeeplyCode,
                Severity = DiagnosticSeverity.Error,
                Description = "The source is nested too deeply to be compiled.",
            }]), null);
        }
    }

    /// <summary>Razor or Roslyn stopped because the stack ran short; what Roslyn does in parallel arrives as an aggregate.</summary>
    internal static bool IsNestedTooDeeply(Exception exception) =>
        exception is InsufficientExecutionStackException
        || exception is AggregateException aggregate
            && aggregate.Flatten().InnerExceptions is { Count: > 0 } inner
            && inner.All(e => e is InsufficientExecutionStackException);

    /// <summary>Refuses what no compile can work with; returns the files with their normalised paths.</summary>
    private static List<SourceFile> CheckRequest(CompileRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Files);

        // KeywordNamespacePass must only ever meet keywords that come from folders
        if (request.RootNamespace?.Split('.').FirstOrDefault(IsKeyword) is { } keyword)
            throw new ArgumentException($"The root namespace '{request.RootNamespace}' contains the C# keyword '{keyword}'.", nameof(request));

        for (var i = 0; i < request.Files.Count; i++)
        {
            if (request.Files[i]?.Path is null)
                throw new ArgumentException($"Files[{i}] is null or has no path.", nameof(request));
        }

        var files = request.Files.Select(f => new SourceFile(NormalizePath(f.Path), f)).ToList();
        var paths = new HashSet<string>();
        foreach (var (path, _) in files)
        {
            if (path.Any(IsForbiddenInPath))
                throw new ArgumentException($"The path '{path}' contains a control character, a line break or a double quote.", nameof(request));
            if (!paths.Add(path))
                throw new ArgumentException($"There is more than one file with the path '{path}'.", nameof(request));
        }

        return files;
    }

    /// <summary>
    /// Paths go into <c>#pragma checksum</c> and <c>#line</c> of the generated code as they are.
    /// U+2028 and U+2029 are no control characters, but end a line in C#.
    /// </summary>
    private static bool IsForbiddenInPath(char c) => char.IsControl(c) || c is '"' or '\u2028' or '\u2029';

    private static bool IsKeyword(string name) => SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None;

    /// <summary>The run itself. <paramref name="stage"/> is the compiler at work, also after an exception.</summary>
    private static (CompileResult Result, CSharpCompilation? Compilation) Compile(
        CompileRequest request,
        List<SourceFile> files,
        IReadOnlyList<MetadataReference> references,
        ref CompilationDiagnosticKind stage,
        CancellationToken ct)
    {
        var imports = files.Where(f => f.IsImport).ToList();
        var components = files.Where(f => f.File.Type == CodeFileType.Razor && !f.IsImport).ToList();

        var fileSystem = new VirtualRazorFileSystem(imports.Select(f => CreateItem(f, request)));
        var items = components.Select(f => CreateItem(f, request)).ToList();
        var defaultImports = BuildDefaultImports(request, fileSystem, items, ct);

        var sources = new SourceMap(files, request.AddUiProviders);

        stage = CompilationDiagnosticKind.CSharp;
        var baseCompilation = CSharpCompilation.Create(
            request.AssemblyName,
            files.Where(f => f.File.Type == CodeFileType.CSharp).Select(f => Parse(f.File.Content ?? string.Empty, f.Path, ct)),
            references,
            CompilationOptions);

        // First pass: only the declarations and no references, so the components can find each other. This mirrors what the build does.
        var declarationEngine = CreateEngine(request, fileSystem, defaultImports, []);
        var (declarations, diagnostics) = Generate(baseCompilation, items, declarationEngine.ProcessDeclarationOnly, sources, ref stage, ct);
        if (HasErrors(diagnostics))
            return (new CompileResult(null, diagnostics), null);

        var engine = CreateEngine(request, fileSystem, defaultImports, [.. references, declarations.ToMetadataReference()]);
        (var compilation, diagnostics) = Generate(baseCompilation, items, engine.Process, sources, ref stage, ct);
        if (HasErrors(diagnostics))
            return (new CompileResult(null, diagnostics), compilation);

        using var stream = new MemoryStream();
        var emitted = compilation.Emit(stream, cancellationToken: ct);
        return emitted.Success
            ? (new CompileResult(stream.ToArray(), diagnostics), compilation)
            : (new CompileResult(null, Merge(diagnostics, emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(sources.Map))), compilation);
    }

    /// <summary>Adds the code razor generates for the items; the C# is only checked when razor itself found no error.</summary>
    private static (CSharpCompilation Compilation, IReadOnlyList<CompilationDiagnostic> Diagnostics) Generate(
        CSharpCompilation compilation,
        IReadOnlyList<RazorProjectItem> items,
        Func<RazorProjectItem, RazorCodeDocument> process,
        SourceMap sources,
        ref CompilationDiagnosticKind stage,
        CancellationToken ct)
    {
        var trees = new List<SyntaxTree>(items.Count);
        var razorDiagnostics = new List<CompilationDiagnostic>();
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            stage = CompilationDiagnosticKind.Razor;
            var document = process(item).GetCSharpDocument();
            stage = CompilationDiagnosticKind.CSharp;
            trees.Add(Parse(document.GeneratedCode, item.RelativePhysicalPath, ct));
            razorDiagnostics.AddRange(document.Diagnostics.Select(d => sources.Map(d, item.RelativePhysicalPath)));
        }

        compilation = compilation.AddSyntaxTrees(trees);
        if (HasErrors(razorDiagnostics))
            return (compilation, Merge(razorDiagnostics, []));

        var csharpDiagnostics = compilation.GetDiagnostics(ct)
            .Where(d => d.Severity > DiagnosticSeverity.Info)
            .Select(sources.Map);
        return (compilation, Merge(csharpDiagnostics, razorDiagnostics));
    }

    private static RazorProjectEngine CreateEngine(
        CompileRequest request, RazorProjectFileSystem fileSystem, string defaultImports, IReadOnlyList<MetadataReference> references) =>
        RazorProjectEngine.Create(Configuration, fileSystem, b =>
        {
            b.SetRootNamespace(request.RootNamespace);
            if (defaultImports.Length > 0)   // razor refuses an empty one
                b.AddDefaultImports(defaultImports);

            // Features that use Roslyn are mandatory for components
            CompilerFeatures.Register(b);

            b.Features.Add(new KeywordNamespacePass());
            b.Features.Add(new CompilationTagHelperFeature());
            b.Features.Add(new DefaultMetadataReferenceFeature { References = references });
        });

    /// <summary>
    /// The usings of the request, and the namespaces of the components in folders: razor puts those into a sub namespace,
    /// the using makes them available by their short name. Razor is asked for the namespace, because it is not always
    /// the folder path: a name can be no identifier (my-pages), and @namespace sets any other.
    /// </summary>
    private static string BuildDefaultImports(
        CompileRequest request, RazorProjectFileSystem fileSystem, IEnumerable<RazorProjectItem> items, CancellationToken ct)
    {
        var usings = ToImports(request.Usings);
        var engine = CreateEngine(request, fileSystem, usings, []);
        var namespaces = new List<string>();
        foreach (var item in items.Where(i => i.RelativePhysicalPath.Contains('/')))
        {
            ct.ThrowIfCancellationRequested();
            if (engine.ProcessDeclarationOnly(item).GetDocumentIntermediateNode().FindPrimaryNamespace()?.Content is { Length: > 0 } ns)
                namespaces.Add(ns);
        }

        return usings + ToImports(namespaces.Distinct());

        static string ToImports(IEnumerable<string> names) => string.Concat(names.Select(ns => $"@using {ns}\n"));
    }

    private static RazorProjectItem CreateItem(SourceFile file, CompileRequest request)
    {
        var content = (file.File.Content ?? string.Empty).Replace("\r", string.Empty);
        if (request.AddUiProviders && file.Path == CompilerDefaults.MainComponentFilePath)
            content = UiProviders + content;

        return new VirtualRazorItem(file.Path, content);
    }

    private static SyntaxTree Parse(string code, string path, CancellationToken ct) =>
        CSharpSyntaxTree.ParseText(code, ParseOptions, path, cancellationToken: ct);

    /// <summary>The path the engine knows a file by: relative, forward slashes.</summary>
    // used by Playzor.Core across packages: the signature stays
    internal static string NormalizePath(string path) => path.Replace('\\', '/').TrimStart('/');

    private static bool HasErrors(IEnumerable<CompilationDiagnostic> diagnostics) =>
        diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);

    private static IReadOnlyList<CompilationDiagnostic> Merge(IEnumerable<CompilationDiagnostic> first, IEnumerable<CompilationDiagnostic> second) =>
        first.Concat(second).Distinct().ToList();

    /// <summary>
    /// Razor replaces what is no identifier in a folder name, but not C# keywords: <c>public/Card.razor</c> would
    /// declare the namespace <c>public</c>. It gets the prefix razor uses for a leading digit: <c>_public</c>.
    /// The other sources of a namespace hold no keyword: <see cref="CheckRequest"/> refuses it in the root namespace, razor in @namespace.
    /// </summary>
    private sealed class KeywordNamespacePass : IntermediateNodePassBase, IRazorDirectiveClassifierPass
    {
        protected override void ExecuteCore(RazorCodeDocument codeDocument, DocumentIntermediateNode documentNode)
        {
            if (documentNode.FindPrimaryNamespace() is { Content: { } content } node)
                node.Content = string.Join('.', content.Split('.')
                    .Select(part => IsKeyword(part) ? "_" + part : part));
        }
    }

    /// <summary>Puts a diagnostic on the file and line the caller knows, not on what razor generated from it.</summary>
    private sealed class SourceMap
    {
        private static readonly int UiProviderLines = UiProviders.Count(c => c == '\n');

        private readonly Dictionary<string, SourceFile> _files = [];
        private readonly bool _addUiProviders;

        public SourceMap(IEnumerable<SourceFile> files, bool addUiProviders)
        {
            _addUiProviders = addUiProviders;
            foreach (var file in files)
                _files[file.Path] = file;
        }

        public CompilationDiagnostic Map(Diagnostic diagnostic)
        {
            SourceFile? file = null;
            int? line = null;
            // the tree of a class has its path, the tree of generated code the path of its component
            if (diagnostic.Location.SourceTree is { } tree && Find(tree.FilePath) is { } source)
            {
                if (source.File.Type == CodeFileType.CSharp)
                {
                    (file, line) = (source, diagnostic.Location.GetLineSpan().StartLinePosition.Line + 1);
                }
                else
                {
                    var mapped = diagnostic.Location.GetMappedLineSpan();
                    file = mapped.HasMappedPath ? Find(mapped.Path) : null;
                    if (file is not null)
                        line = UserLine(file, mapped.StartLinePosition.Line);
                    else
                        file = source;
                }
            }

            return new CompilationDiagnostic
            {
                Kind = CompilationDiagnosticKind.CSharp,
                Code = diagnostic.Id,
                Severity = diagnostic.Severity,
                Description = diagnostic.GetMessage(),
                File = file?.File.Path,
                Line = line,
            };
        }

        /// <param name="diagnostic">What razor reported.</param>
        /// <param name="component">The component razor was processing.</param>
        public CompilationDiagnostic Map(RazorDiagnostic diagnostic, string component)
        {
            // razor repeats the errors of an _Imports.razor for every component, with the position in the imports file
            var file = Find(diagnostic.Span.FilePath) is { IsImport: true } import ? import : _files[component];

            return new CompilationDiagnostic
            {
                Kind = CompilationDiagnosticKind.Razor,
                Code = diagnostic.Id,
                Severity = (DiagnosticSeverity)diagnostic.Severity,
                Description = diagnostic.GetMessage(),
                File = file.File.Path,
                Line = UserLine(file, diagnostic.Span.LineIndex),
            };
        }

        private SourceFile? Find(string? path)
        {
            if (string.IsNullOrEmpty(path))
                return null;

            path = path.StartsWith(VirtualRazorItem.WorkingDirectory, StringComparison.Ordinal)
                ? path[VirtualRazorItem.WorkingDirectory.Length..]
                : NormalizePath(path);
            return _files.GetValueOrDefault(path);
        }

        /// <summary>The 1-based line in the user's file; null without a position or in front of the user's first line.</summary>
        private int? UserLine(SourceFile file, int lineIndex)
        {
            var line = lineIndex + 1;
            if (_addUiProviders && file.Path == CompilerDefaults.MainComponentFilePath)
                line -= UiProviderLines;
            return line > 0 ? line : null;
        }
    }

    /// <summary>A file of the request and the path the engine knows it by: relative, forward slashes.</summary>
    private sealed record SourceFile(string Path, CodeFile File)
    {
        public bool IsImport { get; } = System.IO.Path.GetFileName(Path) == CompilerDefaults.ImportsFileName;
    }
}
