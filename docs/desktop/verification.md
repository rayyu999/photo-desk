# Windows 桌面试用版验证记录

2026-12-13，本机 Windows 11 x64，.NET 10.0.405 SDK，Release 构建。界面使用 WPF 和 WebView2，图像经 WIC 解码，评分写入 Windows SQLite。所有测试都使用独立图库及项目样片副本。

## 已执行

| 范围 | 实测结果 |
| --- | --- |
| 单文件程序 | 直接从工作区启动，空图库显示正常。通过 Windows UI 自动化点击「导入目录」，系统目录选择器打开并取消。 |
| 桌面界面 | 120 张 JPEG 副本、含中文及 & 的目录、嵌套目录。首张选择、虚拟网格滚动到底、缩略图与底栏同步、大图与胶片条一致、信息面板、自动前进和撤销通过。关闭窗口后重新打开 SQLite 验证评分与标记。 |
| 导入 | JPEG 与竖幅 PNG 预览、损坏样片、非图片文件、重复根目录、父子目录重叠、离线后恢复均按预期处理。 |
| 待删保护 | 复核默认焦点为取消。弹窗打开后将一张照片换成同名同内容副本，再确认时，程序识别文件身份变化并跳过。修改时间变化清除旧标记，保留同一文件评分。中断记录重开后没有自动重试。 |
| 系统回收 | 测试在 Shell 回调中主动否决一次，验证副本和标记保留。随后单独提交同一张一次性副本，取得回收站回执，并从系统回收站取回。取回副本和原样片的 SHA-256 一致。 |

[选片网格](grid.png)　·　[大图与胶片条](big.png)　·　[首次启动](empty.png)

## 性能抽测

一次 `build.ps1 -Scale` 运行中，1,001 份同一张 1200 × 800 JPEG 的副本加一个损坏文件和一个文本文件，前 12 张缩略图解码完成用时 608 毫秒，扫描并写库用时 7.296 秒。计时从建立测试数据库前开始，不包含准备副本和启动窗口的时间。测试在第一批中同步生成预览并写入一次评分。数值仅描述这次测试，不能代表大尺寸原片的首屏渲染或稳定性能。

## 尚未验证

- 1 万张 2400 万像素照片、5 万条索引、持续滚动和切片延迟、峰值内存仍需按[原方案](../superpowers/specs/2026-12-12-photo-desk-design.md)实测。界面只创建可见区域附近的节点，当前版本仍把全部照片的轻量信息载入内存。
- 已测试进度回调拒绝，不曾改动用户的系统回收站策略。回收站被管理员禁用、磁盘满、单个文件超过回收站容量、设备意外断开和系统断电尚未实机覆盖。
- 文件版本按卷、文件索引、创建时间、大小及最后写入时间核对。未对每次操作做全文件内容散列。应用只向 Windows 申请回收，没有永久删除的备用路径。相关实现见[回收模块](../../app/RecycleBin.cs)及微软的 [IFileOperation 标志](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-ifileoperation-setoperationflags)、[回收前检查](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-ifileoperationprogresssink-predeleteitem)和[回收后回执](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-ifileoperationprogresssink-postdeleteitem)。
