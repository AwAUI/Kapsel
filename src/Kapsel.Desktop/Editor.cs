namespace Kapsel.Desktop;

public partial class MainPage
{
    static readonly (string Id, string Title)[] Entries = [("desktop", "桌面"), ("android", "Android"), ("ios", "iOS")];
    readonly Dictionary<string, string[]> _frameworks = [];
    string _entry = "desktop";
    Node PathField(string? path, Action<string> set, bool dir = false) => Row(Grow(Input(path, set, dir ? "相对目录" : "相对路径")), IconButton("浏览", L.Folder, () => PickFile(p =>
    {
        var relative = Path.GetRelativePath(_workspace!.Directory, p).Replace('\\', '/');
        if (!Planning.SafePath(relative)) { Error("请选择方案根目录下的文件或目录。 "); return; }
        set(relative); Refresh();
    }, dir)));
    Node Issues(Target t, Section page)
    {
        var errors = _plan[t.Key].Problems.Where(x => x.Page == page).Select(x => T(x.Message, "kp-error")).ToArray();
        return Box("kp-field", errors);
    }
    Node Edit(string label, string? value, Action<string> set, string hint = "", string? error = null) => Field(label, Input(value, s => { set(s); Changed(); }, hint, error != null), error);
    Node Number(string label, int? value, Action<int?> set) => Edit(label, value?.ToString(), s => set(int.TryParse(s, out var n) ? n : null), "整数");
    Node DataRow(string label, string? value) => Row(T(label, "kp-caption"), Grow(), T(string.IsNullOrEmpty(value) ? "未设置" : value, "kp-label kp-clip"));
    void GetFrameworks()
    {
        _frameworks.Clear();
        if (_workspace!.Sample) return;
        foreach (var (id, entry) in R.Projects)
        {
            if (!Planning.SafePath(entry.Path)) continue;
            try { _frameworks[id] = Projects.Inspect(Planning.Resolve(_workspace.Directory, entry.Path)).Frameworks.Where(f => Projects.Kind(f) == id).ToArray(); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or System.Xml.XmlException or UnauthorizedAccessException) { _frameworks[id] = []; }
        }
    }
    void SetEntry(string id, string path)
    {
        if (!R.Projects.TryGetValue(id, out var entry))
        {
            R.Projects[id] = entry = new();
        }
        if (entry.Path == path) return;
        entry.Path = path; entry.Framework = null;
        if (path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) && Planning.SafePath(path))
        {
            try
            {
                var meta = Projects.Inspect(Planning.Resolve(_workspace!.Directory, path));
                R.Projects[id] = Projects.FromProject(meta, id, _workspace.Directory, R.Product);
                _frameworks[id] = meta.FrameworksFor(id);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or System.Xml.XmlException or UnauthorizedAccessException)
            { _frameworks.Remove(id); Tell(ex.Message); }
        }
        else _frameworks.Remove(id);
        Changed();
    }
    Node ProjectView()
    {
        var product = R.Product;
        var id = _entry;
        var entry = R.Projects.GetValueOrDefault(id);
        var choices = _frameworks.GetValueOrDefault(id, []);
        var projectErrors = _plan.Values.SelectMany(v => v.Problems).Where(p => p.Page == Section.Project).Select(p => p.Message).Distinct().Select(t => T(t, "kp-error")).ToArray();
        var inputs = new List<Node>
        {
            Heading("应用信息"),Pair(Grow(Edit("应用名称",product.Name,s=>product.Name=s,error:Planning.ValidName(product.Name)?null:"请填写有效名称")),Grow(Edit("版本",product.Version,s=>product.Version=s,"1.0.0",Version.TryParse(product.Version,out _)?null:"格式如 1.0.0"))),
            Pair(Grow(Edit("应用 ID",product.Id,s=>product.Id=s,"com.example.app",Planning.IsId(product.Id)?null:"请填写有效的应用 ID")),Grow(Edit("发布者",product.Publisher,s=>product.Publisher=s))),
            Pair(Grow(Field("图标文件",PathField(product.Icon,s=>{product.Icon=s;Changed();}))),Grow(Field("许可协议",PathField(product.License,s=>{product.License=s;Changed(true);})))),
            Edit("许可证标识（SPDX，RPM 必填）",product.LicenseId,s=>product.LicenseId=string.IsNullOrWhiteSpace(s)?null:s,"如 MIT 或 LicenseRef-Proprietary"),
            Line(),Spread(Heading("应用入口"),Tabs(id,s=>{_entry=s;Refresh();},Entries)),
            Field("入口项目 · .csproj",PathField(entry?.Path,s=>SetEntry(id,s)))
        };
        if (entry != null)
        {
            inputs.Add(Field("目标框架", choices.Length > 0 ? Choose(entry.Framework, s => { entry.Framework = s; Changed(); }, choices.Select(f => (f, f)).ToArray()) : Input(entry.Framework, s => { entry.Framework = string.IsNullOrWhiteSpace(s) ? null : s; Changed(); }, "继承项目设置")));
        }
        inputs.Add(Pair(Grow(Field("构建配置", Choose(R.Publish.Configuration, s => { R.Publish.Configuration = s; Changed(); }, ("Release", "Release"), ("Debug", "Debug")))),
            Grow(Field("默认桌面发布模式", Choose(R.Publish.Mode, s => { R.Publish.Mode = s; Changed(); }, ("selfContained", "自包含"), ("singleFile", "单文件"), ("nativeAot", "NativeAOT"))))));
        inputs.AddRange(projectErrors);
        var counts = R.Targets.GroupBy(t => t.Platform).Select(g => DataRow(Catalog.Platforms[g.Key], $"{g.Count()} 个目标")).ToList();
        var preview = Panel("方案概览", Row(Box("kp-box", Glyph(Package, 24)), Grow(Clip(product.Name, "kp-medium"), Clip(product.Id, "kp-caption"))),
            DataRow("版本", product.Version), Line(), Col(counts.ToArray()), Button("管理打包目标", () => Nav(Section.Targets)), Line(), Caption("方案位置"),
            Note(_workspace!.Sample ? "示例 · 不会写入项目" : _workspace.File ?? Path.Combine(_workspace.Directory, "kapsel.json")),
            Caption("入口项目只读。修改 ID 或包名可能导致旧版本无法升级。"));
        return Split(Col(inputs.ToArray()), preview);
    }
    void Enable(FormatInfo f, bool enabled, bool notify = true)
    {
        var current = R.Targets.FirstOrDefault(t => t.Key == f.Key);
        if (enabled && current == null)
        {
            _targetKey = R.Enable(f).Key;
        }
        if (!enabled && current != null)
        {
            R.Disable(current);
            if (_targetKey == f.Key) _targetKey = R.Targets.FirstOrDefault()?.Key ?? "";
        }
        if (notify) Changed(true);
    }
    Node TargetsView()
    {
        void Filter() { _offsets.Remove(Section.Targets); Refresh(); }
        var groups = new List<Node>
        {
            Spread(T($"已选 {R.Targets.Count} 个目标", "kp-medium"),
                Box("kp-min", Choose(_filter, s => { _filter = s; Filter(); }, [("all", "所有平台"), .. Catalog.Platforms.Select(p => (p.Key, p.Value))])),
                Button("检查构建环境", () => Nav(Section.EnvironmentManager), icon: L.Settings),
                Button("重新检查", () => { Recheck(); Tell("已更新本机检查结果"); }, icon: L.RefreshCw)),
            new SegmentedControl { Options = [new("all", "全部架构"), new("x64", "x64"), new("arm64", "ARM64"), new("universal", "Universal")],
                Value = _architecture, FullWidth = true, ValueChanged = v => { _architecture = v; Filter(); } }
        };
        foreach (var (id, name) in Catalog.Platforms.Where(p => _filter == "all" || p.Key == _filter))
        {
            var available = Catalog.All.Where(f => f.Platform == id && (_architecture == "all" || f.Architecture == _architecture)).ToArray();
            if (available.Length == 0) continue;
            var count = R.Targets.Count(t => t.Platform == id && (_architecture == "all" || t.Architecture == _architecture));
            var items = new List<Node> { Box("kp-table-head", Check(name, count == available.Length, on => { foreach (var f in available) Enable(f, on, false); Changed(true); }, mixed: count > 0 && count < available.Length), Grow(), T($"{count} / {available.Length}", "kp-caption")) };
            foreach (var f in available)
            {
                var t = R.Targets.FirstOrDefault(x => x.Key == f.Key);
                var problem = t == null ? null : _plan[f.Key].Problems.FirstOrDefault();
                var state = problem == null ? Pill(_workspace!.Sample ? "示例" : "就绪", "kp-good", L.Check) : Pill(problem.Page is Section.Targets or Section.EnvironmentManager ? "环境要求" : "需配置", "kp-warn", L.TriangleAlert);
                var row = new List<Node> { Check(f.Label, t != null, on => Enable(f, on)), T(f.Rid, "kp-chip"), Grow(Clip(problem?.Message ?? (t?.Filename(R) ?? f.Detail), problem == null ? "kp-caption" : "kp-error")) };
                if (t != null)
                {
                    if (!Small) row.Add(_validation != null && problem == null ? Pill("检查中") : state);
                    row.Add(Link(problem == null ? "配置" : "查看", () => TargetInfo(t), L.ChevronRight));
                }
                items.Add(Box("kp-target", row.ToArray()));
            }
            groups.Add(Box("kp-list", items.ToArray()));
        }
        if (groups.Count == 2) groups.Add(Blank(Package, "当前平台不支持此架构", "更换筛选条件不会修改已选目标。", Button("清除筛选", () => { _filter = _architecture = "all"; Filter(); })));
        return Box("kp-block", groups.ToArray());
    }
    void TargetInfo(Target t)
    {
        Show(() => Popup(t.Info.Label, Col(Note(t.Info.Detail), T(t.Filename(R), "kp-code"),
            DataRow("运行时", t.Rid), DataRow("构建方式", Planning.Route(_workspace!, t).ModeLabel), DataRow("构建环境", Planning.Route(_workspace!, t).Label + " · " + Planning.Route(_workspace!, t).Runner), Note(Planning.Route(_workspace!, t).Reason),
            t.EntryId == "desktop" ? Field("目标发布模式", Choose(t.PublishMode ?? "inherit", value => { t.PublishMode = value == "inherit" ? null : value; Changed(true); },
                ("inherit", "继承全局默认"), ("selfContained", "自包含"), ("singleFile", "单文件发布"), ("nativeAot", "NativeAOT"))) : Box(""),
            Field("构建位置", Choose(t.Executor ?? "auto", value => { t.Executor = value == "auto" ? null : value; Changed(true); },
                ("auto", "自动路由"), ("local", "强制本机"), ("github", "GitHub Actions"), ("selfHosted", "自托管节点"))),
            t.Executor == "selfHosted" ? Edit("自托管 Runner 标签（可留空）", t.RunnerLabel, s => t.RunnerLabel = string.IsNullOrWhiteSpace(s) ? null : s.Trim(), "例如 release-node") : Box(""),
            Spread(Note("构建机需要：" + string.Join("、", Planning.Tools(t, t.Mode(R), R.Product.Icon).Prepend("dotnet").Select(Toolchain.Name))), Link("检测环境", () => Go(t, Section.EnvironmentManager))),
            Col(_plan[t.Key].Problems.Select(p => p.Page == Section.Targets ? (Node)T(p.Message, "kp-error") : Link(p.Message, () => { _entry = t.EntryId; Go(t, p.Page); })).ToArray())),
            Button("签名与更新", () => Go(t, Section.Signing)), Button(t.IsSetup ? "安装体验" : "包含内容", () => Go(t, Section.Installer), true)));
    }
    readonly Dictionary<string, UpdateFeed> _feeds = [];
    Node SigningView(Target t)
    {
        var inputs = new List<Node> { t.Platform == "win" ? Spread(Heading(t.Info.Label), Button("证书管理器", () => CertificateManager(t), icon: Shield)) : Heading(t.Info.Label), Note(t.Info.Detail) };
        var project = R.Projects.GetValueOrDefault(t.EntryId);
        if (project == null) inputs.Add(Button("选择项目入口", () => { _entry = t.EntryId; Nav(Section.Project); }));
        if (t.IsSetup) inputs.Add(Edit("安装标识 AppId · 升级时保持不变", t.AppId, s => t.AppId = s));
        if (t.Format == "msix")
        {
            var ident = t.Identity ?? new();
            inputs.Add(Edit("包名称", ident.Name, s => { t.Identity = ident; ident.Name = s; }, "LeafStudio.Leaf",
                Planning.ValidMsixName(ident.Name) ? null : "使用 3–50 个英文字母、数字、点或短横线"));
            inputs.Add(Pair(Grow(Edit("发布者 · 证书主题", ident.Publisher, s => { t.Identity = ident; ident.Publisher = s; }, "CN=Leaf Studio",
                Planning.ValidMsixPublisher(ident.Publisher) ? null : "请填写完整证书主题，如 CN=Leaf Studio")), Grow(Edit("包版本", ident.Version, s => { t.Identity = ident; ident.Version = s; }, "1.0.0.0",
                Planning.ValidMsixVersion(ident.Version) ? null : "四段数字，首段不能为 0"))));
            inputs.Add(Line());
            inputs.Add(Toggle("生成 .appinstaller 更新描述文件", t.AppInstaller != null, on =>
            {
                if (on) t.AppInstaller = _feeds.GetValueOrDefault(t.Key) ?? new() { Version = ident.Version };
                else if (t.AppInstaller is { } feed) { _feeds[t.Key] = feed; t.AppInstaller = null; }
                Changed();
            }));
            if (t.AppInstaller is { } feed)
            {
                inputs.Add(Edit("描述文件地址", feed.Uri, s => feed.Uri = s, "https://…/" + t.AppInstallerName(R), Planning.Https(feed.Uri) ? null : "需要稳定的 HTTPS 地址"));
                inputs.Add(Edit("MSIX 下载地址", feed.PackageUri, s => feed.PackageUri = s, "https://…/" + t.Filename(R), Planning.Https(feed.PackageUri) ? null : "需要版本化 HTTPS 地址"));
                inputs.Add(Pair(Grow(Edit("描述文件版本", feed.Version, s => feed.Version = s, "1.0.0.0", Planning.Version4(feed.Version) ? null : "需要四段数字版本")), Grow(Number("启动检查间隔（0–255 小时）", feed.OnLaunchHours, n => feed.OnLaunchHours = n ?? -1))));
            }
        }
        if (t.Platform == "android" && project != null) inputs.Add(Pair(Grow(Edit("应用 ID", project.ApplicationId, s => project.ApplicationId = s)), Grow(Number("版本号 versionCode", project.VersionCode, n => project.VersionCode = n))));
        if (t.Platform == "ios" && project != null) inputs.Add(Pair(Grow(Edit("Bundle ID", project.BundleId, s => project.BundleId = s)), Grow(Edit("构建号", project.BuildNumber, s => project.BuildNumber = s))));
        if (t.EntryId != "desktop" && project != null)
        {
            inputs.Add(Pair(Grow(Edit("显示版本", project.DisplayVersion, s => project.DisplayVersion = string.IsNullOrWhiteSpace(s) ? null : s, "继承 " + R.Product.Version)),
                Grow(Edit("上次发布构建号（选填）", project.LastReleasedBuild, s => project.LastReleasedBuild = string.IsNullOrWhiteSpace(s) ? null : s, "填写后校验递增"))));
            inputs.Add(Caption("同一移动平台的渠道共用版本信息。上次发布值由你填写，不会自动查询商店。"));
        }
        if (t.IsLinuxPackage)
        {
            inputs.Add(Pair(Grow(Edit("包名", t.PackageName, s => t.PackageName = s)), Grow(Number("修订号", t.Revision, n => t.Revision = n))));
            if (t.Format == "deb") inputs.Add(Edit("维护者", t.Maintainer, s => t.Maintainer = s));
            inputs.Add(Edit("描述", t.Description, s => t.Description = s));
            // Split without trimming, so a comma typed at the end of the field is not lost.
            inputs.Add(Edit("系统依赖（用逗号分隔）", t.Depends == null ? null : string.Join(",", t.Depends), s => t.Depends = string.IsNullOrWhiteSpace(s) ? null : [.. s.Split(',')], "留空使用 AwAUI 默认运行库"));
            inputs.Add(Caption("默认运行库：" + string.Join("、", LinuxPackages.Defaults(t.Format))));
        }
        if (t.Platform != "linux")
        {
            inputs.Add(Line());
            inputs.Add(Edit(t.Format == "aab" ? "Play 上传密钥别名" : "签名配置别名", t.SigningProfile, s => t.SigningProfile = string.IsNullOrWhiteSpace(s) ? null : s, "不填写密码或私钥"));
            inputs.Add(Caption("凭据仅由构建机提供。填写别名不代表证书或签名已验证。"));
            if (t.Platform == "osx")
            {
                inputs.Add(Field("自定义权限文件（可选 .plist）", PathField(t.Entitlements, s => { t.Entitlements = string.IsNullOrWhiteSpace(s) ? null : s; Changed(); })));
                inputs.Add(Caption("正式签名时仅为 .NET JIT 应用添加 allow-jit。自定义文件与默认权限合并。"));
                inputs.Add(Toggle("提交 Apple 公证并装订票据", t.Notarize == true, on => { t.Notarize = on; Changed(); }));
                if (t.Notarize == true) inputs.Add(Note("构建时会向 Apple 上传签名包。请在钥匙串中预先配置 notarytool 凭据。"));
            }
        }
        else inputs.Add(Note("Linux 产物生成 SHA-256 校验值，当前不配置仓库签名。"));
        inputs.Add(Issues(t, Section.Signing));
        var summary = new List<Node> { Heading("交付检查"), T(t.Filename(R), "kp-code"), DataRow("应用版本", t.VersionFor(R)), DataRow("目标架构", t.Rid) };
        if (t.Platform != "linux") summary.Add(DataRow("签名状态", "未验证"));
        if (t.Platform == "ios") summary.AddRange([DataRow("开发团队", "待解析"), DataRow("描述文件有效期", "待验证")]);
        if (t.Platform == "android") summary.Add(DataRow("证书指纹", "待验证"));
        if (t.Platform == "osx") summary.Add(DataRow("Apple 公证", t.Notarize == true ? "构建时提交" : "未启用"));
        if (t.IsSetup) summary.AddRange([DataRow("安装范围", t.Scope == "allUsers" ? "所有用户" : "当前用户"), DataRow("默认目录名", t.InstallationName(R)),
            Note("同架构升级请保持 AppId 与安装范围不变，安装器会沿用上次的目录、组件与任务。")]);
        if (t.Format == "msix") summary.AddRange([DataRow("包版本", t.Identity?.Version ?? "未设置"),
            Note("证书主题必须与 Windows 当前用户个人证书库中的签名证书完全一致。打包后会验证签名与包身份。")]);
        if (t.Format == "msix" && t.AppInstaller != null) summary.AddRange([Line(), T(t.AppInstallerName(R), "kp-code"),
            Button("更新服务", () => UpdateManager(t), true), Link("复制描述文件地址", () => Copy(t.AppInstaller.Uri), L.Copy)]);
        summary.AddRange([Line(), Button("查看 CLI 命令", () => Nav(Section.Automation))]);
        return Split(Col(inputs.ToArray()), Box("kp-sheet", summary.ToArray()));
    }
}
