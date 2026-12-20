# UniversalParser v1.1.0 发布记录

> 日期：2026-12-21 · 类型：正式发布（源码提交 + `v1.1.0` 标签 + GitHub Release）

## 产物

```text
dist/
├─ UniversalParser_1.1.0.exe             1,609,375 bytes
└─ universalparser.limits.example.json      87 bytes（maxDataLines = 100000）
```

- Windows x64、framework-dependent、单文件发布；目标机器需要 **.NET 10 Desktop Runtime (x64)**。
- App 启用 `RollForward=LatestMajor`；未做代码签名、压缩打包或安装器。
- SHA-256（exe）：`FC01905D1245A0731D3D8FB1CCFAAB5A4855F5692AB71BC6121D170AC9B5E77F`
- SHA-256（limits 示例）：`4AFC50ED862B83F07EE387F249BBC00078984B246C597221A2D464FD8FAD8D61`
- 文件版本：`1.1.0.0`；产品版本：`1.1.0+1b23ccd77154d2f7a547b9053ef7b80021f60fdd`
- 启动验证通过：进程存活、主窗口标题为 `Universal Parser`（未截图）。

## 构建

```powershell
Remove-Item dist\* -Force
dotnet publish src/UniversalParser.App/UniversalParser.App.csproj `
  -c Release -r win-x64 -p:SelfContained=false `
  -p:PublishSingleFile=true `
  -p:DebugType=None -p:DebugSymbols=false -o dist
Remove-Item dist\*.xml -Force
Rename-Item dist\UniversalParser.exe UniversalParser_1.1.0.exe
Copy-Item universalparser.limits.example.json dist\
```

## 本版增量

### 1. PNG `caBX` 解析（D-044）

- `caBX` 作为 `Container`，其下按 ISO/IEC 19566-5 生成 JUMBF box 树。
- 解释类型：`jumb`、`jumd`、`cbor`、`json`、`bfdb`、`bidb`、`c2sh`；
  `xml`/`uuid`/`jp2c` 与其他类型保持 `Unparsed` + `<UnparsedLength>` + Note。
- `jumd` 输出 `Type`、`<TypeName>`、`Toggles`（Requestable/Label/ID/Signature/Private field）、
  `Label`、`ID`、`Signature`、`Private`；`c2sh` 另给 `<Salt>`。
- `cbor` 输出通用 CBOR 摘要 `<CBOR:path>`，可读到 `softwareAgent.name = ChatGPT`、
  `claim_generator_info.name = OpenAI Media Service API`；不解释 C2PA 断言语义、不验证签名。
- `bfdb` 输出 `Control`、`Media Type`、可选 `File Name`；`bidb` 只给 `<EmbeddedFileDataLength>`。
- 支持 32/64 位 LBox 与 `LBox == 0` 开区间；非法长度、截断均有诊断。

### 2. 移除“数据未解码”类 Note（D-045）

- 删除所有“已知内容但按设计/成本不解析”的 Note：PNG `IDAT`/`fdAT`、JPEG scan、FLV 音视频
  payload、ASF Data Packets/Index Blocks/Padding、FBX deflate 数组、FLAC 音频帧、Blender
  内存块/缩略图、PSD 像素、Ogg setup header、MIDI SysEx、AVI `LIST:movi`、EBML block 元素、
  ICC LUT 表、8BIM 缩略图/descriptor 等。
- 未解释范围统一由 `<PayloadLength>`、`<UnparsedLength>`、`<UnparsedPayloadLength>`、
  `<DataLength>` 等派生长度条目表达，不静默丢弃。
- 真正未知的内容仍保留 Note（未知 chunk/box/GUID/4CC、未注册 JUMBF 类型、未知尾部、
  未定义 meta event），并始终配有长度条目。

### 3. MP3 原始解析（D-046）

- 新增 parser `mp3`，根节点 `MPEG Audio Layer III`；树为 `ID3v2`（可选）+ `AudioFrames` +
  `ID3v1`/`ID3v1 extended`/`APEv2`（可选）。
- 每帧只读 4 字节头：`Version`/`Layer`/`Protection bit`/`Bitrate`/`Sampling frequency`/
  `Padding bit`/`Private bit`/`Channel mode`/`Mode extension`/`Copyright`/`Original`/`Emphasis`；
  派生 `<FrameLength>`/`<SamplesPerFrame>`/`<FrameDurationSeconds>`。
- 支持 MPEG-1/2/2.5 的 Layer I/II/III 位速率与采样率表。
- 首帧为 `Xing`/`Info`/`VBRI` 时命名为 `VbrHeader` 并读取 `Frames`/`Bytes`/`Quality`。
- ID3v2 复用共享 `Id3Parser`（v2.2/2.3/2.4）；尾部识别 ID3v1/1.1、ID3v1 extended、APEv2。
- 帧链损坏时向后扫描，需两个连续帧头才接受，跳过区间成为 `<unparsed data>`；
  free-format 帧报 `INVALID_LENGTH` 并停止。
- 探测：有 ID3 标签时确认标签后首个帧头，无标签时要求两个连续帧头；`ProbePriority = 115`。

### 4. CRI USM（Sofdec2）原始解析（D-047）

- 新增 parser `usm`，根节点 `CRI USM (Sofdec2)`；树为 `CridHeader` →
  `VideoChunk`/`AudioChunk`/`AlphaChunk`/`SubtitlesChunk`。
- 每块只解析 0x18 字节头：`Length`、`HeaderSize`、`PaddingSize`、`ChannelNumber`、
  `ChunkType`（0 data / 1 header / 2 comment / 3 seek）、`FrameTime`、`FrameRate`。
- `@UTF` 表作为 `CriTable` 子节点：读取 header、列 schema（name/constant/row 三种 flag
  与 13 种类型）、行与字符串池；行按需逐格读取。
- 已覆盖表：`CRIUSF_DIR_STREAM`、`VIDEO_HDRINFO`、`AUDIO_HDRINFO`、`VIDEO_SEEKINFO`、
  `AUDIO_HEADER`；`mpeg_codec`（1/5/9）、`audio_codec`（2/4）、`stmid`、`alpha_type`
  显示为「数值 (含义)」。

### 5. GGUF 原始解析（D-049）

- 新增 parser `gguf`，根节点 `GGUF (GGML Universal File)`，有 architecture 时标题为
  `GGUF (<arch>)`；树为 `Header` + 每条 metadata 一个 `Metadata` + 每个 `TensorInfo` +
  对齐补齐的 `<padding>` + `TensorData`。
- 12 种 metadata 值类型全部支持，含 string、array 与嵌套数组；所有元素完整输出。
- 张量信息输出 `name`、`n_dimensions`、`dimensions[n]`、`type`、`offset`，并派生
  `<ElementCount>`、`<BitsPerWeight>`、`<WeightDataLength>`（按 ggml 块布局推算）。
- 字节序由 `version` 字判定（GGUF 无 big-endian 标记字段）；`general.alignment` 缺省 32。

### 6. 取消格式内私有软上限（D-048）

- 表格行、CBOR 标量/集合、JUMBF box 一律完整输出，不出现“只显示前 N 项”的裁剪。
- 声明行数超出自身 section 时按 `SCHEMA_MISMATCH` 诊断并读取物理存在的行，这是格式错误
  而不是显示裁剪。
- `MaxDataLines` 默认值从 10,000 提升到 **100,000**；JSON 全局配置仍是唯一上限来源。

### 7. PE/COFF（EXE / DLL）纯格式解析（D-050）

- 新增 parser `pe`，根节点 `Portable Executable (PE)`（有 COFF 头时标题为 `PE (<Machine>)`）。
- 树为 `DosHeader` → `DosStub` → `Signature` → `CoffHeader` → `OptionalHeader`（PE32 0x60 /
  PE32+ 0x70）→ 16 个数据目录节点 → `SectionHeader[n]` → 各节原始字节 → `<overlay>`；
  节间与头部对齐空隙为 `<padding>`，未归属字节为 `<unparsed data>`，每字节恰好被一个节点覆盖。
- 数据目录的 `VirtualAddress` 是 RVA，派生 `<FileOffset>` 按头部映射与节表换算；落不进任何
  节时只显示 RVA、不报警。证书表是唯一存文件偏移的目录，直接当作偏移使用。
- `.rsrc` 为独立 `Container`：按物理偏移平铺 `ResourceDirectory`、`ResourceString` 与数据
  条目（`RT_ICON/1/1033` 形式，第三级同时派生 `<Language>`），资源内容一律 `Unparsed`。
- 只有 `MZ` 而无 `PE\0\0` 时只解析 DOS 头，其余整块 `Unparsed`，`e_lfanew` 处是
  `NE`/`LE`/`LX` 时只在标题标出签名类型（如 Windows 95 里 4 KB 的 `Setup.exe`）。
- 探测只看 offset 0 的 `MZ` 与 `e_lfanew` 指向的 `PE\0\0`，从不扫描文件内部，
  因此不会像 7-zip 那样被内嵌的压缩包 magic 误导；`ProbePriority = 172`。
- 明确不做：反汇编、导入/导出函数名展开、资源内容解析、CLI 元数据表展开、
  套壳/熵/可疑度判断、`VirtualSize` 与 `SizeOfRawData` 的跨字段告警。

## 验证

- `dotnet build UniversalParser.sln`：0 warning / 0 error（`latest-all`）
- `dotnet test UniversalParser.sln`：**219 passed**
- `dotnet format UniversalParser.sln --verify-no-changes`：通过
- `caBX.png`（1,868,015 bytes，ChatGPT 生成）：8 个 `jumd` 与
  `c2pa.actions.v2`/`c2pa.hash.data`/`c2pa.claim.v2`/`c2pa.signature` 全部可读。
- USM 5 个样本（59–95 MB）：全部 Strong 匹配，chunk 5,434–20,273，树校验通过，95 MB 约 420 ms。
- MP3 4 个样本（45 KB–2.5 MB）：全部 Strong 匹配，帧数与 Xing 声明一致，2.5 MB 约 78 ms。
- GGUF `Qwen2.5-VL-7B-Instruct-q4_0.gguf`（4,431,389,248 bytes）：28 条 metadata、
  339 个 tensor info、`TensorData` 4,425,437,184 bytes；树校验零错误、零诊断，约 2.7 s。
- PE 真实样本：`C:\Windows\System32` 与 `C:\Windows\SysWOW64` 下 7,280 个 EXE/DLL
  （含 32 位与 64 位、有/无资源、有/无签名），树校验零错误、零诊断，全部约 2.5 s；
  `dist/UniversalParser_1.1.0.exe` 自身识别为 `PE (AMD64)`，`.rsrc` 展开为 21 个节点，
  overlay 12,867,359 bytes 完整覆盖。

## 已知限制

- 不验证 C2PA 签名、证书链、内容哈希或断言语义（D-028）；`xml`/`uuid`/`jp2c` 内容未解释。
- MP3 帧 payload 不解码；free-format 帧无长度可算，解析在该处停止；不做帧 CRC 与时长校验。
- USM 基本流（MPEG-2/H.264/VP9、ADX/HCA、字幕）不解码；不实现 chunk/HCA 解密。
- GGUF 张量权重不解码；不解析 `chat_template` 的 Jinja 语义；不校验 tensor offset 对齐与重叠。
- PE 节内容不解码、不反汇编；导入/导出函数名不展开；资源内容不解析；CLI 元数据表不展开；
  不做套壳/熵判断；仅有 `MZ` 时只给 DOS 头。
- 其余限制见 `docs/01-open-issues.md`。

## GitHub 发布（2026-12-21）

- 源码提交 [`aaa84e9`](https://github.com/capacitor1/UniversalParser/commit/aaa84e9d388a728733ef831c0ab15ed47b597f32)
  已推送到 `main`；`v1.1.0` 标签（annotated）指向该提交。
- [UniversalParser v1.1.0 Release](https://github.com/capacitor1/UniversalParser/releases/tag/v1.1.0)
  已正式发布（非 draft、非 prerelease），并确认为 latest。
- 两个附件重新下载后核对，大小与 SHA-256 均与本地 `dist/` 一致：
  - `UniversalParser_1.1.0.exe`：1,609,375 bytes，
    SHA-256 `FC01905D1245A0731D3D8FB1CCFAAB5A4855F5692AB71BC6121D170AC9B5E77F`。
  - `universalparser.limits.example.json`：87 bytes，
    SHA-256 `4AFC50ED862B83F07EE387F249BBC00078984B246C597221A2D464FD8FAD8D61`。
- EXE 启动验证通过：进程存活、主窗口标题为 `Universal Parser`、文件版本 `1.1.0.0`；未截图。
- 发布说明包含各格式范围、读取上限变更、验证结果与两个附件的校验值。
