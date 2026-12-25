# Kapsel CLI

Kapsel builds distributable packages for AwAUI applications from a saved `kapsel.json` recipe.

## Install

Place the tool package in `.github/kapsel/`, then install from that local feed:

```sh
dotnet tool install Kapsel.Cli --tool-path .tools --source .github/kapsel --version 0.1.5
```

Use `./.tools/kapsel` (Windows: `./.tools/kapsel.exe`) or add `.tools` to your `PATH`.

## Use

```sh
kapsel catalog --arch arm64
kapsel init App.csproj --target win-arm64:portableExe --target linux-arm64:tarGz --target osx-universal:macZip
kapsel doctor --all --json
kapsel plan --config kapsel.json --json
kapsel check --config kapsel.json
kapsel build --config kapsel.json --arch arm64 --output artifacts
kapsel workflow --config kapsel.json --output .github/workflows/package.yml
```

`doctor` reports local SDK selection, workloads, tools and per-target readiness. It does not install tools. Use `--arch x64`, `--arch arm64` or `--arch universal` to filter enabled targets. Generated GitHub Actions workflows support an architecture selector and a `doctor_only` preflight.

`check` inspects configuration and host prerequisites offline. `kapsel probe --config kapsel.json --json` checks a configured GitHub repository, workflow and commit without dispatching a job. `build` executes project code and should only be used with trusted sources. Remote GitHub Actions builds require a saved, committed recipe and explicit `--allow-remote` authorization. For platform requirements, GitHub Actions setup, signing, and security notes, see the [Kapsel repository](https://github.com/AwAUI/Kapsel) and [full guide](https://github.com/AwAUI/Kapsel/blob/main/README.zh-CN.md).

## Windows signing and App Installer

```powershell
kapsel cert list --json
kapsel cert bind --profile windows-release --thumbprint YOUR_40_HEX_CHARACTER_THUMBPRINT
kapsel cert check --target win-x64:msix --json
kapsel updates check --target win-x64:msix --json
kapsel updates publish --target win-x64:msix --input DELIVERY --root SITE
kapsel updates serve --root SITE --port 8357
kapsel updates verify --target win-x64:msix --input DELIVERY --json
```

`cert bind` saves only a local reference to a signing certificate in `CurrentUser\My`. `cert unbind --profile windows-release` removes that reference without deleting the certificate. Environment variables override local bindings. CI requires `KAPSEL_WINDOWS_RELEASE_THUMBPRINT` and a pre-provisioned signing certificate on the runner. Offline trust checks never replace SignTool verification.

Both update URLs must be HTTPS. `publish` verifies the signed delivery on Windows, then places the immutable MSIX before replacing the `.appinstaller` file under the static site root. `serve` listens only on 127.0.0.1 over HTTP: terminate public HTTPS with a reverse proxy. `check` fetches metadata only; `verify` downloads the package and checks the feed, byte ranges, hashes and, on Windows, signature trust. Neither installs an app. Generated feed workflows support explicit staging, online verification and publication from a self-hosted Windows runner with `KAPSEL_UPDATES_ROOT` configured.
