# Third-Party Notices

EntryLens 使用以下第三方组件 / 资源。各组件版权归其作者所有，使用遵循其各自许可证。

## NuGet 包

| 包 | 版本 | 用途 |
|---|---|---|
| WPF-UI | 4.3.0 | Fluent 界面控件与主题 |
| Hardcodet.NotifyIcon.Wpf | 2.0.1 | 系统托盘 |
| NHotkey.Wpf | 4.0.0 | 全局热键 |
| MouseKeyHook | 5.7.1 | 鼠标中键/侧键触发 |
| CommunityToolkit.Mvvm | 8.4.2 | MVVM 源生成器 |
| Microsoft.Extensions.DependencyInjection | 8.0.1 | DI 容器 |
| Microsoft.Extensions.Caching.Memory | 8.0.1 | LRU 查询缓存 |
| Microsoft.Data.Sqlite | 8.0.10 | 本地词典（SQLite） |
| Serilog.Extensions.Logging / Serilog.Sinks.File | 8.0.0 / 5.0.0 | 结构化日志 |
| Microsoft.Windows.CsWin32 | 0.3.183 | Win32 P/Invoke 源生成器 |
| System.Drawing.Common | 8.0.10 | 截图 / 图标 |
| MdXaml | 1.27.0 | Markdown → FlowDocument 渲染 |
| RapidOcrNet | 4.2.0 | PaddleOCR ONNX 本地推理（Apache-2.0 生态） |
| Google.Protobuf | 3.29.3 | 微信 OCR 托管壳依赖 |
| Newtonsoft.Json | 13.0.3 | 微信 OCR 托管壳依赖 |

许可证以各包 NuGet 页面/仓库声明为准。

## 资源与二进制

| 资源 | 来源 | 说明 |
|---|---|---|
| `libs/WeChatOcr.dll` | [ZGGSONG/WeChatOcr](https://github.com/ZGGSONG/WeChatOcr)（由 STranslate 内置插件提取） | 微信 OCR 托管壳，标注"仅学习用途"；**不要公开分发** |
| `assets/wco_data/` | 腾讯微信客户端（经 STranslate 插件内置） | WeChatOCR.exe + mmmojo + 模型，约 60MB；**不进仓库、不公开分发**，仅本地内测使用 |
| `TermQueryTool/models/zh/ch_PP-OCRv4_rec_infer.onnx`、`ppocr_keys_v1.txt` | [PaddleOCR](https://github.com/PaddlePaddle/PaddleOCR) | 中文识别模型，Apache-2.0 |
| `TermQueryTool/assets/app*.png` / `app.ico` | 本项目作者提供 | 图标素材 |

## 参考项目

设计与实现思路参考了 [STranslate](https://github.com/ZGGSONG/STranslate)（MIT）：
三级取词降级、剪贴板"忽略标记"防污染、微信 OCR 数据布局等。
