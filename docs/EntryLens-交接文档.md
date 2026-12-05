# EntryLens 交接文档（内部）

> 最后更新：2026-12-05
> 本文件给"下一个接手这个项目的人"（或几个月后的自己）用：现状、怎么跑、代码在哪、坑在哪、还欠什么。
> 产品设计/面试向的完整叙述在 [术语查询工具-项目书.md](术语查询工具-项目书.md)，本文只讲**操作和现状**。

## 1. 一句话 & 坐标

- 产品：**EntryLens** —— Windows 划词 AI 查询工具。选中文字按快捷键，鼠标旁不抢焦点弹窗流式显示解释；没选中时进入截图框选 + 本地 OCR 识别。
- 仓库：https://github.com/znmer/EntryLens （**私有**），默认分支 `main`。
- 本地目录：`D:\Workspace\WorkBuddy_Workspace\EntryLens`（2026-12-05 从 `术语查询工具` 改名）。
- 作者/版权：`ZNmer` / `© 2026 ZNmer`，exe 元数据在 `EntryLens/EntryLens.csproj`。
- 当前版本：代码 **0.9.4**（本地提交 `7e87d32`，**未推送**）；对外发布 **0.9.3**（远端 main `9c2c3d0`，GitHub Release `v0.9.3`）。
- 形态：绿色单文件 exe + `wco_data/` + `models/`，解压即用，无需安装 .NET。

## 2. 现在怎么跑（本机）

```powershell
# 1) 直接运行发布版（自包含，不需要 .NET 环境）
D:\Workspace\WorkBuddy_Workspace\EntryLens\publish\EntryLens.exe

# 2) 从源码运行 Debug 版（本机系统只有 .NET 6/10 运行时，必须用便携版 .NET 8 SDK）
$env:DOTNET_ROOT='D:\DevEnv\03_Tools\dotnet-sdk\dotnet-8.0.413'
$env:PATH="$env:DOTNET_ROOT;$env:PATH"
cd D:\Workspace\WorkBuddy_Workspace\EntryLens
dotnet run --project EntryLens
```

- 配置：`publish\config.json`（exe 同目录，便携）。**里面是真实 API Key，不能提交、不能进 zip**。
- 日志：`%LocalAppData%\EntryLens\logs\app-YYYYMMDD.log`（按天滚动，留 7 天）。
- 词库/统计/自检图：也在 `%LocalAppData%\EntryLens`。
- 模板配置：仓库根 `config.sample.json`（空 Key，分发包用它）。
- 开机自启：`HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 的 `EntryLens` 值 = `"<exe路径>" --autostart`。

## 3. 构建 / 发布

本机环境：便携 .NET 8 SDK `D:\DevEnv\03_Tools\dotnet-sdk\dotnet-8.0.413`（系统 `C:\Program Files\dotnet` 没有 8.0 运行时，直接 `dotnet` 会跑不起来）。

```powershell
$env:DOTNET_ROOT='D:\DevEnv\03_Tools\dotnet-sdk\dotnet-8.0.413'
$env:PATH="$env:DOTNET_ROOT;$env:PATH"
cd D:\Workspace\WorkBuddy_Workspace\EntryLens

# 编译
dotnet build EntryLens.sln -c Debug

# 发布（= dev.bat publish）
dotnet publish EntryLens -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -o publish
```

要点：

- `publish\` 里必须同时存在 `EntryLens.exe`、`wco_data\`、`models\`；只拷 exe 会导致微信 OCR/RapidOCR 缺组件。
- `publish\config.json` 不会被 publish 覆盖（不是项目内容），发布前确认它保留着用户配置；做分发包时换成空 Key 的 `config.sample.json`。
- 发布包结构（`dist\EntryLens-x.y.z-win64\`）：`EntryLens.exe` + `wco_data\` + `models\` + `config.json`（空 Key）+ `README.txt`，压缩后约 139.8MB。
- 打包 & 校验：`Compress-Archive` 后 `Get-FileHash -Algorithm SHA256`，SHA 写进 Release 说明。

## 4. 代码地图

```
EntryLens.sln
EntryLens/
  App.xaml(.cs)              DI 装配、单实例、启动流程、--selftest / --uitest
  MainWindow.xaml(.cs)       控制面板：热键/鼠标键、状态、设置入口、托盘生命周期
  SettingsWindow.xaml(.cs)   设置页：接口/图片识别/回答/外观/启动/关于
  HotKeyCaptureWindow.*      快捷键捕获对话框（Alt 的 Key.System 坑在此）
  ScreenCaptureWindow.*      全屏透明框选：提示条、十字光标、选区尺寸、GDI 截屏
  ResultPopupWindow.*        不抢焦点结果弹窗：Markdown 流式渲染、拖动/缩放/复制/点击原文编辑
  Services/
    ResultPopupStack.cs      弹窗栈：级联叠层、逐层关闭、最上层选区续查
    CaptureCoordinator.cs    取词→(截图 OCR)→查询→弹窗 的编排；嵌套查询入口
    ImageTextService.cs      截图 → 选定 OCR 引擎（不可用自动换另一个）
    Ocr/                     ITextRecognizer + WeChatOcr / RapidOcr + OcrOutcome
    DeepSeekQueryService.cs  OpenAI 兼容流式接口 + 系统提示词（语言/自定义提示词）
    CachedQueryService.cs    LRU 缓存装饰器
    DictionaryQueryService.cs 内置/本地词典优先
    AppSettings.cs           config.json 读写 + 版本迁移（当前 ConfigVersion=2）
    AutoStartService.cs      HKCU Run 项目（旧值名 `TermQueryTool` 清理）
    TrayService.cs           托盘图标/菜单
    DiagnosticsService.cs    一键导出 zip（日志+系统信息+脱敏配置）
    LogService.cs            Serilog 初始化
  Helpers/
    TextCapturePipeline.cs   L1 UIA → L2 剪贴板，两级失败交给截图
    UiaTextReader.cs         UIA TextPattern 读选区（含 Chromium 懒加载重试配合）
    ClipboardHelper.cs       模拟 Ctrl+C + 序列号判定 + 忽略标记；等修饰键松开/重试
    ClipboardWriter.cs       后台纯 Win32 写剪贴板（复制回答用）
    ...
  Assets/                    图标（app.ico + 各尺寸 png + 原图）
  models/zh/                 RapidOCR 中文模型（可选，不随源码提交）
  Hooks/                     鼠标中键/侧键触发
assets/wco_data/             微信 OCR 运行时（60MB，不进仓库，仅内测包）
libs/WeChatOcr.dll           微信 OCR 托管壳（源码仓库保留以便编译）
docs/                        项目书、取词框架、上线清单、差距对比、本文档、预览图
dev.bat                      build / run / publish 快捷脚本
```

## 5. 关键机制（改代码前先看）

1. **取词三级**：`ResultPopupStack.TryGetSelectedText()`（弹窗内选区续查）→ UIA TextPattern → 模拟 Ctrl+C 读剪贴板 → 都不行才进截图 OCR。
   - 排查取词问题先看日志：`取词开始：前台进程=xxx(pid)`、`L1 UIA：命中/未命中`、`L2 剪贴板：...`。
   - Chromium/Electron 的 UIA 提供器懒加载，所以 L1 失败会隔 120ms 再查一次。
   - 模拟 Ctrl+C 前会等 Ctrl/Alt/Shift/Win 物理松开（热键回调时用户常还按着）。
2. **弹窗栈**：每次查询新建 `ResultPopupWindow` 叠加（级联偏移 28/30 DIP），只有最上层装"点外部关闭"全局鼠标钩子；点一次关一层；每层 ✕ 只关自己。
3. **不抢焦点弹窗**：`WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW` + `SW_SHOWNOACTIVATE`；点外部用 `WH_MOUSE_LL` 判定。编辑原文时会临时去掉 `NOACTIVATE` 以拿键盘。
4. **截图框选窗**：`AllowsTransparency=True` + 背景 `#01000000`（alpha=1，肉眼不可见但能命中鼠标；alpha=0 会整窗穿透）。顶部提示条 `IsHitTestVisible=False`，按光标所在显示器居中。
5. **识别引擎**：只剩微信 OCR（默认）/ RapidOCR。系统 OCR、视觉模型已在 0.9.3 移除；`ImageRecognitionMode` 旧枚举值只为兼容老配置，`AppSettings.Load()` 会统一迁移到 `WeChatOcr`。
6. **热键**：NHotkey 注册。捕获对话框里 Alt 组合键必须走 `e.SystemKey`（`e.Key==Key.System` 时真实键在 SystemKey），换算逻辑抽在 `HotKeyCaptureLogic.TryCapture`。
7. **单实例**：`Local\EntryLens.SingleInstance` Mutex + `FindWindow("EntryLens")` + 自定义消息 `EntryLens.ShowWindow` 唤醒已有实例。

## 6. config.json 字段

| 字段 | 默认 | 说明 |
|---|---|---|
| `ConfigVersion` | 2 | 配置版本，Load 时迁移 |
| `HotKeyModifiers` / `HotKeyVk` | 0 / 119 | 热键（Alt=1 Ctrl=2 Shift=4 Win=8；F8=0x77） |
| `MouseTriggerEnabled` / `MouseTriggerButtons` | false / 2 | 鼠标触发（中键=1，侧键后退=2，前进=4） |
| `ApiEndpoint` | DeepSeek chat/completions | OpenAI 兼容端点 |
| `ApiKey` | "" | 留空回退环境变量 `DEEPSEEK_API_KEY` |
| `TextModel` | `deepseek-v4-flash` | 文本模型 |
| `MaxTokens` | 400 | 单次回答长度 |
| `AnswerLanguage` | `Chinese` | 中文 / English |
| `CustomPrompt` | "" | 追加到系统提示词 |
| `ImageRecognition` | `WeChatOcr` | `WeChatOcr` / `RapidOcr` |
| `PopupWidth` / `PopupHeight` | 460 / 330 | 弹窗尺寸（拖右下角自动记忆） |
| `PopupZoom` | 135 | 弹窗正文缩放百分比（小110/标准135/大160） |
| `AutoStart` / `StartMinimized` | false / false | 开机自启 / 自启后进托盘 |

## 7. 验证与排障

```powershell
# 截图 + OCR + 设置页 自检（不弹主窗口，写完日志退出）
EntryLens.exe --selftest

# UI 自检：渲染 PNG 到 %LocalAppData%\EntryLens\uitest-*.png，并验证
#   截图窗 OS 级命中 + 模拟框选、弹窗定位、复制、诊断导出、
#   弹窗栈 3→2→1→0、Alt 组合键捕获/注册、主窗口与设置页渲染、点击原文编辑
EntryLens.exe --uitest
```

关键日志关键字：`可点击=true`、`在屏内=true`、`Alt+Q=true`、`关闭三层后剩余=0`、`L1 UIA：命中`、`L2 剪贴板：命中`。

常见问题：

| 现象 | 先看 |
|---|---|
| 按快捷键没反应 | 热键是否被占用（日志 `全局热键注册成功/失败`）、是否单实例问题 |
| 选了词却进截图 | 日志 L1/L2 哪级失败 + `前台进程`；管理员窗口/受保护窗口无法模拟复制 |
| 截图框选没有提示条 | `截图框选窗口已显示`、`截图提示条定位` 日志；确认窗口背景仍是 `#01000000` |
| 识别不到字 | `图片识别方式`、引擎 `StatusText`；微信 OCR 依赖 `wco_data\`，缺失会换 RapidOCR |
| 复制回答失败 | 日志 `复制回答失败` + 占用进程；`ClipboardWriter` 后台重试 |
| 开机自启没生效 | 看 `HKCU\...\Run\EntryLens`；`AutoStartService` 旧值名必须是 `TermQueryTool`（曾误写成 `EntryLens` 导致自启被自己删掉） |

## 8. 发布流程（现在的做法）

1. 改 `EntryLens/EntryLens.csproj` 的 `<Version>`；在 `CHANGELOG.md` 顶部加一节。
2. `dotnet build` / `--selftest` / `--uitest` 全过；必要时在 `publish` 目录实际点一遍。
3. `dev.bat publish` 生成 `publish\EntryLens.exe`（约 94MB）。
4. 组装 `dist\EntryLens-x.y.z-win64\`（exe + wco_data + models + 空 Key config + README.txt），压缩、算 SHA256。
5. 本地 `git commit`；推送/发 Release：
   - 本机 `github.com:443` 网络时好时坏：`git push` 偶发可用，`git fetch` 容易挂；实在不行用 Git Data API 脚本（历史做法）或 `gh release create` 上传附件（`uploads.github.com` 一般可通）。
   - `gh release create vX.Y.Z --title ... --notes-file ... dist\EntryLens-x.y.z-win64.zip`。
6. 本机重启 `publish\EntryLens.exe` 验证（自启注册表会被自动改写为新路径）。

> 用户要求：**小改动不推送，攒到重大改动再推**。所以本地 0.9.4 目前是"已构建、已运行、未推送"的状态。

## 9. 已知问题 / 技术债 / 待办

- **取词"选了词直接进截图"未复现**：日志显示 L1 UIA + L2 剪贴板都真空，0.9.4 已加 UIA 重试、剪贴板等修饰键松开 + 重试、日志打印前台进程。若再出现，让用户提供日志里的 `前台进程=...`，重点怀疑：管理员权限窗口、受保护窗口、前台窗口并非用户以为的那个。
- **0.9.4 未推送**：远端 Release 最新仍 v0.9.3；本地 `dist` 也只有 0.9.3 的 zip。下次重大改动一起推。
- **无 LICENSE / 微信 OCR 授权风险**：`libs/WeChatOcr.dll` + `assets/wco_data/` 来自腾讯客户端（上游标注"仅学习用途"）。仓库保持私有、内测群发没问题；若要公开，需删掉微信 OCR 链路或改条件编译，只保留 RapidOCR（Apache-2.0 可分发）。
- **无安装包/自动更新/代码签名**：内测阶段用绿色 zip，杀软可能误报。后续可考虑 Velopack（项目书里选过它）。
- **性能基线未实测**：项目书 §7 的冷启动/取词 P95/OCR P95/首字延迟等数字还没回填（原取词统计面板已按用户要求从 UI 删除，埋点仍在 `CaptureStatsService`/日志里）。
- **文档文件名仍是 `术语查询工具-*.md`**：只改了项目目录名，文档文件未改名。
- **`docs/术语查询工具-项目书.md` §12.5/12.6 是历史设计记录**，已被 §12.12（0.9.3 识别方式收敛）取代，阅读时注意时间线。

## 10. 文档地图 & 更新记录写在哪

| 文件 | 内容 | 谁看 |
|---|---|---|
| `README.md` | 功能、系统要求、构建、配置、隐私、已知限制 | 使用者/面试官 |
| `CHANGELOG.md` | **版本更新记录（每次发版写这里）** | 所有人 |
| `docs/术语查询工具-项目书.md` | 定位/选型/设计决策 + **§12 每一轮改动的详细记录**（含踩坑） | 深挖设计 |
| `docs/术语查询工具-客户端取词框架.md` | 取词三级链、剪贴板取词、SendInput 坑 | 改取词代码前必读 |
| `docs/术语查询工具-上线准备清单.md` | 发内测当天逐项验收清单 | 发版前 |
| `docs/术语查询工具-上线差距对比.md` | 与 STranslate 的差距、下一步优先级 | 规划 |
| `docs/EntryLens-交接文档.md` | **本文档**：现状/命令/代码地图/待办 | 接手第一小时 |
| `NOTICE.md` | 第三方组件与许可说明 | 发布前 |
| `config.sample.json` | 空 Key 配置模板 | 打包 |

**更新记录约定**：对外版本记 `CHANGELOG.md`（一节一个版本，写用户能感知的变化）；设计/踩坑的细节追加到项目书 §12.x（有日期与"为什么"）；日常开发流水记在工作区 `.workbuddy/memory/`（**不在仓库里**，属于开发机本地笔记，不随项目交接）。

## 11. 接手第一小时建议

1. 按 §2 跑起来 `publish\EntryLens.exe`，随便划词/截图各试一次。
2. 跑 `--selftest` 和 `--uitest`，看 `%LocalAppData%\EntryLens\logs\app-*.log` 与 `uitest-*.png` 是否都正常。
3. 读 `docs/术语查询工具-客户端取词框架.md` + 项目书 §12.7~12.12（近几轮体验修）。
4. 看 `git log --oneline -8` 和 CHANGELOG 顶部，理解最近发了什么、还有哪些没推。
5. 确认 `publish\config.json` 里 Key 是否有效（或在设置里填自己的），否则 AI 查询会失败。
