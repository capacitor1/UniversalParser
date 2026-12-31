# 00 — 上下文恢复摘要

> 适用版本 2026-12-31（v1.5.0，本地）。

## 1. 项目是什么

UniversalParser 是 Windows WinForms 工具：把容器/分块型文件按二进制结构切成树，展示结构树、
节点字段与当前节点 Hex，并可导出解析报告或原始范围。

支持格式：ISOBMFF（mp4/mov/3gp/m4a/heic/avif，含 Canon `CNCV`/`CNDM`/`CNTH`）、
RIFF（wav/avi/webp/ani/dls/wwise）、BNK（Wwise SoundBank，内嵌 RIFF/WEM）、
PCK（Wwise File Package，嵌套 BNK 与 RIFF/WEM）、IVF（VP8/VP9/AV1 视频容器）、FSB5（FMOD SoundBank）、Windows MiniDump（MDMP）、EBML（mkv/webm）、FLV、ASF、FBX（二进制）、
PNG/APNG、JPEG（多流/MPF/JPEG XT）、GIF、MIDI、PSD/PSB、Ogg、FLAC、Blender（无压缩）、
Protocol Buffers、NBT（无压缩）、MP3、CRI USM、GGUF、PE/COFF、CLIP、HTML/XML/SVG、
Blu-ray `MPLS`/`CLPI`、Raw。

内嵌：EXIF、ID3v2、ICC、8BIM、JUMBF/C2PA、MPF。

**产品边界：逐块原始解析；诊断只管格式本身，不检查语义内容或跨块关系（D-028）。**
不解码/校验/转封装 payload；仅 D-011 允许 PNG 元数据文本有界解压。
已知但不解码的内容不写“未解码”Note，只用派生长度条目（D-045）。

## 2. 核心规则

1. 导出不兼容旧版文本；报告用于故障分析。
2. padding 计入节点长度；未覆盖区间显式表示。
3. RawData 惰性读取；Hex 按范围读取。
4. 64 位 offset/length；流式/分页支持超大文件。
5. 原始值优先、官方命名优先；私有厂商 box 标题用 `(Vendor)Name 'xxxx'`；
   尖括号只用于派生值/关键 Note/错误。
6. 只做原始解析，不做播放器/查看器/payload 解码。
7. GUI 全英文；文件内容语言按原编码保留。
8. `ParseLimits` 是唯一读取内存限制来源，可 JSON 局部覆盖；树深度/节点数/时长不设限。
   报告无总预算，Hex 固定首尾 128 KiB。

## 3. 硬性不变量

```text
1. 所有读取都通过只读随机访问源，不共享可变 Position。
2. 子节点必须在父节点范围内；兄弟节点不重叠；未覆盖区间显式表示。
3. 解析失败返回部分结果 + 结构化诊断，不伪造 RawData。
4. 所有长度/偏移/行号使用 64 位，禁止无检查的 int 截断。
5. 解析不设深度/节点数/时间限制；字符串/Blob/表格受内存上限保护；支持取消。
6. GUI 只消费结果与 source range，不持有 parser 的流。
```

## 4. 当前状态（v1.5.0）

- v1.5.0 新增 Wwise SoundBank（BNK）解析（D-061）、Wwise File Package（PCK）解析
  （D-062）、GIF 解析（D-063）、IVF 视频容器解析（D-064）与 FMOD FSB5 SoundBank 解析
  （D-065：头/sample header/extra chunks/名称表/数据范围）与 Windows MiniDump 解析
  （D-066：MDMP 头、流目录、线程/模块/内存/异常/系统信息等常见流）；同时包含 Canon MOV `CNCV`/`CNDM`/`CNTH`
  （`CNDA` 内嵌 JPEG/EXIF 缩略图，D-059）与 JPEG 多流间无关字节识别（D-060）；
  已于 2026-12-31 正式发布（源码提交、`v1.5.0` 标签与 GitHub Release）。
- 发布物：`dist/UniversalParser_1.5.0.exe`（win-x64 单文件 framework-dependent）+
  `universalparser.limits.example.json`；需要 .NET 10 Desktop Runtime (x64)。
- `dotnet build` 0 warning / 0 error（`AnalysisLevel=latest-all`）；
  `dotnet test` **76 passed**（`chpl` 6 + JPEG 容器 13 + Canon 1 + Blu-ray 8 + BNK 8 + PCK 5 + GIF 5 + IVF 5 + FSB5 5 + MDMP 5 + 探测 15）；
  `dotnet format --verify-no-changes` 通过。
- 格式状态：除 PSD/PSB 为**不稳定**外，其余格式均为稳定原始解析。
- 已知限制与暂缓项见 `01-open-issues.md`；不自动扩展范围。

## 5. 文档地图

| 顺序 | 文件 | 作用 |
|---:|---|---|
| 1 | `00-context-recovery.md` | 本页：快速恢复 |
| 2 | `01-open-issues.md` | 剩余限制、已接受风险、明确不做 |
| 3 | `02-product-decisions.md` | 当前生效规则（最高优先级） |
| 4 | `03-style-guide.md` | 字段、命名、显示、导出风格 |
| 5 | `04-architecture.md` | 分层、契约、不变量、探测 |
| 6 | `05-implementation-history.md` | 阶段历史、格式覆盖矩阵 |
| 7 | `07-quality-checklist.md` | 发布与验收检查表 |
| 8 | `08-format-notes.md` | 格式来源、范围语义、已知坑 |
| — | `archive/` | 完整历史决策、格式笔记全文、各版本发布记录 |

冲突优先级：用户最新明确指令 > `02` > `03` > `04` > 现有实现。

## 6. 最近变更

| 日期 | 变更 |
|---|---|
| 2026-12-29 | v1.4.0 发布：Blu-ray `MPLS`/`CLPI`、探测重排、ID3 标签兜底；记录见 `archive/release-1.4.0.md` |
| 2026-12-31 | v1.5.0 发布：ISOBMFF 新增 Canon `CNCV`/`CNDM`/`CNTH`（`CNDA` 复用 JPEG/EXIF 解析，CNTH 尾部 padding/未知区显式节点）；JPEG 多流支持 EOI 与下一 SOI 之间夹带无关数据（显式 `<unparsed data>` + `TRAILING_DATA` 警告）；新增 Wwise SoundBank（BNK）解析（D-061：BKHD/DIDX/DATA/HIRC、DATA 媒体按 DIDX 范围复用 RIFF 解析、间隙显式节点、HIRC 对象头）；真实样本 648 个 BNK、439 个 PCK、376 个 IVF、12 个 FSB5 与 3 个 DMP 树校验零错误；GIF 内存构造回归；文档同步；76 passed |

更早历史见 `05-implementation-history.md` 与 `archive/`。
