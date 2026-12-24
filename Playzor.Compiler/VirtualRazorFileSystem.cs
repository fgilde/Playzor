using System.Text;
using Microsoft.AspNetCore.Razor.Language;

namespace Playzor.Compiler;

/// <summary>
/// The <c>_Imports.razor</c> files of one compilation. Razor asks for one per folder, from the root down to the component.
/// </summary>
internal sealed class VirtualRazorFileSystem(IEnumerable<RazorProjectItem> imports) : RazorProjectFileSystem
{
    private readonly Dictionary<string, RazorProjectItem> _imports = imports.ToDictionary(i => i.FilePath);

    public override IEnumerable<RazorProjectItem> EnumerateItems(string basePath) => [];

    public override RazorProjectItem GetItem(string path) => GetItem(path, fileKind: null);

    public override RazorProjectItem GetItem(string path, string? fileKind) =>
        _imports.TryGetValue(NormalizeAndEnsureValidPath(path), out var item) ? item : new MissingRazorItem(path);
}

/// <summary>A razor file in memory; <paramref name="path"/> is relative with forward slashes.</summary>
internal sealed class VirtualRazorItem(string path, string content) : RazorProjectItem
{
    internal const string WorkingDirectory = "/playzor/";

    private readonly byte[] _content = Encoding.UTF8.GetBytes(content);

    public override string BasePath => WorkingDirectory;

    public override string FilePath { get; } = "/" + path;

    public override string PhysicalPath { get; } = WorkingDirectory + path;

    public override string RelativePhysicalPath { get; } = path;

    public override bool Exists => true;

    public override Stream Read() => new MemoryStream(_content);
}

internal sealed class MissingRazorItem(string path) : RazorProjectItem
{
    public override string BasePath => string.Empty;

    public override string FilePath { get; } = path;

    public override string PhysicalPath => throw new NotSupportedException();

    public override bool Exists => false;

    public override Stream Read() => throw new NotSupportedException();
}
