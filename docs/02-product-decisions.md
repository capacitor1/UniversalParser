# 02 — 产品决策记录

> 适用于 v1.4.0。当前生效规则在本文件；D-001 ~ D-056 的完整理由、实现含义、
> 验收标准与历史背景见 `archive/02-product-decisions-full.md`。
> 两者冲突时，以本文件的当前规则为准；需要恢复历史细节时再查 archive。

---

## 1. 决策登记

| 编号 | 决策 | 状态 |
|---|---|---|
| D-001 | 导出不要求兼容旧版 TXT，报告服务故障分析 | 生效 |
| D-002 | padding 计入节点长度，禁止看不见的空洞 | 生效 |
| D-003 | RawData 惰性读取，不整块加载 | 生效 |
| D-004 | 必须支持超大文件，64 位 offset/length | 生效 |
| D-005 | 原始数据优先、官方命名优先 | 生效 |
| D-006 | 只做原始解析，不做 payload 解码/播放/校验 | 生效 |
| D-007 | GUI 全英文；文件内容语言按原编码保留 | 生效 |
| D-008 | `ParseLimits` 是唯一读取内存限制来源，可 JSON 部分覆盖 | 生效 |
| D-009 | ASF Data Packets 不按 GUID object 展开 | 生效 |
| D-010 | FBX 数组属性不解压 | 生效 |
| D-011 | 小体量、简单压缩的元数据/文本可有界解码 | 生效 |
| D-012 | 保持旧版视觉，用懒加载/虚拟化重做性能路径 | 生效（Hex 预算部分被 D-034 取代） |
| D-013 | 节点标题与树名分离，身份字段不重复 | 生效 |
| D-014 | 格式显示名使用全称 | 生效 |
| D-015 | 加载/解析/导出进度必须持续反馈 | 生效 |
| D-016 | AVI `LIST:movi` 整体不展开 | 生效 |
| D-017 | 已知但未实现的区域用 `<Note>` 标注 | 生效 |
| D-018 | 内嵌 EXIF 与 ID3v2 完整解析 | 生效 |
| D-019 | ISOBMFF 补齐 ASC/SPS/PPS/FLAC/fdel/alis | 生效 |
| D-020 | 未完成下载/零填充文件必须安全终止 | 生效 |
| D-021 | GUI 复制、Hex 选区与 Statistics 视图 | 生效 |
| D-022 | 本版本明确不做的功能边界 | 生效 |
| D-023 | JPEG APPn 按 Identifier 分派 | 生效 |
| D-024 | Hex 列坐标与 Statistics 交互 | 生效 |
| D-025 | 根节点只显示文件系统信息与探测结果 | 生效 |
| D-026 | 进程内视图设置与统计交互 | 生效 |
| D-027 | 菜单快捷键与 `Assets` PNG 树图标 | 生效 |
| D-028 | 诊断只针对格式本身，不做语义校验 | 生效 |
| D-029 | FBX footer 只解析可验证的外层 framing | 生效 |
| D-030 | 报告导出总字节预算 | **已被 D-034 取代** |
| D-031 | EBML/JPEG/FBX/FLV 建树使用固定 16 MiB 读取窗口 | 生效 |
| D-032 | 不设软件级解析性能限制 | 生效 |
| D-033 | EBML block 元素按高熵数据整块 Unparsed | 生效 |
| D-034 | 报告无总预算，Hex 固定首尾各 128 KiB | 生效 |
| D-035 | 新增 Standard MIDI File 支持 | 生效 |
| D-036 | 内嵌 ICC profile 完整解析 | 生效 |
| D-037 | 探测与长时间读取使用固定 512 KiB 阈值 | 生效 |
| D-038 | PSD/PSB 支持与共享 8BIM 解析 | 生效（PSD 不稳定） |
| D-039 | Ogg 容器支持与 page 级命名 | 生效 |
| D-040 | 原生 FLAC 支持与全大写字段 | 生效 |
| D-041 | Blender .blend 支持（仅无压缩） | 生效 |
| D-042 | Protocol Buffers 原始解析（不加载 `.proto`） | 生效 |
| D-043 | Minecraft NBT 原始解析（仅无压缩） | 生效 |
| D-044 | PNG `caBX` 解析为 JUMBF box 树 + CBOR 摘要 | 生效 |
| D-045 | 已知内容不解码时不写“未解码”Note，改用派生长度条目 | 生效 |
| D-046 | 新增 MPEG Audio Layer III（MP3）原始解析 | 生效 |
| D-047 | 新增 CRI USM（Sofdec2）原始解析与 @UTF 表读取 | 生效 |
| D-048 | 禁止格式内私有软上限：所有记录/行数完整输出 | 生效 |
| D-049 | 新增 GGUF（GGML Universal File）原始解析 | 生效 |
| D-050 | 新增 PE/COFF（EXE/DLL）纯格式解析，含 `.rsrc` 目录 | 生效 |
| D-051 | 新增 CLIP STUDIO PAINT（.clip）容器与内嵌数据库解析 | 生效 |
| D-052 | 关闭主窗口直接以退出码 0 终止进程，不做控件逐节点销毁 | 生效 |
| D-053 | 新增 HTML / XML / SVG 纯文本标记解析 | 生效 |
| D-054 | ISOBMFF 新增 Nero 章节列表 `chpl` 解析 | 生效 |
| D-055 | JPEG 多流容器、`JP`/`MPF` APPn 标识符与共享 JUMBF 解析 | 生效 |
| D-056 | 新增 Blu-ray 播放列表 `MPLS` 与剪辑信息 `CLPI` 原始解析 | 生效 |
| D-057 | 探测优先级按“判据强度分层 + 10 点刻度”重排，签名类优先 | 生效 |
| D-058 | 合法 `ID3v2` 标签单独成树，标签后未知数据为 `<trailing data>` | 生效 |

---

## 2. 当前生效规则

### 2.1 产品边界

- 只按格式规范切分容器/块、提取字段、给出必要的人类可读解释。
- 不做播放器、转码/转封装、文件修复、完整校验器，也不兼容旧版导出文本（D-001、D-006）。
- 默认不解码 payload。仅允许小体量、压缩/变换简单的元数据/文本有界解码（D-011）：
  PNG `iCCP`/`zTXt`/压缩 `iTXt`；`IDAT`/`fdAT`、FBX deflate 数组、音视频帧、JPEG scan
  仍不解码（按 D-045 只给派生长度，不写 Note）。
- 诊断只针对格式本身：截断、长度、签名、块内字段/版本/保留位/枚举、块内 CRC（D-028）。
  跨块/跨字段语义即使明显错误也不产生诊断；解释只能是派生字段或 `<Note>`。
- 已知但未实现的区域一律 `<Note>` + 原始范围，不用假装已解析（D-017）。
- 已知内容按设计不解码时，不写“未解码/未解析”Note：该信息由块结构、compression 字段和
  `<PayloadLength>`/`<UnparsedLength>` 之类派生长度条目表达（D-045）。只有真正未知的块或
  未知尾部才保留 `<Note>`，并始终配有 `<UnparsedLength>`/`<trailing data>` 条目。
- 明确不做：字段搜索/过滤、JSON 报告、SHA-256、fuzz、旧版导出兼容（D-021、D-022）。

### 2.2 树、范围与原始数据

- 节点不可变；子节点完全位于父范围内；兄弟节点按 offset 排序且不重叠。
- padding 计入节点长度；未覆盖区间用 `Padding` / `Unparsed` / `Trailing` / `Ignored` 显式表示，
  不允许不可见空洞（D-002）。
- 特殊格式允许忽略部分框架数据，但必须记录并尽量用显式合成节点表示。
- RawData 默认等于节点完整编码范围；按需从 source 读取，不整块加载（D-003）。
- 全部 offset/length/行号为 64 位，禁止无检查的 `int`/`uint` 截断（D-004）。
- 零填充/未完成下载：读到全零 header 必须终止并生成 `<zero fill>`，不能继续造节点（D-020）。
- AVI `LIST:movi` 整块 `Unparsed`（D-016）；EBML `SimpleBlock`/`Block`/`BlockVirtual`
  整块高熵 `Unparsed`，不做内联预览（D-033）。
- 解析失败返回部分结果 + 结构化诊断，不把异常文本塞进 RawData。

### 2.3 命名与显示

- 原始字段名严格来自官方规范，保持官方大小写与写法；不翻译、不合并命名风格（D-005）。
- 官方没有明确命名的原始字段用描述性英文键，不加尖括号。
- 显示优先级：`official_name = raw_value`，短解释写成 `raw_value (human)`；
  长解释另起尖括号条目。尖括号只用于派生值、关键短 Note、解析器错误。
- 规范已有 `size`/`length` 时先展示原始字段，再给 `<PayloadLength>` 等派生值。
- 标题格式：`(OptionalMarker)NoSpaceTitle 'RawID'`；树只显示最接近的已处理语义名（D-013）。
- 已出现在标题中的 4CC/GUID/marker/节点名不再作为字段重复输出。
- 文档根节点使用格式全称（D-014）；parser id 保持稳定小写。
- GUI 标签/菜单/状态/错误摘要全英文；文件内容语言按声明编码原样保留（D-007）。

### 2.4 限制、性能与导出

- `ParseLimits` 只有 `MaxStringBytes`（默认 4 MiB）、`MaxBlobBytes`（默认 256 MiB）、
  `MaxDataLines`（默认 100,000）。解析器只能通过 `ParseContext.Limits` 读取，不得在格式内
  另建不可配置上限（D-008）。
- 可选覆盖文件：可执行文件旁的 `universalparser.limits.json`，只覆盖显式出现的属性；
  损坏时回退默认值并在状态栏提示。示例见仓库根目录与 `dist/`。
- 不设解析深度、子节点数、总节点数、解析时长上限（D-032）；取消是唯一主动中止路径。
- 不设格式内私有软上限（D-048）：表格行、CBOR 标量、JUMBF box 一律完整输出，不得出现
  “only the first N are shown” 之类的裁剪。唯一的截断来源是 `ParseLimits` 的读取内存预算，
  且必须保留可读前缀 + 诊断，而不是整体拒绝。
- 探测窗口与可能处理较大范围的操作（如 PNG CRC）使用固定 512 KiB 阈值；超过阈值继续执行，
  通过进度条反馈，不截断、不跳过、不产生限制 Note（D-037）。
- EBML/JPEG/FBX/FLV 建树使用固定 16 MiB 顺序读取窗口；小于 1 MiB 不启用，硬上限 16 GiB
  物理内存，不可配置（D-031）。
- 报告导出无总字节预算；Fields 与 Structure 完整写入（D-034）。
- Hex 是唯一二进制窗口：范围 `<= 256 KiB` 完整写入；更大时写首 128 KiB + 尾 128 KiB，
  中间给人类可读说明并提示使用 `Export Raw`。Raw 导出完整、流式、不因大小拒绝。
- 导出与解析均可取消、有进度；文件名 sanitize；文本转义控制字符。

### 2.5 GUI

- 布局/字体/菜单沿用旧版；树懒加载，展开时一次性创建全部子节点；`Expand All` 分批异步、
  每 200 个节点让出 UI、可取消、无节点数上限（D-012）。
- 字段列表虚拟化，只创建可见行；Hex 只渲染可见行，64 位行号，滚动条用 `Int128` 映射。
- 关闭主窗口：取消全部任务、释放 session 后以 `Environment.Exit(0)` 结束进程，不走控件逐个销毁。
  节点数可达数十万，逐节点销毁期间窗口仍在屏，会被系统判为无响应；直接退出后关闭耗时与节点数
  无关。退出码 0、无未处理异常，与正常关闭对外表现一致（D-052）。
- 节点解析在后台线程；按加载/选择代次丢弃过期结果；关闭文件取消任务、释放 source、
  清空结果与缓存。禁止 `Application.DoEvents()` 与关闭跨线程检查。
- 进度契约：检测 → 解析 → Done；`ReportProgress` 合并到 100 ms 一次；无真实进度前用 Marquee，
  不允许进度停在 0（D-015）。
- 根节点字段固定为 `File name`、`File size`、`Creation time`（UTC）、`File attributes`、
  `Detected format`、`Probe confidence`，不显示内部计数或 limits（D-025）。
- 探测优先级是“判据强度分层 + 10 点刻度”（D-057）：固定长签名 1000–990、复合签名/8 字节魔数
  980–940、4 字节精确 magic 930–870、短签名 + 二次确认 860–830、容器结构行走 700–690、
  文本启发 600、无 magic 结构推断 500–490。`Strong` 先于 `Weak`，命中即返回；完整刻度表见
  `04-architecture.md` §4.2。
- 字段右键 `Copy Key`/`Copy Value`/`Copy Row`；Hex 支持拖选与复制；滚动条保证最后一行可达（D-021）。
- `Settings` 只影响进程内：百分比小数位 1–6（默认 3）、Top N 3/5/8/10（默认 10）；
  百分比统一经 `ValueFormat.Percentage`，不在调用点硬编码精度（D-026）。
- Statistics：饼图 + 图例 + 悬停；`Largest nodes` 带 `Node type` 复选框（每类保留前 200 候选），
  双击/右键/Enter 定位节点；`Repeated names` 唯一名称灰显（D-024、D-026）。
- 每个菜单命令都有快捷键并在菜单显示：`Ctrl+O`、`Ctrl+W`、`Ctrl+Shift+E`、
  `Ctrl+Shift+C`、`Ctrl+Shift+S`（D-027）。
- 树图标只来自 `src/UniversalParser.App/Assets` 的 48 px PNG（嵌入资源），缩放到 16 px；
  根/关闭容器/展开容器/叶子/选中固定映射（D-027）。

### 2.6 格式专项

- ASF：Data Object 内 packet 区域只建立一个 `Unparsed` 节点（D-009）。
- EXIF：JPEG APP1、PNG `eXIf`、PSD 1058/1059 共用 IFD walker；ID3v2 支持 v2.2/2.3/2.4
  （D-018）。MakerNote/缩略图只标注，不解码。
- ISOBMFF：补齐 ASC、H.264 SPS/PPS 几何、全部 FLAC metadata block、HEIF `fdel`、`alis`
  tag 表；冷门 codec 私有 payload 不继续展开（D-019）。`chpl` 按 Nero 扩展解析
  version/flags/`reserved`（仅 version 1）/`chapter_count`(1 字节) 与每个章节的
  `start_time`(100 ns)+`title_length`+`title`；标题无编码标识，按严格 UTF-8 → Windows-1252
  → hex 预测（D-054）。
- JPEG APP0–APP15 按 payload 开头的 Identifier 分派，不按 APP 序号猜测；注册 Exif、ICC、
  MPF、XMP、Photoshop 8BIM、Adobe 与 `JP`（JPEG XT / JUMBF）；其余保持 `Unparsed`
  （D-023、D-036、D-055）。`JP` 除标识符外还要求 packet 里能读出 `jumb` box 头，避免两个
  字母就把任意 payload 认成 JPEG XT。
- JPEG 多流容器：文件由多个完整 JPEG 流首尾相连时（MPF 的 individual image list、附加预览等），
  根节点下每个流是 `Image[n]` 容器，不再把后续流报成 `<trailing data>`；单流文件保持原有扁平
  marker 列表。EOI 之后只有真正出现 `SOI` 才继续切流，其余仍是 `<trailing data>`（D-055）。
- MPF：`MPF\0` 后的 4 字节 `MP Endian`、首个 IFD 偏移、`MPFVersion`/`NumberOfImages`/`MPEntry`
  原始字段；每个 16 字节 MP Entry 给出 attribute/size/offset/依赖图号，并按 `MP Endian`
  相对地址派生 `<MPEntry[n].AbsoluteImageOffset>`；不在段外跟随任何 image 偏移（D-055）。
- JUMBF：`jumb`/`jumd`/`cbor`/`json`/`bfdb`/`bidb`/`c2sh` 的 framing 与字段解析由
  `Formats/Embedded/JumbfParser` 共享，PNG `caBX` 与 JPEG `JP` 走同一实现（D-055）。
- FBX footer 仅当尾部签名、零填充与范围符合已确认 framing 时拆成
  `Footer ID`/`padding`/`version`/`trailer`；否则整块 `Unparsed`，不解密 id（D-029）。
- MIDI：`MThd` + 每个 `MTrk`；track 内每个事件是独立子节点，支持 running status、SysEx
  与全部标准 meta event（D-035）。
- ICC：解析 128 字节 header、tag table 与常见 tag type；LUT 只记结构；JPEG 多段不拼接（D-036）。
- PSD/PSB：5 个顶层 section；共享 `PhotoshopImageResources`；PSB 只在规范位置用 8 字节长度；
  Unicode 字符串不消费猜测的 2 字节 null；像素不解码（D-038）。
- Ogg：单一 `ogg` parser，page 级物理树；`.ogg/.oga/.ogv/.opus/.spx` 不拆 parser；
  解析 lacing/CRC 与 Vorbis/Opus/Theora/Speex/FLAC/Skeleton header（D-039）。
- FLAC：`fLaC` + metadata block 树；结构名与字段全大写；音频帧整体 `Unparsed`（D-040）。
- Blender：仅无压缩；支持 12/17 字节头与三种块头；DNA1/GLOB/TEST/ENDB 解析，
  其余内存块 `Unparsed`；ZSTD/Gzip 按 Raw（D-041）。
- Protobuf：不加载 `.proto`；保留 `field_number`/`wire_type`/`key` 与原始值；
  length-delimited 的 string/message/bytes 是显示启发式；低优先级探测（D-042）。
- NBT：仅无压缩；12 种 tag；TreeView 只显示规范类型名，名称/索引在右侧视图；
  压缩 NBT 与 MCA/MCR 按 Raw（D-043）。
- PNG `caBX`：按 ISO/IEC 19566-5 解析 JUMBF `jumb`/`jumd`/`cbor`/`json`/`bfdb`/`bidb`/`c2sh`
  box 树；`jumd` 输出 `Type`/`<TypeName>`/`Toggles`/`Label`/`ID`/`Signature`/`Private`；
  `cbor` 用通用摘要输出 `<CBOR:path>` 派生值，不解释 C2PA 断言语义；`bfdb` 输出
  `Control`/`Media Type`/`File Name`。未知 JUMBF box 保持 `Unparsed` + Note（D-044）。
- MP3：`ID3v2` + `AudioFrames` + 尾部 `ID3v1`/`APEv2`；帧只解析 4 字节头并逐个建节点，
  payload 不解码；首个帧若是 Xing/Info/VBRI 头则命名为 `VbrHeader` 并读取其声明总量
  （D-046）。探测要求连续 3 个帧头的版本/层/采样率一致，避免其它码流的偶然 sync 被误判
  （D-057）。
- ID3 标签兜底（D-058）：结构合法的 `ID3v2` 即使后面没有音频帧，也由 `mp3` 解析器接管
  （`Weak`），树只有 `ID3v2` 节点（有尾部 `ID3v1`/`APEv2` 时再加一个标签节点），标签后可辨认
  的非音频区间用一个 `<trailing data>` 节点显式表示。目的是让 “ID3 dump” 和带标签但 payload
  不是 MPEG 音频的文件仍然能读标签内容，而不是整份落到 `Raw`。签名本身非法的 `ID3`（版本 0/
  0xFF、非 synchsafe 长度）仍是 `NoMatch`，不抢任何东西。
- USM：`CRID` 头块 + 交错的 `@SFV`/`@SFA`/`@ALP`/`@SBT` 块序列；每块只解析 0x18
  字节头，`@UTF` 表作为 `CriTable` 子节点；基本流 payload 不解码（D-047）。
- GGUF：`Header` + 每条 metadata 一个节点 + 每个 tensor info 一个节点 + 对齐后的
  `TensorData` 区域；张量权重不解码，仅给出元素数与按量化类型推算的字节数（D-049）。
- PE：`DosHeader` → `DosStub` → `Signature` → `CoffHeader` → `OptionalHeader`（PE32/PE32+）
  → 数据目录节点（最多 16 个）→ 节表 → 每个节的原始字节 → `<overlay>`；节间与头部对齐空隙为
  `<padding>`，未归属字节为 `<unparsed data>`。数据目录的 RVA 换算文件偏移是派生值
  `<FileOffset>`，落不进任何节时只显示 RVA、不报警；证书表按规范当作文件偏移。
  只有 `MZ` 而无 `PE\0\0` 时只解析 DOS 头，其余整块 `Unparsed` 并标出 NE/LE 签名类型。
  `.rsrc` 为独立 `Container`，下面按物理偏移平铺 `ResourceDirectory`、`ResourceString`
  与数据条目（`RT_ICON/1/1033` 形式），资源内容一律 `Unparsed`（D-050）。
- CLIP：`CSFCHUNK` 24 字节根头 + 顶层 `CHNKHead`/`CHNKExta`/`CHNKSQLi`/`CHNKFoot` 链；
  `CHNKExta` 的块容器平铺成 `Tile[n]`/`BlockStatus`/`BlockCheckSum`，只给压缩长度与通道数；
  `CHNKSQLi` 直接读 SQLite 页 B-tree，给出 schema、表清单、表行数、画布尺寸等只读摘要。
  瓦片像素、矢量、文本对象与 3D 场景内容一律不解码；真实样本只有 3 个，未知子结构保持
  `Unparsed`（D-051）。
- HTML/XML/SVG：按标签切分为嵌套容器，标签名原样保留（含自定义元素与命名空间前缀）；
  属性、正文、注释写入节点字段，注释与 CDATA 为独立节点；元素间空白并入前一个节点。
  HTML 应用 void 元素与可省略结束标签规则，XML 严格要求配对；缺失结束标签、未加引号的
  属性、缺失引号、正文夹杂二进制都只报诊断并继续。base64 正文只显示长度（D-053）。
- Blu-ray `MPLS` / `CLPI`：两者是 BDMV 导航文件，全部多字节整数为**大端**（D-056）。
  - `MPLS`：8 字节 `type_indicator`（`MPLS` + 4 位十进制版本，如 `0200`）；header 为
    `PlayList_start`/`PlayListMark_start`/`ExtensionData_start` 三个 u32 偏移 + 20 字节
    reserved（首个 section 固定从偏移 40 开始）；随后是 `AppInfoPlayList`（u32 长度、
    reserved、`playback_type`、条件 `playback_count`、8 字节 UO mask、
    `random_access_flag`/`audio_mix_flag`/`lossless_bypass_flag`/`mvc_base_view_r_flag`/
    `sdr_conversion_notification_flag` + reserved）。
  - `PlayList()`：u32 长度、2 字节 reserved、`number_of_PlayItems`(u16)、
    `number_of_SubPaths`(u16)，随后每个 PlayItem 按自身 **u16 长度**前进，每个 SubPath 按
    **u32 长度**前进；section 长度字段的 4 字节以 `<padding>` 节点显式覆盖。
  - PlayItem：`Clip_Information_file_name`(5 ASCII)、`Clip_codec_identifier`(4)、
    11 位 reserved + `is_multi_angle`、4 位 `connection_condition`、`ref_to_STC_id`、
    `IN_time`/`OUT_time`（45 kHz）、8 字节 UO mask、`random_access_flag` + reserved、
    `still_mode`/`still_time`、可选多角度块（`number_of_angles`、6 位 reserved、
    `is_different_audio`、`is_seamless_angle`、每角度 `clip_id`+`codec_id`+`stc_id`）。
  - STN table：u16 长度、2 字节 reserved、8 个 u8 计数（primary video / primary audio /
    PG / IG / secondary audio / secondary video / PiP PG / Dolby Vision）、4 字节 reserved；
    每条 stream 是「u8 长度 + type + PID 等」与「u8 长度 + coding/format/rate/language」
    两段分别按长度前进。secondary audio/video 另有跟随的引用表（奇数条数后补 1 字节）。
  - SubPath：u32 长度、reserved、`sub_path_type`、15 位 reserved + `is_repeat_sub_path`、
    reserved、`number_of_SubPlayItems`；每个 SubPlayItem 按 u16 长度前进（is_multi_clip、
    3 字节 reserved、`ref_to_STC_id`、`IN_time`/`OUT_time`、`sync_PlayItem_id`、
    `sync_PTS_of_PlayItem`）。
  - `PlayListMark()`：u32 长度 + u16 条数 + 每条 **14 字节**（reserved、`mark_type`、
    `ref_to_PlayItem_id`、`mark_time_stamp`、`entry_ES_PID`、`duration`）。
  - `CLPI`：8 字节 `type_indicator`（`HDMV` + 版本）；header 为 `SequenceInfo`/`ProgramInfo`/
    `CPI`/`ClipMark`/`ExtensionData` 五个 u32 绝对偏移 + 12 字节 reserved（ClipInfo 固定从
    偏移 40 开始）。
  - `ClipInfo`：u32 长度、**2 字节** reserved、`clip_stream_type`、`application_type`、
    31 位 reserved + `is_ATC_delta`、`TS_recording_rate`、`number_of_source_packets`、
    128 字节 reserved；随后 `TS_type_info` 用 u16 长度，再后（`is_ATC_delta` 时）是 ATC delta
    表，`application_type == 6` 时是字体表。
  - `SequenceInfo`：u32 长度、reserved、`number_of_ATC_sequences`；每条 ATC 序列含
    `SPN_ATC_start`、`number_of_STC_sequences`、`offset_STC_id` 与一串
    （`PCR_PID`、`SPN_STC_start`、`presentation_start_time`、`presentation_end_time`）。
  - `ProgramInfo`：u32 长度、reserved、`number_of_programs`；每个 program 有
    `SPN_program_sequence_start`、u16 `program_map_PID`、`number_of_streams`、
    `number_of_groups`，每条 stream 是 u16 PID + u8 属性长度 + 属性 + **属性内的** 12 字节
    ISRC。
  - `CPI`：u32 长度、16 位字（12 位 reserved + 4 位 `CPI_type`）；EP map 的偏移基准点是
    **`CPI_type` 字之后**的字节。每个 stream 条目是 PID(u16) + 10 位 reserved + 4 位
    `EP_stream_type` + `number_of_EP_coarse`(16) + `number_of_EP_fine`(18，跨 2 个字节) +
    u32 EP map 偏移；EP map 先给 u32 fine 表偏移，coarse 条目 **8 字节**（18 位
    `ref_ep_fine_id` + 14 位 `PTS_EP_coarse` + 32 位 `SPN_EP_coarse`），fine 条目 **4 字节**
    （1 位 `is_angle_change_point` + 3 位 `I_end_position_offset` + 11 位 `PTS_EP_fine` +
    17 位 `SPN_EP_fine`）。
  - `ClipMark`：u32 长度 + u16 条数 + 每条 14 字节（同 PlayListMark）；长度 0 表示空表。
  - 全部计数受 `MaxDataLines` 约束；每条记录按自身长度或固定记录大小前进，不按
    「预计条数 × 尺寸」推算尾部。
  - 明确不做：不解析 `ExtensionData` 载荷（含 3D / PiP metadata / SS 表），不解释 MPLS 与
    CLPI 之间的引用关系，不校验 `IN_time`/`OUT_time` 是否落在 STC 区间内，不重建播放时间线，
    不检查成对文件的编号一致性（D-028）。
---

## 3. `ParseLimits` 配置

```json
{
  "maxStringBytes": 4194304,
  "maxBlobBytes": 268435456,
  "maxDataLines": 100000
}
```

- 复制为可执行文件旁的 `universalparser.limits.json`；只写需要改的键。
- `maxStringBytes`：单次字符串读取上限（int）。
- `maxBlobBytes`：单次 Blob/解压输出上限（long）。
- `maxDataLines`：单次表格/记录循环上限（int）。
- 超限只截断当前值并产生 `LIMIT_STRING` / `LIMIT_BLOB` / `LIMIT_RECORDS`，保留结构与范围。

---

## 4. 非目标

- 不做播放器、转码/转封装、文件修复、完整格式校验器。
- 不兼容旧版导出文本。
- 不为“统一好看”改写官方字段名，不为“人类可读”隐藏原始值。
- 不做跨块/跨字段语义判断。
- 不把无 schema 的 protobuf/NBT 内容猜成业务字段。

---

## 5. 待定事项

当前没有待用户确认的设计问题。新增能力必须先有明确任务，并先改本文件再改代码。

### D-055 完整说明（v1.3.0）

**背景**：Pixel 10 Pro XL 的 `PXL_20261227_021736256.RAW-01.COVER.jpg` 是 4 个完整 JPEG 流
首尾相连（MPF 的 individual image list），同时带 `MPF`（APP2）、`JP`（APP11，JUMBF/C2PA 清单）、
多段 XMP。旧版把第 2–4 个流全部当成 trailing data，`JP` 与 `MPF` 只显示 `<UnparsedLength>`。

**规则**：

1. 多流容器：根下每个流为 `Image[n]` `Container`，范围 `[SOI, EOI]`；子节点是该流的
   marker/SCAN。流之间的字节必须紧跟 `SOI`（允许前置 0xFF fill），否则仍是
   `<trailing data>`。单流文件保持原扁平结构，`jpeg-root` stable id 不变；多流为
   `jpeg-root:grouped`。
2. `JP` 标识符：payload 以 `JP` + `En`(u16) + `Z`(u32) 开头，其后必须是可读的 `jumb` box 头。
   `Z == 1` 的包把该包内 box 序列建成子节点（`Container`）；`Z > 1` 的续包保持 `Leaf`，
   只解析 framing 并把片段记为 `<UnparsedLength>`；跨 marker segment 不拼接。
3. `MPF` 标识符：`MPF\0` 后按 CIPA DC-007 解析 MP Endian/首个 IFD 偏移/`MPFVersion`/
   `NumberOfImages`/`MPEntry`；每个 MP Entry 的 16 字节完整输出，`<AbsoluteImageOffset>` 是
   相对 MP Endian 的派生值。MP Attribute IFD 不解释。
4. 共享 JUMBF：`JumbfParser`/`JumbfFormatting`/`CborSummary` 移到 `Formats/Embedded`，
   PNG `caBX` 与 JPEG `JP` 共用；CBOR/描述框/toggle 字段行为不变。
5. 分派仍只看 Identifier 签名，不看 APP 序号；`JP` 与 `MPF` 可以出现在任意 APPn。
