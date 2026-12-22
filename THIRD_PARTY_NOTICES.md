# 第三方开源声明 / Third-party notices

SpecMission 使用了下列开源组件。各组件的完整许可证文本随其 NuGet 包分发（位于 `~/.nuget/packages/<包名>/<版本>/`，包内含 `LICENSE` / `THIRD-PARTY-NOTICES.md` / `licenses/` 等文件），也可通过文末链接获取。

## 直接依赖（运行时）

| 组件 | 版本 | 许可证 |
|---|---|---|
| Avalonia / Avalonia.Desktop / Avalonia.Themes.Fluent / Avalonia.Fonts.Inter | 12.2.1 | MIT（Inter 字体为 SIL OFL 1.1） |
| TKCode.Arc.StreamMark / StreamMark.RaTeX / StreamMark.TextMate | 1.3.4 | MIT |
| Avalonia.AvaloniaEdit / AvaloniaEdit.TextMate | 12.0.0 | MIT |
| ReactiveUI | 20.1.1 | MIT |
| System.Reactive | 6.0.2 | MIT |
| Microsoft.Agents.AI / Microsoft.Agents.AI.OpenAI / Microsoft.Agents.AI.Anthropic | 1.29.0 | MIT |

## 直接依赖（仅测试）

| 组件 | 版本 | 许可证 |
|---|---|---|
| Microsoft.NET.Test.Sdk | 17.12.0 | MIT |
| xunit / xunit.runner.visualstudio | 2.9.2 / 2.8.2 | Apache-2.0 |

## 传递依赖（非 MIT 摘录）

| 组件 | 版本 | 许可证 |
|---|---|---|
| Google.Protobuf | 3.30.2 | BSD-3-Clause |
| Markdig | 0.38.0 | BSD-2-Clause |
| Avalonia.Angle.Windows.Natives | 2.1.x | BSD-3-Clause（ANGLE Project Authors） |
| Microsoft.Web.WebView2 | 1.0.x | BSD-3-Clause（Microsoft，含 NOTICE.txt） |
| Json.More.Net / JsonPointer.Net / JsonSchema.Net.Generation | 1.9.0 / 3.0.3 / 3.5.1 | MIT |

其余传递依赖（SkiaSharp、HarfBuzzSharp、Avalonia.Skia、Avalonia.Harfbuzz、System.*、netstandard.library 等）均为 MIT 或 MIT 变体。

## 随包分发的原生库与资源

- **SkiaSharp / HarfBuzzSharp**（含 Windows / Linux / macOS / WebAssembly native assets）：MIT。底层 Skia、HarfBuzz 引擎随各自包附带许可。
- **RaTeX**（`libratex_ffi`）：MIT，来源 https://github.com/erweixin/RaTeX；其内嵌 **KaTeX 字体** 为 SIL Open Font License 1.1，声明见 StreamMark.RaTeX 包内 `licenses/KaTeX-fonts-NOTICE.txt` 与 `SIL-OFL-1.1.txt`。
- **TextMateSharp / TextMateSharp.Grammars**：MIT（Copyright © 2021 Daniel Peñalba）；内嵌的 TextMate 语法与主题来自 Visual Studio Code（MIT，Microsoft）及若干语法仓库（MIT / TextMate bundle license / Apache-2.0 / BSD / GitHub licenses），逐项来源记录在包内 `cgmanifest.json`。
- **GregsEx / FastExpressionCompiler / Meziantou.Polyfill**：MIT，随 StreamMark.TextMate 包分发；Oniguruma 6.9.10 仅为生成表（BSD-2-Clause，无原二进制）。
- **StreamMark 核心**：MIT（Copyright © 2026 StreamMark contributors）。其中 remend 由 vercel/streamdown 移植（Apache-2.0），数学分隔符处理参考 LiveMarkdown.Avalonia（Apache-2.0）。详见包内 `THIRD-PARTY-NOTICES.md`。
- **Avalonia.Fonts.Inter**：Inter 字体，SIL OFL 1.1。

## 许可证链接

- MIT — https://licenses.nuget.org/MIT
- Apache-2.0 — https://licenses.nuget.org/Apache-2.0
- BSD-2-Clause — https://licenses.nuget.org/BSD-2-Clause
- BSD-3-Clause — https://licenses.nuget.org/BSD-3-Clause
- SIL OFL 1.1 — https://openfontlicense.org/open-font-license-official-text/
- Unicode License v3 — https://www.unicode.org/license.txt

> StreamMark 系列包的 `THIRD-PARTY-NOTICES.md` 记录了更完整的组件来源（含未被引用的可选模块），可作为进一步核对的依据。
