# NexaUnifiedSource 资源目录

本次迁移涵盖资源搜索、详情、版本与文件、更新日志和简介翻译。托管版和原生 Minecraft 模块共用同一适配器。内置 Plugin Sidecar 通过宿主的 `resources.catalog.*` 路由访问目录，自定义提供方保持自己的实现。界面、二进制 Sidecar 协议和公开 SDK 均保持兼容。

## 启用与回退

启动器直接请求 `https://api.pcln.top/v2/launcher/resources/`。旧版本使用的原站接口不受影响。环境变量 `NEXACL_RESOURCE_CATALOG` 不能启用其他来源。

网关提供 Modrinth。所有地区的启动器均可使用[已登记的 User-Agent](https://github.com/mcmod-info-mirror/mcim-rust-api/issues/12#issuecomment-8080189562) 直连 [MCIM 的 Minecraft 接口](https://www.mcimirror.top/guide/platform/curseforge) 查询 CurseForge。客户端仅合并当前操作的数据，不向 Worker 上传镜像返回的内容，不缓存或翻译这些数据，不接受任意源地址。合并搜索会标注未启用或暂不可用的来源，单独选择未启用的提供方会收到说明。客户端不会在请求失败后私自绕回另一个 API。若未来在 Worker 启用官方 CurseForge 实时查询，需要可核验的[第三方 API 许可](https://support.curseforge.com/support/solutions/articles/9000207405-curse-forge-3rd-party-api-terms-and-conditions)，范围必须覆盖公开启动器、标明应用及请求地域的 Cloudflare Worker、实时只读元数据和文件分发规则。密钥仅允许由网关的 Secret 提供，桌面端忽略旧构造参数和环境变量。启动器不向 Worker 发送提供方密钥、个人凭据或本地文件指纹。

## 数据与过期

| GET 路径 | 查询范围 |
| --- | --- |
| `search` | 来源、语言、关键词、资源类型、游戏版本、加载器、分类、排序和页码 |
| `detail` | 来源和项目 ID、语言、游戏版本和加载器 |
| `version` | 来源、项目 ID、版本 ID 和语言。CurseForge 必须同时提供项目和版本 ID |
| `translation` | 旧查询兼容入口。只读取 Worker 已验证的项目 ID、语言和原文摘要对应的译文，不接受待翻译文字 |

响应带有 `schema=1`、`lang`、`op`、毫秒时间戳 `expiresAt`、`disabled` 和 `unavailable`。每个项目保留名称、原文、译文、图标网址和来源列表。跨源合并只使用受信任的项目 ID 对，中文名称索引只用于检索和显示。版本包含文件列表、主文件标记、允许公开的原站地址、大小、摘要和依赖。原有安装界面仍选择主文件。主文件不可分发时不会偷偷改用附件。

Modrinth 普通搜索、详情和版本默认缓存三小时，按更新时间排序的前两页缓存十分钟。命中和手动刷新都不改写到期时间。到期后按需刷新，同一查询同时只回源一次。启动器不将 Worker 目录响应写入旧版的长期缓存，拒绝过期或来源不符的响应。Worker 只根据公开的 Modrinth 原文生成译文，在列表和详情内一起返回。翻译额度用完、语言不支持、原文变化或请求失败时保留原文。启动器不按行补查翻译。

详情的「下载来源」默认选 Modrinth。中国大陆可在当前项目选择 MCIM，候选地址由 Worker 随文件提供。客户端只使用经过独立校验的公开文件地址。文件直接下载且必须通过相同长度和哈希校验，不把 MCIM 接口或数据封装在 Worker 内。

隔离测试中，模拟包含 CurseForge 的网关成功响应带有 `live: ["curseforge"]`、`expiresAt: 0` 和 `Cache-Control: no-store`。实时响应只供当前操作和界面显示，不写入应用缓存、日志或翻译服务。再查询会重新回源，限流或故障时可展示仍可用的来源。含该来源的收藏只保留用户选择的项目编号和类别。安装目录按游戏版本和加载器分别核对两个来源的附加组件。对应的 Modrinth 项目见 [Fabric API](https://modrinth.com/mod/fabric-api/version/fm7UYECV) 和 [QSL](https://modrinth.com/mod/qsl/version/WDWNp8qJ)。

直连 MCIM 时，安装器分批只读查询项目及文件，每组至多 50 项，核对项目允许分发且原始文件有地址。查询有缺项时，安装器继续处理其他文件。受限文件不会尝试其他下载接口、镜像或跨站哈希匹配。可将从官网取得的文件放入游戏根目录下的 `CurseForge/` 供本地校验。重试只重新查询未完成项，恢复记录不保存实时链接。仍有缺项时，只有明确选择「仍然安装」才可带缺项新装。更新不能缺项发布。

安装前按来源、项目和版本重新核对用户选中的文件。含实时附加组件的任务只保存用户选择及校验摘要，恢复时即使遇到同名文件，也要重新核对来源、文件名、大小和哈希。下载器继续校验来源、文件名、路径、长度和哈希，文件不经过目录 Worker。已装资源的哈希识别与公共目录分离，仅对 Modrinth 做此类匹配。仅在 CurseForge 发布的既有文件若无可靠匹配，会保持原样且不提供自动替换。整合包清单解析及原有安装、依赖校验和恢复机制保持独立。

## 本地验证

在仓库根目录运行以下命令，使用 .NET 10 和项目自带的合成数据。

```powershell
dotnet build tests/app/Nexa.Services.Tests/Nexa.Services.Tests.csproj -c Release
dotnet tests/app/Nexa.Services.Tests/bin/Release/net10.0/Nexa.Services.Tests.dll "resource Worker"
```

跨仓验证使用测试程序的 `--resource-worker-preview <port>` 和 `--resource-worker-live-preview <port>` 参数。由 Worker 测试目录中的 `launcher-catalog-client.mjs` 在环回地址启动 workerd，注入合成上游，并将端口传给测试程序。联调包含宿主搜索、详情、刷新、翻译、更新日志、依赖、模拟整合包安装和回源计数。只有测试程序集包含环回适配器。
