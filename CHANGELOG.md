# 版本日志

## [0.1.6](https://github.com/AwAUI/Kapsel/releases/tag/v0.1.6) · 2026-12-29

### Linux 打包

- 新增 Kapsel 的 x64 和 ARM64 AppImage。生成的 GitHub 托管工作流会下载并校验对应架构的 appimagetool 1.9.1，无需 FUSE 即可打包。已有项目请重新导出工作流。自托管节点仍需自行准备工具。[#9](https://github.com/AwAUI/Kapsel/issues/9)
- tar.gz 按文件名排序，统一所有者和时间戳，支持 `SOURCE_DATE_EPOCH`（默认 0）。修复 Python 解压时出现多余目录的问题。可复现性以发布文件、权限和压缩工具链一致为前提。[#4](https://github.com/AwAUI/Kapsel/issues/4)
- RPM 离线校验 `product.licenseId` 的 SPDX 标识和表达式，拒绝 `MIT OR` 等不完整输入。专有许可可用 `LicenseRef-Proprietary`。[#8](https://github.com/AwAUI/Kapsel/issues/8)

### 构建与诊断

- `plan` 和 `build --dry-run` 提前报告本地入口项目的 `PublishAot` 冲突。`--mode` 仅覆盖所选桌面目标。可用 `--target` 单独构建就绪目标。[#7](https://github.com/AwAUI/Kapsel/issues/7)
- Android 和 iOS 签名发布失败时保留可识别的编译错误码，并给出排查提示，避免输出原始签名日志。[#6](https://github.com/AwAUI/Kapsel/issues/6)
- `doctor` 检查 .NET 10 和 11 Android 的最低 JDK 版本，分别为 17 和 21。可通过 `JAVA_HOME` 选择 JDK，保留 SDK 的兼容性校验。[#5](https://github.com/AwAUI/Kapsel/issues/5)

[对比 0.1.5 和 0.1.6](https://github.com/AwAUI/Kapsel/compare/v0.1.5...v0.1.6)

## [0.1.5](https://github.com/AwAUI/Kapsel/releases/tag/v0.1.5) · 2026-12-25

- 增加 Linux x64 和 ARM64 的 RPM 目标，提供 Kapsel 的 DEB 和 RPM 安装包。
- DEB 和 RPM 默认声明运行时依赖，允许使用目标的 `depends` 列表替换。
- macOS 应用包新增图标。
