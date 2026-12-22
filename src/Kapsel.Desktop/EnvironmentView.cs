namespace Kapsel.Desktop;

public partial class MainPage
{
    CancellationTokenSource? _environmentScan;
    EnvironmentReport? _environment;
    string _environmentTarget = "all", _toolFilter = "required", _environmentError = "";

    void CancelEnvironmentScan()
    {
        _environmentScan?.Cancel();
        _environmentScan = null;
    }
    void ScanEnvironment()
    {
        if (_workspace == null || Root?.Host?.Dispatcher is not { } dispatcher) return;
        CancelEnvironmentScan();
        Recheck();
        var snapshot = _workspace with { Recipe = R.Snapshot() };
        var selected = snapshot.Recipe.Targets.Where(t => _environmentTarget == "all" || _environmentTarget == t.Key).ToArray();
        var scan = _environmentScan = new();
        _environment = null; _environmentError = "";
        if (selected.Length == 0) _toolFilter = "all";
        Refresh();
        _ = Task.Run(async () =>
        {
            EnvironmentReport? report = null;
            string error = "";
            try { report = await Toolchain.InspectAsync(snapshot, selected, true, scan.Token); }
            catch (OperationCanceledException) { }
            catch (Exception e) { error = "检测失败：" + e.Message; }
            dispatcher.Post(() =>
            {
                scan.Dispose();
                if (!IsMounted || _environmentScan != scan) return;
                _environmentScan = null; _environment = report; _environmentError = error;
                Refresh();
            });
        });
    }

    Node EnvironmentView()
    {
        var scope = Choose(_environmentTarget, value => { _environmentTarget = value; ScanEnvironment(); },
            [("all", "全部已选目标"), .. R.Targets.Select(t => (t.Key, t.Key))]);
        var report = _environment;
        var toolbar = Row(Grow(scope), _environmentScan == null ? Button("重新检测", ScanEnvironment, icon: L.RefreshCw) :
            Button("取消检测", () => { CancelEnvironmentScan(); _environmentError = "已停止检测。"; Refresh(); }),
            Button("复制报告", () => Copy(report!.Describe()), disabled: report == null, icon: L.Copy));
        if (report == null)
        {
            if (_environmentScan != null) return Col(toolbar, new Progress { Indeterminate = true }, Note("正在检查本机 SDK、工作负载和打包工具…"));
            return Col(toolbar, Blank(L.Settings, "检查本机构建环境", _environmentError.Length != 0 ? _environmentError : "检测只查询工具版本和安装位置，不运行项目、不安装软件。", Button("开始检测", ScanEnvironment, true)));
        }
        var required = report.Tools.Count(t => t.Required);
        var missing = report.Tools.Count(t => t.Required && !t.Available);
        var tools = report.Tools.Where(t => _toolFilter == "all" || t.Required && (_toolFilter != "missing" || !t.Available))
            .OrderByDescending(t => t.Required && !t.Available).ThenByDescending(t => t.Required).ToArray();
        var rows = new List<Node> { Box("kp-table-head", T("工具与版本", "kp-caption"), Grow(), Caption($"{required - missing} / {required} 项必需工具可用")) };
        foreach (var tool in tools)
        {
            var description = tool.Available ? tool.Version ?? tool.Path ?? "已检测" : tool.Problem ?? "不可用";
            rows.Add(Box("kp-target", Grow(Clip(tool.Name, "kp-medium"), Clip(description, "kp-caption")),
                tool.Available ? Pill("可用", "kp-good", L.Check) : tool.Required ? Pill("需处理", "kp-warn", L.TriangleAlert) : Pill("可选"),
                Link(tool.Available ? "详情" : "安装指引", () => ToolDetails(tool), L.ChevronRight)));
        }
        if (tools.Length == 0) rows.Add(Box("kp-table-row", Glyph(L.CircleCheck, 18), Note("当前范围没有缺失的必需工具。")));
        var table = Col(new SegmentedControl
        {
            FullWidth = true,
            Value = _toolFilter,
            ValueChanged = v => { _toolFilter = v; Refresh(); },
            Options = [new("required", "目标所需"), new("missing", $"缺少工具 ({missing})"), new("all", "全部工具")]
        }, Box("kp-list", rows.ToArray()), Caption("检测不会执行项目、安装工具或访问远程仓库。安装或调整 PATH 后请重新检测。"));
        var sdk = report.Tools.FirstOrDefault(t => t.Id == "dotnet");
        var ready = report.Targets.Count(t => t.Ready);
        var summary = new List<Node>
        {
            Spread(Heading("本机构建机"), Pill(report.Host + " · " + report.Architecture, "kp-blue")),
            DataRow("当前 .NET SDK", sdk?.Version ?? "未找到"),
            DataRow("已安装 SDK", $"{report.InstalledSdks.Length} 个版本"),
            Line(), Spread(T("目标环境", "kp-medium"), Pill($"{ready} / {report.Targets.Length} 就绪", report.Ready ? "kp-good" : "kp-warn"))
        };
        foreach (var item in report.Targets.OrderBy(t => t.Ready))
        {
            var t = R.Targets.Single(target => target.Key == item.Key);
            var state = item.Ready ? item.Route.Remote ? "待节点检测" : "工具可用" : item.Problems[0];
            summary.Add(Row(Grow(Clip(t.Key), Clip(state, item.Ready ? "kp-caption" : "kp-error")),
                Link(item.Ready ? "查看" : "处理", () => EnvironmentTargetDetails(item, t), L.ChevronRight)));
        }
        summary.Add(Caption("这里只检查工具和构建位置。签名、项目文件与资源由构建前检查确认。"));
        var info = Box("kp-sheet", summary.ToArray());
        return Col(toolbar, Compact ? Col(table, info) : Split(table, info));
    }
    void EnvironmentTargetDetails(TargetEnvironment status, Target target)
    {
        var route = status.Route;
        var body = new List<Node> { DataRow("目标", status.Key), DataRow("发布模式", route.ModeLabel), DataRow("执行位置", route.Label + " · " + route.Runner), Note(route.Reason) };
        body.AddRange(status.Problems.Select(p => T(p, "kp-error")));
        if (route.Remote) body.Add(Note("本机只检查 gh。工作流会在目标 Runner 上执行 kapsel doctor，再进行正式构建。"));
        body.Add(T("构建机需要", "kp-medium"));
        body.Add(Note(string.Join("、", Planning.Tools(target, route.Mode, R.Product.Icon).Prepend("dotnet").Select(Toolchain.Name))));
        Show(() => Popup("目标环境", Col(body.ToArray()), Button("关闭", Dismiss), Button("配置远程构建", () => Go(target, Section.Automation)),
            Button("调整构建位置", () => { Go(target, Section.Targets); TargetInfo(target); }, true)));
    }
    void ToolDetails(ToolCheck tool)
    {
        var body = new List<Node> { DataRow("检测状态", tool.Available ? "可用" : tool.Problem), DataRow("用途", tool.Required ? "必需工具" : "可选工具") };
        if (tool.Version != null) body.Add(Note(tool.Version));
        if (tool.Path != null) body.Add(T(tool.Path, "kp-code"));
        if (tool.Id == "dotnet" && _environment != null)
        {
            if (_environment.GlobalJson != null) body.Add(Note("SDK 选择规则：" + _environment.GlobalJson));
            if (_environment.InstalledSdks.Length > 0) body.Add(Note("已安装：" + string.Join("、", _environment.InstalledSdks)));
        }
        if (tool.Targets.Length > 0) body.Add(Note("关联目标：" + string.Join("、", tool.Targets)));
        body.Add(Line()); body.Add(Heading("安装指引")); body.Add(Note(tool.Guidance));
        if (tool.Command != null) body.Add(T(tool.Command, "kp-code"));
        Show(() => Popup(tool.Name, Col(body.ToArray()), Button("关闭", Dismiss),
            tool.Command == null ? Box("") : Button(tool.Command.StartsWith("https://", StringComparison.Ordinal) ? "复制下载地址" : "复制安装命令", () => Copy(tool.Command), true, icon: L.Copy)));
    }
}
