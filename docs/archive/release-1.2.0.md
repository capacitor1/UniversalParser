# UniversalParser v1.2.0 发布记录

> 日期：2026-12-21 · 类型：正式发布（源码提交 + `v1.2.0` 标签 + GitHub Release）

## 产物

```text
dist/
├─ UniversalParser_1.2.0.exe             1,703,071 bytes
└─ universalparser.limits.example.json    87 bytes（maxDataLines = 100000）
```

- Windows x64、framework-dependent、单文件发布；目标机器需要 **.NET 10 Desktop Runtime (x64)**。
- 文件版本：`1.2.0.0`；产品版本：`1.2.0+a3e7543d551adebcbd9d63bc639ae4073e04a196`。
- SHA-256（exe）：`D3A8FC56CC70375B29892A53D42523D125902E428A5CB48CB33A530895277C75`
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
Rename-Item dist\UniversalParser.exe UniversalParser_1.2.0.exe
Copy-Item universalparser.limits.example.json dist\
```

## 本版增量

### 1. CLIP STUDIO PAINT（.clip）解析（D-051）

CELSYS 未公开该格式，结构来自独立读取器的公开研究与对真实文件的实测。

- 新增 parser `clip`，根节点 `CLIP STUDIO PAINT (CLIP)`，探测优先级 168。
- 树为 `FileHeader` → `HeaderChunk` → 每个 `CHNKExta` → `SqliteChunk` → `FooterChunk`；
  根头含 24 字节长度、`FileSize` 与 `FirstChunkOffset`。
- `CHNKExta` 的块容器成为 `BlockData` 容器：`Tile[n]` 平铺，末尾 `BlockStatus` 与
  `BlockCheckSum`；只读标签、块序号、12 字节瓦片属性（通道数/宽/高）、有无数据与压缩长度，
  zlib 流从不展开。
- `CHNKSQLi` 直接读页 B-tree：页大小、schema 版本、表/索引/触发器数量、表清单与根页、
  `Layer`/`LayerThumbnail` 行数、`Canvas` 与 `Project` 的关键列。
- 表列名从 `CREATE TABLE` 文本解析，按列名取值——样本中 `Canvas` 有 36/46/66 列、`Layer` 有
  66/68/87 列，顺序会变。
- 载荷按前缀分类：块容器、LE 长度 + zlib、BE 长度 + zlib、RIFF/WAVE、ID3/MPEG 音频、
  `CLIP_STUDIO_3D_DATA2`；只读前缀，不扫描内部。
- 明确不做：瓦片像素解码、矢量/文本/3D/时间轴对象体解析、`ParamScheme` 语义、
  Adler-32 校验、SQLite `integrity_check`、任何写回。

### 2. 关闭主窗口直接终止进程（D-052）

- `OnFormClosing` 取消全部任务、释放 session 后以 `Environment.Exit(0)` 结束进程，不再走控件
  逐个销毁。
- `TreeView` 节点数可达数十万，逐节点销毁在窗口仍在屏时进行，会被系统判为无响应；改为直接
  退出后关闭耗时与节点数无关。
- 退出码 0、无未处理异常，与正常关闭对外表现一致；关闭前无任何需要持久化的状态。

### 3. HTML / XML / SVG 标记解析（D-053）

- 新增 parser `markup`，根节点 `document`；节点名就是标签名，自定义元素与命名空间前缀无需登记。
- 每个标签是一块，嵌套跟随标签结构；子元素之间的空隙由 `<text>` 合成节点显式覆盖，
  元素后的对齐空白并入元素本身。
- 字段：`name`、每个属性一项（保留是否带引号）、`<AttributeCount>`、`<ContentLength>`；
  叶子元素另有 `<TextLength>` 与 `content`；注释与 CDATA 是独立节点。
- 方言按扩展名与首个标签判定：HTML 应用 void 元素与可省略结束标签，`script`/`style`/
  `textarea`/`title` 内容按原文吞到自身结束标签；XML 与 SVG 严格要求配对。
- 容错：结束标签缺失、属性未加引号、引号缺失、游离结束标签、正文夹杂二进制，都只报诊断并继续。
- 编码按 BOM → XML 声明 / `<meta charset>` / `http-equiv` → UTF-8 的顺序判定；`gbk`/`big5`/
  `shift_jis`/`euc-jp` 等 legacy 代码页可读，根节点 `<Encoding>` 显示判定来源。
- base64 正文与超长属性值只按 `ParseLimits` 显示前缀。
- 明确不做：实体展开、CSS/JS 解析、DOM 规范化、编码探测。

## 验证

- `dotnet build UniversalParser.sln`：0 warning / 0 error（`latest-all`）
- `dotnet test UniversalParser.sln`：**262 passed**（`ClipParserTests` 13 项、`MarkupParserTests` 20 项）
- `dotnet format UniversalParser.sln --verify-no-changes`：通过
- 真实样本 3 个（151–176 MB）：
  - `gura.clip` 151,133,472 bytes：496 个 external chunk、23,125 个瓦片；画布 1869×2634
    @350 dpi，262 层，17 表。
  - `115b.clip` 159,491,051 bytes：710 个 external chunk、45,445 个瓦片；画布 3700×2300
    @350 dpi，375 层，20 表。
  - `2026-04-30 April Rewards! 15_tokoyamiTowa.clip` 176,292,326 bytes：171 个 external
    chunk、15,334 个瓦片，另有 2 个 LE 长度 zip 块与 1 个 3D 场景块；画布 3035×4299
    @300 dpi，94 层，31 表。
  - 三份均为 `Strong` 匹配、树校验零错误、零诊断，建树 450–1364 ms。
- 关闭验证：无文件与已加载大文件两种状态均为 11–17 ms，退出码 `0x00000000`。
- 标记样本 5 个（1.2 MB–362 MB）：全部 `Strong` 匹配、树校验零错误；
  - `messages3.html` 1,290,365 bytes：39,674 节点，深度 16，193 ms
  - `credits.html` 1,284,126 bytes：2,261 节点，深度 16，9 ms
  - VRChat 论坛页 1,208,515 bytes：3,530 节点，深度 23，41 ms
  - `OpenTK.Graphics.xml` 33,549,279 bytes：497,087 节点，深度 6，2.9 s
  - 弹幕 XML 362,691,893 bytes：101,595 节点，深度 14，1.6 s

## 已知限制

- 瓦片像素不解压，只给压缩长度、通道数与 `通道数 × 宽 × 高` 的派生未压缩长度。
- 矢量、文本、3D、时间轴对象体与 `ParamScheme`/`ElemScheme` 语义不解析。
- 内嵌 SQLite 只读；溢出页不拼接（本地前缀照常显示并标记），不做 `integrity_check`。
- 标记解析不做实体展开、CSS/JS 解析、DOM 规范化与编码探测；base64 正文只给长度。
- 仅 3 个 `.clip` 样本；其他 CSP 版本的新 chunk tag 与新列保持 `Unparsed`。
- 其余限制见 `docs/01-open-issues.md`。

## GitHub 发布（2026-12-21）

- 源码提交 [`8779241`](https://github.com/capacitor1/UniversalParser/commit/8779241)
  已推送到 `main`；`v1.2.0` 标签（annotated）指向该提交。
- [UniversalParser v1.2.0 Release](https://github.com/capacitor1/UniversalParser/releases/tag/v1.2.0)
  已正式发布（非 draft、非 prerelease），并确认为 latest。
- 两个附件重新下载后核对，大小与 SHA-256 均与本地 `dist/` 一致：
  - `UniversalParser_1.2.0.exe`：1,703,071 bytes，
    SHA-256 `D3A8FC56CC70375B29892A53D42523D125902E428A5CB48CB33A530895277C75`。
  - `universalparser.limits.example.json`：87 bytes，
    SHA-256 `4AFC50ED862B83F07EE387F249BBC00078984B246C597221A2D464FD8FAD8D61`。
- EXE 启动验证通过：进程存活、主窗口标题为 `Universal Parser`、文件版本 `1.2.0.0`；未截图。
