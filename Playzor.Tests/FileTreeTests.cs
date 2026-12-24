using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Components.Web;
using MudBlazor;
using NUnit.Framework;
using Playzor.Blazor.Editor.Components;
using Playzor.Compiler;
using Playzor.Core;

namespace Playzor.Tests;

/// <summary>The file tree while files come and go that the user did not add or delete: what is highlighted and what a click opens.</summary>
[TestFixture]
public class FileTreeTests
{
    private const string Main = CoreConstants.MainComponentFilePath;
    private const string Card = "Parts/Card.razor";

    private static CodeFile F(string path) => new() { Path = path, Content = "<p>x</p>" };

    private static async Task<EditorHost> HostAsync(params string[] files)
    {
        var host = await EditorHost.CreateAsync((_, _) => Task.FromResult(new CompileResult(null, [])),
            parameters: new() { [nameof(PlayzorEditor.Files)] = files.Prepend(Main).Select(F).ToArray() }, page: Breakpoint.Lg, monacoIsLoaded: true);
        await host.WithDockAsync();
        return host;
    }

    private static async Task ApplyAsync(EditorHost host, string path)
    {
        await host.InvokeAsync(async () => Assert.That(await host.Editor.ApplyFileAsync(F(path)), Is.True));
        await RenderAsync(host);
    }

    private static async Task RemoveAsync(EditorHost host, string path)
    {
        await host.InvokeAsync(async () => Assert.That(await host.Editor.RemoveFileAsync(path), Is.True));
        await RenderAsync(host);
    }

    private static Task RenderAsync(EditorHost host) => host.InvokeAsync(() => { host.Page.Render(); return Task.CompletedTask; });

    private static async Task<List<MudTreeViewItem<string>>> ItemsAsync(EditorHost host) =>
        await host.FindAsync<MudTreeViewItem<string>>((await host.FindAsync<FileTree>()).Single());

    /// <summary>The items drawn as selected; a folder has no path.</summary>
    private static async Task<IEnumerable<string>> HighlightedAsync(EditorHost host) =>
        (await ItemsAsync(host)).Where(i => Member<string>(i, "ContentClassname").Contains("mud-treeview-item-selected")).Select(i => i.Value ?? "folder");

    private static T Member<T>(object item, string property) =>
        (T)item.GetType().GetProperty(property, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(item)!;

    /// <summary>One click on a file opens it and moves the highlight to it.</summary>
    private static async Task ClickAsync(EditorHost host, string path)
    {
        var item = (await ItemsAsync(host)).Single(i => i.Value == path);
        await host.InvokeAsync(() => (Task)item.GetType().GetMethod("OnItemClickedAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(item, [new MouseEventArgs()])!);
        await RenderAsync(host);

        Assert.That((await host.FindAsync<FileTree>()).Single().ActivePath, Is.EqualTo(path), "the click opens the file");
        Assert.That(await HighlightedAsync(host), Is.EqualTo(new[] { path }));
        Assert.That((await host.FindAsync<MudBlazor.Extensions.Components.MudExDockItem>()).Select(i => i.Id), Does.Contain("ed:" + path));
    }

    [TestCase("Aa.razor")] // before the main file
    [TestCase("zz.razor")] // before it too: '_' sorts behind the letters
    [TestCase("__Zz.razor")] // behind it
    [TestCase("New/Aa.razor")]
    [TestCase("Parts/Aa.razor")]
    [TestCase("Parts/Zz.razor")]
    public async Task A_file_added_from_outside_opens_by_one_click(string added)
    {
        await using var host = await HostAsync(Card);
        await ApplyAsync(host, added);
        Assert.That(await HighlightedAsync(host), Is.EqualTo(new[] { Main }), "no other tab came to the front");

        foreach (var path in new[] { added, Main, Card, added })
            await ClickAsync(host, path);

        await RemoveAsync(host, added);
        Assert.That(await HighlightedAsync(host), Is.EqualTo(new[] { Main }));
        await ApplyAsync(host, added);
        Assert.That(await HighlightedAsync(host), Is.EqualTo(new[] { Main }));
        await ClickAsync(host, added);
        await ClickAsync(host, Main);
    }

    [TestCase("Parts/Aa.razor")]
    [TestCase("Aa.razor")]
    [TestCase("Aa/Aa.razor")]
    public async Task The_highlight_stays_on_an_open_file_in_a_folder(string other)
    {
        await using var host = await HostAsync(Card);
        await ClickAsync(host, Card);

        await ApplyAsync(host, other);
        Assert.That(await HighlightedAsync(host), Is.EqualTo(new[] { Card }));
        await RemoveAsync(host, other);
        Assert.That(await HighlightedAsync(host), Is.EqualTo(new[] { Card }));

        await ClickAsync(host, Main);
        await ClickAsync(host, Card);
    }

    [TestCase("Aa.razor", "Bb.razor")]
    [TestCase("Bb.razor", "Aa.razor")]
    [TestCase("Parts/Aa.razor", "Parts/Bb.razor")]
    [TestCase("Parts/Bb.razor", "Parts/Aa.razor")]
    public async Task The_files_left_after_a_removal_react_to_clicks(string removed, string left)
    {
        await using var host = await HostAsync(removed, left);
        await ClickAsync(host, left);

        await RemoveAsync(host, removed);
        Assert.That(await HighlightedAsync(host), Is.EqualTo(new[] { left }));

        await ClickAsync(host, Main);
        await ClickAsync(host, left);
        await RemoveAsync(host, left);
        Assert.That(await HighlightedAsync(host), Is.EqualTo(new[] { Main }));
    }

    /// <summary>A dock item that goes takes its tab along: each has to stay the one of its file.</summary>
    [TestCase("Aa.razor")]
    [TestCase("Bb.razor")]
    [TestCase("Cc.razor")]
    public async Task Only_the_tab_of_the_removed_file_goes(string removed)
    {
        await using var host = await HostAsync("Aa.razor", "Bb.razor", "Cc.razor");
        foreach (var path in new[] { "Bb.razor", "Aa.razor", "Cc.razor" })
            await ClickAsync(host, path);
        var before = await TabsAsync(host);

        await RemoveAsync(host, removed);

        before.Remove("ed:" + removed);
        Assert.That(await TabsAsync(host), Is.EqualTo(before));
    }

    /// <summary>A collapsed folder stays collapsed and the others open, whatever comes or goes before it.</summary>
    [TestCase("Aaa/One.razor")]
    [TestCase("Aa.razor")]
    [TestCase("Parts/Abc/One.razor")]
    [TestCase("Parts/Aa.razor")]
    public async Task A_collapsed_folder_stays_collapsed(string other)
    {
        await using var host = await HostAsync(Card, "Parts/Sub/Deep.razor", "Zoo/Sub/Ape.razor");
        foreach (var folder in new[] { "Sub", "Zoo" })
            await ToggleAsync(host, folder); // the Sub of Parts, not the one of Zoo
        Assert.That(await CollapsedAsync(host), Is.EqualTo(new[] { "Sub", "Zoo" }));

        await ApplyAsync(host, other);
        Assert.That(await CollapsedAsync(host), Is.EqualTo(new[] { "Sub", "Zoo" }));
        await RemoveAsync(host, other);
        Assert.That(await CollapsedAsync(host), Is.EqualTo(new[] { "Sub", "Zoo" }));

        await ToggleAsync(host, "Zoo");
        await ApplyAsync(host, other);
        Assert.That(await CollapsedAsync(host), Is.EqualTo(new[] { "Sub" }));
    }

    private static async Task<IEnumerable<string>> CollapsedAsync(EditorHost host) =>
        (await ItemsAsync(host)).Where(i => i.Value == null && !IsExpanded(i)).Select(Name);

    private static string Name(MudTreeViewItem<string> item) => Member<ITreeItemData<string>>(item, "CurrentItemData").Text;

    private static bool IsExpanded(MudTreeViewItem<string> item) =>
        (bool)item.GetType().GetMethod("GetExpanded", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(item, null)!;

    /// <summary>The arrow in front of a folder, the first of that name.</summary>
    private static async Task ToggleAsync(EditorHost host, string folder)
    {
        var item = (await ItemsAsync(host)).First(i => i.Value == null && Name(i) == folder);
        await host.InvokeAsync(() => (Task)item.GetType().GetMethod("OnItemExpanded", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(item, [!IsExpanded(item)])!);
    }

    /// <summary>The dock items of the files by id, each with the component that stands for it.</summary>
    private static async Task<Dictionary<string, object>> TabsAsync(EditorHost host) =>
        (await host.FindAsync<MudBlazor.Extensions.Components.MudExDockItem>()).Where(i => i.Id.StartsWith("ed:")).ToDictionary(i => i.Id, i => (object)i);
}
