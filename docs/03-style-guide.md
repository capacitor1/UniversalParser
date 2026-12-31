# 03 — 全局风格指南

> 定义解析结果、字段、节点、诊断、Hex、导出与 GUI 的统一风格。
> 与 `02-product-decisions.md` 冲突时以 `02` 为准。适用于 v1.5.0。

## 1. 总原则

```text
原始优先 · 官方命名优先 · 解释不覆盖原始值 · 诊断不伪装成数据 · 显示层不篡改解析层
```

读者必须能区分：原始字段、解析器派生值、Note/Warning/Error。

## 2. 字段命名

- 原始字段名来自官方规范并保持官方写法（snake_case/camelCase/PascalCase/prose label 原样），
  不翻译、不统一大小写、不加单位、不用 UI 友好名替代。
- 规范同时有代码标识符与 prose label 时用代码标识符；只有 prose label 时保留原写法。
- 官方没有稳定标识符的原始字段用描述性英文键，**不加尖括号**（如 `unknown_flag_0`）；
  本工具命名需在 `08-format-notes.md` 标注。
- 派生值（payload length、枚举含义、计算时间/尺寸/校验等）可用尖括号，优先行内解释。

## 3. 值的显示

- 默认：`official_name = raw_value`，保留规范进制/格式，不擅自加单位/换算/补前导零。
- 短解释：`data_flag_example = 0F (C1|C2|H1)`；括号内不重复原始值、不塞多行。
- 长解释：原始字段后另起尖括号条目，如 `<DecodedMeaning> = ...`。
- 尖括号只允许：非原始派生值、关键短 `<Note>`、解析器错误（`<Error>`/`<Message>`/`<ErrorCode>`）。
  禁止原始字段加尖括号、禁止用 `<Warning>` 代替结构化诊断。
- 规范已有 `size`/`length` 时先展示它，不要用 `<PayloadLength>` 取代。
- 已知内容按设计不解码（D-045）：不写“未解码/未解析”Note，压缩方式由原始字段表达，
  未解释范围用 `<PayloadLength>`/`<UnparsedLength>` 等派生条目；只有真正未知的块/尾部保留 Note
  并同时给长度条目。尾部/填充用 `<trailing data>`/`<zero fill>`/`<unparsed data>` 等显式节点。
- D-011 仅 PNG `iCCP`/`zTXt`/压缩 `iTXt` 可有界解压：保留原始压缩长度，解压结果用尖括号；
  失败只报 `INVALID_ENCODING`；超限只显示前缀并报 `LIMIT_STRING`/`LIMIT_BLOB`。

## 4. 字段顺序

`原始字段（按结构顺序） → 行内解释 → 派生字段 → Note → Warning → Error`。
带尖括号的解释紧跟对应原始值；错误只有在导致后续不可读时才提前。

## 5. 节点命名

- 标题（右侧）：`(OptionalMarker)NoSpaceTitle 'RawID'`；私有厂商子项用 `(Vendor)` 前缀，
  如 `(QuickTime)Title '©nam'`、`(Canon)Thumbnail 'CNTH'`。
- `NoSpaceTitle` 首字母大写无空格；`RawID` 与文件字节一致：可打印单字节原样（含尾空格）、
  不可打印 `\xNN`、GUID 大括号、部分 varint `0x...`；单引号内不改大小写/不补空格；
  不追加 `[truncated]` 等状态（由 Kind/诊断表达）。
- 树节点名只显示 `ProcessedTagId`：根用格式全称；4CC 格式用 4CC；语义格式用语义名；
  JPEG 用 mnemonic；Protobuf 用 wire type 名；NBT 用 tag 类型名（名称/索引在右侧）。
- 合成节点：`<unparsed data>`、`<trailing data>`、`<padding>`、`<zero fill>`。
- 未知块：`UnknownBox 'xxxx'`/`UnknownChunk 'xxxx'`；完全未解析用 `<unparsed data>`；
  不用 `[Parser Error]` 当节点名。
- 身份字段不重复：已在标题出现的 4CC/GUID/marker/节点名不在字段区重复；原始 `size`/`length`/
  version 等结构字段仍保留。

### 5.1 专项命名

- **JPEG APPn**：顺序 `Identifier`、`<ApplicationFormat>`、内容字段或 `<UnparsedLength>`；
  按 Identifier 而非 APP 序号分派；未注册 Identifier 不产生 Note；无 NUL 终止符只给结构性 Note；
  `Adobe` 固定 5 字节签名，后两字节 version 不是终止符；XMP 返回原文不解析 XML。
- **Protocol Buffers**：字段身份是 `field_number` + `wire_type`；树只显示 wire type 规范名；
  标题 `VarintField '1'` 等；原始键 `field_number/wire_type/key/value/length/end_group_field_number`；
  派生 `<PayloadKind>`/`<Text>`/`<HexPreview>`/`<FieldCount>` 等；`<PayloadKind>` 只是显示启发式。
- **NBT**：树只显示规范类型名；名称/索引在右侧标题（`Compound 'root'`、`Int '[0]'`）；
  命名 tag 原始字段 `type/name/value`；派生 `<Index>`/`<ElementType>`/`<HexPreview>` 等；
  大数组不逐元素建节点，列表元素逐个建节点。
- **Wwise BNK**：顶层 chunk 树名用 4CC；`DATA` 子节点 `Media[n]`；`HIRC` 子节点用 HIRC 类型名
  （未知类型 `HircObject0xNN`）；标题 `BankHeader 'BKHD'`、`Media '0x...'`、
  `Sound '0x...'`；媒体标题已带 ID，不在字段区重复；未知 chunk 标题 `UnknownChunk 'xxxx'`。
- **Wwise PCK**：树为 `Header`/`Data`；表节点 `PackageHeader`、`Languages`、`BankIndex`/`StreamIndex`/`ExternalIndex`，
  表项 `BankIndexEntry[n]`/`StreamIndexEntry[n]`/`ExternalIndexEntry[n]`，数据项 `Bank[n]`/`Stream[n]`/`External[n]`；
  标题 `PackageHeader 'AKPK'`、`Bank '0x...'`、`Stream '0x...'`、`External '0x...'`（外部 ID 16 位 hex）；
  `StreamIndexEntry` 与 `ExternalIndexEntry` 追加 `<Entry>` = 十进制 ID（供 WEM 重命名使用）。
- **GIF**：平铺节点名 `Header`、`LogicalScreenDescriptor`、`GlobalColorTable`/`LocalColorTable`、
  `ImageDescriptor`、`ImageData`、`GraphicControlExtension`/`ApplicationExtension`/`CommentExtension`/`PlainTextExtension`、
  `Trailer`；标题 `Header 'GIF89a'`、扩展 `GraphicControlExtension '0xF9'`、`Trailer '0x3B'`；
  色表字段 `Entry[n].Red/Green/Blue` + 派生 `<Entry[n].Color>`，图像数据给 `<SubBlockCount>`/`<CompressedDataLength>`；
  Comment Extension 给 `Comment`（合并子块文本，UTF-8→Windows-1252 预测）+ `<TextByteLength>`。
- **IVF**：树为 `FileHeader` + `Frame[n]`；标题 `FileHeader 'DKIF'`、`Frame`；头字段 `version`、
  `headerLength`、`codec`（FourCC）+ 派生 `<CodecName>`、`width`/`height`、`timebaseDenominator`/
  `timebaseNumerator`、`frameCount`、`unused`；派生 `<FrameRate>`（denominator/numerator，最多 3 位小数）；
  帧字段 `size`、`timestamp` + 派生 `<PayloadLength>`。
- **FSB5**：树为 `FileHeader`、`SampleHeaders`（`SampleHeader[n]`）、可选 `NameTable`、`SampleData`（`SampleData[n]`）；
  标题 `FileHeader 'FSB5'`、`SampleHeader`、`NameTable`、`SampleData`；sample header 原始 `mode`（hex）+
  `Chunk[i].type/size` 与特定字段，派生 `<SampleRate>`/`<Channels>`/`<DataOffset>`/`<SampleFrames>`/
  `<ExtraChunkCount>`；名称表 `Sample[n].nameOffset`/`Sample[n].Name`；数据节点派生 `<DataOffset>`/`<PayloadLength>`。
- **MiniDump**：树为 `Header`、`StreamDirectory`（`StreamDirectoryEntry[n]`）与流节点（`ThreadListStream`、
  `ModuleListStream` 等，未知类型 `UnknownStream[0x...]`）；列表流子节点 `Thread[n]`/`Module[n]`/`MemoryRange[n]` 等；
  标题 `Header 'MDMP'`、`ThreadListStream '0x00000003'`、`Thread '0x...'`、`Module`、`MemoryRange`、
  `ExceptionStream '0x00000006'`；未知流标题 `UnknownStream '0x...'`；根级引用数据节点 `MemoryData[n]`、
  `ModuleName[n]`、`ModuleCvRecord[n]`、`ThreadContext[n]` 等给 `<PayloadLength>` 及关键派生字段。
- **百分比与统计**：百分比只经 `ValueFormat.Percentage`，小数位来自进程内设置（默认 3）；
  字段、饼图、导出使用同一精度。

## 6. 诊断

- 模型：severity（Note/Warning/Error）、稳定英文 code、英文短 message、可选 range/detail。
- 显示：`<Note> = ...`、`<Warning> = ...`、`<Error> = ...`、`<Message> = ...`、`<ErrorCode> = ...`；
  异常堆栈只进日志，错误不改变 RawData 范围。
- 截断：节点范围是实际可读范围；有 `TRUNCATED_*` 诊断；不把节点名改成 `xxx [truncated]`。

## 7. 数值与文本

- 原始值按规范进制；派生值用括号/独立条目；`InvariantCulture`；不加千分位（报告可读区除外）；
  64 位值不用 `int` 格式化。
- 文本按声明编码解码，保留原始语言；控制字符用 `\0`、`\r`、`\n`、`\t`、`\xNN`，Hex ASCII 用 `.`。
- NUL 结尾字符串显示 `ThisIsText\0`，不拼入后续 padding；长度前缀/固定宽度只显示实际 payload，
  固定宽度 NUL padding 可裁掉；有编码标识按标识解码，非法字节整段显示 `\xFF` 形式；
  无编码标识先严格 UTF-8 再 Windows-1252，都不像文本则 hex；Latin-1 只用于 4CC/签名身份。
- 多行文本保持一个字段（换行显示 `\n`）；截断边界不误报末字符非法，显示前缀并给 `LIMIT_STRING`。
- 时间：原始字段优先；派生人类可读时间放括号/独立条目；时区/纪元明确，不擅自本地化。

## 8. RawData 与 Hex

- RawData = 当前节点完整编码范围（含 header）；例外：JPEG `SCAN` 的 RawData 是熵编码数据，
  不含 marker，需在格式笔记记录；不得把异常文本/padding/其他节点数据当 RawData。
- Hex：16 字节/行；offset 8 位（≤4 GB）或 16 位（>4 GB）；hex 大写；ASCII 32..126 其余 `.`；
  只读、支持复制、按 source range 读取；最后一行不越界读下一个节点。
- 表头/文字/选区/鼠标命中共用 `HexDumpFormatter` 列计算，字节跨度→列走 `GetColumnSpan`；
  字体/DPI 变化后重测；大节点只渲染可见行，不预加载整块。

## 9. 导出报告

- 目标是**故障分析文档**，不是 UI 截图或旧版兼容文本；UTF-8 纯文本，转义 `\n`/`\t`/控制字符。
- 结构：Summary（File/Size/Detected format/Probe confidence/Probe priority/Probe evidence/
  Node path+range）→ Diagnostics → Structure → Fields → Hex → Read Limits。
- Fields 与 Structure 始终完整；Summary 探测三项始终写入，证据为空写 `(none)`；
  Hex 是唯一二进制窗口：`<=256 KiB` 完整，更大时首 128 KiB + 尾 128 KiB + 说明并提示 `Export Raw`；
  无 `MaxExportBytes`；流式、可取消、有进度；文件名 sanitize（含 Windows 保留名与上标数字形式）。

## 10. GUI 文案

- 全英文；文件内容语言保留；错误摘要简短，堆栈只进日志；不显示调试信息。
- 根节点固定字段见 D-025；创建时间用 UTC；字段列表区分原始/派生/Note/Warning/Error；
  长值提供 tooltip/复制；统计视图只写功能性说明；字段搜索/过滤明确不做（D-021）。

## 11. 反例

```text
<DataOffset> = 0x10      // 原始字段加尖括号
data_offset = 0x10       // 官方是 DataOffset 却改 snake_case
DurationMs = 1000        // 原始字段名被加单位
<Note> = every explanation // Note 滥用
RawData = exception text // 伪造 RawData
```

正确方向：`DataOffset = 0x10`、`size = 1234`、`<PayloadLength> = 1234`、
`data_flag_example = 0F (C1|C2|H1)`、`<ErrorCode> = TRUNCATED_PAYLOAD`。
