# Kapsel 产品设计

草案 0.4 · 2026-12-22 · 供产品与开发评审，文中能力均为设计目标。

Kapsel 是用 **AwAUI + AwA.Arc** 构建的桌面打包工具。开发者打开一个 AwAUI 项目，选出要交付的文件，检查安装者会看到的内容，在对应系统上构建、签名并验证。下一次发版只需要变更版本和有差异的设置。

[工作台与安装选项](installer.md) · [打包流程与格式约束](packaging.md) · [示例配置](kapsel.example.json) · [查看大图](workbench.svg)

![Kapsel 安装体验页：开发者在左侧指定必装项与可选项，在右侧以安装者身份试选并查看空间变化](workbench.svg)

## 首版交付什么

**首版必须支持 Windows、macOS、Linux、Android 和 iOS 五个平台的打包。** Kapsel 本身是桌面应用，可以在任一桌面系统编辑全部目标。构建时按本机工具链分组，例如在 Windows 上配置 iOS 时保留设置并提示“需在装有 Xcode 的 Mac 上构建”。

| 目标 | 用户拿到的文件 | 安装者能做什么 | 首版优先验证 |
| --- | --- | --- | --- |
| Windows 安装版 | `Setup.exe` | 选目录、选组件、决定是否创建桌面快捷方式 | x64 / ARM64；Inno Setup，默认当前用户安装 |
| Windows 绿色版 | 独立 `.exe`，或明确改选便携 `.zip` | 直接运行或解压后运行，无安装向导 | x64 / ARM64；验证本机库和资源完整性 |
| Windows 托管安装 | `.msix`；按需同时生成 `.appinstaller` | 通过系统安装，按描述文件策略检查更新 | x64 / ARM64；签名、身份和升级测试 |
| macOS | `.app`，推荐封装为 `.dmg`，也可 `.zip` | 拖入“应用程序”或解压运行 | Apple Silicon、Intel 独立包与 Universal 通用包；签名、公证 |
| Linux | `.AppImage`、`.deb`、`.rpm`，可选 `.tar.gz` | 直接运行、交由包管理器安装或手动解压 | x64 / ARM64；声明测试过的发行版及依赖 |
| Android | 签名 `.apk` 或 Google Play 提交用 `.aab` | 安装 APK；AAB 由商店生成设备适用的安装包 | ARM64 真机；验证签名、资源与升级 |
| iOS | `.xcarchive` 和按渠道签名的 `.ipa` | 注册设备安装 Ad Hoc 包；商店版通过 TestFlight 或 App Store 分发 | Mac + Xcode；验证描述文件、真机安装及商店归档 |

**关键区别**：`.appinstaller` 是引用软件包的安装和更新描述文件，单独复制给用户并不能替代 `.msix`。绿色版不经过安装器，单文件也不保证运行时完全不写临时文件。界面分别说明“如何安装”“需要下载几个文件”“运行时写入哪里”。

## 一次实际发版

以示例应用 Leaf 1.4.0 为例，Windows 安装版首次安装时提供三项：

- ☑ 主程序（必装）
- ☑ 离线帮助（默认选中）
- ☐ 创建桌面快捷方式

1. **导入** `Leaf.sln`。Kapsel 区分共享 UI 库和 `Leaf.Desktop`、`Leaf.Android`、`Leaf.iOS` 三个入口，允许按平台改选。缺 SDK 时仍可编辑方案。
2. **选择产物**。按系统勾选格式，例如 Windows 安装版、绿色版、MSIX 及更新描述文件，Android APK / AAB 和 iOS IPA。每行可见目标架构、渠道、构建条件和预计文件名。
3. **配置安装体验**。Windows 安装版默认占用约 60 MB，取消离线帮助后约 48 MB。快捷方式独立选择。绿色版只带核心；MSIX 和移动版在构建时固定包含帮助。改选格式不改写其他格式的规则。
4. **检查**。若更新地址缺失，指向“签名与更新 → 描述文件地址”。开发者可修复或明确选择“仅构建就绪目标”，结果保留跳过的条目。
5. **构建与交付**。打开产物目录，查看签名、校验值与安装验证状态。发布 MSIX 时先部署版本化包，再替换稳定地址上的描述文件。Kapsel 首版只生成文件和部署说明。

## 同类产品给出的设计依据

下表来自官方文档对照，未将文档描述当作本机实测。每一项都对应一个界面或工程决策。

| 参考 | 可借鉴的做法 | Kapsel 的选择 |
| --- | --- | --- |
| [Avalonia Parcel](https://docs.avaloniaui.net/tools/parcel) | 同为 .NET 桌面框架的打包工具，提供 GUI 和 CLI，处理构建、签名、打包 | 优先投入 AwAUI 宿主识别；界面与 CLI 共用可提交的配置和构建计划 |
| [Tauri 分发指南](https://v2.tauri.app/distribute/) | 按平台列出分发格式、签名与环境要求 | 用户先选交付形式；工具链要求和修复入口紧贴目标行 |
| [Inno Setup 组件](https://jrsoftware.org/ishelp/topic_componentssection.htm) / [附加任务](https://jrsoftware.org/ishelp/topic_taskssection.htm) | 组件绑定文件，任务绑定实际操作；仅声明选项不会执行任何动作 | 分开编辑两类选择，预览逐页展示；未绑定文件或动作时阻止生成 |
| [Qt Installer Framework](https://doc.qt.io/qtinstallerframework/ifw-component-description.html) | 组件有默认值、强制安装标记和依赖 | 首版提供“必装 / 默认选中 / 默认不选 / 不包含”，仅允许依赖必装核心，暂缓通用依赖编辑器 |
| [Apple Installer 分发定义](https://developer.apple.com/library/archive/documentation/DeveloperTools/Reference/DistributionDefinitionRef/Chapters/Distribution_XML_Ref.html) | 分发型 PKG 有原生组件选择机制 | 需要可选组件或系统级资源时再增加 `.pkg`；不在 DMG 中模拟安装向导 |

## Android 和 iOS 如何交付

[AwAUI 移动宿主](https://awaui.com/docs/mobile.md)可以复用共享 UI，但需要各自可发布的入口。只有移动入口的项目也能直接导入，无需桌面入口。缺少某个平台入口时只阻塞该目标，列出需要补充的项目与工具链，不把桌面二进制文件转换成手机应用。

- [Android 打包](packaging.md#android)：选择“直接安装”或“Google Play”，分别生成签名 APK、AAB。AAB 不提供直接安装按钮。
- [iOS 打包](packaging.md#ios)：选择“注册设备测试”或“TestFlight / App Store”，核对团队与签名后归档，导出对应 IPA。商店版不作为可任意侧载的文件交付。

两端均在打包时决定是否内置离线帮助，不提供安装目录、桌面快捷方式等 Windows 任务。首版生成签名产物和渠道交付说明，开发者自行上传商店。AwAUI 官方将移动宿主标为 Preview，必须在真机上验证，不能只凭编译成功宣布支持。

## 实施顺序和验收门槛

| 阶段 | 可评审结果 | 通过条件 |
| --- | --- | --- |
| 01 · 验证核心体验 | 在 Windows 上导入 Leaf，生成安装版和绿色版 | 预览选择与真实安装一致；绿色版能在无开发环境的机器启动；能解释不满足单文件的原因 |
| 02 · 桌面分发 | MSIX + App Installer、macOS、Linux 原生构建 | 用同一份项目配置在三种桌面系统重建并完成安装和升级测试 |
| 03 · 移动分发与首版验收 | Android APK / AAB、iOS 归档与两种渠道的 IPA | 验证签名、真机运行与渠道交付。五个平台均通过[分平台验收](packaging.md#分平台验收)后才标记首版就绪 |
| 首版 · 自动化 | [CLI 和 GitHub Actions](../README.zh-CN.md#跳过界面直接打包) | 终端与 GUI 共用方案、校验和打包核心；按目标分配 runner，失败返回非零退出码 |
| 0.1.3 · 构建环境与多架构 | [工具链检查与架构路由](packaging.md#构建环境与架构) | 工作台、CLI、CI 使用同一套检测规则；检查 PE / ELF 架构及 Universal 的两个切片 |
| 0.1.4 · Windows 签名与更新 | [本机证书及更新渠道](packaging.md#证书和更新渠道) | 证书别名与 CI 隔离、验证签名、发布不可变包、HTTPS 回查与升级验收 |
| 0.1.5 · Linux 软件包 | [RPM 目标与系统依赖](packaging.md) | DEB 和 RPM 声明运行时依赖；在 Fedora、Debian、Ubuntu 容器中完成安装、启动、升级和卸载 |
| 0.1.6 · 打包与诊断 | [版本日志](../CHANGELOG.md) | 双架构 AppImage、可复现 tar.gz、SPDX 校验与移动端诊断 |
| 后续扩展 | PKG | 每个新增目标需真实样例、可重复构建环境和安装或升级验证 |

首轮可用性观察：让开发者在不查看文档的情况下给 Leaf 配置选装帮助、预览最小安装、找出绿色版缺少的资源。若将安装占用误读为下载大小，或误以为本机可生成所有包，优先调整对应界面。
