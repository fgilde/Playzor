using Playzor.Compiler;
using Playzor.Core;

namespace Playzor.Blazor.Editor.Services;

/// <summary>Runs the host's compile handler; the newest run wins.</summary>
internal sealed class HostCompile
{
    private CancellationTokenSource _current;

    /// <summary>
    /// Cancels the run before and starts this one. Null when this run was cancelled or overtaken; what the
    /// handler throws otherwise, and an <see cref="InvalidOperationException"/> when it returns no result.
    /// </summary>
    internal async Task<CompileResult> RunAsync(Func<IReadOnlyList<CodeFile>, CancellationToken, Task<CompileResult>> handler, IReadOnlyList<CodeFile> files)
    {
        Cancel();
        using var run = new CancellationTokenSource();
        _current = run;
        try
        {
            var result = await handler(files, run.Token);
            if (run.IsCancellationRequested) return null;
            return result ?? throw new InvalidOperationException("The compile handler returned no result.");
        }
        catch when (run.IsCancellationRequested)
        {
            return null; // whatever a cancelled run ends with is of no interest
        }
        finally
        {
            if (_current == run) _current = null;
        }
    }

    /// <summary>Cancels the current run, if there is one.</summary>
    internal void Cancel() => _current?.Cancel();
}
