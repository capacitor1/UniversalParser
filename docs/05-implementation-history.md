# 05 — 实现历史与覆盖矩阵

> 已完成阶段的压缩记录；完整细节见 `08-format-notes.md` 与 `archive/`。适用于 v1.5.0。

## 1. 阶段历史

| 阶段/版本 | 日期 | 结果 |
|---|---|---|
| Phase 0–4 | 2026-10-18 ~ 11-15 | 文档/决策、Core、RIFF、EBML/FLV/ASF/FBX、PNG/JPEG/ISOBMFF |
| Phase 5–6 | 2026-11-16 ~ 17 | GUI 重写（懒加载/虚拟字段/64 位 Hex/后台节点解析）；BUG/性能修复；取消深度/节点数/时间限制；EBML block 高熵化 |
| Phase 7–8 | 2026-11-17 ~ 18 | 导出重做、MIDI、ICC、512 KiB 阈值、PSD/PSB、Ogg、FLAC、Blender、Protobuf、NBT；文档压缩归档；v1.0.0 |
| v1.0.1 | 2026-11-19 | issue#1 质量维护：文本规则统一、共享工具、`FrozenDictionary`、Protobuf 派生预览 |
| v1.1.0 | 2026-12-21 | PNG `caBX` JUMBF/CBOR；已知内容 Note 清理；MP3；CRI USM；取消格式内软上限；GGUF；PE/COFF + `.rsrc` |
| v1.2.0 | 2026-12-21 | CLIP STUDIO PAINT + 内嵌 SQLite；HTML/XML/SVG；关闭主窗口直接退出 |
| v1.2.1 | 2026-12-23 | ISOBMFF Nero 章节列表 `chpl` |
| v1.3.0 | 2026-12-27 | JPEG 多流容器、`JP`/`MPF` APPn 分派、共享 JUMBF/CBOR |
| v1.4.0 | 2026-12-29 | Blu-ray `MPLS`/`CLPI`；探测优先级重排；合法 ID3 标签兜底 |
| v1.5.0 | 2026-12-31 | Canon MOV `CNCV`/`CNDM`/`CNTH`（`CNDA` JPEG/EXIF 缩略图）；JPEG 多流间无关字节识别；Wwise SoundBank（BNK）解析；Wwise File Package（PCK）解析（嵌套 BNK/RIFF）；GIF 解析；IVF 视频容器解析；FMOD FSB5 解析；Windows MiniDump 解析；文档压缩（正式发布） |

当前 `dotnet test`：**76 passed**（`chpl` 6 + JPEG 容器 13 + Canon 1 + Blu-ray 8 + BNK 8 + PCK 5 + GIF 5 + IVF 5 + FSB5 5 + MDMP 5 + 探测 15）。
测试只保留当前任务相关回归，全部使用内存构造样本。

## 2. 格式覆盖矩阵

| 格式 | Parser id | 根节点 | 主要覆盖 |
|---|---|---|---|
| ISOBMFF | `isobmff` | `ISO Base Media File Format` | box 树、sample table/分片、HEIF/QuickTime/3GPP、`chpl`、Canon `CNCV`/`CNDM`/`CNTH`/`CNDA`（JPEG 缩略图子树） |
| RIFF | `riff` | `Resource Interchange File Format` | RIFF/RIFX/RF64/BW64、WAVE/AVI/WebP/ANI/DLS/Wwise、OpenDML；`LIST:movi` 整体 `Unparsed` |
| BNK | `bnk` | `Wwise SoundBank (BNK)` | BKHD/DIDX/DATA/HIRC；DATA 媒体按 DIDX 范围复用 RIFF 子树；间隙显式节点；HIRC 对象头 |
| PCK | `pck` | `Wwise File Package (PCK)` | AKPK 头、语言表、Bank/Stream/External 索引与数据条目；Bank 嵌套 BNK、Stream/External 嵌套 RIFF；间隙/异常显式节点 |
| GIF | `gif` | `Graphics Interchange Format (GIF)` | Header/LSD/全局与局部色表/ImageDescriptor/ImageData（多子块合并范围，LZW 不解码）/常见扩展/Trailer；截断/未知/尾随显式节点 |
| IVF | `ivf` | `Indeo Video Format (IVF)` | DKIF 文件头、`Frame[n]`（12 字节头 + 压缩数据不解码）、额外头长度、截断/零填充/尾随显式节点 |
| FSB5 | `fsb5` | `FMOD SoundBank (FSB5)` | FileHeader/SampleHeaders（mode + extra chunks）/NameTable/SampleData；样本数据按 32 字节块偏移切分，codec 数据不解码 |
| MiniDump | `mdmp` | `Windows MiniDump (MDMP)` | Header/StreamDirectory/常见流（线程/模块/内存/异常/系统信息/卸载模块/杂项/线程名/VM 计数/注释）；引用内存保持根级显式范围 |
| EBML | `ebml` | `Extensible Binary Meta Language` | VINT/unknown size、Matroska/WebM schema；block 元素高熵 `Unparsed` |
| FLV | `flv` | `Flash Video` | header/tag、AMF0/AMF3、Enhanced 视频 Multitrack、CodecID 12 |
| ASF | `asf` | `Advanced Systems Format` | GUID object 树、Header/Data/Index、Properties/Content/Metadata/Codec/Padding；Data Packets 单一 `Unparsed` |
| FBX | `fbx` | `Filmbox` | 二进制 header、32/64 位 record、标量/数组、footer framing；deflate 数组不解压 |
| PNG/APNG | `png` | `Portable Network Graphics` | chunk/CRC、颜色块、文本/解压文本、`iCCP`、APNG、`caBX` JUMBF/C2PA |
| JPEG | `jpeg` | `JPEG Image` | marker/segment、APPn Identifier 分派、Exif/XMP/8BIM/ICC/MPF/JPEG XT-JUMBF、多流 `Image[n]` + 流间无关字节显式节点 |
| MIDI | `midi` | `Musical Instrument Digital Interface` | MThd/MTrk、逐事件、running status、SysEx、meta |
| PSD/PSB | `psd` | `Adobe Photoshop Document` | 5 个顶层 section、共享 8BIM、layer/channel；**不稳定** |
| Ogg | `ogg` | `Ogg Encapsulation Format` | page/lacing/CRC；Vorbis/Opus/Theora/Speex/FLAC/Skeleton header |
| FLAC | `flac` | `Free Lossless Audio Codec` | metadata block 树（全大写）；音频帧整体 `Unparsed` |
| Blender | `blend` | `Blender File` | 12/17 字节头、三种块头、DNA1/GLOB/TEST/ENDB；ZSTD/Gzip 按 Raw |
| Protobuf | `protobuf` | `Protocol Buffers` | wire 字段与启发式 string/message/bytes；不加载 `.proto` |
| NBT | `nbt` | `Named Binary Tag` | 仅无压缩；12 种 tag、列表/compound；压缩/MCA 按 Raw |
| MP3 | `mp3` | `MPEG Audio Layer III` | ID3v2/AudioFrames/ID3v1/APEv2、逐帧头、Xing/Info/VBRI；ID3 标签兜底 |
| CRI USM | `usm` | `CRI USM (Sofdec2)` | chunk 头、`@UTF` 表、常用 HDRINFO/SEEKINFO；基本流不解码 |
| GGUF | `gguf` | `GGUF (GGML Universal File)` | Header/Metadata/TensorInfo/TensorData；权重不解码 |
| PE/COFF | `pe` | `Portable Executable (PE)` | DOS→PE 头链→数据目录→节表→节字节→`<overlay>`；`.rsrc` 目录；仅 `MZ` 只解析 DOS 头 |
| CLIP | `clip` | `CLIP STUDIO PAINT (CLIP)` | `CSFCHUNK` 容器、块容器、内嵌 SQLite 只读摘要；瓦片/矢量/3D 不解码 |
| HTML/XML/SVG | `markup` | `Markup (HTML / XML / SVG)` | 标签即块、嵌套、HTML 容错、注释/CDATA；正文与属性写入字段 |
| Blu-ray MPLS | `mpls` | `Blu-ray Playlist (MPLS)` | 大端 section 表、PlayList、STN、mark 表；`ExtensionData` 不解析 |
| Blu-ray CLPI | `clpi` | `Blu-ray Clip Information (CLPI)` | 大端 section 表、ClipInfo、序列/program、CPI EP map、ClipMark |
| Raw | `raw` | `Raw Data` | 未知文件整块 `Raw` |

内嵌解析器：

| 组件 | 入口 | 覆盖 |
|---|---|---|
| EXIF | JPEG APP1、PNG `eXIf`、PSD 1058/1059、Canon `CNDA` JPEG | IFD0→IFD1、Exif/GPS/Interop、MakerNote/缩略图标注 |
| ID3v2 | RIFF `id3 `、MP3 | v2.2/2.3/2.4、扩展头/footer、常用帧、CHAP/CTOC |
| ICC | PNG `iCCP`、JPEG APP2 单段、PSD 1039 | 128 字节 header、tag table、常见 tag type；LUT 只记结构 |
| 8BIM | JPEG APP13、PSD ImageResources | 常用 image resource 字段；私有/复杂资源保留 framing |
| JUMBF | PNG `caBX`、JPEG `JP` | `jumb` box 树、`jumd`、`cbor` 摘要、`bfdb`/`bidb`；不做 C2PA 校验 |
| RIFF（内嵌媒体） | BNK `DATA` 媒体条目、PCK Stream/External 条目 | 有界范围复用 RIFF/RIFX/RF64/BW64 文档解析器，节点偏移保持绝对 |
| BNK（内嵌） | PCK Bank 条目 | 有界范围复用 BNK 文档解析器，节点偏移保持绝对 |

## 3. 测试与样本策略

- 自动化测试只使用内存构造的最小样本，不依赖 `fixtures/`。
- `fixtures/` 只放临时真实样本，验证后删除；不提交来源不明的大文件。
- 当前测试文件：`ChplParserTests`、`JpegContainerTests`、`CanonBoxTests`、`BluRayParserTests`、
  `BnkParserTests`、`PckParserTests`、`GifParserTests`、`IvfParserTests`、`Fsb5ParserTests`、`MdmpParserTests`、`DetectionTests`。
