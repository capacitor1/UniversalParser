# UniversalParser v1.5.0 发布记录

> 日期：2027-01-01 · 类型：正式发布（源码提交 + `v1.5.0` 标签 + GitHub Release）

## 产物

```text
dist/
├── UniversalParser_1.5.0.exe              1,961,631 bytes
└── universalparser.limits.example.json           87 bytes（maxDataLines = 100000）
```

- Windows x64，framework-dependent 单文件，需要 **.NET 10 Desktop Runtime (x64)**。
- 文件版本：`1.5.0.0`。
- SHA-256（exe）：`46A89DF38611EAED4ABE6F834F49BC0F3FCF138FEEC622B1DEA7155DA8807700`
- SHA-256（limits 示例）：`4AFC50ED862B83F07EE387F249BBC00078984B246C597221A2D464FD8FAD8D61`
- 启动验证通过：窗口标题 `Universal Parser`，文件版本 `1.5.0.0`。
- 未做代码签名、未打包安装器。

## 构建命令

```powershell
Remove-Item dist\* -Force
dotnet publish src/UniversalParser.App/UniversalParser.App.csproj `
  -c Release -r win-x64 -p:SelfContained=false `
  -p:PublishSingleFile=true `
  -p:DebugType=None -p:DebugSymbols=false -o dist
Remove-Item dist\*.xml -Force
Rename-Item dist/UniversalParser.exe UniversalParser_1.5.0.exe
Copy-Item universalparser.limits.example.json dist/
```

## 本次改动

### 1. Wwise SoundBank（BNK，D-061）

- 新增顶层 `bnk` parser：小端 `4CC + u32 size + payload` chunk 树，解析 `BKHD`、`DIDX`、
  `DATA`、`HIRC`；其他已知/未知 chunk 保持显式 `Unparsed`。
- `BKHD` 读取版本、SoundBank/语言/项目 ID、`uAlignment`/`uAltValues`；版本 ≥ 143 追加
  `dwBankType` 与 16 字节 Hash，尾部为 `<PaddingLength>`。
- `DIDX` 的 12 字节条目映射到 `DATA` 的 `Media[n]` 容器；每个媒体范围复用
  `RiffDocumentParser` 有界入口，内嵌 RIFF/WAVE 子树保持正常 RIFF 节点；零/非零间隙分别为
  `<padding>`/`<unparsed data>`。
- `HIRC` 只展开对象头（类型/长度/对象 ID），对象体不解码；未知类型名 `HircObject0xNN`；
  对象标题直接用 `Sound '0x...'` 等类型名。
- 探测优先级 `945`：偏移 0 为 `BKHD` 且声明大小/版本有效时 `Strong`，残缺或字段非法时 `Weak`。
- RIFF 的 Wwise `BKHD` handler 同步为相同字段布局。
- 真实样本目录 648 个 BNK 全部识别为 `bnk`，树校验零错误；共 14,268 个 `Media[n]` 条目与
  45,747 个 HIRC 对象；8 个预取媒体产生 16 条 `TRUNCATED_PAYLOAD` 警告（RIFF 与 data 各一条）。

### 2. Wwise File Package（PCK，D-062）

- 新增顶层 `pck` parser：解析 `AKPK` 头（版本、语言/Bank/Stream/External 表大小）、语言映射、
  Bank/Stream/External 索引表及数据区；支持现代带 External 表与旧版无 External 表头布局。
- 数据条目按偏移排序，Bank 条目复用 `BnkDocumentParser.ParseEmbedded` 嵌套 BNK 子树，
  Stream/External 条目复用 `RiffDocumentParser.ParseEmbedded` 嵌套 RIFF（WEM）子树；
  未覆盖区间显式 `<padding>`/`<unparsed data>`。
- `StreamIndexEntry` 与 `ExternalIndexEntry` 显示 `<Entry>` = 十进制条目 ID，供 WEM 重命名使用。
- 探测优先级 `955`：`AKPK` 头大小与表大小一致、版本 1 且可放入文件时 `Strong`，否则 `Weak`。
- 真实样本 439 个 PCK 全部识别为 `pck`，树校验零错误；共 184,559 个 Bank、41,487 个 Stream、
  287,713 个 External 条目；嵌套 BNK 保留 768 条 `TRUNCATED_PAYLOAD` 与 51 条
  `INVALID_SIGNATURE` 诊断，无错误诊断。

### 3. GIF（D-063）

- 新增顶层 `gif` parser：平铺块节点 `Header`、`LogicalScreenDescriptor`、`GlobalColorTable`/`LocalColorTable`、
  `ImageDescriptor`、`ImageData`、常见扩展与 `Trailer`；LZW 图像压缩数据不解码。
- 图像数据允许跨多个子块：整段最小码大小 + 所有子块 + 终止块合并为一个 `ImageData` 叶子，
  字段给出 `<SubBlockCount>` 与 `<CompressedDataLength>`。
- Graphic Control 扩展解析 packed/delay/透明色索引；Application 扩展解析 Identifier/Auth Code
  与 `NETSCAPE2.0` Loop Count；Comment Extension 合并子块并解码文本（`Comment` + `<TextByteLength>`，
  UTF-8→Windows-1252 预测，受 `MaxStringBytes` 限制）；Plain Text 给子块计数与数据长度。
- 截断子块、未知扩展/块、零填充与尾随数据均显式表示并报格式诊断。
- 探测优先级 `965`：完整 `GIF87a`/`GIF89a` 签名为 `Strong`，仅签名前缀为 `Weak`。

### 4. IVF 视频容器（D-064）

- 新增顶层 `ivf` parser：32 字节 `DKIF` 文件头（version/headerLength/codec/width/height/时间基/帧数/unused）
  + `Frame[n]`（12 字节 size/timestamp 头 + 压缩数据）；帧数据不解码；派生 `<FrameRate>`
  = timebaseDenominator / timebaseNumerator（最多 3 位小数）。
- `headerLength` > 32 的额外头字节显式 `<padding>`/`<unparsed data>`；截断头/帧、零填充、尾随数据
  显式节点并报格式诊断；`frameCount` 为 0/`0xFFFFFFFF` 占位时不报不一致。
- 探测优先级 `962`：`DKIF` + 版本 0 + `headerLength` ≥ 32 且不越界为 `Strong`，否则 `Weak`。
- 真实样本 376 个 IVF 全部识别为 `ivf`，树校验零错误；192,009 帧，均为 `VP90`/版本 0/32 字节头，0 诊断。

### 5. FMOD FSB5 SoundBank（D-065）

- 新增顶层 `fsb5` parser：版本 0/1 base header、变长 `SampleHeaders`（8 字节 mode + extra chunks）、
  可选 `NameTable` 与 `SampleData`；样本数据范围按 32 字节块偏移到下一个样本/数据区末尾，codec 数据不解码。
- 解析 extra chunk 类型 1 声道、2 采样率、3 loop、11 Vorbis（CRC32/seek table 大小）；派生
  `<SampleRate>`/`<Channels>`/`<DataOffset>`/`<SampleFrames>`/`<ExtraChunkCount>`；名称表与数据节点显式。
- 截断/越界/重复偏移/总大小不符/对齐填充/尾随字节显式表示并报格式诊断；探测优先级 `958`。
- 真实样本 12 个 FSB5 全部识别为 `fsb5`，树校验零错误；均为版本 1 / codec 15 Vorbis / 单样本，0 诊断。

### 6. Windows MiniDump（D-066）

- 新增顶层 `mdmp` parser：`MDMP` 头（版本/流数/目录 RVA/校验/时间戳/Flags）与流目录（每项
  `streamType`/`dataSize`/`rva`）；流数据按 RVA 排序，未覆盖区间显式 `<padding>`/`<unparsed data>`。
- 解析常见流：ThreadList/ModuleList/MemoryList/Memory64List/UnloadedModuleList/ThreadNames/
  MemoryInfoList/Exception/SystemInfo/MiscInfo/SystemMemoryInfo/ProcessVmCounters/CommentA/W；
  模块名、线程名、CSD 版本等按 MINIDUMP_STRING 解码；自定义流保持 `Unparsed`。
- 引用数据（内存范围、模块名/CV/杂项、线程上下文/栈、异常上下文、卸载模块名、线程名字符串等）
  建为根级命名数据节点；3 个样本解析后仅剩每文件 12 字节零对齐 padding。
- 探测优先级 `963`；真实样本 3 个 DMP 全部识别为 `mdmp`，树校验零错误、0 诊断。

### 7. Canon MOV 私有块（D-059）

- `udta` 下新增 `CNCV`（压缩版本串，字段 `CompressorVersion`）、`CNDM`（私有数据标记，
  字段 `Data` + `<PayloadLength>`）、`CNTH`（容器）与 `CNDA`。
- `CNDA` payload 为完整 JPEG 缩略图，复用 JPEG 文档解析器建立 marker 子树，APP1 Exif 复用
  `ExifParser`；`CNTH` 中 `CNDA` 后的零填充为 `<padding>`、其余无关数据为 `<unparsed data>`。
- 私有厂商标题保持 `(Canon)Name 'xxxx'` 风格：`(Canon)CompressorVersion 'CNCV'`、
  `(Canon)DataMarker 'CNDM'`、`(Canon)Thumbnail 'CNTH'`、`(Canon)ThumbnailImage 'CNDA'`。

### 8. JPEG 多流间无关字节（D-060）

- EOI 与下一流 SOI 之间允许夹带无关/填充字节：扫描“SOI + 完整已知 JPEG marker”确定新流起点，
  其间字节为根下显式 `<unparsed data>` 节点并报 `TRAILING_DATA` 警告；末流后仍为 `<trailing data>`。
- 真实样本目录 13 个 JPG 全部识别为 2 流 + 71–481 字节填充，树校验零错误；
  22 个 MOV 全部识别 `CNCV`/`CNDM`/`CNTH`，树校验零错误、0 诊断。

### 9. 文档压缩同步

- README、AGENTS 与 `docs/00`–`08` 同步到 v1.5.0；新增 D-061–D-066、BNK/PCK/GIF/IVF/FSB5/MDMP 格式笔记、
  覆盖矩阵、探测优先级与测试计数；删除过期测试徽章、重复历史与代码已体现的逐字段实现细节。

## 验证

- `dotnet build UniversalParser.sln`：0 warning / 0 error（`AnalysisLevel=latest-all`）。
- `dotnet test UniversalParser.sln`：**76 passed**（`chpl` 6 + JPEG 容器 13 + Canon 1 +
  Blu-ray 8 + BNK 8 + PCK 5 + GIF 5 + IVF 5 + FSB5 5 + MDMP 5 + 探测 15）。
- `dotnet format UniversalParser.sln --verify-no-changes`：通过。
- 真实样本：22 个 MOV + 13 个 JPG + 648 个 BNK + 439 个 PCK + 376 个 IVF + 12 个 FSB5 + 3 个 DMP 树校验零错误；GIF 以内存构造样本回归。

## GitHub 发布（2027-01-01）

- 源码提交 [`819add2`](https://github.com/capacitor1/UniversalParser/commit/819add2ab99bfb9c2cd9ab4e991bfd3f134f5866)
  已推送到 `main`；`v1.5.0` 标签（annotated）指向该提交。
- [UniversalParser v1.5.0 Release](https://github.com/capacitor1/UniversalParser/releases/tag/v1.5.0)
  已正式发布（非 draft、非 prerelease）。
- 两个附件重新下载核对，大小与 SHA-256 均与本地 `dist/` 一致：
  - `UniversalParser_1.5.0.exe`：1,961,631 bytes，
    SHA-256 `46A89DF38611EAED4ABE6F834F49BC0F3FCF138FEEC622B1DEA7155DA8807700`；
  - `universalparser.limits.example.json`：87 bytes，
    SHA-256 `4AFC50ED862B83F07EE387F249BBC00078984B246C597221A2D464FD8FAD8D61`。
