using System;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Playzor.Blazor.Editor.Services;
using Playzor.Core;

namespace Playzor.Blazor.Editor.Components;

public partial class CodeEditor : IDisposable
{
    private bool hasCodeChanged;
    private bool hasReadOnlyChanged;
    private bool hasThemeChanged;
    private bool hasLanguageChanged;

    [Inject] private IServiceProvider Services { get; set; }

    /// <summary>The script runtime of the app; a host that did not call <c>AddPlayzor</c> has it all the same.</summary>
    public IJSInProcessRuntime JsRuntime { get; set; }

    /// <summary>Unique DOM/editor instance id — one monaco instance per CodeEditor.</summary>
    [Parameter] public string Id { get; set; } = "user-code-editor";

    [Parameter] public string Code { get; set; }

    /// <summary>
    /// <see cref="Code"/> is only what the editor starts with. Once it is up, a render never sets its text: whoever
    /// reads the text back into <see cref="Code"/> would otherwise undo what was typed since, and reset the cursor
    /// and the undo history. New text then goes in through <see cref="PlayzorJs.Editor.SetValue"/>.
    /// </summary>
    [Parameter] public bool CodeIsStartOnly { get; set; }

    [Parameter] public CodeFileType CodeFileType { get; set; }

    /// <summary>Monaco language id; wins over <see cref="CodeFileType"/> when set.</summary>
    [Parameter] public string Language { get; set; }

    [Parameter] public bool ReadOnly { get; set; }
    [Parameter] public string Theme { get; set; }

    public override Task SetParametersAsync(ParameterView parameters)
    {
        if (parameters.TryGetValue<string>(nameof(Code), out var parameterValue))
            hasCodeChanged = Code != parameterValue;

        if (parameters.TryGetValue<bool>(nameof(ReadOnly), out var readOnly)) hasReadOnlyChanged = ReadOnly != readOnly;
        if (parameters.TryGetValue<string>(nameof(Theme), out var theme)) hasThemeChanged = Theme != theme;
        if (parameters.TryGetValue<string>(nameof(Language), out var language)) hasLanguageChanged = Language != language;

        return base.SetParametersAsync(parameters);
    }

    /// <inheritdoc />
    protected override void OnInitialized() => JsRuntime ??= PlayzorServices.Get<IJSInProcessRuntime>(Services);

    public void Dispose()
    {
        JsRuntime?.InvokeVoid(PlayzorJs.Editor.Dispose, Id); // none when the start failed for lack of one
    }

    internal void Focus()
    {
        JsRuntime.InvokeVoid(PlayzorJs.Editor.Focus, Id);
    }

    internal string GetCode()
    {
        return JsRuntime.Invoke<string>(PlayzorJs.Editor.GetValue, Id);
    }

    protected override void OnAfterRender(bool firstRender)
    {
        // other files must leave the editor as they came in
        var isRazor = GetLanguage() == "razor";
        if (isRazor && Code != null) Code = JoinCodeBlockBrace(Code);

        if (firstRender)
        {
            JsRuntime.InvokeVoid(PlayzorJs.Editor.Create, Id,
                Code ?? (isRazor ? CoreConstants.MainComponentDefaultFileContent : string.Empty), GetLanguage(), ReadOnly, Theme);
        }
        else
        {
	        if (hasCodeChanged)
	        {
		        JsRuntime.InvokeVoid(CodeIsStartOnly ? PlayzorJs.Editor.SetPendingValue : PlayzorJs.Editor.SetValue, Id, Code);
	        }
	        if (hasCodeChanged || hasLanguageChanged)
	        {
		        // two files can hold the same text in different languages
		        JsRuntime.InvokeVoid(PlayzorJs.Editor.SetLanguage, Id, GetLanguage());
	        }
	        if (hasReadOnlyChanged)
	        {
		        JsRuntime.InvokeVoid(PlayzorJs.Editor.SetReadOnly, Id, ReadOnly);
	        }
	        if (hasThemeChanged)
	        {
		        JsRuntime.InvokeVoid(PlayzorJs.Editor.SetTheme, Theme); // monaco theme is global
	        }
		}

        base.OnAfterRender(firstRender);
    }

    private string GetLanguage()
    {
        return Language ?? CodeFileType switch
        {
            CodeFileType.CSharp => "csharp",
            CodeFileType.Text => "plaintext",
            _ => "razor"
        };
    }

    /// <summary>Puts the brace of a code block on the line of its "@code", as the editor shows razor files.</summary>
    private static string JoinCodeBlockBrace(string code) => Regex.Replace(code, @"@code\s*\r?\n\s*{", "@code {");

    /// <summary>The content of a file as its editor shows it.</summary>
    internal static string TextToShow(CodeFile file)
    {
        var text = file.Content ?? string.Empty;
        return file.Type == CodeFileType.Razor ? JoinCodeBlockBrace(text) : text;
    }

    public async Task SelectLineAsync(int? line)
    {
        if(line.HasValue)
            await JsRuntime.InvokeVoidAsync(PlayzorJs.Editor.SetSelection, Id, line.Value);
    }
}
