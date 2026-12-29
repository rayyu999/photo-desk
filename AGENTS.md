# Photo Desk

这是本地图片管理器的独立工作区。先读 [项目上下文](CONTEXT.md) 了解历次反馈、当前进度和仍待确定的选择，再按任务查阅 [初版方案](docs/superpowers/specs/2026-12-12-photo-desk-design.md) 和 [可操作原型](design/index.html)。

- 用户明确要求导入目录、照片打分和删除，重视响应速度和界面品质。界面用中文，沿用浅色黑白灰、简洁可折叠侧栏和原色照片。
- 项目同时维护 Windows、macOS、Android 三端原生应用与浏览器离线原型，共享 `design/` 与 `app/ui/` 前端资源；离线原型仅使用样片和模拟数据。
- 预览和测试使用样片或一次性副本，保护用户原图（涉及原图写入时须无损、自校验、原子替换并支持撤销回滚）。原始侧栏参考截图仅供本地设计参考。
- 器材微缩图标（[gear-art.js](design/gear-art.js)）统一采用 `192×144` 透明底 Retina WebP 与冷中性黑白银灰 3D 工业渲染风；单品牌专有机身使用官方品牌矢量字标并对照实机比例与中轴精准对齐，多品牌通用图标保持简洁无字标。

## 构建、校验与发版规范

- **优先使用 GitHub Actions 远程编译与发版**（[ci.yml](.github/workflows/ci.yml)、[release.yml](.github/workflows/release.yml)），不要在本机交叉编译 Windows、从旧安装包提取 `Wizard.exe` 或手动上传大体积发布资产。
- **日常验证**：改动推送到 `main` 或发起 PR 后，由 `ci.yml` 自动并行验证前端资源、`windows-latest` 原生编译 + 全量单测 + WebView2 / NSIS 安装测试、`macos-26` arm64 构建 + `--self-test` / `--smoke-test`，以及 Android APK 编译。本机开发可按需先跑 `node --check` 或 `./mac/build.sh` 快速自测。
- **标准发版流程**（仅在用户明确要求发版时执行，绝不覆盖既有 Release）：
  1. 同步更新三端版本号与文档链接：[app/PhotoDesk.csproj](app/PhotoDesk.csproj)（`<Version>`）、[mac/Info.plist](mac/Info.plist)（`CFBundleShortVersionString` 与 `CFBundleVersion`）、[android/AndroidManifest.xml](android/AndroidManifest.xml)（`versionName` 与递增 `versionCode`）、[README.md](README.md)、[android/README.md](android/README.md) 与 [CONTEXT.md](CONTEXT.md)。
  2. 提交推送 `main` 并确认 `ci.yml` 通过；随后打带注释的语义化标签并推送（`git tag -a vX.Y.Z -m "Photo Desk vX.Y.Z" && git push origin vX.Y.Z`）。
  3. `release.yml` 自动校验三端版本号与标签一致、并行构建三端安装包、汇总 `SHA256SUMS.txt` 并创建 GitHub Release（含 `-` 后缀自动标为 Pre-release，正式版自动设为 Latest）。发版前也可通过 `gh workflow run release.yml -f publish=false` 演练出包而不发布。
- **签名与密钥安全**：Android 正式发布签名由仓库 Secrets（`ANDROID_KEYSTORE_B64`、`ANDROID_KEYSTORE_PASS`）在云端完成，流水线强制比对证书 SHA-256 为 `b94b957d571204560cc55315bd62dbc9f655dbdf7433d3d4f96f4cce6f329baa` 以确保旧版直接覆盖升级；绝不把证书或密码写入仓库、日志或对话输出。
