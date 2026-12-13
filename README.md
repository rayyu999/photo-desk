# Photo Desk · 本地选片台

**Windows 桌面试用版 v0.2.0**　·　[构建与验证](#构建与验证)　·　[测试记录](docs/desktop/verification.md)　·　[设计说明](docs/superpowers/specs/2026-12-13-nas-smb-recycle-bin-design.md)

在 Windows 11 x64 上双击构建生成的 `dist\PhotoDesk.exe`。单文件版自带 .NET，需要本机 Microsoft Edge WebView2 运行时。试用版未签名，建议先用照片副本试用。v0.2 会升级已有的 v0.1 图库。升级前可先关闭旧版、备份本机图库目录。旧版移入 Windows 回收站的照片仍需在那里找回。

## 导入与选片

1. 按 **Ctrl + I**，在 Windows 文件夹对话框里选择本机固定盘、可移动盘或 SMB 共享目录。群晖可从「网络」进入，也可以输入 `\\NAS\photos` 形式的 UNC 路径或选择已映射的网络盘。程序把盘符换算成 UNC 路径去重。请先用资源管理器确认能打开共享，应用沿用 Windows 当前会话的凭据，不保存账号密码。
2. 默认包含子目录，可取消勾选。支持静态 JPG、JPEG 和 PNG，建议每批 2,000 张以内。导入在原位置建立索引，扫描时可以选片、评分或停止扫描。按 **F5** 刷新。目录失联时保留记录和评分，已有预览仍可查看。恢复连接后按 F5 重新核对。
3. 双击或按**空格**看大图，左右键换片，**1–5** 给星，**0** 清空。开启「评分后前进」可连续选片。按 **I** 看文件信息，**?** 看快捷键。评分只写本机图库，原图和 EXIF 保持不变。
4. 右键点击侧栏目录可解除关联。先处理该目录内的待删除照片。解除关联会保留磁盘文件、本机评分和软件回收站里的条目。

## 待删除、回收和恢复

- **Delete** 只做待删除标记。**Ctrl + Z** 可撤销近期评分和标记。在「待删除」逐张复核，可恢复到图库或点击「移入回收站」查看清单。
- **确认移入回收站会移动真实文件。** 本机和 NAS 照片分别移到各自导入根的 `.photodesk-trash\批次\` 目录，保留相对目录结构。多个根重叠时取最深的根。批次的 `manifest.json` 记录原路径、回收路径、评分等信息，共享上有读取权限的人也能看到。请勿随意移动或修改回收目录。建议在群晖的照片索引服务中排除 `.photodesk-trash`，避免重复收录。
- 可在完成提示中点「撤销」整批恢复，或打开侧栏「回收站」选中一张，点「恢复照片」。恢复会保留评分。原路径已有新文件时会跳过，请先移开占位文件再恢复。离线、权限不足或无法核对的项目会提示原因。只有确认回收文件缺失后才可「移除记录」。
- **「彻底删除」和「清空回收站」在再次确认后永久删除文件，不进入 Windows 回收站，无法通过 Photo Desk 恢复。** 回收站不会自动清空，保留文件仍占用原盘或 NAS 空间。清空前请核对全部路径，特别是来自其他目录和共享的照片。

## 本机数据

`%LOCALAPPDATA%\PhotoDesk\` 下的 `photos.db` 保存目录、文件身份、评分、标记和操作记录。WebView2 配置保存在 `WebView`。即使原图存放在 NAS，`cache` 也会在本机保存 512 像素缩略图及最长边 3,072 像素的大图预览，默认上限 1 GiB。可完全退出程序后清理 `cache` 子目录，之后需访问原图重新生成预览。请保留图库数据库。

## 构建与验证

在 Windows PowerShell 中从项目根目录运行。需要 .NET 10 SDK，首次还原 NuGet 包需要网络。[构建脚本](build.ps1)在 Windows 临时目录中构建，也适用于 WSL 源码工作区。

```powershell
.\build.ps1
.\build.ps1 -Test
.\build.ps1 -Scale
```

- `-Test` 使用临时图库和样片副本，包含 120 张桌面交互回归。发布到构建临时目录后，脚本还会给单文件程序传入 `--smoke-test`，用独立空图库等待 WebView2 页面就绪并自动退出。
- `-Scale` 将本机扫描测试扩大到 1,001 张。上述命令均不访问 NAS。
- 真实共享验证仅在显式传入 `-Test -NasTestRoot` 时运行。仅使用专用、可写的测试目录。可选的 `-MappedTestRoot` 必须是同一目录的现有映射盘路径。以下变量由调用方临时设置。请勿将共享地址或账号写入仓库。

```powershell
.\build.ps1 -Test -NasTestRoot $env:PHOTO_DESK_TEST_ROOT
.\build.ps1 -Test -NasTestRoot $env:PHOTO_DESK_TEST_ROOT -MappedTestRoot $env:PHOTO_DESK_TEST_DRIVE
```

网络测试独占创建一个随机子目录，仅在其中导入、移动和删除登记的副本。测试不会修改权限、映射盘或网络配置。完成后按文件身份和 SHA-256 核对副本，只删除已核对的副本和空目录。失败时可能留下测试子目录，请只检查输出中标出的相对目录，勿清空测试根。

## 设计资料

[离线设计稿](design/index.html)保留模拟导入和删除，刷新即重置。可直接在浏览器打开。运行 `node tests/preview.cjs` 需 Playwright 和 Chrome。

[项目上下文](CONTEXT.md)　·　[初版提案](docs/superpowers/specs/2026-12-12-photo-desk-design.md)　·　[样片来源](design/credits.md)　·　[VS Code 工作区](photo-desk.code-workspace)
