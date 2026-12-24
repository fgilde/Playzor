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
    public async Task A_change_from_outside_waits_for_the_report_under_way_and_for_those_asked_before_it()
    {
        var slow = new TaskCompletionSource();
        _answer = what => what == "a=a1" ? slow.Task : Task.CompletedTask;
        var first = ReportAsync(F("a", "a1"), F("b", "b0"));
        var second = ReportAsync(F("a", "a1"), F("b", "b1"));
        var change = _reports.ApplyAsync(() =>
        {
            _events.Add("change");
            _files = [F("a", "a1"), F("b", "b2")];
            _reports.Stored(_files[1]);
            return true;
        });
        var third = _reports.RunAsync(() => _files, f => Told($"{f.Path}={f.Content}"), p => Told($"-{p}"), (path, _) => _failed.Add(path));
        Assert.That(_events, Is.EqualTo(new[] { "a=a1" }));

        slow.SetResult();
        await Task.WhenAll(first, second, third);
        Assert.That(await change, Is.True);
        Assert.That(_events, Is.EqualTo(new[] { "a=a1", "b=b1", "change" }), "in the order they were asked; what the change stored is not told");
    }

    [Test]
    public async Task A_change_from_outside_in_a_handler_does_not_wait_for_itself()
    {
        var changed = false;
        _answer = async what => changed |= what == "a=a1" && await _reports.ApplyAsync(() => true);
        await ReportAsync(F("a", "a1"), F("b", "b0")).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.That(changed, Is.True);
        Assert.That(await _reports.ApplyAsync(() => false), Is.False, "and the next one has its turn");
    }

    [Test]
    public async Task What_a_handler_stores_from_outside_is_not_told_by_the_report_that_runs()
    {
        // the report has two deletions and two changed files on its list; the handler of the first deletion says
        // the host has other news of the second and of b
        var back = "";
        _answer = what =>
        {
            if (_events.Count > 1) return Task.CompletedTask;
            back = what == "-c" ? "d" : "c";
            return _reports.ApplyAsync(() =>
            {
                _reports.Stored(F(back, "back"));
                _reports.Stored(F("b", "of the host"));
                return true;
            });
        };
        _reports.Reset([F("a", "a0"), F("b", "b0"), F("c", "c0"), F("d", "d0")]);
        await ReportAsync(F("a", "a1"), F("b", "typed"));
        Assert.That(_events, Is.EqualTo(new[] { back == "d" ? "-c" : "-d", "a=a1" }));

        _answer = _ => Task.CompletedTask;
        await ReportAsync(F("a", "a1"), F("b", "of the host"), F(back, "back"));
        Assert.That(_events, Has.Count.EqualTo(2));
        await ReportAsync(F("a", "a1"), F("b", "typed again"), F(back, "back"));
        Assert.That(_events.Last(), Is.EqualTo("b=typed again"), "what is typed afterwards is told");
        Assert.That(_events, Has.Count.EqualTo(3));
    }

    [Test]
    public async Task What_a_handler_takes_out_from_outside_is_not_told_by_the_report_that_runs()
    {
        _answer = what => what == "a=a1" ? _reports.ApplyAsync(() => { _reports.Gone("b"); return true; }) : Task.CompletedTask;
        await ReportAsync(F("a", "a1"), F("b", "typed"));
        await ReportAsync(F("a", "a1"));
        Assert.That(_events, Is.EqualTo(new[] { "a=a1" }), "neither saved nor deleted");
    }

    [Test]
    public async Task A_file_that_failed_and_is_then_stored_from_outside_is_not_asked_again()
    {
        _answer = async what =>
        {
            await Task.Yield();
            if (what == "a=a1") throw new InvalidOperationException();
            if (what == "b=b1") await _reports.ApplyAsync(() => { _reports.Stored(F("a", "a1")); return true; });
        };
        await ReportAsync(F("a", "a1"), F("b", "b1"));
        Assert.That(_failed, Is.EqualTo(new[] { "a" }));

        _answer = _ => Task.CompletedTask;
        await ReportAsync(_files);
        Assert.That(_events, Is.EqualTo(new[] { "a=a1", "b=b1" }));
    }

    [Test]
    public async Task A_handler_that_says_what_the_host_has_and_then_fails_is_not_asked_again([Values] bool gone)
    {
        _answer = async what =>
        {
            if (what != "a=a1") return;
            await _reports.ApplyAsync(() =>
            {
                if (gone) _reports.Gone("a");
                else _reports.Stored(F("a", "of the host"));
                return true;
            });
            throw new InvalidOperationException();
        };
        await ReportAsync(F("a", "a1"), F("b", "b0"));
        Assert.That(_failed, Is.EqualTo(new[] { "a" }), "the failure itself is told");

        _answer = _ => Task.CompletedTask;
        await ReportAsync(gone ? [F("b", "b0")] : [F("a", "of the host"), F("b", "b0")]);
        Assert.That(_events, Is.EqualTo(new[] { "a=a1" }));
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
