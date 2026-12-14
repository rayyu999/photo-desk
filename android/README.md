# Photo Desk Android 试用版

**[下载 v0.1.0 APK](https://github.com/rayyu999/photo-desk/releases/download/android-v0.1.0/PhotoDesk-Android.apk)**　·　[发布说明与校验值](https://github.com/rayyu999/photo-desk/releases/tag/android-v0.1.0)

支持 Android 8.0（API 26）及以上，需启用较新的 Android System WebView（建议 83 或更新）。APK 使用系统组件和 Java 字节码，不区分 ARM 与 x86。图库、星级和回收记录只保存在当前设备，和 Windows 版各自独立。

首次安装可在手机上打开下载的 APK，按系统提示安装。GitHub 发布包使用独立签名。如果已经安装本地测试包，切换到发布包前请先恢复回收站里的照片，并记录需要保留的评分。卸载测试包会清除本机图库索引、评分和回收记录。

<p>
  <img src="../docs/screenshots/android-grid.png" width="255" alt="Android 双列网格和星级评分">
  <img src="../docs/screenshots/android-lightbox.png" width="255" alt="Android 大图与胶片条">
</p>

截图来自 Android 11 模拟器。使用[项目样片](../design/credits.md)和合成的 RAF 文件。

## 用法

1. 选择「导入目录」，在系统文件选择器中打开照片所在的文件夹，允许访问，确认是否包含子目录。应用会记住授权。下次打开会先显示本机索引，再刷新。侧栏底部的刷新按钮可重新扫描。扫描结束后可查看异常文件。
2. 点照片打开大图，左右滑动换片，上滑或按返回键回到网格。点星星评分，再点同一颗星清空评分。点「筛选」选择指定星级、最低星级、低于某星级、排序、缩略图大小或评分后前进。
3. 长按照片进入多选，点其他照片增减选区。「全选」只选当前结果。可以批量打星或回收。单张直接移入回收站，多张需要先确认。点提示条里的「撤销」可撤回本次操作。
4. 侧栏「相框导出」可以从图库选择，也可以临时添加多张文件。选择画布尺寸、边距、底色、黑边和格式，再选导出文件夹。导出会新建带「-相框」后缀的正方形 JPEG 或 PNG，重名自动编号。临时列表不会写入图库。
5. 侧栏「设置」可手动检查 GitHub 更新。只识别带有 `PhotoDesk-Android.apk` 的正式版 `android-vX.Y.Z`，通过浏览器打开发布页。应用不自动下载安装。

## 照片与回收站

- JPEG、PNG、WebP、HEIC、HEIF 走设备解码。富士 RAF 读取相机内嵌 JPEG，显示的分辨率和导出质量受内嵌图限制。DNG、ARW、NEF、NRW、CR2、CR3、ORF、RW2、PEF 能否显示取决于系统解码器和文件提供程序。应用不显影 RAW。相机与镜头信息可能不全。
- 可选择手机、存储卡和文件提供程序公开的目录。NAS 需要第三方文件提供程序能在 Android 系统选择器中显示共享文件夹，并支持持久授权。安卓端暂不直接连接 SMB，不能填写 UNC 路径。授权失效后请重新选取目录。相同文件夹建议只导入一次，避免目录重叠。
- 回收会实际移动照片到所选根目录下的 `.photodesk-trash` 子目录。存储服务不支持移动、文件版本无法核实或没有写权限时操作失败，程序不会用复制后删除来替代移动。恢复时有同名文件会跳过。恢复和永久删除前会校验内容。
- **彻底删除、清空回收站会实际删除文件，应用无法撤销。** 首次试用请用副本。卸载或清除应用数据会丢失评分、授权和回收记录，外部目录里的文件仍在。请先恢复回收站内的照片。丢失记录后可用支持显示隐藏文件的文件管理器在原目录下找回。
- 只有点击检查更新或打开发布页会连接 GitHub。通过第三方文件提供程序读写网络目录时，由该程序管理网络连接和凭据。

## 构建

在仓库根目录使用 Bash、JDK 17 和 Android SDK，安装 `platforms;android-35`、`build-tools;35.0.1` 和 `platform-tools`。设置 `JAVA_HOME` 与 `ANDROID_HOME`，执行 `android/build.sh`。生成文件为 `dist/PhotoDesk-Android.apk`。脚本把共享网页控制器与 Android 触屏层打进应用，运行时不需要服务器或样片。

默认自动生成本机测试证书 `~/.android/photo-desk-local.p12`。保留这把密钥以便测试版覆盖安装。对外发布请用专用密钥，通过环境变量 `PHOTO_DESK_KEYSTORE` 和 `PHOTO_DESK_KEY_PASS` 提供。签名不同的包无法覆盖安装，切换前请注意保留原文件。

## 验证

- `ANDROID_SERIAL=emulator-5554 android/tests/run.sh` 使用指定模拟器，在独立的测试包和私有目录内创建 JPEG、合成 RAF、损坏文件，检查扫描、缩略图、SQLite 重启、移动与撤销、重名恢复、相框像素和清空保护。不会打开个人图库。
- 安装 Playwright 与 Chrome 后执行下列命令，验证 APK 内实际打包的网页资源。测试使用模拟消息通道和项目样片，覆盖 320–720 像素窗口、滑动、长按、筛选、取消回收、设置及相框队列。

```bash
out=$(mktemp -d)
unzip -q dist/PhotoDesk-Android.apk 'assets/*' -d "$out"
node android/tests/touch.cjs "$out/assets"
```

发布前还应在目标手机上用真实 RAF 的副本验证方向、颜色和高分辨率导出，并在目标 NAS 的临时目录中确认提供程序的移动与恢复行为。
