# Third-Party Notices

EntryLens 使用以下第三方组件 / 资源。各组件版权归其作者所有，使用遵循其各自许可证。
本项目自身代码以 [MIT](LICENSE) 发布，**不覆盖**下表中标注为第三方的资源；特别是
`libs/WeChatOcr.dll` 与 `wco_data/` 不属于 MIT 许可范围，详见下表说明。

## NuGet 包（均为 MIT 或 Apache-2.0）

| 包 | 版本 | 用途 | 许可证 |
|---|---|---|---|
| WPF-UI | 4.3.0 | Fluent 界面控件与主题 | MIT |
| Hardcodet.NotifyIcon.Wpf | 2.0.1 | 系统托盘 | MIT |
| NHotkey.Wpf | 4.0.0 | 全局热键 | MIT |
| CommunityToolkit.Mvvm | 8.4.2 | MVVM 源生成器 | MIT |
| Microsoft.Extensions.DependencyInjection | 8.0.1 | DI 容器 | MIT |
| Microsoft.Extensions.Caching.Memory | 8.0.1 | 查询缓存 | MIT |
| Microsoft.Data.Sqlite | 8.0.10 | 本地词典（SQLite） | MIT |
| Serilog.Extensions.Logging / Serilog.Sinks.File | 8.0.0 / 5.0.0 | 结构化日志 | Apache-2.0 |
| Microsoft.Windows.CsWin32 | 0.3.183 | Win32 P/Invoke 源生成器 | MIT |
| System.Drawing.Common | 8.0.10 | 截图 / 图标 | MIT |
| MdXaml | 1.27.0 | Markdown → FlowDocument 渲染 | MIT |
| AvalonEdit（MdXaml 依赖） | — | 代码块编辑器 | MIT |
| RapidOcrNet | 4.2.0 | PaddleOCR ONNX 本地推理 | Apache-2.0 |
| Velopack | 1.2.161 | 安装包与自动更新（`Update.exe` 随安装版分发） | MIT |
| Google.Protobuf | 3.29.3 | 微信 OCR 托管壳依赖 | BSD-3-Clause |
| Newtonsoft.Json | 13.0.3 | 微信 OCR 托管壳依赖 | MIT |

## 资源与二进制

| 资源 | 来源 | 许可与说明 |
|---|---|---|
| `libs/WeChatOcr.dll` | [ZGGSONG/WeChatOcr](https://github.com/ZGGSONG/WeChatOcr) | 微信 OCR 托管壳。上游标注“仅学习用途 / for learning purposes only”，**不适用本项目的 MIT 许可** |
| `wco_data/`（发布包内） | 腾讯微信客户端（经上述项目整理） | `WeChatOCR.exe` + `mmmojo_64.dll` + 模型，约 60MB。版权归腾讯公司所有，本项目按原样随包分发、不主张权利、不提供担保；权利人提出异议即移除 |
| `models/zh/ch_PP-OCRv4_rec_infer.onnx`、`ppocr_keys_v1.txt` | [PaddleOCR](https://github.com/PaddlePaddle/PaddleOCR) | 中文识别模型，Apache-2.0 |
| `EntryLens/Assets/app*.png`、`app.ico` | 本项目作者 | 图标素材 |

## 说明

- 微信 OCR 引擎让「截屏识字」完全本地离线，不上传图片；它是默认引擎，可在设置里切换到 RapidOCR。
- 该引擎依赖从微信客户端提取的二进制，存在与微信版本相关的兼容风险。若无法启动，程序会自动回退到 RapidOCR，并在设置页给出提示。
- 如果你 fork 或再分发本项目，请自行评估这部分二进制的合规性；不想要它时删掉 `libs/WeChatOcr.dll` 与 `wco_data/` 即可（代码会在引擎缺失时自动只用 RapidOCR）。

## 参考项目

设计与实现思路参考了 [STranslate](https://github.com/STranslate/STranslate)（MIT）：
三级取词降级、剪贴板“忽略标记”防污染、微信 OCR 数据布局等。
