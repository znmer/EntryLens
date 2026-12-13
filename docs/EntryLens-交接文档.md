# EntryLens 交接文档（内部）

> 最后更新：2026-12-05
> 本文件给"下一个接手这个项目的人"（或几个月后的自己）用：现状、怎么跑、代码在哪、坑在哪、还欠什么。
> 产品设计/面试向的完整叙述在 [EntryLens-项目书.md](EntryLens-项目书.md)，本文只讲**操作和现状**；未完成项见 [EntryLens-路线图.md](EntryLens-路线图.md)。
> **动界面文案或发版文案前必读** [EntryLens-文案风格.md](EntryLens-文案风格.md)：界面提示对照表 + 发布说明规则，只罗列不解释。

## 1. 一句话 & 坐标

- 产品：**EntryLens** —— Windows 划词 AI 查询工具。选中文字按快捷键，鼠标旁不抢焦点弹窗流式显示解释；没选中时进入截图框选 + 本地 OCR 识别。
- 仓库：https://github.com/znmer/EntryLens （**PUBLIC，MIT**），默认分支 `main`。
- 本地目录：`D:\Workspace\WorkBuddy_Workspace\EntryLens`（2026-12-05 从 `术语查询工具` 改名）。
- 作者/版权：`ZNmer` / `© 2026 ZNmer`，exe 元数据在 `EntryLens/EntryLens.csproj`。
- 当前版本：**1.1.3**（安装版 + 自动更新，Velopack）。对外发布从 v1.0.0（绿色 zip）起，v1.1.1 起改为安装包。
- 形态：**两种**
  - 安装版（主）：`EntryLens-win-Setup.exe` → 程序在 `%LocalAppData%\EntryLens\{current, Update.exe}`，配置与数据在 `%AppData%\EntryLens\{config.json, data\}`，桌面/开始菜单快捷方式，`设置 → 应用` 可卸载，自动更新。
  - 便携版（备）：单文件 exe + `wco_data/` + `models/` + `data/` + `config.json`，解压即用，无更新入口。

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

- 配置与数据路径（`Services/AppPaths.cs` 是唯一出处，别再手写路径）：
  - 安装版：程序在 `%LocalAppData%\EntryLens\`，**配置与数据在 `%AppData%\EntryLens\{config.json, data\}`**。
    - 为什么不放安装目录：`Setup.exe` 覆盖安装时会**清空整个安装根目录**（日志只有一句 `Preparing and cleaning installation directory...`，实测把 `config.json` 和 `data\` 一起删了）。`Update.exe` 自动更新不清，所以这坑只在「手动重装」时暴露。1.1.3 修的就是它。
    - 代价：安装版占两个目录，卸载钩子必须自己删 `%AppData%\EntryLens`（见下）。
  - 便携版 / 直接跑 `publish\`：`publish\config.json` + `publish\data\`。
  - 环境变量 `ENTRYLENS_DATA=<目录>` 可强行指定数据根目录。
  - 启动时会把更早期散在 `%LocalAppData%\EntryLens` 的历史/词库/日志搬进当前根目录（安装版已在 `%AppData%` 根目录上，`LegacyRoot` 返回 null，不参与，避免把 `current\` 当旧目录）。
  - `MigrateFromInstallRoot()`：安装版每次 `Ensure()` 都检查一遍 `%LocalAppData%\EntryLens\{config.json, data\{history.db,dict,logs,stats,uitest}}`，有就搬去 `%AppData%\EntryLens`。1.1.2 → 1.1.3 的自动更新靠它保数据。
- 日志：`data\logs\app-YYYYMMDD.log`（按天滚动，留 7 天）。
- 模板配置：仓库根 `config.sample.json`（空 Key，分发包用它）。
- **调试产物路径**：`EntryLens\bin\Debug\net8.0-windows10.0.19041.0\EntryLens.exe`（TFM 是 net8.0-windows10.0.19041.0）。别在 `net8.0-windows` 之类的旧目录里找——那里可能有改名前的残留 exe，会跑到旧代码。**交付/自检一律用 `publish\EntryLens.exe`**。
- **自检必须在沙盒外跑**：GUI 版要建窗口、写数据目录，在受限环境里会被静默杀掉（exit=1、无日志）。
- 开机自启：`HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 的 `EntryLens` 值 = `"<启动器>" --autostart`。
  - 安装版必须指向 `%LocalAppData%\EntryLens\EntryLens.exe`（stub），不能指 `current\` 里的 exe——每次更新路径都会变。`AppPaths.LauncherExe` 负责这个。
  - 卸载钩子 `VelopackApp.OnBeforeUninstallFastCallback` 做两件事：删这行注册表、删 `%AppData%\EntryLens`（配置+数据）。别改成手动清理，也别只删一半。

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
- `publish\config.json` 不会被 publish 覆盖（不是项目内容）；`publish\data\` 是真实数据。两者都不进任何分发包。
- 安装包不走 `publish\` 整目录：`dev.bat pack` 会先把 exe + `wco_data\` + `models\` 拷进干净的 `packstage\`，断言里面没有 `config.json` / `data\`，再交给 `vpk`。
- 发布前先 `Stop-Process -Name EntryLens`，否则覆盖 exe 会失败（文件被占用）。
- 挂 GitHub Release 用 `dev.bat release`（打 tag + 挂资产，不构建），完整流程见 §8。

## 4. 代码地图

```
EntryLens.sln
EntryLens.Setup/            安装向导（net48，不带运行时，产物约 158MB≈官方安装包）
  Program.cs                入口；--shot / --auto 两个自查开关
  MainForm.cs               选目录 → 释放内嵌 Setup.exe → --installto 静默拉起
  embed/                    内嵌的官方 EntryLens-win-Setup.exe（dev.bat wizard 复制，不进仓库）
EntryLens/
  App.xaml(.cs)              DI 装配、单实例、启动流程、弹窗预热、--selftest / --uitest / --perftest
                             App.xaml 里放全站排版资源（PageTitle / SettingsCard / NavItemStyle）
  MainWindow.xaml(.cs)       一体化外壳：左标签栏 + 右侧页面切换；主题/热键/鼠标钩子在这里应用
  Views/                     七个内容页（Transient，由 MainWindow 缓存复用）
    GeneralPage.*            常规：自启、最小化、主题、日志/诊断/程序文件夹与数据文件夹
    PopupPage.*              查询页：弹窗字号/尺寸、点击外部关闭、流式输出、Markdown 主题与预览
    ModelPage.*              模型：端点/Key/模型/测试/语言/提示词、截图识别引擎（失焦保存）
    DictionaryPage.*         词典：一键下载 ECDICT（唯一来源）、下载后出现的使用开关
    HotkeyPage.*             热键：键盘组合键、鼠标触发
    HistoryPage.*            历史：列表 + 搜索 + Markdown 详情 + 重查/复制/删除/清空
    HelpPage.*               帮助：四步上手、常见问题、关于
  HotKeyCaptureWindow.*      快捷键捕获对话框（Alt 的 Key.System 坑在此）
  ScreenCaptureWindow.*      全屏透明框选：提示条、十字光标、选区尺寸、GDI 截屏
  ResultPopupWindow.*        不抢焦点结果弹窗：Markdown 流式渲染、拖动/缩放/复制/点击原文编辑
  Services/
    AppPaths.cs              路径唯一出处：安装版 → 程序在 %LocalAppData%\EntryLens、配置与数据在 %AppData%\EntryLens；便携版 → 程序目录；ENTRYLENS_DATA 可覆盖
    UpdateService.cs         自动更新（Velopack + COS 静态源）；只对安装版可用，环境变量 ENTRYLENS_UPDATE_SOURCE 可覆盖源
    Markdown/                 Typora 主题 → Markdown 排版
      TyporaThemeParser.cs    只认排版相关规则的迷你 CSS 解析器（颜色/字体/标题 em）
      MarkdownThemeCatalog.cs 扫描 %APPDATA%\Typora\themes 与 themes\，按修改时间缓存
      MarkdownThemeApplier.cs 生成 FlowDocument 样式 + 按 Tag 后处理（Heading*/CodeSpan/Blockquote/CodeBlock）
      MarkdownTheme.cs        主题模型 + 弹窗外壳配色
    ResultPopupStack.cs      弹窗栈：级联叠层、逐层关闭、最上层选区续查；最后一层关闭时隐藏留用（实例复用）
    CaptureCoordinator.cs    取词→(截图 OCR)→查询→弹窗 的编排；嵌套查询 + 历史写入
    HistoryService.cs        查询历史（SQLite，data\history.db，保留 500 条）
    ImageTextService.cs      截图 → 选定 OCR 引擎（不可用自动换另一个）
    Ocr/                     ITextRecognizer + WeChatOcr / RapidOcr + OcrOutcome
    IQueryService.cs         查询接口（调用方只认它；实现链见下三行）+ QueryContext（来源/跳过词典）
    ProviderCatalog.cs       内置 16 家云端 + 本机 Ollama，每家常用模型；接口地址、Key 申请入口、参数习惯都在这里
    ChatQueryService.cs      OpenAI 兼容流式接口 + 系统提示词；参数被拒时按错误文本改一次重发
    CachedQueryService.cs    LRU 缓存装饰器
    DictionaryQueryService.cs 本地词典优先（装饰器）；命中时把来源写回 QueryContext
    LocalDictionaryService.cs 查用户选的 ECDICT 词库（设置里的 DictionaryPath）、候选判定、Inspect 校验、Reload
    DictionaryStats.cs       --dictstat：按真实历史算候选率/命中率 + 漏词清单
    AppSettings.cs           config.json 读写 + 版本迁移（当前 ConfigVersion=3）
    AutoStartService.cs      HKCU Run 项目（旧值名 `TermQueryTool` 清理）
    TrayService.cs           托盘图标/菜单
    DiagnosticsService.cs    一键导出 zip（日志+系统信息+脱敏配置）
    LogService.cs            Serilog 初始化
  Helpers/
    TextCapturePipeline.cs   L1 UIA → L2 剪贴板，两级失败交给截图
    UiaTextReader.cs         UIA TextPattern 读选区：先焦点链，失败后扫前台窗口（Chromium 懒加载重试配合）
    ClipboardHelper.cs       模拟 Ctrl+C + 序列号判定 + 忽略标记；等修饰键松开/重试
    ClipboardWriter.cs       后台纯 Win32 写剪贴板（复制回答用）
    ...
  Assets/                    图标（app.ico + 各尺寸 png + 原图）
  models/zh/                 RapidOCR 中文模型（可选，不随源码提交）
  Hooks/
    MouseTriggerService.cs   鼠标中键/侧键触发（基于 MouseKeyHook，自带按钮语义）
assets/wco_data/             微信 OCR 运行时（60MB，不进仓库，仅内测包）
libs/WeChatOcr.dll           微信 OCR 托管壳（源码仓库保留以便编译）
docs/                        项目书、取词框架、上线清单、差距对比、本文档、预览图
dev.bat                      build / run / publish / pack（Velopack 安装包）/ zip（绿色包）
                             ★ 必须 GBK + CRLF，否则 cmd 把每行当命令执行
```

## 5. 关键机制（改代码前先看）

1. **取词三级**：`ResultPopupStack.TryGetSelectedText()`（弹窗内选区续查）→ UIA TextPattern → 模拟 Ctrl+C 读剪贴板 → 都不行才进截图 OCR。
   - 排查取词问题先看日志：`取词开始：前台进程=xxx(pid)`、`L1 UIA：命中/未命中`、`L2 剪贴板：...`。
   - Chromium/Electron 的 UIA 提供器懒加载，所以 L1 失败会隔 120ms 再查一次。
   - 模拟 Ctrl+C 前会等 Ctrl/Alt/Shift/Win 物理松开（热键回调时用户常还按着）。
2. **弹窗栈**：每次查询新建 `ResultPopupWindow` 叠加（级联偏移 28/30 DIP），只有最上层装"点外部关闭"全局鼠标钩子（`ClickOutsideToClose` 默认关，正常情况下不装，用户只能点 ✕）；顶栏齿轮**不关窗**——只把主窗口摆到对应页，回来答案和追问还在；点一次关一层；每层 ✕ 只关自己。栈里只剩最后一层时关闭改为 `Hide()` 留用（`OfferSpare/PoolForReuse/ResetForReuse`），下次查询直接复用，省掉建窗 75~150ms；`CloseAll()` 期间用 `_suppressPooling` 保证真的关掉。
3. **不抢焦点弹窗**：`WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW` + `SW_SHOWNOACTIVATE`；点外部用 `WH_MOUSE_LL` 判定。编辑原文时会临时去掉 `NOACTIVATE` 以拿键盘。
4. **截图框选窗**：`AllowsTransparency=True` + 背景 `#01000000`（alpha=1，肉眼不可见但能命中鼠标；alpha=0 会整窗穿透）。顶部提示条 `IsHitTestVisible=False`，按光标所在显示器居中。
5. **识别引擎**：只剩微信 OCR（默认）/ RapidOCR。系统 OCR、视觉模型已在 0.9.3 移除；`ImageRecognitionMode` 旧枚举值只为兼容老配置，`AppSettings.Load()` 会统一迁移到 `WeChatOcr`。
6. **热键**：NHotkey 注册。捕获对话框里 Alt 组合键必须走 `e.SystemKey`（`e.Key==Key.System` 时真实键在 SystemKey），换算逻辑抽在 `HotKeyCaptureLogic.TryCapture`。
7. **单实例**：`Local\EntryLens.SingleInstance` Mutex + `FindWindow("EntryLens")` + 自定义消息 `EntryLens.ShowWindow` 唤醒已有实例。
8. **界面结构（0.10.0 起）**：只有一个窗口（`MainWindow` 外壳），左侧 `ListBox` 当标签栏、右侧 `ContentControl` 放页面。页面是 `UserControl`（`Views/`），由 DI 以 Transient 注册、`MainWindow` 用字典缓存复用（历史页要保留选中项）。起始页固定 `general`，不再按「有没有 Key」跳「模型」页（默认源是试用通道，没 Key 也能用；真查不了时取词链路会自己跳过去）。页面**只改配置并触发 `SettingsChanged`**，主题/热键/鼠标钩子的重新应用统一在 `MainWindow.ApplyAll()` 里做——不要在各页面里自己注册热键。
   外壳是**三列**：`NavColumn`（默认 232，Min 180 / Max 420）+ 7px 分割列 + 内容列。分割列里 1px 线贴左（与色差缝对齐）+ 透明 `GridSplitter`；`GridSplitter` 必须直接挂在被它调整的那个 Grid 上，套嵌套 Grid 会「能按能捕获但拖不动」。宽度松手写 `NavWidth`。
9. **保存策略**：没有「保存」按钮。开关/下拉即时写盘；文本框失焦校验后写盘，非法值回滚并提示。新增设置项时记得在写盘处清 `IMemoryCache`（换厂商/模型/Key/提示词会让旧答案失效）。
10. **多服务商（1.1.4 起）**：`Services/ProviderCatalog.cs` 是唯一出处，界面只暴露「服务商 + 模型」。
    - 加一家新厂商：在 `All` 里补一条（Id / 名称 / `BaseUrl` / Key 申请页 / 文档 / Key 前缀 / 三个 flag / 常用模型），UI 自动出现，别在页面里写 `if`。
    - 三个 flag：`SupportsModelList`（有没有 `/models`）、`DisableThinking`（认不认 `thinking:{type:"disabled"}`）、`PreferMaxCompletionTokens`（先发 `max_completion_tokens` 还是 `max_tokens`）。填错不会崩——`ChatQueryService` 收到 400 会读错误文本改参数重发一次。
    - `ModelsEndpointFor()` 按「去掉末尾 `/chat/completions` 再拼 `/models`」派生。**不要用 `new Uri(base, "/models")`，那会丢掉 `/v1`**。
    - Key 按厂商分别存在 `ApiKeys`（键是 `ProviderId`），`ApiKey` 只留给「自定义」。
    - 老配置靠 `MatchByEndpoint()` 认领厂商（按 `BaseUrl` 前缀、长地址优先）；认不出来的落到 `custom`，不能默认成 DeepSeek——那会把别家的地址悄悄改掉。
    - 自检：`--uitest` 里的 `CheckProviderSwitchAsync` 会切到 Kimi 再切回来，验证「地址/模型跟着换、Key 各自保留」。
10. **历史**：`CaptureCoordinator.QueryAndShowAsync` 在流结束时把「查询词 + 完整答案 + 来源 + 前台进程名」交给 `HistoryService.Add`（后台线程）。只记有内容的回答，取消/失败不留记录。

11. **启动时先有窗口句柄，才有热键**（0.11.9 修过的坑）：热键、鼠标钩子、单实例唤回、全屏守门都挂在 `MainWindow.SourceInitialized` 上，而该事件只在 HWND 创建时触发一次。开机自启「只进托盘」的分支如果不调 `Show()`，句柄就一直不存在 → 托盘有图标但按快捷键毫无反应，点一次图标显示窗口后才恢复。
    - 现在 `App.OnStartup` 在 `startMinimized` 时先 `new WindowInteropHelper(window).EnsureHandle()`（只建句柄、不显示），把「注册」和「窗口可见」解耦。
    - 以后再加重启/隐藏启动分支（例如 `--tray` 参数），同样要先 EnsureHandle，别依赖 `Show()`。
    - 用户层排查：托盘图标在、快捷键没反应、点一下图标就好 —— 就是这条。

12. **小问号提示 `Views/Controls/HintMark`**（0.11.9）：12px 细描边圆片，`Hint="…"` 传说明文字，点一下在下方弹出一行灰字，点别处自动收起。**凡是解释性信息都往这里塞，正文只留一句结论**（体积、耗时、来源、替代操作，判断标准「删掉这句用户会不会做错操作」）。两个坑都跟 `Popup StaysOpen=False` 有关：
    - 点击**必须挂 `MouseLeftButtonUp`**。挂在 `MouseDown` 时，弹层会在同一次点击「松手」时被关掉，体验变成「按住才显示」。
    - 反过来挂 `MouseUp` 又会「关不上」：弹层开着时点问号，它会先被判定为点外面而关闭，紧接着这个 MouseUp 又把它打开。用 `Closed` 时间戳（250ms）挡掉这一下，同一次点击只当「关闭」处理。
    - **不进问号、直接删的**：替用户推结论的句子。`还未选择词库` 后面不必接「查询一律走模型」；`下载完成后自动启用` 这种点下去必然发生的事也不写。判据是「这句话是在说用户判断不了的事，还是在复述他自己看得见的结果」。规则全文见 `EntryLens-项目书.md` §4.6，含「还没有→还未 / 从哪来→来源 / 还没有→暂无·尚未」的口径表。

## 6. config.json 字段

| 字段 | 默认 | 说明 |
|---|---|---|
| `ConfigVersion` | 3 | 配置版本，Load 时迁移 |
| `HotKeyModifiers` / `HotKeyVk` | 0 / 119 | 热键（Alt=1 Ctrl=2 Shift=4 Win=8；F8=0x77） |
| `MouseTriggerEnabled` / `MouseTriggerButtons` | false / 2 | 鼠标触发（中键=1，侧键后退=2，前进=4） |
| `ProviderId` | `deepseek` | 服务商标识（见 `ProviderCatalog`），空/未知视为 `custom` |
| `ApiEndpoint` | DeepSeek chat/completions | 完整端点，切厂商时由界面写入 |
| `ApiKeys` | `{}` | 按厂商存的 Key（键 = `ProviderId`） |
| `ApiKey` | "" | 只给「自定义」用；老配置的 Key 会迁进 `ApiKeys` |
| `TextModel` | `deepseek-flash` | 文本模型 |
| `AnswerLanguage` | `Chinese` | 中文 / English |
| `CustomPrompt` | "" | 追加到系统提示词 |
| `ImageRecognition` | `WeChatOcr` | `WeChatOcr` / `RapidOcr` |
| `PopupWidth` / `PopupHeight` | 460 / 330 | 弹窗尺寸（拖右下角自动记忆） |
| `PopupZoom` | 110 | 弹窗正文缩放百分比（小95/标准110/大130/特大155） |
| `ClickOutsideToClose` | false | 点查询页外面是否自动关闭（false 时点 ✕ 或再按热键；划词时手一动就点空，所以默认关） |
| `StreamOutput` | true | 回答边生成边显示；false = 生成完一次性显示 |
| `MarkdownTheme` | "" | Markdown 主题 id（Typora css 文件名）；空 = 内置默认，跟随深浅色 |
| `Theme` | `System` | 界面主题：`System` / `Light` / `Dark` |
| `NavWidth` | 232 | 主界面左侧标签栏宽度（拖分割条后记忆，180~420，越界回落 232） |
| `HistoryListWidth` | 310 | 历史页列表宽度（拖分割条后记忆，120~640，越界回落 310） |
| `AutoUpdate` | false | 自动更新：启动时检查并**静默**装好。关掉仍检查，改成弹窗问一句。默认关——后台替换正在运行的程序得用户点头 |
| `AutoStart` / `StartMinimized` | false / false | 开机自启 / 自启后进托盘 |

## 7. 验证与排障

```powershell
# 截图 + OCR + 设置页 自检（不弹主窗口，写完日志退出）
EntryLens.exe --selftest

# UI 自检：渲染 PNG 到 data\uitest\uitest-*.png，并验证
#   截图窗 OS 级命中 + 模拟框选、弹窗定位、复制、诊断导出、
#   弹窗栈 3→2→1→0、Alt 组合键捕获/注册、主窗口七页渲染、点击原文编辑、
#   分割线位置（应等于标签栏宽度）、分割条真实拖动（SendInput 模拟按下→拖动→松开）、
#   历史页选中态（会选中第一条再截图）、点击弹窗外部应自动关闭
EntryLens.exe --uitest

# 性能自检：模拟一段流式回答（41 块 / 733 字），输出
#   弹窗创建/显示耗时、重排次数与单次最大耗时、每次重排耗时序列、
#   流式期间 CPU 占用比、UI 线程停顿（>120ms 计一次）
EntryLens.exe --perftest        # 一段样例（约 730 字）
EntryLens.exe --perftest=3      # 样例重复 3 倍（约 2200 字，压长文档重排）
```

关键日志关键字：`可点击=true`、`在屏内=true`、`Alt+Q=true`、`关闭三层后剩余=0`、`L1 UIA：命中`、`L2 剪贴板：命中`、`分割线 X=232.0`、`分割条拖动：232 → 304 … 可拖动`、`性能自检·第 1 轮：创建=4ms 显示=78ms … UI停顿最大=0ms`。

**性能基线（0.11.3，冻结参考）**：预热后 弹窗创建 3~4ms、显示 75~150ms、单次重排 10~70ms（2200 字含表格/代码块的样例，最长一次 68ms）、流式期间 UI 线程 >120ms 停顿 0 次。渲染间隔会按上次耗时自适应（5 倍，夹 120~450ms），把重排对 UI 的占用压到 1/5 内。若第一次按快捷键又卡半秒，先看 `弹窗预热完成` 有没有打出来；若用起来还卡，直接在日志里搜 `界面线程停顿`，后面的阶段名就是卡点

常见问题：

| 现象 | 先看 |
|---|---|
| 按快捷键没反应 | 热键是否被占用（日志 `全局热键注册成功/失败`）、是否单实例问题 |
| 选了词却进截图 | 日志 L1/L2 哪级失败 + `前台进程`；管理员窗口/受保护窗口无法模拟复制 |
| 截图框选没有提示条 | `截图框选窗口已显示`、`截图提示条定位` 日志；确认窗口背景仍是 `#01000000` |
| 识别不到字 | `图片识别方式`、引擎 `StatusText`；微信 OCR 依赖 `wco_data\`，缺失会换 RapidOCR |
| 复制回答失败 | 日志 `复制回答失败` + 占用进程；`ClipboardWriter` 后台重试 |
| 第一次按快捷键卡半秒 | 启动时是否打了 `弹窗预热完成`；跑 `--perftest` 看创建/显示/重排是否又变大 |
| 开机自启没生效 | 看 `HKCU\...\Run\EntryLens`；`AutoStartService` 旧值名必须是 `TermQueryTool`（曾误写成 `EntryLens` 导致自启被自己删掉） |

## 8. 发布流程（现在的做法）

1. 改 `EntryLens/EntryLens.csproj` 的 `<Version>`；在 `CHANGELOG.md` 顶部加一节（`vpk` 会把这一节嵌进入口清单，所以别把整份 CHANGELOG 传给它）。
2. `dev.bat build` → `publish\EntryLens.exe --selftest` → `--uitest` 全过。
3. `dev.bat pack`：发布 + 组 `packstage\` + `vpk pack`，产物在 `releases\`：
   - `EntryLens-win-Setup.exe`（安装包，约 150MB）
   - `EntryLens-win-Portable.zip`（便携包）
   - `EntryLens-<版本>-full.nupkg` + `releases.win.json` + `assets.win.json`（自动更新靠这几个，**必须一起上传**）
   - 目录里留着上一版 nupkg 时，`vpk` 会自动生成 `-delta.nupkg`（实测 1.1.0→1.1.1 只 409KB）。重打同一个版本号会报错，先删 `releases\` 或升版本。
   - **打包末尾会自动传更新源**：`pack` 跑完调 `tools/upload-updates.ps1`，把 `releases.win.json` + 本版 full/delta 传到 COS。上传失败只报一句提示，不让打包整体失败（包本身是好的，补传即可）。
4. **更新源在哪**：客户端「检查更新」读的是腾讯云 COS 静态目录
   `https://entrylens-1553053251.cos.ap-guangzhou.myqcloud.com/win/`
   （桶 `entrylens-1553053251`，广州，标准存储、单 AZ、**公有读私有写**）。
   - 为什么不是 GitHub：Velopack 的 `GithubSource` 要先请求 `api.github.com` 拿 `releases.win.json`，再跳 `github.com/.../releases/download/...` 下包。国内实测 api 通（1.3s）而下载域名 20s 超时（连 TCP 都握不上），检查更新必然失败。静态源只发普通 GET。
   - 上传密钥在 **`%USERPROFILE%\.entrylens\cos.env`**（仓库外），里面两行 `COS_SECRET_ID` / `COS_SECRET_KEY`，用子账号 `workbuddy`，CAM 策略只授权这一个桶的读写与分片上传。**另外有一份备份在 `C:\Users\31235\Documents\我的文档\密钥\新建 文本文档.txt`**（内容相同，也是仓库外）。
   - **密钥一个字都不要进仓库**：仓库是公开的，腾讯云密钥有爬虫在扫。文件不存在时脚本跳过、退出码 0，别人 clone 下来照常能 `pack`，只是不上传。
   - 换机器：在用户目录重建这个文件即可；密钥丢了去控制台给子账号重发一把，把新的写进去。
   - 桶里只需要 `releases.win.json` + `*-full.nupkg` + `*-delta.nupkg`。历史版本的 full 留着（跨版本升级要用），一版 143MB，存储费一年不到一块钱。
5. 想给安装加「选目录」这一步：`dev.bat wizard`。它把 `releases\EntryLens-win-Setup.exe` 拷进 `EntryLens.Setup\embed\`，编译 net48 向导，产出 `dist\EntryLens-Setup.exe`（约 158MB，和官方安装包差不多大，因为内嵌了同一个包）。
   - **顺序不能反**：先 `pack` 再 `wizard`，否则内嵌的是上一版安装包，用户装出来还是旧版本。
   - **`wizard` 里必须 `-t:Rebuild`**：换了 `embed\` 里的 150MB 包之后，增量编译会认为资源没变直接跳过，产物还是旧包、体积也几乎不变（实测差 12KB 就能看出来）。踩过一次，装出来版本号对不上。
   - 自查：`dist\EntryLens-Setup.exe --shot <png>` 拍第一屏；`--shotdone <png> [目录]` 拍「安装完成」那屏（不真装）；`--shortcut "<目录>" <1|0>` 只跑勾选项那步；`--auto "<目录>" "<结果文件>"` 不点界面直接装一遍，结果文件里写「成功：<目录>」或失败原因。
   - **官方 `Setup.exe` 不接受自定义目录**（它永远装 `%LocalAppData%\EntryLens`）；只有 `--installto` 参数能改。向导干的就是把这个参数包成界面，同时读卸载项的 `InstallLocation` 作为默认值——否则用户重装一次就在机器上留两份。
   - 界面只有两屏：装到哪 / 安装完成。**别往里加说明文字**（用户明确要求过）。完成屏的两个勾选项：桌面快捷方式默认勾、立即启动默认不勾。
   - 桌面快捷方式：Velopack 没有关掉它的参数（`Setup.exe` 只认 `--silent/-v/-l/-t`），所以安装时它一定会建。向导的做法是装完之后按勾选**补建或删除** `桌面\EntryLens.lnk`，补建走 `WScript.Shell` COM（`Type.GetTypeFromProgID` + 反射，net48 别用 dynamic）。
6. `dev.bat release`：打 tag `vX.Y.Z`、推送、`gh release create` 挂 7 个资产，正文取 `dist\RELEASE-X.Y.Z.md`，末尾回验 GitHub 资产数与 COS 清单里有没有这一版。
   - 它**不构建、不打包、不传 COS**，所以必须排在 `pack` / `wizard` / `zip` 之后，否则挂上去的是旧包。
   - 参数：`-DryRun` 只检查不打 tag；`-AllowDirty` 跳过「工作区有未提交改动」的拦截。
   - 前置检查：csproj 版本号与本次一致、`dist\RELEASE-X.Y.Z.md` 存在且非空、7 个资产齐全、本地与远端都没有同名 tag。任一不满足直接中止，并指出该先跑哪条命令。
   - 手动等价（脚本坏了时）：`gh release create vX.Y.Z --title "EntryLens X.Y.Z" --notes-file dist\RELEASE-X.Y.Z.md <7 个资产>`。
   - **只传 zip 不传 nupkg，自动更新就查不到**：客户端靠 `releases.win.json` 找包。
   - **`releases\EntryLens-win-Setup.exe` 不要上传**。它是 Velopack 的官方静默安装器，只作为向导的 `embed\` 内嵌源（`vpk pack` 一定会生成，删不掉）。它不给选目录，一旦和 `EntryLens-Setup.exe` 并列挂在 Release 上，用户点错就直接装进 `%LocalAppData%`，以为是「安装位置没得选」。1.1.7 踩过一次，v1.1.7 的那个资产已删。
   - `EntryLens-win-Portable.zip` 同样不上传：vpk 生成的便携包，内容和我们的绿色包重复，白占 149MB 的下载页位置。
   - 上传清单固定 7 个：向导 `EntryLens-Setup.exe`、绿色包 `EntryLens-<ver>-win64.zip`、`EntryLens-<ver>-full.nupkg`、`EntryLens-<ver>-delta.nupkg`、`releases.win.json`、`RELEASES`、`SHA256SUMS.txt`。用 `vpk upload github` 会把那两个冗余包一起带上，事后必须 `gh release delete-asset` 删掉，且它的退出码与实际结果会不一致（显示 failed 但 Release 成功），要用 `gh release view --json assets` 核对。
7. 装一次验证：`EntryLens-win-Setup.exe --silent` → 看 `%LocalAppData%\EntryLens\current\sq.version` 的 `<version>`。

### 发布后必做清单（每次都别漏 COS）

一次发布要同时更新**三个地方**，缺一个就会有人拿到旧东西：

| 去处 | 传什么 | 漏了会怎样 |
|---|---|---|
| GitHub Release | 固定 7 个资产 | 新用户下不到安装包、看不懂改了什么 |
| **COS `win/`**（自动更新源） | `releases.win.json` + 本版 `-full.nupkg` / `-delta.nupkg` | **老用户永远等不到这版**——客户端只认这里，GitHub 挂得再全也没用 |
| **COS `dl/`**（官网 / 手动分发） | `EntryLens-Setup.exe`（固定名，覆盖同名） | 官网和手动发出去的是上一版；客户端内已不再暴露这个入口 |

- `win/` 由 `dev.bat pack` 末尾的 `tools/upload-updates.ps1` 自动传，**不用手动**；它失败时只打一行提示、不影响打包（补跑一次就行）。
- **上传顺序是「两个包在前、清单在后」**，别调回去：清单先到而包没到时，客户端会看到新版、点更新却 404。包里任何一步失败，`cos_upload.py` 直接退出，清单就不会被覆盖。
- **大包上传看上行**：上行低于 1MB/s 时，`upload_file` 的分片会超时重试到上限并报 `some upload_part fail`。现在固定 4MB 分片、2 并发（实测 143MB 用 5 分钟传完；8MB×4 线程必失败）。网络很差时还会分子进程被杀掉，别以为是权限问题——先用 `-delta.nupkg`（466KB）试一次，能传通就说明写权限正常。
- `dl/` 要手动传一次（脚本只认 `releases\` 里的东西）：
  ```bash
  COS_PREFIX=dl/ python tools/cos_upload.py "dist/EntryLens-Setup.exe"
  ```
  前提是 `%USERPROFILE%\.entrylens\cos.env` 存在（不存在就跳过，别人 clone 下来不影响）。
- 密钥两处，内容一样，**都不在仓库里**：运行时读 `%USERPROFILE%\.entrylens\cos.env`；备份在 `C:\Users\31235\Documents\我的文档\密钥\新建 文本文档.txt`。
- 验证：`curl -sI https://entrylens-1553053251.cos.ap-guangzhou.myqcloud.com/win/releases.win.json` 回 200，且里面的版本号是本版。

### 更新链路怎么自测（不发 Release）

```bash
# 1) 指向真实 COS 源（和线上同一条链路）
ENTRYLENS_UPDATE_SOURCE="https://entrylens-1553053251.cos.ap-guangzhou.myqcloud.com/win/" \
  publish/EntryLens.exe --updatetest
# 2) 只验本地源（releases 目录），不占带宽
ENTRYLENS_UPDATE_SOURCE="D:/.../EntryLens/releases" publish/EntryLens.exe --updatetest
# 3) 想连"替换 + 重启"一起验：加 ENTRYLENS_UPDATE_APPLY=1
```

`--updatetest` 只写日志不建窗口，且**只对安装版有效**：`publish\` 里没有 `Update.exe`，会直接打印「不是安装版，跳过」。日志里看 `更新自测：发现新版本 X` / `已是最新，无可用更新` / `下载完成`。

不装客户端也能验 COS 源本身，三条 curl 够：feed 匿名 200、响应头有 `Accept-Ranges: bytes`、带 `Range: 0-1023` 请求回 206。再补一步：下回 delta 算 SHA256，和 `releases.win.json` 里的 `SHA256` 逐字比。
验证数据安全：更新后在 `%AppData%\EntryLens\` 放一个标记文件，重跑一次更新，标记还在就说明更新链正常；再跑一次 `Setup.exe --silent`，标记仍在才说明「覆盖安装」也安全（1.1.2 及更早不成立，数据在安装目录里时会被清掉）。

> 用户要求：**小改动不推送，攒到重大改动再推**。

## 9. 已知问题 / 技术债 / 待办

- **取词"选了词直接进截图"未复现**：日志显示 L1 UIA + L2 剪贴板都真空（0.9.4 已加 UIA 重试、剪贴板等修饰键松开 + 重试、前台进程日志）。若再出现，让用户提供 `前台进程=...` 那行，重点怀疑：管理员窗口、受保护窗口、前台窗口并非用户以为的那个。
- **代码签名没有**：Azure Artifact Signing 的个人资格只开放美国/加拿大，OV 证书需 ¥1000+/年且要 USB 令牌，EV 从 2024 起也不跳过 SmartScreen。结论是不做，README 里写清「点更多信息 → 仍要运行」。
- **自动更新的两个隐性前提**：GitHub Release 必须同时挂 `.nupkg` 与 `releases.win.json`（只挂 zip 就查不到）；`ConfigFile` 与 `data\` 必须在**安装根目录之外**（`%AppData%\EntryLens`），只在 `current\` 之外是不够的——`Setup.exe` 覆盖安装会清空整个安装根目录。
- **性能基线未实测**、**设置深度不足**、**无单元测试** —— 详见 [路线图](EntryLens-路线图.md)。
- **全局鼠标钩子必须跑独立线程**（0.11.3 已改）：`WH_MOUSE_LL` 的回调由**安装它的线程**同步执行，装在 UI 线程上时，UI 忙一次（流式重排 40~70ms）整个系统的鼠标就卡一次——表现为「按完快捷键后一段一段卡」。现在统一走 `Services/GlobalMouseHookService`（自带消息循环的独立线程），新增钩子相关功能不要再自己 `SetWindowsHookEx`。
- **文档与实现的一处长期偏差**：早期框架写了"鼠标拖拽手势自动触发"，实际只有快捷键 + 鼠标中键/侧键；现已在 [取词框架](EntryLens-取词框架.md) 顶部标注，若实现需重写 `Hooks/`。
- **`docs/EntryLens-项目书.md` §12 是 0.9.x 历史存档**（§12.5/12.6 已被 0.9.3 的识别方式收敛取代），0.9.4 之后的改动看 CHANGELOG，不要拿 §12 当现状。

## 10. 文档地图 & 更新记录写在哪

| 文件 | 内容 | 谁看 |
|---|---|---|
| `README.md` | 功能、系统要求、构建、配置、隐私、已知限制 | 使用者/面试官 |
| `CHANGELOG.md` | **版本更新记录（每次发版写这里）** | 所有人 |
| `docs/EntryLens-项目书.md` | 定位/选型/设计决策 + §12（0.9.x 逐轮记录，历史存档） | 深挖设计 |
| `docs/EntryLens-取词框架.md` | 取词三级链、剪贴板取词、SendInput 坑（含"已实现/未实现"校对） | 改取词代码前必读 |
| `docs/EntryLens-路线图.md` | 未完成项（发布形态/体验/工程）+ 明确不做 | 规划 |
| `docs/EntryLens-交接文档.md` | **本文档**：现状/命令/代码地图/待办 | 接手第一小时 |
| `NOTICE.md` | 第三方组件与许可说明 | 发布前 |
| `config.sample.json` | 空 Key 配置模板 | 打包 |

**更新记录约定**：对外版本记 `CHANGELOG.md`（一节一个版本，写用户能感知的变化）；设计决策与理由进 [项目书](EntryLens-项目书.md)（§12 是 0.9.x 存档，别往后追加）；实现细节、坑、约定进本文 §5；未完成项进 [路线图](EntryLens-路线图.md)；日常开发流水记在工作区 `.workbuddy/memory/`（**不在仓库里**，不随项目交接）。

## 11. 接手第一小时建议

1. 按 §2 跑起来 `publish\EntryLens.exe`，随便划词/截图各试一次。
2. 跑 `--selftest` 和 `--uitest`，看 `data\logs\app-*.log` 与 `data\uitest\uitest-*.png` 是否都正常。
3. 读 [取词框架](EntryLens-取词框架.md)；项目书 §12 只到 0.9.3，之后看 CHANGELOG。
4. 看 `git log --oneline -8` 和 CHANGELOG 顶部，理解最近发了什么、还有哪些没推。
5. 确认 `publish\config.json` 里 Key 是否有效（或在设置里填自己的），否则 AI 查询会失败。
