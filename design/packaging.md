# 打包流程与格式约束

[产品总览](README.md) · [安装体验](installer.md) · [可解析的配置样例](kapsel.example.json)

## 方案与输入

方案文件建议命名为 `kapsel.json`，保存在项目根目录。示例是拟定的数据契约，路径、证书别名和域名均为占位值，需替换为实际项目值。示例覆盖五个平台，工作台示意图只显示 Windows 目标组。

- `projects` 按 `desktop`、`android`、`ios` 保存可发布的 `.csproj` 路径 `path`。只需提供所选目标的入口；旧方案的 `project` 对应 `projects.desktop.path`。导入 `.sln`、`.slnx` 或目录时，先静态读取文件，按 `OutputType`、目标框架（TFM）、AwAUI 包引用或项目引用列出候选。排除共享 UI 类库；有多个匹配框架时要求选择并保存为 `framework`。项目求值、还原、编译均可能执行项目代码，只有用户确认信任项目后才运行。参考 [AwAUI 项目结构](https://awaui.com/docs/project-structure.md)。
- `product` 是共用元数据，目标可单独保存系统身份。显示名允许修改，升级身份默认锁定。变更安装范围、应用 ID、包名或签名发布者时提示可能影响升级。版本不满足目标规则时明确要求修正，不能截断预发布标记冒充正式版。
- `components` 定义额外内容，核心隐含为必装。安装版按 ID 指定 `required`、`selected`、`unselected`、`excluded`，任务使用 `hidden`、`selected`、`unselected`。固定包用 `include` 白名单。未引用的额外内容默认不打包。拒绝重复 ID、未知引用、重复目标、越界路径、链接逃逸和目标文件冲突。相对路径以方案所在目录为基准，额外内容复制到各格式的资源根目录。
- `targets` 以 `(format, rid, channel)` 区分。Windows、macOS、Linux 使用 `desktop` 入口；`android-*` 与 `ios-*` 分别使用对应移动入口。禁止不匹配的格式与运行时标识符（RID）。`ipa` 必填 `channel`，其余示例格式由格式确定渠道。`appInstaller` 必须附属 MSIX。`signingProfile` 只存别名，证书、密钥和公证凭据保存在操作系统或 CI 的凭据服务里。近期列表、工具绝对路径和窗口偏好留在本机，配置不包含敏感值。打开高于当前支持的方案版本时只读，避免丢字段。

### 0.1.3 方案兼容性

- `disabledTargets` 仅保存停用的目标，`targets` 才是实际构建清单。两者的 `(format, rid, channel)` 必须全局唯一。
- 移动入口支持 `displayVersion` 覆盖共用显示版本，支持 `lastReleasedBuild`（字符串）校验 Android `versionCode` 或 iOS `buildNumber` 的递增。未提供历史值时不推断商店发布状态。
- macOS 目标的 `entitlements` 为项目内 XML plist 相对路径。`notarize` 默认关闭，明确启用后才上传 Apple；`signingProfile` 对应环境变量仅提供本机钥匙串别名和身份引用。
- 构建记录的 `footprint` 记录 Windows 安装版未压缩的核心与各组件字节数，区别于最终压缩包的 `files[].bytes`。
- `publish.mode` 表示默认桌面发布模式：`selfContained`、`singleFile`、`nativeAot`；目标可选 `publishMode`。`Target.Mode()` 是唯一有效模式来源，`portableExe + selfContained` 自动解析为 `singleFile`。移动平台忽略全局桌面模式并禁止逐目标桌面模式。CLI 的 `--mode` 是本次运行覆盖，优先于目标设置。对静态可读取、无条件设置的项目 `<PublishAot>true</PublishAot>` 保守阻止非 NativeAOT 发布，避免看似成功但模式错误。
- `target.executor` 可为 `auto`、`local`、`github`、`selfHosted`，默认 `auto`；`target.runnerLabel` 只用于受限字符的可选自托管 Runner 标签。`remote.repository` 是唯一定位符 `owner/repo`，`remote.ref` 是仓库已有分支或标签，`remote.workflow` 仅为 workflow 文件名；不保存 GitHub 令牌。

### 构建环境与架构

- 保持 schemaVersion 1。桌面新增 `win-arm64`、`linux-arm64` 和 `osx-universal`，与原有架构共享格式目录。每个目标保留独立标识、组件策略、签名及输出目录，安装体积缓存按 RID 隔离；旧的无 RID 安装测量视为 `win-x64`。架构筛选不改变启用状态。
- `Toolchain.InspectAsync` 只在主动检测时查询版本与安装位置，按目标聚合去重。检查当前目录的 .NET SDK 选择、目标框架下限、移动工作负载、平台工具与编译器。工作台异步检测，可按目标和状态筛选；取消或切换项目后丢弃过期结果。安装命令和下载地址只供复制，不自动执行。`doctor --json` 中 `required` 区分必需和可选工具，`targets[].problems` 说明架构、工具与构建位置的阻塞原因。签名材料、项目有效性及远程账号另由 `check`、`probe` 验证。
- 工作流按 `arch` 和完整目标 ID 求交。Windows ARM64 使用 `windows-11-arm`，Linux ARM64 使用 `ubuntu-24.04-arm`；自托管桌面目标按 CPU 限定，Universal 可在两种 Mac 上构建。移动端 CPU 是设备架构，不限定宿主 CPU。Runner 在注入签名变量之前执行 `doctor --ci`，`doctor_only` 仅执行环境诊断及必要的 SDK、CLI 准备。
- Windows 的 Inno Setup 架构标识为 `x64compatible` / `arm64`，MSIX 处理器标识为 `x64` / `arm64`；`.appinstaller` 文件名和下载链接分架构隔离。Linux DEB 和 AppImage 使用各自的架构命名。Windows、Linux 的 NativeAOT 与 Linux AppImage 当前要求同系统同 CPU；普通自包含、单文件按下述交叉发布规则处理。
- Windows NativeAOT 的 `doctor` 与 `check` 分开检测 `msvc-<arch>` 编译工具和 `win-sdk-<arch>` 链接库。依次查询 `WindowsSdkDir`、已登记的 `KitsRoot10` 和默认 Windows Kits 目录；同一个 SDK 版本下必须同时具有目标架构的 `um/<arch>/kernel32.lib` 与 `ucrt/<arch>/ucrt.lib`。只做自包含或普通单文件发布不要求这些库。`ISCC` 也支持当前用户的 `LocalAppData/Programs/Inno Setup 6`。

### 主机兼容与路由

运行时兼容和打包器格式能力必须分别检查。`nativeAot` 不能跨 OS 原生编译：Windows 目标由 Windows runner 构建，macOS 目标由 Mac，Linux 目标由 Linux。Mac 可本地交叉发布 Windows self-contained `portableExe` / `portableZip`，CLI 加 `EnableWindowsTargeting`，输出应为 PE32+，不需运行 EXE 以验证容器格式。`portableExe` 必须是单文件且不能包含外置组件；portable ZIP 容纳普通依赖和资源。Mac、iOS 签名、公证和原生打包仍要 Mac 工具。安装器、MSIX 与 Authenticode 仍要 Windows。Linux tar.gz 可在 macOS/Linux 生成并保留 Unix 执行位；从 Windows 不生成可执行 Linux tarball。

`auto` 的决策只根据 target/RID、模式、格式限制和是否有明确的远程仓库：可以交叉发布就本机执行，否则在有 repo 配置时选 GitHub Actions；无 repo 时 `check/plan` 给出准确原因。用户选 `local` 时无法满足的目标阻塞并给对应宿主系统；选择 `github` 总在 GitHub 托管节点；`selfHosted` 只用生成文件中的 `[self-hosted, OS, architecture, optional-label]` 静态标签。目标级 `executor` 能固定位置，不覆盖目标平台。计划输出必须包含 mode、executor、runner、reason。环境变量、签名私钥不进入构建参数、方案或日志。

### GitHub Actions 派发与 CI

“CLI 与 CI”划分为命令行、GitHub Actions、远程构建三个标签。命令行展示实际路由，工作流展示预置 Runner；远程连接检查与派发独立。`check` 仅离线预检，`probe` 通过 `gh api` 查询 GitHub.com 用户、工作流启用状态和目标 ref 的提交，不触发构建。修改仓库或切换方案时取消过期的连接检查。

`workflow` 为每个目标生成独立 job，固定 RID、格式、Runner 与工具版本。派发需显式授权；先检查工作流和目标提交，再传入 `expected_commit`、随机 `request_id` 和规范化方案 `recipe_hash`。`github.sha` 与预期不一致时不分配 Runner。仅在 `run-name` 匹配请求 ID 且 `headSha` 相符时跟踪、取消或下载，不选择最新运行。Runner 以环境变量接收摘要和模式，不将工作流输入插入 shell。CLI 使用 `--ci --executor local` 校验方案，禁止递归派发。若远程取消未确认，显示请求 ID 供人工核查。

**交付协议**：普通文件和清单直接上传。APP、IPA、AppImage 在 `build --ci` 中使用 .NET PAX 写入 `delivery.tar.gz`，归档根目录就是该目标的交付目录，包含同一份 `manifest.json`。工作流只上传归档和外部清单，避免再次上传解引用后的应用目录。IPA 是文件，旁边必须有同名 `.xcarchive/Info.plist`；MSIX 启用更新时必须同时交付 `.appinstaller`。

**回收**：暂存目录中核对唯一清单、请求目标、应用、版本、发布模式与签名配置。归档限制为 4 GiB 解压内容和 10 万个条目；拒绝硬链接、特殊文件、越界路径和未声明文件。核对内外清单、长度与 SHA-256 后，才恢复指向同一应用包或归档内实际文件和目录的相对链接。全部验证通过后再原子移动，失败清理暂存目录。摘要用于校验传输完整性，不替代签名和信任判断。

## 从项目到文件

1. **生成计划**：检查 SDK 与 `global.json`、目标框架、宿主系统、工具版本、源文件、签名、磁盘空间和文件名冲突。显示“就绪 / 可编辑，需其他系统 / 需修复”。按前述路由分配桌面目标；Android 检查本机 .NET Android 工具链，iOS 要求 Mac 和兼容的 Xcode。
2. **发布应用**：`publish.configuration` 适用于全部目标；`publish.mode` 仅限桌面。桌面自包含模式默认用 `dotnet publish <项目> -c Release -r <RID> --self-contained true -o <隔离目录>`。多框架时加 `-f`。单文件、普通自包含和 NativeAOT 不共用输出。显式启用 AOT 用 `PublishAot`，不套用示例仓库的 `NativeAot` 私有开关。通过 `CopyOutputSymbolsToPublishDirectory=false` 将 PDB、dSYM、dbg 留在构建目录，避免进入交付目录。参见 [AwAUI NativeAOT](https://awaui.com/docs/native-aot.md)。移动端直接按下文的 .NET 移动工作负载发布，按渠道隔离中间目录与签名输出。
3. **装配目标**：桌面输出复制到各自暂存目录，保留本机库、资源、字体和可执行权限，按格式应用固定内容或生成安装器文件映射。移动资源在编译封装前纳入对应项目的构建项，禁止向已签名的包追加文件。校验入口、图标和版本，记录相对路径和体积。禁止打包输出目录自身。
4. **封装与签名**：由格式适配器编排签名时机，支持先签内部文件再签外层容器。工具通过参数列表启动；日志隐藏凭据和敏感地址参数。构建失败按目标隔离，上游失败时下游明确显示跳过原因。取消时终止对应子进程并清理本次暂存目录，保留之前交付件。
5. **校验交付**：验证最终文件、身份、签名和校验值后移入 `artifacts/<版本>/<批次>/<RID>/<格式>/`，显式指定渠道时追加 `<channel>/`，避免两份 IPA 相互覆盖。记录 `manifest.json`（输入摘要、工具版本、文件名、字节数、SHA-256、签名与验证结果）和日志。失败可在修复后重新检查并重试。分别展示“已生成 / 已验证签名 / 已实机安装 / 线上更新已验证”，未执行的检查不得置为通过。

## Windows

**安装 EXE**：用 [Inno Setup](https://jrsoftware.org/isinfo.php) 的编译器生成安装器，采用本机已安装工具，版本和分发许可在集成前确认。先签应用程序和需要签名的自有二进制文件，再编译并签安装器，校验卸载器签名配置。无证书时允许生成显式标注的未签名测试版。安装流程见[工作台说明](installer.md)。

工作台、CLI 和 Runner 的 `doctor` 识别用户级、机器级和已登记的自定义 Inno 安装位置。若 `ISCC.exe` 版本资源为 `0.0.0.0`，仅使用安装目录匹配的卸载登记版本；已知低于 6.3 的版本同时阻止 `check`。托管 Runner 的安装版 job 校验固定版本下载包的哈希、签名和发布者，自托管和仅诊断 job 不执行此步骤。

**绿色 EXE**：单独发布，常规 .NET 自包含模式启用 `PublishSingleFile`，按依赖情况评估 `IncludeNativeLibrariesForSelfExtract`；NativeAOT 路径直接检查最终输出。将符号文件另存后，只有单个 EXE 脱离发布目录仍能独立启动、加载界面与所需资源，才通过单文件验收。缺少运行测试时标为“待验证”。若仍依赖外置文件，列出文件及用途，提供明确改选 `portableZip` 的操作。自解压可能写临时目录，应用数据位置仍由应用决定。参考 [.NET 单文件发布](https://learn.microsoft.com/en-us/dotnet/core/deploying/single-file/overview)。

**MSIX**：根据真实入口、架构和图标生成 `AppxManifest.xml`，检查桌面应用所需声明、最低 Windows 版本及应用是否依赖写安装目录。用 Windows SDK 的 [MakeAppx](https://learn.microsoft.com/en-us/windows/win32/appxpkg/make-appx-package--makeappx-exe-) 打包，SignTool 签名和验证。[签名证书](https://learn.microsoft.com/en-us/windows/msix/package/signing-package-overview)的主题须匹配清单 Publisher，目标设备须信任证书。直发安装包缺签名则阻塞，测试证书必须说明信任前提。升级保持 Name 和 Publisher 一致，四段数字版本递增。

按比例将 PNG 图标缩放到 44、50、150 像素的透明方形画布。禁止组件和发布目录占用 `KapselAssets`、清单、签名或块映射等保留路径。正式构建在 `CurrentUser\My` 定位指定的签名证书并核对主题，主程序与最终包均经过 `signtool verify /pa`。接收远程产物时，除校验交付清单和摘要外，还从包内核对身份、应用入口和签名结构，并比对 `.appinstaller` 地址与更新策略。结构检查不能替代 Windows 签名信任验证。

**App Installer**：仅对已成功封装并签名的主包生成。首版按架构各用一个稳定 HTTPS 描述地址与一个版本化主包地址。以样例为例，`Leaf-x64.appinstaller` 的 `MainPackage` 从最终 MSIX 回读 Name、Publisher、Version 和架构，禁止手填重复值。描述文件版本独立递增；首版只提供启动时检查更新，默认间隔 24 小时。按目标 Windows 版本校验 XML 命名空间和可用属性。部署后再验证实际 URL、响应类型、证书信任以及旧版升级。参考 [文件定义](https://learn.microsoft.com/en-us/windows/msix/app-installer/how-to-create-appinstaller-file)、[更新策略](https://learn.microsoft.com/en-us/windows/msix/app-installer/update-settings)。

### 证书和更新渠道

证书管理仅针对 `CurrentUser\My`。桌面和 CLI 共用当前用户的指纹绑定，环境变量优先；CI 仅使用显式注入的变量。检查叶证书用途、可签名标记、关联私钥、有效期、离线链及 MSIX 发布者。绑定与解绑都不改信任库。离线检查不查询吊销状态，签名后仍执行 SignTool 验证。

发布者选择已经签名的交付目录和站点目录。先在独立临时目录核验清单、SHA-256、包身份和系统签名，再加站点写锁。旧版本的名称、发布者、架构、稳定 URL 必须匹配。只接受两个版本都递增、主包地址变化的发布或内容完全相同的重试。先提交不可变包，再同目录原子切换 `.appinstaller`，中断不会让已有描述文件引用半个包。

下载端仅提供专用站点下的两种文件，拒绝目录跳转和链接。只读服务默认不暴露公网，HTTPS 由反向代理终止。线上校验仅访问已配置的地址，拒绝重定向，检查描述文件、HEAD、Range、完整下载、摘要和包身份。结构校验不能替代 Windows 信任判定；发布成功也不能替代系统已升级。CLI、CI 的分工和设置见[操作说明](../README.zh-CN.md#app-installer-更新服务)。

## macOS

按 `osx-arm64` 和 `osx-x64` 生成独立 `.app`。`Contents/Info.plist` 保存 Bundle ID、入口、图标、显示版本和构建号；设置 `MacOS` 入口执行权限并校验资源路径。`osx-universal` 将两种架构分别发布至临时目录，绝不把组合名传给 `dotnet -r`。NativeAOT 用 lipo 合并入口与 dylib 并核对同名公共资源；文件集不一致或资源内容不同则阻止合并。托管和单文件模式不合并可能带有架构特定内容的程序集或单文件尾部，而是由双架构 Mach-O 启动器使用 execv 选择相应宿主并保留参数。合并后核对两个切片、由内到外签名并验证。DMG 展示应用与“应用程序”目录快捷入口，ZIP 保留包结构与权限。

外部分发使用 Developer ID Application，嵌套代码由内到外签名，启用 Hardened Runtime 并核对实际所需权限。DMG 用 `hdiutil` 创建并签名，提交 `notarytool`，通过后对 DMG 装订票据并校验。APP/ZIP 路径以 ZIP 提交公证，通过后装订到 `.app`，需 ZIP 时重新归档再计算哈希。区分公证等待、驳回及成功，保留请求 ID 以恢复查询。参考 [Apple 分发封装](https://developer.apple.com/documentation/xcode/packaging-mac-software-for-distribution)、[公证说明](https://developer.apple.com/documentation/security/notarizing-macos-software-before-distribution)。

## Linux

- **AppImage**：准备 `AppDir`、`AppRun`、桌面入口与图标，用 `appimagetool` 封装，检查执行位、动态库、glibc 基线和 FUSE 环境。根据目标设置 `ARCH=x86_64` 或 `ARCH=aarch64`，检查最终文件 ELF 架构；以 Ubuntu x64 / ARM64 为验证候选，按实测标注支持范围。参见 [AppImage 指南](https://docs.appimage.org/packaging-guide/from-source/native-binaries.html)。
- **DEB**：使用 `dpkg-deb`，将 `linux-x64` / `linux-arm64` 映射为 `amd64` / `arm64`，示例版本 `1.4.0-1`。生成控制字段、依赖、应用目录、`/usr/bin` 启动入口、`.desktop` 与图标；校验所有者和权限。包管理器负责安装与卸载。参见 [Debian 控制字段](https://www.debian.org/doc/debian-policy/ch-controlfields.html)。
- **RPM**：由方案生成 `.spec` 并调用 `rpmbuild -bb`，将 `linux-x64` / `linux-arm64` 映射为 `x86_64` / `aarch64`，文件布局与 DEB 相同。`License` 取自 `product.licenseId`（SPDX），与安装器展示的许可文件 `product.license` 无关。关闭 strip 等后处理，避免损坏 .NET 单文件程序；应用目录内的动态库不对外声明，也不计入系统依赖。
- **系统依赖**：ICU、OpenSSL、X11、Wayland、EGL 等在运行时加载，打包工具无法自动发现，因此 DEB 和 RPM 使用 `LinuxPackages.Defaults`，可由目标的 `depends` 整体替换。RPM 用 soname 声明，并由 `rpmbuild` 补充链接库及 glibc 版本；DEB 不检查 glibc 版本，NativeAOT 应在要支持的最旧发行版上构建。RPM 默认依赖以 Fedora 为准，其他发行版的 ICU 包名可能不同。
- **tar.gz**：保留相对目录、链接与可执行位，附启动方式和依赖列表。只做解压分发，不注册桌面入口。

## Android

**入口与检查**：选用引用 `AwAUI.Android` 的 Android 应用入口，读取实际 `netX.Y-android` 框架、最低系统版本与目标 API。检查 .NET Android workload、Android SDK / Build Tools、JDK 和所选架构的本机库。样例首验 `android-arm64`。核对 `applicationId`、显示版本及正整数 `versionCode`；同一渠道升级要求版本号递增、签名身份兼容。无已发布版本记录时提示人工核对。

**打包**：按实际项目和 TFM 执行 `dotnet publish`，通过 [`AndroidPackageFormats`](https://learn.microsoft.com/en-us/dotnet/android/building-apps/build-properties) 分开指定 `apk` 或 `aab`。在临时构建配置中将选中的帮助文件作为 `AndroidAsset` 加入 `help/`，由应用通过资源接口读取。若文件已由宿主内置，不重复加入；无法移除已内置内容时提示入口约束。移动目标拒绝 `tasks`、安装目录与安装时选装策略。

| 交付渠道 | 签名与验证 | 交付物 |
| --- | --- | --- |
| 直接安装 | 选择应用发布密钥，使用 `apksigner verify` 验证并核对证书，真机测试安装与升级 | `Leaf-1.4.0-android-arm64.apk` |
| Google Play | 使用上传密钥签名，用 `jarsigner` 验证 AAB，使用 `bundletool` 验证结构并生成设备 APK 集进行测试 | `Leaf-1.4.0-android-arm64.aab`，附 Play Console 提交说明 |

启用 Play App Signing 后，Google Play 下发的 APK 使用应用签名密钥，未必与本地直发 APK 相同；不得承诺两种渠道可以互相覆盖升级。参见 [Android 签名](https://developer.android.com/studio/publish/app-signing)、[bundletool](https://developer.android.com/tools/bundletool)。

## iOS

**入口与检查**：选用引用 `AwAUI.iOS` 的 iOS 应用入口，在 Mac 上检查 .NET iOS workload、兼容的 Xcode、iOS SDK 与真机 RID `ios-arm64`。读取实际 `netX.Y-ios` 框架、`bundleId`、显示版本及 `buildNumber`，确保提交构建号满足渠道递增要求。拒绝将模拟器输出作为 IPA 发布。分别核对团队、证书及私钥、描述文件有效期、应用标识和所需权限，缺失时定位到具体字段。

**归档与导出**：按选定的 TFM 与 RID 发布，使用 [`.NET iOS` 构建属性](https://learn.microsoft.com/en-us/dotnet/ios/building-apps/build-properties)配置 `ArchiveOnBuild`、`CodesignKey`、`CodesignProvision`。选中的帮助文件在签名前作为 `BundleResource` 纳入 `help/`，应用从自身资源包读取。保留 `.xcarchive` 和调试符号，按当前 Xcode 支持的渠道导出签名 IPA，再核查包内身份、版本、签名与权限。

| `channel` | 范围和验证 | 交付物 |
| --- | --- | --- |
| `adHoc` | 使用 Ad Hoc 描述文件，确认测试设备已注册且列入文件，在真机验证安装 | `Leaf-1.4.0-140-adHoc.ipa` |
| `appStore` | 使用 App Store 分发配置，检查归档是否符合提交要求。开发者上传 App Store Connect 后才可继续 TestFlight 或商店分发 | `Leaf-1.4.0-140-appStore.ipa`，附提交说明 |

本地导出成功不代表上传成功或审核通过。参见 [Ad Hoc 配置](https://developer.apple.com/help/account/provisioning-profiles/create-an-ad-hoc-provisioning-profile/)、[上传构建](https://developer.apple.com/help/app-store-connect/manage-builds/upload-builds/)、[TestFlight](https://developer.apple.com/help/app-store-connect/test-a-beta-version/testflight-overview/)。

## 分平台验收

Windows 的自动验收分两层：`tests/Kapsel.Tests` 通过 AwAUI Headless 检查工作台、安装组件预览和构建环境；`tests/package_smoke.py --native-aot` 用 CLI 在本机打包临时项目，核对清单、PE 架构和摘要，运行 ZIP 内程序、单文件及 NativeAOT EXE，并确认不同 CPU 的 NativeAOT 请求被阻止。CI 的两种 Windows Runner 都运行这两层。无窗口截图和非交互进程响应不代替以下真实安装、可见窗口及干净环境验收。

另在托管 Windows x64 Runner 上执行安装版和 MSIX 集成测试。`windows_installer_smoke.py --install-fixture` 仅安装随机 AppId 的当前用户示例，核对帮助和桌面快捷方式的四种组合、升级保留选择、卸载清理与用户文档保留。`Kapsel.Tests --windows-msix-smoke` 使用一次性测试证书分别对两种架构进行封装、签名、CMS 内容校验、解包和更新描述比对，不写入系统信任库，也不执行 MSIX 安装。

| 场景 | 必须观察到的结果 |
| --- | --- |
| Windows 安装 | 新安装默认包含主程序和离线帮助，不创建桌面快捷方式。分别测试帮助与快捷方式开关的四种组合；主程序始终可用，升级保留选择，卸载后用户文档仍在 |
| Windows 绿色 | 在没有 .NET SDK、没有发布目录的干净环境启动；包含空格与中文的路径可加载资源。强制外部依赖时不能报告独立 EXE 成功 |
| MSIX 更新 | 用实际 HTTPS 地址安装 1.4.0.0，换成 1.4.1.0 验证按策略更新；Publisher 错误、缺包、旧版本或证书不可信时能定位原因 |
| macOS | 两种架构分别从带下载隔离属性的副本拖入应用程序后启动；验证签名、公证和 Gatekeeper，缺资源时不通过 |
| Linux | 在记录的干净发行版运行 AppImage 与 tar.gz，完成 DEB、RPM 安装、升级、卸载（`tests/linux_packages_smoke.py`）；检查桌面图标、缺库提示和用户数据 |
| Android | 签名 APK 在 ARM64 真机安装及升级；AAB 验签并生成设备 APK 集，在真机安装启动。缺签名、版本倒退时阻塞相应目标 |
| iOS | Ad Hoc IPA 在注册设备安装并启动；商店归档通过提交验证，使用授权测试账号手动上传并通过 TestFlight 安装。证书过期、团队或设备不符时准确报错 |
| 两端真机 | 在无网络时检查随包帮助可读、不含帮助时应用仍可运行；测试 AwAUI 渲染、软键盘、安全区域和前后台切换。记录设备、系统、渠道和构建号 |
| 混合目标 | 在非 Windows 系统编辑 Windows 目标不丢字段；取消、磁盘不足或某个适配器失败时，其余成功产物与历史批次不受损 |

### MSIX 桌面安装与升级

真实系统部署不属于常规 `--windows-msix-smoke`。只在已登录的 Windows x64 测试桌面上，以管理员身份打开终端；需 .NET SDK、Windows SDK 的 MakeAppx 和 SignTool、Windows PowerShell 的 Appx 模块。不要在共享构建机、SSH Session 0 或 GitHub Actions 上执行。以下命令会短暂更改测试机信任：

```powershell
dotnet run -c Release --project tests/Kapsel.Tests -- --windows-msix-deploy --trust-test-leaf
```

1. 生成随机测试身份与仅用于代码签名的自签叶证书，构建 `1.0.0.0`、`1.0.1.0` 两个 x64 包。检查签名、清单及 HTTPS 更新站点，删除临时 PFX，释放私钥后才导入公钥证书。若已有同名包、同名数据或同指纹证书，停止测试。
2. 测试仅向 `LocalMachine\TrustedPeople` 写入本次生成的叶证书，不导入根证书。Windows 原生部署通过 `127.0.0.1` 上的 HTTP 测试描述文件访问相同的签名主包；HTTPS 测试客户端只在内存中信任测试站点。正式分发仍要求可信 HTTPS 和可信代码签名。
3. 用 `Add-AppxPackage -AppInstallerFile` 安装初版，检查系统登记、已安装程序集 SHA-256，写入 `LocalState` 标记。原子替换同一描述地址的内容。在支持的系统上用 `Get-AppxPackageAutoUpdateSettings -ShowUpdateAvailability` 查询 Windows 发现的更新，再以 `-LimitToExistingPackages` **手动**触发原地升级，检查版本、包系列、唯一注册及标记。此项不等同于可见桌面启动时的自动更新。
4. 测试在 `finally` 中按随机身份和发布者卸载测试包，再按生成的证书移除信任并复查。请勿强杀进程。若测试机意外断电，按日志里的完整包名、发布者和证书指纹复查，只清理本次测试对象。

**2026-12-22 桌面实测通过**：Windows x64 `10.0.26300.0`，Desktop App Installer `1.30.319.0`。已登录的用户通过无触发器的一次性任务在交互桌面（Session 1）运行测试。常规命令不创建计划任务。

| 阶段 | 观测结果 |
| --- | --- |
| 初次安装 | Windows 从 `.appinstaller` 读取 `1.0.0.0`，登记状态 `Ok`，签名类型 `Developer` |
| 发现新版 | 切换同一描述地址后，Windows 返回 `UpdateAvailability=Available`，`HoursBetweenUpdateChecks=0` |
| 原地升级 | AppX 事件 854 记录版本化的主包 URL，事件 855 的 `updateList` 明确指向 `1.0.0.0 → 1.0.1.0`，事件 400 确认成功。新版本状态 `Ok`，两次安装的 `Hello.dll` 摘要分别与对应产物匹配，包系列和用户标记不变 |
| 清理 | 事件 400 确认卸载成功。独立连接复查计划任务、全用户包登记、测试数据目录、测试证书指纹、回环服务与临时目录均无残留 |

**非交互环境排查**：同一机器在 SSH Session 0 下，AppX 事件 157 确认通过核心签名检查，但事件 718 / 605 报 PLM 初始化失败、`PackagesInUseClosed` 返回 `0x80070005`，本地包也复现。移除测试叶证书后同一主包返回 `0x800B0109`。遇到前一组错误应改用交互桌面复测，不要扩大证书信任或放宽部署策略。
