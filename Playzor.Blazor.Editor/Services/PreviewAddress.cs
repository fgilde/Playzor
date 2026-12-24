namespace Playzor.Blazor.Editor.Services;

/// <summary>The address the preview frame loads.</summary>
internal static class PreviewAddress
{
    /// <summary>
    /// <paramref name="target"/> with the packages (left out when null), the theme and a cache buster in its query,
    /// in front of a fragment.
    /// </summary>
    internal static string Compose(string target, string packagesJson, bool dark, long cacheBuster)
    {
        var hash = target.IndexOf('#');
        var fragment = hash < 0 ? string.Empty : target[hash..];
        var address = hash < 0 ? target : target[..hash];
        var packages = packagesJson == null ? string.Empty : $"packages={Uri.EscapeDataString(packagesJson)}&";
        return $"{address}{(address.Contains('?') ? '&' : '?')}{packages}{(dark ? "dark" : "light")}=true&_cb={cacheBuster}{fragment}";
    }
}
