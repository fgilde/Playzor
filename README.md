[![Playzor](https://raw.githubusercontent.com/fgilde/MudBlazor.Extensions/refs/heads/main/docs/playzor_logo.png)](https://playzor.net)
[![QuickRun](https://quickrun.org/badge.svg)](https://quickrun.org/run?repo=fgilde/Playzor)

# Playzor

A Blazor playground you can host, embed or build on. Write a component, compile it with roslyn in
the browser, run it — no server round trip, no project, no install. Running instance:
[playzor.net](https://playzor.net).

| Package | What it is |
|---|---|
| [Playzor.Blazor.Editor](Playzor.Blazor.Editor/README.md) | The whole playground as one component: monaco, panels, tool bar |
| [Playzor.Core](Playzor.Core/README.md) | The compiler underneath, without any ui |
| [Playzor.Compiler](Playzor.Compiler/README.md) | The compiler for a server or any other .NET process, without ui dependencies |
| [Playzor.Blazor](Playzor.Blazor/README.md) | The small embed — an iframe component and a web component |
| [Playzor.Server](Playzor.Server/README.md) | `MapPlayzorApi()`: nuget proxy and optional snippet endpoints |
| [Playzor.UserComponents](Playzor.UserComponents/README.md) | The stub assembly the compiled snippet replaces |

```csharp
builder.Services.AddPlayzor();
```

```razor
<PlayzorEditor Height="@("100%")" />
```

## Building this repository

```bash
dotnet build Playzor.slnx
dotnet test Playzor.Tests/Playzor.Tests.csproj
```

The libraries depend on [MudBlazor.Extensions](https://github.com/fgilde/MudBlazor.Extensions),
and the reference follows your working copy: clone that repository **next to this one** and the
build compiles against its source, so a change spanning both is one build. Without it the published
package is used, which is what a build server always does.

```
github/
  MudBlazor.Extensions/
  Playzor/            <- you are here
```

`-p:UseMudExSource=true|false` overrides the choice.

All six packages share one version.

## License

MIT — see [LICENSE](LICENSE).
