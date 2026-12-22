# NexaCL Update

[下载已签名的更新包](https://github.com/MuXue1230-owo/NexaCL-Update/releases) · [主仓发布说明](https://github.com/MuXue1230-owo/NexaCL/releases) · [验签指南](https://github.com/MuXue1230-owo/NexaCL/blob/main/docs/security.zh-CN.md)

从 Alpha 36 起，启动器在主仓更新目录返回 HTTP 404 时查询这个备用仓库。工作流从主仓下载已公开的发行文件，用本仓库的 `GPG-PUBLIC-KEY.asc` 验签，核对后发布原文件。更新仓不保存签名私钥。Alpha 34 及更早的用户需要手动完整升级一次。

## Verification

`MuXue1230-owo/NexaCL-Update` mirrors public releases from [MuXue1230-owo/NexaCL](https://github.com/MuXue1230-owo/NexaCL). The workflow verifies the original files and signatures with the [pinned public key](GPG-PUBLIC-KEY.asc) before publication. The mirror holds no signing private key.

Publisher fingerprint · `70CB4C2BFA23C383E5DB86A3BCD2311337AC753B`

[Verification instructions](https://github.com/MuXue1230-owo/NexaCL/blob/main/docs/security.md) · [Update releases](https://github.com/MuXue1230-owo/NexaCL-Update/releases)
