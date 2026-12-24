using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Playzor.Blazor.Editor.Core;

/// <summary>What the editor changes in a dockview layout before it starts with it, puts it back or stores it.</summary>
internal static class DockLayoutJson
{
    /// <summary>The ids of the panels in a layout; null when it cannot be read.</summary>
    public static IReadOnlyCollection<string> PanelIds(string json) => Parse(json) is { } layout ? Panels(layout).ToList() : null;

    /// <summary>
    /// False when a panel is in no group, as while the window of a popped out one is opening: put back, such a layout
    /// has lost the panel. False too when it cannot be read.
    /// </summary>
    public static bool IsComplete(string json) =>
        Parse(json) is { } layout && !Panels(layout).Except(Groups(layout).SelectMany(g => g["views"]!.Select(v => (string)v))).Any();

    /// <summary>
    /// The layout without some of its panels; groups and branches they leave empty go too. The very same text when
    /// there is nothing to take out; null when the layout cannot be read or nothing is left of it.
    /// </summary>
    public static string Without(string json, Func<string, bool> isOut)
    {
        if (Parse(json) is not { } layout) return null;

        var panels = (JObject)layout["panels"]!;
        var removed = Panels(layout).Where(isOut).ToHashSet();
        if (removed.Count == 0) return json;
        if (removed.Count == panels.Count) return null;

        foreach (var id in removed)
            panels.Remove(id);

        foreach (var group in Groups(layout))
        {
            var before = group["views"]!.Count();
            var views = group["views"].Select(v => (string)v).Where(v => !removed.Contains(v)).ToList();
            group["views"] = new JArray(views);
            if (removed.Contains((string)group["activeView"] ?? string.Empty))
                group["activeView"] = views.FirstOrDefault();
            // a group that had no views before is dockview's: the hidden place a popped out panel returns to
            if (views.Count > 0 || before == 0) continue;

            // a group that held nothing but what was taken out: gone, and so is a branch it was alone in
            if ((string)layout["activeGroup"] == (string)group["id"])
                layout.Remove("activeGroup");
            var node = group.Parent?.Parent as JObject;
            while (node?.Parent is JArray siblings)
            {
                node.Remove();
                if (siblings.Count > 0) break;
                node = siblings.Parent?.Parent as JObject;
            }
        }

        return layout.ToString(Formatting.None);
    }

    /// <summary>
    /// The layout with another id for one of its panels, and with this title or none; null when it cannot be read or
    /// has no such panel in a group.
    /// </summary>
    public static string Rename(string json, string from, string to, string title)
    {
        if (Parse(json) is not { } layout || layout["panels"]![from] is not JObject panel) return null;

        ((JObject)layout["panels"]).Remove(from);
        foreach (var property in panel.Properties().Where(p => p.Value.Type == JTokenType.String && (string)p.Value == from).ToList())
            property.Value = to;
        panel.Remove("title");
        if (title != null)
            panel["title"] = title;
        layout["panels"][to] = panel;

        var found = false;
        foreach (var group in Groups(layout))
        {
            foreach (var view in group["views"]!.Where(v => (string)v == from).ToList())
            {
                view.Replace(to);
                found = true;
            }

            if ((string)group["activeView"] == from)
                group["activeView"] = to;
        }

        return found ? layout.ToString(Formatting.None) : null;
    }

    private static JObject Parse(string json)
    {
        try
        {
            var layout = JObject.Parse(json);
            return layout["panels"] is JObject && layout["grid"]?["root"] is JObject ? layout : null;
        }
        catch
        {
            return null;
        }
    }

    private static IEnumerable<string> Panels(JObject layout) => ((JObject)layout["panels"]!).Properties().Select(p => p.Name);

    /// <summary>The groups in the grid, floating and popped out.</summary>
    private static List<JObject> Groups(JObject layout) => layout.Descendants().OfType<JObject>().Where(o => o["views"] is JArray).ToList();
}
