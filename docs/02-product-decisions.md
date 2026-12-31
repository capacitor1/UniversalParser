# 02 — 产品决策记录

> 适用于 v1.5.0。本文件只保留当前生效规则；完整历史理由与验收见
> `archive/02-product-decisions-full.md`。两者冲突时以本文件为准。

## 1. 决策索引

- **核心边界**：D-001 导出不兼容旧版文本，报告服务故障分析；D-002 padding 计入节点长度，
  禁止看不见的空洞；D-003 RawData 惰性读取；D-004 超大文件 64 位 offset/length；
  D-005 原始数据与官方命名优先；D-006 只做原始解析，不做 payload 解码/播放/校验；
  D-007 GUI 全英文、文件内容按原编码保留；D-008 `ParseLimits` 是唯一读取内存限制来源，
  可 JSON 局部覆盖。
- **格式与显示**：D-009 ASF Data Packets 不按 GUID object 展开；D-010 FBX 数组不解压；
  D-011 仅允许小体量简单压缩元数据/文本有界解码（PNG `iCCP`/`zTXt`/压缩 `iTXt`）；
  D-012 保持旧版视觉，用懒加载/虚拟化重做性能路径；D-013 节点标题与树名分离、身份字段不重复；
  D-014 格式显示名用全称；D-015 加载/解析/导出进度持续反馈；D-016 AVI `LIST:movi` 整体不展开；
  D-017 已知但未实现区域用 `<Note>` 标注；D-018 内嵌 EXIF/ID3v2 完整解析；
  D-019 ISOBMFF 补齐 ASC/SPS/PPS/FLAC/fdel/alis；D-020 零填充/未完成下载安全终止；
  D-021 GUI 复制、Hex 选区与 Statistics；D-022 明确不做的功能边界；
  D-023 JPEG APPn 按 Identifier 分派；D-024 Hex 列坐标与 Statistics 交互；
  D-025 根节点只显示文件系统信息与探测结果；D-026 进程内视图设置与统计交互；
  D-027 菜单快捷键与 `Assets` PNG 树图标；D-028 诊断只针对格式本身；
  D-029 FBX footer 只解析可验证外层 framing。
- **性能、限制与导出**：D-030 报告总预算（已被 D-034 取代）；D-031 EBML/JPEG/FBX/FLV
  建树使用固定 16 MiB 读取窗口；D-032 不设软件级解析深度/节点数/时长限制；
  D-033 EBML block 元素整块高熵 `Unparsed`；D-034 报告无总预算、Hex 固定首尾各 128 KiB；
  D-035 MIDI；D-036 内嵌 ICC 完整解析；D-037 探测与长时间读取使用固定 512 KiB 阈值；
  D-038 PSD/PSB（不稳定）；D-039 Ogg；D-040 FLAC 全大写；D-041 Blender（仅无压缩）；
  D-042 Protobuf（不加载 `.proto`）；D-043 NBT（仅无压缩）；D-044 PNG `caBX` JUMBF/CBOR；
  D-045 已知内容不解码不写 Note，改用派生长度条目；D-046 MP3；D-047 CRI USM 与 `@UTF`；
  D-048 禁止格式内私有软上限；D-049 GGUF；D-050 PE/COFF + `.rsrc`；D-051 CLIP 与内嵌 SQLite；
  D-052 关闭主窗口直接以退出码 0 终止进程；D-053 HTML/XML/SVG；D-054 ISOBMFF `chpl`；
  D-055 JPEG 多流、`JP`/`MPF` 与共享 JUMBF；D-056 Blu-ray `MPLS`/`CLPI`；
  D-057 探测优先级按判据强度分层 + 10 点刻度；D-058 合法 `ID3v2` 标签兜底；
  D-059 Canon MOV `CNCV`/`CNDM`/`CNTH`（`CNDA` JPEG/EXIF 缩略图）；
  D-060 JPEG 多流间夹带无关字节的识别与显式表示；
  D-061 Wwise SoundBank（BNK）顶层解析与 DATA 媒体复用 RIFF；
  D-062 Wwise File Package（PCK）解析与数据条目嵌套复用 BNK/RIFF；
  D-063 GIF 平铺块解析与多子块图像数据 framing（LZW 不解码）；
  D-064 IVF 视频容器（DKIF 头 + 帧记录）解析，帧数据不解码；
  D-065 FMOD FSB5 SoundBank 解析（头、sample header/extra chunks、名称表、样本数据范围）；
  D-066 Windows MiniDump（MDMP）头/流目录/常见流记录解析。

## 2. 当前生效规则

### 2.1 产品边界

- 只按格式规范切分容器/块、提取字段、给出必要的人类可读解释。
- 不做播放器、转码/转封装、文件修复、完整校验器，也不兼容旧版导出文本。
- 默认不解码 payload；仅 PNG `iCCP`/`zTXt`/压缩 `iTXt` 可有界解码（D-011）。
  `IDAT`/`fdAT`、FBX deflate 数组、音视频帧、JPEG scan 只给派生长度。
- 诊断只针对格式本身：截断、长度、签名、块内字段/版本/保留位/枚举、块内 CRC（D-028）。
  跨块/跨字段语义即使明显错误也不产生诊断。
- 已知但未实现的区域用 `<Note>` + 原始范围（D-017）；已知内容按设计不解码时改用
  `<PayloadLength>`/`<UnparsedLength>` 等派生条目（D-045）；真正未知的块/尾部保留 Note。
- 明确不做：字段搜索/过滤、JSON 报告、SHA-256、fuzz、旧版导出兼容（D-021、D-022）。

### 2.2 树、范围与原始数据

- 节点不可变；子节点完全位于父范围内；兄弟按 offset 排序且不重叠。
- padding 计入节点长度；未覆盖区间用 `Padding`/`Unparsed`/`Trailing`/`Ignored` 显式表示（D-002）。
- 特殊格式允许忽略部分框架数据（如 FBX footer、Canon CNTH 尾部），但必须记录并显式表示。
- RawData 默认等于节点完整编码范围，按需从 source 读取（D-003）；offset/length/行号 64 位（D-004）。
- 零填充/未完成下载读到全零 header 必须终止并生成 `<zero fill>`（D-020）。
- AVI `LIST:movi` 整块 `Unparsed`（D-016）；EBML block 整块高熵 `Unparsed`（D-033）。
- 解析失败返回部分结果 + 结构化诊断，不把异常文本塞进 RawData。

### 2.3 命名与显示

- 原始字段名严格来自官方规范，保持官方大小写与写法；不翻译、不合并命名风格（D-005）。
- 官方未命名的原始字段用描述性英文键，不加尖括号。
- 显示优先级：`official_name = raw_value`；短解释 `raw_value (human)`；长解释另起尖括号条目。
  尖括号只用于派生值、关键短 Note、解析器错误。
- 规范已有 `size`/`length` 时先展示原始字段，再给派生值。
- 标题：`(OptionalMarker)NoSpaceTitle 'RawID'`；私有厂商 box 用 `(Vendor)Name 'xxxx'`
  （如 `(Canon)Thumbnail 'CNTH'`）；树只显示最接近的已处理语义名（D-013）。
- 已出现在标题中的 4CC/GUID/marker/节点名不重复作为字段；根节点用格式全称（D-014）。
- GUI 文案全英文；文件内容语言按声明编码原样保留（D-007）。

### 2.4 限制、性能与导出

- `ParseLimits`：`MaxStringBytes` 4 MiB、`MaxBlobBytes` 256 MiB、`MaxDataLines` 100,000；
  解析器只能通过 `ParseContext.Limits` 读取，不得另建私有上限（D-008）。
- 覆盖文件：exe 旁 `universalparser.limits.json`，只覆盖显式键；损坏时回退并提示。
- 不设解析深度/子节点数/总节点数/时长上限（D-032）；取消是唯一主动中止路径。
- 禁止格式内私有软上限：表格行、CBOR 标量、JUMBF box 完整输出（D-048）。
- 探测与长时间读取使用固定 512 KiB 阈值，超阈值继续执行并反馈进度（D-037）。
- EBML/JPEG/FBX/FLV 建树使用固定 16 MiB 顺序读取窗口，<1 MiB 不启用（D-031）。
- 报告无总字节预算，Fields/Structure 完整；Hex `<= 256 KiB` 完整，更大时首 128 KiB + 尾 128 KiB
  并提示 `Export Raw`；Raw 导出完整、流式、不因大小拒绝（D-034）。

### 2.5 GUI

- 树懒加载，展开时一次性创建全部子节点；`Expand All` 分批异步、可取消、无节点数上限（D-012）。
- 字段列表虚拟化；Hex 只渲染可见行，64 位行号，滚动条用 `Int128` 映射。
- 关闭主窗口：取消全部任务、释放 session 后以 `Environment.Exit(0)` 结束进程（D-052）。
- 节点解析在后台线程；按代次丢弃过期结果；禁止 `Application.DoEvents()` 与关闭跨线程检查。
- 进度契约：检测 → 解析 → Done；无真实进度前用 Marquee（D-015）。
- 根节点字段固定：`File name`、`File size`、`Creation time`（UTC）、`File attributes`、
  `Detected format`、`Probe confidence`（D-025）。
- 探测优先级按判据强度分层 + 10 点刻度（D-057），完整刻度见 `04`。
- 字段复制、Hex 拖选/复制、Statistics 交互与 Settings 进程内设置（D-021、D-024、D-026）。
- 菜单快捷键与树图标映射（D-027）见 `03`/`04`。

### 2.6 格式专项（只记规则与边界，字段布局以代码与 `08` 为准）

- **ASF**：Data Object 内 packet 区域只建立一个 `Unparsed` 节点（D-009）。
- **EXIF/ID3v2**：共用 IFD/frame 解析（D-018）；MakerNote/缩略图只标注。
- **ISOBMFF**：冷门 codec 私有 payload 不展开（D-019）；`chpl` 按 Nero 布局，标题无编码标识
  按严格 UTF-8 → Windows-1252 → hex 预测，version > 1 只报诊断（D-054）。
- **Canon MOV（D-059）**：`udta` 下 `CNCV` 为压缩版本字符串，`CNDM` 为私有数据标记
  （样本为 `FF D8 FF D9`），`CNTH` 只含一个真实子 box `CNDA`（完整 JPEG 缩略图，复用 JPEG
  文档解析器与 EXIF 解析器，子节点为 JPEG marker）；`CNTH` 中 `CNDA` 之后的零填充与无关数据
  分别为显式 `<padding>`/`<unparsed data>` 节点，不产生虚假 box 诊断。标题保持私有厂商风格：
  `(Canon)CompressorVersion 'CNCV'`、`(Canon)DataMarker 'CNDM'`、`(Canon)Thumbnail 'CNTH'`、
  `(Canon)ThumbnailImage 'CNDA'`。
- **JPEG APPn**：按 Identifier 分派，不按 APP 序号；注册 Exif、ICC、MPF、XMP、8BIM、Adobe、
  `JP`（需可读 `jumb` box 头），其余 `Unparsed`（D-023、D-036、D-055）。
- **JPEG 多流（D-055、D-060）**：EOI 后仅 `FF` fill + SOI 时下一流紧接（fill 计入下一流）；
  若中间夹带无关字节，则扫描下一个“SOI + 完整已知 JPEG marker”作为新流起点，其间字节为显式
  `<unparsed data>` 节点并报 `TRAILING_DATA` 警告；最后流之后的非 JPEG 字节仍为 `<trailing data>`。
  多流时根为 `Image[n]` 容器（可夹杂 gap/trailing 节点），单流保持扁平 `jpeg-root`。
- **MPF/JUMBF**：MPF 只解析 MP Index IFD 与 MP Entry，不跟随段外偏移；JUMBF 由
  `Formats/Embedded/JumbfParser` 共享给 PNG `caBX` 与 JPEG `JP`（D-044、D-055）。
- **FBX footer**：仅当尾部签名/零填充/范围符合确认 framing 时拆分，否则整块 `Unparsed`（D-029）。
- **MIDI/ICC/PSD/Ogg/FLAC/Blender/Protobuf/NBT/MP3/USM/GGUF/PE/CLIP/HTML**：
  各自范围与不解析边界见 `01-open-issues.md` §3 与 `08-format-notes.md`。
- **Blu-ray `MPLS`/`CLPI`**：大端；section/记录按自身长度前进，不按预计条数推算尾部；
  不解析 `ExtensionData`，不校验跨文件引用与时间区间（D-056）。
- **Wwise SoundBank（BNK，D-061）**：小端 `4CC + u32 size + payload` chunk 序列；
  `BKHD` 给版本/ID/对齐/项目/银行类型与 Hash，`DIDX` 给 12 字节媒体索引，`DATA` 按索引范围
  切出 `Media[n]` 并在自身范围内复用 RIFF 文档解析器，零/非零间隙分别为 `<padding>`/`<unparsed data>`；
  `HIRC` 只展开对象头（类型/长度/对象 ID），对象体不解码；未知/未实现 chunk 保持 `Unparsed`；
  越界/重叠/截断索引只报格式诊断，不做跨块语义校验。
- **Wwise File Package（PCK，D-062）**：AKPK 头含版本、语言表与 Bank/Stream/External 索引表，
  数据区按条目范围嵌套解析：Bank 条目复用 BNK 文档解析器，Stream/External 条目复用 RIFF
  文档解析器（WEM）；表条目与数据条目均显式建节点，越界/重叠/截断条目只报格式诊断并保留
  显式 `Unparsed`/`Padding` 范围，不解释嵌套格式内部 payload。
- **GIF（D-063）**：`GIF87a`/`GIF89a` 平铺块树：Header、Logical Screen Descriptor、全局/局部色表、
  Image Descriptor、Image Data（LZW 最小码大小 + 任意多个数据子块 + 零长度终止块合并为一个范围，
  不解码压缩数据）、常见扩展（Graphic Control/Application/Comment/Plain Text）与 Trailer；
  截断子块、未知扩展/块、零填充与尾随数据显式表示并报格式诊断。
- **IVF（D-064）**：32 字节 `DKIF` 文件头 + 帧记录（12 字节 `size`/`timestamp` 头 + 压缩数据）；
  帧数据不解码，额外 `headerLength` 字节、截断帧/头、零填充与尾随数据显式表示；
  `frameCount` 视为提示（0/`0xFFFFFFFF` 占位不报不一致），只做格式级长度诊断。
- **FSB5（D-065）**：小端 `FSB5` 头（版本 0/1）、`SampleHeaders`（8 字节 mode + 变长 extra chunks）、
  可选 `NameTable` 与 `SampleData`；样本数据范围按 32 字节块偏移到下一个样本/数据区末尾，
  codec 压缩数据不解码；截断、越界/重复偏移、尾部与对齐填充显式表示并报格式诊断。
- **MiniDump（D-066）**：`MDMP` 头 + 流目录 + 常见流（ThreadList/ModuleList/MemoryList/Memory64List/
  Exception/SystemInfo/UnloadedModuleList/MiscInfo/MemoryInfoList/SystemMemoryInfo/ProcessVmCounters/
  ThreadNames/Comment）；列表流展开记录子节点，引用到的内存/上下文/字符串字节按文件范围保持显式；
  未知/未实现流 `Unparsed`；只做格式级长度/越界诊断。

## 3. `ParseLimits` 配置

```json
{
  "maxStringBytes": 4194304,
  "maxBlobBytes": 268435456,
  "maxDataLines": 100000
}
```

复制为 exe 旁 `universalparser.limits.json`，只写需要改的键。超限只截断当前值并产生
`LIMIT_STRING`/`LIMIT_BLOB`/`LIMIT_RECORDS`，保留结构与范围。

## 4. 非目标

- 不做播放器、转码/转封装、文件修复、完整格式校验器。
- 不兼容旧版导出文本；不为“统一好看”改写官方字段名，不隐藏原始值。
- 不做跨块/跨字段语义判断；不把无 schema 的 protobuf/NBT 内容猜成业务字段。

## 5. 待定事项

当前没有待用户确认的设计问题。新增能力必须先有明确任务，并先改本文件再改代码。
