# EntryLens

> A hotkey-driven AI lookup lens for any word, term, error or code snippet.
> 选中任意文字按快捷键，鼠标旁弹出 AI 解释；没选中时自动进入截图 OCR 查询。

![主界面](docs/images/main-window.png)

## 功能

- **三级取词**：UIA 选区 → 剪贴板探测 → 截图框选 OCR，优先用最轻的方式
- **不抢焦点弹窗**：`WS_EX_NOACTIVATE`，不打断原程序；可拖动、右下角缩放、Ctrl+滚轮缩放
- **嵌套查询栈**：结果里遇到陌生词，直接选中再按快捷键 → 新弹窗叠在上层，旧窗口保留；点弹窗外逐层关闭
- **Markdown 渲染**：标题/列表/表格/代码块/引用（MdXaml + FlowDocument）
- **可换 Typora 主题**：直接读 `%APPDATA%\Typora\themes\*.css`，取正文/标题/代码/表格配色与字体；查询页可展开实时样张预览，弹窗外壳同步换色
- **一体化主界面**：左侧标签栏（常规 / 查询页 / 模型 / 热键 / 历史 / 帮助），与设置页合并成一个窗口；标签栏宽度可拖动（180~420px，记住宽度）
- **查询历史**：本地 SQLite，搜索、查看完整答案、重新查询、复制、删除、清空
- **设置可调**：热键 + 鼠标触发键、API 端点/Key/模型、截图识别引擎、回答语言、自定义提示词、弹窗文字大小与尺寸、点击外部是否关闭、界面主题、开机自启/托盘启动
- **两种截图识别引擎**：微信 OCR（默认，中文最准、离线）/ RapidOCR（开源 ONNX，备选）
- **流式输出**：先回显原文，再逐字追加答案；本地词典 → LRU 缓存 → 大模型三级查询链
- **托盘常驻**：全局热键 + 鼠标中键/侧键触发，开机自启；**单实例**（重复启动唤醒已有窗口）
- **首次运行引导**：没 Key / OCR 引擎不可用时主窗口顶部横幅提示
- **可诊断**：Serilog 日志、`--selftest`（截图+OCR 自检）、`--uitest`（UI 渲染/定位/复制/诊断导出自检）、**一键导出诊断 zip**（脱敏配置）

## 截图

| 结果弹窗（Typora 主题） | 原文回显 / 提示态 |
|---|---|
| ![](docs/images/popup-markdown.png) | ![](docs/images/popup-notice.png) |

| 弹窗展开方向（跟随光标所在屏） | 内置默认样式 |
|---|---|
| ![](docs/images/placement.png) | ![](docs/images/popup-default.png) |

## 系统要求

- Windows 11 x64（Win10 22H2 未测）
- 运行：无需安装 .NET（发布包是自包含单文件）
- 构建：.NET 8 SDK（本机使用便携版 SDK，见 `dev.bat`）

## 快速开始（发布包）

1. 解压 zip（保持 `EntryLens.exe`、`wco_data/`、`models/` 在同一目录）
2. 双击 `EntryLens.exe`
3. 主窗口左侧「模型」页填 API Key（DeepSeek 兼容端点；也可用环境变量 `DEEPSEEK_API_KEY`）
4. 任意程序选中文字 → 按快捷键（默认 F8，在「热键」页修改）

> 微信 OCR 依赖 `wco_data/`（WeChatOCR.exe + mmmojo + 模型）。该目录来自腾讯客户端，
> **不随仓库分发**，只在本机/内测包中使用；缺失时会自动改用 RapidOCR（如果可用）。

## 从源码构建

```powershell
# 使用便携版 .NET 8 SDK（本机环境）
$env:DOTNET_ROOT='D:\DevEnv\03_Tools\dotnet-sdk\dotnet-8.0.413'
$env:PATH="$env:DOTNET_ROOT;$env:PATH"

dotnet build EntryLens
dotnet publish EntryLens -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -o publish
```

> `libs/WeChatOcr.dll` 是微信 OCR 的托管壳（来自 STranslate 插件，仅学习用途），仓库保留以便编译；
> `EntryLens/models/zh/` 是 RapidOCR 中文识别模型（PaddleOCR，Apache-2.0）。
> `assets/wco_data/` 与 `libs/WeChatOcr.dll` 若用于公开发布需自行评估授权。

## 目录结构

```
EntryLens.sln          解决方案（0.9.1 起工程目录/命名空间统一为 EntryLens）
EntryLens/             WPF 工程（net8.0-windows10.0.19041.0）
  Assets/              应用图标（app.ico + 各尺寸 png + 原图）
  Helpers/             UIA 取词、剪贴板、截图、剪贴板写入
  Hooks/               鼠标钩子/触发
  Views/               六个设置页（常规/查询页/模型/热键/历史/帮助）
  Services/            查询链、OCR 引擎、设置、日志、托盘、统计、诊断导出
    Markdown/          Typora 主题解析与 FlowDocument 样式
    Ocr/               ITextRecognizer + 微信/RapidOCR 实现
  models/zh/           RapidOCR 中文模型（可选）
assets/wco_data/       微信 OCR 运行时（不进仓库）
docs/                  交接文档、项目书、取词框架、路线图、预览图
dev.bat                build / run / publish 脚本
```

> 源码仓库**不提交 exe**（94MB 单文件构建产物）——发布包走 GitHub Releases 或群文件，
> 构建产物目录 `publish/`、`dist/` 已在 `.gitignore` 中排除。

## 文档

| 文件 | 内容 |
|---|---|
| [docs/EntryLens-交接文档.md](docs/EntryLens-交接文档.md) | **现状/构建发布/代码地图/排障/待办**（接手先看这个） |
| [CHANGELOG.md](CHANGELOG.md) | 版本更新记录 |
| [docs/EntryLens-路线图.md](docs/EntryLens-路线图.md) | 还没做的（发布形态/体验/工程）与明确不做的 |
| [docs/EntryLens-项目书.md](docs/EntryLens-项目书.md) | 产品定位、技术选型、设计决策（§12 为 0.9.x 开发存档） |
| [docs/EntryLens-取词框架.md](docs/EntryLens-取词框架.md) | 取词三级链、剪贴板取词、SendInput 细节 |
| [NOTICE.md](NOTICE.md) | 第三方组件与许可 |

## 配置（`config.json`，exe 同目录）

```json
{
  "ConfigVersion": 2,
  "HotKeyModifiers": 0,
  "HotKeyVk": 119,
  "MouseTriggerEnabled": false,
  "MouseTriggerButtons": 2,
  "ApiEndpoint": "https://api.deepseek.com/chat/completions",
  "ApiKey": "",
  "TextModel": "deepseek-v4-flash",
  "MaxTokens": 400,
  "AnswerLanguage": "Chinese",
  "CustomPrompt": "",
  "ImageRecognition": "WeChatOcr",
  "PopupWidth": 460,
  "PopupHeight": 330,
  "PopupZoom": 110,
  "ClickOutsideToClose": true,
  "StreamOutput": true,
  "MarkdownTheme": "",
  "Theme": "System",
  "NavWidth": 232,
  "HistoryListWidth": 310,
  "AutoStart": false,
  "StartMinimized": false
}
```

> 注意：`ApiKey` 以明文存 `config.json`（便携设计）。仓库 `.gitignore` 已排除该文件。

## 隐私

- 选中文本 / 截图识别出的文字会发送到配置的 OpenAI 兼容 API（默认 DeepSeek）用于查询；
- 微信 OCR / RapidOCR 均为**本地离线**识别，截图不会发给模型；
- 不采集遥测、不上传日志；日志与配置只写本机 `%LocalAppData%\EntryLens`。

## 已知限制

- 提权窗口（管理员程序）与密码框取不到（UIPI 设计边界）
- 全屏独占游戏、部分远程桌面窗口截图可能失败
- 微信 OCR 数据不能公开分发；公开版本建议只带 RapidOCR
- 暂无自动更新/安装包（内测版为绿色 zip）

## 第三方

见 [NOTICE.md](NOTICE.md)。微信 OCR 二进制与模型来自腾讯客户端，上游项目标注"仅学习用途"；
本项目仅供个人学习使用，不对外分发该部分资源。

## License

暂未选择开源许可证（私有仓库）。如要公开，请先确定 LICENSE 并处理 `libs/WeChatOcr.dll`
与 `wco_data/` 的授权问题。

## Author

ZNmer（[github.com/znmer](https://github.com/znmer)）



