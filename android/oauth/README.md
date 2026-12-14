# Android 百度网盘授权

当前阶段只使用测试数据。默认 APK 没有授权服务地址和登录回调，不支持真实登录。授权与目录 API 参照[百度网盘官方 SDK](https://github.com/baidu-netdisk/baidu-drive-sdk-go)的目录授权流程。真实应用的回调要求、接口权限和下载域名还需联调确认。

## 申请及配置

1. [百度网盘的接入说明](https://github.com/baidu-netdisk/mcp#使用准备)目前要求企业开发者完成[企业认证](https://pan.baidu.com/union/apply)，再[创建应用](https://pan.baidu.com/union/doc/fl0hhnulu)。不要使用其他应用的身份或公开的体验密钥。申请时说明用途为 Android 选片、用户授权目录内的图片预览和本机导出。应用不会上传、移动或删除网盘文件。
2. 准备开发者控制的 HTTPS 域名，例如 `login.example.org`。在百度后台登记回调 `https://login.example.org/callback`。服务按目录请求 `basic,netdisk`，应用仅实现读取操作。没有返回授权目录时拒绝连接，绝不默认读取根目录。以百度审核核准的能力和授权页实际显示的权限为准。
3. 部署 [baidu.mjs](baidu.mjs)。使用 Node.js 22 或更新版本，通过服务端运行环境注入 `BAIDU_ORIGIN`（例如 `https://login.example.org`，不带尾斜杠）、`BAIDU_APP_KEY` 和 `BAIDU_SECRET_KEY`。在仓库根目录执行 `node android/oauth/baidu.mjs`。服务默认监听 `127.0.0.1:8787`，可用 `PORT` 修改。只在开发者服务器上配置密钥，不要放进 APK、仓库、截图或聊天。
4. HTTPS 反向代理只需转发 `GET /authorize`、`GET /callback` 和 `POST /redeem`，保留 Cookie、查询参数、Content-Type 和 Content-Length。关闭缓存，限制频率，不记录查询串、请求体、响应体或凭据。单进程的短期状态放在内存，重启后未完成的授权需重试。服务无需访问用户照片或部署在群晖。
5. 设置好 Android SDK 后执行 `PHOTO_DESK_BAIDU_ORIGIN=https://login.example.org bash android/build.sh`。换成上一步的实际域名。未设置此变量时构建默认未配置版。已有安装包不会自动启用授权。

## 授权和本地数据

- Android 生成随机校验值，只把它的 SHA-256 摘要带到系统浏览器。授权服务生成独立的随机 state 并绑定浏览器的安全 Cookie，十分钟内有效。登录和目录授权在百度页面完成。
- 回调通过校验后，用户点击「返回 Photo Desk」。回应用的链接只带摘要和两分钟有效的一次性票据。Android 核对本次请求后，向固定 HTTPS 服务提交票据和校验值。服务验证摘要，消费票据，用百度授权码换取访问令牌，丢弃刷新令牌。此校验仅用于应用与授权服务之间。
- 访问令牌只保留在原生应用内存。手机直接向百度请求账号标识、文件列表、缩略图和下载链接。所有网盘照片只通过本地图片接口显示，WebView 无权访问令牌或百度下载链接。下载临时文件在处理结束时删除，异常退出残留在下次启动清理。已打分照片仅将账号与文件标识组合的哈希值和星级写入本机 SQLite。
- 参考[文件列表](https://pan.baidu.com/union/doc/nksg0sat9)、[文件下载](https://pan.baidu.com/union/doc/pkuo3snyp)和[账号信息](https://pan.baidu.com/union/doc/pksg0s9ns)。仅允许 HTTPS 和代码中列出的百度图片域名。真实联调时如遇新的 CDN 域名，先核实来源。

## 模拟测试

在仓库根目录使用 JDK 17、Node.js 22 或更新版本运行以下命令。

```bash
node --test android/oauth/baidu.test.mjs
bash android/tests/baidu/run.sh
```

第二条命令会从 Maven Central 下载用于 JVM 测试的 Android JSON 兼容包并校验 SHA-256。也可以设置 `ANDROID_JSON_JAR` 指向已下载的同一文件。测试在回环地址临时启动授权服务，使用真实 Android 协议代码和模拟的百度响应，覆盖浏览器往返、票据过期和重放、目录范围、分页、账号隔离、缩略图、文件变化和下载限制。不会请求真实百度账号。

[触屏回归](../README.md#验证)使用 APK 内的静态资源和模拟原生通道，另测未配置状态、取消授权、目录名转义、只读评分、断开与相框队列清理。测试包构建和这些测试不能代替手机实测。取得应用身份后，使用隔离账号和样片副本验证实际浏览器跳转、授权范围、撤权、分页、下载、导出和重新登录后的评分。
