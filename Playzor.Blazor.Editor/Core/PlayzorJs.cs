namespace Playzor.Blazor.Editor.Core;

/// <summary>
/// Names of the javascript functions the editor talks to. The script itself ships with the package
/// as <c>_content/Playzor.Blazor.Editor/js/playzor-editor.js</c>.
/// </summary>
public static class PlayzorJs
{
    /// <summary>Registers the dotnet reference the script calls back into (ctrl+s, run message).</summary>
    public const string Initialize = "Playzor.initialize";

    /// <summary>Replaces the browser url without navigating.</summary>
    public const string ChangeDisplayUrl = "Playzor.changeDisplayUrl";

    /// <summary>Reloads the preview iframe with a cache busted url.</summary>
    public const string ReloadIframe = "Playzor.reloadIframe";

    /// <summary>True when the browser prefers a dark color scheme.</summary>
    public const string PrefersDark = "Playzor.prefersDark";

    /// <summary>Releases the dotnet reference and the window handlers.</summary>
    public const string Dispose = "Playzor.dispose";

    /// <summary>Opens generated html in a new browser tab.</summary>
    public const string OpenHtmlInNewTab = "Playzor.openHtmlInNewTab";

    /// <summary>Monaco instances, one per dock panel.</summary>
    public static class Editor
    {
        /// <summary>Creates a monaco instance for a dom id.</summary>
        public const string Create = "Playzor.Editor.create";

        /// <summary>Rebuilds an instance whose dom did not survive a move between panels or windows.</summary>
        public const string Ensure = "Playzor.Editor.ensure";

        /// <summary>Current text of one instance.</summary>
        public const string GetValue = "Playzor.Editor.getValue";

        /// <summary>Current text of every live instance, keyed by dom id.</summary>
        public const string GetValues = "Playzor.Editor.getValues";

        /// <summary>Sets the text of one instance.</summary>
        public const string SetValue = "Playzor.Editor.setValue";

        /// <summary>Replaces the text of one instance as an edit: caret, scroll position and undo history stay as far as the text allows.</summary>
        public const string ApplyValue = "Playzor.Editor.applyValue";

        /// <summary>Sets the text an editor starts with; nothing happens once it is up.</summary>
        public const string SetPendingValue = "Playzor.Editor.setPendingValue";

        /// <summary>Toggles read only.</summary>
        public const string SetReadOnly = "Playzor.Editor.setReadOnly";

        /// <summary>Switches the monaco language.</summary>
        public const string SetLanguage = "Playzor.Editor.setLanguage";

        /// <summary>Focuses an instance.</summary>
        public const string Focus = "Playzor.Editor.focus";

        /// <summary>Switches the monaco theme.</summary>
        public const string SetTheme = "Playzor.Editor.setTheme";

        /// <summary>Disposes an instance and its model.</summary>
        public const string Dispose = "Playzor.Editor.dispose";

        /// <summary>Selects and reveals a line.</summary>
        public const string SetSelection = "Playzor.Editor.setSelection";

        /// <summary>Moves the caret.</summary>
        public const string SetPosition = "Playzor.Editor.setPosition";

        /// <summary>Publishes compiler diagnostics as inline squiggles.</summary>
        public const string SetMarkers = "Playzor.Editor.setMarkers";
    }

    /// <summary>What the user does to the layout of the dock.</summary>
    public static class Dock
    {
        /// <summary>
        /// Reports the layout of a dock to dotnet, once after every change; the changes until now are not reported
        /// any more. A second call for the same id replaces the first.
        /// </summary>
        public const string Watch = "Playzor.Dock.watch";

        /// <summary>Ends the reports.</summary>
        public const string Unwatch = "Playzor.Dock.unwatch";
    }

    /// <summary>Bridge to the preview iframe, which is its own webassembly instance.</summary>
    public static class Preview
    {
        /// <summary>Pushes a dark/light change into the preview.</summary>
        public const string PushTheme = "Playzor.Preview.pushTheme";

        /// <summary>Asks the hosting editor to compile (run button of the empty preview).</summary>
        public const string RequestRun = "Playzor.Preview.requestRun";

        /// <summary>Called inside the preview to listen for theme messages.</summary>
        public const string Listen = "Playzor.Preview.listen";

        /// <summary>True when the preview page announced itself after the given timestamp.</summary>
        public const string LoadedSince = "Playzor.Preview.loadedSince";

        /// <summary>Loads an address into a preview frame, as it is (also on another origin).</summary>
        public const string Navigate = "Playzor.Preview.navigate";
    }

    /// <summary>Console output collected from the preview iframe.</summary>
    public static class Console
    {
        /// <summary>Starts forwarding to the given dotnet reference and returns the entries so far.</summary>
        public const string Init = "Playzor.Console.init";

        /// <summary>All collected entries.</summary>
        public const string GetAll = "Playzor.Console.getAll";

        /// <summary>Drops the collected entries.</summary>
        public const string Clear = "Playzor.Console.clear";

        /// <summary>Stops forwarding.</summary>
        public const string Dispose = "Playzor.Console.dispose";

        /// <summary>True when the output container is scrolled to its end.</summary>
        public const string IsScrollAtBottom = "Playzor.Console.isScrollAtBottom";

        /// <summary>Scrolls the output container to its end.</summary>
        public const string ScrollToBottom = "Playzor.Console.scrollToBottom";
    }

    /// <summary>Swapping the compiled user assembly into the preview instance.</summary>
    public static class CodeExecution
    {
        /// <summary>Stores the freshly compiled assembly for the next preview load.</summary>
        public const string UpdateUserComponentsDll = "Playzor.CodeExecution.updateUserComponentsDll";
    }

    /// <summary>Helpers for an embedded playground.</summary>
    public static class Embed
    {
        /// <summary>Reports the content height to the hosting page.</summary>
        public const string InitAutoHeight = "Playzor.Embed.initAutoHeight";
    }
}
