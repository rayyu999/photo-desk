# Photo Desk 工作区交接

**2026-12-28 · Windows、macOS 与 Android v0.17.0**　[使用及构建](README.md) · [RAW 选片设计](docs/superpowers/specs/2026-12-13-raw-preview-design.md) · [打开黑白版交互稿](design/index.html) · [NAS 与软件回收站设计](docs/superpowers/specs/2026-12-13-nas-smb-recycle-bin-design.md)

桌面版支持真实目录导入、评分持久化、软件回收站和独立的相框导出。**单张按 Delete 会直接移动原文件，多选时只确认一次。彻底删除或清空需在回收站内另行确认，永久删除不经过 Windows 回收站。** 测试继续使用独立临时图库和一次性副本。浏览器设计稿只操作离线样片，刷新后重置。v0.1.0 发布版保持不变，新版本另行发布。

## 已确认的设计

- 围绕一批照片的快速浏览、评分和回收设计。保留离线交互稿与公开样片，方便单独验证界面。
- 网格和大图均使用浅色黑白灰，照片保留原色。用黑框和勾选标识当前照片，评分和回收操作固定在底栏。
- [侧栏](design/sidebar.png)使用细线图标、单行文字、右对齐的数量和可折叠分组。相框导出、设置及图库状态位于底部。快捷键已收进设置，按 ? 直达当前页面的快捷键。
- 桌面试用版沿用确认后的网格、灯箱、评分分布和复核弹窗。原始反馈和私人参考图仅在本地保留。
- Windows 桌面端（[home.html](app/ui/home.html)、[home.css](app/ui/home.css)、[home.js](app/ui/home.js)）与 [Android 首页](android/home.html)均已支持独立首页，启动不显示侧栏。首页照片条优先从已导入目录按星级加权随机选图，缺少照片时展示连续山景线稿。点「选片」或「相框导出」进入工作区，侧栏左上角可回首页，保留选片进度、滚动位置与相框队列，相框按进入来源返回。Android 端支持局域网 NAS 自动发现与 SMB2/3、WebDAV 直连导入、区间读 RAF、Android Keystore 加密凭据及 `.photodesk-trash` 服务端原子回收恢复。v0.14.0-rc1 预发布新增照片标签与按标签筛选（[tags.js](design/tags.js)，交互见[标签设计](docs/superpowers/specs/2026-12-16-tags-design.md)）。双端统一至 v0.13.1：v0.13.1 修复 Windows 读取富士 RAF 内嵌 JPEG 时因 WIC 将 NUL 填充的镜头字段返回为字符串数组而显示「未记录镜头」的问题，旧图库按 F5 自动补读并保留评分与原图；v0.13.0 新增照片定位与照片地图，Windows 读取 JPEG、富士 RAF 内嵌 JPEG 和 TIFF 类 RAW 的 GPS，Android 10+ 系统相册按需申请 `ACCESS_MEDIA_LOCATION`（不申请设备定位），双端在照片信息显示经纬度与附近城市，并在「照片地图」按地点聚合浏览或带入选片台（[map.js](design/map.js)、[map-data.js](design/map-data.js)）。此前版本：侧栏精简为单个「设备与镜头」分类标签，进入后在顶部展示带微缩产品图的「全部设备」「全部镜头」双视觉下拉筛选栏（[gear.js](design/gear.js)、[gear-art.js](design/gear-art.js)），内置 38 套棚拍级透明底 Retina WebP 微缩硬件渲染图（含富士 X-T50 / GFX 50R / XF 16-55mm II、禄来 3.5E2、柯尼卡巧思 AF、美能达 TC-1、主流微单/手机/白炮长焦及磨砂浅银原型占位），支持机身与镜头交叉收窄，并可在照片信息面板点击设备/镜头卡片直接跳转筛选（Android 系统相册后台缓存 EXIF）。双端选片台（网格与大图、单选与多选）均已增加「去修图」入口（[editors.js](design/editors.js)），支持跳转至 Lightroom、醒图、Photoshop 等外部修图软件；Windows 支持自动识别与自定义 `.exe`、系统打开方式和定位文件（快捷键 `E`），Android 支持自动识别已安装修图应用、系统分享兜底及 NAS 原图只读中转。Android 筛选面板和桌面端非破坏性弹窗（设置、导出位置、从图库选择、去修图）均支持点遮罩收起。

## 桌面版进度

- 2026-12-28 v0.17.0 正式发布（Windows、macOS 与 Android，Android `versionCode 23` 沿用正式签名证书）：三端与离线原型新增**胶片型号记录（无损 XMP 同步）、30 款真实胶片盒图标与自动匹配胶片边框导出**（[设计规格](docs/superpowers/specs/2026-12-28-film-stock-and-border-design.md)、[film-art.js](design/film-art.js)、[film.js](design/film.js)、[gear.js](design/gear.js)、[frames.js](design/frames.js)、[index.html](design/index.html)、[desk.css](design/desk.css)、[desktop.js](app/ui/desktop.js)、[desk.js](design/desk.js)、[touch.css](android/web/touch.css)、[FilmBorder.swift](mac/Sources/FilmBorder.swift)、[FilmCatalog.cs](app/FilmCatalog.cs)、[FilmBorder.cs](app/FilmBorder.cs)、[FilmCatalog.java](android/src/io/github/rayyu999/photodesk/FilmCatalog.java)、[FilmBorder.java](android/src/io/github/rayyu999/photodesk/FilmBorder.java)）：① `设备与镜头`弹窗（快捷键 `G`）新增第三页签「选择胶片」与摘要卡片，内置 30 款常用 135/120 胶片（含中画幅自动前置推荐，每款配备独立的真实市售胶片盒正面包装透明底 Retina WebP 图标（192×144，与设备/镜头同规格内嵌于 `film-art.js`），自定义胶片按品牌色系与 ISO 自动生成包装盒矢量图标）、搜索、自定义胶片输入、清空、恢复与批量撤销；照片信息面板新增胶片卡片，有胶片记录时顶部筛选栏自动出现「全部胶片」下拉筛选。② 勾选「同步写入文件」时通过自定义 XMP 命名空间 `photodesk:Film`（`https://photodesk.app/ns/1.0/`）无损写入 JPEG 内嵌 XMP APP1 段（保留原图扫描熵字节与已有 EXIF/XMP）或 RAW/非 JPEG 同目录 `.xmp` 伴随文件，三端扫描自动读回，导出相框 JPEG 时同步注入 `photodesk:Film`。③ 「相框导出」新增「纯色相框 / 胶片边框」切换，内置 31 套样式（18 款 135 齿孔胶片按 ISO 1007 / KS-1870 物理比例绘制、12 款 120 中画幅胶片、1 款极简暗房黑边），默认「自动匹配照片胶片」（优先显式 120/135 标注，否则结合中画幅机身或近似 1:1 画幅自动切换 120/135；自定义胶片名自动印在边码上），支持「方形装裱 / 纯胶片」、批量递增帧号、120 哈苏 A12 双 V 缺口与 `-胶片` 导出后缀。已通过 JS 语法与 `PhotoFilm` 单测、macOS 编译 + `--self-test` + 真实 WKWebView `--smoke-test`、Windows 主工程与测试工程交叉编译及 C# `FilmCatalog`/`PhotoMetadata` 实跑单测、Android 全量编译及 Java JVM 实跑单测；Windows 实机 WPF 渲染与 Android 真机 Canvas 渲染待对应实机复验，后续待用户提供实拍胶片扫描样图继续微调具体型号边码细节。
- 2026-12-28 v0.16.0 正式发布（Windows、macOS 与 Android）：三端与演示原型新增**机身/镜头同步写入文件（EXIF & XMP）**（[设计规格](docs/superpowers/specs/2026-12-27-gear-metadata-write-design.md)、[index.html](design/index.html)、[gear.js](design/gear.js)、[desktop.js](app/ui/desktop.js)、[desk.js](design/desk.js)、[PhotoMetadata.cs](app/PhotoMetadata.cs)、[Photos.cs](app/Photos.cs)、[Catalog.cs](app/Catalog.cs)、[Session.cs](app/Session.cs)、[FrameExport.cs](app/FrameExport.cs)、[PhotoMetadata.swift](mac/Sources/PhotoMetadata.swift)、[Media.swift](mac/Sources/Media.swift)、[Scanner.swift](mac/Sources/Scanner.swift)、[Engine.swift](mac/Sources/Engine.swift)、[PhotoMetadata.java](android/src/io/github/rayyu999/photodesk/PhotoMetadata.java)、[Documents.java](android/src/io/github/rayyu999/photodesk/Documents.java)、[SmbStore.java](android/src/io/github/rayyu999/photodesk/SmbStore.java)、[WebDavStore.java](android/src/io/github/rayyu999/photodesk/WebDavStore.java)、[Images.java](android/src/io/github/rayyu999/photodesk/Images.java)、[Library.java](android/src/io/github/rayyu999/photodesk/Library.java)）：① 修改弹窗新增默认勾选、自动记住选择的「同步写入文件」开关；② JPEG 采用无损 Append-Safe TIFF 补丁原地写入 EXIF（不重编码像素，保留 MakerNote / GPS / 方向 / 缩略图并同步已有内嵌 XMP，写入前自校验并原子替换）；RAW（如富士 RAF）与非 JPEG 在同目录无损合并生成标准 `.xmp` 伴随文件（`tiff:Model` / `tiff:Make` / `exifEX:LensModel` / `aux:Lens`，保留 Lightroom 等已有调色节点，撤销清空 Photo Desk 自建空文件时自动删除）；③ 三端扫描自动读取非 JPEG 的 `.xmp` 伴随文件并以 `xmpStamp` 保持热启动零额外读盘；④ 三端相框导出 JPEG 自动注入有效机身、镜头、拍摄日期与 GPS EXIF；⑤ Android 系统相册（`mediaOnly`）受权限限制保留本机覆盖并明确提示跳过原图写入，SAF 授权目录与 SMB/WebDAV 支持写回（`versionCode 22`，沿用正式签名证书）。已通过 macOS `--self-test` 与真实 WKWebView `--smoke-test`、Windows 主工程与测试工程交叉编译及 C# `PhotoMetadata` 运行单测、Android 主工程与测试编译及 Java `PhotoMetadata` JVM 实跑单测、前端 JS 语法校验；Windows 实机与 Android 真机端到端待对应设备复验。
- 2026-12-27 v0.15.0 正式发布（Windows、macOS 与 Android）：① 三端与演示原型新增**修改机身/镜头信息**（[gear.js](design/gear.js)、[desktop.js](app/ui/desktop.js)、[Photos.cs](app/Photos.cs)、[Catalog.cs](app/Catalog.cs)、[Session.cs](app/Session.cs)、[Models.swift](mac/Sources/Models.swift)、[Catalog.swift](mac/Sources/Catalog.swift)、[Engine.swift](mac/Sources/Engine.swift)、[Library.java](android/src/io/github/rayyu999/photodesk/Library.java)、[SystemAlbum.java](android/src/io/github/rayyu999/photodesk/SystemAlbum.java)）：工具栏/快捷键 `G`/信息栏「修改」直接打开点选弹窗，内置图库已有器材与常用数码/胶片机身和镜头列表（固定镜头机型自动配套镜头），仅保存本机覆盖字段、不改写原图 EXIF，支持多选批量修改、恢复原始 EXIF 与撤销。② 新增**初代中一光学 Mitakon Speedmaster 65mm F1.4（GFX）**专属微缩图标与识别规则（[gear-art.js](design/gear-art.js)、[gear.js](design/gear.js)，器材微缩图增至 39 套），并置顶加入常用镜头列表。③ 三端设置页更新升级为**下载校验完成后直接安装**（[settings.js](design/settings.js)、[Session.cs](app/Session.cs)、[Program.cs](app/Program.cs)、[Updates.swift](mac/Sources/Updates.swift)、[Engine.swift](mac/Sources/Engine.swift)、[App.swift](mac/Sources/App.swift)）：Windows 安装版下载完自动启动安装程序并退出当前窗口；macOS 在可写应用目录自动挂载 DMG、校验 Bundle ID、原子替换当前 `.app` 并自动重启（不可写时自动打开 DMG 镜像）；Android 自动唤起系统 APK 安装器（`versionCode 21`，沿用正式签名证书）。
- 2026-12-21 v0.14.1 正式发布（Windows、macOS 与 Android）：① 三端启动扫描大幅提速——Windows 启动启用快速复核（[Photos.cs](app/Photos.cs)、[Session.cs](app/Session.cs)），直接用目录枚举返回的字节数和 100ns 修改时间复用未变化的在线照片，避免每次启动逐个打开文件句柄和重复算指纹，本机扫描并发提至 2–4，F5 手动刷新和删除/导出前仍保持完整句柄校验；macOS `FolderScanner.scan`（[Scanner.swift](mac/Sources/Scanner.swift)）直接以 `lstat` inode/大小/纳秒时间戳对照图库快照，未变化照片跳过 `Media.readInfo` 与写盘；Android（[Library.java](android/src/io/github/rayyu999/photodesk/Library.java)）扫描跳过未变化在线照片的 SQLite 重复写入与桥接推送。② 修复桌面端点击「清空回收站」弹窗时被残留全选框选中的问题（[desktop.js](app/ui/desktop.js)、[desk.js](design/desk.js)、[desk.css](design/desk.css)）：打开弹窗前后清空浏览器残留选区，拦截回收站/首页/弹窗内非输入框的 `Ctrl+A`/`⌘+A`，并为 `dialog` 与按钮显式声明 `user-select: none`。Android APK（`versionCode 20`）沿用正式签名证书（`CN=Photo Desk Android, O=Photo Desk`），可从 `v0.14.0` / `v0.13.1` 直接覆盖升级。
- 2026-12-17 v0.14.0 正式发布（Windows、macOS 与 Android）：汇总 rc1–rc4 全部变更——照片标签与标签筛选、macOS 原生版（打包改为标准 `PhotoDesk-macOS-arm64.dmg` 磁盘镜像，内含 `PhotoDesk.app` 与 `Applications` 拖放入口，应用内直链更新优先下载 `.dmg` 并直接打开挂载）、Android EXIF 镜头元数据解析与旧图库自动补读、以及三端应用内直接下载更新（校验 `SHA256SUMS.txt`，仅在网络不通或下载失败时回退 GitHub）。Android APK（`versionCode 19`）使用正式签名证书（`CN=Photo Desk Android, O=Photo Desk`，SHA-256 `b94b957d571204560cc55315bd62dbc9f655dbdf7433d3d4f96f4cce6f329baa`）签名，与 `v0.13.1` 完全一致，旧正式版可直接覆盖升级。
- 2026-12-17 v0.14.0-rc4 预发布：Windows、macOS 与 Android 三端均支持应用内直接下载新版本安装包并校验 `SHA256SUMS.txt`，仅在检查更新失败或直接下载失败（网络不通/连接中断）时才提示跳转 GitHub（[settings.js](design/settings.js)、[Updates.cs](app/Updates.cs)、[Updates.swift](mac/Sources/Updates.swift)、[Updates.java](android/src/io/github/rayyu999/photodesk/Updates.java)）。下载与重定向均限制为 HTTPS 下的 `github.com` / `*.githubusercontent.com` 且单文件上限 256 MB；Android 通过 `ShareProvider` 唤起系统安装器并支持「允许安装未知应用」权限引导（`versionCode` 升至 18，沿用预发布测试证书签名）；Windows 自动区分安装版（直接启动安装程序）与免安装版（保存至下载目录并在资源管理器中定位）；macOS 下载至「下载」文件夹并在访达中显示。已通过 macOS `--self-test` / 隔离 `--smoke-test` / 本地 HTTP 端到端下载校验测试、Android 包内触控回归与 JVM 端到端下载校验测试，以及 Windows 主工程与测试工程交叉编译；尚未在真机/Windows 实机验证安装流程。
- 2026-12-17 v0.14.0-rc3 预发布：修复 Android 端镜头始终显示「未知」的问题。因系统 `android.media.ExifInterface` 不支持 `LensMake` / `LensModel`（0xA433 / 0xA434），在 [Images.java](android/src/io/github/rayyu999/photodesk/Images.java) 新增 JPEG / RAF 内嵌 JPEG EXIF IFD 镜头解析（兼容大小端字节序、NUL 填充、前置其他 APP1 段与截断数据，流式路径预缓冲前 256KB），并通过 `metaVersion = 2` 让旧图库和系统相册缓存自动补读镜头，保留评分、标签、版本与原图（[Library.java](android/src/io/github/rayyu999/photodesk/Library.java)、[SystemAlbum.java](android/src/io/github/rayyu999/photodesk/SystemAlbum.java)）。Android `versionCode` 升至 17，沿用预发布测试证书签名（可覆盖 rc1/rc2）；Windows 与 macOS 资产沿用 rc2。宿主 JVM EXIF 单元测试与包内资源触控回归通过，尚未在真机/模拟器复跑。
- 2026-12-17 v0.14.0-rc2 预发布：新增 macOS 原生版（[mac/](mac/)，Swift + AppKit + WKWebView，共享前端资源），实现选片、标签筛选、相框导出、回收站与恢复、外部编辑器、检查更新和本机图库，快捷键与文案按 macOS 适配；共享前端改动以 `window.photoDeskMac` 隔离，不影响 Windows 与 Android。本机通过 `--self-test` 与 `--smoke-test`（真实 WKWebView 界面）。预发布包包含 macOS arm64 应用（临时签名、未公证）、重新交叉编译的 Windows 免安装版/安装包（资产命名为 `PhotoDesk-Windows-x64.exe` 与 `PhotoDesk-Windows-x64-Setup.exe`，安装后程序仍为 `PhotoDesk.exe`），以及沿用预发布测试证书签名的 Android APK。
- 2026-12-17 v0.14.0-rc1 预发布：新增照片标签与标签筛选。双端与离线原型可给单张或多选照片添加、移除标签，输入时合并全部图库标签与当前照片标签作为建议，点击即生效并可在弹窗内撤销；顶部标签下拉按当前范围计数、只选一个标签，与相册、文件夹、地图、评分和设备/镜头筛选叠加，切换目录或标签消失时自动复位。交互见[标签设计](docs/superpowers/specs/2026-12-16-tags-design.md)，共享逻辑与弹窗在 [tags.js](design/tags.js)。Windows（[Photos.cs](app/Photos.cs)、[Catalog.cs](app/Catalog.cs)、[Session.cs](app/Session.cs)、[TagTests.cs](tests/Desktop/TagTests.cs)）与 Android（[Library.java](android/src/io/github/rayyu999/photodesk/Library.java)、[Smoke.java](android/tests/Smoke.java)）沿用 `edit` 协议读写 `tags`。Chrome 离线原型回归（[preview.cjs](tests/preview.cjs)）与 Android 资源触控回归（[touch.cjs](android/tests/touch.cjs)，桥接为模拟）通过；Windows .NET 测试与 Android APK/模拟器尚未在对应平台复跑。
- 2026-12-15 v0.13.1：修复 Windows 读取富士 RAF 内嵌 JPEG 的 NUL 填充镜头字段（WIC 返回 `string[]`）导致所有 RAF 显示「未记录镜头」的问题；镜头与 GPS 方向文本统一兼容字符串数组，新增元数据版本让旧图库按 F5 自动补读镜头，保留评分、文件版本与原图。新增 [LensTests.cs](tests/Desktop/LensTests.cs) 回归测试，Windows 全套测试通过。
- 2026-12-15 照片定位与照片地图（随 v0.13.0 发布）：Windows 与 Android 在 EXIF 中读取并显示 GPS 坐标和离线城市库推断的「附近城市」，Windows 覆盖 JPEG、富士 RAF 内嵌 JPEG 与 TIFF 类 RAW，Android 10+ 系统相册按需申请 `ACCESS_MEDIA_LOCATION`（不申请设备定位）。旧图库和相册 EXIF 缓存自动补读定位，保留评分、版本与原图。新增共享的 [map.js](design/map.js)、[map.css](design/map.css) 与 [map-data.js](design/map-data.js)（Natural Earth v5.1.2 离线底图，含城市、陆地、湖泊、河流和建成区，生成脚本 [map-data.cjs](tools/map-data.cjs)），侧栏「照片地图」按屏幕聚合带张数的缩略图、可分组看大图或带入选片网格，在线 OpenStreetMap 街道图仅在用户确认后加载。离线原型、Android 触控回归、Android 模拟器测试和 Windows 单元/WebView2 回归已通过。
- Windows v0.10.0 新增独立首页（[home.html](app/ui/home.html)、[home.css](app/ui/home.css)、[home.js](app/ui/home.js)），启动不显示侧栏。宽屏为左侧 2×3 照片拼贴与右侧功能入口，窄窗自动切换单行照片条。照片条按星级加权随机展示已导入照片（五星为未评分的 32 倍），无可用照片时展示连续山景线稿。侧栏左上角「首页」可返回并保留选片进度与滚动位置；相框页按进入来源返回。设置、导出位置与图库选图弹窗支持点击遮罩关闭。
- Windows v0.9.0 与 Android v0.4.0 的相框新增「原图画质」，单张和批量按每张可解码照片的原尺寸向外扩展画布，边距仍按最终画布边长计算。画布上限 12247 像素，超限时提示跳过。JPEG 质量范围 60–100，原图档默认 100，固定尺寸默认 95，分别保存。PNG 为合成后无损编码。RAF 沿用相机内嵌预览。见[原图画质](README.md#原图画质)。
- Windows v0.8.0 和 Android v0.3.0 的大图顶栏可将当前照片直接带入相框页，保留队列并按路径去重。单张和批量导出共享「导出位置」，可固定默认目录、沿用上次成功目录或仅本次另选。目录保存在原生端，与画布设置分别重置。离线原型只模拟目录切换。
- v0.7.1 的[安装窗口](docs/screenshots/install.png)采用 [WPF](installer/Wizard.xaml)。左侧展示[公开样片](design/credits.md) p01，右侧可直接编辑安装位置或使用[系统目录选择器](installer/FolderPicker.cs)。[窗口逻辑](installer/Wizard.cs)调用同一安装包的静默模式，文件与注册表操作统一由 NSIS 完成。升级默认使用已注册目录。改选位置后，只有旧路径、卸载命令和文件版本均通过核对时才移除旧版的两个文件。
- [设置](design/settings.js)统一展示版本、更新状态和当前页面的快捷键。选片页与相框页共用一个弹窗，按 Esc 仅关闭弹窗。离线原型保留快捷键，不请求网络。

- v0.7.0 在免安装版之外提供[当前用户安装包](installer/PhotoDesk.nsi)。使用 `build.ps1 -Installer -Test` 构建验证。安装位置与图库分开，两个版本共享图库，卸载保留数据。发布时同时提供 `PhotoDesk-Setup.exe` 和 `PhotoDesk.exe`。应用版本统一来自[工程文件](app/PhotoDesk.csproj)。
- 侧栏底部的[设置](docs/screenshots/settings.png)可手动检查更新。[原生检查](app/Updates.cs)读取 GitHub 最新发布页的跳转头，仅接受当前仓库的三段数字正式标签，可带前缀 v。由系统浏览器打开对应发布页。WebView2 仍禁止外部导航和下载。[离线设计稿](design/settings.js)只展示说明。

- [相框导出](README.md#相框导出)使用独立的[工作区](design/frames.js)。从图库筛选勾选，或在系统对话框中另选文件，支持混合导出。相框列表与选片状态独立，临时图片不入图库和持久预览缓存。[会话](app/Session.Frames.cs)只接受原生选择器提供的路径，逐张核对来源，支持取消。[导出模块](app/FrameExport.cs)用原文件解码像素，等比缩放到 1080、2048 或 4096 正方形，支持白底、黑底、边距、照片或画布黑边及 JPEG、PNG。先写临时文件再改名，重名自动编号。离线原型只模拟导出。

- v0.5.0 移除了「待删除」。旧图库里的标记不再生效，升级不会移动照片或清除评分。单张按 Delete 直接回收并选中下一张，移走末张时选中上一张。多选确认清单后逐张核对，只处理本次选中的照片。Ctrl+Z 按操作顺序撤销评分和回收，恢复当时的选区、筛选与网格或大图视图。活动扫描期间仍可评分，停止扫描或等扫描结束后可回收。

- 评分菜单的「星级上限」提供低于二星至低于五星四档。桌面版和离线原型共用[筛选逻辑](design/selection.js)，只匹配已评分且严格低于所选星级的照片，未评照片单独筛选。

- 评分和排序菜单共用[下拉样式](design/desk.css)。支持 `appearance:base-select` 的运行时显示左对齐的选项、浅灰选中行和右侧对勾，旧版保留系统菜单。菜单内的按键不会触发照片操作，改选后可直接用空格切换大图。

- [缩略图缩放](design/thumbnail-size.js)由桌面与离线原型共用。默认值为 43，滑杆最大档为双列，只有可用宽度不足以放下两张时才自动排成单列。桌面版等滚动和拖动停下 140 毫秒后，按可见区域和屏幕像素密度决定是否加载大图。大图不可用时回退到缩略图。

- [评分筛选与多选](README.md#评分筛选与多选)在网格、大图和文件夹内可用。[选区逻辑](design/selection.js)由离线原型和桌面共用。选区按当前结果记录 ID 与版本，缩略图滚动回收不影响选区，切换筛选或目录退出多选。批量评分和清空评分复用文件校验和 SQLite 事务。批量回收可以部分成功，撤销只恢复成功移入的照片。回收站内沿用单项操作和清空确认。

- [原生工程](app/PhotoDesk.csproj)采用 .NET 10、WPF 和 WebView2，复用设计稿的 HTML 与基础样式，桌面交互见 [desktop.js](app/ui/desktop.js)。界面资源内嵌，运行不启动本地服务器。独立发布包需要本机已有 WebView2。
- [图库](app/Catalog.cs)与[读图模块](app/Photos.cs)负责路径去重、版本校验、分批扫描、WIC 解码和 SQLite 落盘。文件夹选择、评分、回收和恢复均已接入。按 F5 重新扫描。用户数据目录为 `%LOCALAPPDATA%\PhotoDesk`。
- [RAW 读取](app/RawImage.cs)优先选用[富士 RAF](app/RafPreview.cs)或 [TIFF 系列](app/TiffPreview.cs)容器中的相机预览。CR3 依赖 Windows 编解码器。预览区间随照片信息入库，解码仍校验原文件身份和版本。旧图库按 F5 即可发现原片。RAW 和 JPEG 独立评分与回收，忽略 XMP。后续如需配对操作，需先确认如何处理同名文件。
- [路径与身份](app/LocalFile.cs)支持本机固定盘、可移动盘、UNC 与映射盘。网络盘转换到 UNC 后去重，只用 Windows 当前会话凭据。网络扫描最多四路读取，跳过系统目录、回收目录与当前图库缓存。预览副本保存在 `%LOCALAPPDATA%\PhotoDesk\cache`，默认上限 1 GiB。详见[缓存模块](app/PreviewCache.cs)。
- [回收模块](app/Trash.cs)按最长匹配根把已核对的文件移入各自的 `.photodesk-trash`，按批次写入清单并保存本机回执。建议在群晖排除该目录的照片索引。可在完成提示中整批撤销，也可在回收站逐张恢复。冲突不覆盖。[日志核对](app/Catalog.Trash.cs)只检查中断操作的结果，不自动重试。兼容旧图库，旧版 Windows 回收站内容仍由系统管理。
- 查看[当前桌面截图](README.md)、[早期桌面网格](docs/desktop/grid.png)、[大图](docs/desktop/big.png)、[v0.2 NAS 与回收站验证](docs/desktop/verification.md)和 [v0.3 RAW 实测](docs/desktop/raw-verification.md)。下方「接着看设计」介绍仍可独立运行的离线原型。

## 接着看设计

- [网格](design/grid.png)在照片下方显示文件名和星级，黑框与勾选标出当前照片。工具栏下方的灰度条显示当前列表的评分分布，悬停可看各星级张数。侧栏和文件夹分组均可收起。
- [大图](design/big.png)在浅灰背景上显示完整画幅，胶片条下方的圆点表示星级。左右键换片，空格返回网格，1 到 5 评分，0 清空。打开「评分后前进」可连续选片。
- [批量回收确认](design/review.png)显示张数、总大小、文件夹数和逐张路径。单张 Delete 直接移入模拟回收站，Ctrl+Z 可撤销。评分低不会自动删除。Ctrl+I 演示导入，按 ? 查看快捷键。
- 交互稿由 [HTML](design/index.html)、[CSS](design/desk.css) 和 [JavaScript](design/desk.js) 组成。[30 张本地样片](design/credits.md)分为 24 张图库照片、2 张回收站照片与 4 张导入示例。原始侧栏截图含个人界面信息，仅在本地保留，已加入忽略列表。

## 提案中的选择，仍可调整

当前以 Windows 11 x64、单次导入 2,000 张以内为目标。支持静态 JPEG、PNG 和十种相机 RAW，用户主要使用富士 RAF。未支持 HEIC 和 RAW 显影。[初版提案](docs/superpowers/specs/2026-12-12-photo-desk-design.md)关于本机目录和系统回收的限制已由 v0.2 设计更新。

- **导入和浏览**　原地索引，默认包含子目录。后台增量扫描，优先显示首批缩略图。选片期间新发现的照片追加到末尾，手动重排之前保持当前顺序和焦点。网格只绘制可见行，大图预取相邻照片。
- **持久化**　评分只写入本地图库数据库，保留原图与 EXIF。目录失联时保留索引和评分。相同路径换成新文件后不继承原评分。原文件内容修改时保留评分并刷新预览。
- **删除保护**　逐项核对身份和版本，文件被替换或修改后，原版本的回收请求会被拒绝。只允许从软件回收站二次确认永久删除。离线、权限不足或无法核实的文件保留并说明原因。

## 已验证与待验证

macOS 原生版（v0.14.0，`mac/`，Swift + AppKit + WKWebView，共享前端资源）已实现选片、标签筛选、相框导出、回收站与恢复、外部编辑器、检查更新和本机图库。本机通过 `--self-test`（核心与桥接引擎）和 `--smoke-test`（真实 WKWebView 界面：导入、评分、撤销、回收恢复、快捷键与 Mac 文案），未改动 Windows 与 Android。待验证：真实网络检查更新、外部编辑器与自定义 `.app` 启动、原生选择对话框、真实 RAW/HEIC 解码、NAS 目录与大批量性能；未公证与签名，仅本机试用。

v0.7.1 通过 Windows `build.ps1 -Installer -Test`（525 条 PASS）与 Chrome 离线回归。用独立目录和注册表项验证默认静默安装、取消、自选中文路径、同名文件冲突、升级沿用路径、改装到另一目录、卸载和无关文件保留。另在隔离桌面验证系统选目录对话框的确认与取消。用 WebView2 验证选片和相框的设置快捷键、Esc 关闭与更新检查。测试安装窗口的截图使用示例路径。

v0.7.0 通过 Windows `build.ps1 -Installer -Test`（519 条 PASS）和 Chrome 离线回归。用 NSIS 3.13 在隔离路径验证首次安装、升级、运行中拦截、阻止降级、快捷方式、卸载登记、安装后启动及保留无关文件。WebView2 模拟断网、重试、发现新版和版本相同，拦截浏览器调用核对目标地址。另在 Windows 用真实更新模块读取 GitHub 最新标签 v0.5.0，正确提示本地版本较新。未在日常用户目录安装。

v0.6.0 通过 Windows `build.ps1 -Test`（491 条 PASS）与 Chrome 离线回归。验证横竖及方形图片、透明合成、竖拍 RAF、黑边位置、重名、来源被替换、取消、中途停止和部分失败。WebView2 用独立临时目录替代原生选择器，混合导出 3 张图库照片和 2 张临时图片并检查尺寸，重开图库确认没有增加记录。未连接真实 NAS。单文件包 SHA-256 为 `adf7f45ab89656ebe34a8ab479c6d46e5e44adeeac4927cb7d0aba239cc81a4d`。

v0.5.0 通过 Windows `build.ps1 -Test`（450 条 PASS）和 Chrome 离线原型回归。用 120 张样片副本验证连续回收、评分和回收交替撤销、筛选后多选、部分失败、恢复、彻底删除、清空和重启。重新打开 SQLite 后核对剩余 116 张副本的 SHA-256。另验证旧库标记不妨碍评分、解除目录关联或重新导入。此版本未重新连接真实 NAS。Windows 单文件包 SHA-256 为 `0fb6d2966f96ae2ba8bd74e7ca578d6d5f960fc1951f7eca5a89890e0c893727`。

v0.4.4 通过 Windows `build.ps1 -Test`（451 条 PASS）和浏览器回归。用样片核对四档上限、未评分排除、文件夹范围、大图胶片条、批量改分和撤销。另核对全部 15 个评分选项与 0 到 5 星的 90 种组合。Windows 单文件包 SHA-256 为 `0b3b49bf483fa2a6e928e60779c61dcb7f8f66506103c56378adbb97b9dc2678`。

v0.4.3 通过 Windows `build.ps1 -Test`（449 条 PASS）。在 WebView2 158 中用离屏窗口打开评分菜单并点击「仅四星」，核对弹层宽度、焦点释放和筛选结果。Chrome 覆盖网格和大图、按 Esc 保留筛选、选定后立即用空格切换视图，以及 320 × 380 窗口滚动到最后一项。旧版 WebView2 未实测。Windows 单文件包 SHA-256 为 `dc3c5058d72e92271db1f5887b271a04952c8d5dba3ef9dba73582356293b1b3`。

v0.4.2 将最大缩略图档位调整为双列。浏览器验证了 320 到 2560 像素的八种宽度，只有 320 像素时因空间不足退至单列。首次桌面回归在删除复核测试中遇到 WebView2 控件提前释放，重跑完整 `build.ps1 -Test` 通过（447 条 PASS），包含实际双列排布、高清预览、离线回退和单文件启动。Windows 单文件包 SHA-256 为 `6ffd55f6cd11f7788ebff5b35b23a2d52800be9b6916352697eaf6651b0cd75b`。

v0.4.1 通过 Windows `build.ps1 -Test`（447 条 PASS）和浏览器回归。1440 像素宽度下从默认四列逐步放大到三列、两列、单列。桌面测试检查竖拍 RAF 放大与缩小、单列换片和离线小图回退。测试使用本机副本，未实测 NAS 大图加载速度。Windows 单文件包 SHA-256 为 `1efd3723b747920b4d0248b4ef7fe6bb1e3482f242d41e02bace28f032e8e60b`。

v0.4.0 在 Windows 11 x64 使用 .NET SDK 10.0.405 运行 `build.ps1 -Test`，输出 442 条 PASS，包含实际单文件包启动。120 张副本测试覆盖全选未显示的照片、按星精确筛选、刷新后评分保留、混合星级撤销、离线整批回滚，以及 3 张待删中只移动 2 张并核对恢复后的文件。Chrome 额外验证了 320 到 1440 像素的六档多选底栏、网格勾选与胶片条。未在真实 NAS 上测试批量编辑。Windows 单文件包 SHA-256 为 `f37ac329813c9154dfd62c18d1f48e02171d120a4eb6c9b1fdfadd2400de4cc1`。

本机用 Chrome 检查了 320 到 1540 像素之间的 13 种窗口宽度，黑白控件、侧栏、筛选、自动前进、评分、撤销、模拟导入、复核和重置均通过。新版增加了导入后直接按键评分、网格与胶片条星级同步、提示避让和复核目录计数的回归检查。复跑 [浏览器检查](tests/preview.cjs) 需要 Node.js 能加载 Playwright，并能启动本机 Chrome。在项目根目录运行 `node tests/preview.cjs`，截图写入系统临时目录。仅查看原型无需安装依赖。

桌面版已做小规模样片抽测，完整性能门槛尚未验收。建议以 1 万张 JPEG 验证首批 12 张缩略图 ≤ 2 秒、热启动 ≤ 1 秒、已预取切片 P95 ≤ 100 毫秒、评分与标记反馈 P95 ≤ 50 毫秒、滚动帧间隔 P95 ≤ 20 毫秒、稳态私有工作集 ≤ 600 MiB。测试环境和口径见[方案第 4 节](docs/superpowers/specs/2026-12-12-photo-desk-design.md)。

普通 `build.ps1 -Test` 和 `-Scale` 仅使用本机测试数据，自动用 `--smoke-test` 启动离屏单文件包。真实共享测试由调用方显式传入 `-Test -NasTestRoot`，只使用专用目录下独占创建的随机子目录。v0.2 在群晖 UNC 上实测 1,000 份 JPEG 副本，首批 12 张缩略图用时 384 毫秒，冷扫描写库 3,079 毫秒，热扫描 384 毫秒，跨根回收、恢复、单删和清空通过，测试子目录已清理。详见[测试口径及限制](docs/desktop/verification.md)。v0.3 另测 14 份公开 RAW 和群晖上的 X100VI 样片与同名 JPG，未进行大批量 RAW 性能测试。

本次群晖返回 64 位文件索引，重开图库及模拟相册失联后仍能核对身份。现有映射盘和跨真实 SMB 会话重连尚未实测。`@eaDir` 在该共享无法创建，排除检查只在本机执行。后续优先覆盖上述项目和大尺寸照片，不改用户网络、权限或 NAS 配置。
