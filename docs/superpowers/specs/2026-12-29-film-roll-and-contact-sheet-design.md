# Photo Desk 胶片卷编组、批量写入与整卷全览图导出方案

- **日期**：2026-12-29
- **适用范围**：共享前端（`design/`、`app/ui/`）、离线原型（`design/desk.js`）、macOS（`mac/Sources/`）、Windows（`app/`）、Android（`android/`）

## 1. 目标与核心场景

胶片扫描回图后，用户通常将一整卷（12–36 张）照片导入图库。本方案补齐从「归卷 → 批量补齐胶片/机身/镜头并写盘 → 整卷筛选编排 → 导出带胶片边框全览图（Contact Sheet）」的完整闭环：

1. **胶片卷归组（Film Roll）**：把一组照片标记为同一卷胶片，在侧栏形成独立的「胶片卷」分组，直观查看每卷使用的胶片盒图标、张数与器材摘要。
2. **批量写入胶片与器材**：归卷或编辑整卷时，可一次性批量设置或修改卷名、胶片型号、拍摄机身、镜头型号，支持无损写入 JPEG EXIF/XMP 与 RAW `.xmp` 伴随文件，并支持 `⌘Z` / `Ctrl+Z` 整批撤销。
3. **跨设备与 Lightroom 互通**：卷名同步写入 `photodesk:Roll` 与标准 XMP 关键词 `dc:subject` 中的 `Roll:<卷名>`，同时自动与普通用户标签隔离（不污染用户标签列表、编辑普通标签不误删 `Roll:` 与 `Film:`）。
4. **整卷胶片全览图（Contact Sheet）**：按真实暗房印样排版连续水平胶片条（135 连续齿孔/边码/DX 码/递增帧号，120 连续中画幅边码与可选哈苏 A12 双 V 缺口），支持：
   - 竖图自动沿胶片条逆时针旋转 90° 对齐（120 6×6 方画幅不旋转）
   - 暗房黑底 / 灯箱白底一键切换
   - 导出前手动拖拽或按钮微调顺序、勾选剔除废片、一键「仅已评分 / 全选 / 重置顺序」并实时重排帧号
   - 浏览器实时 `<canvas>` 预览 + 三端原生按需降采样高分辨率合成导出（支持 2400 / 3840 / 5400 px 宽度，JPEG / PNG）

## 2. 数据模型与 XMP 规范

### 2.1 图库字段（三端一致）

与既有 `film` / `filmOverride` 保持完全对称：

- `Details.roll: String?`（扫描时从 JPEG 内嵌 XMP 或 RAW 伴随 `.xmp` 读取）
- `Photo.rollOverride: String?`（`nil` 继承文件 XMP，`""` 显式移出胶片卷，非空字符串为卷名覆盖）
- 前端 `show(photo)` 返回：
  - `info.roll`（生效后的卷名，空值规范为 `null`）
  - `exifRoll`（文件原始卷名）
  - `rollOverride`（图库覆盖值）
- 规范化规则：复用 `GearRules` / `PhotoGearText` / `Library.cleanGearValue`（去除控制字符、折叠连续空白、去首尾空白、最大长度 80 字符）。

### 2.2 XMP 双写与防污染规则

沿用既有命名空间 `xmlns:photodesk="https://photodesk.app/ns/1.0/"`：

- 写入：
  - `photodesk:Roll="<卷名>"`
  - `<dc:subject><rdf:Bag><rdf:li>Roll:<卷名></rdf:li></rdf:Bag></dc:subject>`
- 读取回退：
  - 优先读取 `photodesk:Roll`；若缺失（如经 Lightroom 导出后自定义命名空间被精简），回退解析 `dc:subject` 中 `Roll:` 前缀项（大小写不敏感）。
- 标签隔离：
  - `normalizeXmpTags` 同时过滤 `Film:` 与 `Roll:` 前缀项，不混入普通 `tags`。
  - `setSubjectTags` 仅替换非 `Film:` / 非 `Roll:` 的普通关键词，保留已有的 `Film:` 与 `Roll:`。
  - `setFilmKeyword` 仅更新 `Film:` 项；`setRollKeyword` 仅更新 `Roll:` 项。
- 单张相框导出（`injectFrameExif`）与「从同名原片同步」（`PhotoGear.buildSyncDiff`）同步纳入 `roll` 字段。

### 2.3 编辑协议扩展

现有 `edit` 消息（单张与 `items` 批量）增加可选字段 `roll: string | null`：
- 归卷弹窗可一次提交 `{ id, version, roll, film?, camera?, lens? }` 与 `writeFile: true/false`。
- 整批操作原子入历史栈，支持一次 `⌘Z` / `Ctrl+Z` 完整回滚（含磁盘 EXIF/XMP 恢复）。

## 3. 界面与交互设计

### 3.1 侧栏「胶片卷」分组

- 在 `#collection` 与 `#folders` 之间新增可折叠 `<details id="rolls" open>`。
- 当图库中没有任何胶片卷时自动隐藏，不影响纯数码用户界面。
- 每卷条目显示：胶片盒微缩图标（取卷内最常见胶片型号，未记录则显示统一灰银胶片盒）+ 卷名 + 照片数量；按卷内最新拍摄时间倒序排列。

### 3.2 入口与顶栏

- **工具栏按钮 `#rollCurrent`**：主界面 `.viewTools` 新增「胶片卷」图标按钮（桌面快捷键 `R`，并在 `design/settings.js` 快捷键表同步登记），触屏端（Android）置入底栏 `.action` 便于多选后一键归卷。
- **照片信息栏 `#infoPanel`**：新增「所属胶片卷」卡片；已归卷时点击跳转该卷视图，未归卷时点击打开归卷弹窗。
- **卷视图上下文栏 `#rollBar`**：进入某卷时显示于页头下方，展示胶片盒图标、卷名、器材/日期/张数摘要，以及「编辑此卷」与主按钮「导出全览图」。

### 3.3 归卷 / 编辑卷弹窗（`#rollDialog`）

- 卷名输入框 `#rollNameInput`，下方列出已有胶片卷快捷芯片（点击直接加入已有卷并预填该卷常用胶片/机身/镜头），以及空输入时的智能命名建议（如 `2026.10 · Portra 400`）。
- 三个并列元信息选择控件（胶片型号、拍摄机身、镜头型号），默认「保持原样」（不误覆盖已有值），选择机身若为固定镜头机型且镜头仍为保持原样/为空时自动联动配套镜头。
- 「同步写入文件」复选框（与 `PhotoGear.readSyncPref()` 共享偏好，默认开启）。
- 若所选照片已在胶片卷中，底部提供次要按钮「移出胶片卷」。

## 4. 整卷胶片全览图（Contact Sheet）设计与渲染协议

### 4.1 工作区布局（`#sheetPage`）

参照 `#framePage` 保持一致的浅色黑白灰双栏结构（宽屏左右分栏、窄屏/触屏上下布局）：

- **顶部栏**：返回按钮（`Esc` 返回选片）、标题「胶片全览图」、卷内计数提示。
- **左/上主舞台**：
  - 实时 `<canvas>` 全览图预览（自适应缩放展示整张印样，暗房黑底 / 灯箱白底即时切换）。
  - 下方 **片格编排条（`#sheetTray`）**：
    - 顶部快捷操作：已选张数统计、`全选`、`仅已评分`、`重置顺序`。
    - 可点击勾选/取消剔除废片的编号片格列表，实时重排帧号 `1..N`；支持桌面端拖拽换序以及桌面/触屏通用「左移 / 右移」按钮微调顺序。
- **右/下参数面板**：
  - 全览图标题（默认卷名，可临时编辑）与副标题预览。
  - 底纸样式切换：**暗房黑底**（`black`）/ **灯箱白底**（`white`），持久化到 `localStorage`。
  - 胶片边框样式：默认「自动匹配本卷胶片」，可手动切换任意 135 / 120 / 极简暗房样式。
  - 每条张数：135 支持 `4 / 5 / 6` 张（默认 `6`），120 支持 `3 / 4` 张（默认 `3`），暗房支持 `4 / 5 / 6` 张（默认 `5`）。
  - 起始帧号（默认 `1`）、显示边码帧号开关、显示顶部标题信息开关、120 模式下的哈苏 A12 双 V 缺口开关。
  - 输出宽度：`2400 px`（分享）/ `3840 px`（4K 默认）/ `5400 px`（印刷），导出格式 `JPEG`（质量 60–100，默认 95）/ `PNG`。
  - 复用 `#frameFolderDialog` 导出位置记忆与 `#frameStatus` 导出进度/结果弹窗。

### 4.2 精确几何算法（四端严格一致）

1. **单位换算**：
   - `outerPadX = round(canvasW * 0.044)`，`contentW = canvasW - 2 * outerPadX`。
   - **135 连续胶片条**：单格片门 `36 × 24`（单位 mm），格间距 `2.0`，两端留边 `2.0`，单格步进 `38.0 = 8 × 4.75`（每格精确 8 个 KS-1870 齿孔），上下片边 `5.50`（条高 `35.0`）。满条单位宽 `cols * 38.0 + 2.0`，`unit = contentW / (cols * 38.0 + 2.0)`。
   - **120 连续胶片条**：片门高 `56.0`，宽依卷内照片中位长宽比自适应（`< 1.12` 取 `56.0` 即 6×6，`< 1.42` 取 `70.0` 即 6×7/645，否则 `84.0` 即 6×9）；格间距 `4.0`，两端留边 `4.0`，上下片边 `3.50`（条高 `63.0`）。
   - **暗房极简条**：片门 `36 × 24`，格间距 `2.4`，两端留边 `2.4`，上下片边 `3.0`（条高 `30.0`）。
   - 末尾不足 `cols` 张的胶片条按实际张数 `k` 截断并左对齐，还原真实暗房剪条印样效果。
2. **竖图自动旋转**：
   - 当片门宽高比 `> 1.08`（所有 135/暗房，以及非 6×6 的 120）且照片 `height > width * 1.08` 时，照片逆时针旋转 90°（`-90°`）平铺入横置片门，以居中 `cover` 裁切填满片门。
   - 120 6×6 方片门内照片保持正向不旋转。
3. **头部与底部排版**：
   - `showHeader` 开启时，在顶部留白中绘制左对齐主标题（卷名）、右对齐格式张数（如 `36 EXP · 135`），第二行绘制副标题（胶片 · 机身 · 镜头 · 日期范围）及 1px 细分割线。
   - 底部绘制低调的 `PHOTO DESK CONTACT SHEET` 与日期/胶片底标。
4. **内存与上限保护**：
   - 画布最大像素上限 `150_000_000`，最大高度 `16000 px`；若超大卷（如 100+ 张）超出上限，自动按比例下调 `canvasW` 以保证稳定导出不 OOM。
   - 原生端逐格按目标片门最大边长按需解码并立即释放单张位图，避免同时将几十张 50MP 原图载入内存。

### 4.3 原生导出桥接协议

- **前端 → 原生**：`action: "exportContactSheet"`
  ```json
  {
    "action": "exportContactSheet",
    "items": [{ "id": "...", "version": "..." }],
    "chooseFolder": false,
    "options": {
      "title": "2026-10 京都 Portra 400",
      "subtitle": "Kodak Portra 400 · Konica Hexar AF · 2026.10.12 – 10.16",
      "filmStock": "auto",
      "filmFallback": "kodak-portra-400",
      "paper": "black",
      "columns": 6,
      "width": 3840,
      "showHeader": true,
      "showNumbers": true,
      "startNumber": 1,
      "notch": false,
      "format": "jpg",
      "quality": 95,
      "camera": "Konica Hexar AF",
      "lens": "Konica 35mm F2",
      "film": "Kodak Portra 400",
      "roll": "2026-10 京都 Portra 400"
    }
  }
  ```
- **原生 → 前端**：复用现有 `frameProgress`（逐张解码渲染进度）、`frameFolders`、`frameResult`（导出单个全览图路径、目录、跳过项或错误）与 `stopFrames` 取消机制。
- **离线原型（`design/desk.js`）**：支持在浏览器内直接将实时高清 `<canvas>` 导出下载（或模拟导出反馈），不访问本地文件系统。

## 5. 验证计划

1. **前端与规则校验**：`node --check` 校验所有 JS；编写 Node 单元测试覆盖卷归组、顺序编排、排除重排与全览图几何计算。
2. **macOS 原生验证**：在 `mac/Sources/SelfTest.swift` 新增 `photodesk:Roll` / `Roll:` 往返测试（含与 `Film:` 和普通标签共存）以及 135/120 全览图导出、竖图旋转与尺寸自检；本机执行 `./mac/build.sh`、`--self-test`、`--smoke-test`，并生成真实 135 黑底/白底与 120 全览图目视检查。
3. **Windows 原生验证**：在 `tests/Desktop/MetadataWriteTests.cs` 新增 `Roll` XMP 往返与全览图导出单测，同步更新 `DesktopSmoke.cs` 快捷键计数（15 → 16）；通过 GitHub Actions `ci.yml` 在 `windows-latest` 运行全量单测、WebView2 烟测与安装包测试。
4. **Android 原生验证**：校验 `PhotoMetadata.java`、`ContactSheet.java`、`Library.java`、`MainActivity.java` 与 `build.sh` 资源打包，通过 GitHub Actions `ci.yml` 在 `ubuntu-latest` 验证 APK 与测试 APK 编译。
