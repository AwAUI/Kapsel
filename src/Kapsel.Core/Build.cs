using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace Kapsel.Core;

public record Artifact(string Name, long Bytes, string Sha256);
public record LinkArtifact(string Name, string Target);
public record Outcome(string Target, string Status, string? Directory, string Message, List<Artifact> Files,
    InstallFootprint? Footprint = null, BuildRoute? Route = null, string? RunUrl = null, string? Commit = null);
internal record PackageManifest(string Target, string Product, string Version, string Mode, List<Artifact> Files,
    InstallFootprint? Footprint, string? SigningProfile, bool Notarized, List<LinkArtifact>? Links = null,
    bool Installed = false, bool Published = false);
public record BuildEvent(string Target, string Stage, string Message);

/// <summary>One immutable plan per invocation. Only explicit builds execute project code.</summary>
public sealed partial class Builder
{
    readonly Workspace _work;
    readonly string _batch;
    readonly Action<BuildEvent> _report;
    Recipe R => _work.Recipe;
    Product P => R.Product;
    public Builder(Workspace workspace, string output, Action<BuildEvent> report)
    {
        _work = workspace with { Recipe = workspace.Recipe.Snapshot() };
        _batch = Path.Combine(Path.GetFullPath(output), R.Product.Version, $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..24]);
        _report = report;
    }
    public async Task<List<Outcome>> BuildAsync(IReadOnlyCollection<string> keys, CancellationToken token, bool allowRemote = false, bool ci = false)
    {
        ci |= _work.Ci;
        var results = new List<Outcome>();
        if (keys.Count == 0 || keys.Except(R.Targets.Select(t => t.Key)).Any()) throw new InvalidDataException("未选择有效目标");
        foreach (var t in R.Targets.Where(t => keys.Contains(t.Key)))
        {
            var plan = Planning.Check(_work with { Ci = ci }, t);
            try
            {
                token.ThrowIfCancellationRequested();
                if (!plan.Ready) throw new InvalidDataException(string.Join("；", plan.Problems.Select(x => x.Message)));
                _report(new(t.Key, "构建计划", $"{plan.Route.ModeLabel} · {plan.Route.Label} · {plan.Route.Runner}"));
                if (_work.Sample)
                {
                    foreach (var stage in new[] { "检查配置", "预览文件清单", "汇总交付步骤" })
                    {
                        _report(new(t.Key, stage, plan.File)); await Task.Delay(140, token);
                    }
                    results.Add(new(t.Key, "preview", null, "预演完成，未执行构建、签名或写入产物。", []));
                }
                else if (plan.Route.Remote)
                {
                    if (ci) throw new InvalidOperationException("CI 只能在当前 Runner 上构建，禁止递归派发。");
                    if (!allowRemote) throw new InvalidOperationException("尚未授权远程构建，请确认仓库和分支后使用 --allow-remote。");
                    if (_work.File == null || Projects.Open(_work.File).Recipe.Fingerprint() != R.Fingerprint())
                        throw new InvalidOperationException("构建快照与已保存的方案不同，请先保存并提交方案。");
                    results.Add(await RemoteBuild(t, plan.Route, token));
                }
                else results.Add(await BuildOne(t, plan.Route.Mode, ci, token));
            }
            catch (OperationCanceledException) { results.Add(new(t.Key, "cancelled", null, "已取消", [])); }
            catch (Exception ex) { results.Add(new(t.Key, "failed", null, ex.Message, [])); }
            results[^1] = results[^1] with { Route = plan.Route };
            _report(new(t.Key, results[^1].Status, results[^1].Message));
        }
        return results;
    }
    async Task<Outcome> BuildOne(Target t, string mode, bool ci, CancellationToken token)
    {
        string? windowsSigner = null;
        if (t.Platform == "win" && !string.IsNullOrEmpty(t.SigningProfile))
        {
            var check = WindowsCertificates.Check(t, ci, out windowsSigner);
            if (!check.Ready) throw new InvalidDataException(string.Join("；", check.Problems));
            _report(new(t.Key, "签名预检", check.ExpiringSoon ? "证书将在 30 天内过期。" : "已核对代码签名用途、有效期与离线证书链。"));
        }
        else foreach (var variable in Automation.Variables(t))
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(variable)))
                throw new InvalidDataException("缺少签名配置：" + variable);
        var entry = R.Projects[t.EntryId];
        var project = Planning.Resolve(_work.Directory, entry.Path);
        var meta = Projects.Inspect(project);
        var frameworks = meta.FrameworksFor(t.EntryId);
        if (entry.Framework == null && frameworks.Length > 1) throw new InvalidDataException("请在项目信息指定目标框架");
        var tfm = entry.Framework ?? frameworks.FirstOrDefault();
        var dest = Path.Combine(_batch, t.Rid, t.Format, t.Channel ?? "");
        var stage = Path.Combine(_batch, ".stage-" + Guid.NewGuid().ToString("N"));
        var pub = Path.Combine(stage, "publish");
        var final = Path.Combine(stage, "final");
        InstallFootprint? footprint = null;
        foreach (var asset in t.Assets(R))
        {
            var source = Path.TrimEndingDirectorySeparator(Planning.Resolve(_work.Directory, asset.Source));
            if (stage.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("组件目录不能包含输出目录");
        }
        Directory.CreateDirectory(final);
        try
        {
            var name = t.Filename(R);
            var path = Path.Combine(final, name);
            var args = new List<string> { "publish", project, "-c", R.Publish.Configuration, "--nologo", "-v:q", "-p:Version=" + t.VersionFor(R) };
            if (!string.IsNullOrEmpty(tfm)) args.AddRange(["-f", tfm]);
            if (t.EntryId != "desktop")
            {
                _report(new(t.Key, "发布应用", Path.GetFileName(project) + " · " + t.Rid));
                await Mobile(t, entry, stage, pub, path, [.. args, "-r", t.Rid, "-o", pub], token);
            }
            else
            {
                // NativeAOT emits a separate PDB/dSYM/dbg even with DebugType=None. Keep
                // it in the build tree, not in the payload of a standalone executable.
                args.AddRange(["--self-contained", "true", "-p:DebugType=None", "-p:DebugSymbols=false",
                    "-p:CopyOutputSymbolsToPublishDirectory=false",
                    mode == "nativeAot" ? "-p:PublishAot=true" : "-p:PublishAot=false",
                    mode == "singleFile" ? "-p:PublishSingleFile=true" : "-p:PublishSingleFile=false"]);
                if (t.Platform == "win" && !OperatingSystem.IsWindows()) args.Add("-p:EnableWindowsTargeting=true");
                if (mode == "singleFile") args.Add("-p:IncludeNativeLibrariesForSelfExtract=true");
                if (t.Platform == "win" && P.Icon?.EndsWith(".ico", StringComparison.OrdinalIgnoreCase) == true) args.Add("-p:ApplicationIcon=" + Planning.Resolve(_work.Directory, P.Icon));
                var exe = meta.Name + (t.Platform == "win" ? ".exe" : "");
                if (!Planning.SafePath(exe) || exe != Path.GetFileName(exe)) throw new InvalidDataException("请核对入口 AssemblyName：" + exe);
                foreach (var rid in t.Universal ? MacSlices : [t.Rid])
                {
                    var dir = t.Universal ? Path.Combine(stage, rid) : pub;
                    _report(new(t.Key, "发布应用", Path.GetFileName(project) + " · " + rid));
                    await Run(t, "dotnet", [.. args, "-r", rid, "-o", dir], token);
                    var main = Path.Combine(dir, exe);
                    if (!File.Exists(main)) throw new InvalidDataException("找不到应用入口：" + exe + "，请核对 AssemblyName 和 OutputType");
                    if (t.Platform is "win" or "linux")
                        _report(new(t.Key, "校验入口架构", VerifyCrossPublish(rid, main) + " · 未执行程序"));
                    if (t.Universal) await VerifyMacSlices(t, main, token, rid == "osx-x64" ? "x86_64" : "arm64");
                    if (!t.IsSetup && !(t.Universal && mode == "nativeAot")) foreach (var asset in t.Assets(R)) CopyAsset(asset, dir);
                }
                if (t.Universal && mode == "nativeAot") await MergeNativeMac(t, stage, pub, exe, token);
                _report(new(t.Key, "封装目标", name));
                if (t.IsSetup) footprint = InstallFootprint.Measure(_work, t, pub, token);
                switch (t.Platform)
                {
                    case "win": await Windows(t, stage, pub, path, exe, windowsSigner, token); break;
                    case "osx": await Mac(t, stage, pub, path, exe, token); break;
                    case "linux": await Linux(t, stage, pub, path, exe, token); break;
                }
            }
            token.ThrowIfCancellationRequested();
            if (!File.Exists(path) && !Directory.Exists(path)) throw new IOException("打包工具没有生成预期的文件。 ");
            _report(new(t.Key, "校验交付", "计算 SHA-256"));
            var files = new List<Artifact>();
            foreach (var file in Directory.EnumerateFiles(final, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false }).OrderBy(f => Path.GetRelativePath(final, f).Contains(Path.DirectorySeparatorChar)))
            {
                await using var stream = File.OpenRead(file);
                var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, token));
                files.Add(new(Path.GetRelativePath(final, file).Replace('\\', '/'), stream.Length, hash));
            }
            if (files.Count == 0) throw new InvalidDataException("产物为空");
            var links = Links(final);
            var summary = new PackageManifest(t.Key, P.Name, t.VersionFor(R), mode, files, footprint, t.SigningProfile, t.Notarize == true, links);
            await File.WriteAllTextAsync(Path.Combine(final, "manifest.json"), JsonSerializer.Serialize(summary, CoreJson.Wire.PackageManifest), token);
            if (ci && Automation.ArchiveDelivery(t))
            {
                _report(new(t.Key, "封装 CI 交付", "delivery.tar.gz"));
                await ArchiveForRunner(stage, final, token);
            }
            token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            Directory.Move(final, dest);
            return new(t.Key, "built", dest, "已生成并计算校验值；尚未验证安装与线上分发。", files, footprint);
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
    }
    // Check the apphost rather than its extension. Never run a foreign binary.
    internal static string VerifyCrossPublish(string rid, string path)
    {
        using var file = File.OpenRead(path);
        var arm = rid.EndsWith("-arm64", StringComparison.Ordinal);
        if (rid is "win-x64" or "win-arm64")
        {
            using var pe = new PEReader(file);
            var headers = pe.PEHeaders;
            if (!headers.IsDll && headers.CoffHeader.Machine == (arm ? Machine.Arm64 : Machine.Amd64) && headers.PEHeader?.Magic == PEMagic.PE32Plus)
                return arm ? "PE32+ ARM64" : "PE32+ x64";
        }
        if (rid is "linux-x64" or "linux-arm64" && !OperatingSystem.IsWindows())
        {
            Span<byte> header = stackalloc byte[20];
            file.ReadExactly(header);
            // ELF64 little-endian: EM_X86_64 = 62, EM_AARCH64 = 183.
            if (header[..6].SequenceEqual("\u007fELF\u0002\u0001"u8) && header[18] == (arm ? 183 : 62) && header[19] == 0 &&
                (File.GetUnixFileMode(path) & UnixFileMode.UserExecute) != 0) return arm ? "ELF64 ARM64" : "ELF64 x64";
        }
        throw new InvalidDataException($"交叉发布的入口格式、架构或执行权限不符合 {rid}：{Path.GetFileName(path)}");
    }
    Task<Outcome> RemoteBuild(Target t, BuildRoute route, CancellationToken token)
    {
        var remote = R.Remote ?? throw new InvalidDataException("未配置远程仓库。");
        return new GitHubActions().DispatchAsync(remote, t, route, R.Fingerprint(), _report,
            (folder, ct) => ReceiveDelivery(t, route, folder, ct), token);
    }
    void CopyAsset(Asset c, string pub)
    {
        var source = Planning.Resolve(_work.Directory, c.Source);
        var dest = Planning.Resolve(pub, c.Destination);
        if (Directory.Exists(dest) || File.Exists(dest)) throw new IOException($"组件 {c.Name} 与已有文件冲突");
        if (Path.GetFullPath(dest).StartsWith(Path.GetFullPath(source) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new IOException("组件目录不能包含输出目录");
        foreach (var file in ResourceFiles(source))
        {
            var output = Path.Combine(dest, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(output)!); File.Copy(file, output);
        }
    }
    static IEnumerable<string> ResourceFiles(string path)
    {
        foreach (var item in new DirectoryInfo(path).EnumerateFileSystemInfos())
        {
            if (item.LinkTarget != null) throw new IOException("组件中不能包含链接：" + item.Name);
            if (item is DirectoryInfo) { foreach (var file in ResourceFiles(item.FullName)) yield return file; }
            else yield return item.FullName;
        }
    }
    static List<LinkArtifact> Links(string root)
    {
        var result = new List<LinkArtifact>();
        var stack = new Stack<string>(); stack.Push(root);
        while (stack.TryPop(out var directory))
            foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
            {
                if (entry.LinkTarget is { } target) result.Add(new(Path.GetRelativePath(root, entry.FullName).Replace('\\', '/'), target));
                else if (entry is DirectoryInfo) stack.Push(entry.FullName);
            }
        return result.OrderBy(x => x.Name, StringComparer.Ordinal).ToList();
    }
    static string Secret(Target t, string suffix) => Environment.GetEnvironmentVariable(Automation.Variable(t, suffix)) is { Length: > 0 } s ? s : throw new InvalidDataException("缺少环境变量 " + Automation.Variable(t, suffix));
    Task<string> Run(Target t, string tool, IEnumerable<string> args, CancellationToken token, bool sensitive = false) =>
        RunProcess(_work.Directory, tool, args, token, sensitive, appImageArch: tool == "appimagetool" ? (t.Architecture == "arm64" ? "aarch64" : "x86_64") : null);
    internal static async Task<string> RunProcess(string directory, string tool, IEnumerable<string> args, CancellationToken token, bool sensitive = false, string? appImageArch = null, bool diagnostic = false)
    {
        token.ThrowIfCancellationRequested();
        var program = Planning.FindTool(tool) ?? throw new FileNotFoundException("缺少工具 " + tool);
        var jar = tool == "apksigner" && program.EndsWith(".jar", StringComparison.OrdinalIgnoreCase);
        var psi = new ProcessStartInfo(jar ? Planning.FindTool("java") ?? throw new FileNotFoundException("缺少 Java") : program) { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        if (appImageArch != null) psi.Environment["ARCH"] = appImageArch;
        if (tool is "apksigner" or "jarsigner" && Planning.JavaHome() is { } java) psi.Environment["JAVA_HOME"] = java;
        if (diagnostic)
        {
            psi.Environment["DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE"] = "true";
            psi.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
            psi.Environment["DOTNET_NOLOGO"] = "1";
        }
        if (tool == "gh")
        {
            psi.Environment["GH_PROMPT_DISABLED"] = "1";
            psi.Environment["GH_HOST"] = "github.com";
            psi.Environment["GH_NO_UPDATE_NOTIFIER"] = "1";
            psi.Environment.Remove("GH_DEBUG");
        }
        if (jar) { psi.ArgumentList.Add("-jar"); psi.ArgumentList.Add(program); }
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        foreach (var key in psi.Environment.Keys.Where(k => k.StartsWith("KAPSEL_", StringComparison.OrdinalIgnoreCase)).ToArray()) psi.Environment.Remove(key);
        using var process = Process.Start(psi) ?? throw new IOException("无法启动 " + tool);
        using var cancellation = token.Register(() => { try { process.Kill(true); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { } });
        var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync(CancellationToken.None);
        var output = await stdout;
        var error = await stderr;
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0)
        {
            var detail = FailureDetail(output, error, directory, sensitive, tool == "dotnet");
            throw new IOException($"{tool} 退出码 {process.ExitCode}：{detail}");
        }
        return diagnostic ? output + "\n" + error : output;
    }
    internal static string FailureDetail(string stdout, string stderr, string root, bool sensitive, bool publish = false)
    {
        if (sensitive)
        {
            // Signed publishes may echo arbitrary MSBuild properties. Only expose codes and trusted hints.
            if (publish)
            {
                var codes = System.Text.RegularExpressions.Regex.Matches(stderr + "\n" + stdout,
                    @"(?i)(?:error|错误)\s+([a-z]{1,12}[0-9]{3,6})\s*[:：]")
                    .Select(m => m.Groups[1].Value.ToUpperInvariant()).Distinct().Take(8).ToArray();
                if (codes.Length > 0) return string.Join("；", codes.Select(code => code + (code switch
                {
                    "XA0031" or "XA0032" => "：JDK 版本过低，请检查 JAVA_HOME 和 Android 工具链要求。",
                    "NETSDK1147" => "：缺少所需工作负载，请运行 dotnet workload restore。",
                    _ => "：请根据错误码检查项目与工具链。"
                })));
            }
            return "请检查签名配置和工具链。";
        }
        var output = (stderr + "\n" + stdout).Trim();
        var errors = output.Split('\n').Where(s => s.Contains("error ", StringComparison.OrdinalIgnoreCase) || s.Contains("error:", StringComparison.OrdinalIgnoreCase) || s.Contains("错误"));
        var detail = string.Join("\n", errors.Distinct().Take(8));
        var text = Sanitize(detail.Length > 0 ? detail : output, root);
        return text.Length > 2000 ? text[..2000] + "…" : text;
    }
    public static string Sanitize(string value, string root)
    {
        var s = value.Replace(root, "<project>", StringComparison.OrdinalIgnoreCase);
        s = System.Text.RegularExpressions.Regex.Replace(s, @"(?i)(password|secret|token|apikey|keypass|storepass)\s*[:=]\s*\S+", "$1=***");
        return System.Text.RegularExpressions.Regex.Replace(s, @"(https?://[^?\s]+)\?\S+", "$1?***");
    }
}
