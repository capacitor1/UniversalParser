# UniversalParser v1.4.0 发布记录

> 日期：2026-12-29 · 类型：正式发布（源码提交 + `v1.4.0` 标签 + GitHub Release）

## 产物

```text
dist/
├── UniversalParser_1.4.0.exe              1,786,015 bytes
└── universalparser.limits.example.json           87 bytes（maxDataLines = 100000）
```

- Windows x64，framework-dependent 单文件，需要 **.NET 10 Desktop Runtime (x64)**。
- 文件版本：`1.4.0.0`。
- SHA-256（exe）：`07551108C20275A398BDEFCAC6184CE09577BDD1E0EE663C995A34E65279ED32`
- SHA-256（limits 示例）：`4AFC50ED862B83F07EE387F249BBC00078984B246C597221A2D464FD8FAD8D61`
- 启动验证通过：进程入口、窗口标题 `Universal Parser`、文件版本 `1.4.0.0`、无截图。
- 未做代码签名、未打包安装器。

## 构建命令

```powershell
Remove-Item dist\* -Force
dotnet publish src/UniversalParser.App/UniversalParser.App.csproj `
  -c Release -r win-x64 -p:SelfContained=false `
  -p:PublishSingleFile=true `
  -p:DebugType=None -p:DebugSymbols=false -o dist
Remove-Item dist\*.xml -Force
Rename-Item dist/UniversalParser.exe UniversalParser_1.4.0.exe
Copy-Item universalparser.limits.example.json dist/
```

## 本次改动

### 1. Blu-ray 播放列表 `MPLS`（parser `mpls`）

- 8 字节 `type_indicator`（`MPLS` + 4 位十进制版本）；header 为
  `PlayList_start`/`PlayListMark_start`/`ExtensionData_start` 三个 u32 偏移 + 20 字节 reserved，
  首个 section 固定从偏移 40 开始。
- `AppInfoPlayList`：u32 长度、reserved、`playback_type`、`playback_count`、8 字节 UO mask、
  播放控制 flags（`random_access_flag`/`audio_mix_flag`/`lossless_bypass_flag`/
  `mvc_base_view_r_flag`/`sdr_conversion_notification_flag`）。
- `PlayList`：`PlayListHeader`（reserved + 两个 u16）+ 每个 PlayItem 以 **u16 长度** 前缀 +
  每个 SubPath 以 **u32 长度** 前缀；section 间的对齐字节以 `<padding>` 表示。
- PlayItem：`Clip_Information_file_name`、`Clip_codec_identifier`、
  `is_multi_angle`/`connection_condition`、`ref_to_STC_id`、`IN_time`/`OUT_time`（45 kHz，
  附 `<IN_time_seconds>`/`<OUT_time_seconds>` 派生值）、UO mask、`still_mode`/`still_time`、
  可选多角度块。
- STN 表：8 个流组，每组按 u8 长度记录 PID 记录与编码/语言记录，secondary audio/video 用
  引用表（含 1 字节对齐）。
- `PlayListMark`：u32 长度 + u16 数量 + 每项 14 字节（mark type、PlayItem 引用、45 kHz 时间戳、
  `entry_ES_PID`、duration）。
- `ExtensionData` 保持 `Unparsed`。

### 2. Blu-ray 剪辑信息 `CLPI`（parser `clpi`）

- 8 字节 `type_indicator`（`HDMV` + 版本）；header 为 `SequenceInfo`/`ProgramInfo`/`CPI`/
  `ClipMark`/`ExtensionData` 五个 u32 偏移 + 12 字节 reserved；`ClipInfo` 从偏移 40 开始。
- `ClipInfo`：u32 长度、**2 字节** reserved、`clip_stream_type`、`application_type`、
  `is_ATC_delta`、`TS_recording_rate`、`number_of_source_packets`、128 字节 reserved、
  `TS_type_info`；ATC delta 可选条目只按项目解析。
- `SequenceInfo`：ATC 序列（`SPN_ATC_start`）与 STC 序列（`offset_STC_id`、`PCR_PID`、
  `SPN_STC_start`、presentation start/end 及派生秒数）。
- `ProgramInfo`：每个 program 的 `program_map_PID`、流条目（PID、编码类型/格式/语言固定长度、
  12 字节 ISRC）。
- `CPI`：`CPI_type` + EP map；EP map 偏移以 **`CPI_type` 之后** 为基准；coarse 条目 8 字节
  （18 位 fine 索引 + 14 位 PTS + 32 位 SPN），fine 条目 4 字节（角度/切换位 + 3 位 end offset
  + 11 位 PTS + 17 位 SPN）。
- `ClipMark`：数量为 0 表示空表，否则按 `number_of_marks` 读取。

### 3. 探测优先级重排（D-057）

- `ProbePriority` 改为“判据强度分层 + 10 点间隔”的刻度，不再往相邻数字插空：
  固定长签名 1000–990、复合签名/8 字节魔数 980–940、4 字节精确 magic 930–870、
  短签名 + 二次确认 860–830、容器结构行走 700–690、文本启发 600、无 magic 结构推断 500–490。
- 目的是让最容易判定、最不容易误判的探测先跑：命中 `Strong` 即返回，不再执行后续的复杂扫描，
  也降低“结构启发式抢走一个本来 `Strong` 的文件”的机会。`Strong` 仍优先于 `Weak`。
- `ParserRegistry.ProbeOrder` 在构造时算一次并公开，测试与文档顺序不会与运行顺序漂移。
- ISOBMFF 起始 box 集合扩到 12 个（补 `mfra`/`meta`/`mdat`/`sidx`/`ssix`/`prft`/`emsg`/`mvex`），
  `mdat`/`meta`/`sidx` 开头的合法文件也能识别；`free`/`skip`/`wide`/`pnot` 只用于跳过。
- MP3 探测要求连续 3 个帧头，且版本/层/采样率一致，避免其它码流的偶然 11 位 sync 被误判。
- 导出报告 Summary 增加 `Probe confidence`、`Probe priority`、`Probe evidence` 三项。

### 4. ID3 标签兜底（D-058）

- 结构合法的 `ID3v2` 即使后面没有音频帧，也由 `mp3` 解析器接管（`Weak`），标签内容照常可读。
- 树只有标签节点：纯 “ID3 dump” 是单个 `ID3v2`；有尾部 `ID3v1`/`APEv2` 时再加一个标签节点；
  标签后不可解释的区间用一个 `<trailing data>` 显式表示，根节点不隐藏任何字节。
- 签名本身非法的 `ID3`（版本 0/0xFF、非 synchsafe 长度）仍是 `NoMatch`，不抢任何格式。

## 验证

- `dotnet build UniversalParser.sln`：0 warning / 0 error（`AnalysisLevel=latest-all`）。
- `dotnet test UniversalParser.sln`：**40 passed**（`chpl` 6 + JPEG 容器 11 + Blu-ray 8 + 探测 15）。
- `dotnet format UniversalParser.sln --verify-no-changes`：通过。
- 真实样本 4 个（来源：蓝光目录树）：
  - `00000.mpls` 926 bytes：3 PlayItem、1 SubPath、13 项 mark，树校验零错误、0 节点错误。
  - `00010.mpls` 21,128 bytes：100 PlayItem、1 SubPath、1 项 mark。
  - `00000.clpi` 1,280 bytes：9 个 program、34 coarse + 122 fine EP 条目、无 ClipMark。
  - `00001.clpi` 34,736 bytes：1,640 coarse + 5,274 fine EP 条目。
- 人工核对：`IN_time=188955000`（4199.000 s）、`TS_recording_rate=6000000`、
  `number_of_source_packets=2222176`、EP coarse PTS 720 / SPN 4 与原始字节一致。
- 探测回归覆盖：探测顺序单调递减、ISOBMFF `mdat`/`meta`/`sidx` 起始、MP3 帧链一致性、
  ID3 dump 单节点、标签后未知数据的 `<trailing data>` 与节点排序、非法 ID3 落 Raw。
- 误判抽查：30 个随机二进制文件全部落 `Raw`；FLAC 帧数据（去掉 `fLaC` 头）不再被认成 MP3。

## 已知边界

- 不解析 `ExtensionData`；3D / PiP metadata / SS 独立数据不展开。
- 不校验 MPLS 与 CLPI 的引用关系，不检查 `IN_time`/`OUT_time` 是否落在 STC 窗口内
  （D-028）。
- ATC delta 的条目只按项目读取，字段语义未展开。
- JPEG XT 的 packet 不跨 APPn segment 拼接；MP Attribute IFD 只标注类型。

## 文档同步

- `02-product-decisions.md`：新增 D-057（探测优先级刻度）、D-058（ID3 标签兜底）与生效规则。
- `01-open-issues.md`：格式边界补充 Blu-ray 与 ID3 兜底；测试基线更新为 40。
- `08-format-notes.md`：新增 Blu-ray `MPLS`/`CLPI` 规范来源与已知坑；补充 ISOBMFF 起始 box
  集合、Protobuf/NBT/MP3 的探测判据。
- `04-architecture.md`：`§4` 重写为判定流程 + 优先级刻度表 + 各格式判据要点。
- `03-style-guide.md`：报告 Summary 增加探测三项。
- `00-context-recovery.md`、`05-implementation-history.md`、`07-quality-checklist.md`、
  `README.md`、`AGENTS.md`：版本、测试数与状态更新。

## GitHub 发布（2026-12-29）

- 源码提交 [`b0607bc`](https://github.com/capacitor1/UniversalParser/commit/b0607bc)
  已推送到 `main`；`v1.4.0` 标签（annotated）指向该提交。
- [UniversalParser v1.4.0 Release](https://github.com/capacitor1/UniversalParser/releases/tag/v1.4.0)
  已正式发布（非 draft、非 prerelease）。
- 两个附件重新下载核对，大小与 SHA-256 均与本地 `dist/` 一致：
  - `UniversalParser_1.4.0.exe`：1,786,015 bytes，
    SHA-256 `07551108C20275A398BDEFCAC6184CE09577BDD1E0EE663C995A34E65279ED32`；
  - `universalparser.limits.example.json`：87 bytes，
    SHA-256 `4AFC50ED862B83F07EE387F249BBC00078984B246C597221A2D464FD8FAD8D61`。
