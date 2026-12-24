using System.Linq;
using NUnit.Framework;
using Playzor.Blazor.Editor.Services;
using Playzor.Core;

namespace Playzor.Tests;

[TestFixture]
public class FileChangeTrackerTests
{
    private static CodeFile F(string path, string content) => new() { Path = path, Content = content };
    private static FileChangeTracker Tracker(params CodeFile[] baseline) { var t = new FileChangeTracker(); t.Reset(baseline); return t; }

    [Test] public void What_the_host_handed_in_is_not_reported()
    {
        var (saved, deleted) = Tracker(F("a.razor", "1"), F("b.json", null)).Take([F("a.razor", "1"), F("b.json", "")]);
        Assert.That(saved, Is.Empty);
        Assert.That(deleted, Is.Empty);
    }

    [Test] public void Changed_and_new_files_are_reported_once()
    {
        var tracker = Tracker(F("a.razor", "1"));
        var current = new[] { F("a.razor", "2"), F("app.json", "{}") };
        Assert.That(tracker.Take(current).Saved.Select(f => (f.Path, f.Content)), Is.EquivalentTo(new[] { ("a.razor", "2"), ("app.json", "{}") }));
        Assert.That(tracker.Take(current).Saved, Is.Empty);
    }

    [Test] public void A_rename_is_a_deletion_and_a_save()
    {
        var (saved, deleted) = Tracker(F("Old.razor", "x")).Take([F("New.razor", "x")]);
        Assert.That(deleted, Is.EqualTo(new[] { "Old.razor" }));
        Assert.That(saved.Select(f => f.Path), Is.EqualTo(new[] { "New.razor" }));
    }

    [Test] public void A_failed_file_is_reported_again()
    {
        var tracker = Tracker();
        var current = new[] { F("a.razor", "1") };
        tracker.Take(current);
        tracker.Failed("a.razor");
        Assert.That(tracker.Take(current).Saved.Select(f => f.Path), Is.EqualTo(new[] { "a.razor" }));
    }

    [Test] public void A_failed_deletion_is_reported_again()
    {
        var tracker = Tracker(F("a.razor", "1"));
        tracker.Take([]);
        tracker.Failed("a.razor");
        Assert.That(tracker.Take([]).Deleted, Is.EqualTo(new[] { "a.razor" }));
    }

    [Test] public void A_failed_empty_file_is_reported_again()
    {
        var tracker = Tracker();
        tracker.Take([F("a.json", "")]);
        tracker.Failed("a.json");
        Assert.That(tracker.Take([F("a.json", "")]).Saved, Has.Count.EqualTo(1));
    }

    [Test] public void A_file_that_failed_and_is_then_deleted_is_reported_as_deleted()
    {
        var tracker = Tracker(F("a.razor", "1"));
        tracker.Take([F("a.razor", "2")]);
        tracker.Failed("a.razor");
        Assert.That(tracker.Take([]).Deleted, Is.EqualTo(new[] { "a.razor" }), "the host still has the version before");
    }

    [Test] public void The_baseline_and_the_reported_files_are_snapshots()
    {
        var file = F("a.razor", "1");
        var tracker = Tracker(file);
        file.Content = "2";
        var saved = tracker.Take([file]).Saved.Single();
        file.Content = "3";
        Assert.That(saved.Content, Is.EqualTo("2"));
        Assert.That(tracker.Take([file]).Saved.Single().Content, Is.EqualTo("3"));
    }

    /// <summary>Monaco drops the byte order mark, unifies line ends, and CodeEditor joins "@code" with its brace.</summary>
    [Test] public void What_only_the_editor_rewrote_is_not_a_change()
    {
        var tracker = Tracker(F("a.razor", "\uFEFF<b/>\n@code\r\n{\r\n}"), F("a.txt", "@code\n{"));
        Assert.That(tracker.Take([F("a.razor", "<b/>\r\n@code {\r\n}"), F("a.txt", "@code\r\n{")]).Saved, Is.Empty);
        Assert.That(tracker.Take([F("a.razor", "<b/>\r\n@code {\r\n}"), F("a.txt", "@code {")]).Saved.Select(f => f.Path), Is.EqualTo(new[] { "a.txt" }));
    }
}
