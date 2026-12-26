[English](architecture.md) | 简体中文

# 架构与依赖

构建来源和验收记录使用完整的 Git 提交号，支持 SHA-256 的 64 位和历史 SHA-1 的 40 位小写十六进制。CI 产品版本仍取前 6 位。源码链接必须指向当前仓库的完整提交号。外部依赖锁、文件校验值、签名指纹和已签名的更新源保持原有规则。详见[仓库迁移记录](repository-migration.md)。

## 页面衔接

Sidecar 请求打开页面或弹窗时，Host 等待本次请求入队时的状态或同一会话租约下更新的状态完成本地界面投影。等待中的请求保留原队列位置、容量限制、取消条件、归属校验和超时，其他会话互不阻塞。版本标记仅在本机使用，不改变页面与弹窗的控制协议，也不传递镜像数据。

内置商店复用商品详情页。切换商品时，Host 根据同会话中实际点击的卡片展示只读标题，隐藏旧商品操作。只有详情已就绪且官网链接与所选商品一致，才恢复商品控件。领取资格、签发与安装仍由原服务处理。

Host 管理页面栈、返回焦点和当前页面。控制器可以把目标页的展示元素关联到同一棵树中仍存活的来源元素。渲染器沿用场景过渡键，只传带世代的本地句柄，不传项目名、档案、地址、会话或 Sidecar 数据。外部标记不能通过自定义过渡名发起关联。服务和 Sidecar 协议保持不变。

只在相邻页面间衔接可见的卡片、图标、标题及与模型正面对应的纹理。反向操作从当前画面继续。切到其他路由、身份不匹配、素材缺失、撤销主题、隐藏窗口或减少动态效果时，不留下旧页、输入目标或位图租约。同页进度、列表和聊天内容刷新不触发换页动画。

## 提交签名和发布密钥

开发者使用个人密钥签署 Git 提交和标签。启动器使用独立的发布公钥验证安装包和可执行 Sidecar。个人私钥只保留在开发者的设备上，禁止放入 Actions 或用于签署安装包。

从 Alpha 35 开始，启动器固定使用新的发布公钥。保留 Alpha 34 的原公钥，只用于核验截至 Alpha 34 的历史发布和差分来源。版本与签名身份必须对应。旧客户端需要手动安装一次新版，仓库迁移不会改变已安装客户端信任的公钥。

强制更新默认关闭。经审核的发布配置只能为一个精确版本生成独立的 Nexa-Update-Policy.json 和签名，绑定产品、目标版本、渠道和原签名清单的 SHA-256。该策略进入签名校验和，保留旧版清单格式和现有公钥。定时与手动镜像均验证原始签名文件。

更新服务按现有用户设置发现版本。只有验证两份签名、当前平台完整安装包、匹配的渠道、更高的非 CI 版本和可用的官方入口后，才通过原有二进制协议告知桌面需要升级。未签名数据、失效策略和网络异常不能触发限制。决定仅在本次会话有效。桌面保留退出、手动下载和重试入口，已运行的游戏不受影响。辅助更新程序继续独立验证签名、权限和防回退状态，Sidecar 不参与决定。

Market 私有源码仅供私有仓库或经过审核的构建任务使用。发行流程只接收与审核提交对应的编译产物及来源记录。打包前须核对六个平台的映像哈希，并使用与启动器相同的发布密钥签署映像。

Windows 交互安装默认勾选可取消的右键菜单组件，并提示会把固定的代码签名证书放进所有用户的 LocalMachine/TrustedPeople。无人值守安装需显式选择此组件。证书归属、回滚与卸载沿用现有帮助程序。

安装器与卸载入口使用专用安装图标，快捷方式沿用启动器图标。Alpha 和 Beta 分别在右下角加红色和黄色徽标，正式版和 CI 保留原图。Artwork 引擎同时携带各渠道的深浅色图，渲染器按主机已传入的产品版本选择内置图标。第三方主题的显式覆盖仍然优先，原生协议和稳定引擎的复现要求保持不变。

Windows 安装器以发起安装的用户身份运行 XSR 配置页。配置服务原子提交启动器数据目录、缓存与默认实例根目录。旧版 storage.json 继续可读，未指定的缓存和实例根目录随数据目录使用 cache 和 .minecraft。已保存的实例库选择优先。静默安装和系统包管理器用户在首次打开启动器时配置。

安装器在安装目录写入 NexaCL.install。启动和更新共用对稳定根目录的判断，在更新槽位中启动时也检查该标志。标志只能阻止便携模式，不能授予系统更新助手权限。自定义安装目录使用官方发布页手动升级，收到可信的强制升级时仍限制普通操作并保留退出入口。

便携版跳过引导，配置、缓存、日志、实例与单实例记录跟随稳定可执行目录，避开更新槽位及 macOS 程序包。显式环境覆盖优先。跳过引导不授予额外权限或可选诊断许可。

首次普通关闭由 Desktop 询问并保存托盘设置。退出命令、更新重启和系统关机沿用原流程。窗口后端报告正常尺寸和最大化状态，Desktop 按数据目录保存。下次启动按工作区限制恢复尺寸，临时最小化、托盘和沉浸态不覆盖正常尺寸。

便携版跳过引导后仍可在“设置 → 隐私与诊断”查看两档统计的范围。必要遥测包含时间、事件类型、版本、系统、架构和结果。正式版提供诊断开关，CI、Alpha 和 Beta 保留诊断必需说明。内存测试使用离线模拟传输，禁止把合成事件发送到线上服务。

启动时先读取设置目录、有效值并建立导航，以便处理深层链接。全局与实例设置在首次显示时创建当前分区的控件，启动时直接打开设置也会在显示前完成。

启动时用大图标和简短进度展示当前状态。失败后保留可滚动的完整错误、日志、重试与退出。主窗口用实际布局预热，限制离屏画布像素和闲置图片预算，保持可见图片的准入限制。启动页与主窗口共享只读翻译数据，各自保存语言选择和临时查询缓存。

XSR 将执行协调、业务能力和语义呈现分离。产品保留 NativeAOT，正式部署由同进程原生模块与独立 Sidecar 进程组成。

账户文件升级兼容由 Accounts 负责。旧 schema-1 文档缺少可选字段或字段为 null 时，在 JSON 读取入口恢复文本的声明默认值，以及离线皮肤、披风的空数组，再进入服务校验。读取加密档案不改写原文件；超限或非法数据保留原件，发布账户不可用状态，不应中断启动。原生账户异常通过现有日志桥记录类型、状态和堆栈，不记录可能包含凭据的原始异常消息；原生退役失败保留回调，并只报告一次原因。

原生账户调用方在发送首次加载请求前记录固定的调试消息。模块完成公开列表同步后，由调用方根据已同步的数量和可用状态记录一次成功摘要。
摘要仍经过调用方现有日志级别和脱敏检查，避免仅为此在空闲账户模块内再初始化一组脱敏匹配器。
托管服务自行记录加载开始和成功摘要。错误、警告、修复和其他诊断详情仍由原生账户模块处理。
此调整不新增跨模块消息或账户字段。

首次普通头像刷新若确认档案列表已就绪且为空、头像列表尚未发布，账户模块直接发布首个可用的空快照，无需启动解析任务。
强制刷新、后续刷新和旧头像清理仍使用原有可取消的解析流程。

```text
Bootstrap -> 原生 Host -> UI 主线程
                   |-> Accounts / Network / Minecraft / Updates
UI -> 状态副本与意图 -> 类型化客户端 -> 原生异步端口
业务 -> 契约、Domain、Core 与显式平台接口
Host <-> Sidecar Protocol / Transport <-> 独立插件进程
```

Command 表达动作请求，接受不等于执行完成；Query 提供可取消的一次性结果；State 表达带版本的当前事实；Event 表达瞬时事实。Renderer 读取状态并产生意图，不在渲染路径查询服务或直接启动 Sidecar。UI 控制器不使用具体业务实现。事件排序作用域与资源生命周期作用域是不同机制。

基础依赖向内：Domain 依赖 Core；业务契约依赖必要的低层契约和 XSR 抽象；业务实现不依赖 Desktop、Avalonia、Renderer 后端或服务定位器。Composition 在边缘绑定实现、Runtime 和平台端口。平台进程创建、凭据存储、探测和重启通过接口进入业务。Sidecar.Protocol 不依赖产品 Core、Contracts 或 XSR；Transport 仅依赖 Protocol。

当前允许的直接项目引用由 `eng/architecture/project-references.json` 锁定，实际项目位置由同目录 `projects.json` 记录。架构检查按项目身份验证引用、循环、程序集元数据和语义边界。目录调整不允许扩大依赖清单来掩盖错误，也不能只靠命名或接口声明证明实现隔离。

跨 NativeAOT 模块只传递版本化 C ABI 的整数、长度受限字节、缓冲区和不透明句柄。禁止传递 CLR 对象、Task、Stream、托管委托和异常。模块拥有自己的对象，显式定义回调、取消、完成、释放和退出顺序。详细发布边界见 [原生模块](native-modules.zh-CN.md)。

修改公开契约或所有权前先修改本页或对应专题说明，随后更新实现、消费方和契约验证。外部插件进程的实现由独立仓库维护，本仓库不通过相邻工作区源码引用获得它。

Windows 更新助手的目录链准入由 Platform.Runtime 负责，所有者仍限定为 SYSTEM、Administrators 和 TrustedInstaller。对于已解析的条件允许 ACE，仅在访问掩码只包含已知只读／执行权限时接受，兼容稀疏 MSIX 注册添加的权限，不依赖条件表达式判断安全。条件写入授权、未知权限位及不支持的 ACE 类型继续拒绝；校验持有祖先目录句柄，不修补权限。

Windows 内存整理由 Common 服务拥有调度、阈值、冷却与状态，Platform.Runtime 通过显式端口采样物理内存并逐进程调用 Windows 工作集 API；Composition 注入当前游戏进程保护集合。Desktop 通过命令与状态显示主页信息卡片，不直接枚举或操作进程。实现独立编写，不复制、链接或分发 Mem Reduct 代码。

普通内存整理不结束或暂停进程，不调用无法排除游戏的全局工作集／待机缓存清理。保护已登记的游戏 PID 及其后代、Java／Bedrock 进程、前台应用和系统关键进程；使用进程创建时间及持有句柄防止 PID 复用。无法确定身份或没有权限的进程跳过。工作集减少量与系统可用内存变化分别记录，均不表示释放了相同数量的私有提交。自动模式默认关闭、默认阈值 80%（可调 50–95%）、每 5 秒采样，触发后至少冷却 2 分钟；手动与自动任务互斥，退出时取消并等待工作结束。

深度清理默认关闭。开启后每次清理由独立的同版本启动器 worker 通过 UAC 请求管理员权限；该 worker 在常规启动、窗口与业务初始化之前分流。一次性命名管道只允许创建用户及本机管理员连接，并校验双方 PID，仅接受有界游戏排除 PID 集合并返回计数与内存测量，不接受程序路径、脚本或任意系统命令。游戏排除在提权后仍然生效；父进程退出、断管或超时取消后续清理。取消 UAC 或权限失败不报告成功，也不提权主 UI。worker 完成本次清理即退出，不安装常驻服务。

## Launcher feature parity additions

The current implementation scope and acceptance cases are tracked in
[launcher-feature-parity.md](launcher-feature-parity.zh-CN.md). Minecraft.Install owns
archive format normalization and per-file optional selection; Minecraft.Management
owns bounded LAN discovery, NBT/content inspection and portable export preparation.
Minecraft.Launch owns executable launch planning. Accounts owns offline identity,
offline texture data and Nide8 authentication facts; Desktop owns explicit user
consent, file pickers, tool views and renderer state projection. Native clients and
Composition expose the same typed contracts in managed and NativeAOT deployments.
New native operations use unused numeric IDs and generated binary DTO codecs; the
private service schema fingerprint changes with the coherent module build. Existing
operation IDs and public Sidecar protocol/SDK contracts remain unchanged.

局域网发现是可取消、有界的 Minecraft 多播监听。服务器页显示期间自动发现，
将唯一端点与已保存服务器并列显示，不写入 `servers.dat`。
此工作区不提供通用文件／NBT 查看器、独立内容查看入口或服务器要求编辑表单。
内部归档／NBT 解析继续执行条目数、字节数、递归和文本预算。

本地 JAR 和整合包导入、完整 ZIP 更新和散包补丁在复制条目时同时核对展开长度与 ZIP CRC32，
检查通过后才解析清单或提交暂存文件。即使平台流在声明长度处停止读取，
也能识别校验值不符的截断内容。归档摘要和来源校验继续保留。

托管版和原生 Minecraft 共用资源目录适配器，内置插件沿用 Host 查询路由。
Alpha 35 直连 Modrinth，只有隔离测试可注入 Worker 预览适配器。
进程变量和既有设置均不能开启预览或 CurseForge。诊断、旧链接、图标、依赖和
整合包下载遵守同一限制。保留本地文件和格式支持，需要在线访问 CurseForge
的操作在改动实例前返回说明。启动器、安装服务和
原生模块均不打包、读取或转发 CurseForge 密钥，原协议保留的可空槽位写空。
目录不可用时不得改走 CurseForge 直连或镜像。

只有 Modrinth 元数据使用固定 TTL。命中不续期。CurseForge 实时适配器须在
核实标明应用和地域的 Worker 访问许可、独立密钥与限流后启用，目前保持关闭。
只开放受限的元数据读取操作。实时或混合响应显式标注来源及 `expiresAt=0`，
不得写入日志、翻译、标识、图标或目录缓存。本机指纹不发送给 Worker。
没有可靠身份依据时，不以名称猜测、不删除或替换已安装文件。
跨源去重只使用可信项目对。启动器负责依赖、缺项确认、原站下载和文件校验，
不构造受限链接，Worker 不传输二进制。

只有选择实时来源附加组件的安装任务使用第 3 版计划。经本地认证的计划按组件保存
用户所选文件的单向摘要，移除下载记录。安装和恢复时重新查源，拒绝来源、内容
不符或已失效的文件。继续读取第 1、2 版计划，旧链接在使用前丢弃。
详见[迁移说明](resource-catalog-worker.md)。

CurseForge 新装任务会分批查询文件，保留已验证的内容。某项暂时不可用时，
安装器继续处理其余项，重试时只为缺项重新查源。玩家可将从官网取得的同名文件放入
游戏根目录下的 `CurseForge/`，安装器会核对项目、文件、大小和 SHA-1。
只有玩家针对本次清单明确选择“仍然安装”，才能带缺项发布实例，并将清单写入
`Nexa/ModpackMissingFiles.txt`。清单只记录原始编号和本地原因，恢复时重新查源。
含实时来源的收藏只保存来源编号和类别。关闭对话框或取消任务不会授予安装许可。
身份、路径、哈希、游戏或加载器校验失败仍会阻止安装。更新也不能跳过缺项。
归档内覆盖目录顶层的 `PCL/` 在安装和更新比较时跳过，所有条目仍需通过安全检查。

用户选择的本地文件或归档，在打开、计算哈希和预览前，通过 Core 的有界路径解析器
跟随有效文件链接或目录联接。提交时仍重新验证来源，归档条目和写入目标的链接校验
保持严格。命名启动配置与临时覆盖控件仅在实例开发者模式显示。

Exports stage output before atomic publication and never include account/session
stores. Launcher-mediated launch scripts refresh identity through the launcher
rather than embedding account tokens. Embedded launcher/runtime selection must be
explicit, bounded and reproducible; failures cannot produce a successful export.

Online modpack inspection uses the existing Resources owner before installation;
the confirmed archive SHA-256 and optional-file IDs travel in typed private
contracts and are rechecked for installation and retry. Offline texture bytes use
bounded binary fields rather than protocol strings. Accounts copies these bytes
on ingress/egress; Minecraft.Launch owns the random-path, loopback-only texture
endpoint, releases it with its runtime, and never redirects online identities to
that endpoint. The generic inspection tool is read-only and the instance launch
link preserves its target through the existing single-instance and first-run
handoffs.

Java policy supports an explicit version-local strategy. `java.runtime` retains its
existing Auto/absolute-path representation and additionally accepts the reserved
Custom value `@instance`; it resolves against the launched version directory, so
global/profile choices remain portable. Minecraft.Java owns bounded local runtime
discovery and compatibility selection through the existing inspection port. This
strategy never scans global runtimes or silently downloads a replacement. Desktop
exposes the strategy as “版本内 Java” without showing the stored token. Native DTO
shapes and operation IDs remain unchanged.

## Complete launcher parity (2026-11-04)

The completion checklist is [parity-completion.md](parity-completion.md). Each row
requires a reachable Desktop entry, authoritative service behavior, managed/native
parity and failure/cancellation evidence. Public upstream repositories are behavior
references only; implementation is independent.

Minecraft.Java owns bounded whole-instance discovery and explicit relative/major
preferences; Launch intersects identity-specific Nide8 requirements before probing.
Management owns region NBT decoding, resource-pack options transactions, schematic
facts and script artifacts. Install owns complete normalized modpack recipes,
reviewed launch settings, nested portable archives and server pack updates. Accounts
owns edits to existing offline appearances and their typed private texture sources.
Resources owns verified server downloads and remote document retrieval. Desktop
projects these tools, local/remote home documents and searchable help through XSR.
Remote documents are declarative data, never arbitrary XAML/code execution. Online
sessions own bounded child-process lifetimes and explicit room credentials; provider
installation must verify bytes and expose actual readiness. Native boundaries use
the existing generated numeric/binary mechanisms. Platform coverage is admitted only
after compiler/runtime and native dependency evidence, never by adding untested RIDs.

## 多实例同时启动

不同规范实例目录可以并发准备和启动，每个任务独立拥有取消、Java 决策、进度和
身份。同一实例重复启动会被拒绝；共享可写游戏目录继续受执行与覆盖层租约保护。
原生调用端必须保留启动任务标识。

## Windows 深度系统清理

用户明确开启并通过 UAC 授权后，Windows 深度清理增加八项系统操作：系统工作集、
文件缓存、卷缓存刷新、已修改页、待机页、低优先级待机页、注册表协调与物理页合并。普通模式
仍逐进程排除游戏。系统级操作无法排除单独游戏，因此只要存在游戏或排除身份就
跳过，每项操作前重新检查，并报告真实原生状态与可用内存变化。未支持或被拒绝的
操作不能计作成功。实现仅依据操作系统接口契约独立编写；没有 Windows 测量证据
前，不宣称实际效果已与 Mem Reduct 持平。

「游戏启动前自动深度清理」默认关闭，独立于手动与阈值清理设置，在启动预检通过后、
创建 JVM 前执行。Host 负责 UAC 与内存清理；原生 Minecraft 模块通过数字操作 2403
回调 Host，并传递本次启动的取消令牌。并发启动共享重叠的清理尝试；取消等待中的
启动不影响其他启动正在使用的清理。拒绝 UAC 或清理失败会记录状态并继续启动游戏，
明确取消启动仍阻止创建游戏进程。其他已运行游戏继续受系统级操作保护。

实例管理仅允许经 Core 验证目标为对应 `/private` 目录且目标祖先无链接的 macOS 系统根别名 `/var`、`/tmp`、`/etc`。自定义目录链接仍被拒绝；内容读取与修改采用相同准入规则。

## Sidecar 页面激活

同一活动会话内可以用 `#ChildPage?argument=id` 打开子页并传递一个商品 ID。
ID 仅限 1 到 128 个 ASCII 字母、数字、连字符或下划线。目标页用唯一的
`PageActivation` 按钮声明 Sidecar 命令。普通链接仍可直接打开页面，
此时若存在激活按钮，则使用按钮声明的参数。链接不能指定命令或携带凭据和表单。
打开带参数的子页时，Host 清空目标页的输入草稿与滚动偏移。返回时保留父页的搜索、滚动位置和焦点。

外部链接仍然只指向根页面。根页面可用 `ExternalActivation` 显式指定
`ui.sidecar.page.open`，将 ID 转交同一会话的子页。子页也必须声明唯一的
`ExternalActivation` 并绑定 Sidecar 命令。转交仅限一次。Host 先核对路由，
再将子页压入导航栈，保留上级页面和返回焦点。打开链接不授予所有权，不安装文件，
也不代替用户确认权限。

## 独立插件 Sidecar

### 所有权与发布边界

插件包准入、SDK 协商、权限、生命周期、离线恢复、业务适配和管理界面全部由
PluginSidecar 承担。宿主不引用插件 SDK，不维护插件专用业务路由。所有 Sidecar
使用同一套版本化、异步二进制宿主 ABI；缺失能力以通用宿主能力补齐，不新增插件转发入口。
账户、实例、设置和平台操作仍由宿主所属服务管理，PluginSidecar 再约束每个插件的权限。
账户凭据不得作为通用状态导出。

主仓 CI 按审核过的完整 Git 提交号检出 Market 和 Plugin 两个独立仓库，分别从源码生成
原生程序。两份源码锁必须指向同一 Host ABI 提交和共享包版本，组件各自保留独立版本。
签名前验证两份映像都来自本次运行、当前主仓提交和目标平台。非发布联编沿用同一套
编译和验证步骤，无需启动器服务凭据或签名密钥。详见[联编与发布输入](sidecar-release-inputs.md)。

PluginSidecar 是可选的已签名发布组件。组件缺失、准入失败、启动失败或退出均不得阻止
启动器启动及核心功能运行；安全模式不执行扩展。发布验证同时覆盖组件存在和缺失的情况。
SDK Beta 发布后，Guest 契约扩展使用不可变 EXP_ID。源码切换本身不代表已发布
Beta，也不代表已验证生产 Market 服务。

插件行为和离线准入规则由独立 [PluginSidecar 仓库](https://github.com/MuXue1230-owo/NexaCL-Plugin-Sidecar)
记录并测试。宿主构建不消费 Guest SDK 包；自动插桩继续覆盖宿主自有程序集，渲染层除外。
渲染器读取状态并发送意图，不直接调用扩展进程。

## 通用宿主业务契约

业务服务通过生成的数字二进制目录公开类型化操作。Sidecar 在自己的进程内解释扩展
契约，宿主不转发 Guest ABI 调用，也不解析 Guest 能力。账户、游戏进程和已提交设置
仍由原生服务拥有，公开投影不含凭据。操作、发现指纹、归属与限制见
[宿主目录参考](sidecar-host-business.md)。

通用 Sidecar 业务 DTO 超过原有单字段 65,535 字节上限时，须协商
`LargeGeneratedDtos`（位 256）。仅 codec 6 可使用，完整值最多 8 MiB。
原有消息编号、基础类型限制和字段含义不变：字段 6 表示总长度，字段 7 起
按顺序承载后续分块。缺块、多块和乱序均拒绝，未协商的连接不得发送或接收
大值。此扩展属于通用传输协议，不增加或更改冻结的插件 ABI 100 操作。

### 接收整合包与通知

已验证且会话有效的 Sidecar 通过[二进制命令 5120](sidecar-host-business.md#modpack-inbox)
提交收件编号、长度与 SHA-256。宿主只在本地收件目录解析编号，持有读取租约并复核
游戏目录和会话，之后调用标准安装流程。收件和安装均不会启动游戏。好友权限、群组与
传输由 Sidecar 管理。Sidecar 的通知显示在右下角任务气泡上方，宿主提示保留在左下角。

### 通用宿主效果目录

基础业务目录（发现操作 255）及其 DTO 指纹保持不变。独立的效果目录
（发现操作 511，操作 512–522）提供不含凭据的账户启动资格与刷新、Java
检查／选择／需求、电源状态、组合预检报告和公开设置定义／校验结果，以及游戏进程停止和世界快照列表。
各目录独立冻结版本和指纹，新增目录不使基础目录客户端失效。接口不含
插件或 SDK 类型。账户刷新在宿主内部读取并检查档案版本，不返回令牌
或启动身份；能力对象和设置校验委托也留在宿主，只传输普通结果数据。

### 会话拥有的动态界面

独立的界面目录（发现操作 767、版本查询 768、替换命令 769）允许已准入的
Sidecar 在激活后替换整组 NXML 文档。宿主使用通信连接确认调用会话，请求
不能指定其他包或会话。初始版本为 0，每次成功替换递增一次；请求必须携带
预期版本，以拒绝覆盖并发更新。确认消息丢失后应先查询版本，不能直接重试。

候选文档沿用已有编译器、页面协商和容量限制，全部编译成功后一次性发布。
编译失败保留原文档及版本；成功替换使旧展示标识失效，并取消其未完成命令。
空文档组撤回当前会话的全部界面。停用会话时撤回展示，重新激活时以新的展示
标识恢复最后提交的文档；断开连接则撤销全部资源。宿主不接收插件 SDK 模型、
插件身份或权限声明。插件专用的模型翻译和准入由 Sidecar 负责，当前仍在迁移。

视图状态目录独立使用发现操作 1023 和操作 1024–1026，不修改原界面目录。
源码采用已有二进制 NXML 文档格式，因此单个文件可超过通用字符串编解码器的
32 KiB 限制。文档模型以严格 UTF-8 传输，先复制和校验，再编译及原子发布。
模型更新保留展示标识、导航和控件身份；源码替换仍撤销旧标识。两者共享同一
界面版本，防止并发覆盖。模型在停用后重新激活时恢复；会话最多保留 4 MiB
模型文本，单文档最多 4,096 项，单值最多 512 KiB。模型只覆盖所属文档的
同名数据，不修改会话镜像或其他文档的数据。

### 会话拥有的表单提交

可选能力 `UiForms`（位 512）允许使用生成 DTO 编码 6 的 NXML 命令接收表单；
原有标量命令保持原格式。生成的二进制信封带模式指纹，包含动作参数和按
Ordinal 顺序排列的输入草稿，不包含插件 SDK 类型、身份或权限判断。

Desktop 在 UI 线程采集调用文档所属展示标识的输入，排除其他页面、宿主控件和
其他展示标识拥有的嵌套挂载。重复或无名称字段使整个提交失败，不静默合并。
每次最多 128 个字段，键最多 256 个字符，单值最多 512 KiB，编码后最多 4 MiB。
大信封还需协商 `LargeGeneratedDtos`。旧展示标识不能提交，撤销展示时取消未完成
的命令。转换为插件动作及模型的逻辑留在 Sidecar。

框架无关的渲染模型、NXML 编译器和 NXML 运行时作为共享包提供，依赖仅涉及
Core、XSR 契约及状态，不引入 Desktop、Avalonia、宿主服务或插件 SDK。
编译器包随附标准组件与样式，构建和发布时复制到 `Ui/Components`、`Ui/Styles`。
Sidecar 使用同一编译器检查插件页面，并自行执行插件专用限制；共享编译器
不会授予宿主 UI 访问权限，也不会绕过准入。

### 会话所有的页面控制

独立页面控制目录（发现 1279，操作 1280–1282）查询实际页面可见状态，并打开或关闭调用 Sidecar 自己发布的普通页面。请求携带文档索引和预期展示版本，不能指定其他会话或全局页面名称；引导页仍由宿主控制。

Desktop 在 UI 线程处理请求，队列上限为全局 64、每会话 8。独立状态脉冲唤醒渲染，不会重新发布过期的页面快照。请求五秒超时；取消、展示退役和 UI 分离均释放排队容量。执行前重新校验会话所有权与版本。锁只保护快照，不在锁内执行 UI 或取消回调。关闭只影响调用方当前可见页面，并恢复仍然有效的返回页。服务依赖异步端口，协议不携带插件 SDK 类型；本次扩展不更改 guest ABI，也不意味着发布 SDK Beta。

### 会话所有的确认请求

独立确认目录（发现 1535，查询 1536）接受纯文本标题和 UTF-8 详情，返回用户的明确选择。宿主将请求绑定到已认证的 Sidecar 会话，在宿主标题中展示包身份，并提供确认与取消控件。插件动作、权限和确认策略留在 Sidecar。

请求不能替换已有对话框；UI 不可用或已有模态框时返回拒绝。取消、会话退役、UI 分离及两分钟超时均撤销对应对话框。反馈服务通过线程安全快照交给渲染器，IPC 线程不修改 UI 实体。外部文字按原样显示，不进入翻译或标记解析；详情最多 256 KiB UTF-8，标题最多 256 字符。

## 通用 Sidecar 系统交互

独立发现的 Shell 目录为已认证的原生 Sidecar 会话提供 HTTPS 导航、显示目录和
显示器查询。Desktop 通过异步委托向 Composition 绑定平台操作；Composition
不引用渲染器或插件 SDK。绑定拥有取消生命周期，UI 解绑会取消尚未完成的请求，
旧回调不能继续使用。执行前验证输入与会话，成功应答前再次验证调用方和绑定。
结果不确定时不得自动重试。仅接受不含用户信息的 HTTPS 地址和已存在的绝对目录
路径；显示器结果在编码前检查数量和字段。插件权限、文件授权与确认由 Sidecar
负责，已有目录和插件 ABI 保持兼容。

## 通用 Sidecar 主题配置

独立的 ThemeOptions 目录提供保存、重置和导入。Desktop 继续负责主题候选校验及
样式、渲染和外观的一致激活，Composition 通过异步委托绑定操作，不引用插件 SDK。
请求携带预期配置版本；插件权限、确认、文件授权和 NTP-options 文件解析留在
Sidecar。导入在 IPC 中使用主题 ID、配置版本和选项值等类型化字段，不发送 JSON
命令。Desktop 在激活前依据实际准备的候选再次验证导入头部，失配时释放候选。
UI 解绑会取消未完成请求，丢失应答不能触发自动重试。主题降级、资源准入、安全
模式和持久化规则继续由原有主题逻辑执行。预览及其会话退出恢复另有生命周期
契约，不包含在本配置目录中；已有目录及插件 ABI 100 保持兼容。

## 按会话回收主题预览

主题激活使用独立的通用 Sidecar 目录。持久激活由 Desktop 提交，不因回复丢失而撤销。
预览在调用 UI 前绑定到已认证会话的本次激活周期，与 NXML 页面生命周期分离。
调用方提供递增且不可重用的预览编号；结束未知编号也会推进编号水位，阻止迟到请求重新创建已结束的预览。
取消、会话退出和 UI 解绑会等待正在进行的激活，再结束对应的原生预览身份；旧清理不能撤销用户后来的选择。
若用户操作中断恢复，Desktop 会在该操作后重新核对预览身份，既不留下失败切换前的旧预览，也不撤销成功的新选择。
尚未完成的原生操作持续占用有界容量，清理使用独立时限并报告失败。退出时有界等待清理，窗口停止渲染后的原生资源仍由 Desktop 负责释放。
插件计划、授权、确认、句柄及逐插件回收均留在 Sidecar。结果不确定时只发送幂等结束请求，不重试激活。
现有宿主目录和插件 ABI 保持不变，生产 Worker 的组合切换仍单独进行。

## 通用 Sidecar 通知

通知使用独立通用目录。宿主校验当前 Sidecar 激活身份、受限纯文本和三级通知类型，
再交给现有反馈服务；宿主添加真实 Sidecar 包名，调用方不能覆盖来源或传入标记、
本地化键、原生动作及回调。成功回复仅表示反馈服务已接收，不表示画面已经显示。
现有到期、去重及 200 条容量规则继续生效。
本地绑定只同步提交到线程安全反馈服务，跨进程请求仍为异步；提交前后核对取消、
会话及绑定状态。已接收的通知不因应答丢失而撤销，也不能自动重试。插件身份、权限、
动作限制及文本转换留在 Sidecar，应用层等待异步适配器完成后再返回；ABI 100 不变。

## 通用 Sidecar 文件选择

文件选择通过独立发现的通用宿主查询提供，不引入插件 SDK 类型。宿主验证
Sidecar 的当前激活会话，打开文件、目录或保存对话框，并在标题中加入经过
验证的 Sidecar 包名。调用方的字面标题最多为 256 个 UTF-16 代码单元，扩展名
筛选项最多 32 个。返回值是严格 UTF-8 编码的本地绝对路径；未选择时返回 null。
路径使用字节字段传输，保留最多 32768 个 UTF-16 代码单元的路径支持，不受既有
通用字符串 32 KiB 限制影响，也不修改原有协议指纹。

所有 Sidecar 会话和 UI 绑定共同使用一个原生选择名额，不排队。会话退出、
UI 绑定替换或两分钟请求期限到达时，请求及时取消，但名额仍保留到原生操作
真正结束。操作系统对话框可能无法立即关闭；迟到的选择会被丢弃，不授予文件
访问权限。迟到的异常同样会被观察并处理，新绑定不能绕过尚未关闭的旧对话框。

插件身份、权限、不透明文件句柄和取消语义由 Sidecar 负责。Sidecar 必须等待
宿主响应，并在授予路径前再次检查调用是否取消，不自动重试打开对话框。
插件 ABI 保持不变；生产 Worker 的切换另行完成。

## 通用 Sidecar 剪贴板传输

剪贴板通过独立生成的宿主目录和既有双向请求通道提供，需要协商
`LargeGeneratedDtos`。现有流接口面向宿主调用 Sidecar，不改变其方向和语义。
文本上限仍为 65536 个 UTF-16 代码单元，使用严格 UTF-8 字节传输；PNG 保留
16 MiB 编码大小、单边 4096 像素及 4 × 1024 × 1024 像素总量限制。图片按最多 256 KiB
分块传输，校验声明长度、追加偏移和 SHA-256，不要求整张图片放入一帧。

每个经过验证的激活会话拥有独立、严格递增的正数传输编号。Sidecar 在发出
开始请求前分配编号，并串行提交开始请求。释放未知编号也会提高会话的编号
水位，阻止迟到的开始请求重新创建已放弃的传输。水位跨 UI 绑定替换保留，
随激活会话退出而清除。释放操作只影响自身会话且可重复；读取分块可以重复，
追加必须匹配下一个偏移，写入提交只能使用一次。

全局最多保留八个传输，每个激活会话最多两个，预留传输存储最多 64 MiB，
同时最多执行一个原生剪贴板操作。每个传输两分钟后自动过期，不依赖后续请求
触发回收。取消、会话退出和 UI 解绑也会回收传输。仍在分配缓冲区或等待原生
回调的操作，在实际结束前继续占用额度，不能通过取消请求绕过限制。原生回调
和取消回调均在传输锁外执行。

读取完成后提供不可变快照；写入先暂存内容，在完整性、摘要和 PNG 大小校验
通过后才调用一次原生接口。null 文本和空文本不同；文本为 null 且没有图片时
清空剪贴板。取消或丢失写入回执不代表原生操作未发生，因此不自动重试或恢复
旧内容，以免覆盖其他应用随后写入的数据。

插件确认、权限和不透明图片句柄由 Sidecar 管理。Sidecar 在使用结果前再次
检查调用是否取消，并通过独立且有时限的清理请求释放已知编号，包括开始请求
回执不确定的情况。清理失败会报告，宿主过期回收提供最终资源上界。既有插件
ABI 100 和旧宿主目录保持不变。


### 通用 Sidecar 运行上下文与就绪状态

Context 目录使用发现编号 3327 和快照查询编号 3328，提供启动器版本、以严格
UTF-8 字节编码的绝对数据目录，以及相互独立的业务启动阶段和原生窗口可用状态。
契约不包含插件目录、权限、激活策略或 guest ABI 类型。通过认证的原生 Sidecar
可根据数据根目录维护自己的兼容布局；这不授予 guest 文件访问权限，guest 存储
隔离仍由 Sidecar 负责。

正常启动准备完成后，业务阶段才从 Composing 进入 Ready；Stopping 为终态。
原生窗口在尚未连接、隐藏预热和关闭后均不可用，失去焦点或收至托盘不会改变
可用状态。快照仅描述查询时刻，不能保证后续操作成功；调用方仍须处理取消和
不可用结果，并随激活结束终止恢复。无界面的 shell 校验不发布 Ready。关闭时
先进入 Stopping，再释放控制器。Sidecar 激活不得等待恢复完成，否则会与宿主
等待 Sidecar 初始发现的流程形成循环依赖。

调用方通过带取消和有界退避的只读查询等待所需条件；宿主不负责调度插件恢复。
生产插件恢复入口在 Worker 整体迁移完成前保持唯一。此独立目录不改变既有宿主
指纹，也不修改已冻结的 guest ABI 100。


### 界面提交确认与可观察快照

Sidecar 界面替换成功返回前，会提交本会话的修订号和租约归属。
`CapturePresentation` 与命令准入立即读取这份权威状态，已退役的曝光标识
不能继续接受输入。共享的 `XsrNxmlModuleSnapshot` 则是合并发布的界面投影：
当另一发布者仍在通知观察者时，操作可以先返回，再发布新的不可变快照。
读取方应等待预期的投影，不能把提交确认当作所有观察者均已处理完毕的保证。
发布与取消回调仍须在归属锁之外执行。

### 通用 Sidecar 模态文档

模态文档通过协商后的 `Dialogs = 1024` 能力启用，沿用 schema 3 的 NXML 源码包，
新增 `Dialog = 9` 操作；既有操作值与编码保持不变。文档必须使用与目标键一致的
Page 根节点，会话内独立文档目标不得重复。模态文档不参与普通页面导航和首次
引导。独立的 DialogControl 目录使用发现编号 3583、状态查询 3584、打开与关闭
命令 3585/3586，不改变既有目录指纹。

命令指定当前认证会话的文档索引及预期界面修订号。宿主把工作排入 UI 队列，
绑定取消、会话及源码退役，并设置五秒截止时间；全局最多 64 项，每会话最多
八项。UI 线程执行前再次验证归属与修订号。全局最多打开 16 个模态文档，每
会话最多八个。状态查询只返回本会话模态文档的打开状态，不传递 CLR 视图、
插件身份、权限或插件 SDK 对象。

宿主负责模态外框及关闭按钮，并用认证后的 Sidecar 包名标明来源。宿主确认
始终位于 Sidecar 内容上方；宿主模态界面或首次引导占用界面时，拒绝新打开
Sidecar 模态窗口。只有当前模态层的输入可被接受，表单继续按文档曝光标识隔离。
模型更新保留打开状态与输入草稿；源码替换、会话退役及 UI 解绑会关闭对应窗口
并取消排队工作。Sidecar 通过状态查询获知原生关闭，自行处理业务生命周期，
宿主不适配插件对话框。

此共享契约增量使用高于 `0.1.0-alpha.17` 的新包版本。新契约、桌面行为与干净
包源验证完成前，消费者继续固定到原有不可变源码与版本。

模态输入检查和提交生命周期沿呈现层级查找，覆盖挂载组件的独立根节点。
`NxmlPresentationCoordinator.GetPresentationParent` 不依赖上一帧渲染缓存：
追加、前置和替换内容回到挂载目标，相邻插入内容回到目标的父节点。
表单字段仍按原始文档归属隔离，关闭对话框同时阻止嵌入组件提交并取消其待处理请求。

### 文档集合更新时保留未改变的文档

现有 `ViewState.Replace` 继续撤销整组文档，不改变原有语义。新增独立的
`ViewReconcile` 目录（发现 3839、命令 3840），要求协商
`RetainedDocuments = 2048`，共享包升级到 alpha 19，已有目录指纹保持不变。

请求包含预期会话修订号和有序候选列表。候选项可以保留上一组中的唯一文档
索引，此时不能另带源文件；也可以用索引 -1 提供新源文件。每项都提供完整的
文档模型。宿主只从当前认证会话解析保留项，校验整组来源、模型、预算和独立
目标唯一性，并在全部编译成功后原子提交。保留项重新排序可以改变索引，但
不会改变呈现标识。

文档集合与每个文档分别拥有取消生命周期。集合变更取消旧的控制快照，防止
排队请求复用过期索引；只有删除或替换的文档取消其待处理动作。保留项继续
保有输入草稿、导航标识和模态窗口状态。取消回调与状态发布始终在归属锁外
执行，候选校验失败不影响原有集合。会话结束和原有整组替换仍撤销全部文档。

Sidecar 必须将此操作与其他呈现操作串行执行。宿主不会因协调文档集合而
重新打开窗口，因此新增内容不应影响其它窗口，也不会重新打开玩家已关闭的
窗口。插件视图引用、动作令牌及插件生命周期策略继续由 PluginSidecar 管理。

### 会话拥有的键盘快捷键

独立 ShortcutControl 目录（发现 4095、命令 4096）按预期呈现版本原子替换
调用 Sidecar 自己的快捷键集合。每项指定自己拥有的普通页面或挂载文档、
有界手势字符串、已注册的 GeneratedDto 命令和不透明参数。宿主在确认前
解析当前文档身份，不接收插件命令 ID、权限或插件作用域。共享包升级为
alpha 20，现有目录指纹与协商功能位保持不变。

快捷键回调沿用 UiForms 信封，表单字段为空。运行时增加独立的文档回调
分发入口，只能调用当前会话已注册的 GeneratedDto 命令，不能调用宿主命令；
普通标记分发仍要求命令在该文档内声明。文档移除取消未完成的回调，保留
文档在模型更新、增添或重排期间保留绑定，界面解绑移除全部快捷键。

宿主按键处理优先。快捷键只作用于当前普通页面下的可见内容；引导、模态
窗口或文本输入期间不触发。手势去除首尾空白后按平台文本进行 ordinal
忽略大小写匹配。冲突依次按 Sidecar 包名、会话 ID、绑定顺序解决。同一
绑定执行期间消费重复按键而不重复调用。每会话最多 64 项、每次界面绑定
最多 512 项、最多并发 16 个回调，沿用十秒动作期限。注册队列沿用全局
64 项、每会话 8 项和五秒期限。插件动作校验及具体注册的失效由 Sidecar 负责。

## 原生 Sidecar 的通用光栅图像呈现

原生 Sidecar 可上传有界 PNG 资源，并将其绑定到自己已发布 NXML 文档中的
Dynamic 插槽。独立 RasterControl 目录使用 4351 发现接口及 4352–4356 操作，
依次提供开始上传、追加分块、封存、完整绑定集替换和释放。接口使用生成的
二进制 DTO，并以已认证会话确定调用者。宿主只接收像素、文档序号、作用域键、
逻辑尺寸和已注册回调，不接收插件绘图指令、SDK 句柄或插件权限。

单个上传最多 16 MiB，分块按顺序追加，每块最多 64 KiB。资源就绪前校验
SHA-256、PNG 格式和像素尺寸。包括未完成上传在内，每会话最多 16 个资源及
64 MiB，每个 UI 附着实例总计最多 64 个资源及 128 MiB。未绑定资源 30 秒后
过期；会话退出和 UI 卸载会独立清理资源，不依赖后续请求。仍被绑定的资源
不能直接释放，必须先从绑定集中移除。

完整绑定集替换要求当前呈现修订号和调用者自己的文档序号。每会话最多八个
画布、八百万像素；每个 UI 附着实例最多 64 个画布、三千二百万像素。逻辑
宽高必须为 1–2048 范围内的有限值，向上取整后须与 PNG 尺寸一致。每个目标
必须是唯一且属于该文档的 Dynamic 插槽。全部验证通过后才显示新绑定集；
拒绝请求时保留原集。模型更新及保留的源文档维持绑定，已移除的呈现标识
则终止其资源和待处理输入。

光栅节点由宿主创建和管理。只有当前页面或最上层模态窗口内可见、可用的
目标节点能够回传输入。回调必须属于调用会话并使用生成 DTO，内容仅含有界
原生观察字段，不携带页面输入草稿。每个画布最多一个在途回调及一个合并的
最新事件；丢弃中间观察时报告 gap 标记。文档、弹窗和 UI 生命周期均取消
在途调用。原有快捷键的空字段回调保持兼容，不新增插件 ABI 或 SDK EXP_ID。

## Sidecar 会话独占的 HTTP 交换

宿主通过生成的二进制通用接口提供 HTTP 交换，复用已有网络客户端，继承已提交的
代理、PAC、DNS、IP 优先级和服务提供方策略。插件权限、确认、插件身份和插件级
配额仍由插件 Sidecar 负责；通用接口不引用插件 SDK。

上传体有大小上限并分块传输；请求只发送一次，响应按偏移顺序读取并显式释放。
发送或读取结果不确定时不自动重放。下载保持流式传输，不整体缓存响应。空闲超时
与会话退出会取消交换；正在退出的交换在操作和清理完成前继续占用配额。日志不
包含请求头或内容。接口只要求 HostRequests 和 BinaryPayloads，不依赖界面就绪。

## 独立 Sidecar 切换后的插件边界

宿主不再包含插件内核、包加载器、Guest ABI 适配器或插件 UI 控制器，也不在构建或
运行时引用 `Nexa.Plugin.*`、`PluginSidecar.*` 程序集。插件的准入、权限、业务翻译、
存储、离线恢复和界面均由独立 Plugin Sidecar 负责。插件导航通过通用 NXML 扩展注册，
宿主没有固定插件页面或专用包选择器。

Sidecar 缺失、被禁用或启动失败不应阻止宿主普通功能组合；安全模式在通用会话边界
禁用 Sidecar。宿主仅提供经过身份验证、具有版本的通用业务和界面 ABI，包括使用
宿主网络配置的 HTTP 通道。旧的内嵌插件集成测试随旧所有者移除；Guest 行为由
Sidecar 测试负责，宿主继续验证通用契约、资源归属、界面路由和生命周期。

### 快速联机和房间语音

陶瓦仍为默认模式。快速联机只接受已登录且已加入该房间的成员。房主主动指定本机
Java 版游戏端口，加入方的临时入口仅监听本机回环地址。快速联机期间，启动器暂停
局域网发现并取消进行中的监听，不向局域网广播入口。优先尝试两个方向的 IPv6 和
IPv4 直连，TLS 临时证书指纹经认证通道交换。无法直连时可通过 WSS 中继继续游戏。
快速模式的网络连接和房间语音限定 TLS 1.2 或 1.3，本机游戏通过回环端口接入。
启动器暂停自身的局域网探测，不接管游戏内置的扫描和开服行为。房主在游戏中
选择「对局域网开放」时，同一局域网的其他玩家也可能直接连接原世界。

宿主私有命令 5121 仅向当前已验证的 Market 会话开放。命令只传版本号、递增租约号
和操作码或本机端口，由宿主解析所选实例。托管和原生 Minecraft 管理服务使用同一
受限 NBT 操作，核对文件版本后插入临时条目。退出、取消和会话失效时回收原条目，
保留玩家的其他服务器和编辑。详见[临时联机服务契约](sidecar-host-business.md#temporary-multiplayer-server)。

房间语音默认关闭。收听和使用麦克风分别授权，麦克风每次开启都要单独确认。
音频仅在房间通道内传递，不进入宿主 IPC、状态、日志、通知或持久化存储。
未登录的陶瓦访客可以继续联机和文字聊天。

### Sidecar 发布

发布流程要求两份审核过的源码锁和各目标任务生成的两份原生映像。
六个平台的更新目录必须包含相同组件，macOS 打包不得改变已签名的 Sidecar 字节。
这两个组件在运行时仍可选，其 SDK、原生库和 UI 资源不进入宿主项目的依赖关系。

### 原生 Sidecar 间的认证服务调用

通用中转器仅允许绑定已准入组件显式声明的 `sidecar.service.*` 二进制 Query，
普通 UI 查询和命令不对其他组件开放。绑定时解析数值注册编号，并固定调用方与
接收方的激活会话。调用只携带会话拥有的租约编号及最多 60 KiB 的不透明数据；
宿主附加经过认证的调用方包名和会话编号，由接收方决定是否授权并解释业务数据。
插件契约、权限、授权包和安装逻辑继续由 Sidecar 负责，不进入宿主。

每个调用方最多 32 个绑定，全局最多 256 个；空闲两分钟即失效。每个绑定最多
一个调用，全局最多 64 个并发调用。撤销后的预留额度在已接纳工作退出后释放；
任一会话退出均取消调用，且不得在持有注册表锁时执行取消回调。结果不确定的调用
不自动重试。扩展采用独立的生成式二进制契约和能力发现，不修改已有协议字段或
已冻结的 guest ABI。
