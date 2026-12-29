# Kapsel

[English](README.md) · [MIT 许可证](LICENSE) · [版本日志](CHANGELOG.md)

用 [AwAUI](https://github.com/AwAUI/AwAUI) 和 [AwA.Arc](https://github.com/AwAUI/AwA.Arc) 为 AwAUI 应用配置发行包。桌面工作台、`kapsel` CLI 与 GitHub Actions 读取同一份 `kapsel.json`。当前为开发预览，产品目标见 [design](design/README.md)。

![Kapsel 在 Leaf 示例中预览 Windows 安装组件、桌面快捷方式和磁盘占用](design/installer-preview.png)

## 启动工作台

安装 **.NET 11 SDK** 和 **.NET 10 运行时**（安装 10、11 两套 SDK 也可以）。项目目标为 `net10.0`；AwAUI `0.3.0-preview.2` 的生成器需要新版 Roslyn，不能只用 .NET 10 SDK 编译。AwA.Arc（NuGet 包 `AwAUI.Arc`）`0.3.0-preview.6` 与 AwAUI 版本固定在 [Directory.Build.props](Directory.Build.props)。

```sh
git clone https://github.com/AwAUI/Kapsel.git
cd Kapsel
dotnet build Kapsel.slnx
dotnet run --project src/Kapsel.Desktop
dotnet run --project src/Kapsel.Desktop -- --demo     # 直接进入 Leaf 的安装体验
dotnet run --project src/Kapsel.Desktop -- kapsel.json # 本仓库的真实方案
```

可加 `--software` 切换软件渲染。打开项目或目录不会执行 MSBuild。导入 `.csproj`、`.sln`、`.slnx` 后确认各入口，Ctrl/Cmd+S 保存。自动识别仅解析静态 XML，不确定时请手动选择项目和目标框架。路径相对方案目录，入口和附加资源必须在该目录内。若同目录已有方案，请优先打开 `kapsel.json`。

- **体验示例**加载内置 Leaf 方案。主程序必装、离线帮助默认选中、创建桌面快捷方式默认不选。右侧试选不会写回开发者的默认设置，预演不执行真实打包。示例另存后请先替换项目路径、图标、资源和身份信息。
- **真实项目**在确认信任并点击开始构建后才执行 `dotnet publish` 和打包工具。项目可能包含可执行的 MSBuild 任务，只构建可信来源。工作台支持仅构建就绪目标，跳过项会保留原因。最近项目、外观、分栏比例和构建记录保存在本机用户数据目录 `Kapsel/`。

### 从已有工程导入

- 识别 Desktop、Android 和 iOS 的可执行入口。共享库、测试项目、WebAssembly/Browser 与 HarmonyOS 宿主不会作为桌面候选。多个同类入口需要人工选择，CLI 使用 `kapsel init App.slnx --entry desktop=src/App.Desktop/App.Desktop.csproj`。`--entry` 路径相对导入的目录或解决方案，可为不同平台重复使用。
- 导入时读取 `ApplicationDisplayVersion`、`ApplicationVersion` 和 `ApplicationId`。不同平台可在“签名与更新”单独覆盖显示版本；移动构建号缺失或静态读取不到时需要补填，不会重置为 1。可选的 `projects.android.lastReleasedBuild` / `projects.ios.lastReleasedBuild` 是上次已发布构建号（字符串），填写后会拒绝不递增的构建，不查询商店。已有 JSON 方案以保存值为准，不自动追踪项目后续修改。
- 导入时如果已有非空 `extras/help/`，Windows 安装版默认勾选离线帮助；没有此目录时，可在安装体验中选择“添加离线帮助”并指定来源。安装体积取自选定的纯主程序发布目录或最近匹配的安装版构建，加上试选组件的未压缩文件大小。发布目录不要重复包含可选资源。没有测量值时显示“待计算”。
- 停用目标后，配置保存在 `disabledTargets`，不会被构建或导出到 CI，重新勾选即可恢复。Inno Setup 组件名称由固定 `id` 生成，重排不会改变升级身份。0.1.0 使用序号，升级到新命名时应重新确认一次原有选择。

## 跳过界面直接打包

CLI 仅引用 `Kapsel.Core`，不加载图形界面或桌面运行时。可从本仓库直接运行，或打成 .NET Tool 在其它项目使用：

```sh
dotnet run --project src/Kapsel.Cli -- list
dotnet pack src/Kapsel.Cli -c Release -o artifacts/tools
dotnet tool install Kapsel.Cli --tool-path .tools --source artifacts/tools --version 0.1.6
./.tools/kapsel plan --config kapsel.json --json
./.tools/kapsel check --target osx-arm64:macZip
./.tools/kapsel build --target osx-arm64:macZip --output artifacts --json
```

| 命令 | 行为 |
| --- | --- |
| `catalog` | 列出全部支持的目标，不需要方案。`--arch` 可按目标 CPU 筛选 |
| `doctor` | 按构建位置检测本机工具链与 SDK。`--all` 同时列出可选工具；不安装软件或检查签名密码 |
| `cert list / bind / unbind / check` | 管理当前 Windows 用户的证书别名；`cert check` 预检代码签名证书与 MSIX 发布者 |
| `updates check / verify / publish / serve` | 检查线上版本、下载核验、发布到站点目录，或启动仅监听回环地址的只读更新服务 |
| `init <入口或目录>` | 创建方案；重复 `--target` 可一次选择多种架构和格式；可用 `--config` 指定保存位置，不覆盖已有文件 |
| `list` / `plan` | 列出目标 ID 与文件名 / 静态校验，包含本地可读取的入口项目声明（如无条件启用的 PublishAot），不检查本机工具。`build --dry-run` 同 `plan` |
| `check` | 离线检查构建位置、本机工具和签名变量；远程目标只检查方案及 `gh` 是否存在，不验证远程证书或 Runner |
| `probe` | 通过 GitHub CLI 检查账号、工作流状态及分支或标签对应的提交。支持 `--json`，不会派发工作流 |
| `build` | 对选中的全部目标先检查，再构建；未指定 `--target` 时检查全部目标；目标可按交叉编译能力本机执行或经显式许可派发到远程。重复 `--target` 可多选。`--mode` / `--executor` 为本次 CLI 覆盖；远程 build 必须加 `--allow-remote` |
| `workflow` | 输出 GitHub Actions YAML。`--output` 写入新文件；`--source` 在 CI 从 `src/Kapsel.Cli` 构建工具 |

Windows 示例目标 `win-x64:portableZip`，Linux 为 `linux-x64:tarGz`，Intel Mac 为 `osx-x64:macZip`。完整的跨平台示例可运行 `plan --config design/kapsel.example.json`。构建日志写到 stderr，`--json` 结果写到 stdout；Windows 管道和重定向的标准输出使用无 BOM 的 UTF-8，调用方请按 UTF-8 读取。退出码：0 成功，2 输入或检查失败，3 构建失败，130 取消。产物和 SHA-256 清单按 `artifacts/<版本>/<批次>/<RID>/<格式>/<可选渠道>/` 隔离。生成文件不表示已经实机安装、公证或提交商店。

### 构建环境管理器

在工作台左栏选择「构建环境」，或在单个目标的配置中选择「检测环境」。可按目标筛选，查看工具版本、路径、关联目标和安装指引。安装或调整环境变量后点击「重新检测」。检测只查询工具，不会还原项目、安装软件、派发任务或读取签名密码。复制的诊断报告包含本机路径，分享前请检查。

```sh
kapsel doctor --all                         # 检查当前方案，并列出本机其他可选工具
kapsel doctor --target win-arm64:portableExe --json
kapsel doctor --target win-x64:portableExe --mode nativeAot --executor local --json
kapsel doctor --arch universal --executor local
```

没有方案时，`kapsel doctor` 可在当前目录独立运行。检测范围涵盖当前 SDK 与 `global.json`、已安装 SDK、Android / iOS 工作负载、JDK、Android SDK、Xcode、Clang、lipo、Visual Studio C++、Inno Setup、Windows SDK、Linux 打包工具和 GitHub CLI。只列出与当前宿主或所选目标有关的工具。`doctor` 缺少必需工具、目标与宿主不兼容或 SDK 低于已知目标框架时返回 2，可选工具缺失不导致失败。远程目标只检查本机派发条件，Runner 会再检查自己的工具。`check` 另行检查项目、资源、签名变量及方案有效性，`probe` 才会连接 GitHub。

### 多架构打包

在「打包目标」按平台及架构筛选，组复选框只影响当前筛选范围。不同架构共享项目和产品信息，各自保存发布模式、组件策略、签名与更新设置。`catalog` 是支持清单，`list` 是当前方案已启用的目标。`--arch` 可重复用于 `catalog`、`list`、`plan`、`doctor`、`check`、`build` 和 `workflow`，不会修改已保存的方案；与 `--target` 同时使用时目标必须匹配筛选条件。

```sh
kapsel catalog --arch arm64 --json
# 新项目：只在还没有 kapsel.json 时执行
kapsel init App.csproj --target win-arm64:portableExe --target linux-arm64:tarGz --target osx-universal:macZip
# 已有项目：以下命令只处理方案中启用的目标
kapsel plan --arch x64 --arch arm64 --json
kapsel build --arch arm64 --output artifacts
kapsel build --target osx-universal:macZip --mode nativeAot
kapsel workflow --arch arm64 --output .github/workflows/arm64.yml
```

| 架构标识 | 支持格式 | 默认 GitHub 托管节点 |
| --- | --- | --- |
| `win-x64` / `win-arm64` | 安装 EXE、绿色 EXE、便携 ZIP、MSIX 及 `.appinstaller` | `windows-latest` / `windows-11-arm` |
| `linux-x64` / `linux-arm64` | tar.gz、DEB、RPM、AppImage | `ubuntu-latest` / `ubuntu-24.04-arm` |
| `osx-arm64` / `osx-x64` / `osx-universal` | APP、DMG、ZIP | `macos-latest` / `macos-15-intel` / `macos-latest` |
| `android-arm64` / `ios-arm64` | APK、AAB / Ad Hoc IPA、App Store IPA | `ubuntu-latest` / `macos-latest` |

`osx-universal` 是 Kapsel 的组合目标，不是 .NET RID。Kapsel 分别发布 `osx-arm64` 和 `osx-x64`。NativeAOT 用 lipo 合并两份可执行文件和原生库；非原生公共资源须一致。自包含和单文件保留各自的运行时及资源，在同一 `.app` 中装入双架构启动器。两种方式都检查 ARM64 和 x86_64，合并后再签名。Windows/Linux 的 NativeAOT 和 Linux AppImage 默认要求同 CPU 的对应系统构建机；无法满足时可选用远程节点。

### 交叉发布与 NativeAOT

`--mode` 只覆盖本次选中的桌面目标，移动目标保持原配置。某个目标未就绪时，`check --json` 仍列出各目标结果并返回 2。可重复指定 `--target` 仅检查或构建已就绪的目标。

桌面发布模式与执行位置分开设置。`publish.mode` 为全局默认，目标的 `publishMode` 和命令行的 `--mode` 依次覆盖它。可选 `selfContained`、`singleFile`、`nativeAot`。`portableExe` 会把常规自包含模式调整为单文件，拒绝外置资源；需要附带帮助目录时选 `portableZip`。NativeAOT 不会静默降级。调试符号不复制到发布目录。

| 在 Mac 上发起 | 构建位置 | 检查内容 |
| --- | --- | --- |
| 未签名的 Windows x64 / ARM64 绿色 EXE / 便携 ZIP | 本机，可跨系统发布 | 检查 PE32+ 及目标 CPU，不执行 Windows 程序 |
| 常规 Linux x64 / ARM64 tar.gz | 本机，可跨系统发布 | 检查 ELF64、目标 CPU 及执行权限 |
| Windows NativeAOT / 安装 EXE / MSIX / Authenticode | Windows Runner | 需要对应的原生编译器、打包或签名工具 |
| Linux NativeAOT / AppImage / DEB / RPM | Linux Runner | 按目标准备工具和系统依赖 |
| macOS / iOS | 本机或 Mac Runner | 需 Apple 工具链，按渠道配置签名 |

```sh
# 本机生成 Windows 绿色 EXE，无需 GitHub
kapsel build --config kapsel.json --target win-x64:portableExe --executor local --output artifacts --json
```

**从 Mac 发起 Windows NativeAOT**：在“打包目标 → 绿色 EXE → 配置”选择 NativeAOT，在“CLI 与 CI → 远程构建”填写仓库、分支与工作流名。也可在方案顶层添加下列字段（替换示例仓库），再用 `--mode` 指定这一次的发布模式：

```json
{
  "remote": { "repository": "owner/repo", "ref": "main", "workflow": "package.yml" }
}
```

`auto` 优先本机，只有本机不支持且配置了仓库才选 GitHub Actions。`local` 不会派发；`github` 使用托管节点；`selfHosted` 必须预先在目标上设置并重新生成工作流。先保存并提交方案、工具和工作流，确保工作流存在于默认分支和目标分支，然后用 `gh auth login` 登录 GitHub.com。Kapsel 使用 `gh` 已有登录态，不在方案中保存令牌，不上传本地源码或未提交的修改。

```sh
kapsel probe --config kapsel.json --json
kapsel plan --config kapsel.json --target win-x64:portableExe --mode nativeAot --executor github --json
# 仅下一条命令授权派发，可能消耗 Actions 配额
kapsel build --config kapsel.json --target win-x64:portableExe --mode nativeAot --executor github --allow-remote
```

派发时核对提交 SHA，工作流只在该提交上分配 Runner。Runner 通过 `--ci` 校验方案摘要，强制本机执行。客户端按请求 ID 跟踪运行、进度与取消状态，下载后校验应用、目标、版本、发布模式、签名配置、长度及各文件 SHA-256，全部通过才移入产物目录。摘要校验不能替代代码签名或对仓库、工作流和构建机的信任。若取消状态不明，请按提示到 GitHub 核查。

## Windows 安装版与 MSIX

打开 [kapsel.windows.json](kapsel.windows.json) 即可单独配置 Kapsel 自身的 x64 / ARM64 安装包，不改变默认跨平台方案。在 Windows 构建机上执行：

```powershell
kapsel doctor --config kapsel.windows.json --target win-x64:setupExe
kapsel build --config kapsel.windows.json --target win-x64:setupExe --output artifacts
# 配置证书后再构建 MSIX；仅生成安装版时不需要签名变量
kapsel check --config kapsel.windows.json --target win-x64:msix
kapsel build --config kapsel.windows.json --target win-x64:msix --output artifacts
```

- **安装版**：使用 Inno Setup 6.3+（实测 6.7.4）。主程序必装并写入开始菜单，[离线帮助](extras/help/index.html)默认选中，创建桌面快捷方式默认不选。安装帮助后，Kapsel 首页会显示「离线帮助」。升级请保留同一架构的 AppId 和安装范围；取消勾选只跳过本次复制，不删除旧文件。新建 ARM64 安装目标使用独立的 `.setup.arm64` 标识、目录和快捷方式名。已发布的方案不会自动更改 AppId，请在升级前核对旧标识。未设置签名别名时，安装 EXE 仅适合测试。
- **MSIX**：示例中的 `CN=AwA` 和 `windows-release` 不是证书。请将 `identity.publisher` 替换为实际签名证书的完整主题，准备当前用户个人证书库中的受信任代码签名证书及私钥，并在构建机设置 `KAPSEL_WINDOWS_RELEASE_THUMBPRINT`（40 位十六进制证书指纹）。该指纹用于定位证书，签名文件的摘要算法为 SHA-256。应用版本和包版本独立，MSIX 包版本是四段 0–65535 的数字且首段非零。无有效签名不能生成正式 MSIX。
- **App Installer**：在「签名与更新」开启 `.appinstaller`，为每个架构分别设置稳定的描述文件地址和版本化 MSIX 地址，均需 HTTPS。配置示例见 [Leaf 方案](design/kapsel.example.json)。只有主包签名和验证成功，才能根据包内身份生成更新描述文件。先发布 MSIX，再发布 `.appinstaller`；Kapsel 不自动上传或修改系统证书信任。

### Windows 签名证书管理器

在「签名与更新 → 证书管理器」中，点击「读取证书」。Kapsel 仅读取当前 Windows 用户个人证书库 `CurrentUser\My` 的代码签名证书元数据；显示签发者、主题、有效期、是否关联私钥及离线信任链。30 天内到期会提醒。可选择同步当前目标的 MSIX 发布者，**不要无意更改已发布应用的身份**。解除绑定不会删除证书。

```powershell
kapsel cert list --json
kapsel cert bind --profile windows-release --thumbprint <证书的40位十六进制指纹>
kapsel cert check --config kapsel.windows.json --target win-x64:msix --json
# 不再使用此本机映射时执行
kapsel cert unbind --profile windows-release
```

绑定只将指纹写入 `%LOCALAPPDATA%\Kapsel\signing`。方案和工作流只保存别名。`KAPSEL_WINDOWS_RELEASE_THUMBPRINT` 等环境变量优先于本机绑定；`--ci` **只接受环境变量**，不能借用桌面用户的绑定。`doctor` 不打开证书库；`cert check` 和正式签名构建执行证书预检。离线预检不下载中间证书、不查询吊销列表，最终信任以 Windows `signtool verify /pa` 为准。Kapsel 不导入根证书、不保存私钥或 PFX 密码。

### App Installer 更新服务

在「签名与更新 → MSIX」启用更新描述文件后进入「更新服务」。也可以从成功的 MSIX 构建记录进入，自动带入产物目录。[kapsel.windows.json](kapsel.windows.json) 默认不启用外部地址。请在对应目标中加入如下 `appInstaller`，替换为自己的 HTTPS 域名和路径，重新构建。x64 和 ARM64 分别使用独立地址。

```json
"appInstaller": {
  "uri": "https://updates.example.com/kapsel/x64/Kapsel.appinstaller",
  "packageUri": "https://updates.example.com/kapsel/x64/1.0.1.0/Kapsel.msix",
  "version": "1.0.1.0",
  "onLaunchHours": 24
}
```

```powershell
# DELIVERY 是包含 manifest.json、MSIX、.appinstaller 的本次产物目录
kapsel updates publish --config kapsel.windows.json --target win-x64:msix --input DELIVERY --root C:\KapselSite
# 如已有静态 Web 服务器可直接托管该目录，否则在独立终端运行以下只读服务
kapsel updates serve --root C:\KapselSite --port 8357
# HTTPS 就绪后，先看线上版本，再下载并对照本次交付的 SHA-256
kapsel updates check --config kapsel.windows.json --target win-x64:msix --json
kapsel updates verify --config kapsel.windows.json --target win-x64:msix --input DELIVERY --json
```

1. `publish` 在 Windows 上核验提交的文件、摘要、身份、更新策略与签名，然后按两个 URL 的路径写入站点根目录。两个地址须同源、不含查询串，且后缀分别为 `.appinstaller` 和 `.msix`。第一次发布后，**同时递增包版本和描述文件版本，并更换主包 URL**。先落地新包，再原子替换稳定的描述文件；保留旧包。相同内容重试返回 `unchanged`，拒绝回退和覆盖不同内容。
2. `serve` 仅在 `http://127.0.0.1:8357/` 提供 `.msix` 和 `.appinstaller` 的 GET、HEAD、单段 Range，不支持写入或目录浏览。正式分发需要可信 HTTPS 反向代理，将原路径和 Range 转发到回环服务，或在静态服务器配置 `application/msix` 和 `application/appinstaller`。不要长期缓存描述文件。关闭工作台弹窗或在 CLI 按 Ctrl+C 停止服务。
3. `check` 仅获取 HTTPS 描述文件，返回 `older/current/newer`（线上包相对于当前方案）。`verify` 要求与本方案一致，核对 MIME、长度、206 响应、包身份和更新策略，可选 `--input` 比对本地交付摘要。Windows 还会验证系统签名；其他系统只核对结构与文件，`signatureVerified` 为 `false`。两者都不安装应用，也不跟随重定向。校验上限为描述文件 1 MiB、主包 8 GiB。

## GitHub Actions

生成的 Windows 签名 job 在构建前调用 `cert check --ci`。请在受信任的 Runner 上提前配置证书、私钥及对应的 GitHub Secret。导出包含已启用 App Installer 的目标后，手动触发时指定一个确切的 `target`（如 `win-x64:msix`）并选择 `update_action`：

| `update_action` | 行为 |
| --- | --- |
| `none` | 默认值。正常构建和上传产物，不发布站点；推送标签也不发布站点 |
| `stage` | 构建并验证，将可部署目录单独上传为 `*-updates` 产物，不切换线上版本 |
| `publish` | 仅限显式声明的自托管 Windows Runner。将仓库变量 `KAPSEL_UPDATES_ROOT` 设置为专用站点绝对目录，发布后对照本次交付执行 HTTPS 回查 |
| `verify` | 只验证已上线的更新，不调用签名密钥、不重新构建应用 |

`doctor_only` 优先，跳过上述操作。仅允许受信任分支和维护者使用发布节点。回查失败不会自动将用户降级；根据日志检查站点路径、缓存和证书，再重试同一交付。

[本仓库打包工作流](.github/workflows/package.yml)支持手动触发和 `v*` 标签。它在 Windows、macOS、Ubuntu 分别构建本仓库的 Windows 绿色 EXE、便携 ZIP、三种 Mac ZIP，以及 Linux tar.gz、AppImage、DEB 和 RPM。手动触发时可用 `arch` 与 `target` 筛选、覆盖桌面发布模式或选择已声明的自托管 Runner。每个 job 从源码打包并安装 CLI，依次运行 `doctor`、`check`、`build` 并独立上传产物。勾选 `doctor_only` 可只查看 Runner 的环境检测日志：仍会检出仓库、准备 SDK 和 CLI，但跳过移动工作负载安装、签名配置、应用构建与产物上传。托管 ARM64 标签能否使用取决于仓库和 GitHub 账户；不可用时配置自托管节点。修改方案后用 `dotnet run --project src/Kapsel.Cli -- workflow --source > .github/workflows/package.yml` 重新生成。另有 [PR 验证工作流](.github/workflows/check.yml)。

导出含 AppImage 的工作流时，GitHub 托管的 Linux 节点在构建前下载匹配架构的 appimagetool 1.9.1，验证 SHA-256，并通过解压运行模式避免依赖 FUSE。自托管节点和 `doctor_only` 跳过安装。已有工作流需要重新导出或手动补充安装步骤。

导出含 `setupExe` 的工作流时，GitHub 托管的安装版 job 会下载固定版本的 Inno Setup 6.7.4，核对 SHA-256 和 Authenticode 发布者后才会在临时 Runner 上安装。自托管节点和 `doctor_only` 不会自动安装。Windows 专用示例可用 `kapsel workflow --source --config kapsel.windows.json --output .github/workflows/windows.yml` 生成，若没有发布证书，请只导出已就绪的安装版目标（重复指定 `--target`），避免标签构建触发未配置的 MSIX 签名。

在**其它应用仓库**中使用：

1. 将保存好的 `kapsel.json` 放在仓库根目录或应用子目录。把本地打出的 `Kapsel.Cli.0.1.6.nupkg` 放到该仓库的 `.github/kapsel/`，CLI 从此本地源安装，不依赖尚未发布的公共 NuGet 包。
2. 在工作台“CLI 与 CI → GitHub Actions”关闭“从仓库中的 src/Kapsel.Cli 构建工具”，导出到 `.github/workflows/package.yml`。工作台会从 `.git` 自动识别仓库根目录，也可手动更改。CLI 示例：在应用仓库根目录运行 `kapsel workflow --config src/App/kapsel.json --output .github/workflows/package.yml`。文件名应与 `remote.workflow` 一致。APP、IPA（含 `.xcarchive`）和 AppImage 由 `build --ci` 封装成 `delivery.tar.gz`；工作流只上传归档和 `manifest.json`。使用旧版模板时请重新生成工作流。
3. 在目标详情分别设置发布模式和构建位置；自托管只生成固定 OS / 架构 / 标签的 runner selector，不启用 Kapsel 自制远程执行服务。再按实际目标配置外部工具、证书与 Secrets，并提交方案、工具包及工作流。签名目标需要在受信任的 runner 上预装证书或通过自有步骤配置密钥库；模板只引用别名对应的 Secrets，不会自动分发密钥。不要把密码、证书私钥、描述文件提交到仓库。

## 目标与验证边界

- Windows：安装版需 Inno Setup 6.3 或更高的 6.x（`ISCC`），绿色版会拒绝带外置文件的结果。NativeAOT 会按目标架构检查 MSVC 和 Windows SDK 链接库，不能用已安装 `makeappx` 代替。MSIX 需要 Windows SDK 的 `makeappx`、`signtool`、PNG 图标和可信证书。发布者须填写完整证书主题（例如 `CN=Leaf Studio`），格式正确不代表已验证证书身份。更新描述与主包一起交付。
- macOS：APP / DMG / ZIP 使用本机 `codesign`、`hdiutil`、`ditto`，不填签名配置时仅作本机临时签名。正式签名使用 Hardened Runtime，检测到 CoreCLR 时为应用主程序添加 `allow-jit`，可用目标字段 `entitlements` 指定相对路径的 XML plist。**公证默认关闭**。仅当设置 `notarize: true` 和签名别名，且构建机已配置好钥匙串公证凭据时，构建会向 Apple 提交签名包，等待通过并装订、验证票据。ZIP 会在 APP 装订后重新创建。提交后取消本地构建不撤回服务端请求，请保留日志中的请求 ID。
- Linux：tar.gz、DEB（`dpkg-deb`）、RPM（`rpmbuild`，Fedora 安装 `rpm-build`，Debian / Ubuntu 安装 `rpm`）、AppImage（需安装 `appimagetool` 并提供 PNG 图标）。RPM 的 `product.licenseId` 使用 SPDX 表达式，例如 `MIT OR Apache-2.0` 或 `LicenseRef-Proprietary`。离线校验使用 SPDX v3.29.0 标识和例外清单。DEB 和 RPM 默认声明 .NET 与 AwAUI 所需的运行库，可用目标的 `depends` 数组整体替换，空数组表示不声明。当前不签名 RPM，也不生成仓库元数据。发行版依赖与系统兼容性要另行测试。
- Linux tar.gz：按文件名排序，保留权限和符号链接，统一所有者和时间戳。可设置 `SOURCE_DATE_EPOCH`（非负 Unix 秒，默认 0）。可复现性以发布文件内容、权限和压缩工具链一致为前提，不涵盖其他包格式。
- Android：通过 `JAVA_HOME` 选择 JDK。`doctor` 按 net10.0-android 和 net11.0-android 分别检查 JDK 17 和 21 的最低要求，不覆盖 workload 的校验。Android 和 iOS 签名发布失败时仅提取可识别的编译错误码并给出提示，原始签名日志不写入报告。
- 移动端要求：单独的 Android 应用项目、.NET Android workload、SDK、JDK、`apksigner` 或 `jarsigner`，签名 APK 或 AAB。iOS：Mac、兼容的 Xcode、iOS workload、开发团队、描述文件和已安装签名身份；按 Ad Hoc / App Store 输出 IPA 和归档，不自动上传。移动应用需能加载对应的离线帮助资源。
- 签名别名转为大写，非字母数字替换为 `_`，例如 `android-direct` 使用 `KAPSEL_ANDROID_DIRECT_KEYSTORE`、`_ALIAS`、`_KEY_PASSWORD`、`_STORE_PASSWORD`（同一前缀）。Windows 用 `_THUMBPRINT`，macOS 用 `_IDENTITY`，启用公证还要 `_NOTARY_PROFILE`（`notarytool` 钥匙串配置名称），iOS 用 `_IDENTITY` 和 `_PROVISION`。实际名称见工作台和生成的工作流。
- Windows x64 实测：使用 .NET SDK 11.0.101、MSVC 14.29 和 Windows SDK 10.0.19041.0 打包并启动 net10.0 示例的自包含 ZIP、单文件 EXE、NativeAOT EXE。已实测 Inno 安装示例的四种帮助/快捷方式组合、升级和卸载保留用户文件。Mac 交叉发布的 Kapsel 经 Windows 封装为两种架构的安装 EXE，x64 实测默认安装、校验文件、启动和卸载。SSH 会话仅检查窗口响应和无窗口工作台交互，不代替可见桌面验收。
- MSIX：x64 / ARM64 已验证封装、签名、解包与更新描述。Windows x64 交互桌面已通过 `.appinstaller` 回环地址实际安装测试包，Windows 检出新版后，手动触发 `1.0.0.0 → 1.0.1.0` 原地升级。两个版本登记状态均为 `Ok`，安装文件摘要匹配，包系列和 `LocalState` 数据保持不变。已卸载测试包并移除临时信任。见[桌面验收步骤与范围](design/packaging.md#msix-桌面安装与升级)。
- 已在 Apple Silicon 本机验证普通及 NativeAOT 构建、CLI、无窗口交互、跨平台项目导入、Mac ZIP 打包和本机临时签名。已检查 x64 / ARM64 的 Windows PE 与 Linux ELF 交叉发布，用真实示例程序在 Apple Silicon 和 Rosetta 下启动三种发布模式的 Universal 包，并用模拟 `gh` 对真实 `.app` 进行归档、回收、验签和启动测试。Windows ARM64 真机运行、MSIX 正式签名与公网 HTTPS 启动时自动更新、Linux 实机、公证、Android/iOS 真机及真实 GitHub Actions 仍需在对应环境验证。详见[分平台验收](design/packaging.md#分平台验收)。

## 测试

```sh
dotnet run --project tests/Kapsel.Tests
# 可选：输出 AwAUI 无窗口渲染截图
dotnet run --project tests/Kapsel.Tests -- artifacts/screenshots
# Python 3.12+：安装临时 CLI，构建、解包并启动一次测试应用
python3 tests/package_smoke.py
# 需要本机 NativeAOT 工具链；在当前系统另外构建并启动一个原生程序
python3 tests/package_smoke.py --native-aot
# 测试机无需检出仓库：仅复制测试脚本和可信工具包，在临时目录安装 CLI，仍需要对应 .NET SDK 和工具链
python package_smoke.py --cli-package Kapsel.Cli.0.1.6.nupkg --native-aot
# Windows SDK 集成：仅在临时目录使用一次性证书，不导入证书库，不安装 MSIX
dotnet run -c Release --project tests/Kapsel.Tests -- --windows-msix-smoke
# 仅限隔离的 Windows x64 测试桌面，以管理员身份运行。临时信任生成的代码签名叶证书，实际安装、升级、卸载并移除信任
dotnet run -c Release --project tests/Kapsel.Tests -- --windows-msix-deploy --trust-test-leaf
# 仅限 Windows x64 测试机，需 Inno Setup 与 NativeAOT。会实际安装、升级和卸载临时应用，短暂创建快捷方式
dotnet build -c Release src/Kapsel.Cli
python tests/windows_installer_smoke.py --cli src/Kapsel.Cli/bin/Release/net10.0/Kapsel.Cli.exe --install-fixture
# 可选：在已安装 Rosetta 的 Apple Silicon Mac 上同时验证 Intel 切片
python3 tests/package_smoke.py --native-aot --intel
# 在 Apple Silicon 上构建原生版无窗口测试程序
dotnet publish tests/Kapsel.Tests -c Release -r osx-arm64 -p:PublishAot=true -o artifacts/native/test-runner
artifacts/native/test-runner/Kapsel.Tests
```
