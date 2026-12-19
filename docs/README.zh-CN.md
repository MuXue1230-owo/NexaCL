[English](README.md) | 简体中文

# NexaCL 项目文档

[SHA-256 仓库](https://github.com/MuXue1230-owo/NexaCL) 从 XSR 清仓提交开始保留历史。[仓库迁移记录](repository-migration.md)说明导入范围和上游来源。各版本变动见[发布说明](releases/)，当前提交的验证结果见 [CI](https://github.com/MuXue1230-owo/NexaCL/actions)。

| 需要做什么 | 阅读入口 |
| --- | --- |
| 定位功能源码 | [仓库目录](repository-layout.md)、[模块索引](modules.md) |
| 理解执行与依赖边界 | [架构](architecture.zh-CN.md)、[原生模块](native-modules.zh-CN.md) |
| 本地开发与检查 | [构建](building.zh-CN.md)、[测试](testing.zh-CN.md)、[贡献约定](../CONTRIBUTER.zh-CN.md) |
| 发布和更新 | [发布流程](releasing.zh-CN.md)、[Sidecar 构建来源](sidecar-release-inputs.md)、[自动更新](updates.md)、[版本](versioning.md) |
| 开发界面、主题和扩展 | [NXML 与 NSS](presentation.md)、[内置琉璃和 NTP 主题](themes.md)、[Sidecar](sidecar.md)、[宿主接口目录](sidecar-host-business.md)、[函数插桩](instrumentation.md) |
| 维护 Windows 集成 | [安装程序](windows-installation.md)、[内存清理](windows-memory-cleanup.md) |
| 平台行为和安全约束 | [平台](platform.md)、[安全与区域规则](security.zh-CN.md) |
| 构建衍生发行 | [衍生开发](derivative-development.zh-CN.md) |
| 使用共享包 | [共享包](packages.md) |
| 检查功能兼容性 | [功能对照](launcher-feature-parity.zh-CN.md)、[验收清单](parity-completion.md) |

文档以英文版为准，仓库相对路径从根目录解析。源码项目表见[项目清单](../eng/architecture/projects.json)，允许的项目依赖见[依赖清单](../eng/architecture/project-references.json)。
