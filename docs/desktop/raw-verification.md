# Photo Desk v0.3.0 · RAW 选片验证

2026-12-13 在 Windows 11 x64 使用 .NET SDK 10.0.405、WPF、WebView2 和 [Microsoft RAW 图像扩展](https://apps.microsoft.com/detail/9nctdw2w1bh8) 2.5.49.0 验证。使用独立图库和样片副本。旧版结果见 [v0.2 NAS 与回收站验证](verification.md)。

## 真实相机文件

从 [raw.pixls.us](https://raw.pixls.us/) 选取 14 份 CC0 样片，按站点索引中的编号和 SHA-256 核对，未把样片放进仓库。以下为这台 Windows 机器上的实际读取方式。同一扩展名的其他机型可能使用不同的封装。

| 格式 | 机型 | 样片编号 | 读取方式 |
| --- | --- | --- | --- |
| RAF | 富士 X-T3，压缩与未压缩 | 2783、2784 | 内嵌 JPEG |
| RAF | 富士 X-T5，无损压缩与未压缩 | 6122、6124 | 内嵌 JPEG |
| RAF | 富士 X100VI，有损压缩，竖拍 | 7302 | 内嵌 JPEG |
| ARW | 索尼 ILCE-6300 | 783 | 内嵌 JPEG |
| NEF | 尼康 D3200 | 743 | 内嵌 JPEG |
| NRW | 尼康 COOLPIX P1000 | 3381 | 内嵌 JPEG |
| CR2 | 佳能 EOS 7D | 131 | 内嵌 JPEG |
| CR3 | 佳能 PowerShot SX70 HS | 3276 | Windows WIC |
| DNG | 宾得 K-7 | 827 | 内嵌 JPEG |
| ORF | 奥林巴斯 E-P3 | 241 | Windows WIC |
| RW2 | 松下 DMC-GF6 | 739 | 内嵌 JPEG |
| PEF | 宾得 *ist DL | 1083 | 内嵌 JPEG |

14 份均收录成功，能读取机身和拍摄时间，生成最长边 512 和 3,072 像素以内的 JPEG。逐张设为四星后重新打开 SQLite，禁止重新解码，按离线状态从磁盘读回两种尺寸，评分保留。原片散列值全部一致。

X-T3 和 X-T5 的预览为 4,416 × 2,944。X100VI 的 EXIF 方向为 8，显示尺寸为 2,944 × 4,416，缩略图为 341 × 512，大图为 2,048 × 3,072。这里记录的内嵌尺寸仅描述相机预览。

## 群晖与同名文件

在专用 SMB 目录下独占创建随机子目录，放入 X100VI 样片 7302 和同名项目 JPEG 副本。扫描、读取两种尺寸、评分和标记均通过。只回收 RAF，逐一核对回收文件和原位 JPG。整批撤销后两个文件的 SHA-256 均与原先一致。重开图库保留 RAF 五星和两个尺寸的缓存，已清理测试子目录。

此次群晖抽测在预览读取优化前完成。优化后在本机重跑同一流程。离线缓存通过标记离线并禁止解码验证，未断开真实网络。未测试整批 2,000 张 RAW 的耗时、全部机型或未安装扩展的 Windows 环境。

## 自动回归与交付

- [构建脚本](../../build.ps1) 的 `-Test` 运行成功，共输出 420 条 PASS，含核心、120 张混合样片桌面交互和实际发布程序的离屏启动。启动测试传入 `--smoke-test`，未打开默认用户图库。
- [RAF 定位](../../tests/Desktop/RafPreviewTests.cs)检查短文件头、越界、截断、顺序读取与有界流。[TIFF 定位](../../tests/Desktop/TiffPreviewTests.cs)检查大小端、目录环、多个候选、长元数据、传感器数据排除与读取量。[RAW 集成](../../tests/Desktop/RawPhotoTests.cs)检查预览损坏时换用备用图、方向、回收恢复和 JPEG、XMP 独立性。
- [桌面测试](../../tests/Desktop/DesktopSmoke.cs)使用 119 份 JPEG 和 1 份合成竖拍 RAF，检查网格、大图、信息栏、评分和回收。另运行 `node tests/preview.cjs` 和 `node --check app/ui/desktop.js`，均通过。公开相机文件与群晖抽测另用临时测试入口，普通构建无需下载照片或访问共享。
- Windows x64 自包含单文件 `PhotoDesk-v0.3.0-win-x64.exe`，产品版本 0.3.0，共 65,504,313 字节，SHA-256 为 `bd6ac92c9850972216cd74d1a132902dea022aaf989f471f0e82766f535eec74`。未签名，需要 WebView2 运行时。
