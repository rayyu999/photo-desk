# Photo Desk · 本地选片台

**Windows 桌面试用版**　·　[构建与验证](#构建与验证)　·　[首次启动](docs/desktop/empty.png)　·　[网格](docs/desktop/grid.png)　·　[大图](docs/desktop/big.png)

从源码使用时，请先按下方说明构建。在 Windows 11 x64 上双击 `dist\PhotoDesk.exe`。单文件版自带 .NET，依赖本机 Microsoft Edge WebView2 运行时。首次打开是空图库，无需账号。试用版未签名，建议先用一批照片副本试用。

1. 按 **Ctrl + I** 选择本机目录，可选择包含子目录。支持静态 JPG、JPEG 和 PNG，保留原图位置。扫描期间可以选片，按 **F5** 再次扫描。右键点击侧栏目录可解除关联，保留磁盘文件和评分。
2. 双击照片或按**空格**看大图。左右键换片，**1–5** 给星，**0** 清空。开启「评分后前进」连续选片。按 **I** 查看文件信息，**?** 查看快捷键。
3. 按 **Delete** 只做待删标记，**Ctrl + Z** 可撤销本次会话的评分、标记或恢复。进入「待删除」后可逐张恢复。**点击「确认移入回收站」会处理真实文件**，之后请从 Windows 回收站找回。目前仅对本机 NTFS 固定磁盘发起回收，离线、已变化或无法核对的文件会跳过。

图库记录位于 `%LOCALAPPDATA%\PhotoDesk\photos.db`，包含路径、文件身份、评分、待删状态与操作记录。WebView2 的本地数据位于同目录下的 `WebView`。评分不写入 EXIF。

![Windows 版网格，使用临时样片副本](docs/desktop/grid.png)

## 构建与验证

在 Windows PowerShell 中从项目根目录运行。构建需要 .NET 10 SDK，首次还原 NuGet 包需要网络。[构建脚本](build.ps1)将源码复制到 Windows 临时目录，适用于源码放在 WSL 的工作区。完成后生成 `dist\PhotoDesk.exe`。

```powershell
.\build.ps1
.\build.ps1 -Test
.\build.ps1 -Scale
.\build.ps1 -RecycleCopy
```

- `-Test` 在临时目录建立测试图库，验证扫描、评分、重开、离线和换图保护，在真实桌面窗口操作 120 张副本。系统目录选择器在此测试中由临时路径代替。
- `-Scale` 在相同测试基础上用 1,001 张 JPEG 副本检查扫描过程。
- `-RecycleCopy` 额外对一次性副本测试 Windows 回收前否决及真实回收，成功后会在回收站中留下一张名称以 `PhotoDesk-` 开头的样片。
- [测试记录与范围](docs/desktop/verification.md)列出本次实测和未覆盖场景。源码见 [Windows 工程](app/PhotoDesk.csproj)、[桌面交互](app/ui/desktop.js)和[测试](tests/Desktop/Program.cs)。

## 设计资料

[离线设计稿](design/index.html)保留了模拟导入和模拟删除，刷新即重置。它与桌面版共享布局和基础样式。原型可直接在浏览器中打开，检查脚本为 `node tests/preview.cjs`，需要 Playwright 和 Chrome。

[项目上下文](CONTEXT.md)　·　[初版提案](docs/superpowers/specs/2026-12-12-photo-desk-design.md)　·　[样片来源](design/credits.md)　·　[VS Code 工作区](photo-desk.code-workspace)
