using Kapsel.Core;
using System.Text.Json;
using System.Text.Json.Serialization;

// Keep redirected JSON and workflow output UTF-8 even with a legacy Windows
// console code page, without changing the caller's console settings.
if (OperatingSystem.IsWindows() && Console.IsOutputRedirected)
    Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false)) { AutoFlush = true });

var usage = $"""
Kapsel {Automation.ToolVersion} · AwAUI packaging
  kapsel catalog [--arch x64|arm64|universal] [--json]
  kapsel init <project-or-folder> [--entry desktop=relative.csproj] [--target RID:format] [--config kapsel.json]
  kapsel doctor [--config kapsel.json] [--target RID:format[:channel]] [--all] [--json]
  kapsel cert list [--json]
  kapsel cert bind --profile NAME --thumbprint HEX40
  kapsel cert unbind --profile NAME
  kapsel cert check [--config kapsel.json] [--target RID:format] [--ci] [--json]
  kapsel updates check|verify --target RID:msix [--config kapsel.json] [--input DELIVERY] [--json]
  kapsel updates publish --target RID:msix --input DELIVERY --root SITE [--config kapsel.json] [--json]
  kapsel updates serve --root SITE [--port 8357]
  kapsel list|plan|check|build [--config kapsel.json] [--target RID:format[:channel]] [--json]
  kapsel plan|check|build [--mode selfContained|singleFile|nativeAot] [--executor auto|local|github|selfHosted]
  kapsel build [--output artifacts] [--dry-run] [--allow-remote]
  kapsel probe [--config kapsel.json] [--json]
  kapsel workflow [--config kapsel.json] [--source] [--output .github/workflows/package.yml]

list / plan: inspect the recipe without running project code.
catalog: discover supported targets without a recipe. doctor: inspect tools and show installation guidance.
--arch x64|arm64|universal: filter catalog, list, plan, doctor, check, build or workflow. Repeat to combine.
--all: include optional tools for this machine in doctor. No installations are performed.
check: validate the build route without contacting GitHub. build: run only on trusted projects.
probe: check the configured GitHub account, workflow and commit without starting a run.
cert: Windows CurrentUser/My. Bind only saves a local alias; CI requires the thumbprint environment variable.
updates: check reads HTTPS metadata. verify downloads the MSIX, optionally comparing --input. publish requires Windows.
serve: read-only HTTP on 127.0.0.1, for a local reverse proxy terminating HTTPS. No certificate is installed.
--allow-remote: dispatch the saved recipe on the configured GitHub ref, not uncommitted sources.
--ci: force local execution and verify KAPSEL_CI_RECIPE / KAPSEL_CI_MODE from workflow inputs.
Repeat --target to select several targets. Without it, all targets are required.
workflow: defaults to .github/kapsel/Kapsel.Cli.{Automation.ToolVersion}.nupkg; --source builds from src/Kapsel.Cli.
Exit: 0 OK, 2 invalid input / preflight, 3 build failure, 130 cancellation.
""";
var json = args.Contains("--json");
var options = new JsonSerializerOptions(Recipe.Json);
options.Converters.Add(new JsonStringEnumConverter<Section>());
var jsonTypes = new CliJson(options);
void Print<T>(T result) => Console.WriteLine(JsonSerializer.Serialize(result, typeof(T), jsonTypes));
if (args.Length == 0 || args.Any(s => s is "-h" or "--help")) { Console.WriteLine(usage); return 0; }
if (args[0] == "--version") { Console.WriteLine(Automation.ToolVersion); return 0; }
var grouped = args[0] is "cert" or "updates";
var verb = grouped ? args[0] + " " + args.ElementAtOrDefault(1) : args[0];
using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancellation.Cancel(); };
try
{
    var config = "kapsel.json"; string? output = null, project = null;
    string? input = null, root = null, profile = null, thumbprint = null;
    var port = 8357;
    var noRecipe = verb is "cert list" or "cert bind" or "cert unbind" or "updates serve";
    var keys = new HashSet<string>();
    var architectures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    var entries = new Dictionary<string, string>();
    bool dry = false, source = false, allowRemote = false, ci = false, inventory = false;
    string? mode = null, executor = null;
    for (int i = grouped ? 2 : 1; i < args.Length; i++)
    {
        string Value() => ++i >= args.Length || args[i].StartsWith("--") ? throw new ArgumentException("缺少选项值") : args[i];
        switch (args[i])
        {
            case "--config" when verb != "catalog" && !noRecipe: config = Value(); break;
            case "--profile" when verb is "cert bind" or "cert unbind": profile = Value(); break;
            case "--thumbprint" when verb == "cert bind": thumbprint = Value(); break;
            case "--input" when verb is "updates publish" or "updates verify": input = Value(); break;
            case "--root" when verb is "updates publish" or "updates serve": root = Value(); break;
            case "--port" when verb == "updates serve":
                if (!int.TryParse(Value(), out port)) throw new ArgumentException("需要数字端口。");
                break;
            case "--entry" when verb == "init":
                var pair = Value().Split('=', 2);
                if (pair.Length != 2 || pair[0] is not ("desktop" or "android" or "ios") || !entries.TryAdd(pair[0], pair[1]))
                    throw new ArgumentException("--entry 需要唯一的平台和相对路径，如 desktop=src/App.csproj");
                break;
            case "--output" when verb is "workflow" or "build": output = Value(); break;
            case "--target" when !noRecipe && verb is not ("probe" or "catalog"): keys.Add(Value()); break;
            case "--arch" when !noRecipe && verb is not ("probe" or "init"):
                var arch = Value().ToLowerInvariant();
                if (arch is not ("x64" or "arm64" or "universal")) throw new ArgumentException("未知架构，支持 x64、arm64 和 universal。");
                architectures.Add(arch); break;
            case "--all" when verb == "doctor": inventory = true; break;
            case "--source" when verb == "workflow": source = true; break;
            case "--json": break;
            case "--dry-run" when verb == "build": dry = true; break;
            case "--allow-remote" when verb == "build": allowRemote = true; break;
            case "--ci" when verb is "check" or "build" or "doctor" or "cert check" or "updates check" or "updates verify" or "updates publish": ci = true; break;
            case "--mode" when verb is "check" or "plan" or "build" or "doctor": mode = Value(); break;
            case "--executor" when verb is "check" or "plan" or "build" or "doctor": executor = Value(); break;
            default:
                if (verb == "init" && project == null && !args[i].StartsWith('-')) project = args[i];
                else throw new ArgumentException("未知参数：" + args[i]); break;
        }
    }
    bool MatchArch(string architecture) => architectures.Count == 0 || architectures.Contains(architecture);
    if (verb == "cert list")
    {
        var certs = WindowsCertificates.List();
        if (json) Print(certs);
        else foreach (var cert in certs) Console.WriteLine($"{cert.Subject}  {cert.Thumbprint}  {cert.NotAfter:yyyy-MM-dd}  {(cert.Ready ? cert.ExpiringSoon ? "即将过期" : "可用" : string.Join("；", cert.Problems))}");
        return 0;
    }
    if (verb is "cert bind" or "cert unbind")
    {
        if (!Planning.IsId(profile ?? "")) throw new ArgumentException("请用 --profile 指定别名。");
        if (verb == "cert bind") WindowsCertificates.Bind(profile!, thumbprint ?? throw new ArgumentException("请指定 --thumbprint。"));
        else WindowsCertificates.Unbind(profile!);
        var message = (verb == "cert bind" ? "已绑定本机签名配置：" : "已解除本机绑定，未删除证书：") + profile;
        if (json) Print(new CliMessage(Output: message)); else Console.WriteLine(message);
        return 0;
    }
    if (verb == "updates serve")
    {
        await UpdateServer.RunAsync(root ?? throw new ArgumentException("请指定 --root 站点目录。"), port, url =>
        {
            if (json) Print(new CliMessage(Output: url)); else Console.WriteLine("只读更新服务：" + url + " · 对外请使用 HTTPS 反向代理，Ctrl+C 停止");
        }, cancellation.Token);
        return 0;
    }
    if (verb == "catalog")
    {
        var formats = Catalog.All.Where(f => MatchArch(f.Architecture)).ToArray();
        if (json) Print(formats); else foreach (var f in formats) Console.WriteLine($"{f.Key}  {f.Label}  {f.Detail}");
        return 0;
    }
    if (verb == "init")
    {
        if (project == null) throw new ArgumentException("请指定入口项目、解决方案或目录");
        var imported = Projects.Open(project, entries);
        if (keys.Count > 0)
        {
            var selected = Catalog.All.Where(f => keys.Contains(f.Key)).ToArray();
            if (selected.Length != keys.Count) throw new ArgumentException("目标不受支持，请使用 kapsel catalog 查看目标 ID。");
            imported.Recipe.Targets = selected.Select(f => f.Create(imported.Recipe)).ToList();
            foreach (var t in imported.Recipe.Targets)
                if (!imported.Recipe.Projects.ContainsKey(t.EntryId)) throw new ArgumentException($"{t.Key} 缺少 {t.EntryId} 应用入口。");
        }
        var path = args.Contains("--config") ? Path.GetFullPath(config) : Path.Combine(imported.Directory, "kapsel.json");
        if (File.Exists(path)) throw new IOException("方案已存在，请勿覆盖：" + path);
        string Rebase(string relative)
        {
            var rebased = Path.GetRelativePath(Path.GetDirectoryName(path)!, Planning.Resolve(imported.Directory, relative)).Replace('\\', '/');
            if (!Planning.SafePath(rebased)) throw new InvalidDataException("入口项目和资源必须位于方案目录内");
            return rebased;
        }
        foreach (var entry in imported.Recipe.Projects.Values) entry.Path = Rebase(entry.Path);
        foreach (var asset in imported.Recipe.Components) asset.Source = Rebase(asset.Source);
        if (imported.Recipe.Product.Icon is { Length: > 0 } icon) imported.Recipe.Product.Icon = Rebase(icon);
        if (imported.Recipe.Product.License is { Length: > 0 } license) imported.Recipe.Product.License = Rebase(license);
        foreach (var t in imported.Recipe.Targets.Concat(imported.Recipe.DisabledTargets ?? [])) if (t.Entitlements is { Length: > 0 } entitlements) t.Entitlements = Rebase(entitlements);
        imported.Recipe.Save(path); if (json) Print(new CliMessage(Path: path)); else Console.WriteLine(path); return 0;
    }
    if (verb is not ("check" or "plan" or "list" or "workflow" or "build" or "probe" or "doctor" or "cert check" or "updates check" or "updates verify" or "updates publish")) throw new ArgumentException("未知命令，使用 kapsel --help 查看用法");
    var standalone = verb == "doctor" && !ci && !args.Contains("--config") && !File.Exists(config);
    if (!standalone && (!File.Exists(config) || !config.EndsWith(".json", StringComparison.OrdinalIgnoreCase))) throw new IOException("找不到 JSON 方案：" + config);
    var work = standalone ? new Workspace(new(), Environment.CurrentDirectory, null) : Projects.Open(config);
    if (verb == "probe")
    {
        var optionsRemote = work.Recipe.Remote ?? throw new InvalidDataException("请先配置 remote.repository。");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var status = await new GitHubActions().ProbeAsync(optionsRemote, timeout.Token);
        if (json) Print(status); else Console.WriteLine(status);
        return 0;
    }
    var targets = work.Recipe.Targets.Where(t => MatchArch(t.Architecture) && (keys.Count == 0 || keys.Contains(t.Key))).ToArray();
    if (targets.Length == 0 && (verb != "doctor" || architectures.Count > 0) || keys.Count > 0 && targets.Length != keys.Count)
        throw new ArgumentException("未找到匹配的目标。请使用 list 查看已启用的目标 ID。");
    if (verb == "workflow")
    {
        var yaml = Automation.Workflow(targets, source, Automation.ConfigurationPath(Automation.RepositoryRoot(Environment.CurrentDirectory), config));
        if (output != null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
            using var fs = new FileStream(output, FileMode.CreateNew, FileAccess.Write); using var writer = new StreamWriter(fs); writer.Write(yaml);
            if (json) Print(new CliMessage(Output: output)); else Console.WriteLine(output);
        }
        else if (json) Print(new CliMessage(Yaml: yaml)); else Console.Write(yaml);
        return 0;
    }
    if (ci)
    {
        if (allowRemote || executor is not (null or "local") || mode != null) throw new ArgumentException("--ci 仅允许在当前 Runner 执行，禁止递归派发。");
        if (Environment.GetEnvironmentVariable("KAPSEL_CI_RECIPE") is { Length: > 0 } expected && work.Recipe.Fingerprint() != expected)
            throw new InvalidDataException("Runner 上的方案与本地快照不一致，请提交方案并确认分支。");
        if (Environment.GetEnvironmentVariable("KAPSEL_CI_MODE") is { Length: > 0 } selected) mode = selected;
        executor = "local";
    }
    if (mode != null && !Planning.IsMode(mode)) throw new ArgumentException("未知桌面发布模式：" + mode);
    if (executor != null && !Planning.IsExecutor(executor)) throw new ArgumentException("未知构建位置：" + executor);
    work = work with { ModeOverride = mode, ExecutorOverride = executor, Ci = ci };
    if (verb == "cert check")
    {
        var signed = targets.Where(t => t.Platform == "win" && !string.IsNullOrWhiteSpace(t.SigningProfile)).ToArray();
        if (signed.Length == 0 || keys.Count != 0 && signed.Length != targets.Length) throw new ArgumentException("请选择已设置签名别名的 Windows 目标。");
        var checks = signed.Select(t => WindowsCertificates.Check(t, ci)).ToArray();
        if (json) Print(checks);
        else foreach (var check in checks) Console.WriteLine($"{check.Target}  {check.Profile}  {check.Source}  {check.Subject}  {check.NotAfter:yyyy-MM-dd}  {(check.Ready ? check.ExpiringSoon ? "即将过期" : "可用" : string.Join("；", check.Problems))}");
        return checks.All(c => c.Ready) ? 0 : 2;
    }
    if (verb is "updates check" or "updates verify" or "updates publish")
    {
        if (keys.Count != 1 || targets is not [var msix] || msix.Format != "msix") throw new ArgumentException("请用 --target 指定单个 MSIX 目标。");
        var updateResult = verb == "updates publish"
            ? await UpdateChannel.PublishAsync(work.Recipe, msix, input ?? throw new ArgumentException("请指定 --input 产物目录。"), root ?? throw new ArgumentException("请指定 --root 站点目录。"), cancellation.Token)
            : await UpdateChannel.InspectAsync(work.Recipe, msix, verb == "updates verify", input, cancellation.Token);
        if (json) Print(updateResult); else Console.WriteLine($"{updateResult.Target}  {updateResult.Status}  MSIX {updateResult.PackageVersion}  App Installer {updateResult.FeedVersion}  {updateResult.Sha256}  {updateResult.Directory}");
        return 0;
    }
    if (verb == "doctor")
    {
        var report = await Toolchain.InspectAsync(work, targets, inventory || standalone, cancellation.Token);
        if (json) Print(report); else Console.WriteLine(report.Describe());
        return report.Ready ? 0 : 2;
    }
    var plans = Planning.CheckAll(work, targets, verb == "check" || verb == "build" && !dry).Values.ToArray();
    if (verb == "build" && !dry && !allowRemote)
        foreach (var plan in plans.Where(p => p.Route.Remote))
            plan.Problems.Add(new(Section.Automation, $"确认 {work.Recipe.Remote?.Repository}@{work.Recipe.Remote?.Ref} 并加 --allow-remote 才能派发远程构建。"));
    if (verb != "build" || dry || plans.Any(p => !p.Ready))
    {
        if (json) Print(plans);
        else foreach (var plan in plans) Console.WriteLine($"{plan.Key}  {plan.File}  {plan.Route.ModeLabel} · {plan.Route.Label} ({plan.Route.Runner})  {plan.Route.Reason}  {string.Join("; ", plan.Problems.Select(p => p.Message))}");
        return verb == "list" || plans.All(p => p.Ready) ? 0 : 2;
    }
    var build = new Builder(work, output ?? Path.Combine(work.Directory, "artifacts"), e => Console.Error.WriteLine($"[{e.Target}] {e.Stage} {e.Message}"));
    var result = await build.BuildAsync(targets.Select(t => t.Key).ToArray(), cancellation.Token, allowRemote, ci);
    if (json) Print(result); else foreach (var row in result) Console.WriteLine($"{row.Target} {row.Status} {row.Directory}");
    return cancellation.IsCancellationRequested ? 130 : result.All(r => r.Status == "built") ? 0 : 3;
}
catch (OperationCanceledException)
{
    var error = cancellation.IsCancellationRequested ? "已取消" : "GitHub 连接检查超时。";
    if (json) Print(new CliMessage(Error: error)); else Console.Error.WriteLine(error);
    return cancellation.IsCancellationRequested ? 130 : 2;
}
catch (Exception ex)
{
    if (json) Print(new CliMessage(Error: ex.Message)); else Console.Error.WriteLine(ex.Message);
    return 2;
}
