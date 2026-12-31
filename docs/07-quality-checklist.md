# 07 — 质量检查与发布清单

> 适用于 v1.5.0。限制见 `01-open-issues.md`，格式细节见 `08-format-notes.md`，
> 覆盖矩阵见 `05-implementation-history.md`。

## 1. 发布前验收

- [x] `dotnet build UniversalParser.sln`：0 warning / 0 error（`AnalysisLevel=latest-all`）。
- [x] `dotnet test UniversalParser.sln`：**76 passed**（`chpl` 6 + JPEG 容器 13 + Canon 1 +
      Blu-ray 8 + BNK 8 + PCK 5 + GIF 5 + IVF 5 + FSB5 5 + MDMP 5 + 探测 15）。
- [x] `dotnet format UniversalParser.sln --verify-no-changes` 通过。
- [x] 真实样本（至少本任务样本目录）树校验零错误，关键字段人工核对：
      - MOV：`CNCV` 版本串、`CNDM` 数据、`CNTH` → `CNDA` JPEG marker 树与 Exif、尾部显式节点；
      - JPG：多流 `Image[n]` + 流间 `<unparsed data>`，无遗漏/重叠，末流后 trailing 正确；
      - BNK：648 个样本树校验零错误；14,268 个媒体条目与 45,747 个 HIRC 对象；8 个预取截断媒体
        产生 16 条 `TRUNCATED_PAYLOAD`（RIFF/data 各一条），无错误诊断；
      - PCK：439 个样本树校验零错误；Bank/Stream/External 条目嵌套 BNK/RIFF 解析；
        嵌套 BNK 诊断保留（768 条 `TRUNCATED_PAYLOAD`、51 条 `INVALID_SIGNATURE`），无错误诊断；
      - GIF：内存构造样本覆盖 GIF87a/GIF89a、色表、多子块图像数据、扩展、截断与未知/尾随范围；
      - IVF：376 个样本树校验零错误；192,009 帧，均为 VP90/版本 0/32 字节头，0 诊断；
      - FSB5：12 个样本树校验零错误；均为版本 1 / codec 15 Vorbis / 单样本，0 诊断；
      - MiniDump：3 个 DMP 树校验零错误、0 诊断；解析流目录、线程/模块/内存/异常/系统/杂项/线程名/注释；
        引用数据建根级命名节点，仅剩每文件 12 字节对齐 padding，自定义流显式 `Unparsed`。
- [x] 文档与代码一致：版本号 1.5.0、测试数、支持矩阵、决策索引、格式笔记。
- [x] `dist/UniversalParser_1.5.0.exe` 单文件 framework-dependent（win-x64），
      与 `universalparser.limits.example.json` 同目录；启动验证通过（进程/窗口标题/文件版本）。
- [x] 发布目录不含 PDB/XML 文档等额外文件。
- [x] `docs/archive/release-1.5.0.md` 记录发布信息；`00` 状态与最近变更已更新。

## 2. 核心契约检查

- [x] 只读随机访问 source；无共享可变 `Position`；64 位 `SourceRange` + `checked` 溢出检查。
- [x] 不可变 `FormatNode`；子节点在父范围内；兄弟不重叠；未覆盖区间显式节点。
- [x] 解析失败返回部分结果 + 诊断，不伪造 RawData；异常文本不进入 RawData。
- [x] 所有 parser 只读 `ParseContext.Limits`；无格式私有软上限；
      无深度/子节点数/总节点数/解析时长限制。
- [x] 探测与长时间读取使用固定 512 KiB 阈值；取消贯穿探测/解析/节点解析/导出。
- [x] `NodeTreeValidator` 校验范围、排序、重叠、payload 覆盖。

## 3. 显示与 GUI 检查

- [x] 原始字段名保持官方写法；原始值优先；尖括号只用于派生值/关键 Note/错误。
- [x] 私有厂商 box 标题为 `(Vendor)Name 'xxxx'`（如 `(Canon)Thumbnail 'CNTH'`）。
- [x] 已知内容按设计不解码时不写“未解码”Note，改用派生长度条目（D-045）。
- [x] 报告无总预算；Fields/Structure 完整；Hex 首尾各 128 KiB；Raw 导出完整流式。
- [x] GUI 树懒加载、字段虚拟列表、Hex 只渲染可见行；无 `Application.DoEvents()`；
      关闭窗口取消任务、释放 source/结果/缓存并以退出码 0 退出。
- [x] 菜单快捷键与树图标符合 D-027；Statistics/Settings 行为符合 D-024/D-026。

## 4. 发布命令

```powershell
dotnet publish src/UniversalParser.App/UniversalParser.App.csproj `
  -c Release -r win-x64 -p:SelfContained=false `
  -p:PublishSingleFile=true `
  -p:DebugType=None -p:DebugSymbols=false -o dist
Remove-Item dist/*.xml -Force
Rename-Item dist/UniversalParser.exe UniversalParser_1.5.0.exe
Copy-Item universalparser.limits.example.json dist/
```

`dist/` 只保留 `UniversalParser_1.5.0.exe` 与 `universalparser.limits.example.json`。
v1.5.0 已正式发布（源码提交、`v1.5.0` 标签与 GitHub Release）；发布记录写 `docs/archive/release-1.5.0.md`。
