# 08 — 格式笔记

> 只记录规范来源、范围语义、命名与已知坑；字段级布局以代码为准。
> 通用字段/节点规则见 `03-style-guide.md`。适用于 v1.5.0。

## 1. 通用规则

- 原始字段名以官方规范为准；无官方命名时用描述性英文键，不加尖括号。
- 所有 offset/length 为 64 位；大 payload 只记录范围；截断/非法长度必须有诊断。
- 诊断只针对格式本身（截断、长度、签名、块内枚举/CRC），不检查跨块/跨字段语义（D-028）。
- 节点范围默认覆盖 padding；例外必须在本文件记录。
- 块身份值（4CC/GUID/marker/节点名）已在标题中，字段区不重复。
- 已知内容按设计不解码时不写“未解码”Note（D-045）；用 `<PayloadLength>`/`<UnparsedLength>`/
  `<trailing data>` 等显式说明。只有真正未知的块/类型/尾部保留 Note。
- 文本统一按 `03` §7：保留控制转义；有编码标识按标识解码；无标识先严格 UTF-8 再 Windows-1252；
  4CC/签名身份用 Latin-1。
- 根节点显示格式全称（D-014）；Hex 只按当前节点范围渲染，不读下一个块。
- 不设解析时间/深度/节点数限制（D-032）；报告无总预算，Hex 固定首尾 128 KiB（D-034）。

## 2. ISOBMFF

**规范**：ISO/IEC 14496-12；14496-15、23008-12（HEIF）、AV1 ISOBMFF；Nero `chpl` 对照
FFmpeg `mov_read_chpl`、TagLib；Canon `CNCV`/`CNDM`/`CNTH`/`CNDA` 对照 ExifTool
QuickTime/Canon 表与真实样本。

**标识**：普通 box `size`(4) + `type`(4) + payload；`size == 1` 用 8 字节 `largesize`；
`size == 0` 延伸到父容器末尾；`uuid` 额外 16 字节 type；FullBox 有 version+flags。
树显示 4CC，标题如 `FileType 'ftyp'`、`(QuickTime)Title '©nam'`。

**容器**：`moov/trak/edts/mdia/minf/dinf/stbl/mvex/moof/traf/mfra/udta/ilst/ipro/sinf/schi/rinf/
fiin/paen/meco/iprp/ipco/grpl/strk/strd/cinf/tref/trgr/hnti/hinf/----/tapt/meta/iinf/iref/dref/
trep/gmhd/CNTH`。容器前缀按规范跳过：`meta` 区分 ISO FullBox 与 Apple 无 version/flags；
`iinf` 的 entry_count 宽度随 version；`iref` 跳 4、`dref` 跳 8、`ipro`/`fiin` 跳 6、`trep` 跳 8。

**覆盖**：
- 通用：`ftyp`、`styp`、`uuid`、`mdat`、`free`、`skip`、`wide`、`Xtra`、未知 box。
- 电影/轨道：`mvhd/tkhd/mdhd/hdlr/elst/vmhd/smhd/url /urn /alis/iods/gmin/text/tcmi/clef/prof/enof/csgm`。
- sample table：`stsd/stts/stsc/stsz/stco/co64/stss/sdtp/ctts/sbgp/sgpd/cslg`。
- 分片：`mehd/mfhd/trex/tfdt/tfhd/trun/sidx`。
- HEIF/AVIF：`pitm/iloc/idat/infe/ispe/irot/imir/pixi/colr/auxC/av1C/hvcC/clli/ipma` 等。
- QuickTime/3GPP 元数据：`keys/mean/name/data`、`©xxx`、`covr`、`stik/hdvd`、
  `titl/dscp/perf/auth/gnre/cprt/coll/albm/kywd/clfn/reel/scen/shot/slno/manu/modl/cmid/swre/
  date/name/thmb`。
- 引用/分组：`iref` 的 `dimg/base/eroi/evir/exbl/mask/mint/pred/prem/rpds/auxr/fdel/auxl/cdsc`；
  `tref` 常见 4CC；`grpl` entity-to-group。
- 章节：Nero `chpl`；Canon：`CNCV`/`CNDM`/`CNTH`/`CNDA`。
- sample entry/codec：`avcC`（SPS/PPS 几何）、`hvcC/hvcE`、`esds`（ASC）、`av1C`、`dfLa`、
  `dOps/dac3/dec3/dvcC/dvvC/dvwC/vpcC`、`SmDm/CoLL/btrt/pasp/colr/clap/srat/frma/schm/sinf/
  schi/wave`、`uri /uriI/name`、`damr/alac/mhaC/pcmC/chnl/dawp/d263/enda`；未知 codec 记 size + 有界 hex。

**上下文相关 4CC**：
- 稳定 ID 编码为 `isobmff:{start}|{parentType}`，节点解析时取回父 box 类型。
- `thmb` 随父（`udta`/`meta` = 3GPP thumbnail；`iref`/`tref` = 引用）解释。
- `iref` 子 box 的 item ID 宽度按 payload 长度匹配 `4 + 2n` 或 `8 + 4n`；都匹配时选 16 位并警告。
- `stsd` 内与 `ipco`/`gmhd` 下的同名 4CC 使用不同字段命名。

**Canon 私有块（D-059）**：
- 出现在 `moov/udta`：`CNCV` = `CanonAVC...` 压缩版本字符串（字段 `CompressorVersion`）；
  `CNDM` = 私有数据标记（样本 4 字节 `FF D8 FF D9`，字段 `Data` + `<PayloadLength>`）；
  `CNTH` = 容器，只含一个真实子 box `CNDA`。
- `CNDA` 的 payload 是完整 JPEG 缩略图（SOI…EOI，含 APP1 Exif），复用 JPEG 文档解析器建
  marker 子树（`SOI/APP1/.../SCAN/EOI`），APP1 继续复用 `ExifParser`；`CNDA` 节点本身为容器。
- `CNTH` 中 `CNDA` 之后的零填充为 `<padding>`、其余无关数据为 `<unparsed data>`（ExifTool 也注明
  首个 atom 之后是 garbage）；不为这些字节产生虚假 box 诊断。
- 私有厂商标题：`(Canon)CompressorVersion 'CNCV'`、`(Canon)DataMarker 'CNDM'`、
  `(Canon)Thumbnail 'CNTH'`、`(Canon)ThumbnailImage 'CNDA'`。
- 不解释 `CNTH` 尾部未知数据的语义，也不跟随其内容。

**已知坑**：
- `chpl` 是 Nero 扩展：`chapter_count` 是 **1 字节**（上限 255）；`reserved` 4 字节只在 version 1
  存在；version > 1 只报 `UNSUPPORTED_VERSION`；时间单位 100 ns；标题无编码标识，按严格 UTF-8 →
  Windows-1252 → hex 预测。
- `stsd` 音频 sample entry：6 字节 reserved 后跳过 `revision`(u16)+`vendor`(u32)，否则采样率错位。
- `(int)payloadSize` 会截断；64 位 `largesize > long.MaxValue` 拒绝为非法长度。
- `Data` box 的 type 可能是 1/2/3 字节；`esds` 的 `buffer_size_db` 是 24 位；`alis` 结束标记
  `0xFFFF` 只有 2 字节；大 `mdat`/`idat`/`covr` 不整块读；`stsd` 固定为叶子。
- 表循环上限来自 `MaxDataLines`，超限产生 `LIMIT_RECORDS`。
- 探测只读前 8 个 box（上限 512 KiB）；`mdat` 之后才出现的 `ftyp` 不会被看到。

**探测**：前 8 个 box 内出现 `ftyp/styp/sidx/ssix/prft/emsg/moov/moof/mvex/mfra/meta/mdat`
即 `Strong`；`free/skip/wide/pnot` 只跳过。`ProbePriority = 700`。

## 3. RIFF

**规范**：Microsoft RIFF；WAV/AVI/WebP/WEM；OpenDML AVI Extensions 1.02 §3/§5。

**范围**：`ckID`(4) + `ckSize`(4) + data；`ckSize` 不含 header；奇数长度后 1 字节 pad，
**pad 计入节点长度**。根支持 `RIFF`/`RIFX`/`RF64`/`BW64`；`RIFX` 子块大端。

**覆盖**：`RF64/BW64` 的 `ds64` 在根扫描读取（`data` 的 `0xFFFFFFFF` 优先取 `ds64.DataSize`，
缺失回退可用范围并诊断）；`LIST` type 后递归（未知 type 也递归）；AVI `LIST:movi` 整块
`Unparsed`（D-016）；WebP `ANMF` 16 字节帧头后递归、`VP8X/ANIM`；WAVE `fmt ` 支持
WAVEFORMATEX/EXTENSIBLE、`data` 不解码、`wavl` 递归 `data/slnt`；AVI `avih/strh/strf/idx1`、
OpenDML `dmlh` 与 `indx/ix00–ix99`；ANI `anih/icon`；DLS `colh/vers/msyn/insh` 与递归容器；
Wwise `BKHD/DIDX/HIRC` 只给 header/index/count（顶层 BNK 见第 24 节）；FMOD `FEV ` 只登记名称；未知 chunk `Unparsed`。

**已知坑**：嵌套 LIST 的 pad；RF64 64 位 size；顶层 trailing；短 chunk Hex 不读下一块；
`ckID` 不在字段区重复；legacy 文本无编码标识先严格 UTF-8 再 Windows-1252。

## 4. EBML

**规范**：RFC 8794（EBML）；RFC 9559（Matroska/WebM）；legacy 元素作兼容补充。

**范围**：element = ID(VINT 1–4) + data size(VINT 1–8) + payload；unknown size 只允许
`Segment`/`Cluster`，其他 master/叶子报 `UNKNOWN_SIZE`；unknown-size `Segment` 在下一个
`EBML`/`Segment` 前结束，`Cluster` 在下一个 Segment 子元素前结束；`Void`/`CRC-32` 全局元素
不终止 unknown-size 父元素；未知元素整块 `Unparsed`；`SimpleBlock`/`Block`/`BlockVirtual`
整块高熵 `Unparsed`（D-033）；叶子 `Leaf`、`Void` 为 `Padding`、master 为 `Container`；
根 `EBML File` 合成节点覆盖整个文件。

**已知坑**：VINT 前导位/长度，全 1 表示 unknown；官方名 `CRC-32`；日期为自 2001-01-01 UTC
signed nanoseconds；文本可能非法 UTF-8；unknown-size 不能一律延伸到父末尾；大
`CodecPrivate`/`Tags` 不整块进内存。

## 5. FLV

**规范**：Adobe FLV v10.1+；Veovera Enhanced RTMP v2（Multitrack）；AMF3（2013）。

**范围**：Header 9 字节 + `DataOffset` 扩展 + `PreviousTagSize0`(4)；Tag = 11 字节 header +
data + `PreviousTagSize`(4)，**节点长度包含 `PreviousTagSize`**；根 `FLV File`，每个 tag 为
Container（`Tag Header`/`Tag Data`/`PreviousTagSize`），未知 TagType data 为 `Unparsed`。
支持字段、Enhanced FLV（`IsExHeader`/`VideoFrameType`/`VideoPacketType`/`VideoFourCc`、
SequenceStart/CodedFrames/SequenceEnd/CodedFramesX/Metadata/MPEG2TSSequenceStart/Multitrack/ModEx）、
传统 CodecID 12 头部、AMF0（onMetaData 与任意名称-值对、0x11 进 AMF3）、AMF3（完整值类型、
string/object/traits 三表、引用 `@ref n`、空字符串不进表、每 script tag 重置）；
`PreviousTagSize` 校验失败报 `PREVIOUSTAGSIZE_MISMATCH`。

**限制/坑**：Enhanced audio、真实 HEVC 码流、加密/过滤 payload、AMF3 externalizable body
不解析；ByteArray 只读有界 Hex；文本受 `MaxStringBytes`，值数量受 `MaxDataLines`。

## 6. ASF

**规范**：Microsoft ASF Specification Rev 01.20.05；GUID 名称参考 getID3，非规范 GUID 标注来源。

**范围**：object = `Object ID` GUID(16) + `Object Size` QWORD(8, LE，**含 24 字节头**) + payload；
Header Object 子 object 从 +30 开始；Header Extension 子 object 从 +46 开始（长度由
`Header Extension Data Size` 限定）；Data Object packet 区域从 +50 开始；`Object Size = 0`
只允许 Data Object（要求 Broadcast Flag），截到文件末尾；Data Object 内 packet 区域整个为
一个 `Unparsed` 子节点（D-009）。

**已知坑**：GUID 字节序与 `Guid.ToByteArray()` 一致（前三段混合端序）；Padding Object 无
`Padding Data Size`，长度 = `Object Size - 24`；`Object Size` 是总长度；Stream Properties
`Reserved` 真实 WMV 可能非 0 不报警，`Flags` bit 0–6 是 Stream Number、bit 15 是 Encrypted；
Metadata Object BOOL 2 字节，Extended Content Description BOOL 4 字节；Content/Extended Content
Description 字符串长度单位字节，Codec List 是 WCHAR(×2)；Index 三种变体首字段 DWORD，
Simple Index `Index Entry Time Interval` 是 QWORD；`D9AADE20-...` 非官方表，内容仍 `Unparsed`；
UTF-16 常带结尾 NUL；未知 GUID/未实现 object 整块 `Unparsed` + GUID + `<UnparsedLength>`。

## 7. FBX（二进制）

**规范**：Blender 公开 FBX binary 规格；64 位记录参考 FBX 7.5；footer 参考 Blender
`encode_bin.py`/FbxWriter，只解析共同 framing（D-029）；header 第 21/22 字节按实际字节显示。

**结构**：头 27 字节 = `Kaydara FBX Binary  `(20)+0x00+0x1A+0x00+`Version`(u32 LE)；
record <7500：`EndOffset`(u32)/`NumProperties`(u32)/`PropertyListLen`(u32)/`NameLen`(u8)+Name+
属性+可选子节点+13 字节 null record；record ≥7500 前三个字段 u64、null record 25 字节；
property `TypeCode` + 数据（`Y/C/I/F/D/L`、`S`/`R`、数组 `f/d/l/i/b` 带
`ArrayLength/Encoding/CompressedLength`）；`Encoding=0` 原始，`=1` deflate **不解压**。

**范围**：node 范围 `[record start, EndOffset)`，`EndOffset` 是文件绝对偏移；有子节点到
`EndOffset - nullRecordSize`，null record 属于 node 范围但不属于 payload；文件头 `[0,27)` 为
显式 `Header`，顶层从 27 开始；footer 为显式 `Footer`，仅当尾部签名（16 字节 `F8 5A 8C 6A ...`）、
零填充与范围符合确认 framing 时拆分，否则整块 `Unparsed` + Note，footer id 不解密。

**已知坑**：`EndOffset` 按相对长度会错位；7500+ 用 32 位会读荒谬值；null record 只在有子节点
出现；`TypeCode` 大小写敏感（`I` int32/`i` int32 数组）；`Encoding=0` 时 `CompressedLength`
应等于 `ArrayLength × 元素大小`；字符串通常 UTF-8 可能含 NUL；`NameLen` 只有 1 字节。

## 8. PNG

**规范**：W3C PNG Third Edition；APNG。

**结构**：signature 8 字节；chunk = `Length`(4 BE)+`Chunk Type`(4)+Data+`CRC`(4 BE)；
节点范围 `12 + dataLength`；`Length` 最大 `2^31-1`。支持 `IHDR PLTE IDAT IEND tRNS cHRM gAMA
iCCP sBIT sRGB cICP mDCV cLLI bKGD hIST pHYs sPLT eXIf tIME tEXt zTXt iTXt acTL fcTL fdAT oFFs
caBX`；未列出类型 `Unparsed` + Note。

**命名/颜色**：Third Edition 字段名；APNG 保持 snake_case；枚举显示“数字 + 短含义”；chunk
不重复 `Chunk Type`。`cICP` 只解释 H.273 码点不校验组合；`PLTE` 8-bit RGB；`tRNS`/`bKGD` 按
颜色类型/位深解释；`mDCV`/`cLLI` 给原始数字 + 缩放值，0 表示未知不报警。

**CRC**：覆盖 chunk type+data，多项式 `0xEDB88320`；文档阶段不校验，选中节点流式计算（含
IDAT/fdAT）；超过 512 KiB 继续执行并复用进度条（D-037）；失败时 `CRC = 0x文件值 (0x计算值)`
并报 `CRC_MISMATCH`。

**截断/文本**：header 不足 8 字节 → `<trailing data>` + `TRUNCATED_HEADER`；声明长度超出剩余 →
到 EOF + `TRUNCATED_PAYLOAD`；缺 IEND → `TRUNCATED_CHILD`；IEND 后字节 → `<trailing data>` +
`TRAILING_DATA`。`tEXt` Latin-1（合法 UTF-8 且含非 ASCII 额外 `<TextUTF8>`）；`iTXt`
keyword/language Latin-1、translated/text UTF-8；`iCCP`/`zTXt`/压缩 `iTXt` 有界 zlib 解压
（D-011）；`iCCP` 解压后交 `IccProfileParser`；`eXIf` 复用 `ExifParser`；`IDAT`/`fdAT` 不解压。
APNG 不组装帧；`num_plays=0` 无限循环；`delay_den=0` 视为 100；不检查帧语义一致性。

**`caBX`（JUMBF/C2PA，D-044）**：JUMBF box 序列作为 `Container`，box 为子节点；chunk 字段给
`Length`/`<PayloadLength>`/`<JumbfBoxCount>`/`<DescriptionBoxCount>`/`CRC`。JUMBF box =
`LBox`(4 BE)+`TBox`(4)+payload，`LBox==1` 用 8 字节 `XLBox`，`LBox==0` 到父末尾，`LBox<8` 非法；
`jumb` 为容器，已知 `jumb/jumd/cbor/json/bfdb/bidb/c2sh`；`xml/uuid/jp2c` 等 `Unparsed` + Note；
`jumd` 给 `Type`/`<TypeName>`/`Toggles`/`Label`/`ID`/`Signature`/`Private`；`cbor` 用通用摘要
（RFC 8949）按路径输出 `<CBOR:...>`，不解释 C2PA 断言/不验签/不哈希；`bfdb` 给
`Control`/`Media Type`/`File Name`；`bidb` 给 `<EmbeddedFileDataLength>`；不校验 `caBX` 与
`IDAT` 绑定关系。

## 9. JPEG

**规范**：ITU-T T.81；JFIF 1.02；Exif CIPA DC-008；Adobe Photoshop File Formats Specification
（2019-11）§Image Resources；JPEG XT ISO/IEC 18477-3；JUMBF ISO/IEC 19566-5；MPF CIPA DC-007。

**范围**：SOI `FFD8`、EOI `FFD9`；marker `FFxx`，`FF` fill 可在 marker 前；带长度 segment =
`FFxx` + `Length`(2 BE，含自身) + payload，节点长度 `2 + Length`。`SCAN` 只表示 SOS header 后
熵编码数据（不含下一 marker；`FF00` stuffing 与 `FFD0`–`FFD7` restart 属于 scan）；渐进式多
SOS/SCAN 循环。`APP1` 不一定是 Exif；未知/未启用 APP 不产生诊断，整段 `Unparsed`。

**多流容器（D-055、D-060）**：文件可含多个完整 JPEG 流。EOI 后若紧跟若干 `FF` fill + `D8`，
下一流从当前字节开始（fill 计入下一流，保持 `jpeg-root:grouped`）。若中间夹带无关字节（Canon
真实 JPG 样本为 71–481 字节），向后扫描下一个“`FF D8` 且后随一个完整已知 JPEG marker”的
候选起点作为新流；其间字节为根下显式 `<unparsed data>` 节点并报 `TRAILING_DATA` 警告。
末流之后的非 JPEG 字节为 `<trailing data>`。多流时根为 `Image[n]` 容器（可夹 gap/trailing），
单流保持原扁平 `jpeg-root`。候选校验避免把填充中的偶然 `FF D8` 当成新流；不解析/不猜测填充
数据含义。真实样本 `PXL_20261227_021736256` 有 4 个首尾相接流；`IMG_09xx.JPG` 为 2 流 +
71–481 字节填充。

**字段/APP 分派**：T.81/JFIF 语义名；组合字节保留原始字段再用尖括号拆分；APP0–APP15 统一
`Identifier` + `<ApplicationFormat>`；树显示 mnemonic（`SOI`/`APP0`），标题
`StartOfImage '\xFF\xD8'`，不重复 `Marker`。识别只依赖 Identifier 不依赖 APP 序号：

| Identifier | 内容 |
|---|---|
| `Exif` | TIFF/Exif 完整解析（跳过 `Exif\0\0`） |
| `ICC_PROFILE` | 单段 ICC；`marker count > 1` 不拼接 |
| `MPF` | CIPA DC-007 MP Index IFD + MP Entry 表 |
| `Photoshop 3.0` | 8BIM image resources（与 PSD 共用） |
| `Adobe` | 固定 5 字节签名 + u16 version + flags（未解析；version 不是终止符） |
| `JP` | JPEG XT packet framing + JUMBF 超盒（`Z==1` 建子节点） |
| `http://ns.adobe.com/xap/1.0/` | XMP 原文，不解析 XML |
| `JFIF` / `JFXX` | JFIF header/extension（未解析） |

`JP` 额外要求 packet 内能读出合法 `jumb` box 头；packet = `JP`(2)+`En`(u16)+`Z`(u32)+重复
box 头；跨 segment 不拼接，`Z>1` 续包只给 `En/Z/LBox/TBox` + `<UnparsedLength>`。
`MPF`：MP header（4 字节 `MP Endian` + 首个 IFD 偏移）→ MP Index IFD（`MPFVersion`/
`NumberOfImages`/`MPEntry` 16 字节/图）；`<MPEntry[n].AbsoluteImageOffset>` 相对 MP Endian，
不跨段跟随；`count` 是字节数（16×图像数）。ICC：Identifier 后 `Marker sequence number`/
`Number of markers`；仅 `count==1` 交 `IccProfileParser`。8BIM：`Signature`/`ID`/`Name`(Pascal
补偶数)/`Size`/`Data`(补偶数)，`Resource[n].` 前缀；1028 IPTC、复杂 descriptor 与私有资源
不虚称解码；`8B64` 是 additional-layer signature；Counted Unicode 只按 u32 count 读。

## 10. MIDI

**规范**：Standard MIDI Files 1.0（MMA）。

**结构**：`MThd` = 8 字节 chunk header + 6 字节标准头（`format`/`ntrks`/`division`），更长保留
额外字节；`MTrk` = 8 字节 header + 声明长度；每个事件独立子节点，范围覆盖
`delta_time+status+data`；未知 chunk 整块 `Unparsed`；零填充/截断/缺 `EndOfTrack`/事件越界有
诊断；不按 `ntrks` 校验实际 track 数（D-028）。支持全部 channel voice 消息、running status
（首字节 <0x80 复用上一 status，SysEx/meta/system 清除）、SysEx `F0`/`F7` 按 VLQ 长度跳过
（只显示长度）、全部标准 meta；文本按 Latin-1 并转义控制字符；事件逐行输出。

**已知坑**：running status 事件少一个 status 字节；VLQ 最多 4 字节；`EndOfTrack` 后字节是
trailing；SysEx 长度包含其后数据字节。

## 11. PSD / PSB

> **状态：不稳定。** 基础 section/resource/layer 已实现，但 Adobe 私有/复杂结构（descriptor、
> adjustment/layer effect、厂商扩展、部分 mask/blending）可能只显示原始范围或字段不完整；
> 节点名是本工具命名。不要当作完整语义校验器（D-038）。

**规范**：Adobe Photoshop File Formats Specification（2019-11）；PSD v1 与 PSB v2 共用 section，
PSB 只加宽少数长度字段。签名 `8BPS`；Header 26 字节；顺序 `ColorModeData` →
`ImageResources` → `LayerAndMaskInformation` → `ImageData`。`ImageResources` 与 JPEG APP13
共用 `PhotoshopImageResources`。`LayerAndMaskInformation` 含 `LayerInfo`（`LayerCount` 为 i16，
负数表示首个 alpha 是合并透明度；`LayerRecords`、`ChannelImageData`）、`GlobalLayerMaskInfo`、
additional layer information（`8BIM`/`8B64` + 4CC + length + data）。`ImageData` 只显示
compression/长度，不解像素；扫描失败/无法归属时剩余范围 `Unparsed` + 诊断。

**PSB 8 字节长度**：`LayerAndMaskInformation`、`LayerInfo`、每 channel `Channel data length`；
additional info 8 字节 length 仅用于 `LMsk/Lr16/Lr32/Layr/Mt16/Mt32/Mtrn/Alph/FMsk/lnk2/FEid/
FXid/PxSD`；`ColorModeData/ImageResources/GlobalLayerMaskInfo` 仍 u32。

**已解释 additional info**：`luni`/`lyid`/`lspf`/`lsct`/`lsdk`/`clbl`/`infx`/`knko`/`iOpa`/
`lyvr`/`fxrp`；其余只显示 signature/key/length + Note。

**已知坑**：Counted Unicode 不消费猜测的 2 字节 null；layer name Pascal 补到 4 字节，image
resource Pascal 补到 2 字节；mask length 0 仍占 4 字节；channel data length 含 2 字节
compression；不按 LayerCount 之外的关系校验语义。

## 12. Ogg

**规范**：RFC 3533；Vorbis I；RFC 7845（Opus）；Theora；Speex `speex_header.h`；FLAC-to-Ogg；
Ogg Skeleton draft。

**命名/范围**：单一 parser `ogg`，根 `Ogg Encapsulation Format`；`.ogg/.oga/.ogv/.opus/.spx/.ogx`
不拆 parser；树只有物理 `Page` 节点，不按 codec/扩展名造伪节点；字段用各自规范标识符；完整
packet header 字段加 `Packet[n].` 前缀，跨页续传 packet 不在当前页解析。Page：`OggS` +
27 字节头 + `number_page_segments` + segment table + payload；多字节 LE；`header_type_flag`
0x01 continued/0x02 BOS/0x04 EOS；`granule_position == -1` 无完成 packet；lacing 255 继续、
<255 结束、0 合法空 packet；根摘要 `FirstPage`/`LastPage` 是物理序号不是 `page_sequence_number`。
CRC 多项式 `0x04C11DB7`、初值 0、不反射、无最终 XOR、CRC 字段置 0；选中页面计算，失败
`CRC_MISMATCH`。

**Codec header**：`0x01/0x03/0x05 vorbis`（ident/comment/setup 只标注）、`OpusHead`/`OpusTags`、
`0x80/0x81/0x82 theora`（ident/comment/setup）、`Speex   `、`0x7F FLAC`（mapping + STREAMINFO）、
`fishead\0`/`fisbone\0` Skeleton。Theora 末 16 bit 按 MSB-first 拆 `QUAL/KFGSHIFT/PF/Res`；
comment 4 字节长度 LE；`PICW`/`PICH` 读 24 bit。

**限制**：跨页 header packet 不解析；Speex comment 无固定 magic 不解析；FLAC 只解析首包 mapping
+ STREAMINFO；不把 granule 换算成秒；不做 packet 重组/连续性校验/音视频解码；未知 codec BOS
只显示 `Unknown`。

## 13. FLAC

**规范**：RFC 9639（2024-12）；Xiph FLAC 索引；Ogg FLAC 映射见 RFC 9639 §10.1。

**命名/结构**：parser `flac`，根 `Free Lossless Audio Codec`；结构名与字段**全大写**；
签名 `fLaC` 不单独建节点，根 payload 从偏移 4 开始；块头 1 bit LAST + 7 bit TYPE + 24 bit
LENGTH；已知 TYPE 不重复输出，RESERVED/127 输出数值。`STREAMINFO`（0，34 字节：min/max
block/frame、20 bit `SAMPLE_RATE`、3 bit `(CHANNELS-1)`、5 bit `(BITS_PER_SAMPLE-1)`、36 bit
`TOTAL_SAMPLES`、128 bit `MD5_SIGNATURE`）；`PADDING`；`APPLICATION`；`SEEKTABLE`（每
`SEEKPOINT` 18 字节，非 18 倍数剩余 `<unparsed data>` + 诊断）；`VORBIS_COMMENT`（与 Ogg 共用，
大写键、无 framing bit、长度 LE）；`CUESHEET`（396 字节头 + `CUESHEET_TRACK` 36 字节 + N 个
12 字节 index）；`PICTURE`（图像不解码）；最后 metadata block 之后全部字节为一个
`<audio frames>` `Unparsed`（只给 `<AudioDataLength>`）。

**已知坑**：除 Vorbis comment 4 字节长度外多字节整数都是 **big-endian**；block size 16–65535
且 min ≤ max；channels/bits 存储值减 1；`TOTAL_SAMPLES=0` 与全 0 MD5 表示未知；不校验 frame
CRC/MD5；不要把音频里的 `0xFFF8` 当 metadata。

## 14. Blender（.blend）

**规范**：Blender `BLO_core_blend_header.hh`/`BLO_core_bhead.hh`；`DNA1` SDNA；归档 Blender
File Format 文档。

**命名/头**：parser `blend`，根 `Blender File`；树节点用 4 字节 block code（NUL 截断）；块头字段
`len/old/SDNAnr/nr`；根字段 `endian/file_version`，v0 `pointer_size` 是原始头字节，v1 指针固定
8（`<PointerSize>`），`<HeaderSize>`/`<FileFormatVersion>` 为派生。旧 12 字节头 `BLENDER`+
`_`/`-`+`v`/`V`+版本；当前 17 字节头 `BLENDER`+`17`+`-`+`01`+`v`+4 位版本。`BHead4` 20 字节、
`SmallBHead8` 24 字节、`LargeBHead8` 32 字节；旧文件可能以 8 字节 `ENDB`+0 终止。

**DNA1**：`SDNA`+`NAME`+`TYPE`+`TLEN`（紧跟 TYPE 无 count）+`STRC`，各段 4 字节对齐；
显示 `*_COUNT` 与 `NAME[n]/TYPE[n]/TLEN[n]/STRUCT[n]`，不展开完整字段表；`SDNAnr` 是结构索引。
`GLOB` 按 DNA `FileGlobal` 偏移解析顶层字段（指针显示原文件地址不解析目标，`_pad*` 不展开）；
`TEST` 读 width/height + `<ThumbnailDataLength>`（像素不解码）；`ENDB` 结束块；其余块 `Unparsed`
+ 块头 + `<SDNA_STRUCT>` + Note。

**限制**：仅无压缩；ZSTD/Gzip 按 Raw；不解析指针/链表/数组内容/嵌套结构体/对象语义。

## 15. Protocol Buffers（无 .proto）

**规范**：Protocol Buffers Encoding（key/varint/wire type/group）；不加载 descriptor/schema。

**wire format**：key = `(field_number << 3) | wire_type`，varint；0 varint 最多 10 字节（第 10
字节只能 `0x00`/`0x01`）；1 fixed64 8 字节 LE；5 fixed32 4 字节 LE；2 length-delimited varint
长度 + payload；3/4 start/end-group 嵌套到同字段号 end-group（end key 属于 group 范围不属于
payload）；field number 0 与 wire type 6/7 非法，停止该层剩余成 `<unparsed data>`。

**命名**：parser `protobuf`，根 `Protocol Buffers`；树只显示 wire type 名；标题
`VarintField '1'` 等；原始键 `field_number/wire_type/key/value/length/end_group_field_number`；
派生 `<PayloadKind>/<Text>/<HexPreview>/<FieldCount>/<PayloadLength>/<UnsignedValue>/<SignedValue>`
及 `<ZigZagValue>`/`<DoubleValue>`/`<FloatValue>`；只是无 schema 替代解释。

**分类/范围**：length-delimited：空→`empty`；完整合法可打印 UTF-8（允许 tab/CR/LF，不允许
NUL/其他控制）→`string`；完整 payload 能严格按 wire format 解析→`message`（递归建树）；否则
`bytes`（前 32 字节 Hex）。字段节点 = key+value（length-delimited 含长度 varint；group 含
start/end key）；嵌套 message 为 `Container` 且 payload 必须被子节点覆盖；group payload 排除
end key，无匹配 end-group 延伸到父末尾并报 `TRUNCATED_PAYLOAD`；重复字段号不合并；截断
length-delimited 为 `Unparsed` + 诊断；顶层每 byte 必须落在字段或显式未解析节点内。

**探测/诊断**：无 magic；512 KiB 窗口内完整合法 wire 结构，≥2 字段且有文本/嵌套证据 →
`Strong`；完整但证据弱或窗口切断合法字段尾部 → `Weak`；否则 `NoMatch`；`ProbePriority = 490`
（最低层）。诊断 `INVALID_FIELD_NUMBER`/`INVALID_WIRE_TYPE`/`INVALID_VINT`/
`TRUNCATED_HEADER|PAYLOAD`/`SCHEMA_MISMATCH`/`LIMIT_STRING`/`INVALID_ENCODING`。
**已知坑**：不要把任意 bytes 猜成 message；嵌套 message 必须整个 payload 严格解析；group end
key 不重复计入子节点；packed repeated/map/oneof/enum/默认值需要 `.proto`；不要提高优先级抢 magic。

## 16. NBT（Named Binary Tag，Minecraft）

**规范**：minecraft.wiki NBT format；只支持**无压缩** NBT。

**命名/结构**：parser `nbt`，根 `Named Binary Tag`；树只显示规范 tag 类型名
`End/Byte/Short/Int/Long/Float/Double/ByteArray/String/List/Compound/IntArray/LongArray`；
名称/索引在右侧标题（`Compound 'root'`、`Int '[0]'`）；原始字段 `type`（`1 (TAG_Byte)`）、
`name`、`value`、`length`、`element_type`；派生 `<Index>/<ElementType>/<HexPreview>/
<PreviewValues>/<ChildCount>/<EndTagPresent>/<RawBits>`。全部多字节整数/浮点 big-endian；
命名 tag = u8 type + u16 名称长度 + UTF-8 名称 + payload；List = u8 元素类型 + i32 数量 + 无名
元素（type 0 + count 0 为空列表）；Compound = 命名 tag 序列 + `TAG_End`（End 属于范围但不是
子节点）；根通常是 Compound，名称可为空。

**范围/探测**：根是合成节点，其下实际根 tag，之后字节 `<trailing data>`；compound 范围含最后
End 但 payload 排除 End；列表元素只覆盖 payload；大数组不逐元素建节点，只给长度与有界预览；
截断/负长度 → `Unparsed` + 诊断；缺 End → 保留子节点、范围到父末尾 + `TRUNCATED_CHILD`。
探测无 magic；要求根 tag 为 Compound，512 KiB 窗口内完整覆盖文件 → `Strong`；窗口在 tag 中间
结束或根后有 trailing → `Weak`；gzip/zlib 首字节、MCA 区域表、非 compound 根或非法结构 →
`NoMatch`；`ProbePriority = 500`（比 Protobuf 高 10 点）；压缩 NBT/MCA 落 Raw。

**已知坑**：按标准 UTF-8（不处理 Java modified UTF-8）；`TAG_End` 不是独立节点；列表元素
没有名称；数组长度是 i32，负值必须诊断；不要把 gzip/zlib NBT 或 MCA 表当无压缩 NBT。

## 17. MPEG Audio (MP3)

**规范**：ISO/IEC 11172-3、13818-3；ID3v2.2/2.3/2.4、ID3v1/1.1、APEv2。

**命名/结构**：parser `mp3`，根 `MPEG Audio Layer III`；树只有 `ID3v2`、`AudioFrames`、
`ID3v1`/`ID3v1 extended`/`APEv2` 和 `<unparsed data>`；帧节点 `Frame[n]`，首个 VBR 帧为
`VbrHeader`；字段用规范位域名，派生 `<FrameLength>`/`<SamplesPerFrame>`/`<FrameDurationSeconds>`。
可选 `ID3v2`（`ID3` + 版本 + flags + 4 字节 synchsafe size；v2.4 footer flag 额外 10 字节），
内容交共享 `Id3Parser`；帧头 11 bit sync + version/layer/protection/bitrate/sampling/padding/
private/channel_mode/mode_extension/copyright/original/emphasis；尾部 `TAG` 128 字节、
`TAG+` 227 字节、`APETAGEX` 32 字节 footer（flags bit31 表示带 32 字节 header）。

**帧长/VBR**：Layer I `(12 * bitrate / samplerate + padding) * 4`；Layer II
`144 * bitrate / samplerate + padding`；Layer III `144 * ... + padding`（MPEG-1）或
`72 * ... + padding`（MPEG-2/2.5）；每帧样本 384/1152/1152 或 576。`Xing`/`Info` 位于头部后
`4 + side_information` 字节（MPEG-1 单声道 17、非单声道 32；MPEG-2 单声道 9、非单声道 17）；
`VBRI` 固定在头部后 36 字节；只读声明的 `Frames`/`Bytes`/`Quality`，TOC 记
`<TableOfContentsLength>`。

**探测/树（D-058）**：无强制 magic；连续 **3** 个帧头且版本/层/采样率一致才算 `Strong`
（bitrate 可随 VBR 变化）；合法 `ID3v2` 后无帧链为 `Weak` 只解析标签，标签后非音频字节为
`<trailing data>`（`TRUNCATED_CHILD` 说明只解析了标签）；签名非法 `ID3`（版本 0/0xFF、非
synchsafe 长度、越界）仍 `NoMatch`；`ProbePriority = 690`。

**已知坑**：`bitrate_index=0` free format 无长度，报 `INVALID_LENGTH` 并停止；`bitrate_index=15`、
version/layer 保留值非法；frame sync 是 11 bit；Layer I/II/III 与 MPEG-1/2/2.5 查表不同；
ID3v1 固定宽度文本空格/NUL 填充，ID3v1.1 用 comment 最后两字节 track；APEv2 全 LE，tag size
已含 footer；标签后无帧链只解析标签是 D-058 预期行为不是缺陷。

## 18. CRI USM (Sofdec2)

**规范**：非公开格式，依据社区逆向资料（MultimediaWiki、ReverseEngineering.wiki、vgmstream
`crid.c`/`cri_utf.c`、FFmpeg `usmdec.c`）。

**命名/结构**：parser `usm`，根 `CRI USM (Sofdec2)`；chunk 节点 `CridHeader`/`VideoChunk`/
`AudioChunk`/`AlphaChunk`/`SubtitlesChunk`；`@UTF` 表为 `CriTable`；字段用资料原始键名
（`Length`/`HeaderSize`/`PaddingSize`/`ChannelNumber`/`ChunkType`/`FrameTime`/`FrameRate`）。
chunk = 8 字节前缀 + 声明长度：`ChunkSignature`(4CC `CRID`/`@SFV`/`@SFA`/`@ALP`/`@SBT`)、
`Length`(u32 BE，不含 8 字节前缀，含 header+payload+padding)、`HeaderSize`(u16 BE，从 0x08 起算，
payload 起点 `offset + 8 + HeaderSize`)、`PaddingSize`(u16 BE)、`ChannelNumber`(u8)、empty(u8)、
`ChunkType`(u16 BE；0 data/1 header/2 comment/3 seek)、`FrameTime`(u32 BE)、`FrameRate`(u32 BE)、
reserved(8)。

**`@UTF` 表**：`@UTF`(4) + `Size`(u32 含 8 字节前缀) + `Version`(u16 0/1) + `RowsOffset`(u16 +8) +
`StringsOffset`(u32 +8) + `DataOffset`(u32 +8) + `NameOffset`(u32 相对字符串池) + `ColumnCount`(u16) +
`RowWidth`(u16) + `RowCount`(u32)；schema 从 0x20 起，每列 1 字节 `flags|type` + u32 列名偏移；
flags 0x10 name/0x20 constant/0x40 row；type 0x00 u8…0x0A string/0x0B data(offset+size)/0x0C
128-bit；顺序 schema → rows → strings → data。已知表 `CRIUSF_DIR_STREAM`（CRID 头）、
`VIDEO_HDRINFO`/`AUDIO_HDRINFO`（header 块）、`VIDEO_SEEKINFO`/`AUDIO_HEADER`（seek 块）。

**范围/限制/坑**：chunk 覆盖签名到 `Length` 末尾（含 padding）；`@UTF` 表覆盖表本体，表后对齐
字节为 `<padding>`；`ChunkType=2` 是纯文本注释不产生 Note；`@UTF` 所有声明行完整输出（D-048），
仅声明 `RowCount × RowWidth` 超出 rows section 时报 `SCHEMA_MISMATCH` 并改用可容纳行数。
不解析基本流（MPEG-2/H.264/VP9、ADX/HCA、字幕）；不实现解密；不做表间引用/`avbps` 语义校验。
`HeaderSize` 从 0x08 起算（CRID 头实际 payload `offset+0x20`）；`Length` 不含 8 字节前缀但含
padding；`RowOffset` +8 修正；`RowWidth` 可能小于行内列宽和（HCA v3 bug），按列偏移定位不假设
总宽；`String` 列 4 字节是字符串池偏移不是长度；`Data` 列是 offset+size 两个 u32。

## 19. GGUF (GGML Universal File)

**规范**：ggml-org/ggml `docs/gguf.md`；类型码以 `include/ggml.h` 的 `enum ggml_type` 为准，
块大小参考 `ggml-common.h` 的 `type_traits`。

**命名/结构**：parser `gguf`，根 `GGUF (GGML Universal File)`（有 architecture 时标题
`GGUF (<arch>)`）；节点 `Header`/`Metadata`/`TensorInfo`/`TensorData`/`<padding>`；字段用规范
原始键名（`version`/`tensor_count`/`metadata_kv_count`/`key`/`value_type`/`value`/`name`/
`n_dimensions`/`dimensions[n]`/`type`/`offset`）。magic `GGUF`(4)；`version` u32（当前 3）；
`tensor_count` u64；`metadata_kv_count` u64；metadata key(u64 长度 + UTF-8) + value_type(u32) + value；
tensor_info name + `n_dimensions`(u32) + dimensions(u64) + type(u32) + offset(u64)；padding 补齐到
`general.alignment`（默认 32，必须 8 的倍数）；tensor_data 每项 offset 相对 tensor_data 起点。
元数据类型 0 u8…12 f64（9 array 元素类型 u32 + 数量 u64，允许嵌套）。字节序由 `version` 字在
哪种字节序下落在 1..3 决定。张量类型 0 F32…43 F8_E4M3（见代码表）；派生 `<ElementCount>`/
`<BitsPerWeight>`/`<WeightDataLength>`（未知类型不猜）。

**限制/坑**：不读取/解码权重；不解析 chat_template Jinja；不校验 offset 对齐/重叠（D-028）；
`version` u32 与两个 u64 计数读取顺序不能错；`n_dimensions` 文档上限 4；数组可嵌套；
`general.alignment` 缺省 32 不是 1；tensor offset 相对 tensor_data；数组元素全部输出，截断只
可能来自 `ParseLimits.MaxDataLines`。

## 20. PE/COFF（EXE / DLL）

**规范**：Microsoft PE Format（PE and COFF Specification）；常量/结构名来自 `WINNT.H`；
资源目录三级结构见同文档 Resource Directory。

**命名/结构**：parser `pe`，根 `Portable Executable (PE)`（有 COFF 头标题 `PE (<Machine>)`，
纯 DOS 映像 `MZ (DOS executable)` 或 `MZ (New Executable (16-bit) header)`）。树：
`DosHeader`(0x40) → `DosStub`（`e_lfanew` 前字节，可含 Rich header 不解析）→ `Signature` `PE\0\0` →
`CoffHeader`(0x14) → `OptionalHeader`（PE32 0x60/PE32+ 0x70，Magic `0x10B`/`0x20B`）→ 16 个数据
目录节点（规范名 `ExportTable`/`ImportTable`/`ResourceTable`/`ExceptionTable`/`CertificateTable`/
`BaseRelocationTable`/`Debug`/`Architecture`/`GlobalPtr`/`TlsTable`/`LoadConfigTable`/`BoundImport`/
`ImportAddressTable`/`DelayImportDescriptor`/`ClrRuntimeHeader`/`Reserved`）→ `SectionHeader[n]`(0x28)
→ 头部对齐 `<padding>` → 各节原始字节（按 `PointerToRawData` 排序）→ `<overlay>`。数据目录字段是
原始 `VirtualAddress`/`Size` + 派生 `<FileOffset>`（RVA→节映射）；**证书表是唯一存文件偏移的
目录**，不走 RVA 换算。

**RVA 映射/`.rsrc`**：先看 `SizeOfHeaders` 头部映射，再按 `VirtualAddress + max(VirtualSize,
SizeOfRawData)` 找节，`delta >= SizeOfRawData` 表示落在节零填充尾部无文件字节；找不到只显示 RVA
不报警（D-028）。`.rsrc` 为独立 `Container`，子节点按物理偏移平铺：`ResourceDirectory`（0x10 头 +
8 字节项）、`ResourceString`（0x8000_0000 标记指向 UTF-16LE 名）、数据条目（节点名
`RT_ICON/1/1033`，字段 `OffsetToData`/`Size`/`CodePage`/`Reserved` + 派生 `<FileOffset>`/
`<Language>`）；其余字节 `<unparsed data>`；按 Level 展开类型/名称/语言，每层重复偏移去重。

**纯 DOS/NE**：`MZ` 后 `e_lfanew` 不指向 `PE\0\0` 时只解析 DOS 头，其余整块 `<unparsed data>` +
`UNPARSED_PAYLOAD` Note；`NE`/`LE`/`LX` 只在标题标出签名类型，16 位结构不解析。

**已知坑/不做**：`e_lfanew` 必须 ≥0x40 且 ≤ len-4；`SizeOfOptionalHeader` 可能小于固定长度，
节表仍按固定长度定位；`PointerToRawData` 与表顺序不一致时按偏移排序，重叠裁剪；`SizeOfRawData`
超文件截断 + `TRUNCATED_PAYLOAD`；`NumberOfRvaAndSizes` 可小于 16 或超出声明空间，都以
`SizeOfOptionalHeader` 为准。不反汇编、不展开导入/导出名与 thunk、不解析资源内容、不展开 CLI
元数据、不做套壳/熵/可疑度判断、不扫描嵌入物、不做跨字段校验（D-028、D-050）。

## 21. CLIP STUDIO PAINT（.clip）

**规范**：CELSYS 未公开格式；结构来自公开读取器研究与真实文件实测（3 样本，151–176 MB）。

**命名/结构**：parser `clip`，根 `CLIP STUDIO PAINT (CLIP)`；节点 `FileHeader`/`HeaderChunk`/
`BlockData`/`SqliteChunk`/`FooterChunk`/`Tile[n]`/`BlockStatus`/`BlockCheckSum`。所有整数 BE
无符号（除注明）：`CSFCHUNK`(8) + `FileSize` u64 + `FirstChunkOffset` u64（实测 24）+ chunk[]
（8 字节 ASCII tag + u64 body 长度 + body）：`CHNKHead`（body 40 字节：u64 256 / u64 SQLi 绝对
偏移 / u64 标识长度(16) / 16 字节标识）、`CHNKExta`（u64 标识长度(40) + `extrnlid`+32 hex +
u64 载荷长度 + 载荷）、`CHNKSQLi`（完整 SQLite 3 镜像）、`CHNKFoot`（长度 0）；下一 chunk 位置
`当前位置 + 16 + body 长度`。

**块容器（CHNKExta 载荷）**：`BlockDataBeginChunk`（4 字节总长度含自身、4 字节字符数(19)、
38 字节 UTF-16BE 标签、4 字节块序号、12 字节瓦片属性、4 字节有无数据、[4 字节外长、4 字节内长
（唯一 LE 字段）、zlib 数据]）、`BlockDataEndChunk`（4 字节字符数(17)、34 字节 UTF-16BE 标签）、
`BlockStatus`/`BlockCheckSum`（标签 + 12 / 元素数 / 元素宽度 / 元素数组 32 位 BE）。瓦片属性
`u16 通道数 / u16 保留 / u32 宽 / u32 高`；zlib 不展开，`<UncompressedLength>` 是
`通道数 × 宽 × 高` 的算术结果。载荷分类只看前缀：`BlockDataBeginChunk` 标签→块容器；LE u32 ==
载荷长度−4 且后接 `78` zlib 头→TrackActionMixer 压缩块；BE u32 == 长度−4 且后接 `78`→
TimeLapseBlob；`RIFF`→WAVE；`ID3`/`FF Ex`→MP3；偏移 4 处 `CLIP_STUDIO_3D_DATA2`→3D。

**内嵌 SQLite**：直接读页 B-tree（页大小 512–65536，`SQLite format 3\0` 头），不复制/不写回；
只走 table b-tree leaf(0x0D) 与 interior(0x02/0x05)，索引叶(0x0A) 跳过；记录按 serial type 解码；
溢出页不拼接（本地前缀显示 + 标记该行溢出）；表列名从 `CREATE TABLE` 文本解析按列名取值，
不依赖列位置（样本列数与顺序会变）。

**已知坑/限制**：`CHNKHead` SQLi 偏移必须是真实 chunk 起点，不符只报诊断；`BlockStatus`/
`BlockCheckSum` 数组长度是块数、值在容器内统一，只给 `<Summary>` 与去重值；`BlockDataBeginChunk`
是唯一带总长度标签，其余只有字符数；外长/内长连续 u32，内长为 LE，按 `buffer[4..]` 取。
不展开瓦片像素（不 inflate）、矢量/文本/3D/时间轴对象体、`ParamScheme`/`ElemScheme` 语义；
不校验 Adler-32/SQLite integrity_check；未知 chunk tag/列保持 `Unparsed`（D-051）。

## 22. HTML / XML / SVG

**规范**：HTML Living Standard（void 元素、可省略结束标签、raw text）；XML 1.0；SVG 2；
三者共用扫描器，方言只影响容错规则。

**命名/结构**：parser `markup`，显示名 `Markup`，根 `document`；节点名即标签名（含自定义元素与
命名空间前缀）；每个标签是一块，嵌套跟随标签结构；容器节点范围内子元素间空隙（start tag、
正文、结束标签）由 `<text>` 合成节点显式覆盖；元素后的对齐空白并入元素本身。

**字段/编码**：`name`、每个属性一项（保留引号与否）、`<AttributeCount>`、`<ContentLength>`；
叶子元素另有 `<TextLength>` 与 `content`（只覆盖 start tag 与结束标签之间的正文；元素范围延伸
到结束标签和并入尾部空白）；注释/CDATA 节点有 `comment`/`cdata` 与 `<TextLength>`，标题
`Comment`/`CDATA`；文本换行转义 `\r`/`\n`；BOM 不算内容。方言判定：扩展名 `.html/.htm/.xhtml`→
HTML，`.svg`→SVG，`.xml/.xsd/.xsl/.xslt/.plist/.rss`→XML；首个标签 `<!doctype`/`<html`/`<head`/
`<body`→HTML，`<svg`→SVG，`<?xml`→XML，其他开标签→XML。编码先看 BOM（UTF-8/UTF-16LE/BE），
再看 XML 声明或 HTML `<meta charset>`/`http-equiv`，否则 UTF-8；声明的编码无法识别也回退 UTF-8；
legacy 代码页经 `CodePagesEncodingProvider`（gbk/big5/shift_jis/euc-jp 可读）；根节点 `<Encoding>`
显示实际编码与来源；非法字节整段 hex + `INVALID_ENCODING`。

**容错/HTML**：结束标签缺失 `TRUNCATED_CHILD` warning 并在下一个同级标签/文件末尾结束；
未加引号属性值接受；引号缺失 `INVALID_ENCODING` warning 读到文件末尾；游离结束标签
`SCHEMA_MISMATCH` note 并入当前节点；正文夹二进制照常作为正文。HTML void 元素不进栈；
`script`/`style`/`textarea`/`title` 原文吞到自身结束标签；`p`/`li`/`td`/`tr`/`option` 等可省略
结束标签；XML/SVG 不使用这些规则。1 MiB 滑动窗口顺序扫描，不缓存正文；构建节点/范围传播迭代
实现。不做实体展开、CSS/JS 解析、DOM 规范化、编码探测；base64 正文与超长属性只按 `ParseLimits`
显示前缀（D-053）。

## 23. Blu-ray MPLS / CLPI

**规范**：BDA Blu-ray Disc Read-Only Format（header 5.3、PlayList 5.4、PlayListMark 5.5、
ClipInfo 5.6、SequenceInfo 5.7、ProgramInfo 5.8、CPI 5.9、ClipMark 5.10）；结构对照 libbluray
`mpls_parse.c`/`clpi_parse.c`。

**通用**：两者都是大端，开头 8 字节 `type_indicator`（4 字母 + 4 位 ASCII 版本）；`MPLS`
header = 3 个 u32 偏移 + 20 字节 reserved，`CLPI` header = 5 个 u32 偏移 + 12 字节 reserved，
首个 section 都从偏移 40 开始。MPLS 树：`Header` → `AppInfoPlayList` → `PlayList`（含
`PlayListHeader`/`PlayItem[n]`/`SubPath[n]`）→ `PlayListMark` → 可选 `ExtensionData`；CLPI 树：
`Header` → `ClipInfo` → `SequenceInfo` → `ProgramInfo` → `CPI` → `ClipMark` → 可选
`ExtensionData`；未覆盖区间为 `<padding>`。PlayItem/SubPath 按自身长度前进。

**已知坑**：PlayItem flags 11 位 reserved + 1 位 `is_multi_angle` + 4 位 `connection_condition`
（u16 读时多角度位在 bit 4）；`still_time` 在 `still_mode != 1` 时是 reserved；STN stream 两段
长度都是 **u8**；secondary audio/video 引用表在两段之后，奇数条数后跳 1 字节对齐；`STN_table`
的 u16 长度不含自身 2 字节；CPI EP map 偏移基准点是 **`CPI_type` 字之后**（差 2 字节就读错）；
`number_of_EP_fine` 是 18 位跨两个 16 位字；coarse 8 字节/fine 4 字节（不是 3 字节）；ClipInfo
reserved 是 **2 字节**；ProgramInfo 的 ISRC 在属性长度**之内**；`ClipMark` 长度可为 0（无
`number_of_marks` 字段）；不解析 `ExtensionData`（3D/PiP/SS），不解释 MPLS↔CLPI 引用，不校验
时间区间与编号一致性（D-028、D-056）。

## 24. Wwise SoundBank（BNK）

**规范**：Wwise SoundBank 为社区逆向格式（648 个真实样本均为版本 150），对照 ltk_wwise
`BankHeader`、wwiser 字段与真实样本；Audiokinetic 未公开正式格式规范。

**范围/结构**：顶层为小端 chunk 序列 `4CC + u32 size + payload`，chunk 大小不含 header，样本无
chunk 间对齐填充。`BKHD` 为银行头：`dwBankGeneratorVersion`、`dwSoundBankID`、`dwLanguageID`、
`uAlignment`/`uAltValues`、`dwProjectID`；版本 ≥ 143 追加 `dwBankType` 与 16 字节 Hash，超出
所需长度的尾部为 `<PaddingLength>`。`DIDX` 为 12 字节条目 `(mediaId, offset, size)`，offset 相对
`DATA` payload 起点。`DATA` 按 DIDX 映射切成 `Media[n]` 容器，媒体范围交给 `RiffDocumentParser`
有界解析（节点偏移保持绝对，子节点复用 RIFF 规则）；媒体间零字节间隙为 `<padding>`、非零为
`<unparsed data>`。`HIRC` 为 `u32` 对象数 + 对象 `(u8 type, u32 size, payload)`，只建立对象头
节点并显示类型/长度/对象 ID。未知 chunk 与已知但未实现 chunk 保持 `Unparsed`（已知块用
`<UnparsedPayloadLength>`，未知块用 `<PayloadLength>` + Note）。根节点 `Wwise SoundBank (BNK)`。

**已知坑**：DIDX 条目可能乱序、重叠或越界；按 offset 排序后跳过重叠/越界条目并报格式诊断。
部分预取媒体的 DIDX size 小于内嵌 RIFF 声明大小，按媒体范围有界解析并保留 `TRUNCATED_PAYLOAD`
警告（样本 8 个条目，RIFF 与 data 各一条）。HIRC 对象体不解码；未知对象类型名为
`HircObject0xNN`。`BKHD` 版本 < 143 仅 20 字节基础头，版本 ≥ 143 需要 40 字节。`DATA` 无 DIDX
时整块 `<unparsed data>`。DIDX/HIRC 表循环受 `MaxDataLines` 限制，超限报 `LIMIT_RECORDS`。

**探测**：偏移 0 为 `BKHD`，声明大小 ≥ 20、版本非 0 且可放入文件时为 `Strong`；头截断、尺寸
过小、版本 0 或声明越界为 `Weak`。`ProbePriority = 945`。PCK 的 Bank 条目通过
`BnkDocumentParser.ParseEmbedded` 复用本解析器。

## 25. Wwise File Package（PCK）

**规范**：Wwise File Package（`AKPK`）为社区逆向格式，对照 bnkextr、wwiser/wwiser-utils
与真实样本；Audiokinetic 未公开正式格式规范。439 个真实样本均为版本 1、带 External 表。

**范围/结构**：小端头为 `AKPK` + `headerSize` + `version` + `languagesSize` + `banksSize` +
`streamsSize` + 可选 `externalsSize`；`headerSize` 不含 magic 与自身（实际数据起点
`8 + headerSize`）。旧包无 External 表时 `headerSize = languages + banks + streams + 16`，
现代包为 `... + externalsSize + 20`。头后依次是语言表、Bank 表、Stream 表、可选 External 表：
语言表为 `count` + `(nameOffset, languageId)` 数组 + NUL 结尾名称（样本 UTF-16LE，兼容窄
UTF-8）；Bank/Stream 表为 `count` + 20 字节条目 `(id u32, blockSize, size, startBlock,
languageId)`；External 表条目 24 字节（`id u64` + 同样四个 u32）。数据偏移
`startBlock * max(blockSize, 1)`；样本 `blockSize` 均为 1，数据条目从数据起点连续排列、无间隙。
树为根 `Wwise File Package (PCK)` → `Header`（`PackageHeader`、`Languages`、`BankIndex`、
`StreamIndex`、`ExternalIndex`）与 `Data`；索引表每项为独立叶子，`Data` 按文件偏移排序，
Bank 条目用 `BnkDocumentParser` 有界入口嵌套 BNK 子树，Stream/External 条目用
`RiffDocumentParser` 有界入口嵌套 RIFF（WEM）子树；未覆盖区间显式 `<padding>`/`<unparsed data>`。
`StreamIndexEntry` 与 `ExternalIndexEntry` 额外显示 `<Entry>` = 条目 ID 的十进制值（其他解析工程按此 ID 重命名 WEM）。

**已知坑**：样本 439 个 PCK 共 184,559 个 Bank、41,487 个 Stream、287,713 个 External；
Bank 条目全部以 `BKHD` 开始，Stream/External 全部以 `RIFF` 开始，但嵌套 BNK 内部仍有少量
非 RIFF 媒体与预取截断媒体，复用 BNK 解析时保留其 `INVALID_SIGNATURE`/`TRUNCATED_PAYLOAD`
诊断。越界/重叠数据条目跳过数据节点并报格式诊断，索引表条目仍保留；截断条目按可用范围
有界解析；表循环受 `MaxDataLines`、语言名受 `MaxStringBytes` 限制。

**探测**：偏移 0 为 `AKPK`，头大小与各表大小一致、版本为 1 且头可放入文件时为 `Strong`；
头截断、表大小不一致、版本非 1 或声明越界为 `Weak`。`ProbePriority = 955`。

## 26. GIF

**规范**：GIF87a/GIF89a（CompuServe Graphics Interchange Format）及 GIF89a 扩展块。

**范围/结构**：6 字节 `Header`（`GIF87a`/`GIF89a`）+ 7 字节 `Logical Screen Descriptor`（宽、高、
packed、背景色索引、像素宽高比）+ 可选 `GlobalColorTable`（`3 * 2^(N+1)` 字节）+ 平铺块直到
`Trailer`（`0x3B`）。块：`0x2C` Image Descriptor（10 字节：left/top/width/height/packed）+ 可选
`LocalColorTable` + LZW Minimum Code Size 字节 + 数据子块链（长度 1..255 + 数据，`0x00` 终止）；
`0x21` 扩展（label + 数据子块链，`0x00` 终止）：`0xF9` Graphic Control（packed、delay、透明色
索引）、`0xFF` Application（11 字节 identifier/auth code，`NETSCAPE2.0` 解析 Loop Count）、`0xFE`
Comment、`0x01` Plain Text；未知扩展保持 `Unparsed`。`Comment` 扩展将各数据子块的字节合并后按
无声明编码规则预测文本（严格 UTF-8 → Windows-1252；规范建议 7-bit ASCII），字段 `Comment` +
`<TextByteLength>`，超 `MaxStringBytes` 只显示前缀并报 `LIMIT_STRING`；Plain Text 仅给子块计数与
数据长度。图像数据允许跨越任意多个子块，整段
（最小码大小 + 所有子块 + 终止块）合并为一个 `ImageData` 叶子，LZW 压缩数据不解码，只给
`<SubBlockCount>`/`<CompressedDataLength>`。色表按 RGB 条目输出（受 `MaxDataLines` 限制）。

**已知坑**：截断的头部/色表/描述符/子块、未知 introducer、零填充与 Trailer 后尾随数据均保留显式
节点并报格式诊断；扩展子块与图像数据子块共用同一子块扫描规则；Graphic Control 块大小应为 4、
Application 头部块大小应为 11，不符只报格式诊断。

**探测**：完整 6 字节 `GIF87a`/`GIF89a` 为 `Strong`；仅匹配签名前缀为 `Weak`；其他 `GIFxx` 为
`NoMatch`。`ProbePriority = 965`。

## 27. IVF

**规范**：IVF 无正式发布规范；布局对照 libvpx/libaom `ivfenc`、FFmpeg 与社区文档。376 个样本
均为版本 0、`headerLength` 32、`VP90`。

**范围/结构**：32 字节 `FileHeader`：`DKIF` 签名、`version`(u16)、`headerLength`(u16)、`codec`
FourCC、`width`(u16)、`height`(u16)、`timebaseDenominator`(u32)、`timebaseNumerator`(u32)、
`frameCount`(u32)、`unused`(u32)，全部小端。帧从 `headerLength` 处开始：12 字节帧头
（`size` u32 + `timestamp` u64）+ `size` 字节压缩数据；`Frame[n]` 叶子覆盖帧头与数据，压缩数据
不解码，字段为 `size`、`timestamp` 与派生 `<PayloadLength>`。`headerLength` > 32 的额外头字节
显式 `<padding>`/`<unparsed data>`；< 32 报 `INVALID_LENGTH` 并以 32 字节头继续。

**已知坑**：`frameCount` 只是提示，`0`/`0xFFFFFFFF` 为未知占位（FFmpeg 管道输出），其他值与
实际帧数不符报 `SCHEMA_MISMATCH`。帧率由 `timebaseDenominator / timebaseNumerator` 派生为
`<FrameRate>`（`0.###` 最多 3 位小数，如 30000/1000 → `30`，24000/1001 → `23.976`）；任一方为 0
时报 `INVALID_LENGTH` 且不生成该派生值。帧数据声明超出可用范围时保留截断 `Frame[n]` 并报
`TRUNCATED_PAYLOAD`；不足 12 字节的尾随、全零填充、额外头字节均显式节点；不校验时间戳单调性
或解码帧内容。

**探测**：`DKIF` + 版本 0 + `headerLength` ≥ 32 且不超过文件为 `Strong`；前缀残缺、头截断、版本
非 0 或 `headerLength` 非法为 `Weak`。`ProbePriority = 962`。

## 28. FMOD SoundBank（FSB5）

**规范**：FMOD FSB5 无官方公开规范；布局对照 vgmstream `fsb5.c`、Fmod5Sharp 与社区文档。
12 个真实样本均为版本 1、codec 15（Vorbis）、单样本、无名称表。

**范围/结构**：小端 base header 版本 1 为 60 字节、版本 0 为 64 字节：`FSB5`、`version`、
`sampleCount`、`sampleHeadersSize`、`nameTableSize`、`sampleDataSize`、`codec`、`reserved`(0x1C)，
版本 1 追加 `flags`(0x20)、16 字节 `hash`(0x24)、8 字节 `subHash`(0x34)；版本 0 为 0x20/0x24
两个未知字段、hash 在 0x28、subHash 在 0x38。文件总大小应等于
`baseHeaderSize + sampleHeadersSize + nameTableSize + sampleDataSize`。`SampleHeaders` 为变长记录：
8 字节 `mode`（bit0 extra chunks；bits1–4 采样率索引；bits5–6 声道码；bits7–33 数据偏移 / 32；
bits34–63 样本帧数）+ 若干 extra chunk（u32：bit0 继续、bits1–24 长度、bits25–31 类型 + payload）；
样本头区按 32 字节边界零填充。可选 `NameTable` 为 `sampleCount` 个 u32 名称偏移（相对表起点）+
NUL 结尾名称。`SampleData` 中各样本数据偏移相对数据区起点，范围到下一个样本偏移或数据区末尾；
codec 压缩数据不解码。

树为 `FileHeader`、`SampleHeaders`（`SampleHeader[n]`）、可选 `NameTable`、`SampleData`（`SampleData[n]`）。
Extra chunk 解析常见类型：1 声道（u8）、2 采样率（u32）、3 loop start/end（u32 对）、11 Vorbis
（CRC32 + seek table 大小）；其余类型保留 type/size 与 Hex。codec 名称映射 0–17（Vorbis/FADPCM/Opus 等）。

**已知坑**：offset 0x1C 在社区文档中记为 zero，但 12 个样本均为 1；字段保留为 `reserved` 原值，
不据此报诊断。样本头区有 32 字节对齐填充；数据偏移越界或重复报 `INVALID_LENGTH`；总大小不符报
`SCHEMA_MISMATCH`；截断 sample header/extra chunk、尾部字节显式节点。FSB5 的 Vorbis 数据是去掉
Ogg 页与 setup header 的原始包，不能直接当 Ogg 解析。表循环受 `MaxDataLines`、名称受
`MaxStringBytes` 限制。

**探测**：`FSB5` + 版本 0/1 + 各 section 大小之和等于文件大小时为 `Strong`；前缀残缺、头截断、
版本非法或总大小不匹配为 `Weak`。`ProbePriority = 958`。

## 29. Windows MiniDump（MDMP）

**规范**：Microsoft `minidumpapiset.h` / `MINIDUMP_HEADER`、`MINIDUMP_DIRECTORY` 与各流结构。
3 个真实样本版本字段均为 `0xA05DA793`（低 16 位 `0xA793` 为 MiniDump 版本，高 16 位为
实现版本），流目录 RVA 为 32。

**范围/结构**：32 字节头：`MDMP`、`Version`、`NumberOfStreams`、`StreamDirectoryRva`、`CheckSum`、
`TimeDateStamp`、`Flags`(u64)；`TimeDateStamp` 派生 `<TimeDateStampUtc>`。目录位于
`StreamDirectoryRva`，每项 12 字节 `(streamType, dataSize, rva)`；树为根 → `Header` →
`StreamDirectory`（`StreamDirectoryEntry[n]`）→ 各流节点，流按 RVA 排序，目录后到流数据之间的
流数据与引用数据之外未覆盖区间为显式 `<padding>`/`<unparsed data>`。

已解析流：`ThreadListStream`（`Thread[n]`）、`ModuleListStream`（`Module[n]`，含 VS_FIXEDFILEINFO、
`<ModuleName>`）、`MemoryListStream`（`MemoryRange[n]`）、`Memory64ListStream`（`MemoryRange64[n]`）、
`UnloadedModuleListStream`（`UnloadedModule[n]`）、`ThreadNamesStream`（`ThreadName[n]`，含 `<Name>`）、
`MemoryInfoListStream`（`MemoryInfo[n]`）、`ExceptionStream`、`SystemInfoStream`（含 `<CSDVersion>`）、
`MiscInfoStream`（前 24/44/60/232/752/832/1364 字节分版本解析，含 BuildString/DbgBldStr/XState 长度/
ProcessCookie）、`SystemMemoryInfoStream`（BasicInfo）、`ProcessVmCountersStream`（Revision 2 布局）、
`CommentStreamA`/`CommentStreamW`（文本）。`Thread` 标题用 `0x` ThreadId；`Module`/`MemoryRange`
等保持记录节点名。

**引用数据**：内存范围、模块名/CV/杂项记录、线程上下文/栈、异常上下文、CSD 版本、卸载模块名、
线程名字符串等按 RVA 建为根级命名数据节点（`MemoryData[n]`、`ModuleName[n]`、`ModuleCvRecord[n]`、
`ThreadContext[n]`、`ExceptionThreadContext`、`SystemInfoCSDVersion` 等），字段给 `<PayloadLength>`
及 `<StartOfMemoryRange>`/`<ThreadId>`；被内存范围完整包含的线程栈不重复建节点，数据本身不解码。
3 个真实样本解析后仅剩每文件 12 字节零对齐 `<padding>`，其余全部覆盖。

**已知坑**：流目录中的 `UnusedStream` 零项保留为目录条目但不生成流节点；样本存在 12 字节零对齐
间隙；自定义流（样本 `0x47670001` 12 字节、`0x47670002` 776 字节且全零）无公开结构，保持
`Unparsed`；`MiscInfoStream` 版本 5 长度 1364，TimeZone 172 字节、BuildString 260
WCHAR、DbgBldStr 40 WCHAR、XStateData 528 字节、ProcessCookie 在 1360；`SystemMemoryInfo` 的
BasicInfo 为 packed 偏移（MinimumUserModeAddress 在 28）。表循环受 `MaxDataLines`、字符串受
`MaxStringBytes` 限制；截断/越界流与目录仅报格式诊断，不重建调用栈、不反汇编。

**探测**：`MDMP` + 版本低 16 位 `0xA793` + 流目录在文件内为 `Strong`；前缀残缺、头截断、版本不符
或流目录越界为 `Weak`。`ProbePriority = 963`。

## 30. RawData

- 无规范；未知格式/损坏文件兜底，不抛异常。
- 根节点下单个 `Data` 节点覆盖整个文件；仍惰性读取，不整块进内存。
- 报告标明“未识别格式”。

## 31. 内嵌 ID3 / EXIF / ICC

不是顶层探测目标，由容器在对应位置调用。

- **ID3v2**：入口 RIFF `id3 `（WAVE）、MP3 文件头；支持 v2.2/2.3/2.4、tag header/extended
  header/footer/frames（`frame[n].`）；synchsafe 尺寸、unsynchronisation、帧编码；压缩/加密帧
  只保留 payload；v2.4 优先 synchsafe，合法帧边界时才接受普通 BE；CHAP/CTOC 子帧复用帧循环；
  APIC 只标注类型与长度；文本按帧 encoding 解码，非法序列显示 `\xNN`，控制字符按 `03` §7 转义。
- **EXIF**：入口 JPEG APP1（跳过 `Exif\0\0`）、PNG `eXIf`（直接 TIFF header）、PSD 1058/1059、
  Canon `CNDA` 内 APP1；结构 TIFF header → IFD0 → IFD1 链、Exif/GPS/Interop 子 IFD；offset
  相对 TIFF header；越界/循环 IFD/大字符串有保护；字段名用官方标签名（`IFD0.Make`、`ByteOrder`、
  `TIFFMagic`、`IFDOffset`）；MakerNote 只识别签名并标注未解析；缩略图只做范围检查；GPS 生成
  `Computed.GPSPosition`。
- **ICC**：入口 PNG `iCCP`（zlib 解压后）、JPEG APP2 单段、PSD 1039；128 字节 header → tag
  count(u32) → tag table（12 字节项）→ tag payload；字段用规范原名（`Profile size`/
  `Preferred CMM type`/`Profile version`/`Profile/device class`/`Data colour space`/
  `Profile connection space (PCS)`/`Rendering intent`/`Profile ID` 等）；tag 数据用 `Tag[n].`；
  常见 tag type `XYZ/curv/para/text/desc/mluc/sig /sf32/ui32/ui16/ui08/dtim/meas/view/chrm`
  解析为字段；LUT 类只解析通道数、矩阵、网格声明与 CLUT precision；未知 tag type 只给 Note；
  不做颜色变换/跨 tag 一致性；JPEG 多段不拼接。

**限制**：IFD 深度 6、总数 32、链长 8 防循环；ICC tag 条目/数组/LUT 声明受 `MaxDataLines`；
tag 范围受 profile size 约束。

## 32. 格式状态

除 **PSD/PSB 不稳定**外，其余格式均为稳定原始解析（范围/限制见 `01-open-issues.md` §3，
覆盖矩阵见 `05-implementation-history.md`）。内嵌 ID3/EXIF/ICC 为稳定内嵌解析器，不做顶层探测。
