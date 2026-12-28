# Photo Desk 机身/镜头元数据写入文件设计（EXIF & XMP）

**日期：** 2026-12-27

## 1. 背景与目标

v0.15.0 实现了三端和演示原型的机身/镜头点选修改，但改动仅保存在当前设备的 Photo Desk 图库覆盖字段中，不会写入磁盘照片，导致将照片导出或同步到其他设备/软件后无法感知机身与镜头变动。

本设计在保护用户原图的前提下，提供**默认开启、可随时取消**的「同步写入文件」能力：
- **JPEG（`.jpg` / `.jpeg`）**：无损原地改写 EXIF APP1（绝不重编码图像像素，保留 MakerNote、ICC、GPS、方向、缩略图等全部原有信息）；若 JPEG 已内嵌 XMP APP1，同步更新对应字段以保证 Lightroom / Capture One 一致。
- **RAW 与非 JPEG（`.raf` / `.arw` / `.nef` / `.nrw` / `.cr2` / `.cr3` / `.dng` / `.orf` / `.rw2` / `.pef` / `.png` / `.heic` / `.heif` / `.webp`）**：绝不修改原始文件，在同目录生成或无损合并标准 Adobe `.xmp` 伴随文件（`<stem>.xmp`），保留原有 Lightroom / Capture One 调色等全部节点。
- **跨设备读取**：三端扫描非 JPEG 文件时自动识别同目录 `<stem>.xmp`（并兼容 `<filename>.xmp`），通过目录枚举顺带比对 `.xmp` 大小与修改时间（`xmpStamp`），不影响现有冷热启动性能。
- **相框导出同步**：三端相框导出 JPEG 时，将照片当前的有效机身、镜头（含拍摄日期与 GPS）注入导出文件 EXIF，确保导出的相框成片在其他设备上同样可识别器材信息。

## 2. 交互与状态语义

### 2.1 弹窗开关
- `#gearDialog` 底部操作区上方新增复选框「同步写入文件」（`#gearSyncFile`）：
  - 默认勾选（`true`），通过 `localStorage['photoDesk.gearSyncFile']` 记住上次选择。
  - 根据当前选中照片类型动态显示说明：
    - 全为 JPEG：`将无损写入原图 EXIF（不重编码像素）`
    - 全为 RAW/非 JPEG：`将在同目录生成或更新 .xmp 伴随文件（不改动原图）`
    - 混合格式：`JPEG 无损写入 EXIF，RAW 生成 .xmp 伴随文件`
    - 仅 Android 系统相册（`mediaOnly`）：`系统相册照片受安卓权限限制，仅保存到 Photo Desk 图库`
    - 取消勾选：`仅保存在当前设备的 Photo Desk 图库中，不修改磁盘文件`
    - 离线演示原型：`演示模式仅模拟写入效果，桌面版与安卓版将写入真实文件`

### 2.2 覆盖字段与已写入状态
- 勾选「同步写入文件」并写入成功后：
  - 文件（JPEG EXIF 或 `.xmp`）已包含最新机身/镜头；
  - 图库内该照片的 `stamp`（JPEG）或 `info.xmpStamp`（非 JPEG）立即同步刷新，避免后续操作误报「照片已修改」；
  - `info.camera` / `info.lens` 更新为写入值，对应字段的本地 `cameraOverride` / `lensOverride` 清除为 `null`（不再标记为仅本机手动覆盖）；
  - 保留照片 `version` 不变，避免缩略图缓存失效、历史撤销记录失效或排队编辑冲突；
  - 若照片此前已有 v0.15.0 遗留的本地覆盖（`cameraOverride != null` / `lensOverride != null`），勾选「同步写入文件」后再次点击同一型号也会触发写入文件。
- 取消勾选「同步写入文件」时，保持 v0.15.0 原有纯图库覆盖语义不变。
- Android 系统相册（`mediaOnly`）受 Scoped Storage 权限限制不可静默覆写原图或创建 `.xmp`，勾选时仍保存图库覆盖并在提示中明确告知跳过了原图写入，不报错阻断。

### 2.3 撤销（Ctrl+Z / ⌘+Z）
- 前端历史记录在提交 `writeFile: true` 的器材修改时，保存修改前文件自身的 `exifCamera` / `exifLens` 以及本地覆盖状态。
- 撤销时若原操作写入了文件，则同样以 `writeFile: true` 将文件恢复到修改前的器材值；若 RAW 原本无 `.xmp` 且该 `.xmp` 由 Photo Desk 创建、移除字段后已无其他元数据节点，则自动清理该空 `.xmp` 文件。

## 3. 二进制与 XML 格式规范

### 3.1 无损 JPEG EXIF 补丁（Append-Safe TIFF Patcher）
1. 校验 JPEG 以 `FF D8` 开头，仅解析到 `SOS`（`FF DA`）前的段；`SOS` 起至文件尾全部字节原样拷贝，零重编码。
2. 保留所有非目标段（`APP0` JFIF、`APP2` ICC、`APP13` IPTC、`APP14`、`DQT`、`DHT`、`SOF`、`COM` 等）。
3. 针对 EXIF `APP1`（前缀 `Exif\0\0`）：
   - 保持原有字节序（`II` 小端 / `MM` 大端），保留原始 TIFF 字节 `[0 .. L)` 原位不动，从而确保 **MakerNote（`0x927C`）内部绝对偏移、IFD1 缩略图、GPS IFD 与全部原有标签 100% 不偏移、不损坏**。
   - 仅修改目标字段：
     - 机身非空：写入 IFD0 `Model`（`0x0110`，NUL 结尾 UTF-8），根据机身品牌推断写入 `Make`（`0x010F`）；无法识别品牌时移除旧 `Make` 防止厂商错配。机身清空：移除 `Model` 与 `Make`。
     - 镜头非空：写入 ExifIFD `LensModel`（`0xA434`，NUL 结尾 UTF-8），并移除 `LensMake`（`0xA433`）防止旧厂商前缀污染。镜头清空：移除 `LensModel` 与 `LensMake`。
   - 新字符串值（> 4 字节）按偶数边界追加至 TIFF 尾部；若更新后的 IFD 条目数不大于旧 IFD，原地覆写旧 IFD 表项，否则追加至尾部并更新指针，始终按 16 位无符号 Tag ID 升序排列。
   - 若原 JPEG 不含 EXIF `APP1`，新建最小小端 TIFF EXIF 并插入至 `SOI`（或 `APP0`）之后。
   - 写入前校验新 EXIF `APP1` 总长 `<= 65535` 字节，并回读验证写入结果与预期完全一致。
4. 若 JPEG 同时存在内嵌 XMP `APP1`（前缀 `http://ns.adobe.com/xap/1.0/\0`），复用同一 XMP 更新逻辑同步更新其中的机身/镜头属性（不超出 65535 字节限制）。

### 3.2 标准 XMP 伴随文件
- 路径：`<dir>/<stem>.xmp`（读取时先匹配同目录大小写无关的 `<stem>.xmp`，再兼容 `<filename>.xmp`）。
- 命名空间与属性（与 Lightroom / Capture One / ExifTool 一致）：
  - `tiff:Model` / `tiff:Make`（`http://ns.adobe.com/tiff/1.0/`）
  - `exifEX:LensModel` / `exifEX:LensMake`（`http://cipa.jp/exif/1.0/`）
  - `aux:Lens`（`http://ns.adobe.com/exif/1.0/aux/`）
- 读取时同时兼容属性写法（`aux:Lens="..."`）和子元素写法（`<aux:Lens>...</aux:Lens>`）；严格禁用 DTD/XXE，限制单文件上限 2 MiB。
- 更新已有 `.xmp` 时保留全部其他节点与属性；仅增删改上述器材字段。

### 3.3 原图安全写入与回滚
- 写入前先逐张核验文件身份与版本（`Stamp`）及写权限，核验失败不改动任何文件。
- **Windows**：同目录写入 `.photodesk-meta-<uuid>.tmp` 并刷盘，通过 `File.Replace` 配合同目录临时备份原子替换，成功后删除备份，失败自动回滚。
- **macOS**：同目录写入临时文件、继承原文件 POSIX 权限并 `fsync`，通过备份 + 原子 `rename` 替换，失败恢复原文件。
- **Android**：
  - SAF 授权目录：校验可写标记后保留原字节内存副本，写出失败时尝试回写原字节；`.xmp` 通过 `DocumentsContract` 同目录创建或更新。
  - SMB / WebDAV：先上传临时文件并核对大小，再通过临时备份 + 服务端移动替换，失败自动回滚并清理临时文件。
- 批量写入中途若发生 I/O 异常，已成功写盘的照片立即持久化最新 `Stamp`/`Info` 至图库（保证图库与磁盘不漂移），未完成项保持原状并向前端返回错误与最新快照。

## 4. 前后端通信协议扩展

- 请求（`action: "edit"`）：
  - 顶层可选增加 `writeFile: true`。
- 响应（`type: "editResult"`）：
  - 成功时若涉及文件写入，携带更新后的 `photo` 或 `photos` 及汇总对象 `fileWrite: { exif, xmp, skipped, skippedReason? }`。
  - 失败时保持返回 `error` 及最新 `photo` / `photos`（并可含 `partial: true`）。
