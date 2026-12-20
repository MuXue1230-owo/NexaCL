# 启动器资源目录预览

本次迁移涵盖资源搜索、详情、版本与文件、更新日志和简介翻译。托管版和原生 Minecraft 模块共用同一适配器。内置 Plugin Sidecar 通过宿主的 `resources.catalog.*` 路由访问目录，自定义提供方保持自己的实现。界面、二进制 Sidecar 协议和公开 SDK 均保持兼容。

## 启用与回退

默认使用本地 Modrinth 目录。在已部署兼容接口的测试环境中，启动前将进程环境变量 `NEXACL_RESOURCE_CATALOG` 设为 `worker-v1`。清除变量并重启即可恢复本地 Modrinth。客户端固定访问 `https://api.pcln.top/v2/launcher/resources/`，预览开关不允许传入其他地址。新接口尚未上线时请使用本地联调。

此分支的网关默认只启用 Modrinth，测试夹具单独模拟 CurseForge 实时查询。合并搜索会标注未启用或暂不可用的来源，单独选择未启用的提供方会收到说明。客户端不会在请求失败后私自绕回另一个 API。启用 CurseForge 需要可核验的[第三方 API 许可](https://support.curseforge.com/support/solutions/articles/9000207405-curse-forge-3rd-party-api-terms-and-conditions)，范围必须覆盖公开启动器、标明应用及请求地域的 Cloudflare Worker、实时只读元数据和文件分发规则。密钥仅允许由网关的 Secret 提供，桌面端忽略旧构造参数和环境变量。预览不向 Worker 发送提供方密钥、个人凭据或本地文件指纹。

## 数据与过期

| GET 路径 | 查询范围 |
| --- | --- |
| `search` | 来源、语言、关键词、资源类型、游戏版本、加载器、分类、排序和页码 |
| `detail` | 来源和项目 ID、语言、游戏版本和加载器 |
| `version` | 来源、项目 ID、版本 ID 和语言。CurseForge 必须同时提供项目和版本 ID |
| `translation` | 仅限 Modrinth，项目 ID、语言和原文的 SHA-256 摘要 |

响应带有 `schema=1`、`lang`、`op`、毫秒时间戳 `expiresAt`、`disabled` 和 `unavailable`。每个项目保留名称、原文、译文、图标网址和来源列表。跨源合并以服务端维护的项目 ID 对为准，中文名称索引只用于检索和显示。版本包含文件列表、主文件标记、允许公开的原站地址、大小、摘要和依赖。原有安装界面仍选择主文件。主文件不可分发时不会偷偷改用附件。

Modrinth 默认缓存一小时。命中和手动刷新都不改写到期时间。到期后按需刷新，同一查询同时只回源一次。启动器不将 Worker 目录响应写入旧版的长期缓存，拒绝过期或来源不符的响应。中文翻译仅按既有地区规则使用，译文必须匹配原文。切换语言后仍由页面取消旧请求。

含 CurseForge 的成功响应带有 `live: ["curseforge"]`、`expiresAt: 0` 和 `Cache-Control: no-store`。实时响应只供当前操作和界面显示，不写入应用缓存、日志或翻译服务。再查询会重新回源，限流或故障时可展示仍可用的来源。含该来源的收藏只保留用户选择的项目编号和类别。安装目录按游戏版本和加载器分别核对两个来源的附加组件。对应的 Modrinth 项目见 [Fabric API](https://modrinth.com/mod/fabric-api/version/fm7UYECV) 和 [QSL](https://modrinth.com/mod/qsl/version/WDWNp8qJ)。

`POST pack-files` 每次只提交清单中的 1 到 50 对项目和文件编号。网关省略无法确认的行，安装器继续处理其他文件。受限文件不会尝试其他下载接口、镜像或跨站哈希匹配。可将从官网取得的文件放入游戏根目录下的 `CurseForge/` 供本地校验。重试只重新查询未完成项，恢复记录不保存实时链接。仍有缺项时，只有明确选择「仍然安装」才可带缺项新装。更新不能缺项发布。

安装前按来源、项目和版本重新核对用户选中的文件。含实时附加组件的任务只保存用户选择及校验摘要，恢复时即使遇到同名文件，也要重新核对来源、文件名、大小和哈希。下载器继续校验来源、文件名、路径、长度和哈希，文件不经过目录 Worker。已装资源的哈希识别与公共目录分离，仅对 Modrinth 做此类匹配。仅在 CurseForge 发布的既有文件若无可靠匹配，会保持原样且不提供自动替换。整合包清单解析及原有安装、依赖校验和恢复机制保持独立。

## 本地验证

在仓库根目录运行以下命令，使用 .NET 10 和项目自带的合成数据。

```powershell
dotnet build tests/app/Nexa.Services.Tests/Nexa.Services.Tests.csproj -c Release
dotnet tests/app/Nexa.Services.Tests/bin/Release/net10.0/Nexa.Services.Tests.dll "resource Worker"
```

跨仓验证使用测试程序的 `--resource-worker-preview <port>` 和 `--resource-worker-live-preview <port>` 参数。由 Worker 测试目录中的 `launcher-catalog-client.mjs` 在环回地址启动 workerd，注入合成上游，并将端口传给测试程序。联调包含宿主搜索、详情、刷新、翻译、更新日志、依赖、模拟整合包安装和回源计数。只有测试程序集包含环回适配器。
