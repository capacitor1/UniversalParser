# 01 — 剩余限制与已接受风险

> 适用于 v1.5.0。当前规则见 `02`，格式细节见 `08`，历史关闭记录见 `archive/`。

## 1. 当前状态

- P0 无已知缺陷；剩余内容都是**明确接受**的边界，不是待办。
- 后续新增格式或解码能力必须有明确任务；不会因版本发布自动解禁本页项目。

## 2. 明确不做

| 领域 | 限制 | 依据 |
|---|---|---|
| GUI | 字段搜索/过滤、字段内查找 | D-021 |
| GUI | Hex >4 GB、单节点 >2 GB 的自动化实测 | D-022 |
| 导出 | JSON 报告、SHA-256、旧版 TXT 兼容 | D-001 / D-022 |
| 导出 | 报告只含当前节点 Hex；完整二进制用 `Export Raw` | D-034 |
| 测试 | 各格式随机 fuzz、真实超大文件集 | D-022 |
| 解析 | payload 解码、播放、转封装、修复、完整校验 | D-006 |
| 诊断 | 跨块/跨字段语义校验 | D-028 |

## 3. 格式保留边界

| 格式 | 保持不解析 / 未展开 |
|---|---|
| RIFF | DLS 深层 region/articulation/wave pool；Wwise chunk 只给 header/index/count；未知 chunk `Unparsed` |
| BNK | `HIRC` 对象体与媒体内部 payload 不解码；未知/未实现 chunk 保持 `Unparsed`；只按 `DIDX` 映射解析 `DATA` 媒体范围，内嵌媒体复用 RIFF 解析 |
| PCK | 只解析 AKPK 头/语言与索引表、数据条目元数据；Bank/Stream/External 内容分别复用 BNK/RIFF 解析，内部 payload 仍按各自边界保留；未知/越界/重叠/截断条目显式 `Unparsed` |
| GIF | 图像 LZW 压缩数据不解码；Comment Extension 合并子块解码文本（UTF-8→Windows-1252 预测，受 `MaxStringBytes`）；Plain Text 扩展只给子块计数与数据长度；不展开调色板为图像像素；未知扩展/块与尾部显式 `Unparsed` |
| IVF | 帧压缩数据不解码（VP8/VP9/AV1）；额外头长度与截断/零填充/尾随区间显式表示；不校验帧时间戳单调性或解码帧内容 |
| FSB5 | 样本 codec 压缩数据不解码；只解析 base header、变长 sample header/extra chunks、名称表与数据范围；不解析 FMOD .bank 外层或 Vorbis packet 内容 |
| MiniDump | 只解析 MDMP 头、流目录与常见流记录；引用到的内存/字符串/上下文/模块记录建为根级命名数据节点（`MemoryData[n]`/`ModuleName[n]`/`ThreadContext[n]` 等），数据本身不解码；自定义/未实现流保持 `Unparsed`；不重建调用栈/不反汇编 |
| EBML | `SimpleBlock`/`Block`/`BlockVirtual` 整块高熵 `Unparsed`（D-033）；未知元素 `Unparsed` |
| FLV | Enhanced audio；真实 HEVC 码流扫描；音视频 payload 与 AMF3 externalizable body |
| ASF | Data Packets 不切分；Index Blocks、加密/签名/脚本等未实现对象 `Unparsed` |
| FBX | ASCII 交给 Raw；deflate 数组不解压；对象/连接语义不解析；未知 footer 整体 `Unparsed` |
| PNG | `IDAT`/`fdAT` 不解压；不做像素、色彩管理或跨块一致性校验；未知 JUMBF box `Unparsed` |
| JPEG | 未注册 APP 整段 `Unparsed`；多段 ICC 不跨段拼接；MP Attribute IFD 不解释；JPEG XT 多 packet 不跨段拼接 |
| ISOBMFF | 冷门 codec 私有 payload 不展开（D-017）；未知 box `Unparsed` |
| ISOBMFF Canon | `CNCV` 只读版本串；`CNDM` 只给原始字节/长度；`CNTH` 只解析首个 `CNDA` JPEG 缩略图，其后 padding 与未知字节为显式节点、不解释含义 |
| ISOBMFF `chpl` | 只按 Nero 布局读章节；version > 1 只报诊断不猜测 |
| MIDI | SysEx / Sequencer-Specific payload 只显示长度 |
| PSD/PSB | 像素不解码；Adobe 私有 descriptor、adjustment/layer effect 与部分 mask/blending 可能只显示原始范围 |
| Ogg | Vorbis/Theora setup header、Speex comment、FLAC 后续 metadata block 与音视频 packet 不解码 |
| FLAC | 音频帧整体 `Unparsed`；frame header/subframe/CRC 与 MD5 不解析 |
| Blender | 仅无压缩；ZSTD/Gzip 按 Raw；运行时内存块、指针目标、嵌套结构体不解析 |
| Protobuf | 不加载 `.proto`；enum/packed/map/oneof/默认值等 schema 语义不可恢复 |
| NBT | 仅无压缩；gzip/zlib NBT 与 MCA/MCR 按 Raw；不解释 Minecraft 业务语义 |
| MP3 | 音频帧 payload 不解码；free-format 帧解析停止；不做 CRC、解码时长校验 |
| USM | 基本流不解码；不实现 CRI 解密，加密 payload 按原始字节显示 |
| GGUF | 张量权重不解码；不解析 chat_template Jinja 语义；不校验 tensor offset 对齐与重叠 |
| PE | 节内容不解码、不反汇编；导入/导出函数名不展开；`.rsrc` 只给资源目录与数据条目；CLI 元数据不展开；不做套壳/熵/可疑度判断；不扫描嵌入物 |
| PE（NE/LE） | 只有 `MZ` 时只解析 DOS 头，NE/LE/LX 结构整体 `Unparsed`，仅标题标出签名类型 |
| CLIP | 容器与顶层 chunk 链只读；瓦片像素不 inflate；矢量/文本/3D/时间轴对象体不解析；SQLite 只读 B-tree、不写回、不拼接溢出页、不校验 integrity_check；未知 chunk/列保持 `Unparsed` |
| HTML/XML/SVG | 不做实体展开、CSS/JS 解析、DOM 规范化、编码探测；base64 正文只给长度 |
| Blu-ray | 不解析 `ExtensionData`；不解释 MPLS↔CLPI 引用关系；不校验 IN/OUT 与 STC 区间；不重建时间线 |
| 内嵌 | MakerNote / APIC 图像 / 缩略图只标注类型与长度；多段 ICC 不拼接；JUMBF 不做 C2PA 签名/哈希校验 |
| Note | 上表“不解码”的已知内容不写 Note，只给派生长度（D-045） |

## 4. PSD/PSB：不稳定

基础 section、image resources、layer records、channel data 与常用 additional info 已实现，
但 Adobe 私有/复杂结构仍可能导致字段不完整或边界偏差；节点名属于本工具命名。
不要把 PSD 结果当作完整语义校验结果（D-038）。

## 5. 配置与运行限制

- `universalparser.limits.json` 只覆盖显式出现的属性；损坏时回退默认值并在状态栏提示。
- 探测与长时间读取使用固定 **512 KiB** 阈值，不阻断执行，不可配置（D-037）。
- 报告无总字节预算；Fields/Structure 完整，Hex 固定首尾各 128 KiB；Raw 导出完整（D-034）。
- 解析不设深度/节点数/时间上限；取消是唯一主动中止路径（D-032）。

发布验证清单见 `07-quality-checklist.md`。
