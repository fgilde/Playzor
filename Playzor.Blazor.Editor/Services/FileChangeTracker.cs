using Playzor.Core;

namespace Playzor.Blazor.Editor.Services;

/// <summary>Knows what the host has of every file, and so which files it has to be told about.</summary>
internal sealed class FileChangeTracker
{
    // path -> text the host has; null when a report failed and nobody knows what it has
    private readonly Dictionary<string, string> _reported = new();

    /// <summary>What the host already has: nothing of it is reported until it changes.</summary>
    internal void Reset(IEnumerable<CodeFile> baseline)
    {
        _reported.Clear();
        foreach (var file in baseline)
            Stored(file);
    }

    /// <summary>The host has this file with this text, whatever it had before: it is not reported until it changes.</summary>
    internal void Stored(CodeFile file) => _reported[file.Path] = file.Content ?? string.Empty;

    /// <summary>The host has no such file, whatever it had before: no deletion is reported.</summary>
    internal void Gone(string path) => _reported.Remove(path);

    /// <summary>
    /// What changed since the last call, and remembers it as reported. Texts are compared by
    /// <see cref="CodeFilesHelper.IsSameText"/>. The files are copies, so later edits do not reach a host that is
    /// still storing them.
    /// </summary>
    internal (IReadOnlyList<CodeFile> Saved, IReadOnlyList<string> Deleted) Take(IEnumerable<CodeFile> current)
    {
        var saved = new List<CodeFile>();
        var gone = _reported.Keys.ToHashSet();
        foreach (var file in current)
        {
            gone.Remove(file.Path);
            if (_reported.TryGetValue(file.Path, out var reported) && reported != null && IsSameText(file, reported)) continue;

            Stored(file);
            saved.Add(new CodeFile { Path = file.Path, Content = file.Content });
        }

        foreach (var path in gone)
            _reported.Remove(path);
        return (saved, gone.ToList());
    }

    /// <summary>The host could not store or delete it: the next <see cref="Take"/> reports it again.</summary>
    internal void Failed(string path) => _reported[path] = null;

    /// <summary>Whether an editor that holds this text shows the file.</summary>
    internal static bool IsSameText(CodeFile file, string shown) => CodeFilesHelper.IsSameText(file.Path, file.Content, shown);
}
