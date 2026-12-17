# 照片标签与按标签筛选 · 页面交互与视觉规格

给单张和批量照片添加、移除标签，并按标签筛选。标签与评分一样只写入本地图库数据库，不写入原图、EXIF 或 XMP。沿用现有的编辑、撤销、文件校验与筛选通道，不新增侧栏分类，不做嵌套、颜色、智能标签、云同步、重命名、合并和全库移除。

原生层已按本规格的数据契约实现（`app/Photos.cs` 的 `PhotoTags`、`app/Catalog.cs`、`app/Session.cs`、`android/src/io/github/rayyu999/photodesk/Library.java`、`SystemAlbum.java`，回归见 `tests/Desktop/TagTests.cs` 与 `android/tests/Smoke.java`）。本文只规定页面层：共享的 `design/tags.js`、设计稿与原生控制器的接入点、触控适配和验收场景。

## 1. 数据形状与编辑协议

**照片字段**　每张照片带 `tags: string[]`，始终存在，没有标签时为空数组。顺序为添加顺序。Windows 在库里存成换行连接的字符串，序列化为数组；Android 直接存数组。

**规范化**　原生是信任边界，负责：空白（含全角空格）折叠为单个空格并去首尾；空标签报错「标签不能为空」；超过 32 个 UTF-16 码元报错「标签不能超过 32 个字」；含控制字符报错「标签包含无效字符」；大小写不敏感去重并保留先出现者；超过 30 个报错「每张照片最多 30 个标签」。

页面层在 `design/tags.js` 里用同一套规则先算一遍，再交给原生复核。页面层多做两件事：

- **拆分**：输入里的 `,`、`，`、`、`、`;`、`；` 和换行是分隔符，一次输入可添加多个标签。原生不拆分，页面保证每个标签内部不含这些字符。
- **全角半角**：每段先做 NFKC 规范化再判重。全角字母数字归一为半角。原生不做这一步，筛选匹配按下面的键比较，不依赖字形。

**比较键**　`key(tag) = tag.toLowerCase()`。用于判重、筛选和计数。一张照片里不会同时有「Street」和「street」（原生去重），但不同照片可以。筛选列表把同键的写法合并成一项，显示张数最多的写法，并列时取先出现的。

**长度与数量**　单标签最长 32（按 `String.length`，与原生的 UTF-16 计数一致，一个表情符号算 2）；每张最多 30 个。页面在输入时提示，不等原生报错。

**允许字符**　除控制字符外任意字符。页面在拆分后去掉 U+0000–U+001F 与 U+007F；去掉后为空则按空输入处理。不处理 `#` 前缀。

**编辑消息**　复用现有 `edit`，不新增 action。每项是 `{id, version, tags: string[]}`，`tags` 是该照片替换后的完整列表；评分项 `stars` 省略。单张走扁平对象，批量走 `items` 数组，都带 `editId`。评分编辑不变，仍只带 `stars`。两者互不影响，清空标签保留评分，改评分保留标签。

**结果与失败**　成功收到 `editResult {editId}`。失败收到 `editResult {editId, error, photos | photo}`，走现有 `editResult()` 回滚：用原生返回的当前照片覆盖本地状态，撤销项标记失败或移除，弹出「操作未完成」。标签弹窗打开时先收起它，再弹这个提示，避免两层弹窗。

**持久化**　与评分一致：同一文件重新扫描保留标签；内容修改、版本变化时保留标签；文件被替换时清空。

## 2. 信息面板

「标签」区块放在「文件」之后、「拍摄位置」之前。

```html
<h4>标签</h4>
<div class="tagList" id="tagList">
  <span class="tagChip">
    <button class="tagName" data-tag="旅行" aria-pressed="false" title="只看带「旅行」的照片">旅行</button>
    <button class="tagRemove" data-tag="旅行" aria-label="移除标签 旅行"><svg class="ico"><use href="#close"/></svg></button>
  </span>
  <button class="tagAdd" id="tagAdd" aria-haspopup="dialog" aria-controls="tagDialog">添加标签</button>
</div>
<p class="tagEmpty" id="tagEmpty">还没有标签</p>
```

- **展示**：按添加顺序排列，自动换行。标签名过长时在芯片内省略，完整名称在 `title`。
- **点击名称**：跳到该标签的筛选，行为与点击 `gearCard` 相同——设 `tagFilter` 为该键，再点一次取消。窄屏和触控下点击后收起信息面板。`aria-pressed` 表示当前是否为筛选中的标签。
- **移除**：点 × 立即移除该标签并提示可撤销。
- **添加**：始终显示「添加标签」按钮，打开标签弹窗。没有标签时另显示「还没有标签」。
- **回收站**：只读。显示标签，名称与 × 都禁用，不显示「添加标签」。这与回收站内 `gearCard` 禁用的做法一致。
- **多选时**：信息面板仍显示当前照片，标签区块只作用于当前这一张；批量操作走第 3 节的入口。

## 3. 标签弹窗与批量打标

单张和批量共用一个 `<dialog id="tagDialog">`，在 `design/tags.js` 里挂载，桌面与 Android 共用。

```html
<dialog id="tagDialog" aria-labelledby="tagTitle">
  <h3 id="tagTitle">标签<button class="iconbtn" id="tagClose" aria-label="关闭">…</button></h3>
  <p class="note" id="tagScope" hidden>已选 12 张照片</p>
  <input id="tagInput" type="text" placeholder="请输入标签" autocomplete="off"
         aria-describedby="tagHint" aria-controls="tagSuggest">
  <p id="tagHint" role="status"></p>
  <div id="tagSuggest" class="tagSuggest" role="listbox" aria-multiselectable="true" aria-label="已有标签"></div>
  <div class="dialogActions"><button id="tagDone" class="primary">完成</button></div>
</dialog>
```

- **标题**：单张为「标签」；多选为「标签 · 已选 N 张」。
- **输入**：回车添加输入框里的标签并清空输入。输入法组字中的回车不触发（`isComposing`）。输入时按子串收窄建议列表，大小写不敏感。
- **建议列表**：列出图库里所有标签，并上当前目标照片上已有的标签。按张数降序，再按中文排序规则。每行是 `role="option"` 的按钮，带张数。
  - 目标照片全部带有该标签：`aria-selected="true"`，点击从全部移除。
  - 部分带有：`aria-selected="false"`，行尾标「部分」，点击加到全部。
  - 都没有：点击加到全部。
- **即时生效**：每次添加或移除立即提交一次编辑并提示可撤销，弹窗不关闭。「完成」、Esc、点遮罩只收起。没有「取消」，因为每步都能撤销。
- **批量移除**：就是切换列表里已选中的标签。
- **离线混选**：选区里有任何离线照片时整批拒绝，提示沿用评分的「选区中有离线照片，请先取消选中或重新连接」。
- **全部离线**：入口置为 `aria-disabled`，与「去修图」一致。

**入口**

- **桌面**：`.viewTools` 里、「去修图」按钮之前新增图标按钮 `#tagCurrent`（细线标签图标，`title="标签 · T"`）。选中一张或多张都可用；回收站和无照片时隐藏。底栏不改，320 像素多选底栏的现有布局不受影响。
- **Android**：`touch.js` 把 `#tagCurrent` 移到 `.action` 里「移入回收站」之前，触控尺寸，与移动 `#review` 的做法相同。宽屏显示「标签」文字，窄于 490 像素只留图标。
- **信息面板**：「添加标签」按钮，单张使用。

## 4. 筛选入口

**方案：工具栏第三个下拉「标签」，全局叠加，不新增侧栏项。**

理由：v0.12 已把侧栏收敛成单个「设备与镜头」，逐个标签铺进侧栏会退回那种杂乱。标签又不像设备那样只在一个分类里用，它应当和评分筛选一样在任何视图里叠加。放在 `.tools` 里直接复用 `.picker` 与 `appearance:base-select` 的全部样式和键盘行为；Android 的「筛选与排序」弹层本来就搬走整个 `#tools`，标签筛选自动出现在弹层里。

```html
<label class="picker" id="tagFilterBox" hidden><svg class="ico"><use href="#tag"/></svg>
  <select id="tagFilter" aria-label="按标签筛选" title="按标签筛选">
    <option value="">全部标签</option>
    <option value="旅行">旅行 · 12 张</option>
  </select>
  <svg class="ico drop"><use href="#down"/></svg>
</label>
```

- **单选**：一次只选一个标签。需要收窄时与评分、设备镜头、文件夹叠加。
- **计数**：每个选项的张数是「在当前范围里选它之后还剩几张」。当前范围包含相册、文件夹、地图地点集合、评分筛选和设备镜头筛选，不含标签筛选本身。
- **显示与隐藏**：图库没有任何标签时隐藏；回收站内隐藏，与评分筛选一致。筛选中的标签在全库消失时自动回到「全部标签」。
- **叠加**：在全部照片、未评分、四星及以上、设备与镜头、照片地图集合、文件夹、系统相册里都生效，与其他筛选是「且」的关系。
- **排序**：列表按张数降序，再按中文排序规则。筛选中的标签排在最前。
- **宽度**：下拉宽度跟随内容，上限 `min(220px, 34vw)`，超出省略。1061–1220 像素的工具栏较满，`h1` 按现有规则省略。
- **重置**：选「全部标签」。`go()` 切页时清空标签筛选，不持久。
- **空结果**：`#empty` 里的按钮改为并列显示所有生效的清除项，顺序为「清除评分筛选」「清除设备/镜头筛选」「清除标签筛选」（`#clearTags`），都不生效时才显示「返回全部照片」或导入按钮。现有 `#clearFilter`、`#clearGear` 的 id 和行为不变。
- **搜索**：选片工作区没有文本搜索，无须叠加。下拉展开时输入首字母按现有 `base-select` 行为定位。

## 5. 视图中的标签

网格卡片、胶片条、底栏都不显示标签，评分与文件名的单行布局和 `aria-label` 不变。唯一的提示是卡片的悬停 `title`：在现有路径与状态后追加「 · 标签：旅行、风景」，超过 3 个写「旅行、风景、夜景 等 5 个」。

## 6. 键盘与触控

- **T**：打开标签弹窗，作用于当前选区。回收站不可用。不影响 0–5、Delete、空格、方向键、I、E。
- **弹窗打开时**：所有照片快捷键停用，Ctrl+Z 留给输入框做文字撤销。Esc 只收起弹窗。
- **弹窗内**：上下键在输入框与建议行之间移动焦点，回车触发当前行，输入框回车添加。
- **Esc 优先级**：标签弹窗 → 现有弹窗 → 设备镜头下拉 → 侧栏 → 多选 → 信息面板 → 大图 → 地图。
- **Android**：弹窗贴底，样式与 `#touchSheet` 相同，点遮罩收起。建议行不小于 48 像素，输入框字号 16 像素且可选择文字。系统返回键按 `photoDeskBack` 现有分支收起弹窗。
- **筛选**：标签下拉随 `#tools` 进入「筛选与排序」弹层；筛选生效时「筛选」按钮同样加粗。

## 7. 状态与边界

| 情况 | 行为 |
|---|---|
| 没有任何标签 | 信息面板显示「还没有标签」和添加按钮；工具栏标签下拉隐藏 |
| 输入为空或只有空白 | 不发送编辑，清空输入 |
| 标签已存在 | 不发送编辑，清空输入；建议行显示为已选 |
| 超过 32 个字 | 不发送；提示「标签不能超过 32 个字」，输入框标 `aria-invalid` |
| 超过 30 个 | 不发送；提示「每张照片最多 30 个标签」 |
| 含逗号或换行 | 拆成多个标签分别添加；其中任何一个不合法则整批不发送并提示 |
| 扫描进行中 | 允许，与评分一致 |
| 正在核对回收站或刷新 | 拒绝，提示「正在核对回收站，请稍后」 |
| 离线照片 | 单张与混选都拒绝，提示沿用评分 |
| 回收站 | 只读 |
| 写入失败 | 原生报错 → 现有回滚与「操作未完成」提示，先收起标签弹窗 |
| 文件被替换 | 原生拒绝（版本不符）→ 同上；撤销时提示「照片已变化或离线，无法撤销」 |
| 撤销 | 每次添加或移除是一条历史记录，Ctrl+Z 或提示条上的「撤销」按顺序恢复，并恢复当时的选区、筛选和视图 |

## 8. 视觉与可访问性

只用 `desk.css` 现有灰度变量，不新增颜色。

| 元素 | 复用 | 新增 |
|---|---|---|
| 工具栏下拉 | `.picker`、`select`、`base-select` 样式 | `#tagFilterBox` 的宽度上限 |
| 标签芯片 | `gearCard` 的边框、悬停、`[aria-pressed=true]` 状态 | `.tagList`、`.tagChip`、`.tagName`、`.tagRemove`、`.tagAdd`、`.tagEmpty` |
| 弹窗 | `dialog`、`dialog h3`、`.dialogActions`、`.primary`、`p.note`、`.iconbtn` | `#tagDialog` 宽度、`.tagSuggest`、`.tagOpt`、`#tagInput`、`#tagHint` |
| 图标 | 现有 `close`、`check`、`filter`、`down` | `<symbol id="tag">` 细线标签图标，线宽与现有图标一致 |

- **芯片**：高 28 像素（触控 44 像素），边框 `var(--line)`，圆角 `var(--r-sm)`，文字 `var(--sub)`；悬停 `var(--hover)`；筛选中为 `var(--active-bg)` 加 `var(--pressed)`。× 用 `var(--muted-icon)`，悬停 `var(--text)`。
- **对比度**：文字只用 `var(--sub)`、`var(--faint)`、`var(--pressed)`，在白底上都不低于 4.5:1。`var(--muted-icon)` 只用于图标。
- **焦点**：沿用全局 `:focus-visible`。芯片内两个按钮各自可聚焦，焦点框不被裁切。
- **角色**：下拉是带 `aria-label` 的 `select`；名称按钮用 `aria-pressed`；弹窗用 `aria-labelledby`；建议列表用 `listbox` / `option` / `aria-selected`，与 `gearMenu` 的写法一致；提示行用 `role="status"`。
- **新增样式位置**：共用样式写 `design/desk.css`，触控尺寸写 `android/web/touch.css`。

## 9. 集成点

**新增共享文件**

- `design/tags.js`：规范化、拆分、比较键、计数，以及 `PhotoTags.mountDialog(host, handlers)`。样式与 `gear.js` 的 `mountBar` 同样由两端共用。
- `design/index.html`：`<symbol id="tag">`、`#tagFilterBox`、`#tagCurrent`、`<dialog id="tagDialog">`、`<script src="tags.js">`。
- `design/desk.css`：第 8 节的新增类。

**离线原型**　`design/desk.js`：`sample()` 预置标签；`results()` 加标签条件；`go()` 清空；`outline()` 重建下拉；`info()` 加标签区块；`change()` 扩展为可改 `tags` 并入撤销历史；`undo()`、`#empty` 按钮、键盘、弹窗接入。

**原生控制器**　`app/ui/desktop.js`：`results()`、`go()`、`header()`、`info()`、`draw()` 的空状态、`submitRating()` 泛化为可带 `tags` 的 `submitEdit()`、`mergePhoto()`、`editResult()`、`undo()`、`validEntry()`、键盘与 `photoDeskBack`。

**原生层**（已实现，不需改动）　`app/Photos.cs`、`app/Catalog.cs`、`app/Session.cs`、`Library.java`、`SystemAlbum.java`。

**打包**　`app/PhotoDesk.csproj` 的 `EmbeddedResource` 加 `../design/tags.js`；`android/build.sh` 的复制清单加 `tags.js`（`index.html` 由 `design/index.html` 生成，标签脚本行在替换行之前，会被保留）。

**触控**　`android/web/touch.js`：移动 `#tagCurrent`、返回键分支、`sync()` 的筛选高亮。`android/web/touch.css`：弹窗贴底、行高、输入框字号。

**测试**　`tests/preview.cjs`、`android/tests/touch.cjs`；原生已有 `tests/Desktop/TagTests.cs`、`android/tests/Smoke.java`。

## 10. 验收场景

1. **单张添加**：全部照片，选中第一张，按 T，输入「旅行」回车。信息面板出现「旅行」，提示条有「撤销」，图库张数不变。
2. **拆分与去重**：同一张再输入「风景，夜景, 旅行 」回车。得到「风景」「夜景」，「旅行」不重复；尾部空格被去掉。
3. **超长与超量**：输入 33 个字，提示「标签不能超过 32 个字」，不发送。添加到 30 个后再加，提示「每张照片最多 30 个标签」。
4. **建议与移除**：点建议行里已选的「旅行」，标签被移除；再点一次加回。点信息面板芯片的 ×，标签被移除。两种操作都能 Ctrl+Z 撤销。
5. **信息面板跳转**：点芯片名称，工具栏标签下拉变为该项，张数与标题「N 张」一致；再点一次取消。窄屏下信息面板自动收起。
6. **批量**：Ctrl+A 后按 T，标题为「标签 · 已选 24 张」。添加「人像」，全部 24 张都带上。列表里「人像」变为已选，点它从全部移除。
7. **部分状态**：选 3 张，其中 1 张已有「夜景」。打开弹窗，「夜景」标「部分」；点它，3 张都带上。
8. **筛选叠加**：全部照片下选「旅行」，再选评分「四星及以上」，结果同时满足两者。切到文件夹，标签筛选被清空，评分筛选也回到全部。
9. **计数**：在文件夹里打开下拉，各项张数是该文件夹内的张数，不是全库张数。
10. **空结果**：评分筛选与标签筛选同时生效且无结果，空状态并列显示「清除评分筛选」和「清除标签筛选」，点后者恢复标签筛选前的结果。
11. **设备镜头叠加**：进入「设备与镜头」选一个机身，再选标签，两者同时生效，顶部筛选栏与标签下拉都显示为已选。
12. **撤销顺序**：评分 → 标签 → 标签，Ctrl+Z 三次，依次恢复，评分和标签互不影响。
13. **回收站**：回收站里信息面板显示标签但不可点，没有「添加标签」，按 T 无反应，工具栏没有标签下拉。
14. **窄屏**：320 像素宽，多选状态下底栏不被裁切，标题仍可见；工具栏标签下拉不撑破工具栏。
15. **Android**：360×720，长按进入多选，底栏有「标签」按钮；弹窗贴底，点遮罩收起；返回键收起弹窗而不退出工作区；「筛选与排序」弹层里有标签下拉。

## 取舍

- **不做全库重命名、合并和移除。** 它们需要全库批量写、冲突处理和专门的撤销，与「最小完整」不符。标签写错时逐张移除即可。
- **标签筛选是单选。** 收窄靠与评分、设备镜头、文件夹叠加。
- **视图里不显示标签。** 只在信息面板和悬停提示里出现。
- **离线混选整批拒绝。** 与批量评分一致，避免半批成功后的撤销歧义。
