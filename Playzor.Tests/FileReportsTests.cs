using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Playzor.Blazor.Editor.Services;
using Playzor.Core;

namespace Playzor.Tests;

[TestFixture]
public class FileReportsTests
{
    private static CodeFile F(string path, string content) => new() { Path = path, Content = content };

    private List<string> _events;
    private List<string> _failed;
    private CodeFile[] _files;
    private Func<string, Task> _answer;
    private FileReports _reports;

    [SetUp]
    public void SetUp()
    {
        _events = [];
        _failed = [];
        _answer = _ => Task.CompletedTask;
        _reports = new FileReports();
        _files = [F("a", "a0"), F("b", "b0")];
        _reports.Reset(_files);
    }

    private Task ReportAsync(params CodeFile[] files)
    {
        _files = files;
        return _reports.RunAsync(() => _files, f => Told($"{f.Path}={f.Content}"), p => Told($"-{p}"), (path, _) => _failed.Add(path));
    }

    private Task Told(string what)
    {
        _events.Add(what);
        return _answer(what);
    }

    [Test]
    public async Task An_older_report_never_follows_a_newer_one()
    {
        var slow = new TaskCompletionSource();
        _answer = what => what == "a=a1" ? slow.Task : Task.CompletedTask;
        var first = ReportAsync(F("a", "a1"), F("b", "b1"));
        var second = ReportAsync(F("a", "a1"), F("b", "b2"));
        Assert.That(_events, Is.EqualTo(new[] { "a=a1" }));
        slow.SetResult();
        await Task.WhenAll(first, second);
        Assert.That(_events, Is.EqualTo(new[] { "a=a1", "b=b1", "b=b2" }));
    }

    [Test]
    public async Task A_deleted_file_does_not_come_back()
    {
        var slow = new TaskCompletionSource();
        _answer = what => what == "a=a1" ? slow.Task : Task.CompletedTask;
        var first = ReportAsync(F("a", "a1"), F("b", "b1"));
        var second = ReportAsync(F("a", "a1"));
        slow.SetResult();
        await Task.WhenAll(first, second);
        Assert.That(_events, Is.EqualTo(new[] { "a=a1", "b=b1", "-b" }));
    }

    [Test]
    public async Task A_file_recreated_during_its_slow_deletion_stays()
    {
        var slow = new TaskCompletionSource();
        _answer = what => what == "-b" ? slow.Task : Task.CompletedTask;
        var first = ReportAsync(F("a", "a0"));
        var second = ReportAsync(F("a", "a0"), F("b", "b0"));
        Assert.That(_events, Is.EqualTo(new[] { "-b" }));
        slow.SetResult();
        await Task.WhenAll(first, second);
        Assert.That(_events, Is.EqualTo(new[] { "-b", "b=b0" }));
    }

    [Test]
    public async Task Resetting_stops_the_report_under_way()
    {
        var slow = new TaskCompletionSource();
        _answer = _ => slow.Task;
        var first = ReportAsync(F("a", "a1"), F("b", "b1"));
        _files = [F("c", "c0")];
        _reports.Reset(_files);
        slow.SetException(new InvalidOperationException());
        await first;
        await ReportAsync(_files);
        Assert.That(_events, Is.EqualTo(new[] { "a=a1" }));
    }

    [Test]
    public async Task Nothing_is_taken_while_there_are_no_files_to_look_at()
    {
        await _reports.RunAsync(() => null, _ => Told("x"), _ => Told("x"), (_, _) => { });
        Assert.That(_events, Is.Empty);
    }

    /// <summary>A timeout of an HttpClient is a cancellation too.</summary>
    [Test]
    public async Task A_cancelled_handler_failed_and_is_asked_again()
    {
        _answer = async _ => { await Task.Yield(); throw new TaskCanceledException(); };
        await ReportAsync(F("a", "a1"), F("b", "b0"));
        Assert.That(_failed, Is.EqualTo(new[] { "a" }));
        _answer = _ => Task.CompletedTask;
        await ReportAsync(_files);
        await ReportAsync(_files);
        Assert.That(_events, Is.EqualTo(new[] { "a=a1", "a=a1" }));
    }

    [Test]
    public async Task A_handler_that_saves_itself_does_not_wait_for_itself()
    {
        _answer = what => what == "a=a1" ? ReportAsync(F("a", "a1"), F("b", "b1")) : Task.CompletedTask;
        await ReportAsync(F("a", "a1"), F("b", "b0")).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.That(_events, Is.EqualTo(new[] { "a=a1", "b=b1" }));
    }

    [Test]
    public async Task A_failing_handler_that_saves_itself_is_not_asked_forever()
    {
        _answer = async _ => { await Task.Yield(); await ReportAsync(_files); throw new InvalidOperationException(); };
        await ReportAsync(F("a", "a1"), F("b", "b0")).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.That(_events, Is.EqualTo(new[] { "a=a1" }));
        _answer = _ => Task.CompletedTask;
        await ReportAsync(_files);
        Assert.That(_events, Has.Count.EqualTo(2));
    }
}
