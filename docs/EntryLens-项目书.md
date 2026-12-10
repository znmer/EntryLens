# EntryLens · 项目书

> 产品名：**EntryLens**（0.9.0 起启用；工程名/命名空间自 0.9.1 起也已统一为 `EntryLens`，exe 为 `EntryLens.exe`）
> 定位：桌面端 AI 词条查询工具（单词/术语/缩写/报错/代码片段）。单机常驻，直连用户自备的模型接口，API保存在本地
> 状态：1.0.0 公开（MIT，GitHub Releases 分发）｜技术栈：.NET 8 / WPF
> 本文记录**产品定位与设计决策**；版本更新以 [CHANGELOG](../CHANGELOG.md) 为准。
>
> **2026-12-06 修订**：删去早期「桌面瘦客户端 + Python/FastAPI Agent」与「离线评测集」两项假设（连同 WMS 业务 Agent 入口的定位），改为单机直连用户自备模型接口。判断依据见 §4.5，替代方案见 §6 v2 与 §7。

---

## 1. 定位

一个常驻托盘、全局单快捷键触发的 Windows 桌面工具：选中任意文本即返回 AI 解释；未选中文本时一键截屏 OCR 识别并查询。取词、编排、查询、渲染、配置、历史全部在本机完成，只把用户选中的那段文字发给用户自己配置的模型接口（BYOK）。分发有两种形态、一套代码：**安装版**（双击安装、自动更新、设置里可卸载，给不懂 GitHub 的普通用户）与**绿色版**（解压即用、不写注册表，给自己和便携场景）。

定位边界同样重要：**不做**翻译服务矩阵、TTS 朗读、生词本、插件市场、账号体系与云同步；**也不自建服务端**。理由见 §4.5。

---

## 2. 要解决的问题

| 痛点 | 现状 | 本工具 |
|---|---|---|
| 陌生术语/知识要切窗口去查 | 复制 → 开浏览器 → 搜索 → 看结果 | 选中 → 按一键 → 鼠标旁出解释 |
| 聊天、PDF、Excel 里的文字取不到 | 无现成统一方案 | 三级降级取词覆盖 |
| 图片/截图里的文字 | 手工抄写或另开 OCR | 快捷键直接框选识别 |
| AI 查询入口割裂 | 网页/命令行各有各的 | 单一统一入口，全局可用 |

---

## 3. 目标用户与场景

- **用户**：日常在 Windows 上阅读文档、查资料、写代码、聊天的个人用户（首版以作者本人为第一用户）。
- **高频场景**：
  - 读英文论文/文档时查单词、术语。
  - 看代码/日志时查报错、陌生 API。
  - 聊天窗口里查缩写、黑话。
  - 图片、PDF 里的表格/公式文字。

---

## 4. 核心设计决策

### 4.1 三级取词策略

单一「文本框选」取词在真实软件里覆盖率不足，必须降级。

| 层级 | 手段 | 命中场景 | 典型耗时 |
|---|---|---|---|
| L1 | UIA `TextPattern.GetSelection()` | Chrome/Edge、Word、PowerPoint、记事本、多数 WPF/Win32 标准控件 | 5–30 ms |
| L2 | 剪贴板探测（`GetClipboardSequenceNumber` 比对） | 微信/QQ、Excel 选区、PDF、WPS 等 L1 取不到的程序 | 40–300 ms |
| L3 | 截屏 + OCR 框选 | 图片、游戏、远程桌面、无 TextPattern 的正文 | 300–800 ms |

**为什么 L2 必须保留（剪贴板是「消歧器」）：**

L1 返回空字符串时，系统无法区分「用户真的没选中」和「选中了但此程序不暴露 TextPattern」。若直接判为「没选中」而弹截屏，用户在微信/Excel 里选中了文字却被迫框选，体验即崩。L2 通过剪贴板序号是否变化来判定「是否真有选中」：

- 序号变化 → 有选中，取到文本，走查询。
- 序号不变 → 确认没选中，才进入 L3 截屏。

**L1 内部还有两级**：第一次只从焦点元素往上找（最快）；失败后等 120ms 再试一次，第二次顺带从**前台窗口根节点往下扫**「有非空选区的 TextPattern 元素」。这样能救回「选区还在、只是焦点跑到工具栏或 iframe 外层」的场景——这类窗口焦点链会断，但选区没丢。扫描有节点上限（60）与时间上限（120ms），且只在第二次尝试做，所以「确实没选中」的路径只多付一次扫描。

### 4.2 入口：

```
按快捷键
  ├─ L1 UIA 取到选区 ──────────→ 查询
  ├─ L1 空 → L2 剪贴板序号变化 → 查询
  └─ L2 序号不变 → L3 截屏框选 → OCR → 查询
```

- 热键用 `RegisterHotKey`（非 `WH_KEYBOARD_LL`），支持自定义与冲突检测。
- 另一条触发是鼠标中键/侧键（`WH_MOUSE_LL`，装在独立 STA 线程）。触发后按键被拦下、不传给原程序——否则原程序会先响应中键滚动/粘贴，把刚选中的文字弄丢。
- 提权窗口（管理员权限）与密码框读不到，是设计边界，不做硬碰。

### 4.3 延迟优化：取词不是瓶颈，AI 首字才是

单次查询延迟构成（估算）：

| 段 | 占比 | 优化手段 |
|---|---|---|
| 取词 | ~3% | 三级降级本身已足够快 |
| 建连（TLS/HTTP） | ~15% | 启动预建 HTTP/2 连接池（`SocketsHttpHandler`） |
| **AI 首字生成** | **~60%** | 流式输出、本地词典先过、限 max_tokens、关 reasoning、LRU 缓存 |
| 渲染 | ~7% | 弹窗实例预热复用、渲染节流 |

关键手段：

1. **流式输出**：首字节即渲染，用户不盯空白等全文。
2. **本地词典拦截**：单字/单词先查用户自己选的 SQLite 词库（ECDICT 的 `stardict.db`；程序不自带词库，默认关闭），命中即 1 ms 返回，未命中才调 AI。
3. **缓存**：本地 LRU 缓存热门术语；重复触发时取消在途请求。
4. **模型约束**：解释类回答关 reasoning、`max_tokens` 200–300。

### 4.4 弹窗：绝不抢焦点

- `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW` + `SW_SHOWNOACTIVATE`：抢焦点会导致原程序选区消失、光标跳走。
- 位置：`GetCursorPos → MonitorFromPoint → GetMonitorInfo`，边缘自动翻转，兼容多屏。
- 清单声明 `PerMonitorV2`，否则 125%/150% 缩放下位置字号全错。
- 首帧 < 10 ms：启动空闲时预热一个离屏弹窗并留用（实测「建窗 + 定位 + 显示」2~8 ms）；先回显原文再流式追加答案。
- **回答用 Markdown 渲染**（MdXaml → FlowDocument）：AI 输出天然带标题/列表/表格/代码块，纯文本显示会露 `**`、`|` 这类记号。
- **自定义顶栏**：左侧独立拖动区（不与按钮重叠）、右侧「编辑 / 复制 / ✕」、右下角缩放把手，尺寸记 `config.json` 的 `PopupWidth/PopupHeight`。
- 截图框选窗**不加任何遮罩**（全透明，只留系统十字光标），框选时才画选区边框 + 尺寸提示。
- **不自动跟到底部**：回答变长时保持读者当前阅读位置（默认停在开头），流式重排也不把滚动条拽走。
- **流式可关**：`查询页 → 行为 → 流式输出`，关掉后整段生成完一次性显示（配置项 `StreamOutput`）。
- **字号挡位与预览同步**：`小 95 / 标准 110 / 大 130 / 特大 155`。旧版拿 135 当标准，实测偏大；改版把原来那档「小」提成标准，预览面板与弹窗共用同一个 `PopupZoom`，改完当场能看出合不合适。
- **弹窗实例复用**：启动空闲时预热的那个窗口不再销毁，而是藏起来留用；之后关闭弹窗也是「隐藏」而非销毁，下次查询直接重置内容再用。实测「建窗+定位+显示」从 75~150ms 降到 **2~8ms**。嵌套查询（上一层还压着）照旧新建窗口，只有栈里最后一层才留用。


### 4.5 架构：单进程桌面应用，直连模型接口

一个进程干完所有事，没有自建服务端、没有本地守护进程、没有需要单独启动的数据库服务（SQLite 只是内嵌的一个文件）。

```
CaptureCoordinator（取词 → 查询 → 弹窗栈）
  └─ IQueryService 装饰器链
        DictionaryQueryService   本地词库命中即返回（≈1 ms）
          → CachedQueryService   MemoryCache + 取消在途请求
            → ChatQueryService   OpenAI 兼容 /chat/completions（SSE 流式）
```

- **提示词编排在本地**：`ChatQueryService.BuildSystemPrompt()` 拼「内置规则 + 回答语言 + 用户自定义提示词」，几十行字符串，没有中间层。
- **状态全在本机**：`config.json` 与运行数据（`history.db` 历史留 500 条、`dict\stardict.db` 词库、`logs\` 按天滚动、`uitest\` 自检图）同目录。绿色版跟着 exe 走，程序目录不可写时才退回 `%LocalAppData%\EntryLens`；安装版固定放 `%AppData%\EntryLens`——安装根目录会被覆盖安装清空，不能放里面。可用环境变量 `ENTRYLENS_DATA` 另行指定。卸载/删文件夹等于清理干净。不上传、不同步。
- **多服务商、Key 由用户持有**：`ProviderCatalog` 内置 16 家 OpenAI 兼容服务商（国外 7 家 + 国内 9 家）+ 自定义，界面只暴露「服务商 + 模型」，地址按厂商自动填；Key 按厂商分别存，留空回退该厂商的环境变量（如 `DEEPSEEK_API_KEY`）。各家在协议上的差异（`max_tokens` / `max_completion_tokens`、认不认 `thinking`）用「先按习惯发、被 400 顶回来改参数重发一次」处理，不维护差异表。

**为什么最终没有做服务端**（初期构想是 Python/FastAPI Agent，把 prompt 编排、缓存策略、SOP 知识、评测集放在服务端，与 WMS 业务 Agent 复用）：

1. 单用户的桌面工具，服务端只带来部署、鉴权、可用性和故障面，换不到任何体验收益；
2. Key 本来就在用户手里，没有「代管密钥 / 统一配额」的需求，服务端失去唯一不可替代的角色；
3. 缓存、词库、历史本质是本地数据，搬到远端只会更慢，还多一层隐私问题；
4. 真正需要「编排」的只有一段系统提示词和一次 HTTP 请求，包成服务是过度设计；
5. 「评测集」同理——离线标注集要维护题目、标注答案、再写跑分脚本，对一个解释类工具收益极低。**改为**：`CaptureStatsService` 埋点写日志（来源分布 / 成功率 / P95），够自己看趋势和定位问题，不再承诺跨软件命中率表。

**什么情况下才值得上服务端**（保留判断依据，也是被追问时的答案）：多端共享历史、团队共用密钥与配额、需要接私有知识库做 RAG/SOP 问答。这三条现在一条都不成立。


### 4.6 界面文案准则：面向用户、干练精简

设置页只有「标题 + 控件」，灰体说明是稀缺资源。**默认不写，只在用户会踩坑时才写**，且一句话说完。

- **写结果，不写实现**。说「会发生什么」，不说「怎么做到」。界面里不出现这些词：钩子、注册/注销、拦截器、渲染、流式、token、DPI、UIA、缓存键、Markdown 解析、进程隔离。这些只进 CHANGELOG、项目书和日志。
- **不解释常识，不复述标题**。标题已经说了「全屏时暂停」，灰字就不再重复全屏；开关一眼能懂的（如「回答边生成边显示」）直接不给灰字。
- **灰字只承担三件事**：副作用（原有功能会失效）、前提（要先在另一页做什么）、例外（某些程序不适用）。原理、架构、权衡一律不写。
- **说明默认收起，用标题旁的小问号展开**（`Views/Controls/HintMark`，0.11.9 起）：点「?」在下方弹一行灰字，点别处自动收起。这样「标题 + 控件」的节奏不被常驻灰字打断，少数需要解释的人点一下就有。
  - 收进问号的：操作建议（别用 Ctrl+C 这类常用键）、副作用（中键滚动会失效）、例外（全屏时暂停）。
  - 仍然直接写出来的只剩一种：不说就一定会丢数据或让功能静默失效。其余一律进问号。
- **解释性信息一律进小问号，正文只留一句结论**（1.2.0 起，词典页是示范）：体积、耗时、来源、替代操作这类「知道更好、不知道也能用」的内容全部塞进 `HintMark`，点「?」展开、点别处收起。判断标准是「删掉这句，用户会不会做错操作」——不会就进问号。反面例子：原来词典页那句「约 207 MB，解压后占 0.8 GB 磁盘；文件来自 GitHub，国内可能偏慢，失败了重试一次就好」占了四行，正文却只有「下载完成后自动启用」有用。
- **长度上限一行**（约 30 字），超了就说明这句话不该出现，或该拆成两个开关。
- **不替用户推结论，不做多此一举的解释**（1.2.1 起，作者反复提的一条）。用户已知的前提不必再往下推一步：状态行已经写「还未选择词库」，就不必再接一句「选好之前，查询一律走模型」——没词库当然走模型。同理不写「下载完成后自动启用」这种点下去必然发生的事，也不解释「关掉后会怎样」。
  - **判断标准**：这句话是在告诉用户他判断不了的事，还是在复述他自己就能看到的结果？后者删。
- **用词专业、干脆，不口语化**（1.2.1 起）。已定口径：

  | 不要 | 要 |
  |---|---|
  | 还没有选择词库 | 还未选择词库 |
  | 还没有历史记录 | 暂无历史记录 |
  | 还没有填写 API Key | 尚未填写 API Key |
  | 词库从哪来 | 词库来源 |

  同一件事只给一个数：词典下载体积统一说「约 207 MB」，不再另提「解压后占 0.8 GB」。删掉「就好」「就行」「其实」这类软化词。
- **不摆实现框架与工具名**（1.2.1 起）。界面里出现 WPF-UI、MdXaml、SQLite、某个 npm 包，对用户没有任何用处，只显得像技术演示。鸣谢只留给法律上必须写的第三方（且优先放 README / NOTICE），不进设置页。
- **不把「需要用户猜的安全余量」做成设置**（1.2.1 起，`回答最大长度` 因此删除）。凡是「设小了会静默截断、设大了只是多花钱」这类参数，默认取不限（请求里就不带该字段），把判断从用户头上拿走；工程上限留在服务端或代码常量里。
- **报错文案**：原因 + 下一步动作。原始状态码/JSON 只进日志，界面上最多放一个括号里的码值。
- **校验方式**：`--uitest` 截图逐页看一遍，任何一页出现「读起来像技术文档」的灰字，就删或改写。

改前 / 改后（0.11.5 实际执行的两处）：

| | 文案 |
|---|---|
| 改前 | 勾选的键会被 EntryLens 拦截，不再传给当前程序——这样才能保住你已经选中的文字。代价是这些键原本的用途会失效：中键的自动滚动和中键粘贴、侧键的前进与后退。 |
| 改后 | 这些键原有的功能会失效：中键滚动与粘贴、侧键前进后退。 |
| 改前 | 检测到全屏程序（游戏、全屏视频、演示）时，键盘快捷键与鼠标触发都暂时失效，按键完整还给该程序；退出全屏自动恢复。经常用 F11 全屏浏览网页的话建议关掉。 |
| 改后 | 全屏时快捷键暂时失效，按键交还给该程序。常用 F11 浏览网页就不必开。 |

---

## 5. 技术选型

| 模块 | 实际选型 | 与原立项的差异 |
|---|---|---|
| 框架 | .NET 8 + WPF | — |
| UIA 取词 | 自写 `UiaTextReader`（COM UIAutomation + CsWin32 生成接口） | 原计划 FlaUI.UIA3；为了少一个依赖、少一层封装改成直连（Chrome 懒加载重试也自己控） |
| Win32 互操作 | Microsoft.Windows.CsWin32 | — |
| 剪贴板取词 | 自写：SendInput Ctrl+C + 剪贴板序列号判定 + "忽略标记"防污染 | 原计划"快照还原"；实际按 STranslate 方案改成加标记，无竞态 |
| 全局热键 | NHotkey.Wpf | 原计划 SharpHook |
| 鼠标触发 | 自写 `GlobalMouseHookService`（独立 STA 线程 + 自带消息循环，支持吞键） | 原计划 MouseKeyHook；实测其 `Hook.GlobalEvents()` 把低级钩子装在调用线程，UI 一忙全系统输入卡顿，且无法拦截按键。0.11.3 自写替代，未做"拖选手势自动触发" |
| 托盘 | Hardcodet.NotifyIcon.Wpf | 原计划 H.NotifyIcon.Wpf |
| UI 控件 | WPF-UI (lepoco) 4.3 | — |
| Markdown 渲染 | MdXaml 1.27（Markdown→FlowDocument）+ 自写 Typora CSS 解析 | — |
| OCR | 微信 OCR（默认）/ RapidOCR（备选），统一 `ITextRecognizer` | 原计划四引擎；系统 OCR 与视觉模型实测不如微信 OCR，0.9.3 移除 |
| AI 抽象 | 自写 `IQueryService` + 装饰器链 | 原计划 Microsoft.Extensions.AI，为省一个重包自写等价接口 |
| 本地词典 | SQLite 读 ECDICT `stardict.db`；程序内置一键下载（MIT，可合法分发），只支持英文单词 | 原计划不含词库、不做下载器；1.2.0 起改为「一个来源、一个按钮」，1.2.1 去掉自选文件入口 |
| 打包更新 | Velopack 安装包（自动更新、增量下载）+ 绿色 zip 并存 | 内测阶段只有绿色包；1.1.1 起安装版为主 |

---

## 6. 功能清单（MVP → v1 → v2）

### MVP
- [x] 全局单快捷键（已换 NHotkey.Wpf，支持任意组合键 + 冲突检测）
- [x] L1 UIA 取词
- [x] L2 剪贴板探测（序号比对 + 忽略标记防污染，详见第 11 节修订）
- [x] 不抢焦点弹窗 + 多屏定位 + PerMonitorV2
- [x] 对接大模型 API，流式返回（默认 DeepSeek Flash，关思考模式）
- [x] 多服务商（1.1.4）：16 家 OpenAI 兼容接口 + 自定义，界面只选「服务商 + 模型」；Key 分厂商存；模型列表可从 `/models` 实时刷新

### v1
- [x] L3 截屏框选 + OCR（默认微信 OCR，可自选引擎，失败有明确原因反馈）
- [x] 本地词典拦截 — 当时是内置 161 条术语自动建库（`data\dict\stardict.db`），
      1.1.8 起改为用户自选 ECDICT `stardict.db`、默认关闭，程序不再附带词库
- [x] LRU 缓存（`CachedQueryService` 装饰器 + MemoryCache）+ 取消在途请求
- [x] 启动预建连（`SocketsHttpHandler` 连接池 + 启动预热请求）
- [ ] 追问会话状态（与「不抢焦点」冲突：输入必须拿焦点，优先级下调）
- [x] 识别文本可编辑（OCR 纠错后重查，编辑时临时撤销 NOACTIVATE）
- [x] 托盘 + 设置页（Hardcodet.NotifyIcon，关窗口即收托盘常驻）

### v1.5（本轮额外完成，原计划没有）
- [x] 弹窗可拖动（顶部把手，手动跟随光标 + GetDpiForWindow 换算）
- [x] 鼠标中键/侧键触发（自写钩子线程，250ms 防抖；这些键会被程序拦截，界面已写明代价）
- [x] 取词埋点统计（来源分布 / 成功率 / 取词与首字 P95），写日志供实测取数（0.9.3 移除界面面板，服务层保留）
- [x] DI 容器 + 业务流程抽离（`CaptureCoordinator`）
- [x] Fluent 界面（WPF-UI，主窗口与设置页换肤）
- [x] 结果弹窗重做：独立拖动区 + 编辑/复制/关闭按钮 + 右下角缩放把手（尺寸记忆）
- [x] Markdown 渲染（MdXaml）+ 流式去抖重排 + 复制答案（去 Markdown 记号）
- [x] 截图框选窗全透明（去遮罩，只保留十字光标 + 选区框）
- [x] `--uitest` UI 自检（把弹窗渲染成 PNG，自动检查透明窗命中、圆角、Markdown 排版）


### v2（按当前定位收敛后的待办）

- [ ] 多模态兜底（表格/公式/代码块直接投图给模型，跳过 OCR）
- [x] 未配 Key 的引导（1.0.0）：启动直接停在「模型」页 + 顶部引导卡（填好自动消失）；弹窗内的报错文案仍未带「打开设置」按钮
- [x] Velopack 打包 + 自动更新（1.1.3）—— 安装包、增量更新、卸载时清理自启项与 `%AppData%\EntryLens`；1.1.3 修掉「覆盖安装清空安装根目录 → 丢 Key 和历史」，数据移到 `%AppData%` 并自动搬家；绿色包保留
- [ ] 追问会话（同 v1 遗留：与「不抢焦点」冲突，优先级最低）

> 早期版本这里列的是「接入 WMS 业务 Agent（NL2SQL）」「评测集」，两者都基于「桌面端只是瘦客户端」的假设。现已明确为单机直连模型接口，这两项随假设一起删除。

---

## 7. 关键指标（设计目标）

| 指标 | 目标 | 测量方式 |
|---|---|---|
| 端到端 P95 延迟 | ≤ 0.5 s | 本地词典命中和 AI 流式分别测 |
| 首字延迟（AI 路径） | ≤ 0.4 s | 埋点计时 |
| 弹窗首帧 | ≤ 10 ms | 复用预热实例，计时「定位 + 显示」 |
| 剪贴板污染 | 0 条 | Win+V 历史无新增垃圾条目 |

> 不承诺跨软件取词命中率表，也不维护离线标注评测集（理由见 §4.5）。`CaptureStatsService` 埋点写入日志（来源分布 / 成功率 / P95），只用于自己排查趋势，不是对外指标。

---

## 8. 风险与对策

| 风险 | 对策 |
|---|---|
| UIA 跨进程调用卡死 | `ConnectionTimeout(500)` + 独立线程 |
| 混合 DPI 截屏错位 | 按屏幕分别换算坐标系 |
| 剪贴板污染 | 写「忽略标记」（`Clipboard Viewer Ignore` + `ExcludeClipboardContentFromMonitorProcessing`），不自建快照还原（有 TOCTOU 竞态） |
| 模型接口不可用 / 超时 | 本地词典先兜底；错误文案给「原因 + 下一步」，原始状态码只进日志 |
| Chromium 首查激活延迟 | 启动预热 + L2 剪贴板兜底 |
| OCR 识别错误 | 识别文本可编辑，人工纠正重查 |
| 提权窗口/密码框取不到 | 明确为设计边界，文档说明 |

---

## 9. 面试应对（必被追问的三题）

1. **管理员权限窗口为什么取不到？** → UIPI（User Interface Privilege Isolation）阻止低权限进程读取高权限窗口的 UIA。
2. **UIA 跨进程调用卡死怎么防？** → `IUIAutomation2::put_ConnectionTimeout` 设 500 ms 超时，调用放独立线程。
3. **多屏不同 DPI 下弹窗错位怎么排查？** → PerMonitorV2 清单 + 按 monitor 换算坐标系 + `GetDpiForMonitor`。

---

## 10. 里程碑

| 阶段 | 内容 | 产出 |
|---|---|---|
| M1 | 跑通 L1/L2 取词 + 弹窗 + 流式 | MVP 骨架 |
| M2 | L3 截屏 OCR + 本地词典 + 缓存 | v1 可日常用 |
| M3 | 打包分发（1.0.0 已完成） | 可对外分发 |

---

## 11. 取词框架修订（2026-12-04，参考 STranslate 后定稿）

框架定稿文档见 [EntryLens-取词框架.md](EntryLens-取词框架.md)。对照业界实现（STranslate，MIT）后，对本文两处做了修订：

| 原文 | 修订后 | 理由 |
|---|---|---|
| 4.2 热键 `RegisterHotKey` 作为唯一入口 | 划词主路径改 `WH_MOUSE_LL` 鼠标钩子 + 拖拽/双击手势识别；热键保留作 OCR 入口与显式触发（**该方案未落地，见下方回填**） | 划词工具本质是「鼠标选中后触发」，钩子天然贴合 |
| 6. L2「剪贴板快照还原」防污染 | 改「忽略标记」方案（`Clipboard Viewer Ignore` + `ExcludeClipboardContentFromMonitorProcessing`） | 快照还原有 TOCTOU 竞态，会覆盖用户中途复制；忽略标记零污染、无竞态、不丢用户数据 |

其余（三级降级、剪贴板作消歧器、UIA 优先 + 250ms 超时、PerMonitorV2、弹窗不抢焦点）均保持不变，并在框架文档中固化为可移用的源码底座。

> **0.11.x 回填（2026-12-06）**：上表第 1 行的「拖拽/双击手势自动触发」最终没有实现，触发方式固定为**全局热键 + 鼠标中键/侧键**两条。原因是自动弹窗要求钩子判定「用户刚划完词」，误触发代价高（选中即弹）；且它与「按键要吞掉、确保原程序选区不被破坏」共用同一套低级钩子，策略互相牵制。用钩子做低级输入、把「是否查询」交给用户显式按键，取舍更清楚。
> 框架文档里的 `WH_MOUSE_LL` 实现仍然有用——它以 `Services/GlobalMouseHookService` 的形式落地：独立 STA 线程 + 自带消息循环，回调里只取坐标、立刻 `CallNextHookEx`。

---

## 12. 运行诊断与配置（2026-12-04 落地）

> **时间线说明**：§12.1~12.12 是 0.9.x 期间的逐轮落地记录（含当时的踩坑与决策依据），**保持原样不再回填**。
> 0.9.4 之后的版本改动（一体化界面、历史、Typora 主题、交互修整）见 [CHANGELOG](../CHANGELOG.md)；
> 其中仍适用到现在的路径/命令，以 [交接文档](EntryLens-交接文档.md) 为准（早期记录里的 `TermQueryTool` 目录名已不存在）。

界面和功能往成熟产品靠，就必须有「出问题能自己查」的能力，不能靠用户描述猜。

### 12.1 日志

- 位置 `%LocalAppData%\EntryLens\logs\app-YYYYMMDD.log`，Serilog 按天滚动，保留 7 天，单文件 8MB 上限
- 启动即写诊断：配置（端点/文本模型/视觉模型）、图片识别方式、**系统 OCR 是否可用及识别语言**、API Key 是否就绪
- 全链路打点：取词每级命中结果与耗时、截图选区物理像素、OCR 预处理动作（反色/放大）、识别字数与疑似乱码、API 请求模型与首字延迟
- 入口：主界面「日志」按钮、托盘菜单「打开日志」

### 12.2 自检

`EntryLens.exe --selftest` 跑一遍「截图框选窗口可见性 → 截图 → OCR」，全程写日志后退出，不弹主窗口。
用途：用户报「按了没反应」时，一条命令就能区分是窗口没显示、截图失败、还是 OCR 没识别到。

### 12.3 设置页（全部写 `config.json`，保存即生效）

| 项 | 说明 |
|---|---|
| 接口地址 / API Key | OpenAI 兼容端点；Key 留空则回退环境变量 `DEEPSEEK_API_KEY` |
| 文本模型 | 默认 `deepseek-v4-flash` |
| 视觉模型 | 默认 `deepseek-v4-flash-vision-exp` |
| 图片识别方式 | 5 档可自选：微信 OCR（默认，中文最准、离线）/ RapidOCR（开源可分发）/ 系统 OCR（免依赖）/ 视觉模型（表格公式）/ 本地引擎优先 + 视觉兜底 |
| 最大 token | 解释类回答限长，加速首字 |
| 开机自启动 | 写 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`，值带 `--autostart` |
| 启动最小化 | 自启动拉起时只进托盘 |
| 测试连通 | 用当前输入的地址与 Key 打 `/models`，不保存也能验 |

### 12.4 截图链路的四个坑（都是实测踩出来的）

1. **不能 `WindowState="Maximized"`**：与手动尺寸冲突，透明窗口下可能整窗不可见——这是"按了没反应"的真正原因
2. **不要手算 DPI 缩放**：`(Left + dip.X) * scale` 会双重缩放；用 `PointToScreen` 交给 WPF，虚拟屏物理像素用 `GetSystemMetrics(76~79)`
3. **截图别用 `GetDC(0) + BitBlt`**：只对主屏 DC 有效，副屏负坐标会截错；用 `Graphics.CopyFromScreen`
4. **弹出瞬间的残留鼠标按下要丢弃**：否则会立刻自动框选、随即因"过小"结束，表现为一闪而过

### 12.5 图片识别引擎分流（2026-12-04 定稿并落地）

> **0.9.3 更新（见 12.12）**：系统 OCR、视觉模型、本地优先+视觉兜底三种方式已按用户反馈移除，
> 本节保留为设计演进记录；现行实现只剩微信 OCR + RapidOCR 两档，`ScreenOcrService` 已删除。

原版只有「系统 OCR / 视觉模型 / 系统优先+视觉兜底」三档。系统 OCR（`Windows.Media.Ocr`）对中文小字、深色主题、中英混排明显吃力，是本工具 L3 路径的主要质量瓶颈。参考 STranslate 后改成**引擎可自选**，抽象成统一接口：

```
ITextRecognizer
 ├─ WeChatOcrRecognizer   id=wechat   微信「截图识字」同款引擎（WeChatOCR.exe + mmmojo 管道）
 ├─ RapidOcrRecognizer    id=rapid    PaddleOCR ONNX 本地推理（det/cls 用 PP-OCRv5，rec 用 PP-OCRv4 中文模型）
 └─ ScreenOcrService      id=system   Windows.Media.Ocr（保留为免依赖兜底）
        ↑ 由 OcrEngineRegistry 统一登记 / 按质量排序 / 按 id 查找
        ↑ ImageTextService 只截一次图，按设置把同一张位图分给某个引擎或视觉模型
```

**5 档配置值**（`config.json` 的 `ImageRecognition`，枚举顺序即设置页下拉顺序）：

| 值 | 界面文案 | 说明 |
|---|---|---|
| `WeChatOcr`（默认） | 微信 OCR | 中文/中英混排最准，离线免安装微信；实测 1000×500 截图 ≈ 0.4s / 275 字 |
| `RapidOcr` | RapidOCR | Apache-2.0 可分发，质量接近微信；同样截图 ≈ 1.8s（首次含 0.4s 模型加载） |
| `SystemOcr` | 系统 OCR | 免分发二进制的兜底，中文小字差 |
| `VisionModel` | 视觉模型 | 直接投图给 `deepseek-v4-flash-vision-exp`，能看表格公式，联网计费 |
| `SystemOcrThenVision` | 本地优先 + 视觉兜底 | 按 微信 → Rapid → 系统 挑可用引擎，识别不到再转视觉模型 |

**几个设计点：**

1. **引擎不可用自动降级**：设置里选的引擎缺文件（`wco_data` 被删、rapid 模型缺失）时，`ImageTextService` 会降级到系统 OCR 并在日志写明原因，不会让「按了快捷键没反应」。
2. **失败提示带具体原因**：`OcrOutcome` 的通用 `Hint` + 引擎的 `StatusText` 一起弹到鼠标旁，用户不用翻日志就知道缺什么。
3. **配置一次性迁移**：老 `config.json` 没有 `ConfigVersion` 字段，首次启动会把 `SystemOcr` 迁移为 `WeChatOcr` 并写回版本号；之后以用户显式选择为准。
4. **启动诊断**逐个打各引擎可用性（设置页同一份状态也展示出来），`--selftest` 跑的就是当前选中引擎。

**踩过的坑（构建）：** 微信 OCR 的数据目录以 `None` 通配挂进项目（要随程序复制 `wco_data/`），而 MSBuild 的 `{CandidateAssemblyFiles}`（= `Content` + `None`）在搜索顺序里排在 `HintPath` 之前，`wco_data/WeChatOCR.exe` 会按名字抢到对 `WeChatOcr` 的引用，报 `MSB3246 PE image does not have metadata` + `CS0246`。解法：托管壳改用**文件路径形式**引用 `<Reference Include="..\libs\WeChatOcr.dll">`，不要写 `Include="WeChatOcr"` + `HintPath`。

**分发注意：** `wco_data` 是腾讯客户端里的 OCR 引擎（上游 `ZGGSONG/WeChatOcr` 标注「仅学习用途」），本项目按个人自用发布；若要公开分发，改用 RapidOCR 或把微信资源做成可选下载。

**发布体积：** 单文件 exe ≈ 94MB（自包含 .NET 8 + onnxruntime），另带 `wco_data/` 60MB、`models/` 23.5MB（RapidOCR v5 det/cls + 中文 rec），合计约 177MB。

### 12.6 系统 OCR 的先天短板与补救

`Windows.Media.Ocr` 对深色背景、12px 以下小字识别率差。落地两层补救：

- **预处理**：平均亮度 <110 则反色成白底黑字；宽高 ≤1600 则放大 2 倍。实测把"文 件 开 始 入 绘 设 计 布 局"修成"文件 开始 插入 绘图 设计 布局"
- **质量判定**：结果被切成大量单字 token（>65%）标为疑似乱码，弹窗顶部黄条提示，引导用户放大重框或改用视觉模型；文本不丢弃，仍可编辑重查

### 12.7 截图遮罩与结果弹窗重做（2026-12-04 第二轮）

用户反馈三件事：截图遮罩颜色影响判断、弹窗圆角/直角边框打架且关闭键与拖动区重叠、希望回答支持 Markdown。已全部重做。

#### 12.7.1 框选窗：去掉遮罩，只留十字光标

- 原实现是半透明黑遮罩（`#66000000`）+ 顶部提示条；重影/色偏会干扰用户判断选区下方颜色。
- 现在视觉上全透明（窗口背景 `#01000000`，alpha=1 肉眼不可见），不画任何遮罩，只保留 `Cursor="Cross"`；拖动时才显示蓝色选区框 + 尺寸提示。
- **关键坑（踩过）**：`AllowsTransparency=True` 的窗口是分层窗口，Windows 按**像素 alpha**做命中测试。背景用 `Transparent`（alpha=0）会**整窗鼠标穿透**——光标不变成十字、框选没反应、看起来"什么都没出现"；必须用 `#01000000`（alpha=1，肉眼同样不可见但可命中）。
- **自动化验证**：WPF 的 `VisualTreeHelper.HitTest` 只测进程内命中，测不出 OS 级穿透。`--uitest` 额外用 `WindowFromPoint` + `GetAncestor(GA_ROOT)` 与窗口 HWND 比对，日志 `OS命中HWND == 本窗HWND`、`可点击=true` 才算过。
- 顺手修了一个隐藏 bug：`SizeHint` 原来放在外层 `Grid` 里却用 `Canvas.SetLeft` 定位——附加属性对非 Canvas 子元素无效，尺寸提示会永远停在左上角；已把它挪进 `Canvas`。
- 顺手修了重复触发：框选窗打开期间再按快捷键，不再叠出第二个窗口（之前日志里一次连按会开 6 个分层窗），只把现有窗口激活。

#### 12.7.2 结果弹窗：重做拖动 / 缩放 / 顶栏

| 元素 | 旧 | 新 |
|---|---|---|
| 外壳 | 圆角 Border + 内部直角色块贴边，圆角处出现"双边框"错位 | 外层圆角壳（8px 外边距留给阴影），所有子元素都内缩，不贴圆角 |
| 拖动 | 顶栏整条 `Border` 吃 `MouseLeftButtonDown`，与右侧按钮事件重叠 | 左侧独立拖动区（只到按钮左侧），按钮在独立列，零重叠 |
| 按钮 | 编辑 / ✕ 两个 | 编辑 / 复制 / ✕ 三个，统一 hover 样式，独立热区 |
| 缩放 | 不可缩放 | 右下角斜纹把手（`Thumb`，不激活窗口也能拖），尺寸写入 `config.json` |
| 首帧 | 打开是空白，等首字 | 先显示「正在查询…」占位，首字到达即替换 |
| 字号 | 固定 | `Ctrl + 滚轮` 0.6x~2.0x 缩放回答（MdXaml 原生 Zoom） |

#### 12.7.3 Markdown 渲染（MdXaml）

- 依赖：`MdXaml 1.27.0`（MIT，WPF 专用，Markdown→FlowDocument，带表格/代码块/引用/任务列表）。
- 流式策略：原始 Markdown 先攒在 `StringBuilder`，**120ms 去抖**后整体重排一次（每个 token 都重建 FlowDocument 会闪烁 + CPU 抖动）；短回答可接受。
- 复制：优先复制渲染后的纯文本（`TextRange`），没有则退回原始 Markdown；按钮短暂显示「已复制」。
- 失败兜底：畸形 Markdown 解析异常时退回纯文本显示，绝不让弹窗崩。
- 坑：`MdXaml` 的 `MarkdownScrollViewer` 继承 `FlowDocumentScrollViewer`，**没有 `ScrollToEnd()`**，要自己从模板里找内部 `ScrollViewer` 再滚到底。

#### 12.7.4 `--uitest`：没有人工看屏也能验收 UI

`EntryLens.exe --uitest` 会：
1. 显示框选窗，日志输出 WPF 命中 + **OS 级命中**（`WindowFromPoint` 与本窗 HWND 比对，验证不穿透）；
2. 往窗口 Post 一组鼠标按下/移动/抬起消息，验证「按下 → 拖出选区 → Captured 事件」整条链路（日志 `捕获=true 区域=(300,300)-(800,600)`）；
3. 用样例 Markdown 流式灌进结果弹窗，渲染成 PNG（默认尺寸 + 大尺寸两张）；
4. 再渲染「识别失败」提示形态；
5. 图写到 `%LocalAppData%\EntryLens\uitest-popup-*.png`，然后退出。

预览图见 `docs/images/popup-default.png`、`popup-markdown.png`、`popup-notice.png`。

### 12.8 第三轮体验修复：复制、卡顿、字号、定位（2026-12-04 晚）

用户实测反馈四个问题，逐条定位并修复。

#### 12.8.1 复制失败 + 复制前卡 1 秒

日志里的真实异常：

```
System.Runtime.InteropServices.COMException (0x800401D0): OpenClipboard 失败 (CLIPBRD_E_CANT_OPEN)
   at System.Windows.Clipboard.Flush()
   at ResultPopupWindow.CopyBtn_Click(...)
```

- WPF 的 `Clipboard.SetText` 走 `OleSetClipboard + OleFlushClipboard`，Flush 会**再开一次剪贴板**；被输入法/剪贴板历史/微信等占用时就抛 `CLIPBRD_E_CANT_OPEN`。
- WPF 内部还在**调用线程（UI 线程）**上重试，最长约 1 秒 → 表现为"点复制先卡一下，然后失败"。
- 修复：新增 `Helpers/ClipboardWriter`，用纯 Win32（`OpenClipboard/EmptyClipboard/SetClipboardData(CF_UNICODETEXT)`）写剪贴板，**后台线程**执行、最多 6 次 ×120ms 重试；失败时用 `GetOpenClipboardWindow` 把占用进程名写进日志/提示。按钮全程显示「复制中… → 已复制/复制失败」。

#### 12.8.2 截图识别期间的轻微卡顿

- 原因：截屏（GDI+ `CopyFromScreen`）、PNG 编码、微信 OCR 首次拉起 `WeChatOCR.exe` 都在 **UI 线程**上同步执行（`await` 的是已完成任务时不会切线程）。
- 修复：截屏、PNG 编码、预处理（反色/放大）、微信引擎创建全部挪到 `Task.Run` 线程池；UI 线程只剩状态更新。
- 效果：识别链路（截图 → 微信 OCR → 出结果）期间 UI 不再有同步重活。

#### 12.8.3 弹窗字号整体 +1

标题/按钮 11→12，原文 12→13，提示 11→12，占位 12→13；按钮最小宽度同步放大。

**Markdown 正文字号**单独处理：MdXaml 的 `Compact` 样式把字号写死（正文 12、H1 16、H2 14、H3 13），改 `Viewer.FontSize` 无效，直接改 `Document.FontSize` 又会让标题失去层级。最终用 `FlowDocumentScrollViewer.Zoom` 整体缩放 **135%**（正文≈16，标题/表格/代码同比放大且保留层级）。注意 `Zoom` 单位是**百分比**（100=原大小，MinZoom 默认 80），写 `1.35` 会被夹成 80% 反而变小；Ctrl+滚轮在 80~200 之间调整。

#### 12.8.4 弹窗定位：朝屏幕中心展开并夹进工作区

期望效果：**鼠标在屏幕左上 → 弹窗出现在鼠标右下；右上 → 左下；左下 → 右上；右下 → 左上**，即始终朝屏幕中心方向展开，同时整窗不出屏。

实现（`ResultPopupWindow.ComputePlacement`，纯函数便于测试）：

1. 光标在屏幕左半区 → 窗口往右开；右半区 → 往左开（水平朝中心）；
2. 光标在上半区 → 往下开；下半区 → 往上开（垂直朝中心）；
3. 最后把整窗夹进工作区 `[work.left, work.right-w] × [work.top, work.bottom-h]`，保证顶栏按钮和最后一行都能看到。

**定位锚点不是"弹窗显示时的鼠标位置"**，而是：

- 快捷键/鼠标键触发查询：**按下那一刻**的光标位置（OCR 期间鼠标移动不影响）；
- 截图框选识别：**选区右下角**（弹窗贴着框选区域展开）。

否则 OCR 那几百毫秒里鼠标一动，弹窗就会跑到别处。编辑重查时保持弹窗原位，不重新定位。

示意图（`--uitest` 生成，`docs/images/placement.png`）：四个角上的橙色点=光标位置，蓝色框=弹窗实际展开位置。

`--uitest` 同时断言 6 个边缘场景（左上/上中/右上/左下/下中/右下）"整窗在屏内"，当前全部 `在屏内=true`。

**回归事故（已修）**：定位重构后发现"不管在哪截屏都出现在屏幕左上角"。根因是 `GetMonitorInfo` 的 `MONITORINFO.cbSize` 字段从未赋值——该 API 失败后结构体保持全 0，"工作区"变成 `(0,0,0,0)`，clamp 就把弹窗夹到 `(0,0)`。旧定位代码恰好把 0 工作区当成"光标位置"所以看起来正常。修复：调用前填 `cbSize = Marshal.SizeOf<MONITORINFO>()` 并检查返回值，失败时退回 WinForms `Screen.WorkingArea`；`--uitest` 现在会先打印**系统真实工作区**（本机 `(0,0)-(2560,1392) 来源=GetMonitorInfo`）再做断言。

### 12.9 产品化标识（EntryLens 0.9.0，2026-12-04）

- **产品名**：**EntryLens**（纯英文；"Entry"=任意词条，比"术语"范围大；"Lens"=透镜/洞察，与图标放大镜契合）。
- **作者/版权**：`ZNmer`（GitHub 账号 znmer 的展示写法），`© 2026 ZNmer`；真实姓名不写入，邮箱只放 README 反馈。
- **版本**：`0.9.0`（内测版）；日志启动横幅自动读取程序集版本。
- **exe/程序集名**：`EntryLens.exe`（`<AssemblyName>EntryLens</AssemblyName>`，工程名/命名空间同为 `EntryLens`）。
- **图标**：`EntryLens/Assets/`
  - `app.ico`：16/20/24/32/40/48/64/96/128/256 多尺寸
  - `app-16/24/32/48/64/128/256/512.png`：PNG 尺寸（README/文档用）
  - `app-source.png`：原始 1655×1655 透明底图（保留可重生成）
  - `app-preview-light/dark.png`：小尺寸可读性预览
- **接入方式**：csproj `<ApplicationIcon>` 给 exe 图标；`<Resource Include="Assets\app.ico">` + pack URI 给窗口 `Icon` 和托盘 `TaskbarIcon.Icon`（托盘从资源流 `new Icon(stream)` 加载，失败回退系统图标并写日志）。
- **开机自启迁移**：注册表值名从 `TermQueryTool` 改为 `EntryLens`；启动时自动清理旧值，避免升级后指向已删除的旧 exe。
- **验收**：`ExtractAssociatedIcon` 提取 exe 图标正常；`VersionInfo` = `0.9.0 / EntryLens / ZNmer / © 2026 ZNmer`；`Run` 项只剩 `EntryLens` 且路径正确。




### 12.10 0.9.1：结构规范化与内测发布（2026-12-04 深夜）

- **工程结构统一**：`TermQueryTool/` 目录、`TermQueryTool.csproj`、命名空间、XAML `x:Class` 全部改为 `EntryLens`；新增根目录 `EntryLens.sln`（VS 直接打开）。数据目录从 `%LocalAppData%\TermQueryTool` 改为 `%LocalAppData%\EntryLens`（日志/词库/统计/自检图随之迁移，旧数据不再读取）。
- **单实例**：`Local\EntryLens.SingleInstance` Mutex；第二实例通过 `FindWindow("EntryLens")` + 自定义消息 `EntryLens.ShowWindow` 唤醒已有窗口后退出。
- **首次运行引导**：主窗口顶部黄色横幅——没 Key 或所选 OCR 引擎不可用时显示，带「去设置」按钮；保存设置后自动刷新。
- **诊断日志导出**：`DiagnosticsService` 把最近日志 + 系统信息 + 脱敏配置（`ApiKey=***`）打包成桌面 `EntryLens-diag-*.zip`；入口在托盘菜单和设置页。
- **发布**：0.9.1 单文件 exe 94MB；内测 zip 139.7MB（含 wco_data/models，config 空 Key）；GitHub Release `v0.9.1` 已上传。
- **源码仓库不放 exe**：`publish/`、`dist/` 均 gitignore；下载入口统一走 Release / 群文件。

### 12.11 0.9.2：嵌套查询栈（2026-12-04）

需求：解释里遇到陌生词条时，能保留当前窗口、在其上层再开一个窗口继续查；点弹窗外只关闭最晚打开的那层，逐层关闭直到清空。

实现（`ResultPopupStack` + `CaptureCoordinator` 重构）：

- **每次查询新开弹窗**：不再复用单例窗口；弹窗逐个入栈，新窗口相对上一层级联偏移 +28/+30 DIP（并夹进屏幕工作区），旧窗口保留可见。
- **弹窗选区续查**：`RunAsync` 先读最上层弹窗的 `FlowDocument` 选区；有选中文本就直接作为查询词（不用再框选/复制），没有才走 UIA/剪贴板/截图 OCR 老链路。
- **逐层关闭**：只有最上层弹窗安装"点外部关闭"全局鼠标钩子；点外部 → 关闭最上层；关闭事件触发后，新的最上层自动接管钩子。每层标题栏 ✕ 只关自己那层。
- **流式安全**：弹窗被关掉后，`await foreach` 里检测 `IsClosed` 立即 `break`（会 dispose 枚举器，顺带中断 HTTP 读取），不会往已关闭窗口写内容。
- **验证**：`--uitest` 新增弹窗栈自检——叠 3 层（518/546/574 → 级联生效）、读取最上层选区、逐次点外部验证层数 3→2→1→0。

### 12.12 0.9.3：体验修复与设置扩充（2026-12-04 深夜）

本轮按用户试用反馈做四类改动（截图提示、Alt 热键、文案面向用户、识别方式收敛）+ 设置页扩充。

1. **截图阶段提示恢复**：全透明遮罩后没有任何视觉元素，用户不知道已进入截图识别。`ScreenCaptureWindow` 顶部常驻提示条：左「框选要识别的区域」+ 分隔线 + 右「松开鼠标识别 · 右键 / Esc 取消」；按下鼠标后副文案改为「松开鼠标即开始识别」。提示条 `IsHitTestVisible=False` 不挡框选，按光标所在显示器的 `WorkingArea` 居中定位（多屏跟随光标移动），窗口尺寸 0 时兜底 8px 边距。
2. **Alt 组合键修复**：WPF 在 Alt 按下时上报 `e.Key == Key.System`，真实键在 `e.SystemKey`。旧代码直接 `KeyInterop.VirtualKeyFromKey(e.Key)` 得到的是 Alt 本身/VK 0，因此永远捕获不到 Alt 组合键。修复：换出 `SystemKey`；修饰键优先 `Keyboard.Modifiers`，`Key.System` 事件强制补 Alt 位；换算逻辑抽成纯函数 `HotKeyCaptureLogic.TryCapture`，`--uitest` 直接断言 `Alt+Q → mods=1,vk=0x51`、`Ctrl+Shift+F8 → mods=6`、纯 Alt 被拒；同时验证 `Ctrl+Alt+Q` 能被 `RegisterHotKey` 注册。
3. **识别方式收敛**：实测微信 OCR 为唯一最优，删除「系统 OCR」「视觉模型」「本地优先+视觉兜底」三项及视觉模型整条链路（`ScreenOcrService`、`DeepSeekQueryService.RecognizeImageTextAsync`、`AppSettings.VisionModel`、设置页视觉模型输入框）。`ImageRecognitionMode` 保留旧枚举值仅用于反序列化，`AppSettings.Load()` 统一迁移为 `WeChatOcr` 并把配置版本升到 v2。`ImageTextService` 在所选引擎不可用时改为自动改用另一个本地引擎（不再回退系统 OCR）。
4. **文案面向用户**：删除主界面「取词统计」面板（UIA/剪贴板/OCR 命中率、P95、CSV 导出，原是项目书数据埋点）；删除模型名、`config.json`/`wco_data`/`models` 路径、环境变量、`AppSettings` 内部状态等灰字；识别失败提示改成短句（重试 / 重新框选 / 到设置换引擎 / 重新下载完整安装包）。取词埋点仍保留在 `CaptureStatsService` 用于日志与诊断。
5. **设置页扩充（用户可调内置默认值）**：
   - 回答语言（中文 / English）→ 系统提示词追加语言指令；
   - 自定义提示词（可选，追加到内置提示词之后）；
   - 弹窗文字大小（小 110 / 标准 135 / 大 160，写入 `PopupZoom`；`ResultPopupWindow` 读取，另支持 Ctrl+滚轮临时缩放）；
   - 保留原有：接口地址 / Key / 文本模型 / 最大长度 / 识别引擎 / 开机自启 / 托盘启动。
   - 缓存命名空间从 `ds:{model}` 改为包含模型+语言+自定义提示词，换任意一项都不会命中旧答案。
6. **主界面左上角图标**：WPF-UI `TitleBar.Header` 放 `Image(Assets/app.ico, 16px)` + `EntryLens` 文字（`TitleBar.Title` 只接受字符串，不能直接放图标）。
7. **验证**：`--selftest` 截图+微信 OCR 通过（本机 102 字）；`--uitest` 输出 `uitest-capture-hint.png`（2560x1440，提示条位于 (1104,20)）、`uitest-main.png`、`uitest-settings.png/bottom.png`，弹窗栈 3→2→1→0 仍通过；旧配置迁移实测 `SystemOcrThenVision → WeChatOcr`、版本 1→2、新增字段补齐。
8. **另一个 0.9.1 遗留 bug（本轮顺手修）**：`AutoStartService.LegacyValueName` 被误写成 `EntryLens`（与当前 `ValueName` 相同），`Apply(true)` 先写值、再执行"清理旧值"把它删掉，所以 0.9.1 起开机自启实际不生效（日志里能看到"已清理旧版开机自启动项：EntryLens"紧接着"已开启"）。改为 `TermQueryTool` 后自启恢复正常，`--uitest`/启动日志可验证 Run 项存在。
