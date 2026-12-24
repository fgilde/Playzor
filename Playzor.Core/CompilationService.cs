namespace Playzor.Core
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.CodeAnalysis;
    using Playzor.Compiler;

    /// <summary>
    /// Compiles the files of the editor in the browser: <see cref="RazorCompiler"/> on the assemblies of the
    /// running app and the NuGet packages of the snippet.
    /// </summary>
    public class CompilationService
    {
        /// <summary>
        /// Namespace of the compiled snippet. Fixed: the preview swaps the assembly in under this
        /// identity, and every snippet saved so far declares it in its own .cs files.
        /// </summary>
        public const string DefaultRootNamespace = CompilerDefaults.RootNamespace;

        private readonly PlayzorCompilerOptions _options;

        // loading the references is expensive, they are kept for the lifetime of this service
        private readonly FrameworkReferenceSource _frameworkReferences;

        /// <summary>Loads the packages of a snippet; null when there are none to load.</summary>
        public NugetReferenceService NugetReferenceService { get; set; }

        /// <summary>A service with the default options.</summary>
        public CompilationService(HttpClient httpClient, NugetReferenceService nugetReferenceService)
            : this(httpClient, nugetReferenceService, null)
        {
        }

        /// <summary>A service with the options of the host.</summary>
        /// <param name="httpClient">Fetches the framework assemblies.</param>
        /// <param name="nugetReferenceService">Loads the packages; may be null when NuGet is off.</param>
        /// <param name="options">Null takes the defaults.</param>
        public CompilationService(HttpClient httpClient, NugetReferenceService nugetReferenceService, PlayzorCompilerOptions options)
        {
            _options = options ?? new PlayzorCompilerOptions();
            _frameworkReferences = new FrameworkReferenceSource(httpClient, _options);
            NugetReferenceService = nugetReferenceService;
        }

        /// <summary>Compiles the files. What is wrong with them is in the diagnostics of the result.</summary>
        /// <param name="codeFiles">The files; the main file starts with the <c>@page</c> line of the preview, which is not counted in the lines of its diagnostics.</param>
        /// <param name="nugetPackages">The packages to compile against.</param>
        /// <param name="updateStatusFunc">Gets the text of each step; may be null.</param>
        /// <param name="retryOnInMemoryError">Load the framework assemblies again and compile once more when one of them could not be read.</param>
        public async Task<CompileToAssemblyResult> CompileToAssemblyAsync(
            ICollection<CodeFile> codeFiles,
            INugetPackageReference[] nugetPackages,
            Func<string, Task> updateStatusFunc, // TODO: try convert to event
            bool retryOnInMemoryError = true)
        {
            ArgumentNullException.ThrowIfNull(codeFiles);

            var packageReferences = _options.NuGetEnabled && NugetReferenceService != null
                ? await NugetReferenceService.GetMetadataReferencesAsync(nugetPackages, updateStatusFunc)
                : [];
            var references = new LoadedReferences([.. await _frameworkReferences.GetReferencesAsync(), .. packageReferences]);

            await (updateStatusFunc?.Invoke("Compiling Assembly") ?? Task.CompletedTask);

            var request = new CompileRequest(codeFiles.ToList()) { AddUiProviders = true };
            // an _Imports.razor of the user replaces the default usings
            if (codeFiles.Any(f => IsFile(f?.Path, CompilerDefaults.ImportsFileName)))
                request = request with { Usings = [] };

            var (result, compilation) = await new RazorCompiler(references).CompileWithCompilationAsync(request, CancellationToken.None);

            if (retryOnInMemoryError && result.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error && d.Code == "CS0009"))
            {
                _frameworkReferences.Reset();
                return await CompileToAssemblyAsync(codeFiles, nugetPackages, updateStatusFunc, false);
            }

            // the callers put the @page line in front of the main file
            foreach (var diagnostic in result.Diagnostics.Where(d => IsFile(d.File, CompilerDefaults.MainComponentFilePath)))
                diagnostic.Line = diagnostic.Line > 1 ? diagnostic.Line - 1 : null;

            return new CompileToAssemblyResult
            {
                AssemblyBytes = result.Assembly,
                Compilation = compilation,
                Diagnostics = result.Diagnostics,
            };
        }

        private static bool IsFile(string path, string rootFile) => path != null && RazorCompiler.NormalizePath(path) == rootFile;

        /// <summary>The references of one call.</summary>
        private sealed class LoadedReferences(IReadOnlyList<MetadataReference> references) : IReferenceSource
        {
            public ValueTask<IReadOnlyList<MetadataReference>> GetReferencesAsync(CancellationToken ct = default) => new(references);
        }
    }
}
