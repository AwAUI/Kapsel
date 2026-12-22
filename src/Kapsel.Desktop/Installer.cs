namespace Kapsel.Desktop;

public partial class MainPage
{
    readonly HashSet<string> _trial = [];
    readonly Dictionary<string, long> _sizes = [];
    CancellationTokenSource? _scan;
    InstallFootprint? _measured;
    bool _desktopLink;
    string _preset = "recommended";
    int _step;
    bool _accepted;
    string _installFolder = "";
    void ResetPreview()
    {
        _preset = "recommended";
        _trial.Clear();
        _step = 0; _accepted = false;
        if (Current is not { } t) return;
        _desktopLink = t.Shortcut == "selected";
        _installFolder = (t.Scope == "allUsers" ? @"C:\Program Files\" : @"%LocalAppData%\Programs\") + t.InstallationName(R);
        foreach (var c in R.Components) if (t.Policy(c.Id) is "required" or "selected") _trial.Add(c.Id);
    }
    InstallFootprint? LastMeasurement
    {
        get
        {
            if (Current is not { IsSetup: true } t) return null;
            if (_measured?.Matches(R, t) == true) return _measured;
            return _batches.SelectMany(b => b.Outcomes).FirstOrDefault(o => o.Target == t.Key && o.Footprint?.Matches(R, t) == true)?.Footprint;
        }
    }
    long? CoreSize => _workspace!.Sample ? 48L * 1024 * 1024 : LastMeasurement?.CoreBytes;
    long? AssetSize(string id)
    {
        if (_workspace!.Sample && id == "help") return 12L * 1024 * 1024;
        var asset = R.Components.FirstOrDefault(c => c.Id == id);
        if (asset != null && _sizes.TryGetValue(asset.Source, out var size)) return size;
        return LastMeasurement?.Components.TryGetValue(id, out var last) == true ? last : null;
    }
    string Estimate(Asset? c = null) => (c == null ? CoreSize : AssetSize(c.Id)) is { } size ? SizeText(size) : c == null ? "待发布" : "待计算";
    string Total => InstallFootprint.Total(CoreSize, _trial, AssetSize) is { } size ? SizeText(size) : "待计算";
    void ClearMeasurements()
    {
        _scan?.Cancel(); _scan = null; _measured = null; _sizes.Clear();
    }
    async void ScanSizes(string? published = null)
    {
        var work = _workspace!;
        if (Current is not { } current) return;
        if (published != null && !R.Projects.ContainsKey("desktop")) { Error("请先选择桌面入口项目。"); return; }
        _scan?.Cancel();
        var scan = _scan = new CancellationTokenSource();
        var dispatch = Root?.Host?.Dispatcher;
        var snapshot = work with { Recipe = R.Snapshot() };
        var t = snapshot.Recipe.Targets.Single(x => x.Key == current.Key);
        try
        {
            var (core, sizes) = await Task.Run(() =>
            {
                var measured = published == null ? null : InstallFootprint.Measure(snapshot, t, published, scan.Token);
                var bytes = new Dictionary<string, long>();
                foreach (var c in t.Assets(snapshot.Recipe)) bytes[c.Source] = measured?.Components[c.Id] ?? InstallFootprint.DirectoryBytes(Planning.Resolve(work.Directory, c.Source), scan.Token);
                return (measured, bytes);
            });
            dispatch?.Post(() =>
            {
                if (!IsMounted || _scan != scan) return;
                _scan = null;
                if (core != null) _measured = core;
                foreach (var (source, bytes) in sizes) _sizes[source] = bytes;
                Tell("已按未压缩文件计算体积");
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { dispatch?.Post(() => { if (IsMounted && _scan == scan) { _scan = null; Error(e.Message); } }); }
        finally { dispatch?.Post(scan.Dispose); }
    }
    void SetPreset(string preset, Target t)
    {
        _preset = preset;
        if (preset != "custom")
        {
            _trial.Clear();
            foreach (var c in t.Assets(R)) if (t.Policy(c.Id) == "required" || preset == "recommended" && t.Policy(c.Id) == "selected") _trial.Add(c.Id);
        }
        Refresh();
    }
    Node TrialOptions(Target t)
    {
        var controls = new List<Node>();
        if (HasOptions(t)) controls.Add(Choose(_preset, s => SetPreset(s, t), ("recommended", "推荐"), ("minimal", "最小"), ("custom", "自定义")));
        controls.Add(Spread(Check("主程序（必装）", true, _ => { }, true), Note(Estimate())));
        foreach (var c in t.Assets(R))
        {
            var policy = t.Policy(c.Id);
            var text = c.Name + (policy == "required" ? "（必装）" : policy == "selected" ? "（默认选中）" : "");
            controls.Add(Spread(Check(text, _trial.Contains(c.Id), on => { if (on) _trial.Add(c.Id); else _trial.Remove(c.Id); _preset = "custom"; Refresh(); }, policy == "required"), Note(Estimate(c))));
        }
        return Col(controls.ToArray());
    }
    Node TrialTask() => Spread(Check("创建桌面快捷方式", _desktopLink, on => { _desktopLink = on; Refresh(); }), Caption("附加任务"));
    bool HasOptions(Target t) => t.Assets(R).Any(c => t.Policy(c.Id) != "required");
    Node Preview(Target t)
    {
        var inner = new List<Node> { Note(R.Product.Name + " " + R.Product.Version + " · 首次安装"), Line(), Heading("安装选项概览"), TrialOptions(t) };
        if (t.Shortcut != "hidden") inner.Add(TrialTask());
        inner.AddRange([Line(),Box("kp-field",Spread(Note("预计安装占用"),Heading(Total)),Caption("选择不会改变安装包下载大小。")),
            Box("kp-actions",Button("预览向导",()=>Wizard(t),true,icon:L.ChevronRight))]);
        return Box("kp-sheet kp-preview", Box("kp-field", Spread(Heading("安装预览"), Link("恢复默认", () => { ResetPreview(); Refresh(); })), Caption("试选只影响预览，实际样式以安装器为准。")), Box("kp-group kp-wizard", inner.ToArray()));
    }
    void Wizard(Target t)
    {
        var steps = new List<string>();
        if (!string.IsNullOrEmpty(R.Product.License)) steps.Add("许可协议");
        if (t.AllowDirectoryChange == true) steps.Add("安装位置");
        if (HasOptions(t)) steps.Add("选择组件");
        if (t.Shortcut != "hidden") steps.Add("附加任务");
        steps.AddRange(["确认安装", "安装完成"]);
        _step = 0; _accepted = false;
        Show(() =>
        {
            var page = steps[_step];
            var end = _step == steps.Count - 1;
            var choices = string.Join("、", new[] { "主程序" }.Concat(t.Assets(R).Where(c => _trial.Contains(c.Id)).Select(c => c.Name)));
            Node content = page switch
            {
                "许可协议" => Col(Note("安装时将显示：" + R.Product.License), Check("我接受许可协议（预览）", _accepted, v => { _accepted = v; Refresh(); })),
                "安装位置" => Field("安装目录", Input(_installFolder, s => { _installFolder = s; Refresh(); })),
                "选择组件" => TrialOptions(t),
                "附加任务" => TrialTask(),
                "确认安装" => Col(Note(_installFolder), Note(choices), Note(_desktopLink ? "创建桌面快捷方式" : "不创建快捷方式")),
                _ => Col(Pill("预览结束", "kp-good", L.CircleCheck), Note("没有写入文件或更改系统设置。"))
            };
            var disabled = page == "许可协议" && !_accepted || page == "安装位置" && string.IsNullOrWhiteSpace(_installFolder);
            return Popup(R.Product.Name + " · 向导预览", Col(Spread(Heading(page), Caption($"{_step + 1} / {steps.Count}")),
                new Progress { Value = _step + 1, Max = steps.Count }, content, Line(), Spread(Note("预计安装占用"), T(Total))),
                Button(_step == 0 ? "退出预览" : "上一步", () => { if (_step == 0) Dismiss(); else { _step--; Refresh(); } }),
                Button(end ? "完成" : page == "确认安装" ? "模拟安装" : "下一步", () => { if (end) Dismiss(); else { _step++; Refresh(); } }, true, disabled));
        });
    }
    Node InstallerView(Target t)
    {
        var controls = new List<Node>();
        if (t.IsSetup)
        {
            controls.Add(Heading("安装位置"));
            controls.Add(Row(T("安装范围"), Box("kp-min", Choose(t.Scope, s => { t.Scope = s; Changed(true); }, ("currentUser", "仅当前用户"), ("allUsers", "所有用户"))), Grow(),
                Check("允许更改安装目录", t.AllowDirectoryChange == true, b => { t.AllowDirectoryChange = b; Changed(true); })));
            if (t.Scope == "allUsers") controls.Add(Caption("安装到系统程序目录，安装者需授予管理员权限。"));
            controls.Add(Line());
        }
        controls.Add(Spread(Heading(t.IsSetup ? "安装组件" : "包内资源"),
            _workspace!.Sample ? Box("") : IconButton("计算组件体积", L.RefreshCw, () => ScanSizes()), Button("添加组件", () => EditComponent(t), icon: L.Plus)));
        var rows = new List<Node>{
            Box("kp-table-head",Grow(T("内容","")),Box("kp-number",T("占用空间","")),Box("kp-min",T(t.IsSetup?"安装策略":"随包交付",""))),
            Box("kp-table-row",Grow(Clip(R.Product.Name+" 主程序","kp-medium")),T(Estimate(),"kp-number"),Box("kp-min",Pill("必装","",Shield)))
        };
        foreach (var c in R.Components)
        {
            var policy = t.Policy(c.Id);
            Node policyControl = t.IsSetup ? Choose(policy, s => { (t.Components ??= [])[c.Id] = s; Changed(true); }, ("required", "必装"), ("selected", "默认选中"), ("unselected", "默认不选"), ("excluded", "不包含")) :
                Check("包含", policy != "excluded", on => { t.Include ??= []; if (on) t.Include.Add(c.Id); else t.Include.Remove(c.Id); Changed(true); });
            rows.Add(Box("kp-table-row", Grow(Clickable("编辑" + c.Name, "kp-text-btn kp-edit", () => EditComponent(t, c), Clip(c.Name, "kp-link"), Glyph(L.Settings, 14))),
                T(Estimate(c), "kp-number"), Box("kp-min", policyControl)));
        }
        controls.Add(Box("kp-list", rows.ToArray()));
        if (t.IsSetup && !_workspace.Sample)
        {
            controls.Add(Spread(Caption(CoreSize == null ? "选择不含附加组件的发布目录，或完成一次安装版构建。" : _measured?.Matches(R, t) == true ? "主程序按所选发布目录估算。" : "主程序按最近成功构建估算。"), Link("选择发布目录", () => PickFile(path => ScanSizes(path), true), L.Folder)));
            if (R.Components.All(c => c.Id != "help")) controls.Add(Link("添加离线帮助", () => EditComponent(t, help: true), L.Plus));
        }
        if (t.IsSetup)
        {
            controls.Add(Line());
            controls.Add(Heading("附加任务"));
            controls.Add(Caption("主程序会添加到开始菜单。升级时沿用上次选择，取消勾选不会删除旧文件。"));
            controls.Add(Spread(Grow(T("创建桌面快捷方式", "kp-medium"), Caption("在“附加任务”页提供此选项，由安装者决定。")),
                Box("kp-min", Choose(t.Shortcut, s => { (t.Tasks ??= [])["desktopShortcut"] = s; Changed(true); }, ("hidden", "隐藏"), ("unselected", "默认不选"), ("selected", "默认选中")))));
        }
        else
        {
            controls.Add(Note(t.EntryId == "desktop" ? "在打包时固定文件内容，安装或运行时不再询问。" : "由系统或商店负责安装。离线帮助需移动应用自身支持读取。"));
            if (t.Format == "portableExe" && t.Include?.Count > 0) controls.Add(Button("改用便携 ZIP", () => UseZip(t)));
        }
        controls.Add(Issues(t, Section.Installer));
        return Split(Box("kp-block", controls.ToArray()), t.IsSetup ? Preview(t) : Contents(t));
    }
    void UseZip(Target t)
    {
        var f = Catalog.All.Single(f => f.Rid == t.Rid && f.Format == "portableZip");
        var zip = R.Enable(f);
        zip.Include = (zip.Include ?? []).Union(t.Include ?? []).ToList();
        R.Disable(t); PickTarget(zip.Key); Changed(true);
    }
    Node Contents(Target t) => Panel("文件清单", [Pill(t.Info.Label,"kp-blue"),T(t.Filename(R),"kp-medium"),Note(t.Info.Detail),Line(),
        Row(Glyph(Package),T("主程序")),..t.Assets(R).Select(c=>Row(Glyph(L.Folder),Grow(Clip(c.Destination+"/  ·  "+c.Name)),Caption(Estimate(c)))),
        Button("签名与更新",()=>Go(t,Section.Signing))]);
    void EditComponent(Target t, Asset? old = null, bool help = false)
    {
        var draft = help ? new Asset { Id = "help", Name = "离线帮助", Source = "extras/help", Destination = "help" } : old == null ? new Asset() : new Asset { Id = old.Id, Name = old.Name, Source = old.Source, Destination = old.Destination };
        void Apply()
        {
            if (!Planning.IsId(draft.Id) || string.IsNullOrWhiteSpace(draft.Name) || !Planning.SafePath(draft.Source) || !Planning.SafePath(draft.Destination)) { Error("请检查 ID、名称和相对路径，路径不得超出项目目录。"); return; }
            if (R.Components.Any(c => c != old && (c.Id == draft.Id || c.Destination == draft.Destination))) { Error("组件 ID 或安装路径与现有组件重复。"); return; }
            if (old == null)
            {
                R.Components.Add(draft);
                if (t.IsSetup) (t.Components ??= [])[draft.Id] = draft.Id == "help" ? "selected" : "unselected"; else (t.Include ??= []).Add(draft.Id);
            }
            else { old.Name = draft.Name; old.Source = draft.Source; old.Destination = draft.Destination; }
            _sizes.Remove(draft.Source);
            Dismiss(); Changed(true);
        }
        void Delete() => Confirm("移除组件？", "将从所有目标移除该组件，不删除源目录。", "移除", () =>
        {
            foreach (var target in R.Targets.Concat(R.DisabledTargets ?? [])) { target.Include?.Remove(draft.Id); target.Components?.Remove(draft.Id); }
            R.Components.Remove(old!); Changed(true);
        });
        Show(() => Popup(old == null ? "添加组件" : "编辑共享组件", Col(
            Pair(Grow(Field("组件 ID", old == null ? Input(draft.Id, s => draft.Id = s, "help") : T(draft.Id))), Grow(Field("显示名称", Input(draft.Name, s => draft.Name = s, "离线帮助")))),
            Field("来源目录", PathField(draft.Source, s => draft.Source = s, true)), Field("安装相对路径", Input(draft.Destination, s => draft.Destination = s, "help")),
            Caption("文件信息在所有目标间共享，安装策略仅修改当前目标。")),
            old != null ? Link("移除组件", Delete, css: "kp-red") : Box(""), Button("取消", Dismiss), Button("保存", Apply, true)));
    }
}
