# Kapsel

[简体中文](README.zh-CN.md) · [CLI reference](src/Kapsel.Cli/README.md) · [MIT license](LICENSE) · [Changelog](CHANGELOG.md)

Kapsel packages [AwAUI](https://github.com/AwAUI/AwAUI) applications for Windows, macOS, Linux, Android and iOS. Configure an installer in the desktop workbench, then build it locally or in GitHub Actions using the same [`kapsel.json`](kapsel.json) file.

The workbench is built with AwAUI and [AwA.Arc](https://github.com/AwAUI/AwA.Arc). The `kapsel` CLI runs without a graphical environment. **Development preview:** the interface and detailed guides are currently in Chinese.

![Kapsel's Windows installer preview with a required main program, optional offline help and a desktop shortcut](design/installer-preview.png)

## Try the workbench

Install the [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0) and the [.NET 10 runtime](https://dotnet.microsoft.com/download/dotnet/10.0). Kapsel targets `net10.0`, but the AwAUI source generator needs the newer compiler. Installing both SDKs also works.

```sh
git clone https://github.com/AwAUI/Kapsel.git
cd Kapsel
dotnet build Kapsel.slnx
dotnet run --project src/Kapsel.Desktop -- --demo
```

The **Leaf** demo lets you try installer options without installing anything. Uncheck offline help to see how much space the component takes. Run without `--demo` to import your own `.csproj`, `.sln` or `.slnx`.

## Use the CLI

From the repository root, list available targets, inspect a sample build plan and check your host's tools:

```sh
dotnet run --project src/Kapsel.Cli -- catalog
dotnet run --project src/Kapsel.Cli -- plan --config design/kapsel.example.json --json
dotnet run --project src/Kapsel.Cli -- doctor --all
```

To build Kapsel itself, choose a target supported by your host. For example, on Windows x64:

```sh
dotnet run --project src/Kapsel.Cli -- build --config kapsel.json --target win-x64:portableZip --output artifacts
```

On Apple Silicon use `osx-arm64:macZip`; on x64 Linux use `linux-x64:tarGz`. Each build has its own output directory and a manifest with file hashes. Only build trusted projects: publishing executes MSBuild tasks.

## Packaging targets

| Platform | Formats | Requirements and scope |
| --- | --- | --- |
| Windows | Setup EXE, single-file EXE, ZIP, MSIX and `.appinstaller` | Inno Setup for the installer; Windows SDK and a trusted code-signing certificate for MSIX. See the [Windows recipe](kapsel.windows.json). |
| macOS | `.app`, ZIP, DMG | Apple Silicon, Intel and Universal builds. Signing and notarization require macOS tooling. |
| Linux | AppImage, DEB, RPM, tar.gz | Use the appropriate Linux packaging tools on the build host. DEB and RPM declare the libraries an AwAUI app needs; RPM also needs `product.licenseId`. |
| Android | APK, AAB | Requires the Android workload, SDK and signing configuration. |
| iOS | `.xcarchive`, IPA | Requires macOS, Xcode, the iOS workload and the appropriate provisioning profile. |

Configuring a target is separate from building it. The workbench can edit targets for other systems; use a compatible local toolchain or a GitHub Actions runner for each build. A successful build does not imply device testing, notarization or store approval.

## GitHub Actions and testing

- [Checks](.github/workflows/check.yml) runs on pull requests and pushes to `main`. Run the core, CLI integration and headless workbench checks locally with `dotnet run -c Release --project tests/Kapsel.Tests`.
- [Packages](.github/workflows/package.yml) runs manually or on `v*` tags. It builds the CLI from source and uploads packages as workflow artifacts. Select `doctor_only` to check the runner without building an application.
- Keep private keys and passwords out of recipes and source control. See the [CLI guide](src/Kapsel.Cli/README.md) for certificate references and update hosting. The normal checks do not install an MSIX or change machine trust.

For implementation details and the test matrix, see the [full guide](README.zh-CN.md) and [packaging design](design/packaging.md) (Chinese).
