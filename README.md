# SpecMission

SpecMission 是一个**工作区驱动的 AI 文件任务客户端**。你用自然语言下指令，AI 自己读写你选定的文件夹来完成任务——没有固定流程、不生成模板文件，所有产物都由 AI 创建。

v0.1.0 · 作者 YicherD

## 界面预览

| 深色主题 · XAML 轮廓预览 | 浅色主题 |
|---|---|
| ![深色主界面](docs/screenshots/01-main-dark.png) | ![浅色主界面](docs/screenshots/02-main-light.png) |

![XAML 预览缩放与行号 ToolTip](docs/screenshots/03-xaml-preview.png)

![Markdown 与公式渲染](docs/screenshots/04-math-preview.png)

## 快速开始

1. **启动**：运行 `SpecMission.exe`（Windows 单文件版，双击即用，无需安装 .NET）。
2. **创建任务**：点标题栏左侧「新建任务」文件夹图标，选择一个本地文件夹作为任务根目录。同一个文件夹只会对应一个任务，不会重复创建。
3. **下指令**：在右侧会话区输入框输入需求，按 `Enter` 发送（`Shift+Enter` 换行）。AI 在你选的文件夹里读写文件，过程实时显示在会话区。
4. **查看结果**：左侧文件树自动刷新，点文件即可在中间查看或编辑。

> 会话区输入框上方的 Plan / Execute / Report 等按钮是**预置提示词**，点击等于发送一条固定指令。

## 界面导览

### 顶部工具栏（自绘标题栏）
- 系统标题栏已移除：拖拽工具栏空白处可移动窗口、拖到屏幕上边缘最大化，双击切换最大化；右侧是 — / □ / × 窗口按钮
- 左侧：新建任务 · 关闭任务 · 最近任务；最近任务弹出历史路径列表，点选即可打开，条目左侧的 × 可把它从列表移除（任务文件保留，以后重新打开该目录即恢复显示）
- 右侧「应用图标 + SpecMission」按钮：配置、Light/Dark 主题、中英文切换、崩溃恢复、关于
- 全界面统一线性矢量图标；文件树按类型显示不同图标（文件夹 / Markdown / 代码 / 图片 / XAML / 配置 / 文本），一眼可区分

### 左侧：文件树
- 创建文件夹 / 文件、重命名、复制 / 粘贴（走系统剪贴板，可与资源管理器互通，支持 Ctrl+C / Ctrl+V）、删除（Windows 优先移到回收站）
- 手动刷新；UNC / WSL 路径有 1 秒轮询兜底，外部改动会自动反映

### 中间：文档区
- 支持 Markdown / 公式、代码高亮、图片、XAML(AXAML) 轻量轮廓预览
- XAML 预览：矩形按层级配色，标注 Grid 行列定义 / 行列位置；窄框用缩写名，悬停查看完整信息（含 XAML 源行号）；`Ctrl+滚轮` 以光标为中心平滑缩放、双击复位
- 右侧矢量按钮：保存 · 切换编辑 · 文档历史（× 逐条移除）· 关闭
- 超过 2 MiB 的文件只读，避免截断内容写回造成损坏

### 右侧：会话区
- 标题栏：新会话（当前会话先归档）· 归档会话列表 · 会话历史 / 回退
- 输入框上方是 6 个预置提示词按钮（默认 Plan / Execute / Report / Pause / Go on / commit git，可在配置里自定义）
- 输入框：`Enter` 发送、`Shift+Enter` 换行、`Ctrl+Enter` 优先入队
- 下方下拉：后端（Builtin / ACP）· Provider · Model · Agent mode · Thinking level
- 右下角上下文用量：点击可手动压缩（规则 / 模型摘要）
- 长命令超时自动转后台任务，可查看输出或点 Stop

### 底部状态栏
- 左侧按钮显示 / 隐藏文件树 · 右侧按钮显示 / 隐藏会话区
- 配置、主题、语言、崩溃恢复、关于在顶部「应用图标 + SpecMission」菜单中

## 两种后端

- **Builtin**：内置 agent，调用配置的 LLM，通过工具读写文件、执行命令。
- **ACP**：连接外部 ACP agent（如 opencode）。在输入框下方第一个下拉框选择对应 server，选中后才刷新 Provider / Model；上下文用量取 agent 返回的 `usage_update.used/size`。

后端是全局配置，不随任务变化。

## 会话与安全

- 一个任务可有多个会话（`s-0001` 起），同一时刻只有一个；切换归档会话需确认，且不会自动归档当前会话。
- 每次运行写一份快照（最多 20 份 / 20 MB），用会话标题栏的回退按钮可回到任意快照，回退前会保留当前草稿。
- 异常退出留下执行标记，下次打开任务时从顶部「应用图标 + SpecMission」菜单手动恢复或忽略，不会自动续跑。
- 工具按资源范围审批：任务目录内宽松，目录外 / 网络收紧；危险命令需确认，敏感操作不会被记忆。
- 循环保护：连续 10 次相同工具调用或末尾 160 字重复 5 次时暂停询问，避免空转。

## 配置

配置文件：`%APPDATA%\.specmission\config.json`（JSONC，支持注释和尾随逗号，文件头有字段说明）。

常用项：

| 字段 | 作用 |
|---|---|
| `ui.language` | `en` / `zh` |
| `ui.theme` | `Light` / `Dark` |
| `ui.quickActions` | 会话区预置提示词（最多显示 6 个） |
| `llm` / `providers` | 后端地址、模型、API Key 环境变量名（密钥不落盘） |
| `providers[].supportsToolCalls` | 模型是否支持工具调用（关闭后即使 Spec 模式也不调用工具） |
| `providers[].supportsImageInput` | 模型是否支持图像输入（开启后输入框右侧出现回形针按钮，可选图 / Ctrl+V 粘贴） |
| `agentBackend` | `Builtin` 或某个 ACP server 名 |
| `acpServers` | `[{name, command, args, model}]`，如 opencode |
| `shell.kind` | `auto` / `bash` / `cmd` / `powershell` |
| `ui.loopGuardEnabled` 等 | 循环保护开关与阈值 |

任务数据（meta.json、state.json、快照、消息队列）放在 `~/.specmission/missions/<id>/`；**任务文件始终留在你选的工作目录**，程序不往里写模板。

命令行：`SpecMission.exe <mission-id>` 可直接打开指定任务。

## 常见问题

- **文件改坏了？** 用会话标题栏的回退按钮回到之前的快照。
- **程序崩溃？** 重新打开任务，从顶部「应用图标 + SpecMission」菜单恢复上次运行。
- **最近任务里某个任务不想显示？** 在「最近任务」菜单点 × 移除；以后重新打开它的目录即可恢复。
- **大文件不能编辑？** 超过 2 MiB 仅预览，防止截断写回。
- **UNC / WSL 路径文件不刷新？** 有 1 秒轮询兜底，也可点刷新按钮手动刷新。

## 运行要求

Windows x64 单文件版开箱即用；从源码运行需要 .NET 10 SDK（`dotnet run --project src/SpecMission.App`）。

## 开源许可

SpecMission 以 [MIT](LICENSE) 协议开源。项目使用的第三方组件（Avalonia、StreamMark、Microsoft Agent Framework、ReactiveUI、SkiaSharp、KaTeX 字体等）的许可证与来源见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。
