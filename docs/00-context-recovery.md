# 00 — 上下文恢复摘要

> 上下文丢失后先读这一页；适用版本 2026-12-28（v1.4.0）。

---

## 1. 项目是什么

UniversalParser 是一个 Windows WinForms 工具：把容器/分块型文件按二进制结构切成树，展示结构树、
节点字段与当前节点 Hex，并可导出解析报告或原始范围。

支持的格式：

```text
ISOBMFF (mp4/mov/3gp/m4a/heic/avif)  RIFF (wav/avi/webp/ani/dls/wwise)  EBML (mkv/webm)
FLV  ASF  FBX (binary)  PNG/APNG  JPEG  MIDI  PSD/PSB  Ogg (Vorbis/Opus/Theora/Speex/FLAC)
FLAC  Blender .blend (uncompressed)  Protocol Buffers  Minecraft NBT (uncompressed)  MP3  CRI USM (Sofdec2)  GGUF  Raw
Blu-ray BDMV (MPLS playlist / CLPI clip information)
```

内嵌：EXIF、ID3v2、ICC、8BIM、JUMBF/C2PA（PNG `caBX`、JPEG `JP`）、MPF（CIPA DC-007）。

**产品边界：逐块原始解析；诊断只管格式本身，不检查语义内容或跨块关系（D-028）。**
不解码/校验/转封装实际 payload；只有小体量、简单压缩的元数据/文本可按 D-011 有界解码。
已知但按设计不解码的内容不写“未解码”Note，只用派生长度条目说明（D-045）。

---

## 2. 八条不可违背的决策

1. 导出不兼容旧版文本；报告用于故障分析。
2. padding 计入节点长度；未覆盖区间必须显式表示。
3. RawData 惰性读取；Hex 按范围读取。
4. 支持超大文件：64 位 offset/length，流式/分页。
5. 原始数据优先、官方命名优先；尖括号只用于派生值/关键 Note/错误。
6. 只做原始解析，不做播放器/查看器/payload 解码。
7. GUI 全英文；文件内容语言按原编码保留。
8. 读取内存限制：`ParseLimits` 是唯一默认来源，可用可执行文件旁的 JSON 覆盖；
   树深度/节点数/时长不设限（D-032）。报告无总字节预算，Hex 固定首尾 128 KiB（D-034）。

完整规则见 `02-product-decisions.md`，详细理由与验收记录在
`archive/02-product-decisions-full.md`。

---

## 3. 六个硬性不变量

```text
1. 所有读取都通过只读随机访问源，不共享可变 Position。
2. 子节点必须在父节点范围内；兄弟节点不重叠；未覆盖区间显式表示。
3. 解析失败返回部分结果 + 结构化诊断，不伪造 RawData。
4. 所有长度/偏移/行号使用 64 位，禁止无检查的 int 截断。
5. 解析不设深度/节点数/时间限制；字符串/Blob/表格/导出受内存上限保护；支持取消。
6. GUI 只消费结果与 source range，不持有 parser 的流。
```

---

## 4. 当前状态（v1.4.0）

- Phase 0–8 完成；2026-11-19 发布 v1.0.1；2026-12-21 完成 v1.1.0（PNG `caBX`/JUMBF 解析 +
  已知内容 Note 清理，D-044/D-045；MP3 D-046；CRI USM D-047；取消格式内软上限 D-048；
  GGUF D-049；PE/COFF D-050）。2026-12-21 完成 v1.2.0（CLIP D-051；关闭窗口 D-052；标记文本 D-053）。
  2026-12-23 完成 v1.2.1（ISOBMFF Nero `chpl` 章节列表，D-054）。
  2026-12-27 完成 v1.3.0（JPEG 多流容器、`JP`/`MPF` 分派、共享 JUMBF，D-055）。
  2026-12-29 完成 v1.4.0（Blu-ray `MPLS`/`CLPI` D-056；探测优先级重排 D-057；
  ID3 标签兜底 D-058）。
- 当前工作区发布物：`dist/UniversalParser_1.4.0.exe`（win-x64，单文件，framework-dependent）+
  `universalparser.limits.example.json`（无注释示例）。需要 .NET 10 Desktop Runtime (x64)。
  v1.3.0 源码提交与标签 `v1.3.0` 已推送；GitHub Release 已发布，
  两个附件大小与 SHA-256 均与本机 `dist/` 一致（记录见 `archive/release-1.3.0.md`）。
  v1.2.1 源码提交与标签 `v1.2.1` 已推送；GitHub Release 已发布，
  两个附件大小与 SHA-256 均与本机 `dist/` 一致（发布记录见 `archive/release-1.2.1.md`）。
- v1.2.0 源码提交 `8779241` 与标签 `v1.2.0` 已推送；
  [GitHub Release](https://github.com/capacitor1/UniversalParser/releases/tag/v1.2.0) 已发布并确认为 latest，
  两个附件大小与 SHA-256 均与本机 `dist/` 一致。
- v1.0.1 源码提交 `cce6ec8` 与标签 `v1.0.1` 已推送；
  [GitHub Release](https://github.com/capacitor1/UniversalParser/releases/tag/v1.0.1)
  附件与本地 `dist/` 哈希一致；[Issue #1](https://github.com/capacitor1/UniversalParser/issues/1) 已按确认范围关闭。
- v1.1.0 源码提交 `aaa84e9` 与标签 `v1.1.0` 已推送；
  [GitHub Release](https://github.com/capacitor1/UniversalParser/releases/tag/v1.1.0) 已发布并确认为 latest，
  两个附件大小与 SHA-256 均与本机 `dist/` 一致。
- `dotnet build` 0 warning / 0 error（`AnalysisLevel=latest-all`）；`dotnet test` **40 passed**；
  `dotnet format --verify-no-changes` 通过。
- 测试集在 v1.2.1 按用户要求清空重来；v1.3.0 保留 `chpl` 6 项与 JPEG 容器 11 项；v1.4.0 新增 Blu-ray 8 项（内存构造样本）与探测 15 项（`DetectionTests`）。
- 格式状态：除 PSD/PSB 为**不稳定**外，其余格式均为稳定原始解析。
- 已知限制与暂缓项见 `01-open-issues.md`；不再自动扩展范围。

---

## 5. 文档地图

| 顺序 | 文件 | 作用 |
|---:|---|---|
| 1 | `00-context-recovery.md` | 本页：快速恢复 |
| 2 | `01-open-issues.md` | 剩余限制、已接受风险、明确不做 |
| 3 | `02-product-decisions.md` | 决策登记表与当前生效规则（最高优先级） |
| 4 | `03-style-guide.md` | 字段、命名、显示、导出风格 |
| 5 | `04-architecture.md` | 分层、契约、硬性不变量 |
| 6 | `05-implementation-history.md` | 阶段历史、格式覆盖矩阵 |
| 7 | `07-quality-checklist.md` | 发布与验收检查表 |
| 8 | `08-format-notes.md` | 各格式规范来源、范围语义、已知坑 |
| — | `archive/` | 已完成决策全文、格式笔记全文、Phase 6 收尾记录、v1.0.0 / v1.0.1 / v1.1.0 / v1.2.0 / v1.2.1 / v1.3.0 / v1.4.0 记录 |

**冲突处理优先级：**

```text
用户最新明确指令
  > docs/02-product-decisions.md
  > docs/03-style-guide.md
  > docs/04-architecture.md
  > 现有实现
```

---

## 5. 阶段计划

```text
Phase 0~4  文档/决策、Core、RIFF、EBML/FLV/ASF/FBX、PNG/JPEG/ISOBMFF（已完成）
Phase 5    GUI 重写（已完成）
Phase 6    BUG 修复、性能优化、细节微调（已完成）
Phase 7    细节提升与文件支持性完善（已完成：D-034 ~ D-043）
Phase 8    文档收尾、归档与 v1.0.0 发布（已完成；旧代码不在本仓库）
v1.1.0     PNG caBX（D-044）、已知内容不写“未解码”Note（D-045）、MP3（D-046）、
           CRI USM（D-047）、取消格式内私有软上限（D-048）、GGUF（D-049）、
           PE/COFF（EXE/DLL，D-050）
v1.2.0     CLIP STUDIO PAINT（.clip）容器 + 内嵌 SQLite（D-051）
           HTML/XML/SVG 标记解析（D-053）
v1.2.1     ISOBMFF Nero 章节列表 `chpl`（D-054）
v1.3.0     JPEG 多流容器、`JP`/`MPF` APPn 分派、共享 JUMBF/CBOR（D-055）
v1.4.0     Blu-ray 播放列表 `MPLS` 与剪辑信息 `CLPI` 原始解析（D-056）
```

后续工作必须有明确任务；不因“版本发布”自动解禁 `01` 中的暂缓项。

---

## 7. 最近变更

| 日期 | 变更 |
|---|---|
| 2026-11-18 | Phase 8：文档压缩并建立 `docs/archive/`；无注释 limits 示例；v1.0.0 单文件（framework-dependent）发布到 `dist/` |
| 2026-11-19 | issue#1：统一文本显示/编码策略；共享编码、转义与有界读取；`FrozenDictionary`；Protobuf 派生预览；Windows 保留名；`latest-all` 与 `RollForward` |
| 2026-11-19 | v1.0.1 本地发布：`dist/UniversalParser_1.0.1.exe` + limits 示例；未做 git 提交 |
| 2026-11-19 | 手动审查后推送 `cce6ec8` 与 `v1.0.1`；GitHub Release 两个附件校验通过；Issue #1 正文保留、评论记录处理范围并关闭；EXE 无截图启动验证通过 |
| 2026-12-20 | v1.1.0：PNG `caBX` 解析为 JUMBF box 树 + CBOR 摘要（D-044）；移除已知内容的“未解码”Note，统一用派生长度条目表达（D-045）；新增 MP3 原始解析（ID3v2 + 逐帧头链 + ID3v1/APEv2 + Xing/Info/VBRI，D-046）；新增 CRI USM（Sofdec2）解析与 @UTF 表读取（D-047）；移除格式内私有软上限（D-048）；新增 GGUF 解析（D-049）；MaxDataLines 默认提升至 100,000 |
| 2026-12-21 | v1.1.0 定版：新增 PE/COFF（EXE/DLL）纯格式解析（D-050）——DOS 头/COFF/可选头/数据目录/节表/各节原始字节/`<overlay>`，`.rsrc` 独立容器显示资源目录，仅有 `MZ` 时只解析 DOS 头；7,280 个系统 PE 样本树校验零错误；219 passed；产物 1,609,375 bytes，SHA-256 `FC01905D…C9B5E77F` |
| 2026-12-21 | v1.2.0：新增 CLIP STUDIO PAINT（`.clip`）解析（D-051）与 HTML / XML / SVG 标记解析（D-053）——`CSFCHUNK` 容器、块容器瓦片结构、内嵌 SQLite 只读读取；标签即块、嵌套跟随标签、HTML void 与可省略结束标签、注释与 CDATA 独立节点、base64 只给长度。关闭主窗口直接终止进程（D-052）。8 个真实样本（最大 362 MB）树校验零错误；262 passed |
| 2026-12-21 | v1.2.0 发布：源码提交 `8779241` 与 `v1.2.0` 标签已推送；GitHub Release 两个附件重新下载核对，大小与 SHA-256 与本地 `dist/` 一致 |
| 2026-12-23 | v1.2.1：ISOBMFF 新增 Nero 章节列表 `chpl`（D-054）——version 0/1、1 字节 `chapter_count`、100 ns `start_time` + 1 字节 `title_length` + UTF-8 标题；真实样本（5.1 GB、26 章）字段与标题全部正确、零诊断；人工测试确认无误。按用户要求删除全部旧测试，只保留 `chpl` 回归（6 passed） |
| 2026-12-23 | v1.2.1 发布：源码提交 `52e718b` 与 `v1.2.1` 标签已推送；GitHub Release 两个附件重新下载核对，大小与 SHA-256 与本地 `dist/` 一致 |
| 2026-12-27 | v1.3.0：JPEG 新增多流容器（4 个首尾相连 JPEG 流 → `Image[n]`，单流保持扁平）、`JP`（JPEG XT `En`/`Z` + JUMBF，`Z == 1` 建 box 子树）与 `MPF`（CIPA DC-007 MP Index IFD + 16 字节 MP Entry）APPn 分派（D-055）；JUMBF/CBOR 解析移到 `Formats/Embedded`，PNG `caBX` 与 JPEG `JP` 共用。真实样本 `PXL_20261227_021736256.RAW-01.COVER.jpg`（1,842,862 字节、4 流、C2PA 清单 7 个描述框、MPF 2 图）72 节点零诊断；17 passed |
| 2026-12-27 | v1.3.0 发布：源码提交 `ec25203` 与 `v1.3.0` 标签已推送；GitHub Release 两个附件重新下载核对，大小与 SHA-256 与本地 `dist/` 一致（1,727,135 bytes，SHA-256 `461069A1…908A0E`） |
| 2026-12-28 | v1.4.0：新增 Blu-ray 播放列表 `MPLS` 与剪辑信息 `CLPI` 原始解析（D-056）——大端 header + section 表、PlayItem/SubPath 按自身长度前进、STN 表（8 流组 + u8 长度记录 + secondary 引用表）、PlayListMark/ClipMark（14 字节）、CPI EP map（coarse 8 字节 / fine 4 字节）。真实样本 4 个（`00000.mpls` 926 B、`00010.mpls` 21,128 B、`00000.clpi` 1,280 B、`00001.clpi` 34,736 B）树校验零错误、0 节点错误 |
| 2026-12-29 | 探测与标签：优先级改为判据强度分层 + 10 点刻度（Asf 1000 → Protobuf 490），签名类先探测，`ProbeOrder` 构造时算一次（D-057）；ISOBMFF 起始 box 集合扩到 12 个（补 `mfra`/`meta`/`mdat`/`sidx`/`ssix`/`prft`/`emsg`/`mvex`）；MP3 探测要求 3 个版本/层/采样率一致的帧头，合法 `ID3v2` 无帧链时以 `Weak` 只解析标签（D-058）；报告 Summary 增加探测置信度/优先级/证据。40 passed |
| 2026-12-29 | v1.4.0 发布：源码提交 + `v1.4.0` 标签已推送；GitHub Release 两个附件重新下载核对，大小与 SHA-256 与本地 `dist/` 一致（记录见 `archive/release-1.4.0.md`） |

