using System.Text.Json;
using System.Security.Cryptography;
using System.Text;

namespace Kapsel.Desktop;

sealed class Batch
{
    public string Name { get; set; } = "";
    public DateTime Started { get; set; } = DateTime.Now;
    public bool Preview { get; set; }
    public bool Remote { get; set; }
    public bool Finished { get; set; }
    public List<string> Targets { get; set; } = [];
    public List<BuildEvent> Events { get; set; } = [];
    public List<Outcome> Outcomes { get; set; } = [];
}

public partial class MainPage
{
    CancellationTokenSource? _cancel;
    bool Running => _cancel != null;
    List<Batch> _batches = [];
    Batch? _viewing;
    string _autoTarget = "all", _automationTab = "cli", _remoteInfo = "";
    CancellationTokenSource? _probe;
    bool _sourceWorkflow;
    string _repository = "";
    string HistoryFile => Path.Combine(UserSettings.Folder, "history-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_workspace!.File ?? _workspace.Directory)))[..20] + ".json");
    void LoadHistory()
    {
        _batches = []; _viewing = null; _autoTarget = "all"; _automationTab = "cli"; ResetProbe();
        _repository = Automation.RepositoryRoot(_workspace!.Directory);
        _sourceWorkflow = !_workspace.Sample && File.Exists(Path.Combine(_repository, "src", "Kapsel.Cli", "Kapsel.Cli.csproj"));
        if (Temporary || _workspace.Sample) return;
        try { if (File.Exists(HistoryFile)) _batches = JsonSerializer.Deserialize(File.ReadAllText(HistoryFile), DesktopJson.History.ListBatch) ?? []; }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { Tell("未能读取历史记录：" + ex.Message); }
        _viewing = _batches.FirstOrDefault();
    }
    void Review(IEnumerable<string>? only = null)
    {
        if (Running) { Nav(Section.History); return; }
        Recheck();
        var selected = R.Targets.Where(t => only == null || only.Contains(t.Key)).ToList();
        if (selected.Count == 0) { Nav(Section.Targets); Tell("请至少选择一个打包目标。"); return; }
        var ready = selected.Where(t => _plan[t.Key].Ready).ToList();
        var remote = ready.Where(t => _plan[t.Key].Route.Remote).ToArray();
        bool trust = false, sample = _workspace!.Sample;
        if (!sample && remote.Length > 0 && _dirty)
        {
            Confirm("请先保存方案", "远程构建会核对已提交的方案。保存后，请将方案和工作流提交到目标分支，再重新检查。", "保存方案", Save);
            return;
        }
        bool allowRemote = false;
        Show(() =>
        {
            var items = new List<Node> { Note(sample ? "示例仅预演打包流程，不执行项目代码，也不生成安装包。" : $"已就绪 {ready.Count} / {selected.Count} 项。发布模式和执行位置逐目标计算。") };
            if (remote.Length > 0) items.Add(Note("远程任务将使用 GitHub 上已提交的方案：" + R.Remote?.Repository + " @ " + R.Remote?.Ref + "。不会上传本地源码或未提交改动。请确认 GitHub ref 与仓库工作流可信。"));
            if (!sample && ready.Any(t => t.Notarize == true)) items.Add(Note("已启用 Apple 公证。开始构建后将向 Apple 提交对应的签名包。"));
            foreach (var t in selected)
            {
                var plan = _plan[t.Key];
                var issue = plan.Problems.FirstOrDefault();
                var route = issue == null ? $"{plan.Route.ModeLabel} · {plan.Route.Label} · {plan.Route.Runner}" : issue.Message;
                items.Add(Spread(Grow(Clip(plan.File), Clip(route, issue == null ? "kp-caption" : "kp-error")),
                    issue == null ? Pill(sample ? "可预演" : "就绪", "kp-good", L.Check) : Link("查看", () => { _entry = t.EntryId; _filter = t.Platform; Go(t, issue.Page); if (issue.Page == Section.Targets) TargetInfo(t); })));
            }
            if (!sample && ready.Count > 0) items.Add(Check("我信任此项目，允许执行还原、构建和打包工具", trust, on => { trust = on; Refresh(); }));
            if (!sample && remote.Length > 0) items.Add(Check("我确认将 GitHub Actions 派发到上述仓库和分支", allowRemote, on => { allowRemote = on; Refresh(); }));
            return Popup("检查并构建", Col(items.ToArray()), Button("返回", Dismiss),
                Button(sample ? "开始预演" : ready.Count < selected.Count ? "仅构建就绪目标" : "开始构建", () => Start(selected, ready, allowRemote), true, ready.Count == 0 || !sample && (!trust || remote.Length > 0 && !allowRemote)));
        });
    }
    void Start(List<Target> selected, List<Target> ready, bool allowRemote = false)
    {
        var work = _workspace!;
        var batch = new Batch { Name = R.Product.Name + " " + R.Product.Version, Preview = work.Sample, Remote = ready.Any(t => _plan[t.Key].Route.Remote), Targets = selected.Select(t => t.Key).ToList() };
        foreach (var t in selected.Except(ready)) batch.Outcomes.Add(new(t.Key, "skipped", null, _plan[t.Key].Problems[0].Message, []));
        _batches.Insert(0, batch); _batches = _batches.Take(20).ToList(); _viewing = batch;
        var dispatcher = Root!.Host!.Dispatcher!;
        var keys = ready.Select(t => t.Key).ToList();
        var cancel = _cancel = new CancellationTokenSource();
        var builder = new Builder(work, Path.Combine(work.Directory, "artifacts"), e => dispatcher.Post(() =>
        {
            if (!IsMounted || _cancel != cancel) return;
            batch.Events.Add(e); Refresh();
        }));
        Nav(Section.History);
        _ = Task.Run(async () =>
        {
            List<Outcome> rows;
            try { rows = await builder.BuildAsync(keys, cancel.Token, allowRemote); }
            catch (Exception e) { rows = keys.Select(k => new Outcome(k, "failed", null, e.Message, [])).ToList(); }
            dispatcher.Post(() =>
            {
                cancel.Dispose();
                if (_cancel != cancel) return;
                _cancel = null;
                if (!IsMounted || !_batches.Contains(batch)) return;
                batch.Outcomes.AddRange(rows); batch.Finished = true;
                if (rows.Any(o => o.Footprint != null)) ClearMeasurements();
                if (!Temporary && !work.Sample)
                {
                    try { Directory.CreateDirectory(UserSettings.Folder); File.WriteAllText(HistoryFile, JsonSerializer.Serialize(_batches, DesktopJson.History.ListBatch)); }
                    catch (Exception ex) { Tell(ex.Message); }
                }
                Tell(work.Sample ? "预演结束 · 没有生成文件" : $"构建结束 · {rows.Count(o => o.Status == "built")} 个目标成功");
            });
        });
    }
    static (string Text, string Color) StateLabel(string? state) => state switch
    {
        "built" => ("已生成", "kp-good"),
        "preview" => ("已预演", "kp-blue"),
        "failed" => ("失败", "kp-bad"),
        "skipped" => ("已跳过", "kp-warn"),
        "cancelled" => ("已取消", ""),
        null => ("等待中", ""),
        _ => (state, "kp-blue")
    };
    void Logs(Batch batch)
    {
        var log = Builder.Sanitize(string.Join("\n", batch.Events.Select(e => $"[{e.Target}] {e.Stage} · {e.Message}")), _workspace!.Directory);
        Show(() => Popup("构建日志", T(log, "kp-code"), Button("关闭", Dismiss), Button("复制", () => Copy(log)), Button("导出日志", () => PickFile(path => { File.WriteAllText(path, log); Dismiss(); Tell("已导出日志"); }, saveName: "kapsel.log"), true)));
    }
    void Details(Outcome row)
    {
        var info = Catalog.All.FirstOrDefault(f => f.Key == row.Target);
        var rows = new List<Node> { T(row.Target, "kp-medium"), Note(row.Message) };
        if (info != null) rows.Add(Note(info.Detail));
        if (row.Directory != null) rows.Add(Note(row.Directory));
        if (row.Route != null) rows.Add(Note("执行方式：" + row.Route.ModeLabel + " · " + row.Route.Label + " · " + row.Route.Runner));
        if (row.RunUrl != null) rows.Add(Row(Grow(Clip(row.RunUrl)), Link("复制 GitHub 运行链接", () => Copy(row.RunUrl), L.Copy)));
        if (row.Commit != null) rows.Add(Note("远程提交：" + row.Commit));
        foreach (var item in row.Files.Take(12)) rows.Add(Col(Spread(Grow(Clip(item.Name), Caption(SizeText(item.Bytes))), Link("复制 SHA-256", () => Copy(item.Sha256), L.Copy)), T(item.Sha256, "kp-code")));
        if (row.Files.Count > 12) rows.Add(Note("完整列表见产物目录中的 manifest.json。"));
        if (row.Status == "built" && row.Directory != null && R.Targets.FirstOrDefault(t => t.Key == row.Target) is { Format: "msix", AppInstaller: not null } msix)
            rows.Add(Button("更新服务", () => UpdateManager(msix, row.Directory)));
        Show(() => Popup("交付详情", Col(rows.ToArray()), Button("关闭", Dismiss), row.Directory == null ? Box("") : Button("打开目录", () => Reveal(row.Directory), true, icon: L.Folder)));
    }
    Node HistoryView()
    {
        if (_viewing is not { } batch) return Blank(History, "还没有构建记录", "开始构建后可在这里查看进度和产物。", Button("检查目标", () => Review(), true));
        var active = Running && _batches[0] == batch;
        var finished = batch.Finished ? batch.Outcomes.Count : batch.Outcomes.Count + batch.Events.Count(e => e.Stage is "built" or "preview" or "failed" or "cancelled");
        var failed = batch.Outcomes.Where(r => r.Status is "failed" or "skipped" or "cancelled").Select(r => r.Target).ToArray();
        var header = Row(Grow(Heading(batch.Name), Caption(batch.Started.ToString("yyyy-MM-dd HH:mm:ss"))), Pill(batch.Preview ? "预演 · 未生成文件" : batch.Remote ? "含远程构建" : "本机构建", "kp-blue"),
            Box("kp-min", Choose(_batches.IndexOf(batch).ToString(), i => { _viewing = _batches[int.Parse(i)]; Refresh(); }, _batches.Select((b, i) => (i.ToString(), b.Started.ToString("MM-dd HH:mm:ss"))).ToArray())));
        var entries = new List<Node> { Box("kp-table-head", Grow(T("打包目标", "")), T("状态与详情", "")) };
        foreach (var key in batch.Targets)
        {
            var row = batch.Outcomes.FirstOrDefault(o => o.Target == key);
            var last = batch.Events.LastOrDefault(e => e.Target == key);
            var label = StateLabel(row?.Status ?? last?.Stage);
            entries.Add(Box("kp-target", Grow(T(key, "kp-medium"), Clip(row?.Message ?? last?.Message ?? "等待构建", row?.Status == "failed" ? "kp-error" : "kp-caption")), Pill(label.Text, label.Color), row != null ? Link("详情", () => Details(row)) : Box("")));
        }
        return Box("kp-block", header, Spread(Note($"已处理 {finished} / {batch.Targets.Count} 个目标"), Link("查看日志", () => Logs(batch)),
            active ? Button("取消构建", () => Confirm("取消本次构建？", "已经完成的产物将保留。", "取消构建", () => _cancel?.Cancel())) :
                Button(failed.Length > 0 ? "重试未完成项" : "重新构建", () => Review(failed.Length > 0 ? failed : batch.Targets), disabled: Running, icon: L.RefreshCw)),
            new Progress { Max = batch.Targets.Count, Value = finished, Indeterminate = active && finished == 0 }, Box("kp-list", entries.ToArray()));
    }
    Node AutomationView()
    {
        if (R.Targets.Count == 0) return Blank(ConsoleIcon, "请先选择打包目标", "命令与工作流会使用当前目标。", Button("打包目标", () => Nav(Section.Targets)));
        var target = R.Targets.FirstOrDefault(t => t.Key == _autoTarget);
        var architectures = R.Targets.Select(t => t.Architecture).Distinct().ToArray();
        var arch = architectures.FirstOrDefault(a => _autoTarget == "arch:" + a);
        var config = Path.GetFileName(_workspace!.File) ?? "kapsel.json";
        var targets = target != null ? [target] : arch == null ? R.Targets : R.Targets.Where(t => t.Architecture == arch).ToList();
        var routes = targets.Select(t => Planning.Route(_workspace, t)).ToList();
        var remoteCount = routes.Count(r => r.Remote);
        var inputs = new List<Node>
        {
            Field("运行目标", Choose(target?.Key ?? (arch == null ? "all" : "arch:" + arch), s => { _autoTarget = s; Refresh(); },
                [("all", "全部已选目标"), .. architectures.Select(a => ("arch:" + a, "架构 · " + a)), .. R.Targets.Select(t => (t.Key, t.Key))])),
            new SegmentedControl
            {
                Options = [new("cli", "命令行"), new("workflow", "GitHub Actions"), new("remote", "远程构建")],
                Value = _automationTab, FullWidth = true, ValueChanged = v => { _automationTab = v; Refresh(); }
            }
        };
        if (_dirty || _workspace.File == null) inputs.Add(Note("请先保存方案，再从方案目录执行命令。"));
        void Command(string title, string command) => inputs.Add(Box("kp-field",
            Spread(T(title, "kp-medium"), Link("复制", () => Copy(command), L.Copy)), T(command, "kp-code")));
        var remote = R.Remote ?? new RemoteOptions();
        var workflowName = Planning.IsWorkflow(remote.Workflow) ? remote.Workflow : "package.yml";
        try
        {
            if (_automationTab == "cli")
            {
                string Cmd(string verb) => Automation.Command(verb, target, config) + (arch == null ? "" : " --arch " + arch);
                Command("查看计划", Cmd("plan"));
                Command("检测工具链", Cmd("doctor"));
                Command("检查构建环境", Cmd("check"));
                if (target is { Platform: "win", SigningProfile.Length: > 0 })
                {
                    Command("列出代码签名证书", "kapsel cert list --json");
                    Command("检查签名证书", $"kapsel cert check --config \"{config}\" --target {target.Key} --json");
                }
                var build = Cmd("build");
                if (remoteCount > 0 && !build.Contains("--allow-remote", StringComparison.Ordinal)) build += " --allow-remote";
                Command("执行打包", build);
                if (target is { Format: "msix", AppInstaller: not null })
                {
                    var selection = $" --config \"{config}\" --target {target.Key}";
                    Command("检查线上版本", "kapsel updates check" + selection);
                    Command("完整校验线上包", "kapsel updates verify" + selection);
                    Command("发布更新（替换两个目录）", "kapsel updates publish" + selection + " --input DELIVERY --root SITE");
                    Command("启动只读更新服务", "kapsel updates serve --root SITE --port 8357");
                }
                inputs.Add(remoteCount > 0 ? Note($"执行这条命令会授权 {remoteCount} 个目标在 {remote.Repository}@{remote.Ref} 上远程构建，请先确认仓库和分支。") :
                    Caption("加 --json 输出机器可读结果。加 --dry-run 只查看构建计划。"));
            }
            else if (_automationTab == "workflow")
            {
                inputs.Add(Field("仓库根目录", Row(Grow(Clip(_repository)), Button("更改", () => PickFile(p => { _repository = p; Refresh(); }, true)))));
                var relative = Automation.ConfigurationPath(_repository, Path.Combine(_workspace.Directory, config));
                inputs.Add(Caption("方案相对路径：" + relative));
                var yaml = Automation.Workflow(targets, _sourceWorkflow, relative);
                inputs.Add(Check("从仓库中的 src/Kapsel.Cli 构建工具", _sourceWorkflow, on => { _sourceWorkflow = on; Refresh(); }));
                inputs.Add(Note(_sourceWorkflow ? "适用于 Kapsel 源码仓库。" : $"请将 Kapsel.Cli.{Automation.ToolVersion}.nupkg 提交到仓库的 .github/kapsel/ 目录。"));
                inputs.Add(Row(Button("导出工作流", () => PickFile(path => { File.WriteAllText(path, yaml); Tell("已导出 GitHub Actions 工作流"); }, saveName: workflowName), true), Button("复制 YAML", () => Copy(yaml), icon: L.Copy)));
                inputs.Add(T(yaml, "kp-code"));
            }
            else
            {
                void SetRemote(Action<RemoteOptions> set) { ResetProbe(); set(R.Remote ??= new()); }
                inputs.Add(Note("使用本机 GitHub CLI 的登录状态。只构建所选分支或标签上已提交的代码，不上传本地源码。"));
                inputs.Add(Pair(Grow(Edit("仓库 owner/repo", remote.Repository, s => SetRemote(o => o.Repository = s.Trim()), "例如 awa-studio/MyApp")),
                    Grow(Edit("分支或标签", remote.Ref, s => SetRemote(o => o.Ref = s.Trim()), "main"))));
                inputs.Add(Edit("工作流文件名", remote.Workflow, s => SetRemote(o => o.Workflow = s.Trim()), "package.yml"));
                var problem = Planning.RemoteProblem(remote);
                if (problem != null && R.Remote != null) inputs.Add(T(problem, "kp-error"));
                inputs.Add(Row(Button(_probe == null ? "检查 GitHub 连接和工作流" : "正在检查…", ProbeRemote, true, problem != null || _probe != null, icon: L.RefreshCw)));
                if (_remoteInfo.Length != 0) inputs.Add(Note(_remoteInfo));
                Command("只检查连接，不派发构建", Automation.Command("probe", file: config));
            }
        }
        catch (InvalidDataException ex) { inputs.Add(T(ex.Message, "kp-error")); }
        var summary = new List<Node> { Heading("运行环境") };
        if (_automationTab == "workflow")
        {
            summary.Add(Note("每个目标单独分配构建机。手动运行可用 arch 筛选架构，勾选 doctor_only 仅检查节点工具链。"));
            if (targets.Any(t => t.AppInstaller != null)) summary.Add(Note("指定 MSIX 目标后，update_action 可选 stage 导出站点、verify 校验线上包，或在自托管节点选择 publish 发布并回查。"));
            summary.AddRange(targets.GroupBy(Planning.Runner).Select(g => DataRow(g.Key, $"{g.Count()} 项")));
            summary.AddRange([Line(), T("工作流位置", "kp-medium"), T(".github/workflows/" + workflowName, "kp-code"),
                Note("将工作流提交到默认分支后，可手动运行或推送 v 开头的标签触发。不会自动上传应用商店。")]);
        }
        else
        {
            summary.AddRange(routes.GroupBy(r => r.Label + " · " + r.Runner).Select(g => DataRow(g.Key, $"{g.Count()} 项")));
            if (target != null) summary.AddRange([DataRow("发布模式", routes[0].ModeLabel), Note(routes[0].Reason)]);
            summary.AddRange([Line(), T("构建位置", "kp-medium"), Note("自动模式优先在本机发布。配置仓库后，需要其他系统的目标将使用 GitHub Actions。可在打包目标中逐项调整。")]);
            if (_automationTab == "remote") summary.AddRange([T("派发前准备", "kp-medium"), Note("运行 gh auth login 登录 GitHub.com。提交方案和工作流后再检查连接。检查不会启动构建，也不会保存令牌。")]);
            else if (routes.Any(r => !r.CanBuildLocally || r.Remote)) summary.Add(Row(Button("配置远程构建", () => { _automationTab = "remote"; _previewOnly = false; Refresh(); })));
        }
        var secrets = targets.SelectMany(Automation.Variables).Distinct().ToArray();
        if (secrets.Length > 0) summary.AddRange([Line(), T("所需环境变量", "kp-medium"), Caption("在受信任的构建机预装证书或密钥库，使用 GitHub Secrets 注入引用与密码。"), T(string.Join("\n", secrets), "kp-code")]);
        return Split(Col(inputs.ToArray()), Box("kp-sheet", summary.ToArray()));
    }
    void ResetProbe()
    {
        _probe?.Cancel();
        _probe = null;
        _remoteInfo = "";
    }
    void ProbeRemote()
    {
        if (_probe != null || R.Remote is not { } remote || Planning.RemoteProblem(remote) != null) return;
        var options = new RemoteOptions { Repository = remote.Repository, Ref = remote.Ref, Workflow = remote.Workflow };
        var dispatcher = Root?.Host?.Dispatcher;
        if (dispatcher == null) return;
        var directory = _workspace!.Directory;
        var timeout = _probe = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        _remoteInfo = ""; Refresh();
        _ = Task.Run(async () =>
        {
            string result;
            try { result = (await new GitHubActions().ProbeAsync(options, timeout.Token)).ToString(); }
            catch (OperationCanceledException) { result = "连接检查超时，请检查网络后重试。"; }
            catch (Exception ex) { result = "检查失败：" + Builder.Sanitize(ex.Message, directory); }
            dispatcher.Post(() =>
            {
                timeout.Dispose();
                if (!IsMounted || _probe != timeout) return;
                _probe = null; _remoteInfo = result; Refresh();
            });
        });
    }
}
