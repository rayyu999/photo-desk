# Photo Desk 胶片型号记录与胶片边框导出设计

**日期：** 2026-12-28

## 1. 目标与范围

在现有「机身/镜头记录与同步写入」和「相框导出」基础上，新增两项联动能力：
1. **照片记录胶片型号**：支持给单张或多选照片记录胶片型号（内置 30 款常见 135 / 120 胶卷 + 自定义输入），支持按胶片筛选，并沿用「同步写入文件」开关将胶片型号持久化至文件 XMP（JPEG 内嵌 XMP APP1，RAW/非 JPEG 同目录 `.xmp`），实现跨设备自动识别。
2. **胶片边框导出与自动匹配**：在「相框导出」中新增「胶片边框」模式，按真实物理毫米比例绘制 135（ISO 1007 / KS-1870）齿孔片边、120（ISO 732）中画幅片边与极简暗房黑边；默认开启「自动匹配照片胶片」，单张与批量导出自动按每张照片记录的胶片型号（及机身画幅）套用对应边框。

## 2. 胶片型号数据模型与元数据读写

- **前端/原生模型**：
  - `Details.film`（来自文件元数据）与 `Photo.filmOverride`（仅本机覆盖，未同步写盘时生效）。
  - `edit` 协议新增可选字段 `film`（`null` 恢复文件原始值，`""` 清空，非空字符串归一化后写入，上限 80 字，禁止控制字符）。
  - `Show(photo)` 返回 `info.film`（有效值）、`exifFilm`（文件值）与 `filmOverride`（本机覆盖值）。
- **文件元数据（无损）**：
  - 使用自定义 XMP 命名空间 `xmlns:photodesk="https://photodesk.app/ns/1.0/"` 与属性 `photodesk:Film`。
  - **JPEG**：无损更新已有 XMP APP1（`http://ns.adobe.com/xap/1.0/\0`）；若原 JPEG 无 XMP APP1 且设置了胶片，则在 EXIF APP1 后插入紧凑 XMP APP1，绝不重编码像素、不破坏 EXIF/MakerNote。
  - **RAW / 非 JPEG**：无损合并写入同目录 `<stem>.xmp` 伴随文件，保留 Lightroom / Capture One 原有节点。
  - **读取**：三端扫描 JPEG 时从头部 XMP APP1 快速读取 `photodesk:Film`，扫描非 JPEG 时从 `.xmp` 伴随文件读取。
  - **相框导出**：导出 JPEG 时将有效 `camera`、`lens`、`film`、`date`、`location` 一并写入导出文件。

## 3. 胶片边框视觉与几何规范

### 3.1 135（35mm — ISO 1007 / KS-1870）
- 基准单位：`unit = shortSide / 24.0`（1 mm 对应像素）。
- 横构图（`W >= H`）：
  - 上下片边各 `5.50 * unit`，左右帧间黑边 `1.00 * unit`；`stripW = W + 2 * sideBorder`，`stripH = H + 2 * rebate`。
  - 齿孔尺寸：`holeW = 1.98 * unit`，`holeH = 2.79 * unit`，圆角 `0.51 * unit`，孔距 `pitch = 4.75 * unit`（3:2 画幅每排 8 孔，其他画幅按 `round(stripW / pitch)` 自适应居中）。
  - 齿孔位置：距外边缘 `2.01 * unit`（内侧距画面约 `0.70 * unit`）。
  - 印字排版：
    - 帧号按 4 孔跨距（`19.0 * unit`）对称分布于画幅 1/4 与 3/4 处（如 `14` 与 `14A`），品牌主标居中。
    - 底边左侧品牌副标 + 真实双行 DX 时钟/数据条码 + 右侧乳剂编码；电影卷（CineStill / Vision3）采用真实 Keykode 样式（英尺+帧号与单行电影码）。
- 竖构图（`H > W`）：将整个片基坐标系顺时针旋转 90°，齿孔与片边印字自动落在左右两侧，照片保持正向绘制。

### 3.2 120（中画幅 — ISO 732）
- 基准单位：`unit = min(W, H) / 56.0`。
- 无齿孔；上下走片边各 `3.50 * unit`，左右帧间黑边 `2.60 * unit`。
- 厂商差异：
  - Kodak 120：窄体光学字 + 暖金黄潜影微光 + 三角/圆点指示 + 左下帧号 + 右下厂标。
  - Fujifilm 120：方正工业黑体 + 翠绿/银白字 + 箭头与双位帧号。
  - Ilford 120：饱满粗黑体，忠实还原真实底片片边无大号帧号，仅重复厂标与圆点。
- 可选「哈苏 A12 双 V 缺口」片门特征。

### 3.3 厂商字体映射
- **Kodak / CineStill**：macOS `DIN Condensed` / Windows `Bahnschrift SemiCondensed`（回退 `Arial Narrow`）/ Android `sans-serif-condensed`；彩负叠加轻微暖色光学微光。
- **Fujifilm**：macOS `DIN Alternate` / Windows `Bahnschrift` / Android `sans-serif-medium`。
- **Ilford**：macOS `Helvetica Neue Bold` / Windows `Arial Bold` / Android `sans-serif` Bold。

### 3.4 两种输出排布与自动匹配
- **排布方式**：
  - `mounted`（默认，方形相纸装裱）：将胶片整段居中装裱进现有白/黑底正方形画布，复用 `画布尺寸`、`边距`、`画布底色`。
  - `raw`（纯胶片原比例）：直接按胶片实际长宽比输出（1080/2048/4096 控制长边，原图画质保留照片 1:1 像素并外扩片边）。
- **自动匹配优先级**：
  1. 照片记录的胶片型号精确/模糊匹配内置 30 款胶卷；
  2. 若名称未注明 135/120，结合机身（Rolleiflex / Hasselblad / Pentax 67 / Mamiya 7 等中画幅机或 1:1 画幅）自动选用 120 版，否则选用 135 版；
  3. 若照片记录了自定义胶卷名，则用该自定义名称动态印制对应画幅的真实胶片片边；
  4. 未记录胶片时回退至用户选择的默认胶片样式（默认 `Kodak Portra 400`）。
- **导出命名**：胶片边框导出文件名后缀使用 `-胶片`（不覆盖原图，重名自动编号）。
