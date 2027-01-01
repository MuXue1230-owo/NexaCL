[English](testing.md) | 简体中文

# 验证入口

从仓库根目录执行，先构建，再运行依赖编译程序集的架构检查。不要与检查同时写入相同 `bin/obj`。

托管运行时测试覆盖内核和进程内协议。6 项真实 Sidecar 包的启动、监督与回收测试由 Windows、Linux、macOS 的 NativeAOT 任务强制执行。测试包只需要独立的原生可执行文件及测试数据，无需把托管输出目录复制到临时目录。请保持杀毒软件启用。

在装好原生工具链的机器上可用 `dotnet publish tests/runtime/Nexa.Xsr.Runtime.Tests -c Release -p:PublishAot=true -o artifacts/runtime-aot` 发布，然后给输出目录中的 `Nexa.Xsr.Runtime.Tests` 可执行文件传入 `--require-native-packages`。托管构建收到这个参数会报错，防止误把它当成原生测试结果。

```sh
dotnet restore NexaCL.slnx
dotnet build NexaCL.slnx -c Release --no-restore
python eng/test.py
python eng/test.py --release
python eng/sidecar/generate_host_business.py --verify-all
python eng/xsr/generate_service_wire.py --check-sidecar
python eng/xsr/generate_account_routes.py --check
python eng/xsr/generate_host_service_catalog.py --check
```

`python eng/test.py` 使用已编译的 Release 输出，默认最多 3 个进程并行运行 9 组托管测试。用例最多的服务套件拆分给至多 3 个进程，每个进程有独立的临时目录。每项用例只执行一次，汇总按进程计数。加 `-j 1` 可串行复现，加 `-v` 可查看成功用例。

Linux 的 X11 探针需要显示环境，可用 `xvfb-run -a python3 eng/test.py`。只验证 Sidecar 时可运行 `python eng/test.py sidecar runtime`。加 `--release` 改为按模块运行发布工具的 Python 测试。原生端口测试见对应工作流。

多数项目是可执行测试入口，不应以空的 `dotnet test` 结果代替执行。`eng/architecture/verify_layout.py` 检查项目位置、引用路径、依赖基线及文档链接。

推送到 `main` 或提交 PR 时，`architecture.yml` 只启动一个 Linux 任务，检查项目布局、依赖边界、原生 Host 服务目录、Sidecar 生成契约和 XSR 架构。解决方案筛选器只编译语义分析所需的项目及其依赖，同时覆盖托管和原生服务的引用。插桩验证保留在完整工作流中。全新检出后可直接运行以下命令。

```sh
python eng/architecture/verify_layout.py
python eng/xsr/generate_host_service_catalog.py --check
python eng/sidecar/generate_host_business.py --verify-all
dotnet build eng/architecture/Nexa.Architecture.slnf -c Release -p:NexaAutomaticFunctionPatches=false
dotnet run --no-build --project tests/architecture/Nexa.Xsr.ArchitectureTests -c Release -- --repo-root .
```

需要完整回归时，手动运行 `xsr-ci.yml`，覆盖业务和界面、插桩、NXML、主题、格式、NativeAOT 和裁剪。原生引擎、平台集成、Windows 安装器、共享包、整合包基准及锁定版本的 Sidecar 联编各有独立的手动工作流。

发布时，`launcher-build.yml` 验证六 RID 的正式发布闭包、镜像可复现、真实窗口、签名 Sidecar、安装及更新事务，最后验证完整包、差分重建和分发签名。

平台图形和系统集成检查应在相应原生平台执行。缺少显示器、权限、凭据或硬件时明确记录限制。历史报告不作为当前成功证据；失败不能通过改依赖许可、吞异常、取消检查或降低安全契约来掩盖。
