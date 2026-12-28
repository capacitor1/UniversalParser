# 08 — 格式笔记

> 记录当前实现依赖的规范来源、命名、范围语义与已知坑。
> 完整历史细节（含已删除样本与实现文件列表）见 `archive/08-format-notes-full.md`。
> 通用字段/节点规则见 `03-style-guide.md`。适用于 v1.4.0。

---

## 1. 通用规则

- 原始字段名以官方规范为准，保持官方写法；无官方命名时用描述性英文键，不加尖括号。
- 所有 offset/length 为 64 位；大 payload 只记录范围；截断/非法长度必须有诊断。
- 诊断只针对格式本身：截断、长度、签名、块内枚举、块内 CRC；不检查跨块/跨字段语义（D-028）。
- 节点范围默认覆盖 padding；例外必须在本文件记录。
- 块身份值（4CC/GUID/marker/节点名）已在标题中，字段区不重复。
- 已知内容按设计不解码时，不写“未解码/未解析”Note（D-045）；压缩/加载方式由原始
  compression 字段表达，剩余未解释范围用 `<UnparsedLength>`/`<PayloadLength>`/
  `<UnparsedPayloadLength>`/`<trailing data>` 等派生条目显式说明。只有真正未知的块、
  未知 GUID/4CC/类型或未知尾部保留 Note。
- 文本统一按 `03-style-guide.md` §7.1：保留 `\0`/换行/控制转义；有编码标识按标识解码，
  非法字节显示 `\xNN`；无标识先 UTF-8 再 Windows-1252。4CC/签名字节身份仍用 Latin-1。
- 根节点显示格式全称（D-014）；Hex 只按当前节点范围渲染，不读下一个块。
- 不设解析时间/深度/节点数限制（D-032）；报告无总预算，Hex 固定首尾 128 KiB（D-034）。

---

## 2. ISOBMFF

**规范**：ISO/IEC 14496-12；相关 14496-15（AVC/HEVC）、23008-12（HEIF）、AV1 ISOBMFF；
Nero `chpl` 为无正式规范的实践布局（对照 FFmpeg `mov_read_chpl`、TagLib、mp4-core）。

**标识**：普通 box `size`(4) + `type`(4) + payload；`size == 1` 用 8 字节 `largesize`；
`size == 0` 延伸到父容器末尾；`uuid` 额外 16 字节 type；FullBox 有 version+flags。
树显示 4CC，标题如 `FileType 'ftyp'`、`(QuickTime)Title '©nam'`。

**容器**：`moov/trak/edts/mdia/minf/dinf/stbl/mvex/moof/traf/mfra/udta/ilst/ipro/sinf/schi/rinf/
fiin/paen/meco/iprp/ipco/grpl/strk/strd/cinf/tref/trgr/hnti/hinf/----/tapt/meta/iinf/iref/dref/
trep/gmhd`。容器前缀按规范跳过：`meta` 区分 ISO FullBox 与 Apple 无 version/flags；
`iinf` 的 entry_count 宽度随 version；`iref` 跳 4、`dref` 跳 8、`ipro`/`fiin` 跳 6、`trep` 跳 8。

**覆盖**：

- 通用：`ftyp`、`styp`、`uuid`、`mdat`、`free`、`skip`、`wide`、`Xtra`、未知 box。
- 电影/轨道：`mvhd/tkhd/mdhd/hdlr/elst/vmhd/smhd/url /urn /alis/iods/gmin/text/tcmi/
  clef/prof/enof/csgm`。
- sample table：`stsd/stts/stsc/stsz/stco/co64/stss/sdtp/ctts/sbgp/sgpd/cslg`。
- 分片：`mehd/mfhd/trex/tfdt/tfhd/trun/sidx`。
- HEIF/AVIF：`pitm/iloc/idat/infe/ispe/irot/imir/pixi/colr/auxC/av1C/hvcC/clli/ipma`
  entity-to-group。
- QuickTime/3GPP 元数据：`keys/mean/name/data`、`©xxx`、`covr`、`stik/hdvd`、
  `titl/dscp/perf/auth/gnre/cprt/coll/albm/kywd/clfn/reel/scen/shot/slno/manu/modl/cmid/
  swre/date/name/thmb`。
- 引用/分组：`iref` 的 `dimg/base/eroi/evir/exbl/mask/mint/pred/prem/rpds/auxr/fdel/auxl/cdsc`；
  `tref` 的常见 4CC；`grpl` entity-to-group。
- 章节：Nero `chpl`（version 0/1，1 字节 `chapter_count`，100 ns `start_time`，UTF-8 标题）。
- sample entry/codec：`avcC`（含 SPS/PPS 几何）、`hvcC/hvcE`、`esds`（含 AudioSpecificConfig）、
  `av1C`、`dfLa`（全部 metadata block）、`dOps/dac3/dec3/dvcC/dvvC/dvwC/vpcC`、
  `SmDm/CoLL/btrt/pasp/colr/clap/srat/frma/schm/sinf/schi/wave`、`uri /uriI/name`、
  `damr/alac/mhaC/pcmC/chnl/dawp/d263/enda`；未知 codec 记 size + 有界 hex。

**上下文相关 4CC**：

- 稳定 ID 编码为 `isobmff:{start}|{parentType}`，节点解析时取回父 box 类型。
- `thmb` 随父（`udta`/`meta` = 3GPP thumbnail；`iref`/`tref` = 引用）解释。
- `iref` 子 box 的 item ID 宽度按 payload 长度匹配 `4 + 2n` 或 `8 + 4n`；都匹配时选 16 位并警告。
- `stsd` 内与 `ipco`/`gmhd` 下的同名 4CC 使用不同字段命名。

**已知坑**：

- `chpl` 是 Nero 扩展，不在 ISO/IEC 14496-12 内：`chapter_count` 是 **1 字节**（上限 255）。
  mp4-core 记录 Adobe FLV 规范把该字段描述为 4 字节，按规范实现会在真实文件上错位；
  `reserved` 4 字节只在 version 1 存在；version > 1 布局未知，只报 `UNSUPPORTED_VERSION`，不猜。
- `chpl` 时间单位是 100 ns；标题没有编码标识，用严格 UTF-8 → Windows-1252 → hex 预测。
- `stsd` 音频 sample entry：6 字节 reserved 后要跳过 `revision`(u16)+`vendor`(u32)，
  否则会把 `channelcount`/`samplesize` 当成采样率。
- `(int)payloadSize` 会截断；64 位 `largesize > long.MaxValue` 拒绝为非法长度。
- `Data` box 的 type 可能是 1/2/3 字节；不要用固定 `ToInt32`。
- `esds` 的 `buffer_size_db` 是 24 位，不是 32 位。
- `alis` 的结束标记 `0xFFFF` 只有 2 字节，循环条件必须是“剩余 ≥ 2”。
- 大 `mdat`/`idat`/`covr` 不能整块读；`stsd` 固定为叶子。
- 表循环上限来自 `MaxDataLines`，超限产生 `LIMIT_RECORDS`。
- 只有早期 box 才能决定探测：前 8 个 box 内没有命中就没有第二次机会，`mdat` 之后才出现的
  `ftyp` 不会被看到。这是探测窗口的取舍，不是解析能力限制。

**探测**：读前 8 个 box header（上限 512 KiB 窗口）。下列 4CC 出现在**最前面的结构 box**处即
`Strong`：`ftyp`、`styp`、`sidx`、`ssix`、`prft`、`emsg`、`moov`、`moof`、`mvex`、`mfra`、
`meta`、`mdat`；`free`/`skip`/`wide`/`pnot` 只用于跳过，自身不算命中。
`ProbePriority = 700`（容器结构行走层）。`mdat`/`meta`/`sidx` 开头的合法文件因此也能识别。

---

## 3. RIFF

**规范**：Microsoft RIFF；WAV/AVI/WebP/WEM 等子规范；OpenDML AVI Extensions 1.02 §3/§5。

**范围**：`ckID`(4) + `ckSize`(4) + data；`ckSize` 不含 header；奇数长度后有 1 字节 pad；
**pad 计入节点长度**，保证范围连续。根支持 `RIFF`/`RIFX`/`RF64`/`BW64`；`RIFX` 子块大端。

**覆盖**：

- `RF64`/`BW64` 的 `ds64` 在根扫描时读取；`data` 的 `0xFFFFFFFF` 优先取 `ds64.DataSize`，
  缺失时回退可用范围并诊断。
- `LIST` type 后递归；未知 LIST type 仍递归，避免把可见子块当 raw。
- AVI `LIST:movi` 整块 `Unparsed`，只显示 `listType`、长度与 Note（D-016）。
- WebP `ANMF` 16 字节帧头后递归；`VP8X`/`ANIM` 提供常用字段。
- WAVE `fmt ` 支持 WAVEFORMATEX/EXTENSIBLE GUID；`data` 不解码；`wavl` 递归 `data`/`slnt`。
- AVI `avih`/`strh`/`strf`/`idx1`；OpenDML `dmlh` 与 `indx`/`ix00`–`ix99`：
  `bIndexType = 0` 为 index-of-indexes，`= 1` 为 chunks；`AVI_INDEX_2FIELD` 多读
  `dwOffsetField2`；未覆盖布局保留 `aIndex[n].adw[k]` 与未解释长度。
- ANI `anih`/`icon`；DLS `colh/vers/msyn/insh`，`ins `/`lrgn`/`rgn `/`rgn2`/`wave` 递归。
- Wwise `BKHD/DIDX/HIRC` 只提供 header/index/count；HIRC 对象体与 DATA 不解码。
- FMOD `FEV ` bank 的 `FMT `/`BNKI` 等只登记名称，无字段 handler；真正未知 chunk 整块 `Unparsed`。

**已知坑**：嵌套 LIST 的 pad；RF64 64 位 size；顶层 trailing；短 chunk 的 Hex 最后一行
不得读入下一个 chunk；`ckID` 不在字段区重复。INFO/bext 等 legacy 文本无编码标识：
先严格 UTF-8，再 Windows-1252（不是 Latin-1）；NUL 终止符显示为 `\0`。

---

## 4. EBML

**规范**：RFC 8794（EBML）；RFC 9559（Matroska/WebM schema）；legacy 元素作兼容补充。

**范围**：

- element = ID(VINT 1–4 字节) + data size(VINT 1–8 字节) + payload。
- unknown size 只允许 `Segment`/`Cluster`；其他 master 或叶子出现时产生 `UNKNOWN_SIZE`。
- unknown-size `Segment`：在下一个 `EBML` 或 `Segment` 前结束，否则到文件末尾。
- unknown-size `Cluster`：在下一个 Segment 子元素（如新 `Cluster`）前结束；
  `Timestamp`/`SimpleBlock` 等内部元素不终止它；否则到父元素末尾。
- `Void`/`CRC-32` 是全局元素，永不终止 unknown-size 父元素。
- 未知元素整块（header+payload）`Unparsed`，不产生子节点。
- `SimpleBlock`(0xA3)/`Block`(0xA1)/`BlockVirtual`(0xA2) 是高熵 payload，整块 `Unparsed`，
  只保留范围、长度派生字段与短 Note，不解析 track/timecode/flags/lacing，也不做内联预览（D-033）。
- 叶子 `Leaf`；`Void` 为 `Padding`；master 为 `Container`；trailing/非法 header 显式 `Unparsed`。
- 根 `EBML File` 是合成节点，范围覆盖整个文件。

**已知坑**：

- VINT 前导位/长度；data size 全 1 位表示 unknown，不是普通长度。
- `CRC-32` 官方名带连字符；不要写 `CRC32`。
- 日期是自 2001-01-01 UTC 的 signed nanoseconds；派生 ISO 值可能超出 `DateTimeOffset`。
- 文本可能非法 UTF-8，解码不能抛异常。
- unknown-size 边界不能一律延伸到父末尾，否则吞掉后续 `Segment`/`Cluster`。
- 大 `CodecPrivate`/`Tags` 不能整块进内存。

---

## 5. FLV

**规范**：Adobe FLV v10.1+；Veovera Enhanced RTMP v2（Multitrack）；Adobe AMF3（2013）。

**范围**：

- Header 9 字节 + `DataOffset` 扩展 + `PreviousTagSize0`(4)。
- Tag = 11 字节 header + data + `PreviousTagSize`(4)；**节点长度包含 `PreviousTagSize`**。
- 树：合成根 `FLV File`；`FLV Header`；`PreviousTagSize0`；每个 tag 为 Container，
  子节点 `Tag Header`/`Tag Data`/`PreviousTagSize`；未知 TagType 的 data 为 `Unparsed`。

**覆盖**：

- 字段按规范：`Signature/Version/Flags/DataOffset/PreviousTagSize0/TagType/Filter/DataSize/
  Timestamp/TimestampExtended/StreamID/PreviousTagSize` 与音频/视频/AMF 字段。
- Enhanced FLV：`IsExHeader`、`VideoFrameType`、`VideoPacketType`、`VideoFourCc`；
  `SequenceStart/CodedFrames/SequenceEnd/CodedFramesX/Metadata/MPEG2TSSequenceStart/
  Multitrack/ModEx` 头部；`CodedFrames` 对 AVC/HEVC/VVC 读 `compositionTimeOffset`。
- Multitrack（`VideoPacketType = 6`）：高 4 位 `videoMultitrackType`，低 4 位 packet type；
  `ManyTracksManyCodecs` 每 track 带独立 `videoFourCc`；每 track 读 `videoTrackId`，
  非 `OneTrack` 再读 UI24 `sizeOfVideoTrack` 并按范围前进；媒体 payload 不解码。
- 传统 CodecID 12：`HEVCPacketType` + `CompositionTime`，只做头部；legacy 约定。
- AMF0：`onMetaData` 与任意名称-值对；支持 Number/Boolean/String/Object/ECMA Array/
  Strict Array/Date/Long String/XML/Typed Object；marker `0x11` 进入 AMF3。
- AMF3：Undefined/Null/False/True/Integer(U29)/Double/String/Date/Array/Object/XMLDocument/
  XML/ByteArray/Vector/Dictionary；维护 string/object/traits 三表；引用显示 `@ref n`；
  空字符串不进 string table；表在每个 script tag 重置。
- AMF3 externalizable body 长度不可知，只显示 `<ClassName>` + Note 并停止该值。
- `PreviousTagSize`/`PreviousTagSize0` 校验，不匹配报 `PREVIOUSTAGSIZE_MISMATCH`。

**限制**：Enhanced audio、真实 HEVC 码流、加密/过滤 payload、AMF3 externalizable 不解析。
ByteArray 只读有界 Hex；文本受 `MaxStringBytes`，值数量受 `MaxDataLines`。

---

## 6. ASF

**规范**：Microsoft ASF Specification Rev 01.20.05（2010）；GUID 名称另参考 getID3，
非规范 GUID 必须标注来源。

**范围**：

- 每个 object：`Object ID` GUID(16) + `Object Size` QWORD(8, LE，**含 24 字节头**) + payload。
- Header Object 的子 object 从头后 6 字节（文件 offset +30）开始；
  Header Extension 的子 object 从 offset +46 开始，长度由 `Header Extension Data Size` 限定；
  Data Object 的 packet 区域从 offset +50 开始。
- `Object Size = 0` 只允许 Data Object，且要求 Broadcast Flag；实现截到文件末尾。
- Data Object 内 packet 不是 GUID object：整个区域是一个 `Unparsed` 子节点（D-009）。

**已知坑**：

- GUID 字节序与 `Guid.ToByteArray()` 一致（前三段混合端序）；不要手工按全大端解释。
- Padding Object 没有 `Padding Data Size`，长度 = `Object Size - 24`。
- `Object Size` 是总长度，不是 payload 长度。
- Stream Properties 的 `Reserved` 在真实 WMV 中可能非 0，不要报警；
  `Flags` bit 0–6 是 Stream Number，bit 15 才是 Encrypted Content Flag。
- Metadata Object 的 BOOL 是 2 字节；Extended Content Description 的 BOOL 是 4 字节。
- Content/Extended Content Description 字符串长度单位是字节；Codec List 是 WCHAR（×2）。
- Index 三种变体首字段不同（DWORD）；Simple Index 的 `Index Entry Time Interval` 是 QWORD。
- `D9AADE20-...` 不在官方表，getID3 称 Index Placeholder Object，内容仍 `Unparsed`。
- UTF-16 常带结尾 NUL；按声明长度读，用 `\0` 转义。
- 未知 GUID/未实现 object 整块 `Unparsed`，显示 GUID 与 `<UnparsedLength>`。

---

## 7. FBX（二进制）

**规范**：Blender 公开的 FBX binary format specification（Gessler/Barton）；
64 位记录参考 FBX 7.5 发布说明；footer 参考 Blender `encode_bin.py` 与 FbxWriter，
只解析共同 framing（D-029）。非官方资料对 header 第 21/22 字节解释不一致，按实际字节显示。

**结构**：

- 头 27 字节：`Kaydara FBX Binary  `(20) + 0x00 + 0x1A + 0x00 + `Version`(u32 LE)。
- record < 7500：`EndOffset`(u32)、`NumProperties`(u32)、`PropertyListLen`(u32)、
  `NameLen`(u8)、Name、属性列表、可选子节点 + 13 字节 null record。
- record ≥ 7500：前三个字段 u64，null record 25 字节。
- property：`TypeCode` + 数据。标量 `Y/C/I/F/D/L`；字符串/原始 `S`/`R`（u32 长度）；
  数组 `f/d/l/i/b`：`ArrayLength`(u32)、`Encoding`(u32)、`CompressedLength`(u32)。
- `Encoding = 0` 原始数组；`= 1` deflate，**不解压**，只显示长度与 Note。

**范围**：

- node 范围 = `[record start, EndOffset)`；`EndOffset` 是**文件绝对偏移**。
- 有子节点时到 `EndOffset - nullRecordSize`；null record 属于 node 范围但不属于 payload。
- 文件头 `[0,27)` 是显式 `Header`；顶层从 27 开始；现代 FBX 没有匿名 root record。
- footer 是显式 `Footer`，仅在尾部签名、零填充与范围符合已确认 framing 时拆成：
  16 字节 footer code/id（不透明）、4–20 字节零、4 字节 version 回显、
  120 字节零、16 字节签名 `F8 5A 8C 6A DE F5 D9 7E EC E9 0C E3 75 8F 29 0B`。
  否则整块 `Unparsed` + Note。footer id 不是顶层 `FileId`，不解密。

**已知坑**：

- `EndOffset` 按相对长度解释会立即错位；7500+ 用 32 位会读出荒谬值。
- null record 只在有子节点时出现；`payloadRange` 必须减去它。
- `TypeCode` 大小写敏感：`I` int32 / `i` int32 数组；`S` 字符串 / `s` 未定义。
- `Encoding = 0` 时 `CompressedLength` 应等于 `ArrayLength × 元素大小`，否则 `SCHEMA_MISMATCH`。
- 字符串通常是 UTF-8，也可能含 NUL；非法 UTF-8 报 `INVALID_ENCODING`。
- `NameLen` 只有 1 字节；截断走诊断 + 显式节点，不改节点名。

---

## 8. PNG

**规范**：W3C PNG Third Edition；APNG Specification。

**结构**：signature 8 字节；chunk = `Length`(4 BE) + `Chunk Type`(4) + Data + `CRC`(4 BE)；
节点范围 `12 + dataLength`；`Length` 最大 `2^31-1`。支持：

```text
IHDR PLTE IDAT IEND tRNS cHRM gAMA iCCP sBIT sRGB cICP mDCV cLLI bKGD hIST pHYs sPLT
eXIf tIME tEXt zTXt iTXt acTL fcTL fdAT oFFs caBX
```

未列出的已知/未知类型保持 `Unparsed`，只显示 Note。

**命名**：Third Edition 的 `Color type`/`Greyscale`/`Truecolor`/`Indexed-color` 等；
APNG 保持 snake_case（`num_frames`、`sequence_number`、`delay_num` 等）；
枚举显示“数字 + 短含义”；派生值 `<PayloadLength>`、`<FrameDelaySeconds>`、`<TextUTF8>` 等；
chunk 节点不重复 `Chunk Type`。

**颜色**：

- `cICP`：4 个 1 字节 H.273 码点，顺序 `Color primaries`/`Transfer function`/
  `Matrix coefficients`/`Video full range flag`；只解释码点，不校验组合；full range 只允许 0/1。
- `PLTE`：8-bit RGB，派生 `<PaletteEntryCount>` 与 `<Entry[n].Color>`。
- `tRNS`：颜色类型 0/2 用 2 字节样本（<16 位只用低位，派生 `<TransparentSample>`）；
  类型 3 逐字节 alpha（未列条目视为 255）。
- `bKGD`：按颜色类型给 `Greyscale`/`Red,Green,Blue`/`Palette index`；
  派生 `<BackgroundColor>`，索引色读 `PLTE`，灰度/真彩按 IHDR 位深缩放。
- `mDCV` 24 字节：色度 ×0.00002、亮度 ×0.0001 cd/m²；`cLLI` 8 字节：
  MaxCLL/MaxFALL ×0.0001；原始数字 + 缩放值；0 表示未知，不报警。

**CRC**：覆盖 chunk type + data，不覆盖 Length/CRC；多项式 `0xEDB88320`。
文档阶段不校验；选中节点时流式计算；所有 chunk（含 IDAT/fdAT）都计算；
超过 512 KiB 继续执行并复用进度条（D-037）。字段只有 `CRC`，失败时
`CRC = 0x文件值 (0x计算值)` 并报 `CRC_MISMATCH`。

**截断**：header 不足 8 字节 → `<trailing data>` + `TRUNCATED_HEADER`；
声明长度超出剩余 → 节点到 EOF + `TRUNCATED_PAYLOAD`；缺 IEND → `TRUNCATED_CHILD`；
IEND 后字节 → `<trailing data>` + `TRAILING_DATA`。

**文本与解压**：`tEXt` 声明 Latin-1，合法 UTF-8 且含非 ASCII 时额外 `<TextUTF8>`；
`iTXt` keyword/language 用 Latin-1，translated keyword/text 用 UTF-8；
非法 UTF-8 报 `INVALID_ENCODING`。D-011 允许 `iCCP`、`zTXt`、压缩 `iTXt` 有界 zlib 解压；
输出受 `MaxStringBytes`/`MaxBlobBytes`。`iCCP` 解压后交 `IccProfileParser`（D-036）。
`eXIf` 复用 `ExifParser`；`IDAT`/`fdAT` 不解压。

**APNG**：`acTL`/`fcTL`/`fdAT` 作为普通 chunk，不组装帧；`num_plays = 0` 为无限循环；
`delay_den = 0` 视为 100；不检查帧与默认图/序号的语义一致性。

**caBX（JUMBF / C2PA，D-044）**：

- `caBX` 是辅助、私有、not-safe-to-copy 块，内容为 ISO/IEC 19566-5 JUMBF box 序列；作为
  `Container`，其 box 成为子节点，chunk 字段只给 `Length`、`<PayloadLength>`、
  `<JumbfBoxCount>`、`<DescriptionBoxCount>` 与 `CRC`。
- JUMBF box = `LBox`(4 BE) + `TBox`(4) + payload；`LBox == 1` 用 8 字节 `XLBox`，
  `LBox == 0` 延伸到父范围末尾；`LBox < 8` 为非法长度。
- `jumb` 为 `Container`，其余已知类型为叶子；已知类型：`jumb`/`jumd`/`cbor`/`json`/`bfdb`/
  `bidb`/`c2sh`。`xml`/`uuid`/`jp2c` 与其他类型保持 `Unparsed` + Note + `<UnparsedLength>`。
- `jumd` 字段：`Type`（UUID 文本）、`<TypeName>`（`c2pa`/`c2ma`/`c2as`/`c2cl`/`c2cs`/
  `cbor` 等前缀映射，私有类型显示原始字节）、`Toggles`（0x01 Requestable / 0x02 Label /
  0x04 ID / 0x08 Signature / 0x10 Private field）、`Label`、`ID`、`Signature`、`Private`；
  `c2sh` 私有 box 另给 `<Salt>`。
- `cbor` 内容用通用 CBOR 摘要（RFC 8949）：按路径输出 `<CBOR:key>`/`<CBOR:key[n]>`，
  文本、字节前缀、无符号/负整数、`true`/`false`/`null` 原样显示；不解释 C2PA 断言、
  不验证签名、不做哈希校验。标量、集合项与嵌套层级全部输出（D-048）；32/256 字节只是
  显示前缀。
- `bfdb` 字段：`Control`（0x01 file name present、0x02 external reference）、`Media Type`、
  可选 `File Name`；`bidb` 只给 `<EmbeddedFileDataLength>`。
- 不校验 `caBX` 与 `IDAT` 的绑定关系，也不检查 JUMBF 描述签名与内容哈希是否一致（D-028）。

---

## 9. JPEG

**规范**：ITU-T T.81；JFIF 1.02；Exif CIPA DC-008；Adobe Photoshop File Formats Specification
（2019-11）§Image Resources；XMP 只作文本读取；JPEG XT box file format ISO/IEC 18477-3；
JUMBF ISO/IEC 19566-5；Multi-Picture Format CIPA DC-007。

**范围**：SOI `FFD8`、EOI `FFD9`；marker `FFxx`，`FF` fill bytes 可在 marker 前；
带长度 segment = `FFxx` + `Length`(2 BE，含自身) + payload；节点长度 `2 + Length`。
`SCAN` 只表示 SOS header 后的熵编码数据，不含下一个 marker；`FF00` stuffing 与
`FFD0`–`FFD7` restart marker 属于 scan；EOI 后 trailing 显式表示。

**多流容器（D-055）**：一个文件可以包含多个完整 JPEG 流首尾相接（MPF individual image list、
附加预览）。文档解析在 EOI 之后探测下一个 marker：若干 `FF` fill + `D8`（SOI）才算新流，
否则剩余字节是 `<trailing data>`。多流时根下为 `Image[n]` 容器，每个流保留自己的
marker/SCAN；单流时维持原扁平结构与 `jpeg-root`。真实样本 `PXL_20261227_021736256` 有 4 个流：
`0..1726448`、`1726448..1747649`、`1747649..1822373`、`1822373..1842862`。

**scan 算法**：从 SOS payload 末尾开始；普通字节继续；遇 `FF`：连续 `FF` 继续找 code；
`00` 为 stuffed byte；`D0`–`D7` 为 restart；其他 code 是下一个顶层 marker，scan 结束。
渐进式 JPEG 有多个 SOS/SCAN，按同一规则循环。

**字段**：T.81/JFIF 语义名（`Precision/Height/Width/Number of components/
Component[n].Component identifier/...`）；组合字节保留原始字段，再用尖括号拆分解释。
APP0–APP15 统一输出 `Identifier` 与 `<ApplicationFormat>`；树显示 mnemonic
（`SOI`/`APP0`），标题用 `StartOfImage '\xFF\xD8'`，不重复 `Marker`。

**APP Identifier 分派（D-023、D-055）**：

| Identifier | 内容 |
|---|---|
| `Exif` | TIFF/Exif 完整解析（跳过 `Exif\0\0`） |
| `ICC_PROFILE` | 单段 ICC profile；`marker count > 1` 不拼接 |
| `MPF` | CIPA DC-007 MP Index IFD + MP Entry 表 |
| `Photoshop 3.0` | 8BIM image resources（与 PSD 共用） |
| `Adobe` | 固定 5 字节签名 + u16 version + flags（未解析） |
| `JP` | JPEG XT packet framing + JUMBF 超盒（`Z == 1` 建子节点） |
| `http://ns.adobe.com/xap/1.0/` | XMP 原文文本，不解析 XML |
| `JFIF` / `JFXX` | JFIF header/extension（未解析） |

- 识别只依赖 Identifier，不依赖 APP 序号：`Exif`/`MPF`/`JP` 可出现在任意 APPn。
- `JP` 是两字节标识符，额外要求 packet 内能读出合法 `jumb` box 头（`LBox >= 8`、
  `TBox == "jumb"`），否则不认领；否则任意以字母 `JP` 开头的私有数据都会被误判。
- `JP` packet：`JP`(2) + `En`(u16) + `Z`(u32)，随后每个 packet 重复完整 box 头
  （`LBox`/`TBox`/可选 `XLBox`）。跨 segment 不拼接：`Z == 1` 的包执行 `JumbfParser.BuildBoxes`
  并把 box 建成子节点；`Z > 1` 的续包只显示 `En`/`Z`/`LBox`/`TBox` 与 `<UnparsedLength>`。
- `MPF`：标识符后是 MP header（4 字节 `MP Endian`，即 `II*\0`/`MM\0*` + 首个 IFD 偏移），
  IFD 条目按 TIFF 12 字节格式；`0xB000` MPFVersion、`0xB001` NumberOfImages、`0xB002`
  MP Entry（每图 16 字节）。MP Entry offset 相对 MP Endian，第一个图的 offset 规定为 0；
  `<MPEntry[n].AbsoluteImageOffset>` 是派生绝对偏移，不跨段跟随。
- ICC：Identifier 后是 `Marker sequence number`/`Number of markers` 两个 u8；
  仅 `count == 1` 时交 `IccProfileParser`；编号 0 或超总数报 `INVALID_ENCODING`。
- XMP：字段 `Text`（完整原文，保留 BOM/换行/空白）+ `<PacketByteLength>`；
  超 `MaxStringBytes` 只显示前缀并报 `LIMIT_STRING`。
- 8BIM 资源：`Signature`(4，通常 `8BIM`)、`ID`(u16 BE)、`Name`(Pascal，补偶数)、
  `Size`(u32 BE)、`Data`(补偶数)；`Resource[n].` 前缀。常用资源解析，其余只列 framing；
  1028 IPTC、复杂 descriptor（1065/1074–1088/3000 等）与私有资源不虚称已解码。
- `ResolutionInfo` 顺序 hRes/hResUnit/widthUnit/vRes/vResUnit/heightUnit；
  Pixel Aspect Ratio 是 u32 version + **一个** double。
- Counted Unicode 字符串只按 u32 code-unit count 读，**不消费猜测的 2 字节 null**。
- `8B64` 是 additional-layer signature，不按 image resource 猜读。
- `Adobe` 后两字节 version 不得被当作 NUL 终止符。

**已知坑**：segment 长度必须校验；`APP1` 不一定是 Exif；`FF` fill bytes 可在 marker 前；
未知/未启用 APP 不产生诊断，整段 `Unparsed`。多流探测只在 EOI 之后看 `SOI`，不能把任意
`FF D8`（例如压缩数据内部）当成新流；MPF 的 offset 是相对 MP Endian，不是文件绝对偏移；
`MPEntry` 的 `count` 是**字节数**（16 × 图像数），不是图像数。


---

## 10. MIDI

**规范**：Standard MIDI Files 1.0（MMA）。

**结构**：`MThd` = 8 字节 chunk header + 6 字节标准头（`format`/`ntrks`/`division`），
更长只保留额外字节；`MTrk` = 8 字节 header + 声明长度；每个事件是独立子节点，
范围精确覆盖 `delta_time + status + data`。未知 chunk 整块 `Unparsed`；
零填充/截断/缺 `EndOfTrack`/事件越界有诊断；不按 `ntrks` 校验实际 track 数（D-028）。

**事件**：全部 channel voice 消息；running status（首字节 < 0x80 复用上一 status，
SysEx/meta/system 清除）；SysEx `F0`/`F7` 按 VLQ 长度跳过，只显示长度；
全部标准 meta（文本、Channel Prefix、MIDI Port、End of Track、Set Tempo、SMPTE Offset、
Time Signature、Key Signature、Sequencer-Specific）；文本按 Latin-1 并转义控制字符。
派生 `<NoteName>`、`<TempoBPM>`、`<TimeSignature>`、`<KeySignature>`、`<SmpteOffset>`、
`<PitchBend>`、`<ControllerName>`。事件逐行输出，不压成单行。

**已知坑**：running status 事件少一个 status 字节；VLQ 最多 4 字节；`EndOfTrack` 后
字节是 trailing；SysEx 长度包含其后数据字节。

---

## 11. PSD / PSB

> **状态：不稳定。** 基础 section/resource/layer 已实现，但 Adobe 私有/复杂结构
> （descriptor、adjustment/layer effect、厂商扩展、部分 mask/blending）可能只显示原始范围
> 或字段不完整；节点名是本工具命名。不要当作完整语义校验器（D-038）。

**规范**：Adobe Photoshop File Formats Specification（2019-11）；PSD v1 与 PSB v2 共用 section，
PSB 只加宽少数长度字段。

**结构**：

- 签名 `8BPS`；Header 26 字节：`Signature/Version(u16)/Reserved(6)/Channels(u16)/
  Height(u32)/Width(u32)/Depth(u16)/Color Mode(u16)`。
- 顺序：`ColorModeData` → `ImageResources` → `LayerAndMaskInformation` → `ImageData`。
- `ColorModeData`：u32 length + data（indexed 通常 768 字节），不解释。
- `ImageResources`：u32 length + 连续 8BIM block，每 block 为 `Resource[n] 'id (name)'`；
  与 JPEG APP13 共用 `PhotoshopImageResources`。
- `LayerAndMaskInformation`：PSD u32 / PSB u64；含 `LayerInfo`（`LayerCount` 为 i16，
  负数表示首个 alpha 是合并透明度；`LayerRecords`、`ChannelImageData`）、
  `GlobalLayerMaskInfo`（u32 length + overlay 字段）、additional layer information
  （`8BIM`/`8B64` + 4CC key + length + data）。
- `LayerRecord`：top/left/bottom/right、通道数与每通道 `Channel ID`/`Channel data length`、
  blend signature/key、opacity、clipping、flags、filler、extra length；extra 再含 mask、
  blending ranges、Pascal layer name（补到 4 字节）、additional info。
- `ChannelImageData`：按 layer record 顺序每 channel 一个 `ChannelData[n]`。
- `ImageData`：u16 compression（0 raw/1 RLE/2 ZIP/3 ZIP+prediction）+ data；
  只显示 compression/长度/Note，不解像素。
- 扫描失败或 channel data 无法归属时，剩余范围生成 `Unparsed` + 诊断。

**PSB 8 字节长度**：`LayerAndMaskInformation`、`LayerInfo`、每 channel 的
`Channel data length`；additional info 的 8 字节 length 仅用于
`LMsk/Lr16/Lr32/Layr/Mt16/Mt32/Mtrn/Alph/FMsk/lnk2/FEid/FXid/PxSD`。
`ColorModeData/ImageResources/GlobalLayerMaskInfo` 仍是 u32。

**Additional info 已解释**：`luni`（u32 count + UTF-16BE）、`lyid`（u32）、`lspf`（u32+位）、
`lsct`/`lsdk`（u32 + 可选 blend）、`clbl`/`infx`/`knko`（1 字节 + 3 字节 padding）、
`iOpa`（u8）、`lyvr`（u32）、`fxrp`（两个 BE double）。其余只显示 signature/key/length + Note。

**已知坑**：Counted Unicode 不消费猜测的 2 字节 null；layer name Pascal 补到 4 字节，
image resource Pascal 补到 2 字节；mask length 0 仍占 4 字节；channel data length 含
2 字节 compression；不按 LayerCount 之外的关系校验语义。

---

## 12. Ogg

**规范**：RFC 3533；Vorbis I；RFC 7845（Opus）；Theora；Speex `speex_header.h`；
FLAC-to-Ogg mapping；Ogg Skeleton draft。

**命名**：单一 parser `ogg`，根 `Ogg Encapsulation Format`；`.ogg/.oga/.ogv/.opus/.spx/.ogx`
不拆 parser。树只有物理 `Page` 节点，不按 codec/扩展名造伪节点。字段用各自规范标识符
（RFC 3533 snake_case、Opus 标签、Theora `VMAJ/PICW`、Speex 成员名、FLAC 全大写）。
完整 packet header 字段加 `Packet[n].` 前缀，跨页续传 packet 不在当前页解析。

**Page/lacing**：`capture_pattern = OggS`；header = 27 + `number_page_segments`；
字段 `stream_structure_version/header_type_flag/granule_position/bitstream_serial_number/
page_sequence_number/CRC_checksum/number_page_segments/segment_table[n]`。
`header_type_flag`：0x01 continued、0x02 BOS、0x04 EOS。多字节整数 LE。
`granule_position == -1` 表示本页无完成 packet。lacing：255 继续，<255 结束，0 是合法空 packet。
根摘要 `FirstPage`/`LastPage` 是物理序号，不是 `page_sequence_number`。
CRC：多项式 `0x04C11DB7`、初值 0、不反射、无最终 XOR；校验时 CRC 字段置 0；
选中页面计算 `<CRC check>`，失败报 `CRC_MISMATCH`。

**Codec header**（完整 packet 且 magic 匹配）：

| Magic | 结构 | 字段要点 |
|---|---|---|
| `0x01 vorbis` | Vorbis identification | version/channels/rate/bitrates/blocksize/framing |
| `0x03 vorbis` | Vorbis comment | vendor、user comments、framing |
| `0x05 vorbis` | Vorbis setup | 只标注 codebooks 未解释 |
| `OpusHead` | Opus ident | Version/Channels/Pre-skip/Input Rate/Output Gain/Mapping |
| `OpusTags` | Opus comment | Vendor/User Comment 长度与字符串 |
| `0x80 theora` | Theora ident | VMAJ/VMIN/VREV/FMBW/FMBH/PICW/PICH/... |
| `0x81 theora` | Theora comment | 同 Vorbis comment，无 framing |
| `0x82 theora` | Theora setup | 只标注量化/Huffman 表未解释 |
| `Speex   ` | Speex header | version/rate/mode/channels/bitrate/frame_size/... |
| `0x7F FLAC` | Ogg FLAC mapping | 版本、header packet 数、`fLaC`、STREAMINFO |
| `fishead\0` | Skeleton ident | 版本、时间分子/分母、UTC、v4 segment 字段 |
| `fisbone\0` | Skeleton secondary | serial/granulerate/basegranule/preroll/... |

Theora 最后 16 bit 按 MSB-first 拆 `QUAL`(6)/`KFGSHIFT`(5)/`PF`(2)/`Res`(3)；
comment 4 字节长度统一 LE；`PICW`/`PICH` 固定读 24 bit。

**限制**：跨页 header packet 不解析；Speex comment 无固定 magic 不解析；
FLAC 只解析首包 mapping + STREAMINFO；不把 granule 换算成秒；不做 packet 重组/连续性校验/
音视频解码；未知 codec BOS 只显示 `Unknown`。

---

## 13. FLAC

**规范**：RFC 9639（2024-12）；Xiph FLAC 索引；Ogg FLAC 映射见 RFC 9639 §10.1。

**命名**：parser `flac`，根 `Free Lossless Audio Codec`；结构名与字段**全大写**：
`STREAMINFO/PADDING/APPLICATION/SEEKTABLE/VORBIS_COMMENT/CUESHEET/PICTURE/RESERVED`，
`SEEKPOINT/CUESHEET_TRACK/CUESHEET_TRACK_INDEX`；字段如 `MINIMUM_BLOCK_SIZE/
SAMPLE_RATE/TRACK_OFFSET`。签名 `fLaC` 不单独建节点，根 payload 从偏移 4 开始。

**结构**：4 字节签名 + metadata block 序列（至少 STREAMINFO）+ 音频帧。
块头：1 bit LAST + 7 bit TYPE + 24 bit LENGTH；已知 TYPE 不重复输出，RESERVED/127 输出数值。

- `STREAMINFO`（0，34 字节）：min/max block、min/max frame、20 bit `SAMPLE_RATE`、
  3 bit `(CHANNELS-1)`、5 bit `(BITS_PER_SAMPLE-1)`、36 bit `TOTAL_SAMPLES`、
  128 bit `MD5_SIGNATURE`；channels/bits 显示还原值。
- `PADDING`（1）：长度 + Note。
- `APPLICATION`（2）：`APPLICATION_ID`（hex + 可打印 ASCII）+ `<DATA_LENGTH>`。
- `SEEKTABLE`（3）：每 `SEEKPOINT` 18 字节（`SAMPLE_NUMBER/OFFSET/FRAME_SAMPLES`），
  每个点建子节点；长度非 18 倍数时剩余 `<unparsed data>` + 诊断。
- `VORBIS_COMMENT`（4）：与 Ogg 共用 `VorbisComment`，但大写键、无 framing bit、长度 LE。
- `CUESHEET`（5）：396 字节固定头（catalog 128、lead-in 64、CD flag、reserved、track count）；
  `CUESHEET_TRACK` 36 字节 + N 个 `CUESHEET_TRACK_INDEX`（12 字节），均建子节点。
- `PICTURE`（6）：type/media type/description/width/height/depth/colors/data length；
  图像不解码。
- 音频帧：最后 metadata block 之后全部字节为一个 `<audio frames>` `Unparsed`，
  只显示 `<AudioDataLength>`；不解析 frame header/subframe/CRC。

**已知坑**：除 Vorbis comment 的 4 字节长度外，多字节整数都是 **big-endian**；
block size 必须 16–65535 且 min ≤ max；channels/bits 存储值减 1；
`TOTAL_SAMPLES = 0` 与全 0 MD5 表示未知；不校验 frame CRC/MD5；
不要把音频里的 `0xFFF8` 当 metadata。Ogg FLAC 的 STREAMINFO 同构、同为大写。

---

## 14. Blender（.blend）

**规范**：Blender `BLO_core_blend_header.hh`/`BLO_core_bhead.hh`；`DNA1` SDNA；
归档的 Blender File Format 文档。

**命名**：parser `blend`，根 `Blender File`；树节点用 4 字节 block code（NUL 截断），
如 `REND/TEST/GLOB/WM/DATA/DNA1/ENDB/OB/ME/SCE`；块头字段用源码名
`len/old/SDNAnr/nr`；根字段 `endian/file_version`，v0 的 `pointer_size` 是原始头字节，
v1 指针固定 8（`<PointerSize>`），`<HeaderSize>`/`<FileFormatVersion>` 是派生值。

**头/块头**：

- 旧 12 字节：`BLENDER` + `_`/`-`（4/8 字节指针）+ `v`/`V` + 3 位版本。
- 当前 17 字节：`BLENDER` + `17` + `-` + `01` + `v` + 4 位版本。
- `BHead4`：code/len/old(4)/SDNAnr/nr，20 字节。
- `SmallBHead8`：code/len/old(8)/SDNAnr/nr，24 字节。
- `LargeBHead8`：code/SDNAnr/old(8)/len(64)/nr(64)，32 字节。
- 旧文件可能以 8 字节 `ENDB` + 0 终止。

**DNA1**：`SDNA` + `NAME` + `TYPE` + `TLEN`（紧跟 TYPE，无 count）+ `STRC`，各段 4 字节对齐。
结构定义 = type_index + field_count + (field_type, field_name) 对。
显示 `NAME_COUNT/TYPE_COUNT/TLEN_COUNT/STRUCT_COUNT` 与 `NAME[n]/TYPE[n]/TLEN[n]/STRUCT[n]`，
不展开完整字段表；结构名用于块 `<SDNA_STRUCT>`；`SDNAnr` 是结构索引。

**已知块**：`GLOB` 按 DNA `FileGlobal` 偏移解析顶层字段，指针显示原文件地址（`0x...`），
不解析目标，`_pad*` 不展开；`TEST` 读 width/height 与 `<ThumbnailDataLength>`，
像素不解码；`ENDB` 结束块；其余 `DATA/WM/USER`/ID 块保持 `Unparsed`，只显示块头与
`<SDNA_STRUCT>` + Note。

**限制**：仅无压缩；ZSTD/Gzip 以压缩魔数开头，探测不匹配，按 Raw；不解析指针/链表/
数组内容/嵌套结构体/对象语义；`TLEN` 没有 count，长度等于 `TYPE_COUNT`；
SDNA 段有 4 字节对齐填充。

---

## 15. Protocol Buffers（无 .proto）

**规范**：Protocol Buffers Encoding（key/varint/wire type/group）；不加载 descriptor/schema。

**wire format**：

- key = `(field_number << 3) | wire_type`，varint。
- 0 varint：最多 10 字节；第 10 字节只能 `0x00`/`0x01`。
- 1 fixed64：8 字节 LE；5 fixed32：4 字节 LE；2 length-delimited：varint 长度 + payload。
- 3/4 start/end-group：嵌套字段直到同字段号 end-group；end-group key 属于 group 范围，
  不属于 group payload。
- field number 0 与 wire type 6/7 非法；停止该层，剩余成 `<unparsed data>`。

**命名**：parser `protobuf`，根 `Protocol Buffers`；树只显示 wire type 名
（`varint/fixed64/length-delimited/start-group/fixed32`）；标题
`VarintField '1'`/`LengthDelimitedField '2'`/`GroupField '6'` 等；原始键
`field_number/wire_type/key/value/length/end_group_field_number`；派生
`<PayloadKind>/<Text>/<HexPreview>/<FieldCount>/<PayloadLength>/<UnsignedValue>/<SignedValue>`；
varint 另给 `<ZigZagValue>`，fixed64 给 `<DoubleValue>`，fixed32 给 `<FloatValue>`。
这些只是无 schema 下的替代解释，不改变原始 `value` 与 wire type。

**length-delimited 分类**：空 → `empty`；完整合法可打印 UTF-8（允许 tab/CR/LF，不允许 NUL/
其他控制）→ `string`；完整 payload 能严格按 wire format 解析 → `message`（递归建树）；
否则 `bytes`（前 32 字节 Hex）。分类只影响派生字段与是否建子节点，不改变范围/字节；
可打印但实际是二进制的数据会被显示为 string，这是无描述符的已知歧义。

**范围**：字段节点 = key + value（length-delimited 含长度 varint + payload；group 含
start/end key）；嵌套 message 为 `Container`，payload 必须被子节点覆盖；group 的 payload
排除 end key，无匹配 end-group 时延伸到父末尾并报 `TRUNCATED_PAYLOAD`；重复字段号不合并；
截断 length-delimited 为 `Unparsed` + 诊断；顶层每个 byte 必须落在字段或显式未解析节点内。

**探测**：无 magic；固定 512 KiB 窗口内完整合法 wire 结构：≥2 字段且有文本/嵌套证据 →
`Strong`；完整但证据弱，或窗口切断合法字段尾部 → `Weak`；否则 `NoMatch`。
`ProbePriority = 490`，位于最低层（无 magic 结构推断），低于全部 magic 格式；非法结构落 Raw。

**诊断**：`INVALID_FIELD_NUMBER`（0 或 >29 位）、`INVALID_WIRE_TYPE`（6/7）、
`INVALID_VINT`、`TRUNCATED_HEADER/PAYLOAD`、`SCHEMA_MISMATCH`（无 start 的 end-group）、
`LIMIT_STRING`/`INVALID_ENCODING`。

**已知坑**：不要为“树更漂亮”把任意 bytes 猜成 message；嵌套 message 必须整个 payload
严格解析；group 的 end key 不重复计入子节点；packed repeated/map/oneof/enum/默认值都需要
`.proto`；不要提高探测优先级去抢 magic 格式。

---

## 16. NBT（Named Binary Tag，Minecraft）

**规范**：minecraft.wiki NBT format；只支持**无压缩** NBT。

**命名**：parser `nbt`，根 `Named Binary Tag`；树只显示规范 tag 类型名
`End/Byte/Short/Int/Long/Float/Double/ByteArray/String/List/Compound/IntArray/LongArray`，
不显示名称/引号/索引/括号；右侧标题 `Compound 'root'`、`Int 'health'`、`Int '[0]'`；
原始字段 `type`（`1 (TAG_Byte)`）、`name`、`value`、`length`、`element_type`；
派生 `<Index>/<ElementType>/<HexPreview>/<PreviewValues>/<ChildCount>/<EndTagPresent>/<RawBits>`。

**结构**：全部多字节整数/浮点 big-endian；命名 tag = u8 type + u16 名称长度 + UTF-8 名称 +
payload；Byte/Short/Int/Long 为 1/2/4/8 字节有符号；Float/Double 为 IEEE-754；
ByteArray = i32 长度 + 字节；IntArray = i32 + i32 元素；LongArray = i32 + i64；
String = u16 长度 + UTF-8；List = u8 元素类型 + i32 元素数 + 无名称元素
（type 0 + count 0 为空列表）；Compound = 命名 tag 序列 + `TAG_End`
（End 属于范围但不是子节点）；根通常是 Compound，名称可为空。

**范围/树**：根是合成节点；其下是实际根 tag，之后字节为 `<trailing data>`；
命名 tag 范围含 type/名称/payload；compound 范围含最后的 End，但 payload 排除 End；
列表元素只覆盖 payload；大数组不逐元素建节点，只显示长度与有界预览；
截断/负长度 → `Unparsed` + 诊断；compound 缺 End → 保留子节点、范围到父末尾 +
`TRUNCATED_CHILD`。

**探测**：无 magic；要求根 tag 为 Compound；512 KiB 窗口内完整覆盖文件 → `Strong`；
窗口在 tag 中间结束或根后有 trailing → `Weak`；gzip/zlib 首字节、MCA 区域表、
非 compound 根或非法结构 → `NoMatch`；`ProbePriority = 500`（无 magic 结构推断层，比 Protobuf
高 10 点，因为根必须是 `TAG_Compound` 且需完整覆盖文件），压缩 NBT/MCA 落 Raw。

**诊断**：`INVALID_TAG_TYPE`、`INVALID_LENGTH`（负长度）、`TRUNCATED_HEADER/PAYLOAD`、
`TRUNCATED_CHILD`、`INVALID_ENCODING`/`LIMIT_STRING`、`TRAILING_DATA`。

**已知坑**：历史上可能用 Java modified UTF-8，本实现按标准 UTF-8；`TAG_End` 不是独立节点；
列表元素没有名称；数组长度是 i32，负值必须诊断；不要把 gzip/zlib NBT 当无压缩 NBT；
不要把 MCA 的 location/timestamp 表当 NBT。

---

## 17. MPEG Audio (MP3)

**规范**：ISO/IEC 11172-3（MPEG-1 Audio）、ISO/IEC 13818-3（MPEG-2 Audio）、ID3v2.2/2.3/2.4、
ID3v1/1.1、APEv2。

**命名**：parser `mp3`，根 `MPEG Audio Layer III`；树只有 `ID3v2`、`AudioFrames`、
`ID3v1`/`ID3v1 extended`/`APEv2` 和 `<unparsed data>`。帧节点 `Frame[n]`，首个 VBR 帧为
`VbrHeader`。字段用规范位域名（`Version`、`Layer`、`Bitrate`、`Sampling frequency`、
`Channel mode`…），派生 `<FrameLength>`/`<SamplesPerFrame>`/`<FrameDurationSeconds>`。

**结构**：

- 可选 `ID3v2`：`ID3` + 版本(2) + flags(1) + 4 字节 synchsafe size；v2.4 的 footer flag
  额外加 10 字节。内容交给共享 `Id3Parser`。
- 帧：`FrameSync`(11 bit) + version(2) + layer(2) + protection(1) + bitrate_index(4) +
  sampling_index(2) + padding(1) + private(1) + channel_mode(2) + mode_extension(2) +
  copyright(1) + original(1) + emphasis(2)。
- 可选尾部标签：`TAG` 128 字节（ID3v1/1.1）、`TAG+` 227 字节（ID3v1 extended）、
  `APETAGEX` footer 32 字节（APEv2，flags bit 31 表示带 32 字节 header）。

**帧长**：Layer I 为 `(12 * bitrate / samplerate + padding) * 4`；Layer II 为
`144 * bitrate / samplerate + padding`；Layer III 为 `144 * bitrate / samplerate + padding`
（MPEG-1）或 `72 * bitrate / samplerate + padding`（MPEG-2/2.5）。每帧样本数 384（L1）/
1152（L2）/ 1152 或 576（L3）。

**VBR 头**：`Xing`/`Info` 位于头部后 `4 + side_information` 字节（MPEG-1 单声道 17、非单声道 32；
MPEG-2 单声道 9、非单声道 17）；`VBRI` 固定在头部后 36 字节。只读取声明的
`Frames`/`Bytes`/`Quality`，TOC 记为 `<TableOfContentsLength>`。

**探测**：无强制 magic。要求连续 **3** 个帧头，且 MPEG 版本/层/采样率一致（bitrate 可随 VBR
变化）才算 `Strong`。结构合法的 `ID3v2` 前缀若后面没有一致帧链，则为 `Weak`（D-058）：标签本身
是真实可解析的元数据，不能让整份文件落到 `Raw`；签名非法的 `ID3`（版本 0/0xFF、非 synchsafe
长度、长度字段越界）仍是 `NoMatch`。因此 FLAC 帧头产生的 11 位 sync 不会被认成 MP3。
`ProbePriority = 690`（容器结构行走层）。

**树（D-058）**：正常文件是 `ID3v2` + `AudioFrames` + 可选 `ID3v1`/`APEv2`。标签后没有音频帧时
只有标签节点：纯 “ID3 dump” → 单个 `ID3v2`（标签后跟 `ID3v1`/`APEv2` 时再加一个标签节点），
标签后还有非音频字节 → `ID3v2` + 一个 `<trailing data>`，`TRUNCATED_CHILD` 说明“只解析了标签”。
标签本身从不因没有音频而丢弃。

**已知坑**：`bitrate_index = 0`（free format）没有可计算长度，报 `INVALID_LENGTH` 并停止帧链；
`bitrate_index = 15`、version/layer 保留值直接判为非法帧头；frame sync 是 11 bit，不是 12 bit；
按 `bitrate_index` 查表时 Layer I/II 与 Layer III 表不同，MPEG-2/2.5 与 MPEG-1 表也不同；
ID3v1 字段是空格或 NUL 填充的固定宽度文本；ID3v1.1 用 comment 最后两字节表示 track；
APEv2 全部为 little-endian，tag size 已包含 footer；`ID3v2` 后没有帧链时只解析标签并可能留下
`<trailing data>`，这是 D-058 的预期行为，不是截断缺陷。

---

## 18. CRI USM (Sofdec2)

**规范**：非公开格式，依据社区逆向资料（MultimediaWiki、ReverseEngineering.wiki 的
Format:CRI USM / Format:CRI UTF table、vgmstream `crid.c`/`cri_utf.c`、FFmpeg `usmdec.c`）。

**命名**：parser `usm`，根 `CRI USM (Sofdec2)`；chunk 节点 `CridHeader`/`VideoChunk`/
`AudioChunk`/`AlphaChunk`/`SubtitlesChunk`；`@UTF` 表为 `CriTable`。字段用资料中的原始键名
（`Length`、`HeaderSize`、`PaddingSize`、`ChannelNumber`、`ChunkType`、`FrameTime`、
`FrameRate`）。

**结构**：每个 chunk = 8 字节前缀 + 声明长度：

```text
0x00 ChunkSignature  4CC  "CRID" / "@SFV" / "@SFA" / "@ALP" / "@SBT"
0x04 Length          u32  BE，不含这 8 字节前缀，含 header + payload + padding
0x08 HeaderSize      u16  BE，从 0x08 起算；payload 起点 = offset + 8 + HeaderSize
0x0A PaddingSize     u16  BE，chunk 末尾填充
0x0C ChannelNumber   u8
0x0D (empty)         u8
0x0E ChunkType       u16  BE；0 data / 1 header / 2 comment / 3 seek
0x10 FrameTime       u32  BE
0x14 FrameRate       u32  BE（通常 30000，即 30 fps × 1000）
0x18 reserved        8 bytes
```

**@UTF 表**：`@UTF`(4) + `Size`(u32，含 8 字节前缀) + `Version`(u16，0/1) + `RowsOffset`(u16，
+8) + `StringsOffset`(u32，+8) + `DataOffset`(u32，+8) + `NameOffset`(u32，相对字符串池) +
`ColumnCount`(u16) + `RowWidth`(u16) + `RowCount`(u32)；schema 从 0x20 起，每列 1 字节
`flags|type` + u32 列名偏移。`flags`：0x10 name、0x20 constant（值在 schema 内）、0x40 row
（值在行内）。`type`：0x00 u8、0x01 s8、0x02 u16、0x03 s16、0x04 u32、0x05 s32、0x06 u64、
0x07 s64、0x08 float、0x09 double、0x0A string、0x0B data(offset+size)、0x0C 128-bit。
section 顺序 schema → rows → strings → data。

**已知表**：

| 表名 | 位置 | 关键列 |
|---|---|---|
| `CRIUSF_DIR_STREAM` | CRID 头块 | `stmid`（`@SFV`=1079199318、`@SFA`=1079199297、`@ALP`=1079199299、`@SBT`=1079199316）、`chno`、`filename`、`filesize`、`minbuf`、`avbps` |
| `VIDEO_HDRINFO` | 每个 `@SFV`/`@ALP` header 块 | `width`/`height`、`mpeg_codec`（1 MPEG-1、5 H.264、9 VP9）、`total_frames`、`framerate_n`/`framerate_d`、`alpha_type`、`ixsize` |
| `AUDIO_HDRINFO` | 每个 `@SFA` header 块 | `audio_codec`（2 ADX、4 HCA）、`sampling_rate`、`total_samples`、`num_channels`、`ambisonics`、`channel_config` |
| `VIDEO_SEEKINFO` | `@SFV` seek 块 | `ofs_byte`、`ofs_frmid`、`num_skip`、`resv` |
| `AUDIO_HEADER` | `@SFA` seek 块 | `hca_header` 变长数据 |

**范围与行数**：chunk 节点覆盖从签名到 `Length` 末尾（含 padding）；header/seek 块的
`@UTF` 表节点覆盖表本体，表后还有对齐字节时生成 `<padding>` 节点。`ChunkType = 2` 的块是
纯文本注释（如 `#HEADER END     ===============`），不是 `@UTF` 表，不产生 Note。

`@UTF` 表的所有声明行完整输出（`Row[0..n-1]`），无格式内行数上限（D-048）；只有声明
`RowCount × RowWidth` 超出 rows section 时才报 `SCHEMA_MISMATCH` 并改用可容纳的行数
（格式错误，不是显示裁剪）。`schema`/`string pool` 的读取只受 `ParseLimits`（D-008）约束。

**限制**：不解析基本流（MPEG-2/H.264/VP9 视频、ADX/HCA 音频、字幕）；不实现任何解密——
加密 chunk 的 payload 按原始字节显示；不做 `@UTF` 表之间的引用校验、不做 `avbps` 与实际
字节数的语义校验（D-028）。

**已知坑**：`HeaderSize` 从 0x08 起算，payload 起点是 `offset + 8 + HeaderSize`（CRID 头实际
为 `offset + 0x20`）；`Length` 不含 8 字节前缀但含 padding；`RowOffset` 用 +8 修正后才是表内
绝对偏移；`RowWidth` 可能小于所有行内列的宽度和（HCA v3 之后的 bug），行内读取只按列偏移
定位、不假设总宽；`String` 列的 4 字节是字符串池偏移，不是长度；`Data` 列是 offset+size 两
个 u32。

---

## 19. GGUF (GGML Universal File)

**规范**：ggml-org/ggml `docs/gguf.md`；类型码以 `include/ggml.h` 的 `enum ggml_type` 为准，
块大小参考 `ggml-common.h` 的 `type_traits`。

**命名**：parser `gguf`，根 `GGUF (GGML Universal File)`（有 architecture 时标题为
`GGUF (<arch>)`）；节点 `Header`、`Metadata`、`TensorInfo`、`TensorData`、`<padding>`。
字段用规范原始键名（`version`、`tensor_count`、`metadata_kv_count`、`key`、`value_type`、
`value`、`name`、`n_dimensions`、`dimensions[n]`、`type`、`offset`）。

**结构**：

```text
0x00 magic             "GGUF"（4 字节）
0x04 version           u32；当前文档版本 3
0x08 tensor_count      u64
0x10 metadata_kv_count u64
0x18 metadata_kv[]     key(u64 长度 + UTF-8) + value_type(u32) + value
     tensor_info[]     name + n_dimensions(u32) + dimensions[n](u64) + type(u32) + offset(u64)
     _padding[]        补齐到 general.alignment（默认 32，必须是 8 的倍数）
     tensor_data[]     张量权重；每项 offset 相对 tensor_data 起点且按 alignment 对齐
```

**元数据类型**：0 u8、1 i8、2 u16、3 i16、4 u32、5 i32、6 f32、7 bool、8 string、
9 array（元素类型 u32 + 数量 u64，允许嵌套）、10 u64、11 i64、12 f64。

**字节序**：文档说明模型默认 little-endian，且当前没有标记可识别 big-endian。实现用
`version` 字在哪种字节序下落在 1..3 来决定，而不是猜测。

**张量类型**：0 F32、1 F16、2 Q4_0、3 Q4_1、6 Q5_0、7 Q5_1、8 Q8_0、9 Q8_1、10 Q2_K、
11 Q3_K、12 Q4_K、13 Q5_K、14 Q6_K、15 Q8_K、16–23 IQ 系列、24–27 I8/I16/I32/I64、28 F64、
29 IQ1_M、30 BF16、34 TQ1_0、35 TQ2_0、39 MXFP4、40 NVFP4、41 Q1_0、42 Q2_0、43 F8_E4M3。
派生 `<ElementCount>`、`<BitsPerWeight>`、`<WeightDataLength>`（按块布局推算；未知类型不猜）。

**限制**：不读取或解码张量权重；不解析 `tokenizer.chat_template` 的 Jinja 语义、不做 tokenizer
行为模拟；不校验 `offset` 是否真的对齐、不校验张量数据是否互相重叠（D-028）。

**已知坑**：`version` 是 u32、`tensor_count`/`metadata_kv_count` 是 u64，从 magic 之后读取时
必须先消费 version，否则后续字段整体错位 4 字节；`n_dimensions` 文档上限为 4；metadata 数组
可以嵌套；`general.alignment` 缺省是 32，不是 1；tensor `offset` 相对 `tensor_data`，不是
文件绝对偏移；数组元素全部输出，截断只可能来自 `ParseLimits.MaxDataLines`（D-008）。

---

## 20. PE/COFF（EXE / DLL）

**规范**：Microsoft PE Format（PE and COFF Specification，当前 Win32 PE 文档），常量与结构名
来自 `WINNT.H`。资源目录三级结构见同一文档的 Resource Directory 一节。

**命名**：parser `pe`，根 `Portable Executable (PE)`（有 COFF 头时标题为 `PE (<Machine>)`，
纯 DOS 映像为 `MZ (DOS executable)` 或 `MZ (New Executable (16-bit) header)`）。

**结构**：

```text
0x00 DosHeader             IMAGE_DOS_HEADER，0x40 字节
     DosStub               e_lfanew 之前的字节（可含 Rich header，不解析）
     Signature             "PE\0\0"
     CoffHeader            IMAGE_FILE_HEADER，0x14 字节
     OptionalHeader        IMAGE_OPTIONAL_HEADER32 (0x60) / 32+ (0x70)
     ExportTable …         16 个 IMAGE_DATA_DIRECTORY，每个 8 字节
     SectionHeader[n]      IMAGE_SECTION_HEADER，每个 0x28 字节
     <padding>             头部末尾到第一节之间的文件对齐空隙
     .text / .data …       按 PointerToRawData 排序的节原始字节
     <overlay>             最后一节之后、不属于任何节的字节
```

**可选头**：`Magic` 为 `0x10B` 用 PE32 偏移，`0x20B` 用 PE32+ 偏移（`ImageBase` 与
`SizeOfStack*`/`SizeOfHeap*` 宽度不同，PE32 另有 `BaseOfData`）。其他 magic 只显示 raw 值并给
`INVALID_SIGNATURE` Note，`SizeOfOptionalHeader` 声明的字节整体保持 `Unparsed`。

**数据目录**：节点名用规范名（`ExportTable`、`ImportTable`、`ResourceTable`、`ExceptionTable`、
`CertificateTable`、`BaseRelocationTable`、`Debug`、`Architecture`、`GlobalPtr`、`TlsTable`、
`LoadConfigTable`、`BoundImport`、`ImportAddressTable`、`DelayImportDescriptor`、
`ClrRuntimeHeader`、`Reserved`）。字段是原始 `VirtualAddress`/`Size`，派生的 `<FileOffset>`
来自 RVA→节映射。**证书表是唯一存文件偏移的目录**，不得走 RVA 换算。

**RVA → 文件偏移**：先看 `SizeOfHeaders` 内的头部映射，再按 `VirtualAddress` +
`max(VirtualSize, SizeOfRawData)` 找节，`delta >= SizeOfRawData` 表示落在节的零填充尾部、
没有文件字节。任何一步找不到都不报警：只显示 RVA，不产生诊断（D-028）。

**`.rsrc` 独立节点**：资源节是 `Container`，子节点按物理偏移排序平铺，因为资源目录是
“目录项 → 偏移”的前向引用而不是嵌套字节范围：

- `ResourceDirectory`：0x10 字节头 + `(NumberOfNamedEntries + NumberOfIdEntries)` 个 8 字节项；
- `ResourceString`：以 `0x8000_0000` 标记指向的 UTF-16LE 名字（WORD 字符数 + 字符）；
- 数据条目：节点名是资源路径 `RT_ICON/1/1033`（第一级映射为 `RT_*`，第三级是 LCID），
  字段是 `OffsetToData`/`Size`/`CodePage`/`Reserved` 与派生 `<FileOffset>`/`<Language>`；
- 其余字节（资源内容、对齐、空隙）一律 `<unparsed data>`。

目录按 `Level` 展开类型/名称/语言三层；每一层都做重复偏移去重，避免共享目录被走两遍。

**纯 DOS / NE 映像**：`MZ` 之后 `e_lfanew` 不指向 `PE\0\0` 时，只把 DOS 头作为结构节点，
其余整块 `<unparsed data>`，并给一条 `UNPARSED_PAYLOAD` Note 说明签名不匹配。
`e_lfanew` 处是 `NE`/`LE`/`LX` 时只在标题标出签名类型（`New Executable (16-bit)` 等），
16 位结构本身不解析。

**已知坑**：`e_lfanew` 必须 ≥ 0x40 且 ≤ 文件长度 − 4，否则是 DOS 程序；`SizeOfOptionalHeader`
可能小于 magic 对应的固定长度，此时节表仍按固定长度定位，避免整体错位；节的
`PointerToRawData` 不与表顺序一致时按偏移排序，重叠部分被裁剪以维持兄弟节点不重叠；
节声明的 `SizeOfRawData` 超出文件时截断并报 `TRUNCATED_PAYLOAD`；`NumberOfRvaAndSizes`
可以小于 16，也可以大于实际声明的可选头空间，两者都以 `SizeOfOptionalHeader` 为准。

**明确不做**：不反汇编或解码指令；不展开导入/导出函数名与 thunk 链；不解析资源内容
（图标、版本、清单都只是数据条目）；不展开 CLI 元数据表；不做套壳/熵/可疑度判断；
不扫描文件内部寻找嵌入物；不对 `VirtualSize` 与 `SizeOfRawData` 的关系、节重叠、
目录指向的实际内容做跨字段校验（D-028、D-050）。

---

## 21. CLIP STUDIO PAINT（.clip）

**规范**：CELSYS 未公开格式。以下结构来自独立读取器的公开研究与真实文件实测（3 个样本，
151–176 MB）。

**命名**：parser `clip`，根 `CLIP STUDIO PAINT (CLIP)`；节点 `FileHeader`、`HeaderChunk`、
`BlockData`、`SqliteChunk`、`FooterChunk`、`Tile[n]`、`BlockStatus`、`BlockCheckSum`。

**结构**（所有整数为 BE 无符号，除注明）：

```text
0x00 "CSFCHUNK"       8 字节签名
0x08 FileSize         u64，等于实际文件长度
0x10 FirstChunkOffset u64，实测固定 24
0x18 chunk[]          每个 chunk = 8 字节 ASCII tag + u64 body 长度 + body
     CHNKHead         body 40 字节：u64 256 / u64 SQLi 绝对偏移 / u64 标识长度(16) / 16 字节标识
     CHNKExta         body：u64 标识长度(40) + "extrnlid"+32 hex + u64 载荷长度 + 载荷
     CHNKSQLi         body：完整 SQLite 3 数据库镜像
     CHNKFoot         body 长度 0
```

下一个 chunk 位置恒为 `当前位置 + 16 + body 长度`，样本中无对齐填充。

**块容器**（`CHNKExta` 载荷的一种）：

```text
BlockDataBeginChunk   4 字节总长度（含自身）、4 字节字符数(19)、38 字节 UTF-16BE 标签、
                      4 字节块序号、12 字节瓦片属性、4 字节有无数据、
                      [4 字节外长、4 字节内长（唯一 LE 字段）、zlib 数据]
BlockDataEndChunk     4 字节字符数(17)、34 字节 UTF-16BE 标签
BlockStatus           标签 + 12 / 元素数 / 元素宽度 / 元素数组（32 位 BE）
BlockCheckSum         同上；元素是 `内长前缀 + zlib 字节` 的 Adler-32
```

瓦片属性 12 字节解读为 `u16 通道数 / u16 保留 / u32 宽 / u32 高`，实测固定
`5 或 1 或 2 通道、256x256`。zlib 数据流从不展开；`<UncompressedLength>` 是
`通道数 × 宽 × 高` 的算术结果，不是解码产物。

**载荷分类**（只看前缀，不扫描内部）：

| 前缀 | 含义 |
|---|---|
| `BlockDataBeginChunk` 标签 | 块容器 |
| LE u32 == 载荷长度−4 且后接 `78` zlib 头 | `TrackActionMixer`/`TrackActionMixer2` 的压缩块 |
| BE u32 == 载荷长度−4 且后接 `78` zlib 头 | `TimeLapseBlob.BlobData` 的压缩块 |
| `RIFF` | WAVE 音频 |
| `ID3` / `FF Ex` | MP3 帧 |
| `CLIP_STUDIO_3D_DATA2`（偏移 4） | 3D 场景 |

**内嵌 SQLite**：`CHNKSQLi` 载荷可直接另存为 `.sqlite3`。解析器直接读页 B-tree
（页大小 512–65536，`SQLite format 3\0` 头），不复制、不写回：

- 只走 table b-tree 的 leaf 页（0x0D）与 interior 页（0x02/0x05），索引叶（0x0A）跳过；
- 记录按 serial type 解码 1/2/3/4/6/8 字节整数、8 字节浮点、UTF-8/UTF-16 文本与 blob；
- 溢出页不拼接：本地前缀照常显示，并标记该行溢出（真实样本无溢出记录）；
- 表列名从 `CREATE TABLE` 文本解析，按列名取值，不依赖列位置——样本中 `Canvas` 有 36/46/66
  列、`Layer` 有 66/68/87 列、`Project` 有 40/44/67 列，且顺序会变。

**已知坑**：`CHNKHead` 记录的 SQLi 偏移必须是真实 chunk 起点，偏移不符只报诊断、不改变解析；
`BlockStatus`/`BlockCheckSum` 的数组长度是块数，值在整个容器内统一，因此只给 `<Summary>` 与
去重值；`BlockDataBeginChunk` 是唯一带总长度的标签，其余标签只有字符数；外长与内长是连续两个
u32，内长为小端，必须按 `buffer[4..]` 取。

**限制**：不展开瓦片像素（不 inflate）、不解析矢量/文本/3D/时间轴对象体、不解释
`ParamScheme`/`ElemScheme` 语义、不校验 Adler-32、不验证 SQLite `integrity_check`、不写回。
其他 CSP 版本的新 chunk tag 与新列保持 `Unparsed`（D-051）。

---

## 22. HTML / XML / SVG

**规范**：HTML Living Standard（void 元素、可省略结束标签、raw text 元素）；XML 1.0；SVG 2。
三者共用一套扫描器，方言只影响容错规则。

**命名**：parser `markup`，显示名 `Markup`，根 `document`；节点名就是标签名（`a`、`h1`、`div`、`z:template`），
其他样式与内容写进节点字段，因此自定义元素与命名空间前缀无需登记。

**结构**：每个标签是一块，嵌套跟随标签结构。容器节点范围内，子元素之间的空隙（start tag、
正文、结束标签）由 `<text>` 合成节点显式覆盖，不留空洞；元素后的对齐空白并入元素本身。

**字段**：`name`、每个属性一项（原样保留引号与否）、`<AttributeCount>`、`<ContentLength>`；
叶子元素另有 `<TextLength>` 与 `content`，两者都只覆盖 start tag 与结束标签之间的正文——
元素范围会延伸到结束标签和并入的尾部空白，正文长度不按节点范围推算。
注释/CDATA 节点有 `comment`/`cdata` 与 `<TextLength>`，节点标题固定为 `Comment`/`CDATA`。
所有文本字段的换行都转义为 `\r`/`\n`，一个值不会跨显示行。文件开头的 BOM 不算内容，扫描从其后开始。

**方言**

| 来源 | 判定 |
|---|---|
| 扩展名 `.html`/`.htm`/`.xhtml` | HTML |
| 扩展名 `.svg` | SVG |
| 扩展名 `.xml`/`.xsd`/`.xsl`/`.xslt`/`.plist`/`.rss` | XML |
| 首个标签 `<!doctype`/`<html`/`<head`/`<body` | HTML |
| 首个标签 `<svg` / `<?xml` | SVG / XML |
| 其他开标签 | XML |

**编码**：先看 BOM（UTF-8/UTF-16LE/BE），再看声明——XML 用 `<?xml ... encoding="..."?>`，
HTML 用 `<meta charset>` 或 `<meta http-equiv="Content-Type" content="...charset=...">`。
都没有时按规范回退 UTF-8。声明的编码无法识别时同样回退 UTF-8。`legacy` 代码页通过
`CodePagesEncodingProvider` 解析，因此 `gbk`/`big5`/`shift_jis`/`euc-jp` 都可读。
根节点的 `<Encoding>` 显示实际使用的编码与判定来源；字节序列对该编码非法时整段显示 hex 并报
`INVALID_ENCODING`。
**容错**（全部只报诊断并继续）

- 结束标签缺失：`TRUNCATED_CHILD` warning，元素结束于遇到的下一个同级标签或文件末尾。
- 未加引号的属性值：接受，按原样显示。
- 引号缺失：`INVALID_ENCODING` warning，读到文件末尾为止。
- 游离结束标签：`SCHEMA_MISMATCH` note，并入当前节点。
- 正文夹杂二进制：字节照常作为正文，不中断扫描。

**HTML 专属规则**：void 元素（`br`/`img`/`meta`/`link`/`hr`/`input` 等）不进入栈；`script`/
`style`/`textarea`/`title` 内容按原文吞到自身结束标签，其中的 `<` 不当作标签；`p`/`li`/`td`/
`tr`/`option` 等在规则允许时可省略结束标签。XML 与 SVG 不使用这些规则。

**性能**：1 MiB 滑动窗口顺序扫描，只记录偏移与名称，不缓存正文。362 MB XML 约 1.6 秒、
10 万节点、深度 14；497k 节点的 OpenTK XML 约 2.9 秒。构建节点与范围传播都是迭代实现，
数千层嵌套不会耗尽调用栈。

**限制**：不做实体展开、CSS/JS 解析、DOM 规范化（不补 `<tbody>`、不改写错位标签）、
不做编码探测（按 UTF-8 严格解码，失败回退 Windows-1252）。base64 正文与超长属性值只按
`ParseLimits` 显示前缀（D-053）。

---

## 26. Blu-ray MPLS / CLPI

**规范**：BDA Blu-ray Disc Read-Only Format（header 5.3、PlayList 5.4、PlayListMark 5.5、
ClipInfo 5.6、SequenceInfo 5.7、ProgramInfo 5.8、CPI 5.9、ClipMark 5.10）。结构对照
libbluray `mpls_parse.c` / `clpi_parse.c`。

**通用**：两个文件都是大端，开头 8 字节 `type_indicator`（4 字母 + 4 位 ASCII 版本）；
`MPLS` header 是 3 个 u32 偏移 + 20 字节 reserved，`CLPI` header 是 5 个 u32 偏移 +
12 字节 reserved，因此两者的首个 section 都从偏移 40 开始。

**MPLS 树**：`Header` → `AppInfoPlayList` → `PlayList`（内含 `PlayListHeader`、
`PlayItem[n]`、`SubPath[n]`）→ `PlayListMark` → 可选 `ExtensionData`；未覆盖区间为
`<padding>`。PlayItem 与 SubPath 都按自身长度前进，因此内部未知字段安全。

**CLPI 树**：`Header` → `ClipInfo` → `SequenceInfo` → `ProgramInfo` → `CPI` → `ClipMark`
→ 可选 `ExtensionData`。

**已知坑**

- PlayItem 的 flags 是 11 位 reserved + 1 位 `is_multi_angle` + 4 位
  `connection_condition`；按 u16 读时多角度位在 **bit 4**。
- `still_time` 在 `still_mode != 1` 时是 reserved，不是时长。
- STN stream 条目的两段长度都是 **u8**，不是 u16；secondary audio/video 的引用表在
  两段之后，奇数条数后面要跳过 1 字节对齐。
- `STN_table` 的 u16 长度**不含**自身 2 字节。
- CPI 的 EP map 偏移基准点是 **`CPI_type` 字之后**，不是 section 起点，也不是长度字段起点；
  差 2 字节就会读到错误的 fine 表偏移。
- `number_of_EP_fine` 是 18 位，跨两个 16 位字（高 2 位在第一个字里）。
- coarse 条目 8 字节、fine 条目 4 字节（不是 3 字节）；按 3 字节读会在第二个条目后错位。
- ClipInfo 的 reserved 是 **2 字节**，按 1 字节读会让 `clip_stream_type` 整体错位。
- ProgramInfo 的 ISRC 在属性长度**之内**，不是属性之后。
- `ClipMark` 长度可以是 0，此时没有 `number_of_marks` 字段。

---

## 23. RawData

- 无规范；未知格式/损坏文件兜底，不抛异常。
- 根节点下单个 `Data` 节点，覆盖整个文件；仍遵守惰性读取，不整块进内存。
- 报告标明“未识别格式”。

---

## 24. 内嵌 ID3 / EXIF / ICC

不是顶层探测目标，由容器在对应位置调用。

**ID3v2**：入口 RIFF `id3 `（WAVE）、MP3 文件头；支持 v2.2/2.3/2.4、tag header/extended header/footer/
frames（`frame[n].`）；synchsafe 尺寸、unsynchronisation、帧编码；压缩/加密帧只保留 payload；
v2.4 优先按 synchsafe，合法帧边界时才接受普通 BE；CHAP/CTOC 子帧复用帧循环；
APIC 只标注类型与长度。文本按帧的 encoding 字节解码；非法序列显示 `\xNN`，
换行/控制字符按 §7.1 转义，不静默丢弃。

**EXIF**：入口 JPEG APP1（跳过 `Exif\0\0`）、PNG `eXIf`（直接 TIFF header）、
PSD 1058/1059（数据以 TIFF header 开始时）；结构 TIFF header → IFD0 → IFD1 链、
Exif/GPS/Interop 子 IFD；offset 相对 TIFF header；越界/循环 IFD/大字符串有保护；
字段名用官方标签名（`IFD0.Make`、`ByteOrder`、`TIFFMagic`、`IFDOffset`）；
MakerNote 只识别签名并标注未解析；缩略图只做范围检查；GPS 生成 `Computed.GPSPosition`。

**ICC**：入口 PNG `iCCP`（zlib 解压后）、JPEG APP2 单段、PSD 1039；128 字节 header →
tag count(u32) → tag table（12 字节项：signature/offset/size）→ tag payload；
字段用规范原名（`Profile size`、`Preferred CMM type`、`Profile version`、`Profile/device class`、
`Data colour space`、`Profile connection space (PCS)`、`Rendering intent`、`Profile ID` 等）；
tag 数据用 `Tag[n].`；常见 tag type `XYZ /curv/para/text/desc/mluc/sig /sf32/ui32/ui16/
ui08/dtim/meas/view/chrm` 解析为字段；LUT 类只解析通道数、矩阵、网格声明与 CLUT precision；
未知 tag type 只给 Note；不做颜色变换/跨 tag 一致性；JPEG 多段不拼接。

**限制**：IFD 深度 6、总数 32、链长 8 防循环；ICC tag 条目/数组/LUT 声明受
`MaxDataLines`；tag 范围受 profile size 约束。

---

## 25. 格式状态

| 格式 | 状态 | 备注 |
|---|---|---|
| Raw | 稳定 | 兜底 |
| RIFF | 稳定 | `LIST:movi` 整体不展开 |
| EBML | 稳定 | 重点测试 unknown size |
| FLV | 稳定 | Enhanced audio 未展开；Multitrack/AMF3 已支持 |
| ASF | 稳定 | Data Packets 不切分；Index Blocks 未展开 |
| FBX | 稳定 | 32/64 位记录；deflate 数组只记长度；footer framing 可选展开 |
| PNG | 稳定 | CRC 按需（含 IDAT/fdAT）；`eXIf`、`iCCP`、`cICP`、`mDCV`/`cLLI`；`caBX` JUMBF/C2PA |
| JPEG | 稳定 | APPn 按 Identifier；Exif/XMP/8BIM/单段 ICC/MPF/JPEG XT-JUMBF；多流容器 |
| ISOBMFF | 稳定 | 最大；ASC/SPS/PPS/FLAC/fdel/alis 已补全 |
| MIDI | 稳定 | `MThd`/`MTrk`、逐事件、running status/SysEx/meta |
| PSD/PSB | **不稳定** | 私有 descriptor/adjustment/layer effect 可能只显示原始范围 |
| Ogg | 稳定 | Page 级树；codec header；setup header 与音视频 packet 不解码 |
| FLAC | 稳定 | metadata block 树；音频帧整体 `Unparsed` |
| Blender | 稳定（无压缩） | 块序列 + SDNA；其余内存块 `Unparsed`；ZSTD/Gzip 按 Raw |
| Protobuf | 稳定（启发式） | 无 `.proto`；文本/嵌套消息/字节分类是显示启发式 |
| NBT | 稳定（无压缩） | 12 种 tag；压缩 NBT/MCA 按 Raw |
| MP3 | 稳定 | ID3v2/ID3v1/APEv2 边界 + 逐帧头；Xing/Info/VBRI 头识别；payload 不解码 |
| USM | 稳定 | CRID + @SFV/@SFA/@ALP/@SBT；@UTF 表；基本流不解码；不实现解密 |
| GGUF | 稳定 | Header + metadata + tensor info + 对齐后的 TensorData；权重不解码 |
| PE | 稳定 | 头链 + 节表 + 每节原始字节 + overlay；`.rsrc` 目录树；节内容不解码；仅 `MZ` 时只解析 DOS 头 |
| CLIP | 稳定（3 样本） | `CSFCHUNK` 容器 + 块容器 + 内嵌 SQLite；瓦片/矢量/3D 不解码 |
| HTML/XML/SVG | 稳定（5 样本） | 标签即块；嵌套跟随标签；HTML void/省略结束标签；正文与注释写入字段 |
| Blu-ray MPLS/CLPI | 稳定（4 样本） | 大端；section 与记录按自身长度前进；STN/CPI 位打包；不解析 ExtensionData |
| ID3/EXIF/ICC | 稳定 | 内嵌解析器，不做顶层探测 |
