using Playzor.Core;

namespace Playzor.Blazor.Editor.Services;

/// <summary>
/// Tells the host file by file what changed, one report at a time: a report that comes meanwhile waits and then
/// takes the files as they are, so the host never gets an older text after a newer one.
/// </summary>
internal sealed class FileReports
{
    private sealed class Round
    {
        public bool Running = true;
        public bool Again;
    }

    private readonly SemaphoreSlim _turn = new(1, 1);
    // the round whose handler this code runs in
    private readonly AsyncLocal<Round> _caller = new();
    private FileChangeTracker _tracker = new();
    // what the running report must not tell any more: the paths set from outside since it last took the changes
    private readonly HashSet<string> _settled = new();
    private readonly HashSet<string> _failures = new();

    /// <summary>Stops the report under way; <see cref="Reset"/> has to follow before the next one.</summary>
    internal void Stop() => _tracker = new FileChangeTracker();

    /// <summary>
    /// Changes the files from outside between two reports: waits for its turn as a report does, or runs at once when
    /// called from a handler of the running report. <paramref name="change"/> must not wait for anything, so that
    /// nothing is typed and nothing is reported between what it compares and what it sets; it tells what the host
    /// has by <see cref="Stored"/> and <see cref="Gone"/>.
    /// </summary>
    /// <returns>What <paramref name="change"/> answers.</returns>
    internal async Task<bool> ApplyAsync(Func<bool> change)
    {
        if (_caller.Value is { Running: true })
            return change();

        await _turn.WaitAsync();
        try
        {
            return change();
        }
        finally
        {
            _turn.Release();
        }
    }

    /// <summary>The host has this file with this text: neither it nor a failure before is reported, also not by the report under way.</summary>
    internal void Stored(CodeFile file)
    {
        _tracker.Stored(file);
        Settle(file.Path);
    }

    /// <summary>The host has no such file: no deletion is reported, also not by the report under way.</summary>
    internal void Gone(string path)
    {
        _tracker.Gone(path);
        Settle(path);
    }

    private void Settle(string path)
    {
        _settled.Add(path);
        _failures.Remove(path);
    }

    /// <summary>What the host has from now on. A report under way stops: its files belong to what was there before.</summary>
    internal void Reset(IEnumerable<CodeFile> baseline)
    {
        _tracker = new FileChangeTracker();
        _tracker.Reset(baseline);
    }

    /// <summary>
    /// Reports what changed, deletions first. Never throws: a file whose handler throws goes to
    /// <paramref name="failed"/> and is reported again next time.
    /// </summary>
    /// <param name="current">The files at the moment it is this report's turn; null when there is nothing to report from.</param>
    /// <param name="save">Hands a new or changed file to the host.</param>
    /// <param name="delete">Hands the path of a file that is gone to the host.</param>
    /// <param name="failed">Gets the path and what the handler threw.</param>
    internal async Task RunAsync(Func<IEnumerable<CodeFile>> current, Func<CodeFile, Task> save, Func<string, Task> delete, Action<string, Exception> failed)
    {
        // a handler that makes the editor save must not wait for itself: its own report goes on with that
        if (_caller.Value is { Running: true } own)
        {
            own.Again = true;
            return;
        }

        await _turn.WaitAsync();
        var round = _caller.Value = new Round();
        try
        {
            var tracker = _tracker;
            _failures.Clear();
            do
            {
                round.Again = false;
                if (current() is not { } files) break;

                if (tracker != _tracker)
                {
                    // the handler replaced the files and saved: go on with the new ones
                    tracker = _tracker;
                    _failures.Clear();
                }

                var (saved, deleted) = tracker.Take(files);
                _settled.Clear();
                foreach (var path in deleted)
                    await TellAsync(path, () => delete(path));
                foreach (var file in saved)
                    await TellAsync(file.Path, () => save(file));
            } while (round.Again);

            // only now, or a handler that saves and then throws would be asked forever
            foreach (var path in _failures)
                tracker.Failed(path);

            async Task TellAsync(string path, Func<Task> tell)
            {
                // set from outside while the files before it were told: the host has it, and not with this text
                if (tracker != _tracker || _settled.Contains(path)) return;
                try
                {
                    await tell();
                    _failures.Remove(path);
                }
                catch (Exception e)
                {
                    // a handler that said what the host has (Stored, Gone) before it failed: that stands, nothing is left to tell again
                    if (!_settled.Contains(path))
                        _failures.Add(path);
                    failed(path, e);
                }
            }
        }
        finally
        {
            round.Running = false;
            _turn.Release();
        }
    }
}
