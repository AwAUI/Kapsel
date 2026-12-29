using System.Text;

namespace Kapsel.Core;

public static class Automation
{
    public static string ToolVersion => typeof(Automation).Assembly.GetName().Version!.ToString(3);
    public static string Variable(Target t, string suffix) => "KAPSEL_" + string.Concat((t.SigningProfile ?? "").ToUpperInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_')) + "_" + suffix;
    public static string[] Variables(Target t)
    {
        if (string.IsNullOrEmpty(t.SigningProfile)) return [];
        string[] fields = t.Platform switch
        {
            "win" => ["THUMBPRINT"],
            "osx" => t.Notarize == true ? ["IDENTITY", "NOTARY_PROFILE"] : ["IDENTITY"],
            "ios" => ["IDENTITY", "PROVISION"],
            "android" => ["KEYSTORE", "ALIAS", "STORE_PASSWORD", "KEY_PASSWORD"],
            _ => []
        };
        return fields.Select(s => Variable(t, s)).ToArray();
    }
    public static string RepositoryRoot(string directory)
    {
        for (var root = new DirectoryInfo(directory); root != null; root = root.Parent)
        {
            var marker = Path.Combine(root.FullName, ".git");
            if (Directory.Exists(marker) || File.Exists(marker)) return root.FullName;
        }
        return directory;
    }
    public static string ConfigurationPath(string repository, string config)
    {
        var path = Path.GetRelativePath(repository, config).Replace('\\', '/');
        if (!Planning.SafePath(path)) throw new InvalidDataException("请确保方案位于仓库根目录内。");
        return path;
    }
    public static string Command(string verb, Target? t = null, string file = "kapsel.json")
    {
        if (file.Any(c => !char.IsLetterOrDigit(c) && !" .-_/".Contains(c))) throw new InvalidDataException("请将方案另存为 kapsel.json 后复制命令。");
        if (t != null && (Catalog.Find(t) == null || !Planning.IsExecutor(t.Executor ?? "auto") || t.PublishMode != null && !Planning.IsMode(t.PublishMode)))
            throw new InvalidDataException("请先检查目标、发布模式和构建位置。");
        return $"kapsel {verb} --config \"{file}\"" + (t == null ? "" : $" --target {t.Key}") +
            (t?.PublishMode is { } mode ? " --mode " + mode : "") + (t?.Executor is { } executor ? " --executor " + executor : "") +
            (verb == "build" ? " --output artifacts" + (t?.Executor is "github" or "selfHosted" ? " --allow-remote" : "") : "");
    }
    public static bool ArchiveDelivery(Target t) => t.Format is "app" or "ipa" or "appImage";
    public static string Workflow(IEnumerable<Target> targets, bool source = false, string config = "kapsel.json")
    {
        if (!Planning.SafePath(config) || config.Contains("${{") || config.Contains('"') || config.Contains('\'') || config.Any(c => !char.IsLetterOrDigit(c) && !" .-_/".Contains(c)))
            throw new InvalidDataException("工作流中的方案路径仅支持文字、数字、空格、点、横线和下划线。 ");
        var argument = config.Contains(' ') ? $"\"{config}\"" : config;
        var all = targets.ToList();
        if (all.Count == 0) throw new InvalidDataException("请先选择打包目标。");
        var hasFeeds = all.Any(t => t.Format == "msix" && t.AppInstaller != null);
        var sb = new StringBuilder();
        sb.AppendLine("""
            name: Kapsel packages
            run-name: Kapsel ${{ inputs.request_id || github.ref_name }}
            on:
              workflow_dispatch:
                inputs:
                  target:
                    description: 'Target key (empty = all)'
                    type: string
                  arch:
                    description: 'Target architecture'
                    type: choice
                    default: all
                    options: [all, x64, arm64, universal]
                  doctor_only:
                    description: 'Check runner tools only (skip signing, build and upload)'
                    type: boolean
                    default: false
                  publish_mode:
                    description: 'Desktop mode override (empty = recipe)'
                    type: string
                  executor:
                    description: 'Expected runner type (empty = recipe)'
                    type: string
                  request_id:
                    description: 'Kapsel request ID (optional)'
                    type: string
                  recipe_hash:
                    description: 'Expected recipe SHA-256 (optional)'
                    type: string
                  expected_commit:
                    description: 'Run only at this commit SHA (optional)'
                    type: string
            """);
        if (hasFeeds) sb.AppendLine("""
                  update_action:
                    description: 'App Installer: select one MSIX target. Publish requires a self-hosted Windows runner.'
                    type: choice
                    default: none
                    options: [none, stage, publish, verify]
            """);
        sb.AppendLine("""
              push:
                tags: ['v*']
            permissions:
              contents: read
            jobs:
            """);
        foreach (var t in all)
        {
            if (Catalog.Find(t) == null) throw new InvalidDataException("未知目标");
            if (!Planning.IsExecutor(t.Executor ?? "auto") || t.RunnerLabel is { Length: > 0 } label && !Planning.IsId(label))
                throw new InvalidDataException("请检查构建位置和节点标签。");
            var key = t.Key.Replace(':', '-');
            var executor = t.Executor == "selfHosted" ? "selfHosted" : "github";
            var feed = t.Format == "msix" && t.AppInstaller != null;
            var buildCondition = "inputs.doctor_only != true" + (feed ? " && inputs.update_action != 'verify'" : "");
            sb.AppendLine($"  {key}:");
            sb.AppendLine("    if: >-");
            sb.AppendLine($"      (inputs.target == '' || inputs.target == '{t.Key}') &&");
            sb.AppendLine($"      (inputs.arch == '' || inputs.arch == 'all' || inputs.arch == '{t.Architecture}') &&");
            sb.AppendLine($"      (inputs.executor == '' || inputs.executor == '{executor}') &&");
            if (hasFeeds) sb.AppendLine("      (inputs.update_action == '' || inputs.update_action == 'none'" + (feed ? $" || inputs.target == '{t.Key}'" : "") + ") &&");
            sb.AppendLine("      (inputs.expected_commit == '' || inputs.expected_commit == github.sha)");
            sb.AppendLine($"    runs-on: {Planning.Runner(t)}");
            sb.AppendLine("    timeout-minutes: 45");
            sb.AppendLine("    steps:");
            sb.AppendLine("      - uses: actions/checkout@v4");
            sb.AppendLine("        with: { persist-credentials: false }");
            sb.AppendLine("      - uses: actions/setup-dotnet@v4");
            sb.AppendLine("        with:");
            sb.AppendLine("          dotnet-version: |");
            sb.AppendLine("            10.0.x");
            sb.AppendLine("            11.0.x");
            if (source) sb.AppendLine("      - run: dotnet pack src/Kapsel.Cli -c Release -o .github/kapsel");
            sb.AppendLine("      - name: Install local Kapsel CLI");
            sb.AppendLine($"        run: dotnet tool install Kapsel.Cli --tool-path .tools --source .github/kapsel --version {ToolVersion}");
            if (feed && executor != "selfHosted")
            {
                sb.AppendLine("      - if: inputs.doctor_only != true && inputs.update_action == 'publish'");
                sb.AppendLine("        run: throw 'Use stage on hosted runners, or publish on a dedicated self-hosted Windows runner.'");
            }
            if (t.EntryId != "desktop")
            {
                sb.AppendLine("      - run: dotnet workload install " + t.EntryId);
                sb.AppendLine("        if: inputs.doctor_only != true");
            }
            if (t.Format == "appImage" && executor == "github")
            {
                var arm = t.Architecture == "arm64";
                var arch = arm ? "aarch64" : "x86_64";
                var digest = arm ? "f0837e7448a0c1e4e650a93bb3e85802546e60654ef287576f46c71c126a9158"
                                 : "ed4ce84f0d9caff66f50bcca6ff6f35aae54ce8135408b3fa33abfc3cb384eb0";
                sb.AppendLine($"""
                          - name: Prepare appimagetool 1.9.1
                            if: inputs.doctor_only != true && runner.environment == 'github-hosted'
                            shell: bash
                            run: |
                              set -euo pipefail
                              if ! command -v file || ! command -v desktop-file-validate; then
                                sudo apt-get update
                                sudo apt-get install -y file desktop-file-utils
                              fi
                              cd "$(mktemp -d "$RUNNER_TEMP/appimage.XXXXXXXX")"
                              curl -fsSL --retry 3 https://github.com/AppImage/appimagetool/releases/download/1.9.1/appimagetool-{arch}.AppImage -o appimagetool
                              echo '{digest}  appimagetool' | sha256sum -c -
                              chmod +x appimagetool
                              APPIMAGE_EXTRACT_AND_RUN=1 ./appimagetool --version
                              echo "$PWD" >> "$GITHUB_PATH"
                              echo 'APPIMAGE_EXTRACT_AND_RUN=1' >> "$GITHUB_ENV"
                    """);
            }
            if (t.Format == "rpm" && executor == "github")
            {
                sb.AppendLine("      - name: Install rpmbuild");
                sb.AppendLine("        if: inputs.doctor_only != true && runner.environment == 'github-hosted'");
                sb.AppendLine("        run: sudo apt-get update && sudo apt-get install -y rpm");
            }
            if (t.IsSetup && executor == "github")
            {
                sb.AppendLine("      - name: Prepare verified Inno Setup 6.7.4");
                sb.AppendLine("        if: inputs.doctor_only != true && runner.environment == 'github-hosted'");
                sb.AppendLine("        shell: pwsh");
                sb.AppendLine("        run: |");
                using var script = new StreamReader(typeof(Automation).Assembly.GetManifestResourceStream("PrepareInno.ps1")!);
                while (script.ReadLine() is { } line) sb.AppendLine("          " + line);
            }
            var variables = Variables(t);
            if (variables.Length != 0) sb.AppendLine("      # Provision the signing store / certificate and profile on this runner before building.");
            void CliStep(string verb, string extra = "")
            {
                var local = verb == "cert check" ? "" : " --executor local";
                sb.AppendLine($"      - run: ./.tools/kapsel {verb} --config {argument} --target {t.Key}{local} --ci{extra}");
                if (verb != "doctor") sb.AppendLine("        if: " + buildCondition);
                sb.AppendLine("        env:");
                // Do not interpolate user-controlled workflow inputs in shell scripts.
                sb.AppendLine("          KAPSEL_CI_RECIPE: ${{ inputs.recipe_hash }}");
                if (t.EntryId == "desktop") sb.AppendLine("          KAPSEL_CI_MODE: ${{ inputs.publish_mode }}");
                if (verb != "doctor") foreach (var variable in variables) sb.AppendLine("          " + variable + ": ${{ secrets." + variable + " }}");
            }
            const string output = "kapsel-output-${{ github.run_id }}-${{ github.run_attempt }}";
            CliStep("doctor");
            if (t.Platform == "win" && variables.Length != 0) CliStep("cert check", " --json");
            CliStep("check");
            CliStep("build", " --output " + output + " --json");
            sb.AppendLine("      - uses: actions/upload-artifact@v4");
            sb.AppendLine("        if: " + buildCondition);
            sb.AppendLine("        with:");
            sb.AppendLine($"          name: {key}");
            if (ArchiveDelivery(t))
            {
                // Upload only the transport archive and its sidecar, never the raw bundle.
                var folder = output + "/*/*/" + t.Rid + "/" + t.Format + (t.Channel == null ? "" : "/" + t.Channel);
                sb.AppendLine("          path: |");
                sb.AppendLine("            " + folder + "/delivery.tar.gz");
                sb.AppendLine("            " + folder + "/manifest.json");
            }
            else sb.AppendLine("          path: " + output + "/");
            sb.AppendLine("          if-no-files-found: error");
            if (feed)
            {
                void Update(string action, string command, string flags)
                {
                    sb.AppendLine($"      - name: App Installer {action} ({command})");
                    sb.AppendLine($"        if: github.event_name == 'workflow_dispatch' && inputs.doctor_only != true && inputs.update_action == '{action}'");
                    sb.AppendLine("        env:");
                    sb.AppendLine("          KAPSEL_CI_RECIPE: ${{ inputs.recipe_hash }}");
                    if (action == "publish" && command == "publish") sb.AppendLine("          KAPSEL_UPDATES_ROOT: ${{ vars.KAPSEL_UPDATES_ROOT }}");
                    sb.AppendLine("        shell: pwsh");
                    sb.AppendLine("        run: |");
                    if (action == "publish" && command == "publish")
                        sb.AppendLine("          if (!$env:KAPSEL_UPDATES_ROOT -or ![IO.Path]::IsPathFullyQualified($env:KAPSEL_UPDATES_ROOT)) { throw 'Configure an absolute KAPSEL_UPDATES_ROOT on this runner' }");
                    sb.AppendLine($"          ./.tools/kapsel updates {command} --config {argument} --target {t.Key} --ci --json{flags}");
                }
                const string site = "${{ runner.temp }}/kapsel-site-${{ github.run_id }}-${{ github.run_attempt }}";
                Update("stage", "publish", " --input " + output + " --root \"$env:RUNNER_TEMP/kapsel-site-${{ github.run_id }}-${{ github.run_attempt }}\"");
                sb.AppendLine("      - uses: actions/upload-artifact@v4");
                sb.AppendLine("        if: inputs.doctor_only != true && inputs.update_action == 'stage'");
                sb.AppendLine("        with:");
                sb.AppendLine($"          name: {key}-updates");
                sb.AppendLine("          path: " + site + "/");
                sb.AppendLine("          if-no-files-found: error");
                if (executor == "selfHosted")
                {
                    Update("publish", "publish", " --input " + output + " --root \"$env:KAPSEL_UPDATES_ROOT\"");
                    Update("publish", "verify", " --input " + output);
                }
                Update("verify", "verify", "");
            }
        }
        return sb.ToString().ReplaceLineEndings("\n");
    }
}
