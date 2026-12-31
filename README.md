# UniversalParser

[![.NET](https://img.shields.io/badge/.NET-10-512BD4)](https://dotnet.microsoft.com/)
[![Platform](https://img.shields.io/badge/platform-Windows%20x64-0078D6)](#系统要求)
[![Version](https://img.shields.io/badge/version-1.5.0-success)](#版本)
[![License](https://img.shields.io/badge/license-MIT-blue)](LICENSE)

只读的二进制结构解析工作台：把容器/分块型文件切成结构树，展示字段、Hex 与故障分析报告。
不做解码、播放、修复或语义校验。

*A read-only binary structure explorer for Windows: parse container/chunked files into a tree,
inspect fields and hex, and export a diagnostic report.*

<p align="center">
  <img src="docs/images/screenshot.png" alt="UniversalParser 界面截图" width="900">
</p>

## 特性

- **结构树与字段**：按格式规范切分，懒加载展开；原始字段名/原始值优先，短解释用括号或派生条目。
- **64 位 Hex**：按范围惰性读取，支持超大文件；报告 Hex 固定首尾各 128 KiB。
- **故障分析报告**：完整 Fields/Structure、诊断、探测信息；可导出原始范围。
- **诊断而非校验**：失败返回部分结果 + 诊断；诊断只针对格式本身，不检查跨块语义。
- **内嵌元数据**：EXIF、ID3v2、ICC、8BIM、JUMBF/C2PA、MPF；PNG/JPEG 共用 JUMBF 与 EXIF 解析。
- **多图 JPEG**：首尾相连的多个 JPEG 流，支持流间无关/填充字节并显式显示。
- **Wwise SoundBank**：BNK chunk 树、DIDX/DATA 媒体映射与内嵌 RIFF 复用、HIRC 对象头。
- **Wwise File Package**：PCK 语言/索引表与数据区，Bank 条目嵌套 BNK、Stream/External 条目嵌套 RIFF。
- **GIF**：平铺块节点、全局/局部色表、跨多个子块的图像数据（LZW 不解码）、常见扩展。
- **IVF**：DKIF 文件头 + 帧记录（12 字节帧头 + 压缩数据），帧数据不解码。
- **FSB5**：FMOD SoundBank 头、变长 sample header/extra chunks、名称表与样本数据范围。
- **MiniDump**：Windows MDMP 头、流目录与线程/模块/内存/异常/系统信息等常见流。
- **可配置读取上限**：`ParseLimits` 为唯一默认来源，可用 exe 旁 JSON 局部覆盖。

## 支持的格式

| 类别 | 格式 |
|---|---|
| 容器/分块 | ISOBMFF（含 Canon `CNCV`/`CNDM`/`CNTH`）、RIFF、BNK（Wwise SoundBank）、PCK（Wwise File Package）、IVF、EBML、FLV、ASF、Ogg、FLAC、CRI USM |
| 图像 | PNG / APNG、JPEG、GIF、PSD / PSB |
| 音频/媒体 | MIDI、MP3、FSB5（FMOD SoundBank） |
| 三维/资源 | FBX、Blender（无压缩） |
| 序列化 | Protocol Buffers、Minecraft NBT（无压缩） |
| 可执行映像 | PE/COFF（EXE / DLL）、`.rsrc` 资源目录 |
| 绘画工程 | CLIP STUDIO PAINT（`.clip`）、内嵌 SQLite 摘要 |
| 标记文本 | HTML / XML / SVG |
| 光盘导航 | Blu-ray BDMV（`MPLS`、`CLPI`） |
| 崩溃转储 | Windows MiniDump（MDMP） |
| 模型权重 | GGUF |
| 其他 | Raw（无结构回退） |

未知块不猜测：显示为显式 `Unparsed` 节点并保留原始范围。

## 系统要求

- Windows x64
- [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0)

发布物为 **framework-dependent 单文件**，不包含运行时；启用 `RollForward=LatestMajor`。

## 快速开始

1. 下载 `UniversalParser_1.5.0.exe`（可选 `universalparser.limits.example.json`）到同一目录。
2. 双击启动，打开文件后在左侧结构树选择节点，右侧查看字段与 Hex。

## 配置

exe 同目录的 `universalparser.limits.json` 可局部覆盖读取上限（只写需要覆盖的键）：

```json
{
  "maxStringBytes": 4194304,
  "maxBlobBytes": 268435456,
  "maxDataLines": 100000
}
```

缺失键用默认值；JSON 损坏时回退默认值并在状态栏提示。探测窗口与长时间读取的 512 KiB
阈值固定；树深度、节点数、解析时长不设限。

## 构建与测试

需要 .NET SDK 10（`global.json` 锁定 `10.0.202`，允许前滚到更新的特性带）。

```powershell
dotnet build UniversalParser.sln
dotnet test UniversalParser.sln
dotnet format UniversalParser.sln --verify-no-changes
```

当前状态：`dotnet build` 0 warning / 0 error；`dotnet test` **76 passed**
（`chpl` 6 + JPEG 容器 13 + Canon 1 + Blu-ray 8 + BNK 8 + PCK 5 + GIF 5 + IVF 5 + FSB5 5 + MDMP 5 + 探测 15）。

发布：

```powershell
dotnet publish src/UniversalParser.App/UniversalParser.App.csproj `
  -c Release -r win-x64 -p:SelfContained=false `
  -p:PublishSingleFile=true `
  -p:DebugType=None -p:DebugSymbols=false -o dist
Remove-Item dist/*.xml -Force
Rename-Item dist/UniversalParser.exe UniversalParser_1.5.0.exe
Copy-Item universalparser.limits.example.json dist/
```

## 项目结构

```text
src/UniversalParser.Core/   解析核心：只读 source、64 位 range、节点/字段/诊断、limits、
                            registry/probe、ParseSession、Hex/报告、树校验、统计
src/UniversalParser.App/    WinForms 前端：懒加载树、虚拟字段列表、64 位 Hex、统计/设置
src/UniversalParser.Tests/  框架与格式回归（仅内存构造样本）
docs/                       规范、状态与格式笔记；docs/archive/ 保存完整历史
fixtures/                   临时真实样本（验证后删除，自动化测试不依赖）
```

## 已知限制

- 不做 payload 解码、播放、转封装、文件修复与跨块语义校验。
- 不做字段搜索/过滤、JSON 报告、SHA-256、fuzz。
- 不猜无 schema 的 Protobuf/NBT 业务字段；Blender 与 NBT 仅支持无压缩。
- 不兼容旧版导出文本。

完整边界见 [`docs/01-open-issues.md`](docs/01-open-issues.md)。

## 文档

| 文件 | 作用 |
|---|---|
| [`docs/00-context-recovery.md`](docs/00-context-recovery.md) | 上下文恢复摘要 |
| [`docs/01-open-issues.md`](docs/01-open-issues.md) | 剩余限制、已接受风险、明确不做 |
| [`docs/02-product-decisions.md`](docs/02-product-decisions.md) | 当前生效规则（最高优先级） |
| [`docs/03-style-guide.md`](docs/03-style-guide.md) | 字段、命名、显示、导出风格 |
| [`docs/04-architecture.md`](docs/04-architecture.md) | 分层、契约、不变量、探测 |
| [`docs/05-implementation-history.md`](docs/05-implementation-history.md) | 阶段历史、格式覆盖矩阵 |
| [`docs/07-quality-checklist.md`](docs/07-quality-checklist.md) | 发布与验收检查表 |
| [`docs/08-format-notes.md`](docs/08-format-notes.md) | 格式来源、范围语义、已知坑 |
| [`docs/archive/`](docs/archive/) | 完整历史决策、格式笔记、发布记录 |

开发前先读 [`AGENTS.md`](AGENTS.md)。冲突优先级：用户最新指令 > `02` > `03` > `04` > 现有实现。

## 版本

| 版本 | 日期 | 内容 |
|---|---|---|
| 1.0.0 | 2026-11-18 | Phase 8 收尾；文档压缩/归档；单文件 framework-dependent 发布 |
| 1.0.1 | 2026-11-19 | issue#1 质量维护：文本规则统一、共享工具、`FrozenDictionary` |
| 1.1.0 | 2026-12-21 | PNG `caBX` JUMBF；MP3、CRI USM、GGUF、PE/COFF；移除“未解码”Note |
| 1.2.0 | 2026-12-21 | CLIP STUDIO PAINT；HTML/XML/SVG；关闭窗口直接退出 |
| 1.2.1 | 2026-12-23 | ISOBMFF Nero `chpl` 章节列表 |
| 1.3.0 | 2026-12-27 | JPEG 多流容器、`MPF`/`JP` APPn、共享 JUMBF/CBOR |
| 1.4.0 | 2026-12-29 | Blu-ray `MPLS`/`CLPI`；探测优先级重排；ID3 标签兜底 |
| 1.5.0 | 2027-01-01 | Canon `CNCV`/`CNDM`/`CNTH`（`CNDA` JPEG/EXIF 缩略图）；JPEG 多流间无关字节显式识别；Wwise SoundBank（BNK）解析（内嵌 RIFF、HIRC 对象头）；Wwise File Package（PCK）解析（嵌套 BNK/RIFF）；GIF 解析；IVF 解析；FSB5 解析；Windows MiniDump（MDMP）解析；文档压缩同步 |

## 许可证

本项目基于 [MIT License](LICENSE) 发布，Copyright (c) 2026 capacitor1。
