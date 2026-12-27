# UniversalParser v1.3.0 发布记录

> 日期：2026-12-27 · 类型：正式发布（源码提交 + `v1.3.0` 标签 + GitHub Release）

## 产物

```text
dist/
├─ UniversalParser_1.3.0.exe              1,727,135 bytes
└─ universalparser.limits.example.json           87 bytes（maxDataLines = 100000）
```

- Windows x64，framework-dependent 单文件；运行需要 **.NET 10 Desktop Runtime (x64)**。
- 文件版本：`1.3.0.0`；产品版本：`1.3.0+ec252031ba00c6d7fc670941bf393b2f8f75bf1c`。
- SHA-256（exe）：`461069A1838E8D0DC14CB4D1FC9F9A69C0C549B730358F6B4ED6794BB4908A0E`
- SHA-256（limits 示例）：`4AFC50ED862B83F07EE387F249BBC00078984B246C597221A2D464FD8FAD8D61`（与本机示例同一文件）
- 启动验证通过：进程存活、主窗口标题为 `Universal Parser`、文件版本 `1.3.0.0`；未截图。
- 未做代码签名、未打包、未做安装器。

## 发布命令

```powershell
Remove-Item dist\* -Force
dotnet publish src/UniversalParser.App/UniversalParser.App.csproj `
  -c Release -r win-x64 -p:SelfContained=false `
  -p:PublishSingleFile=true `
  -p:DebugType=None -p:DebugSymbols=false -o dist
Remove-Item dist\*.xml -Force
Rename-Item dist\UniversalParser.exe UniversalParser_1.3.0.exe
Copy-Item universalparser.limits.example.json dist\
```

## 本次改动（D-055）

### 1. 多 JPEG 流容器

Pixel 10 Pro XL 的 `PXL_20261227_021736256.RAW-01.COVER.jpg` 由 **4 个完整 JPEG 流**首尾相连
组成（MPF individual image list），旧版把第 2–4 个流整体当成 `<trailing data>`。

- 文档解析在 EOI 之后继续探测：只有 `FF` fill + `D8`（SOI）才切出下一个流，否则剩余字节仍是
  `<trailing data>` + `TRAILING_DATA`。
- 多流时根下为 `Image[n]` `Container`（范围 `[SOI, EOI]`），每个流保留自己的 marker/SCAN；
  `jpeg-root:grouped` 提供 `<ImageCount>`、`<MarkerCount>`。
- 单流文件保持原扁平 marker 列表与 `jpeg-root`，不改变既有报告。

真实样本结果：4 个流，节点数 72，`Image[0]` 14 markers/1 scan/1,726,448 bytes，
`Image[1]` 9/1、`Image[2]` 12/1、`Image[3]` 12/1；树校验零错误、全部节点解析零错误。

### 2. APPn `JP`（JPEG XT packet / JUMBF）

- 按 Identifier 分派（不按 APP 序号）：`JP` 出现在样本的 APP11。
- 追加 framing 校验：`JP` + `En`(u16) + `Z`(u32) 之后必须能读出合法 `jumb` box 头，否则不认领，
  避免任意以两个字母 `JP` 开头的私有数据被误判成 JPEG XT。
- `Z == 1` 的包把本包内 JUMBF box 建成子节点；`Z > 1` 的续包保持 `Leaf`，只解析 framing，
  片段记为 `<UnparsedLength>`。跨 marker segment **不拼接**。
- 真实样本：`Z = 1`、`En = 1`、`LBox = 5250`、`jumb` 超盒，7 个 `jumd` 描述框，CBOR 摘要完整
  输出（含 `c2pa` 清单、claim、claim signature 与断言）。

### 3. APPn `MPF`（CIPA DC-007）

- 解析 `MPF\0` 后的 4 字节 `MP Endian`（`II*\0`/`MM\0*`）、首个 IFD 偏移与 MP Index IFD。
- 原始字段：`MPFVersion`、`NumberOfImages`、`MPEntry`（字节数 + 图像数）、每个
  `MPEntry[n].Individual Image Attribute/Size/Data Offset/Dependent Image 1/2 Entry Number`。
- 派生：`<MPEntry[n].AbsoluteImageOffset>`（相对 MP Endian 的绝对偏移）。
- MP Attribute IFD（Next IFD）只标注、不解释；不在 APP2 段外跟随图像偏移。
- 真实样本：2 张图，`MPFVersion = 0100`；第一张 `Baseline MP Primary Image`（offset 0，
  1,720,583 bytes），第二张 offset 1,634,803 → 绝对 1,726,448（正是 `Image[1]` 的 SOI）。

### 4. 共享 JUMBF/CBOR

`JumbfParser`、`JumbfFormatting`、`CborSummary` 移到 `Formats/Embedded/`；PNG `caBX` 与 JPEG `JP`
共用同一实现，`PngJumbf`/`PngCbor` 与 `PngFormatting` 中重复的 UUID/toggle/控制字节格式化代码
被删除。PNG 字段与诊断行为不变。

## 验证

- `dotnet build UniversalParser.sln`：0 warning / 0 error（`AnalysisLevel=latest-all`）。
- `dotnet test UniversalParser.sln`：**17 passed**（`chpl` 6 + JPEG 容器 11）。
- `dotnet format UniversalParser.sln --verify-no-changes`：通过。
- 真实样本：树校验 0 错误，72 个节点全部可解析、0 个节点错误、0 条 Warning/Error。
- exe 启动验证：进程存活、窗口标题 `Universal Parser`、文件版本 `1.3.0.0`。

## 已知边界

- JPEG XT 多 packet 不跨段拼接（APPn segment 就是块，解析不越界）；续包只给 framing 与片段长度。
- MP Attribute IFD（per-image 几何：panorama/多视角夹角等）不解释。
- JPEG 多流容器只按 `SOI` 切分，不根据 MPF 索引去“验证”流数量或边界（D-028）。

## 文档同步

- `02-product-decisions.md`：新增 D-055 与 JPEG/MPF/JUMBF 规则。
- `01-open-issues.md`：JPEG 保留边界补充 MP Attribute IFD 与多 packet 不拼接；测试数改为 17。
- `08-format-notes.md`：记录多流容器、`JP`、`MPF` 的规范来源、布局与已知坑。
- `04-architecture.md`：共享 JUMBF/CBOR 工具位置改为 `Formats/Embedded`。
- `00-context-recovery.md`、`05-implementation-history.md`、`07-quality-checklist.md`、
  `README.md`、`AGENTS.md`：版本与测试数更新。

## GitHub 发布（2026-12-27）

- 源码提交 [`ec25203`](https://github.com/capacitor1/UniversalParser/commit/ec252031ba00c6d7fc670941bf393b2f8f75bf1c)
  已推送到 `main`；`v1.3.0` 标签（annotated）指向该提交。
- [UniversalParser v1.3.0 Release](https://github.com/capacitor1/UniversalParser/releases/tag/v1.3.0)
  已正式发布（非 draft、非 prerelease），并确认为 latest。
- 两个附件重新下载后核对，大小与 SHA-256 均与本地 `dist/` 一致：
  - `UniversalParser_1.3.0.exe`：1,727,135 bytes，
    SHA-256 `461069A1838E8D0DC14CB4D1FC9F9A69C0C549B730358F6B4ED6794BB4908A0E`。
  - `universalparser.limits.example.json`：87 bytes，
    SHA-256 `4AFC50ED862B83F07EE387F249BBC00078984B246C597221A2D464FD8FAD8D61`。
- EXE 启动验证通过：进程存活、主窗口标题为 `Universal Parser`、文件版本 `1.3.0.0`；未截图。
