# UniversalParser

[![.NET](https://img.shields.io/badge/.NET-10-512BD4)](https://dotnet.microsoft.com/)
[![Platform](https://img.shields.io/badge/platform-Windows%20x64-0078D6)](#系统要求)
[![Version](https://img.shields.io/badge/version-1.4.0-success)](#版本)
[![Tests](https://img.shields.io/badge/tests-6%20passed-brightgreen)](#构建与测试)
[![License](https://img.shields.io/badge/license-MIT-blue)](LICENSE)

只读的二进制结构解析工作台：把容器/分块型文件切成结构树，展示字段、Hex 与解析报告。
面向**故障分析**，不做解码、播放或修复。

*A read-only binary structure explorer for Windows: parse container/chunked files into a
tree, inspect fields and hex, and export a diagnostic report.*


<p align="center">
  <img src="docs/images/screenshot.png" alt="UniversalParser 界面截图" width="900">
</p>


---

## 目录

- [特性](#特性)
- [支持的格式](#支持的格式)
- [系统要求](#系统要求)
- [快速开始](#快速开始)
- [配置](#配置)
- [构建与测试](#构建与测试)
- [项目结构](#项目结构)
- [设计原则](#设计原则)
- [已知限制与非目标](#已知限制与非目标)
- [文档](#文档)
- [版本](#版本)
- [许可证](#许可证)

---

## 特性

- **结构树浏览**：按官方规范切分容器/块，懒加载展开，字段列表虚拟化。
- **原始值优先**：先显示原始值与官方字段名，再给必要的人类可读解释。
- **64 位 Hex 视图**：按范围惰性读取，支持超大文件，不整块载入内存。
- **故障分析报告**：导出带偏移、字段与诊断的文本报告；Hex 固定首尾各 128 KiB。
- **诊断而非校验**：解析失败返回**部分结果 + 诊断**，不中断、不丢失已解析内容。
- **统计视图**：块数量、类型分布与大小汇总。
- **C2PA 溯源**：PNG `caBX` 与 JPEG `JP` 解析为 JUMBF box 树，并给出 CBOR 内容摘要。
- **多图容器**：首尾相连的多个 JPEG 流、MPF 多图索引与 JPEG XT 分段都能逐块查看。
- **可执行映像结构**：EXE/DLL 显示节表和 `.rsrc` 资源目录，节内容保持原始字节。
- **章节列表**：MP4 / M4B 的 Nero `chpl` 给出每章起始时间与标题。
- **可配置读取上限**：`ParseLimits` 为唯一默认来源，可用 exe 旁的 JSON 局部覆盖。

## 支持的格式

| 类别 | 格式 |
|---|---|
| 容器/分块 | ISOBMFF、RIFF、EBML、FLV、ASF、Ogg、FLAC、CRI USM（Sofdec2） |
| 图像 | PNG / APNG、JPEG、PSD / PSB |
| 音频/媒体 | MIDI、MP3（MPEG Audio Layer III） |
| 三维/资源 | FBX、Blender（无压缩） |
| 序列化 | Protocol Buffers、Minecraft NBT（无压缩） |
| 可执行映像 | PE/COFF（EXE / DLL）、`.rsrc` 资源目录 |
| 绘画工程 | CLIP STUDIO PAINT（`.clip`）、内嵌 SQLite 摘要 |
| 标记文本 | HTML / XML / SVG（标签即块，嵌套跟随标签） |
| 光盘导航 | Blu-ray BDMV（`MPLS` 播放列表、`CLPI` 剪辑信息） |
| 模型权重 | GGUF（GGML Universal File） |
| 其他 | Raw（无结构回退） |
| 内嵌元数据 | EXIF、ID3v2、ICC、8BIM、JUMBF / C2PA（PNG `caBX`、JPEG `JP`）、MPF（CIPA DC-007） |

未知块不会猜测：一律显示为显式 `Unparsed` 节点并保留 raw 前缀。

## 系统要求

- Windows x64
- [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0)

发布物为 **framework-dependent 单文件**，不包含运行时，需先安装上述运行时。
程序启用 `RollForward=LatestMajor`，安装更新主版本的 .NET 运行时时仍可启动。

## 快速开始

1. 从 [Releases](../../releases) 下载两个附件，放在同一目录：

   ```text
   UniversalParser_1.4.0.exe                 Windows x64，单文件，framework-dependent
   universalparser.limits.example.json       可选限制配置示例
   ```

2. 双击 `UniversalParser_1.4.0.exe` 启动。
3. 打开文件后，在左侧结构树中选择节点，右侧查看字段与 Hex。

## 配置

读取上限可通过 exe 同目录的 `universalparser.limits.json` 局部覆盖。把示例复制为正式文件名，
**只保留需要覆盖的键**：

```json
{
  "maxStringBytes": 4194304,
  "maxBlobBytes": 268435456,
  "maxDataLines": 100000
}
```

- 缺失的键使用内置默认值。
- JSON 损坏时回退默认值，并在状态栏提示。
- 探测窗口与长时间读取的 512 KiB 阈值固定，不可配置。
- 树深度、节点数、解析时长**不设限**。

## 构建与测试

需要 .NET SDK 10（`global.json` 锁定 `10.0.202`，允许前滚到更新的特性带）。

```powershell
dotnet build UniversalParser.sln
dotnet test UniversalParser.sln
dotnet format UniversalParser.sln --verify-no-changes
```

当前状态：`dotnet build` 0 warning / 0 error（含 `AnalysisLevel=latest-all`），
`dotnet test` **40 passed**（`chpl` 6 + JPEG 容器 11 + Blu-ray 8 + 探测 15）。

发布：

```powershell
dotnet publish src/UniversalParser.App/UniversalParser.App.csproj `
  -c Release -r win-x64 -p:SelfContained=false `
  -p:PublishSingleFile=true `
  -p:DebugType=None -p:DebugSymbols=false -o dist
Remove-Item dist/*.xml -Force
Copy-Item universalparser.limits.example.json dist/
```

## 项目结构

```text
src/
├─ UniversalParser.Core/     解析核心：只读 source、64 位 range、不可变节点、
│                            字段/诊断、ParseLimits、registry/probe、ParseSession、
│                            Hex/报告导出、树校验、统计
├─ UniversalParser.App/      WinForms 前端：树懒加载、虚拟字段列表、64 位 Hex、
│                            Statistics、Settings、菜单快捷键、PNG 树图标
└─ UniversalParser.Tests/    框架层与部分格式回归（仅使用内存构造样本）
docs/                        规范、状态与格式笔记；docs/archive/ 保存完整历史
fixtures/                    临时真实样本（验证后删除，自动化测试不依赖）
```

## 设计原则

1. **导出服务于故障分析**，不兼容旧版文本格式。
2. **节点长度计入 padding**，不应存在看不见的空洞；例外必须记录。
3. **RawData 惰性读取**，Hex 按范围读取，绝不整块加载。
4. **支持超大文件**：64 位 offset/length，Hex、列表、导出全部流式/分页。
5. **原始数据优先、官方命名优先**；尖括号只用于派生值、关键 Note 与解析器错误。
6. **只做原始解析**：不解码、校验、转封装 payload；不做播放器/查看器。
7. **GUI 全英文**；文件内容按原编码保留，不翻译。
8. **读取内存有界**：上限只来自 `ParseLimits`；结构规模不设限。

## 已知限制与非目标

- 暂不支持：字段搜索/过滤、JSON 报告、SHA-256 校验、fuzz。
- 不做 payload 解码、播放、转封装、文件修复与完整语义校验。
- 不猜测无 schema 的 protobuf / NBT 业务字段。
- 不兼容旧版导出文本。
- Blender 与 NBT 仅支持无压缩数据。

完整列表与已接受风险见 [`docs/01-open-issues.md`](docs/01-open-issues.md)。

## 文档

| 文件 | 作用 |
|---|---|
| [`docs/00-context-recovery.md`](docs/00-context-recovery.md) | 上下文丢失后的快速恢复 |
| [`docs/01-open-issues.md`](docs/01-open-issues.md) | 剩余限制、已接受风险、明确不做 |
| [`docs/02-product-decisions.md`](docs/02-product-decisions.md) | 决策登记表与当前生效规则（最高优先级） |
| [`docs/03-style-guide.md`](docs/03-style-guide.md) | 字段、命名、显示、导出风格 |
| [`docs/04-architecture.md`](docs/04-architecture.md) | 分层、契约、硬性不变量 |
| [`docs/05-implementation-history.md`](docs/05-implementation-history.md) | 阶段历史、格式覆盖矩阵 |
| [`docs/07-quality-checklist.md`](docs/07-quality-checklist.md) | 发布与验收检查表 |
| [`docs/08-format-notes.md`](docs/08-format-notes.md) | 各格式规范来源、范围语义、已知坑 |
| [`docs/archive/`](docs/archive/) | 完整决策、格式笔记与历史发布记录 |

参与开发前请先阅读 [`AGENTS.md`](AGENTS.md)。文档与实现冲突时，优先级为：

```text
用户最新明确指令
  > docs/02-product-decisions.md
  > docs/03-style-guide.md
  > docs/04-architecture.md
  > 现有实现
```

先改文档，再改代码；不要用旧实现“事实上”覆盖新决策。

## 版本

| 版本 | 日期 | 内容 |
|---|---|---|
| 1.0.0 | 2026-11-18 | Phase 8 收尾；文档压缩/归档；单文件 framework-dependent 发布到 `dist/` |
| 1.0.1 | 2026-11-19 | issue#1 代码质量维护：文本规则统一、共享工具、`FrozenDictionary`、Protobuf 预览；[GitHub Release](https://github.com/capacitor1/UniversalParser/releases/tag/v1.0.1) 已发布 |
| 1.1.0 | 2026-12-21 | PNG `caBX` C2PA/JUMBF 解析（box 树 + CBOR 摘要）；新增 MP3、CRI USM（Sofdec2）、GGUF 与 PE/COFF（EXE/DLL）原始解析；移除“数据未解码”类 Note，改为统一的 `<UnparsedLength>` / `<PayloadLength>` 说明；[GitHub Release](https://github.com/capacitor1/UniversalParser/releases/tag/v1.1.0) 已发布 |
| 1.2.0 | 2026-12-21 | 新增 CLIP STUDIO PAINT（`.clip`）与 HTML / XML / SVG 标记解析；关闭主窗口直接终止进程；[GitHub Release](https://github.com/capacitor1/UniversalParser/releases/tag/v1.2.0) 已发布 |
| 1.2.1 | 2026-12-23 | ISOBMFF 新增 Nero 章节列表 `chpl`（`moov/udta/chpl`）解析：版本 0/1、1 字节章节数、100 ns 起始时间与 UTF-8 标题；[GitHub Release](https://github.com/capacitor1/UniversalParser/releases/tag/v1.2.1) 已发布 |
| 1.3.0 | 2026-12-27 | JPEG 支持多 JPEG 流首尾相连（`Image[n]`）与 APPn 的 `MPF`（CIPA DC-007 多图索引）、`JP`（JPEG XT / JUMBF / C2PA）标识符；JUMBF 与 CBOR 解析与 PNG `caBX` 共用 |
| 1.4.0 | 2026-12-29 | 新增 Blu-ray 播放列表 `MPLS` 与剪辑信息 `CLPI` 原始解析（section 表、PlayItem/SubPath/STN、mark 表、CPI EP map）；探测优先级重排为判据强度分层、ISOBMFF 起始 box 集合扩充、MP3 帧链校验加严；合法 `ID3v2` 无音频帧时只解析标签 |

## 许可证

本项目基于 [MIT License](LICENSE) 发布，Copyright (c) 2026 capacitor1。
