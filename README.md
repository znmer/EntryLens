# EntryLens

> A hotkey-driven AI lookup lens for any word, term, error or code snippet.
> 选中任意文字按快捷键，鼠标旁弹出 AI 解释；没选中时自动进入截图 OCR 查询。

**[下载安装包](https://entrylens-1553053251.cos.ap-guangzhou.myqcloud.com/dl/EntryLens-Setup.exe)** · 双击安装，自动更新，不需要安装 .NET
> 不想安装也可以用 [Releases](https://github.com/znmer/EntryLens/releases/latest) 里的 `-win64.zip` 绿色包：解压即用，不写注册表，但不会自动更新。

![主界面](docs/images/main-window.png)

## 功能

- **三级取词**：UIA 选区 → 剪贴板探测 → 截图框选 OCR，优先用最轻的方式
- **不抢焦点弹窗**：`WS_EX_NOACTIVATE`，不打断原程序；可拖动、右下角缩放、Ctrl+滚轮缩放
- **嵌套查询栈**：结果里遇到陌生词，直接选中再按快捷键 → 新弹窗叠在上层，旧窗口保留；点弹窗外逐层关闭
- **Markdown 渲染**：标题/列表/表格/代码块/引用（MdXaml + FlowDocument）
- **可换 Typora 主题**：直接读 `%APPDATA%\Typora\themes\*.css`，取正文/标题/代码/表格配色与字体；查询页可展开实时样张预览，弹窗外壳同步换色
- **一体化主界面**：左侧标签栏（常规 / 查询页 / 模型 / 词典 / 热键 / 历史 / 帮助），与设置页合并成一个窗口；标签栏宽度可拖动（180~420px，记住宽度）
- **查询历史**：本地 SQLite，搜索、查看完整答案、重新查询、复制、删除、清空
- **多服务商**：内置 16 家云端（OpenAI / Claude / Gemini / Grok / Mistral / Groq / OpenRouter / DeepSeek / Kimi / 智谱 / 通义 / 豆包 / 文心 / MiniMax / 混元 / 硅基流动）+ 本机 Ollama，选服务商后接口地址自动填，只贴 Key；每家 Key 分开存，模型可从接口实时刷新
- **设置可调**：热键 + 鼠标触发键、服务商/模型/Key、截图识别引擎、回答语言、自定义提示词、弹窗文字大小与尺寸、点击外部是否关闭、界面主题、开机自启/托盘启动
- **两种截图识别引擎**：微信 OCR（默认，中文最准、离线）/ RapidOCR（开源 ONNX，备选，缺组件时自动顶上）
- **流式输出**：先回显原文，再逐字追加答案；本地词典（可选，自己选词库）→ 缓存 → 大模型三级查询链，流式可关
- **本地词库**：词典页可以一键下载 ECDICT 英汉词库（340 万词条，MIT），下载进度显示百分比与体积，下完自动装好；也可以自己选任意 `stardict.db`。目前只支持英文单词
- **答案来源可见**：弹窗顶栏一个圈形图标——感叹号=模型生成（点开是免责声明），问号=词条（点开说明「当前为词典搜索结果」）；旁边的齿轮直接跳到对应设置页
- **托盘常驻**：全局热键 + 鼠标中键/侧键触发，开机自启；**单实例**（重复启动唤醒已有窗口）
- **首次运行引导**：没有 Key 时启动直接停在「模型」页并给出填写指引；识别引擎组件缺失时在设置页说明
- **可诊断**：Serilog 日志、`--selftest`（截图+OCR 自检）、`--uitest`（界面渲染自检）、一键导出诊断 zip（配置脱敏）

## 截图

| 结果弹窗（Typora 主题） | 原文回显 / 提示态 |
|---|---|
| ![](docs/images/popup-markdown.png) | ![](docs/images/popup-notice.png) |

| 弹窗展开方向（跟随光标所在屏） | 内置默认样式 |
|---|---|
| ![](docs/images/placement.png) | ![](docs/images/popup-default.png) |

## 系统要求

- Windows 11 x64（日常使用环境）；Windows 10 19041+ 理论可用，未系统测试
- 运行：不需要安装 .NET；安装包约 150MB，装完约 320MB（其中 OCR 组件 85MB）
- 构建：.NET 8 SDK

## 快速开始

1. 运行 `EntryLens-Setup.exe`：界面里可以改安装位置，默认 `%LocalAppData%\EntryLens`。不改就是一路点「安装」。不需要管理员权限，桌面和开始菜单会出现快捷方式
   - `EntryLens-win-Setup.exe` 是官方一键安装包，不给选目录，直接装到默认位置。两个装出来的东西完全一样，只是前者多一层选择
2. 首次启动会停在「模型」页：先选服务商（默认 DeepSeek，也可以换成 OpenAI、Claude、Gemini、Kimi、通义、豆包等 16 家，或者本机 Ollama），点「打开申请页」去创建 Key，粘进输入框，点「测试」确认可用（也可以用环境变量，如 `DEEPSEEK_API_KEY`）
3. 任意程序里选中文字 → 按快捷键（默认 `F8`，可在「热键」页改）；没选中文字时会进入截图框选
4. 想用鼠标触发：在「热键」页勾选中键 / 侧键，注意勾上后这些键原有的滚动、前进后退会失效（界面里有说明）
5. 以后有新版本：「常规 → 关于 → 检查更新」，下载完自动重启；也可以不理会

> 装到哪都不能选 `C:\Program Files`、`C:\Windows` 这类系统文件夹——那些位置要管理员权限，而这里装的是按用户装的程序。想装到 D 盘就填 `D:\Apps\EntryLens`，父文件夹不存在会自动建。

> 便携版：解压 `-win64.zip`，保持 `EntryLens.exe`、`wco_data/`、`models/` 同级后双击。数据在 `data\`，没有更新入口。

> 发布包自带 `wco_data/`（`WeChatOCR.exe` + 模型，约 61MB），截图识别默认用它，完全离线。
> 这部分是从微信客户端提取的第三方二进制，**不适用本项目的 MIT 许可**，分发与版本兼容性风险见 [NOTICE.md](NOTICE.md)。
> 不需要的话删掉 `wco_data/`，程序会自动改用 RapidOCR。

## 常见问题

**Windows 提示「未知发布者」/ 杀软拦截**
发布包没有代码签名（证书成本），SmartScreen 会拦一次。点「更多信息 → 仍要运行」。
个别杀软对「全局热键 + 低级鼠标钩子」敏感，加白名单即可；源码可自查，取词与截图都只在本机。

**截图识别提示组件缺失**
`wco_data/` 不在程序目录。从发布包补齐，或直接在「模型」页把引擎切成 RapidOCR。

**Key 存在哪？会不会上传**
明文存在 `config.json`（安装版在 `%AppData%\EntryLens\`，便携版在 exe 旁边），只用于调用你自己配置的接口。用的是哪家，就只有那家的 Key 会发出去。不要把整个文件夹发给别人。

**能换别的大模型吗**
能。「模型」页第一个下拉就是服务商，内置 16 家云端 + 本机 Ollama + 「自定义」：

| 国外 | 国内 |
|---|---|
| OpenAI、Anthropic（Claude）、Google（Gemini）、xAI（Grok）、Mistral、Groq、OpenRouter | DeepSeek、月之暗面（Kimi）、智谱（GLM）、阿里（通义千问）、字节（豆包）、百度（文心）、MiniMax、腾讯（混元）、硅基流动 |

选服务商后接口地址自动填好，只需要贴 Key。每家分开存 Key，切来切去不用重粘。

模型下拉里是常用几档，右边「刷新列表」能直接从厂商读当前可用的全部模型——模型名迭代很快，预设迟早会过时，以接口返回的为准。下拉也可以直接手填。

要接中转或自建网关：点卡片右下角「接口地址」展开，改地址即可，认不出来的地址会自动标成「自定义」。

**怎么开机自启**
「常规」页打开开关 → 写一行注册表 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\EntryLens`。安装版卸载时会自动删掉这一行；便携版要自己先关掉开关再删文件夹。

**怎么升级**
安装版：设置页「常规 → 关于 → 检查更新」，有新版显示版本号，点一下下载（多数情况下只下几 MB 的增量）并重启。密钥、历史、设置都在更新范围之外，不会被动。装到自定义目录的也一样，更新只替换那个目录里的程序。
便携版：重新下载解压，把旧的 `config.json` 与 `data/` 挪过去。

**安装位置能改吗**
能。用 `EntryLens-Setup.exe` 装，界面上直接改；重装时它会默认填上次装的位置。
装完那一屏可以勾「添加桌面快捷方式」和「立即启动」，默认只加桌面快捷方式，不会自动启动。
已经装好的想换地方：先用「设置 → 应用」卸掉，再装到新位置——`%AppData%\EntryLens` 里的 Key 和历史在卸载时会被删，所以换位置前先复制一份出来，装完再放回去。
`C:\Program Files`、`C:\Windows` 这类系统文件夹选不了：那是按机器的目录，要管理员权限，而这里是按用户安装。

**更新一直卡在「正在下载 0%」**
更新包放在国内的对象存储上，正常几秒就下来了。一直 0% 多半是代理拦了请求，关掉代理重试一次；还不行就在「常规」页点「打开下载页」手动下安装包覆盖安装，`config.json` 与 `data\` 不在安装目录里，覆盖安装删不到。

> 装到自定义目录的注意：手动跑 `EntryLens-win-Setup.exe` 永远装到默认位置，不管你上次装在哪。用了自定义目录的，要么用 `EntryLens-Setup.exe` 覆盖装（它会默认填上次的位置），要么先卸掉再装，否则机器上会留两份。
想换更新源：设环境变量 `ENTRYLENS_UPDATE_SOURCE=<目录或 http 地址>`，指向一个放了 `releases.win.json` 与 `*.nupkg` 的静态目录。

> 1.1.2 及更早的安装版，配置和数据还在安装目录里。这些版本请用「检查更新」升级，**别手动下安装包覆盖装**——安装包会先清空安装目录，程序来不及搬家。1.1.3 起没这个问题。

**取不到词**
管理员权限的窗口（任务管理器、部分安装程序）受 UIPI 限制无法取词；Lua/Electron 类程序偶发拿不到选区，会退化到剪贴板再退到截图。

## 从源码构建

```powershell
dotnet build EntryLens
dotnet publish EntryLens -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -o publish
```

仓库不提交 `assets/wco_data/`（61MB 第三方二进制），所以自行构建的包默认只有 RapidOCR；
想用微信 OCR 时，把官方发布包里的 `wco_data/` 放到 exe 旁即可。`libs/WeChatOcr.dll` 保留在仓库里以便编译。
`EntryLens/models/zh/` 是 RapidOCR 中文模型（PaddleOCR，Apache-2.0）。

本机开发用 `dev.bat`：`dev.bat build` / `run` / `test` / `publish` / `pack` / `wizard`。
- `build` 编译主程序；`test` 跑 `EntryLens.Tests` 的单元测试（配置迁移、厂商表、预览截断、主题 css 解析），几秒出结果
- `pack` 用 Velopack 打安装包到 `releases\`（`EntryLens-win-Setup.exe` + `nupkg` + 更新清单）
- `wizard` 把上面那个安装包内嵌进 `EntryLens.Setup\`（.NET Framework 4.8 的小程序，不带运行时），产出 `dist\EntryLens-Setup.exe`。要先 `pack` 再过一遍，否则内嵌的是旧版本
- 推上去之后 CI（`.github/workflows/build.yml`）会在 Windows runner 上跑同样的 restore / build / test


## 目录结构

```
EntryLens.sln          解决方案
EntryLens/             WPF 工程（net8.0-windows10.0.19041.0）
  Assets/              应用图标（app.ico + 各尺寸 png）
  Helpers/             UIA 取词、剪贴板、截图、剪贴板写入
  Hooks/               鼠标钩子/触发
  Views/               六个设置页（常规/查询页/模型/热键/历史/帮助）
  Services/            查询链、OCR 引擎、设置、日志、托盘、统计、诊断导出
    ProviderCatalog.cs 内置服务商与模型表（地址、Key 申请入口、各家参数习惯）
    Markdown/          Typora 主题解析与 FlowDocument 样式
    Ocr/               ITextRecognizer + 微信/RapidOCR 实现
  models/zh/           RapidOCR 中文模型
EntryLens.Setup/       安装向导（net48，只做选目录 + 拉起官方安装包）
assets/wco_data/       微信 OCR 运行时（不进仓库，仅发布包）
docs/                  交接文档、项目书、取词框架、路线图、预览图
dev.bat                build / run / publish / pack / wizard 脚本
```

> 源码仓库不提交 exe（94MB 单文件构建产物）——发布包走 GitHub Releases。
> `publish/`、`dist/` 已在 `.gitignore` 中排除。

## 性能（本机自测）

| 指标 | 数值 | 说明 |
|---|---|---|
| 弹窗显示 | 2~8 ms | 弹窗实例复用后；首次创建约 570ms，已用启动空闲预热消掉 |
| 流式重排 | 单次 40~70 ms（约 2200 字含表格/代码块） | 渲染间隔按实测耗时×5 自适应，120~450ms |
| 记录裁剪 | 500 条 | 历史超出后自动删最旧 |

单机自测数据，不是多机基准；实测方法与代码位置见 [交接文档](docs/EntryLens-交接文档.md)。

## 数据放在哪

**安装版**——程序装在安装时选的位置（默认 `%LocalAppData%\EntryLens`），配置和数据固定放 `%AppData%\EntryLens`。两者分开是有原因的：安装包覆盖安装时会清空整个安装目录（实测连 `config.json` 一起删），放外面才不会重装一次丢一次 Key。

```
<安装位置>                       程序（默认 %LocalAppData%\EntryLens，覆盖安装会整个清空）
├─ EntryLens.exe                 启动器（快捷方式指它，更新后路径不变）
├─ Update.exe                    安装/更新/卸载
└─ current\                      程序本体，每次更新整目录替换

%AppData%\EntryLens\             配置与数据（重装、更新、换安装位置都不碰）
├─ config.json                   设置（含 Key，明文）
└─ data\                         运行数据：history.db、dict\、logs\、uitest\、stats\
```

卸载走「设置 → 应用 → EntryLens → 卸载」，会把程序目录和 `%AppData%\EntryLens` 一起删掉——想留历史就先复制出来。

**便携版**——数据都在解压出来的文件夹里，删掉文件夹就等于卸载：

```
EntryLens\
├─ EntryLens.exe
├─ config.json
├─ wco_data\  models\
└─ data\
```

- 想放到别处（同步盘、U 盘）：设环境变量 `ENTRYLENS_DATA=<目录>`。
- 从 1.0 的绿色版升级到安装版：把旧文件夹里的 `config.json` 和 `data\` 复制到 `%AppData%\EntryLens\` 即可。
- 从 1.1.2 及更早的安装版升级：走「检查更新」，程序自己会把安装目录里的配置和数据搬到 `%AppData%\EntryLens\`。


## 配置（`config.json`）

```json
{
  "ConfigVersion": 3,
  "HotKeyModifiers": 0,
  "HotKeyVk": 119,
  "MouseTriggerEnabled": false,
  "MouseTriggerButtons": 2,
  "ProviderId": "deepseek",
  "ApiEndpoint": "https://api.deepseek.com/chat/completions",
  "ApiKeys": {
    "deepseek": ""
  },
  "ApiKey": "",
  "TextModel": "deepseek-flash",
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

> `ApiKeys` 按厂商各存一份（键是 `ProviderId`），`ApiKey` 只给「自定义」用。都以明文存 `config.json`（便携设计）。仓库 `.gitignore` 已排除该文件。

## 隐私

- 选中文本 / 截图识别出的文字会发送到你在「模型」页选中的那家 OpenAI 兼容 API（默认 DeepSeek）用于查询；
- 微信 OCR / RapidOCR 都是**本地离线**识别，截图不出本机；
- 不采集遥测、不上传日志；日志、历史与配置只写本机（安装版的 `%AppData%\EntryLens\`，便携版的程序文件夹）。
- 唯一的外部请求：查询走你自己配置的接口，以及「检查更新」时向 GitHub 查一次最新版本号。

## 已知限制

- 提权窗口（管理员程序）与密码框取不到文字（UIPI 设计边界）
- 全屏独占游戏、部分远程桌面窗口截图可能失败
- 微信 OCR 组件来自微信客户端，许可与微信版本兼容性风险见 NOTICE；引擎缺失时自动降级到 RapidOCR
- 安装包没有代码签名（证书成本），首次运行时 SmartScreen 会提示「未知发布者」

## 第三方与许可

本项目代码以 [MIT](LICENSE) 发布。第三方组件清单见 [NOTICE.md](NOTICE.md)；
其中 `libs/WeChatOcr.dll` 与 `wco_data/` 来自腾讯微信客户端，版权归腾讯，不适用 MIT，仅为个人学习使用而随包附带。

## Author

ZNmer（[github.com/znmer](https://github.com/znmer)）
