[English](releasing.md) | 简体中文

# 发布流程

新版本从 [MuXue1230-owo/NexaCL](https://github.com/MuXue1230-owo/NexaCL) 发布。验证范围包括源码、六平台构建、完整分发签名、访客下载和独立更新源。从 Alpha 36 起，使用 [MuXue1230-owo/NexaCL-Update](https://github.com/MuXue1230-owo/NexaCL-Update) 作为独立更新仓。在新仓安装[发布模板](../eng/release/updates-repository/)和核验过的 `GPG-PUBLIC-KEY.asc`，保留原更新仓。更新仓只需要公钥与仓库自带的工作流令牌。

迁移已签名的历史版本（例如 Alpha 34）时，先比对历史源码，在对应提交上建草稿并上传原文件。核对签名清单、每份分离签名和上传后的 SHA-256 摘要，再公开草稿。直接推送版本标签会触发新构建。已带 `SHA256SUMS.asc` 的草稿公开后，发布事件会跳过重新构建。以下步骤适用于新版本。

在可信的 Windows 工作区执行 `pwsh -NoProfile -File eng/release/configure_publisher.ps1`，默认只核对仓库和密钥名称。`-SelfTest` 在离线环境验证临时密钥。`-Apply` 配置独立的 OpenPGP 发布密钥与资源管理器签名身份，恢复文件由 Windows 当前用户的 DPAPI 保护，请妥善备份。个人 Git 签名密钥与发行密钥分开保管。发布前须确认仓库公钥和客户端固定指纹一致。

只在可信工作区执行 `-Apply -IncludeServiceInputs`。脚本核对已有 Secret 名称，也会识别已配置的 OAuth Variables，仅补齐缺失项。

正式打包必须同时配置微软和 LittleSkin 应用 ID。每行从左到右优先取首个非空的 Secret，均未设置时按相同顺序查找 Actions Variables。

| 服务 | 名称优先级 |
| --- | --- |
| 微软 | `PCL_MS_CLIENT_ID`、`MS_CLIENT_ID`、`CLIENT_ID` |
| LittleSkin | `PCL_LITTLESKIN_CLIENT_ID`、`LITTLESKIN_CLIENT_ID` |

只有这两项公开应用 ID 可以使用 Variables。仅读取 Market 仓库内容的 `MARKET_SIDECAR_READ_TOKEN`、含私钥的 API 客户端证书 `PCLN_API_CLIENT_PFX_BASE64` 及签名凭据仍须使用 Secrets。请勿将值写入日志、工作流输出或命令参数。

启动器构建不接收 CurseForge 密钥。使用 `eng/release/verify_public_catalog.py` 检查公开产物。发布包含实时查询的版本前须单独核实第三方许可范围和网关启用状态。服务端密钥不得作为启动器构建输入。

推送到 `main` 或提交 PR 时只运行[架构检查](testing.zh-CN.md)，不触发 Launcher Build，也不读取发布凭据。本地可用 `python eng/test.py --release` 测试发布工具。版本标签、发布事件和手动打包都要求两项 ID 及其他发布输入齐全。Launcher Build 核对两份 Sidecar 源码锁后，调用 `launcher-package.yml`，通过受遮蔽的工作流密钥传递应用 ID。正式编译和 UI 可复现性检查都通过相同的 MSBuild 环境属性读取 ID。未配置资源管理器签名身份时，Windows 安装器工作流仍会构建并验证更新助手和原生测试组件。

Alpha 35 更换发布密钥，同步前须先让更新仓固定[新指纹](security.zh-CN.md)。Alpha 34 及更早的用户需从新发布页手动升级一次。历史公钥只用于验证旧版差分来源。

1. 在 `eng/xsr/Xsr.Version.props` 设置规范版本，提交源码和维护者编写的发布说明，再对该提交手动运行完整的 XSR 验证。
2. 为准确的完整提交 SHA 创建有非空说明的 draft prerelease，创建并推送 `v<version>` 标签。
3. `Launcher Build` 验证六个 RID，构建原生模块、JVM Host、更新助手、安装器和便携包。若工作流令牌不能读取草稿，用手动 `release_notes` 输入传入同一份说明。
4. distribution 要求全部 18 个完整包，读取最多五个兼容受信历史版本，生成差分并验证重建，验证嵌入 Sidecar 的签名与来源，然后签名并以独立公钥环境验签完整分发。
5. 工作流把全部资源附加到既有草稿，保留说明；既有草稿不会自动公开。确认完整任务成功、资源齐全和验签通过后公开草稿。
6. 触发 `MuXue1230-owo/NexaCL-Update` 的 `Publish verified updates`，传入相同 tag。目标工作流验证源资源实际字节与签名后公开；核对目标资源及元数据与源一致。

```sh
gh workflow run launcher-build.yml --ref v2.0.0.alpha.N -F release_notes=@/path/to/RELEASE.md
gh release edit v2.0.0.alpha.N --draft=false --prerelease --latest=false
gh workflow run publish.yml --repo MuXue1230-owo/NexaCL-Update -f tag=v2.0.0.alpha.N
```

Alpha/Beta 保持 prerelease，稳定版按对应渠道设置。完整包包括 Windows 每架构 Setup/MSI/ZIP、Linux DEB/RPM/AppImage/TAR、macOS DMG/TAR。签名元数据包含 `SHA256SUMS`、`Nexa-Release.json`，存在差分时还有 `Nexa-Delta.json`。

公开已包含 `SHA256SUMS.asc` 的签名草稿后，工作流跳过重建，保护公开字节。失败时保留日志，只重试失败任务，不移动已发布标签、不覆盖公开文件、不绕过签名。更新仓库每十五分钟的计划同步可能延迟，手动同步仍需等待实际成功。

发布私钥只在源仓库 Actions Secrets 中使用；更新仓库只需要公钥。仓库 OpenPGP 身份不能代替 Windows Authenticode、Apple Developer ID 或公证。本文不宣称这些操作系统信任凭据已经配置。

## 独立 Sidecar 构建输入

主仓 CI 按两份源码锁检出 Market 和 Plugin，在六个目标平台上分别构建原生映像，
逐个核对本次运行的构建记录后签名并导出更新目录。普通宿主构建保持独立。

按[联编与发布输入](sidecar-release-inputs.md)运行 **Build launcher and locked Sidecars**，
即可在主仓检验三个仓库的源码能否一起编译。这个任务不会创建发行版。
