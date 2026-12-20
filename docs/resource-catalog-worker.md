# 启动器资源目录预览

本次迁移涵盖资源搜索、详情、版本与文件、更新日志和简介翻译。托管版和原生 Minecraft 模块共用同一适配器。内置 Plugin Sidecar 通过宿主的 `resources.catalog.*` 路由访问目录，自定义提供方保持自己的实现。界面、二进制 Sidecar 协议和公开 SDK 均保持兼容。

## 启用与回退

默认沿用已有目录。在已部署兼容接口的测试环境中，启动前将进程环境变量 `NEXACL_RESOURCE_CATALOG` 设为 `worker-v1`。清除变量并重启即可恢复。客户端固定访问 `https://api.pcln.top/v2/launcher/resources/`，预览开关不允许传入其他地址。新接口尚未上线时请使用本地联调。

预览仅启用 Modrinth。合并搜索会标注未启用或暂不可用的来源，单独选择未启用的提供方会收到说明。客户端不会在请求失败后私自绕回另一个 API。启用 CurseForge 需要另行确认应用身份、缓存和下载分发权限。预览不向 Worker 发送提供方密钥、个人凭据或本地文件指纹。

## 数据与过期

| GET 路径 | 查询范围 |
| --- | --- |
| `search` | 来源、语言、关键词、资源类型、游戏版本、加载器、分类、排序和页码 |
| `detail` | 来源和项目 ID、语言、游戏版本和加载器 |
| `version` | 来源、项目 ID、版本 ID 和语言。仅有版本 ID 的固定依赖也可解析 |
| `translation` | 来源、项目 ID、语言和原文的 SHA-256 摘要 |

响应带有 `schema=1`、`lang`、`op`、毫秒时间戳 `expiresAt`、`disabled` 和 `unavailable`。每个项目保留名称、原文、译文、图标网址和来源列表。跨源合并以服务端维护的项目 ID 对为准，中文名称索引只用于检索和显示。版本包含文件列表、主文件标记、允许公开的原站地址、大小、摘要和依赖。原有安装界面仍选择主文件。主文件不可分发时不会偷偷改用附件。

服务端默认缓存一小时。命中和手动刷新都不改写到期时间。到期后按需刷新，同一查询同时只回源一次。启动器不将 Worker 目录响应写入旧版的长期缓存，拒绝过期或来源不符的响应。中文翻译仅按既有地区规则使用，译文必须匹配原文。切换语言后仍由页面取消旧请求。

安装前按来源、项目和版本重新核对用户选中的文件。下载器继续校验来源、文件名、路径、长度和哈希，文件不经过目录 Worker。已装资源的哈希识别与公共目录分离，预览仅对 Modrinth 做此类匹配。整合包清单解析及原有安装、依赖校验和恢复机制保持独立。

## 本地验证

在仓库根目录运行以下命令，使用 .NET 10 和项目自带的合成数据。

```powershell
dotnet build tests/app/Nexa.Services.Tests/Nexa.Services.Tests.csproj -c Release
dotnet tests/app/Nexa.Services.Tests/bin/Release/net10.0/Nexa.Services.Tests.dll "resource Worker"
```

跨仓验证使用测试程序的 `--resource-worker-preview <port>` 参数。由 Worker 测试目录中的 `launcher-catalog-client.mjs` 在环回地址启动 workerd，注入合成上游，并将端口传给测试程序。联调包含宿主搜索、详情、刷新、翻译、更新日志、文件和回源计数。只有测试程序集包含环回适配器。
