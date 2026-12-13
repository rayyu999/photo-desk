# RAW 原片选片实施计划

**目标**　支持富士 RAF 和常见相机 RAW 原片从目录导入到预览、评分与回收的完整流程。

**架构**　受限的容器读取器在已核验的流上定位内嵌 JPEG，WPF 读取元数据并按目标边长解码。无合适内嵌图时尝试系统 RAW 解码器。沿用 .NET 10、WPF、WebView2、SQLite。

**设计**　[RAW 原片选片](../specs/2026-12-13-raw-preview-design.md)

## 全局约束与复核重点

使用一次性目录和样片。禁止接触用户照片、凭据或真实图库。保持原有文件句柄、版本检查、回收范围与缓存上限。检查损坏或伪装文件、偏移越界及循环、竖拍方向、同名文件独立操作和离线重开。

## 任务一　富士与只读视图

- [ ] 用项目 JPEG 构造带偏移、尾部原始数据、错误长度与截断的 RAF。先确认旧代码缺少接口。
- [ ] 实现 app/RafPreview.cs 和 app/PreviewSlice.cs，按大端指针定位 JPEG，限定可读区间，不关闭调用方的流。
- [ ] tests/Desktop/RafPreviewTests.cs 复验随机访问、越界与不读取尾部原始数据。

## 任务二　TIFF 系列相机

- [ ] tests/Desktop/TiffPreviewTests.cs 覆盖大小端、多预览、循环、越界、伪装与无预览。
- [ ] app/TiffPreview.cs 有界遍历 IFD 与 SubIFD，优选可用的较大 JPEG，排除传感器数据。
- [ ] 单独执行容器测试，检查读取量与损坏文件回退。

## 任务三　桌面集成与交付

- [ ] tests/Desktop/RawPhotoTests.cs 先复现格式被跳过，再覆盖扫描、方向、预览缩放、缓存、恢复和同名文件独立性。
- [ ] 接入 LocalFile、Photos、PreviewCache 和桌面提示。错误逐项上报，保留现有 JPG、PNG 路径。
- [ ] 用公开 RAF 样片和临时 SQLite 验证，运行 build.ps1 -Test 和浏览器回归，核对发布包及说明。
