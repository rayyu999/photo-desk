# Photo Desk v0.2 · 统一回收站与 NAS SMB 实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**目标**　让用户通过 Windows 文件夹选择器导入本机和群晖 SMB 照片，并在 Photo Desk 内复核、恢复或彻底删除。

**架构**　先完成本机回收站和旧库升级，再接入网络路径、后台扫描与本地缓存。桌面界面只提交照片 ID、版本和批次令牌。原生层从 SQLite 重建操作目标，执行前写日志，核对结果后提交状态。

**技术栈**　Windows 11 x64、.NET 10、WPF、WebView2、WIC、SQLite、Windows 文件 API。沿用现有测试程序和 PowerShell 构建脚本。

**规格**　[已确认的 NAS 导入与软件回收站设计](../specs/2026-12-13-nas-smb-recycle-bin-design.md)。起点为 `9e98506`，兼容 v0.1.0 的图库。

## 全局约束

- 本机固定盘、可移动盘、SMB2/SMB3。单次目标 2,000 张以内，静态 JPEG、JPG、PNG。沿用中文浅色界面及系统文件夹对话框。
- 只使用 Windows 会话已有凭据。测试地址由调用方临时传入，不写入版本库、公开截图或测试报告。
- 所有测试使用临时数据库及样片副本。网络测试只操作指定测试根下新建且带随机标识的子目录，禁止递归清空测试根或扫描相邻目录。
- Delete 仅标记。复核后移入各自根目录的 `.photodesk-trash`。彻底删除只能针对软件回收站内已核对的文件，必须再次确认。无自动清空、无失败后直接删除、无启动重试。
- 不改动 v0.1.0 Release，不迁移 Windows 回收站。功能验证通过前不发布 NAS 版本。

## 重点复核

1. v0.1 的 64 位身份升级时，同一文件保留评分，同路径换图不能继承旧标记。见任务 1、5。
2. 同一原路径后来出现新照片，恢复不能覆盖，清空旧条目不能影响新照片。见任务 2。
3. 确认后文件被替换，或回收目录被换成链接，原文件与链接目标都不得被误删。见任务 2、4。
4. SMB 断开、权限拒绝、日志未提交时不能把未知状态当作文件不存在。见任务 3、7。
5. 大图解码尚未完成时清空回收站，迟到的结果不能重新写入已清除的缓存。见任务 6。

---

## 执行环境

在 Windows 本地临时工作目录中用 PowerShell 和 .NET 10 SDK 运行命令。源码位于 WSL 时，将当前的 `app`、`tests`、`design` 和 `build.ps1` 同步到临时工作目录，避免测试构建覆盖现有安装包。始终在原工作区提交代码。浏览器回归需要能加载 Playwright 的 Node.js 和 Chrome。

## 阶段一 · 本机统一回收站

### 任务 1　兼容旧库，分离三个照片状态

**文件**　修改 `app/Photos.cs`、`app/Catalog.cs`、`tests/Desktop/Program.cs`，新增 `tests/Desktop/TrashTests.cs`。

**接口**　沿用 `Ticket(string Id, string Version)`。扩展 `Photo`，添加可缺省的 `bool Trashed`、`string? TrashRoot`、`string? TrashPath`、`string? TrashBatch`、`DateTimeOffset? TrashAt`。增加 `Catalog.RequireTrash(Ticket ticket) -> Photo` 和 `Photo.ReadPath -> string`。

- [ ] 新增 `TrashTests.LegacyCatalog`，在独立临时库写入 v0.1 格式照片、旧 journal 及已回收记录。断言 `!p.Trashed && p.Stars == 5 && p.Marked`，二次打开数据不变。执行 `dotnet run --project tests/Desktop -c Release -- design/photos/p00.jpg`，先观察新字段或迁移测试失败。
- [ ] 用 `PRAGMA table_info(journal)` 判断是否需要补 `detail TEXT`。保留旧日志，对没有 detail 的旧 pending 使用原有挂起行为。按 ID 保留所有照片，只有非回收站项占用 `byPath`。
- [ ] 修改 `Active`、`Snapshot`、`Finish`、`Edit` 和 `Review`。排除已回收项，脱离根目录后仍可凭回收站票据查看和恢复。将 `LocalFile.Verified` 的读取位置改成 `Photo.ReadPath`。原位置再导入的照片取得新 ID。未回收旧照片的编辑和撤销保持可用。
- [ ] 复跑上面的命令，验证 `old.Id != replacement.Id`，关闭并重开后两条记录仍在。提交「兼容旧图库并分离回收站记录」。

### 任务 2　移动、恢复和彻底删除

**文件**　新增 `app/Trash.cs`，修改 `app/Photos.cs`、`app/Catalog.cs`、`tests/Desktop/TrashTests.cs`。

**接口**　消费任务 1 的记录。定义 `TrashPlan(string Action, Photo Before, Photo? After)`，实现 `Trash.Plan(Photo photo, IReadOnlyList<Folder> roots, string batch) -> TrashPlan`、`Trash.Execute(TrashPlan plan) -> void`、`Trash.WriteManifest(IEnumerable<Photo> moved) -> List<Issue>`。恢复和彻底删除只从已有回收站记录构造 `Trash.PlanRestore(Photo photo) -> TrashPlan`、`Trash.PlanPurge(Photo photo) -> TrashPlan`，只有彻底删除时 `After == null`。

- [ ] 新增 `TrashTests.RoundTrip` 和 `TrashTests.RefuseUnsafeTarget`，覆盖父子重叠根、同名不同子目录及中文路径。验证 `moved.TrashRoot == child.Path`、`Hash(moved.TrashPath!) == expected`、`restored.Stars == 4`。再加目标占用、源文件换图、目录链接、假前缀 `.photodesk-trash-old`、非照片和只读失败。运行任务 1 测试命令，确认旧实现不满足断言。
- [ ] 选择包含照片的最长根，批次名用本地时间 `yyyyMMdd-HHmmss` 和四位随机十六进制。按根独占创建新批次，保留相对路径，尽力设置隐藏属性。重新计算回收路径并核对目录边界、父链、最终路径、文件身份和版本。拒绝越界、重解析点及跨卷操作。
- [ ] 同一已验证文件句柄执行改名或删除，不接受前端路径。按 [Windows 文件改名规则](https://learn.microsoft.com/en-us/windows/win32/api/winbase/ns-winbase-file_rename_info) 禁止替换目标。恢复可重建父目录。移动或恢复后再次核对身份，保留评分和版本。只在彻底删除分支允许对回收站文件执行删除。
- [ ] 每根仅将成功项写入临时 JSON 后原子替换 `manifest.json`。记录原路径、回收路径、时间、批次、身份与评分。写入失败单列警告。最后一项移出后只清理应用创建的清单与空目录，禁止递归删除未知内容。
- [ ] 运行任务 1 测试命令。要求恢复冲突时两张照片的哈希均不变，彻底删除后 `File.Exists(newOriginal)`，未登记的哨兵文件仍在。提交「实现根目录内可恢复的照片移动及受限删除」。

### 任务 3　中断核对、批次命令和撤销

**文件**　修改 `app/Catalog.cs`、`app/Session.cs`、`app/Program.cs`、`tests/Desktop/Program.cs`、`tests/Desktop/TrashTests.cs`。

**接口**　使用任务 2 的 `TrashPlan`。实现 `Catalog.Begin(TrashPlan plan) -> string`、`Catalog.Complete(string op, Photo? result, string state) -> void`、`Catalog.ReconcileAsync(CancellationToken token) -> Task`。`Session` 的 `recycle`、`emptyBin` 接收 `items: Ticket[]`，`restore`、`purge`、`forgetMissing` 接收 `item: Ticket`，`undoBatch` 接收 `token: string`。结果消息 `binResult` 含 `action`、`count`、`issues` 及可选的 `token`，同时刷新两侧的照片记录。

- [ ] 新增 `TrashTests.ReopenPending` 和 `TrashTests.UndoOnce`。构造写入 pending 后、文件移动后、结果提交前的中断。断言重开后 `state == "cancelled"`、`"trashed"`、`"restored"`、`"purged"` 或 `"interrupted"` 与实际文件一致。先运行任务 1 测试命令复现失败。
- [ ] 保留旧的 `recycle` 前端协议和测试入口直到任务 4 切换。每项先完整提交 pending 与目标快照，再在后台执行 I/O，最后在同一 SQLite 事务中更新照片与日志。只有事务提交成功才改内存索引。操作或结果不确定时保留可核对记录，启动时只探测两处位置，不调用移动或删除。
- [ ] 对源、目标分别区分身份匹配、变化、明确不存在和不可访问。共享离线或权限不足时保留数据。仅在根可访问且明确缺失时允许移除记录，移除前再次确认缺失。原路径与回收路径同时存在时不得覆盖或推断恢复成功。
- [ ] 复核和清空都比对完整 ID、版本和去重后的数量。逐项汇报成功和失败。批次令牌仅存于当前 Session，绑定成功项的 ID、版本、批次。整批撤销跳过已恢复、已清理及后来再次回收的项。锁定处理期间的并发修改，结束时总能解锁。
- [ ] 验证 `replayedOperations == 0`、过期令牌拒绝、混合成功批次只撤销成功部分、脱离根仍可恢复。复跑任务 1 测试命令并提交「按操作日志核对中断并支持会话撤销」。

### 任务 4　桌面回收站和本机回归

**文件**　修改 `app/Session.cs`、`app/Catalog.cs`、`app/ui/desktop.js`、`app/ui/desktop.css`、`app/Assets.cs`、`tests/Desktop/DesktopSmoke.cs`、`tests/Desktop/Program.cs`、`build.ps1`，移除 `app/RecycleBin.cs`。

**接口**　沿用 `data-view="trash"` 表示「待删除」，新建 `data-view="bin"` 表示「回收站」。使用任务 3 命令，原生响应传回计数、错误清单与本次会话的撤销令牌。

- [ ] 在 120 张副本桌面回归中增加 `await Wait("q('[data-view=bin]')")`、单张恢复、整批撤销、单张彻底删除和清空取消。先运行 `.\build.ps1 -Test` 验证缺少入口。
- [ ] 分开图库、待删除和回收站计数。回收站支持网格、大图、胶片条、回收时间和位置。禁用数字键、Delete、自动前进。空状态显示「回收站是空的」。缺失条目仅允许移除记录。
- [ ] 切换界面到 `binResult`，移除旧协议及 `-RecycleCopy`。移入确认说明 `.photodesk-trash` 位置，完成提示提供一键撤销。单张删除和清空均列出文件与总数，显示「永久删除，不进入 Windows 回收站，无法恢复」，默认聚焦取消。测试 `document.activeElement.id === 'cancel'`、切换视图和 Esc 后不触发删除。
- [ ] 替换 Windows Shell 路径及旧测试。保持历史回收记录不迁移。模拟确认后换图、部分失败、取消及重开，验证数据库和原文件哈希。运行 `.\build.ps1 -Test`、`node --check app/ui/desktop.js`、`node tests/preview.cjs`，全部通过后提交「接入软件回收站与恢复、清空界面」。

## 阶段二 · 群晖 SMB 与本地预览

### 任务 5　路径、身份和增量扫描

**文件**　修改 `app/Photos.cs`、`app/Catalog.cs`、`app/Session.cs`、`app/ui/desktop.js`、`app/ui/desktop.css`，新增 `tests/Desktop/NetworkTests.cs`，由 `tests/Desktop/Program.cs` 调用。

**接口**　实现 `LocalFile.NormalizeRoot(string path) -> string`、`LocalFile.IsNetwork(string path) -> bool`、`LocalFile.SkipDirectory(string name) -> bool`。保留 `Scan.Run(Folder, IReadOnlyDictionary<string, Photo>, Func<List<Found>, Task>, CancellationToken)`。

- [ ] 新增 `NetworkTests.RootAliases` 和 `NetworkTests.BoundedScan`，覆盖 UNC、模拟映射盘、嵌套路径、无效设备路径、链接和大小写。断言 `NormalizeRoot(mapped) == unc`、`peakReads <= 4`、`!scan.Seen.Contains(skippedPhoto)`。用任务 1 命令确认当前 UNC 拒绝行为。
- [ ] 先拒绝相对路径、设备前缀和任一级回收目录。用 [WNetGetConnection](https://learn.microsoft.com/en-us/windows/win32/api/winnetwk/nf-winnetwk-wnetgetconnectionw) 将映射盘换成 UNC 后统一去重。核对句柄最终路径时兼容盘符、UNC 及 Windows 返回的扩展前缀，无法确认时安全跳过。网络目录显示「NAS」和完整 UNC。连接失败提示「请检查 NAS 连接」，拒绝访问时提示「请先在资源管理器中打开该共享并记住凭据」。
- [ ] 优先使用卷号与 [128 位文件 ID](https://learn.microsoft.com/en-us/windows/win32/api/winbase/ns-winbase-file_id_info)，其次使用原 64 位索引，最后用大小、修改时间和首尾各 64 KiB 的 SHA-256 生成 `h:` 指纹。指纹读取后还原流位置。对 v0.1 旧值用同句柄旧算法先比对，匹配才迁移。断言升级后 `Stars == 5 && Marked`，同路径替换后 `Stars == 0 && !Marked`，同一身份修改内容后 `Stars == 5 && !Marked && Version != old.Version`。
- [ ] 扫描跳过 `$Recycle.Bin`、`@eaDir`、`#recycle`、`#snapshot`、`@Recycle` 和 `.photodesk-trash`。本机单路，网络最多四路，单一汇总者更新 Seen、错误计数与批次。首批 12 张优先，其后 100 毫秒或 200 项回传。用户选片后保持顺序。中止时不对未扫描区域执行缺失判定。
- [ ] 目录探测、读图和身份核对放后台，SQLite 写入串行。验证离线保留评分和标记、F5 恢复、只读根可评分、停止扫描和重新排序。运行 `.\build.ps1 -Test` 后提交「支持 UNC、映射盘及有界 SMB 扫描」。

### 任务 6　持久预览缓存

**文件**　新增 `app/PreviewCache.cs`、`tests/Desktop/PreviewCacheTests.cs`，修改 `app/Assets.cs`、`app/Program.cs`、`app/Session.cs`、`tests/Desktop/Program.cs`。

**接口**　`PreviewCache(string home, long budget = 1L << 30)`，提供 `ReadAsync(Photo p, int edge) -> Task<byte[]?>`、`WriteAsync(Photo p, int edge, byte[] data) -> Task`、`RemoveAsync(string id) -> Task`。

- [ ] 新增 `PreviewCacheTests.RestartAndEvict` 和 `PreviewCacheTests.DelayedDecode`，覆盖两种边长、重启、版本变化、损坏缓存、目录不可写和小预算淘汰。命中时断言 `decodeCalls == 0`。写一个延迟解码测试，删除后断言 `await cache.ReadAsync(p,512) == null`。先运行任务 1 命令观察失败。
- [ ] 保留 48 MiB 内存缓存及并发请求合并。磁盘缓存目录为 `%LOCALAPPDATA%\PhotoDesk\cache`，键由 ID、版本、512 或 3072 边长及扩展名构成，原子写入。命中后不打开原图。缓存不可写时仍可预览。
- [ ] 启动后台统计并按最久未修改淘汰，运行时超过 1 GiB 立即淘汰。恢复复用旧版本。彻底删除或移除记录时清理两层缓存，阻止迟到解码重新填充，并使 WebView2 不另存不可控的预览副本。
- [ ] 复跑 `.\build.ps1 -Test`。验证 `cacheBytes <= budget`、预览一致、误删保护及离线标记。提交「增加限额预览缓存和删除失效处理」。

### 任务 7　群晖验证与交付

**文件**　修改 `build.ps1`、`tests/Desktop/Program.cs`、`tests/Desktop/NetworkTests.cs`、`app/PhotoDesk.csproj`、`README.md`、`CONTEXT.md`、`docs/desktop/verification.md`。

**接口**　构建脚本增加可选 `-NasTestRoot`、`-MappedTestRoot`，仅显式传入时执行网络测试。普通 `-Test` 不访问 NAS。

- [ ] 在联网前运行 `.\build.ps1 -Test`，验证无参数不触发网络写入。网络测试先确认路径、正常目录、可读写，并在随机子目录放唯一哨兵。只清理测试程序登记的文件与空目录，哨兵不匹配时停止。
- [ ] 对指定测试目录运行 `.\build.ps1 -Test -NasTestRoot $env:PHOTO_DESK_TEST_ROOT`。通过 `NetworkTests.LiveShare` 用独立 SQLite 和副本验证递归与非递归导入、重启保留评分、1,000 张冷扫描、热浏览、首次大图、扫描中评分及取消、系统目录排除、跨根混合回收、恢复冲突、单删和清空，比较原始哈希与回执。可用映射盘时加 `-MappedTestRoot` 验证同根去重。
- [ ] 通过隔离测试目录暂时改名和故障注入验证失联、拒写、磁盘满和中断，不改用户网络配置或 NAS 权限。重开应用并在共享重连后复核原身份、评分和标记，分别记录真实重连与模拟结果。若证实群晖 ID 不稳定，对网络根选用指纹并重跑评分与换图测试。
- [ ] 回归 `.\build.ps1 -Scale`、`node tests/preview.cjs`、`git diff --check`。用独立图库启动单文件包，确认不会打开用户真实图库。更新版本为 0.2.0，文档列明缓存位置、回收目录、恢复方式、永久删除警示及群晖索引排除建议。
- [ ] 记录系统环境、采样规模、时间、缓存规模、失败和未测项，去掉真实 UNC 和账号。确认测试目录清理后提交「验证群晖流程并更新 v0.2 使用说明」。保留 v0.1.0，新的 Release 单独处理。
