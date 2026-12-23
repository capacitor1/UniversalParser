# UniversalParser v1.2.1 发布记录

> 日期：2026-12-23 · 类型：正式发布（源码提交 + `v1.2.1` 标签 + GitHub Release）

## 产物

```text
dist/
├─ UniversalParser_1.2.1.exe             1,704,607 bytes
└─ universalparser.limits.example.json      87 bytes（maxDataLines = 100000）
```

- Windows x64、framework-dependent、单文件发布；目标机器需要 **.NET 10 Desktop Runtime (x64)**。
- 文件版本：`1.2.1.0`；产品版本：`1.2.1+52e718b91d1374de455990024faf306024da8f7a`。
- SHA-256（exe）：`C72E370213085AB64B83FEC5E7AAC2ABEB9A97BA461B677413A8E4B2C2ABE9DD`
- SHA-256（limits 示例）：`4AFC50ED862B83F07EE387F249BBC00078984B246C597221A2D464FD8FAD8D61`
- 启动验证通过：进程存活、主窗口标题为 `Universal Parser`（未截图）。
- 未做代码签名、压缩打包或安装器。

## 构建

```powershell
Remove-Item dist\* -Force
dotnet publish src/UniversalParser.App/UniversalParser.App.csproj `
  -c Release -r win-x64 -p:SelfContained=false `
  -p:PublishSingleFile=true `
  -p:DebugType=None -p:DebugSymbols=false -o dist
Remove-Item dist\*.xml -Force
Rename-Item dist\UniversalParser.exe UniversalParser_1.2.1.exe
Copy-Item universalparser.limits.example.json dist\
```

## 本版增量

### 1. ISOBMFF Nero 章节列表 `chpl`（D-054）

`chpl` 是 Nero 的章节扩展，位于 `moov/udta`，不属于 ISO/IEC 14496-12；
布局参照 FFmpeg `mov_read_chpl`、TagLib 与 mp4-core 的一致实现。

```text
version(1) flags(3) [reserved(4) if version >= 1] chapter_count(1)
repeat chapter_count times:
    start_time(8)      100 纳秒单位
    title_length(1)
    title(title_length) UTF-8
```

- 新增 `ChapterBoxes.Chpl`，并在 `IsoBmffBoxParsers` 与 `IsoBmffBoxCatalog` 注册 `chpl`；
  节点为叶子，标题 `ChapterList 'chpl'`。
- 原始字段：`version`、`flags`、`reserved`(仅 version 1)、`chapter_count`、
  `chapter[n].start_time`、`chapter[n].title_length`、`chapter[n].title`。
- 派生字段：`chapter[n].<start_time_seconds>`（`F3`，由 100 ns 换算）。
- `reserved` 只在 version 1 读取：version 0 的头部只有 5 字节，照“固定 9 字节头”实现会让
  真实文件全部错位。
- `chapter_count` 与 `title_length` 都是**1 字节**；按 32 位读会得到 `0xNN000000` 并走出 box 末尾。
- 标题无编码标识：严格 UTF-8 → Windows-1252 → hex 预测（`TextDecoding.DisplayPredicted`）。
- version > 1 布局未知：只报 `UNSUPPORTED_VERSION` 并跳过 payload，不猜测；
  标题越过 box 末尾由 `ReadBlock` 截断并报 `TRUNCATED_PAYLOAD`；尾部多余字节报 `SCHEMA_MISMATCH`。

真实样本验证：5,100,793,011 字节的 MP4（`moov/udta/chpl`，761 字节，26 章）。
树校验零错误、零诊断，26 个章节的起始时间与日文标题全部正确（含 `はじめから`、
`お稲荷様攻められ正常位＆座位` 这类长标题）；108 个字段，人工测试确认无误。

### 2. 测试集重置

按用户要求删除 `UniversalParser.Tests` 中全部旧测试（36 个文件：框架层、
PSD/PSB、Ogg、FLAC、GGUF、MP3、PE、CLIP、Markup、PNG 等），只保留本次任务相关回归：

- `Formats/ChplParserTests.cs`（6 项）：version 1 全字段、version 0 无 `reserved`、
  空章节列表、标题越界截断 + 诊断、未知 version 只报诊断、40 章验证 1 字节 `chapter_count`。
- 样本全部在内存构造（`ftyp` + `moov`/`udta`/`chpl`），不依赖 `fixtures/`。

## 验证

- `dotnet build UniversalParser.sln`：0 warning / 0 error（`latest-all`）
- `dotnet test UniversalParser.sln`：**6 passed**
- `dotnet format UniversalParser.sln --verify-no-changes`：通过

## 已知限制

- `chpl` 只解析章节起始时间与标题；章节结束时间由下一条起始时间给出，不额外合成。
- version > 1 的布局未知，只报诊断，不解析。
- 其余限制见 `docs/01-open-issues.md`。

## GitHub 发布（2026-12-23）

- 源码提交 [`52e718b`](https://github.com/capacitor1/UniversalParser/commit/52e718b)
  已推送到 `main`；`v1.2.1` 标签（annotated，`873a956`）指向该提交。
- [UniversalParser v1.2.1 Release](https://github.com/capacitor1/UniversalParser/releases/tag/v1.2.1)
  已正式发布（非 draft、非 prerelease），并确认为 latest。
- 两个附件重新下载后核对，大小与 SHA-256 均与本地 `dist/` 一致：
  - `UniversalParser_1.2.1.exe`：1,704,607 bytes，
    SHA-256 `C72E370213085AB64B83FEC5E7AAC2ABEB9A97BA461B677413A8E4B2C2ABE9DD`。
  - `universalparser.limits.example.json`：87 bytes，
    SHA-256 `4AFC50ED862B83F07EE387F249BBC00078984B246C597221A2D464FD8FAD8D61`。
- EXE 启动验证通过：进程存活、主窗口标题为 `Universal Parser`、文件版本 `1.2.1.0`；未截图。
- 发布前经人工测试确认：真实样本 26 章的起始时间与标题全部正确。

## 文档同步

- `02-product-decisions.md`：新增 D-054，补充 ISOBMFF `chpl` 规则。
- `01-open-issues.md`：新增 `chpl` 已知边界行；测试数改为 6。
- `08-format-notes.md`：记录 `chpl` 规范来源、布局与三个坑。
- `00-context-recovery.md`、`05-implementation-history.md`、`07-quality-checklist.md`、
  `README.md`、`AGENTS.md`：版本与测试数更新。
