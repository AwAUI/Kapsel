using Kapsel.Core;

static class ArchitectureChecks
{
    static void Expect(bool value, string message)
    {
        if (!value) throw new Exception(message);
    }
    static void LinuxPackageChecks(string temp)
    {
        var r = new Recipe { Product = new() { Name = "Demo", Id = "org.demo", Publisher = "Leaf 100%", LicenseId = "MIT" }, Projects = new() { ["desktop"] = new() { Path = "Demo.csproj", Framework = "net10.0" } } };
        var w = new Workspace(r, temp, null);
        Target Add(string key) => r.Enable(Catalog.All.Single(o => o.Key == key));
        bool Ready(Target t) => !Planning.Check(w, t, false).Problems.Any(p => p.Page == Section.Signing || p.Message.Contains("SPDX"));
        var deb = Add("linux-x64:deb"); var rpm = Add("linux-arm64:rpm"); var tar = Add("linux-x64:tarGz");
        Expect(Ready(deb) && Ready(rpm) && rpm.Maintainer == null, "Linux package defaults");
        Expect(Planning.Tools(rpm).SequenceEqual(["rpmbuild"]) && Planning.Route(w, rpm, "linux", "x64").CanBuildLocally && !Planning.Route(w, rpm, "osx", "arm64").CanBuildLocally, "RPM toolchain and host");
        var control = LinuxPackages.DebControl(r, deb);
        Expect(control.Contains("\nDepends: libc6, ") && control.Contains(", libssl3t64 | libssl3, ") && control.EndsWith("Description: Demo\n"), "DEB declares run-time libraries");
        deb.Depends = [];
        Expect(Ready(deb) && !LinuxPackages.DebControl(r, deb).Contains("Depends:"), "An empty list declares no dependency");
        deb.Depends = ["libc6 (>= 2.39)", " libx11-6 "];
        Expect(Ready(deb) && LinuxPackages.DebControl(r, deb).Contains("Depends: libc6 (>= 2.39), libx11-6\n") && r.Snapshot().Targets[0].Depends!.Count == 2, "Custom dependencies and roundtrip");
        foreach (var bad in new[] { "", " ", "a,b", "a\nPre-Depends: b", "%{lua:x}" })
        {
            deb.Depends = [bad];
            Expect(!Ready(deb), "Reject dependency: " + bad);
        }
        deb.Depends = null;
        tar.Depends = ["libc6"];
        Expect(!Ready(tar), "Dependencies need a package manager");
        var root = Path.Combine(temp, "it's 5% root");
        var app = Directory.CreateDirectory(Path.Combine(root, "usr", "lib", "demo")).FullName;
        foreach (var file in new[] { "Demo", "libfoo++.so", "libbar.so.1.2", "notes.so.txt" }) File.WriteAllText(Path.Combine(app, file), "");
        rpm.Description = "100% native";
        var spec = LinuxPackages.RpmSpec(r, rpm, root);
        Expect(spec.Contains("Summary: 100%% native\n") && spec.Contains("Vendor: Leaf 100%%\n") && spec.Contains("cp -a '" + Path.Combine(temp, "it'\\''s 5%% root") + "/.'") &&
            spec.Contains("License: MIT\n") && spec.Contains("Requires: libX11.so.6()(64bit)\n") && spec.Contains("%global __os_install_post %{nil}\n"), "Escape RPM macros and paths");
        Expect(spec.Contains("__requires_exclude ^(liblttng-ust[.]so[.0-9]*|libbar[.]so[.]1[.]2|libfoo[+][+][.]so)([(].*)?$\n") && !spec.Contains("pixmaps"), "Bundled libraries are not system requirements");
        foreach (var license in new[] { null, "", "MIT\nRequires: x", "%{lua:x}" })
        {
            r.Product.LicenseId = license;
            Expect(!Ready(rpm) && Ready(deb), "RPM license identifier");
        }
        r.Product.LicenseId = "MIT OR Apache-2.0";
        Expect(Ready(rpm), "SPDX expression");
        var yaml = Automation.Workflow([rpm]);
        Expect(yaml.Contains("apt-get install -y rpm") && yaml.Contains("ubuntu-24.04-arm") && !Automation.Workflow([deb]).Contains("apt-get"), "Hosted rpmbuild");
        rpm.Executor = "selfHosted";
        Expect(!Automation.Workflow([rpm]).Contains("apt-get"), "Leave self-hosted runners unchanged");
    }
    public static async Task Run()
    {
        var options = Catalog.All;
        Expect(options.Select(f => f.Key).Distinct().Count() == 29, "29 unique targets");
        foreach (var os in new[] { "win", "linux", "osx" })
        {
            var formats = options.Where(f => f.Platform == os).GroupBy(f => f.Architecture).ToArray();
            Expect(formats.Length == (os == "osx" ? 3 : 2) && formats.All(g => g.Select(f => f.Format).SequenceEqual(formats[0].Select(f => f.Format))), "Architecture format parity: " + os);
        }
        var temp = Directory.CreateTempSubdirectory("kapsel-arch-");
        try
        {
            var r = new Recipe { Product = new() { Name = "Demo", Id = "org.demo" }, Projects = new() { ["desktop"] = new() { Path = "Demo.csproj", Framework = "net10.0" } } };
            var w = new Workspace(r, temp.FullName, null);
            Target Add(string key) => r.Enable(options.Single(o => o.Key == key));
            var win = Add("win-arm64:setupExe"); var intel = Add("win-x64:setupExe");
            var msix = Add("win-arm64:msix"); var linux = Add("linux-arm64:tarGz");
            var mac = Add("osx-universal:macZip"); var image = Add("linux-arm64:appImage");
            Expect(r.Snapshot().Targets.Count == 6 && r.Targets.Select(t => t.Filename(r)).Distinct().Count() == 6, "Unique per-arch outputs and roundtrip");
            var builder = new Builder(w, temp.FullName, _ => { });
            var armScript = builder.InstallerScript(win, temp.FullName, "Demo.exe", Path.Combine(temp.FullName, win.Filename(r)));
            Expect(armScript.Contains("ArchitecturesAllowed=arm64") && armScript.Contains("ArchitecturesInstallIn64BitMode=arm64") && !armScript.Contains("x64compatible"), "ARM64 Inno Setup flags");
            Expect(intel.AppId == "org.demo.setup" && win.AppId == "org.demo.setup.arm64" &&
                armScript.Contains(@"DefaultDirName={autopf}\Demo (ARM64)") && armScript.Contains(@"{autoprograms}\Demo (ARM64)") &&
                armScript.Contains(@"{autodesktop}\Demo (ARM64)") && armScript.Contains("UsePreviousSetupType=yes") && armScript.Contains("UsePreviousTasks=yes"), "Independent installation, upgrade and shortcut identities");
            var armAppId = win.AppId;
            win.AppId = intel.AppId!.ToUpperInvariant();
            Expect(Planning.Check(w, win, false).Problems.Any(p => p.Message.Contains("不同的 AppId")), "Do not share architecture uninstall keys");
            win.AppId = armAppId;
            Expect(Toolchain.InnoProblem(new(6, 2, 2)) != null && Toolchain.InnoProblem(new(6, 3)) == null, "Inno 6.3 required for x64compatible");
            Expect(Builder.WindowsThumbprint("\u200e" + new string('a', 20) + " " + new string('B', 20))?.Length == 40 &&
                Builder.WindowsThumbprint(new string('z', 40)) == null, "Normalize Windows certificate fingerprints");
            Expect(Planning.ValidMsixName("Leaf.App-1") && new[] { "ab", "bad_id", "CON", "Lpt2.foo", "test.", new string('a', 51) }.All(s => !Planning.ValidMsixName(s)), "MSIX name constraints");
            Expect(Planning.ValidMsixVersion("1.65535.1.0") && new[] { "0.1.0.0", "1.65536.0.1", "1.0.0", "1.0.0.+1" }.All(s => !Planning.ValidMsixVersion(s)), "MSIX package version constraints");
            Expect(Builder.ReservedMsixPath("KapselAssets/44.png") && Builder.ReservedMsixPath("appxmanifest.XML") && !Builder.ReservedMsixPath("help/index.html"), "Reserved MSIX paths");
            Expect(msix.AppInstallerName(r) == "Demo-arm64.appinstaller", "ARM64 App Installer filename");
            Expect(msix.Identity!.Publisher == "" && !Planning.ValidMsixPublisher("CN=") && !Planning.ValidMsixPublisher("CN= ") &&
                !Planning.ValidMsixPublisher("Demo") && Planning.ValidMsixPublisher("CN=Demo, O=Leaf Studio, C=US"), "MSIX publisher subject syntax");
            msix.Identity.Publisher = "CN=";
            Expect(Planning.Check(w, msix, false).Problems.Any(p => p.Page == Section.Signing && p.Message.Contains("证书主题")), "Reject empty subject in old recipes");
            var otherMsix = Add("win-x64:msix");
            msix.AppInstaller = new UpdateFeed { Uri = "https://example.com/install", PackageUri = "https://example.com/download", Version = "1.0.0.0" };
            otherMsix.AppInstaller = new UpdateFeed { Uri = "https://EXAMPLE.COM:443/install", PackageUri = "https://example.com/x64.msix", Version = "1.0.0.0" };
            Expect(Planning.Check(w, msix, false).Problems.Any(p => p.Message.Contains("独立的下载地址")), "Do not let ARM64 overwrite an x64 feed");
            Expect(!Planning.Https("https://example.com/a#fragment") && !Planning.Https("https://user@example.com/file.msix"), "Reject ambiguous App Installer URLs");
            var footprint = InstallFootprint.Measure(w, win, temp.FullName, CancellationToken.None);
            Expect(footprint.Matches(r, win) && !footprint.Matches(r, intel), "Do not reuse measured sizes across architectures");
            Expect(Planning.Route(w, linux, "osx", "x64").CanBuildLocally && !Planning.Route(w, image, "linux", "x64").CanBuildLocally, "Cross-publish tar but require native AppImage tools");
            LinuxPackageChecks(temp.FullName);
            linux.PublishMode = "nativeAot";
            Expect(!Planning.Route(w, linux, "linux", "x64").CanBuildLocally && Planning.Route(w, linux, "linux", "arm64").CanBuildLocally, "Native host CPU gate");
            Expect(Planning.Tools(mac).Contains("lipo") && Planning.Tools(mac).Contains("clang"), "Universal dependencies");
            Expect(Planning.Tools(win, "nativeAot").Contains("win-sdk-arm64") && Planning.Tools(intel, "nativeAot").Contains("win-sdk-x64") &&
                !Planning.Tools(intel, "singleFile").Any(s => s.StartsWith("win-sdk-")), "Only Windows AOT requires target SDK link libraries");
            var kit = Path.Combine(temp.FullName, "Kits");
            string AddLib(string version, string group, string cpu, string file)
            {
                var sdk = Path.Combine(kit, "Lib", version);
                var dir = Directory.CreateDirectory(Path.Combine(sdk, group, cpu));
                File.WriteAllText(Path.Combine(dir.FullName, file), "");
                return sdk;
            }
            var older = AddLib("10.0.19041.0", "um", "x64", "kernel32.lib");
            var newer = AddLib("10.0.26100.0", "ucrt", "x64", "ucrt.lib");
            AddLib("10.0.26100.0", "um", "arm64", "kernel32.lib");
            Expect(Planning.WindowsSdkLibraries([kit], "x64") == null && Planning.WindowsSdkLibraries([kit], "arm64") == null, "Do not mix versions or architectures");
            AddLib("10.0.19041.0", "ucrt", "x64", "ucrt.lib");
            Expect(Planning.WindowsSdkLibraries([kit], "x64") == older, "Ignore incomplete SDK");
            AddLib("10.0.26100.0", "um", "x64", "kernel32.lib");
            Expect(Planning.WindowsSdkLibraries([kit], "x64") == newer, "Select newest complete SDK");
            Expect(Planning.Runner(mac) == "macos-latest" && Planning.Runner(win) == "windows-11-arm" && Planning.Runner(linux) == "ubuntu-24.04-arm", "Hosted ARM64 runners");
            var yaml = Automation.Workflow(r.Targets);
            Expect(yaml.Contains("Get-AuthenticodeSignature") && yaml.Contains("Get-FileHash") &&
                yaml.Contains("inputs.doctor_only != true && runner.environment == 'github-hosted'") &&
                !Automation.Workflow([msix]).Contains("innosetup-"), "Inno bootstrap limited to hosted setup jobs");
            Expect(yaml.Contains("doctor_only:") && yaml.Contains("if: inputs.doctor_only != true") && !yaml.Contains("-r osx-universal"), "Diagnostic-only dispatch and no synthetic RID passed to dotnet");
            Expect(yaml.Contains("inputs.arch == 'universal'") && yaml.Contains("inputs.arch == 'arm64'") && yaml.Contains("windows-11-arm") && yaml.Contains("ubuntu-24.04-arm") &&
                yaml.IndexOf("kapsel doctor", StringComparison.Ordinal) < yaml.IndexOf("kapsel check", StringComparison.Ordinal) && yaml.Contains("kapsel doctor --config kapsel.json --target osx-universal:macZip --executor local --ci"), "CI selector and runner preflight");
            mac.Executor = win.Executor = linux.Executor = "selfHosted";
            Expect(!Automation.Workflow([win]).Contains("Invoke-WebRequest"), "Never install software on self-hosted runners");
            Expect(Planning.Runner(win) == "[self-hosted, Windows, ARM64]" && Planning.Runner(linux) == "[self-hosted, Linux, ARM64]" && Planning.Runner(mac) == "[self-hosted, macOS]", "Self-hosted architecture selection");
            Expect(Toolchain.WorkloadVersion("\nandroid-net9  1.0\nandroid   37.2.1/11.0  SDK", "android") == "37.2.1/11.0", "Exact workload ID independent of locale");
            var report = await Toolchain.InspectAsync(w, [win], false, CancellationToken.None);
            Expect(!report.Ready && report.Tools.Single().Id == "gh" && report.Targets.Single().Route.Remote, "Local remote diagnostics require repository, not runner tools");
            var portable = Add("win-arm64:portableExe");
            r.Projects["desktop"].Framework = "net99.0";
            report = await Toolchain.InspectAsync(w, [portable], false, CancellationToken.None);
            Expect(!report.Ready && report.Tools.Any(c => c.Id == "dotnet") && report.Targets.Single().Problems.Any(p => p.Contains("SDK")), "SDK vs target framework");
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            try { await Toolchain.InspectAsync(w, [portable], true, cancellation.Token); throw new Exception("Cancelled diagnostic started"); }
            catch (OperationCanceledException) { }
        }
        finally { temp.Delete(true); }
        Console.WriteLine("Architecture and toolchain checks passed.");
    }
}
