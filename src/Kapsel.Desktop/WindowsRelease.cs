namespace Kapsel.Desktop;

public partial class MainPage
{
    CancellationTokenSource? _releaseTask;
    void StopReleaseTask()
    {
        _releaseTask?.Cancel();
        _releaseTask = null;
    }
    // A dialog owns its scan, request or loopback server. Never apply a late
    // result to a different project, and never block the UI on network I/O.
    void ReleaseTask(Func<CancellationToken, Task<Action>> work)
    {
        if (_releaseTask != null || Root?.Host?.Dispatcher is not { } dispatcher) return;
        var source = _releaseTask = new();
        _dialogError = ""; Refresh();
        _ = Task.Run(async () =>
        {
            Action? complete = null;
            string? error = null;
            try { complete = await work(source.Token); }
            catch (OperationCanceledException) when (source.IsCancellationRequested) { }
            catch (Exception e) { error = e.Message; }
            dispatcher.Post(() =>
            {
                source.Dispose();
                if (!IsMounted || source != _releaseTask) return;
                _releaseTask = null;
                if (error != null) _dialogError = error;
                else complete?.Invoke();
                Refresh();
            });
        });
    }

    void CertificateManager(Target target)
    {
        var alias = target.SigningProfile ?? "windows-release";
        var sample = _workspace!.Sample || Temporary;
        var supported = OperatingSystem.IsWindows() && !sample;
        var syncPublisher = false;
        SigningCertificate[]? certs = null;
        string? selected = null, bound = null;
        string result = "";
        void Scan()
        {
            var name = alias;
            var snapshot = R.Snapshot().Targets.Single(t => t.Key == target.Key);
            snapshot.SigningProfile = name;
            result = "";
            ReleaseTask(_ =>
            {
                var items = WindowsCertificates.List();
                var binding = Planning.IsId(name) ? WindowsCertificates.BoundThumbprint(name) : null;
                var check = WindowsCertificates.Check(snapshot);
                return Task.FromResult<Action>(() =>
                {
                    certs = items; bound = binding;
                    result = check.Ready ? $"预检通过：{check.Subject} · {check.NotAfter:yyyy-MM-dd} 到期" : string.Join("；", check.Problems);
                    selected = items.FirstOrDefault(c => c.Thumbprint == bound)?.Thumbprint ?? items.FirstOrDefault()?.Thumbprint;
                });
            });
        }
        void Apply(SigningCertificate? cert)
        {
            var name = alias;
            var sync = syncPublisher;
            ReleaseTask(_ =>
            {
                if (cert == null) WindowsCertificates.Unbind(name);
                else WindowsCertificates.Bind(name, cert.Thumbprint);
                return Task.FromResult<Action>(() =>
                {
                    bound = cert?.Thumbprint;
                    if (cert != null)
                    {
                        target.SigningProfile = name;
                        if (sync && target.Identity != null) target.Identity.Publisher = cert.Subject;
                        Changed();
                    }
                    else Recheck();
                    result = cert == null ? "已解除本机绑定，证书和方案别名未删除。" : "已绑定当前用户。请保存修改后的方案。";
                });
            });
        }
        Show(() =>
        {
            var busy = _releaseTask != null;
            var cert = certs?.FirstOrDefault(c => c.Thumbprint == selected);
            var valid = Planning.IsId(alias);
            var variable = Automation.Variable(new Target { SigningProfile = alias }, "THUMBPRINT");
            var hasEnv = supported && valid && Environment.GetEnvironmentVariable(variable) != null;
            var body = new List<Node>
            {
                Spread(T(WindowsCertificates.Store, "kp-medium"), Pill("Windows · 代码签名", "kp-blue", Shield)),
                Note("只读取证书公开信息。绑定仅在当前用户下保存指纹，不导出私钥，也不更改系统信任。"),
                Field("本机签名别名", busy ? T(alias) : Input(alias, s => { alias = s.Trim(); bound = null; certs = null; result = ""; Refresh(); }), valid ? null : "请使用字母、数字、点、短横线或下划线。"),
                Caption("CI 必须单独设置 " + variable)
            };
            if (!supported) body.Add(Note(sample ? "示例方案不读取真实证书。打开实际项目后，在 Windows 构建机选择证书。" : "请在 Windows 构建机打开此窗口，或运行 kapsel cert list。"));
            if (hasEnv) body.Add(T("同名环境变量覆盖本机绑定，请先核对构建机设置。", "kp-error"));
            if (busy) body.Add(new Progress { Indeterminate = true });
            if (certs is { Length: 0 }) body.Add(Note("没有找到代码签名证书。请在当前用户的个人证书库中配置代码签名证书和关联私钥。"));
            if (bound != null) body.Add(Spread(Caption("已绑定 · …" + bound[^8..]), Button("解除绑定", () => Apply(null), disabled: busy)));
            if (cert != null)
            {
                body.Add(Field("代码签名证书", Choose(selected, value => { selected = value; result = ""; Refresh(); },
                    certs!.Select(c => (c.Thumbprint, $"{c.Subject} · …{c.Thumbprint[^8..]}")).ToArray())));
                body.Add(Spread(T(cert.Ready ? cert.ExpiringSoon ? "30 天内到期" : "离线检查通过" : "不可用", cert.Ready ? "kp-medium" : "kp-error"),
                    Link("复制指纹", () => Copy(cert.Thumbprint), L.Copy)));
                body.Add(Caption($"签发者：{cert.Issuer}\n有效期：{cert.NotBefore:yyyy-MM-dd} 至 {cert.NotAfter:yyyy-MM-dd}\n私钥：{(cert.HasPrivateKey ? "已关联" : "未关联")} · 离线信任链：{(cert.TrustedOffline ? "通过" : "未通过")}"));
                body.AddRange(cert.Problems.Select(p => T(p, "kp-error")));
                if (target.Identity is { } identity && identity.Publisher != cert.Subject)
                {
                    body.Add(Note("MSIX 发布者与此证书不一致。更改已发布的身份可能导致无法原地升级。"));
                    body.Add(Check("同步当前 MSIX 发布者为 " + cert.Subject, syncPublisher, on => { syncPublisher = on; Refresh(); }));
                }
            }
            if (result != "") body.Add(Note(result));
            return Popup("Windows 签名证书管理器", Col(body.ToArray()), Button("关闭", Dismiss),
                Button("读取证书", Scan, disabled: !supported || !valid || busy),
                Button(bound == null ? "绑定证书" : "更新绑定", () => Apply(cert), true,
                    busy || !supported || !valid || hasEnv || cert?.Ready != true || target.Identity != null && target.Identity.Publisher != cert.Subject && !syncPublisher));
        });
    }

    void UpdateManager(Target target, string? delivery = null)
    {
        var recipe = R.Snapshot();
        var msix = recipe.Targets.Single(t => t.Key == target.Key);
        var feed = msix.AppInstaller!;
        var sample = _workspace!.Sample || Temporary;
        var source = delivery ?? _batches.SelectMany(b => b.Outcomes).FirstOrDefault(o => o.Target == target.Key && o.Status == "built")?.Directory ?? "";
        var site = ""; var port = "8357"; var tab = "online"; var status = ""; var confirmed = false;
        void Reset() { status = ""; _dialogError = ""; confirmed = false; Refresh(); }
        void Run(string action)
        {
            var folder = source; var root = site;
            status = ""; confirmed = false;
            ReleaseTask(async token =>
            {
                var response = action == "publish" ? await UpdateChannel.PublishAsync(recipe, msix, folder, root, token) :
                    await UpdateChannel.InspectAsync(recipe, msix, action == "verify", folder.Length == 0 ? null : folder, token);
                var state = response.Status switch
                {
                    "current" => "线上包版本与方案一致", "older" => "线上包版本较旧", "newer" => "线上包版本较新",
                    "published" => "已发布到站点目录", "unchanged" => "站点内容未变化", _ => "线上文件校验通过"
                };
                return () => status = $"{state}\nMSIX {response.PackageVersion} · 描述文件 {response.FeedVersion}" +
                    (response.Sha256 == null ? "" : $"\nSHA-256：{response.Sha256}\n" + (response.SignatureVerified ? "Windows 签名验证通过。" : "仅核对包结构，未验证 Windows 签名信任。"));
            });
        }
        void StartServer()
        {
            var dispatcher = Root!.Host!.Dispatcher!;
            var root = site;
            if (!int.TryParse(port, out var number)) { Error("请填写数字端口。"); return; }
            status = "";
            ReleaseTask(async token =>
            {
                await UpdateServer.RunAsync(root, number, url => dispatcher.Post(() =>
                {
                    if (IsMounted && !token.IsCancellationRequested) { status = "本机只读服务运行中：" + url; Refresh(); }
                }), token);
                return () => status = "本机只读服务已停止。";
            });
        }
        Node Folder(string label, string value, Action<string> set) => Field(label,
            Row(Grow(Input(value, v => { set(v); Reset(); })), Button("选择", () => PickFile(p => { set(p); Reset(); }, true))));
        Show(() =>
        {
            var busy = _releaseTask != null;
            var body = new List<Node>
            {
                Spread(T(msix.Key, "kp-medium"), Pill(msix.Identity?.Version ?? "未配置", "kp-blue")),
                new SegmentedControl { FullWidth = true, Value = tab, ValueChanged = v => { if (!busy) { tab = v; Reset(); } },
                    Options = [new("online", "线上校验"), new("publish", "发布更新"), new("serve", "本地服务")] }
            };
            if (sample) body.Add(Caption("示例仅供预览，不访问网络、不写入文件。"));
            if (tab != "serve") body.Add(Col(Caption("描述文件"), Note(feed.Uri), Caption("主包"), Note(feed.PackageUri)));
            if (busy) body.Add(new Progress { Indeterminate = true });
            else if (tab == "online")
            {
                body.Add(Note("检查只读取线上描述文件。完整校验还会下载 MSIX 并检查 MIME、分段下载与包身份，不安装应用。"));
                body.Add(Folder("用于比对 SHA-256 的产物目录（可选）", source, v => source = v));
                body.Add(Row(Button("检查线上版本", () => Run("check"), disabled: sample), Button("完整校验", () => Run("verify"), true, sample)));
            }
            else if (tab == "publish")
            {
                body.Add(Note("Windows 先验证签名，再写入新版本主包，最后替换描述文件。保留旧包，不允许降级。"));
                body.Add(Folder("MSIX 产物目录（含 manifest.json）", source, v => source = v));
                body.Add(Folder("HTTPS 站点根目录", site, v => site = v));
                body.Add(Check("确认发布到此目录并切换更新版本", confirmed, on => { confirmed = on; Refresh(); }));
                body.Add(Button("发布到站点", () => Run("publish"), true, sample || !OperatingSystem.IsWindows() || !confirmed || !Path.IsPathFullyQualified(source) || !Path.IsPathFullyQualified(site)));
            }
            else
            {
                body.Add(Note("仅监听 127.0.0.1，只提供 .msix 和 .appinstaller。对外接入需配置 HTTPS 反向代理。关闭窗口会停止服务。"));
                body.Add(Folder("更新站点根目录", site, v => site = v));
                body.Add(Field("本机端口", Input(port, v => { port = v; Reset(); })));
                body.Add(Button("启动只读服务", StartServer, true, sample || !Path.IsPathFullyQualified(site)));
            }
            if (status != "") body.Add(T(status, "kp-code"));
            return Popup("App Installer 更新服务", Col(body.ToArray()), Button("关闭", Dismiss), busy ? Button("停止", () => { StopReleaseTask(); Reset(); }) : Box(""));
        });
    }
}
