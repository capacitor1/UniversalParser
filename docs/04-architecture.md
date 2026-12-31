# 04 — 架构

> 只定义结构、职责与硬性不变量；字段级实现见代码。适用于 v1.5.0。

## 1. 分层

```text
UniversalParser.Core/
  Binary/     只读随机访问源、缓冲、端序读取
  Model/      Range、Node、Result、Field、Diagnostic、Limits
  Parsing/    Parser 契约、Context、Registry、Session、Progress
  Formats/    IsoBmff Pe Clip Markup Riff Bnk Pck Ebml Flv Asf Fbx Png Jpeg Gif Mdmp Ivf Fsb5 Midi Psd Ogg Flac Mp3 Cri Gguf Blend Protobuf Nbt Raw Embedded
  Export/     Forensic report writer
  Statistics/ 不依赖 WinForms 的统计快照
  Validation/ 树不变量校验

UniversalParser.App/     WinForms GUI、Hex、虚拟字段列表、进度/取消
UniversalParser.Tests/   Core 与格式回归测试
```

`Core` 不引用 WinForms；`App` 只消费 `Core` 的结果与 source；`Tests` 可直接构造内存 source。

共享基础：`TextEncodings`/`TextDecoding`/`TextEscaping` 统一编码、转义与文本显示；
`IBoundedReader` + `BoundedReaderExtensions` 统一有界读取；`HexFormatting`/`RawIdentifier` 统一格式；
`Formats/Embedded/JumbfParser`/`JumbfFormatting`/`CborSummary` 由 PNG `caBX` 与 JPEG `JP` 共用；
`ExifParser` 由 JPEG APP1、PNG `eXIf`、PSD 与 Canon `CNDA` 缩略图共用；
BNK `DATA` 媒体条目通过 `RiffDocumentParser` 的有界入口复用 RIFF/RIFX/RF64/BW64 解析；
PCK 的 Bank/Stream/External 条目通过 `BnkDocumentParser`/`RiffDocumentParser` 的有界入口嵌套解析。

## 2. 核心抽象

### 2.1 源与范围

- `IRandomAccessSource`：64 位 `Length`，按 `offset + buffer` 读取，不暴露可变 `Position`，
  线程安全、可释放。实现：`FileSource`、`MemorySource`、`BufferedReadSource`、
  `ParseCheckpointSource`（取消检查视图）。所有读取检查边界，不返回超过请求的数据。
- `SourceRange`：64 位半开区间 `[Offset, Offset + Length)`，`checked` 计算 `End`；派生
  `Contains`/`Overlaps`/`IsEmpty`；节点范围不越出 source。

### 2.2 节点、字段、结果、诊断

- `FormatNode`：`Name`、`Kind`（Container/Leaf/Raw/Synthetic/Padding/Ignored/Unparsed）、
  `Range`、可选 `PayloadRange`、不可变 `Children`、可选 `FormatId`/`StableId`；
  子节点在父范围内、兄弟按 offset 排序不重叠、未覆盖区间显式表示；不把 `[truncated]` 拼进 `Name`。
- `Field`：`Key`（官方原始名或尖括号派生名）、`Value`、`Kind`（Raw/Derived/Note/Warning/Error）、
  可选 `RawValue`/`Range`/`Unit`/`Encoding`；`Raw` 字段 `Key` 不允许尖括号；原始值不因解释丢失。
- `NodeParseResult`：`Title`、`Range`、`Fields`、`Diagnostics`、可选 `RawRange`（默认等于 `Range`）、
  可选 `Subtree`；不包含 `Stream RawData`，GUI 用 `source + result.RawRange` 取 Hex。
- `Diagnostic`：`Severity`（Note/Warning/Error）、稳定英文 `Code`、英文短句 `Message`、
  可选 `Range`/`Detail`；解析失败是诊断不是异常文本；诊断只针对格式本身（D-028）。

### 2.3 限制

`ParseLimits` 只约束单次读取内存（D-008、D-032）：

| 键 | 默认 | 约束 |
|---|---:|---|
| `MaxStringBytes` | 4 MiB | 单个字符串 |
| `MaxBlobBytes` | 256 MiB | 单个 Blob / 解压输出 |
| `MaxDataLines` | 100,000 | 表格/记录循环 |

- `ParseLimits.Default` 是唯一内置来源；`ParseLimitsConfiguration` 从 exe 旁
  `universalparser.limits.json` 读取局部覆盖；解析器只通过 `ParseContext.Limits` 使用。
- 树深度、每节点子数、总节点数、解析时长无软件级上限；不得另建格式私有软上限（D-048）。
- 探测/长时间读取进度阈值固定 512 KiB，不属于 `ParseLimits`（D-037）。
- 触发限制只截断当前字符串/Blob/表格并产生 `LIMIT_STRING`/`LIMIT_BLOB`/`LIMIT_RECORDS`；
  导出无总字节限制（D-034）。

### 2.4 取消与进度

- `ParseContext` 提供取消检查、进度报告与 `ParseCheckpointSource`；不持有时间预算。
- `ParseCheckpointSource` 每次读取前检查取消；用户取消抛 `OperationCanceledException`；
  部分结果由上层丢弃，不伪装成格式错误。
- 单节点用 `ParseContext.CreateFieldList` 注册字段收集器；失败时取回部分字段。
- 进度阶段：`Detecting format` → `Parsing` → `Done`；`ReportProgress(stage, processed, total)`
  合并到 100 ms 一次，最终位置必达；嵌套递归不得让进度倒退；GUI 首个真实进度前用 Marquee。

## 3. Parser 契约

每个格式 parser 提供 `Id`、`DisplayName`、`ProbePriority` + `Probe`（`NoMatch`/`Weak`/`Strong`）、
`Parse`、`ParseNode`。

- parser 不持有 GUI 控件、不弹窗、不直接写文件、不依赖 `FileStream.Position`。
- 所有循环检查取消；单次读取受 `ParseLimits` 内存限制。
- 解析失败返回部分结果 + 诊断；不伪造 RawData。

## 4. 注册与探测

注册表是显式列表：`Asf`、`Fbx`、`Blend`、`Png`、`Gif`、`Mdmp`、`Ivf`、`Fsb5`、`Clip`、`Mpls`、`Clpi`、`Pck`、`Bnk`、`Gguf`、`Ebml`、`Riff`、
`Ogg`、`Flac`、`Psd`、`Midi`、`CriUsm`、`Pe`、`Jpeg`、`Flv`、`IsoBmff`、`Mp3`、`Markup`、
`Nbt`、`Protobuf`、`Raw`（兜底，唯一）。

### 4.1 判定流程

`ParserRegistry.Detect` 在构造时计算一次 `Registry.ProbeOrder`（按 `ProbePriority` 降序）：

```text
按优先级逐项 Probe
  ├─ 任一 Strong → 立即返回该 parser
  ├─ 记录第一个 Weak（最高优先级 Weak）
  └─ 全部 NoMatch → 用 Weak；仍没有 → Raw
```

**`Strong` 永远压过 `Weak`，与数字无关；`ProbePriority` 只决定探测顺序与同置信度并列。**
`Weak` 只用于：签名残缺、纯 DOS 映像（只有 `MZ`）、D-058 的合法 ID3 标签兜底、残缺或字段非法的 `BKHD`/`AKPK`/IVF/FSB5/MDMP 头、残缺的 GIF 签名。

### 4.2 优先级刻度（D-057）

数字是分层刻度 + 10 点间隔；层内可微调，跨层不得随意插入。

| 层 | 区间 | 判据 | 成员（高→低） |
|---|---|---|---|
| 0 固定长签名 | 1000–990 | ≥8 字节、多字段校验，判定与后续无关 | `Asf` 1000、`Fbx` 990 |
| 1 复合签名/8 字节魔数 | 980–940 | 魔数 + 头部字段，读取量恒定 | `Blend` 980、`Png` 970、`Gif` 965、`Mdmp` 963、`Ivf` 962、`Clip` 960、`Fsb5` 958、`Pck` 955、`Mpls` 950、`Bnk` 945、`Clpi` 940 |
| 2 4 字节精确 magic | 930–870 | 定长魔数，不读后续 | `Gguf` 930、`Ebml` 920、`Riff` 910、`Ogg` 900、`Flac` 890、`Psd` 880、`Midi` 870 |
| 3 短签名 + 二次确认 | 860–830 | 2–3 字节魔数或跳偏移确认 | `CriUsm` 860、`Pe` 850、`Jpeg` 840、`Flv` 830 |
| 4 容器结构行走 | 700–690 | 必须走 box/帧链 | `IsoBmff` 700、`Mp3` 690 |
| 5 文本启发 | 600 | 读 4 KiB 文本猜方言 | `Markup` 600 |
| 6 无 magic 结构推断 | 500–490 | 全窗口按规范走完，最易误判 | `Nbt` 500、`Protobuf` 490 |
| — | `int.MinValue` | 兜底不探测 | `Raw` |

- 同层并存用注册顺序；跨层间隔 ≥10。
- `Nbt`(500) > `Protobuf`(490)：首字节 `0x0A` 同时满足，NBT 结构约束更强。
- `IsoBmff`：前 8 个 box 内出现 `ftyp`/`styp`/`sidx`/`ssix`/`prft`/`emsg`/`moov`/`moof`/`mvex`/
  `mfra`/`meta`/`mdat` 即 `Strong`；`free`/`skip`/`wide`/`pnot` 只跳过不算命中。
- `Mp3`：连续 3 个版本/层/采样率一致的帧头；合法 `ID3v2` 无帧链时 `Weak` 只解析标签，
  标签后非音频区间为 `<trailing data>`；签名非法 `ID3` 仍 `NoMatch`。
- `Bnk`：偏移 0 为 `BKHD`，声明大小 ≥ 20、版本非 0 且不越界时 `Strong`；头截断、尺寸过小、
  版本 0 或声明越界为 `Weak`。
- `Pck`：偏移 0 为 `AKPK`，头大小与语言/Bank/Stream/可选 External 表大小一致、版本为 1 且不越界时
  `Strong`；头截断、表大小不一致、版本非 1 或声明越界为 `Weak`。
- `Gif`：完整 `GIF87a`/`GIF89a` 6 字节签名即 `Strong`；仅匹配签名前缀为 `Weak`，其他 `GIFxx` 不匹配。
- `Ivf`：`DKIF` 签名 + 版本 0 + `headerLength` ≥ 32 且不超过文件时为 `Strong`；前缀残缺、头截断、
  版本非 0 或 `headerLength` 非法为 `Weak`。
- `Fsb5`：`FSB5` 签名 + 版本 0/1 + 各 section 大小之和等于文件大小时为 `Strong`；前缀残缺、
  头截断、版本非法或 section 总大小不匹配为 `Weak`。
- `Mdmp`：`MDMP` 签名 + 版本低 16 位 `0xA793` + 流目录在文件内时为 `Strong`；前缀残缺、头截断、
  版本不符或流目录越界为 `Weak`。
- `Markup`：文本格式不得压过二进制签名；方言由扩展名与首个标签判定。
- 探测只读有限 header、不建树、失败不抛异常；探测结果（parser/置信度/优先级/证据文本）
  写入报告 Summary；GUI 根节点显示 `Detected format` 与 `Probe confidence`。

## 5. 范围与覆盖不变量

- 默认严格覆盖：`parent.Range = union(children.Range, explicit gaps)`；padding 计入范围；
  未解析区间为 `Unparsed`/`Padding`/`Trailing` 节点或叶子里的派生长度条目；截断节点范围是实际
  可读范围并有诊断。
- 已知内容按设计不解码只保留派生长度条目（D-045）；真正未知的块/类型/尾部才同时给 Note。
- 特殊非严格块式格式的框架数据必须显式表示并在 `08` 记录（FBX footer、AVI `LIST:movi`、
  EBML block、Canon CNTH 尾部）；不允许静默跳过。
- `NodeTreeValidator` 校验范围、排序、重叠、payload 覆盖、`ParseNode` 返回范围；测试必须开启。

## 6. 错误与截断

| 层级 | 责任 |
|---|---|
| Source | 读取/边界，不解释格式 |
| Reader | 长度、端序、字符串上限 |
| Format parser | 解释结构，生成节点/诊断 |
| Orchestrator | 捕获未处理异常，生成 ParseError |
| GUI | 只展示，不修复数据 |

规则：探测失败 → Raw 兜底；树构建损坏 → 部分树 + 合成节点 + 诊断；单节点失败 → 真实范围 +
尽量保留字段 + 错误诊断；顶层未捕获异常 → 错误结果 + 诊断；异常文本永不进 RawData；
GUI 不在异常后保留旧结果。

## 7. 大文件与 GUI

- 64 位 offset/length，不整文件读入；顺序格式用缓冲 source，随机格式用随机读；大 payload 只记录范围。
- EBML/JPEG/FBX/FLV 建树使用固定 16 MiB 前向窗口（<1 MiB 不启用），在 document parser 的
  `using` 生命周期内释放，不跨文件缓存（D-031）。
- GUI 只保存：当前 source、parser、根节点、选中节点、结果、`CancellationTokenSource`；
  不保存共享 `FileStream`、parser 内部 `Position` 或旧结果引用。
- 打开文件：取消旧解析 → 释放旧 source → 清空结果/树/列表/Hex → 创建新 source → 探测 → 异步解析。
  关闭文件：取消 → 释放 source/结果 → 清空树/列表/Hex/缓存 → 重置 UI。
- 解析/导出在后台；UI 更新走 `Progress`/`InvokeAsync`；禁止 `Application.DoEvents()` 与关闭
  跨线程检查；取消是协作式的；关闭时取消所有任务。
- 树只在展开时创建子节点；`Expand All` 每 200 节点让出 UI；字段列表只创建可见行；
  Hex 只渲染可见行（`Int128` 滚动映射保证最后一行可达）；节点结果缓存 128 项。
- 统计在 Core（`StatisticsSnapshot`）迭代遍历、`O(depth)` 内存；`Largest nodes` 按 `NodeKind`
  各保留前 200 候选；视图设置进程内不落盘；树图标与菜单快捷键映射见 D-027。
- 根节点字段由 `MainForm.BuildRootFields` 生成，固定六项（D-025）。

## 8. 导出架构

- 输入：source、根节点、选中节点、结果、诊断、limits、parser 信息；输出 UTF-8 纯文本，
  流式写、转义、可取消、有进度。
- `ForensicReportWriter` 无总字节预算；Fields/Structure 完整；Hex `<=256 KiB` 完整，超出时首
  128 KiB + 尾 128 KiB 并输出 `[Hex truncated]` 提示 `Export Raw`；返回 `ReportWriteResult`。
- 结构迭代器只保留每个祖先一个 continuation；`RawRangeWriter` 流式复制完整范围，不接收
  `ParseLimits`，不因大小拒绝。
- Hex 行渲染只覆盖节点实际剩余字节，不读下一节点；GUI 与报告传节点范围长度。

## 9. 依赖方向

```text
App → Core；Tests → Core；Core → BCL only；Formats → Core；Export → Core
```

禁止：`Core → WinForms`、`Format → UI`、`GUI → 直接读文件`、`Export → parser 内部流`。
