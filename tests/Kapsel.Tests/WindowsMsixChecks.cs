using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Xml.Linq;
using System.Text.Json;
using Kapsel.Core;

/// <summary>The SDK smoke test never changes trust. Desktop deployment is a separate, explicit opt-in.</summary>
static class WindowsMsixChecks
{
    static void Expect(bool value, string message)
    {
        if (!value) throw new InvalidDataException(message);
    }
    static void Reject(Action action, string reason)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception("MSIX accepted " + reason);
    }

    public static async Task Run(bool deploy = false)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Requires the Windows SDK.");
        if (deploy) WindowsMsixDeployment.RequireTestDesktop();
        var temp = Directory.CreateTempSubdirectory("kapsel-msix-");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        try
        {
            var dir = temp.FullName;
            var tag = Guid.NewGuid().ToString("N")[..16];
            var publisher = "KapselUpgrade-" + tag;
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=" + publisher, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.3") }, false));
            using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
            var signer = WindowsCertificates.Inspect(cert, DateTimeOffset.UtcNow);
            Expect(signer.CodeSigning && signer.HasPrivateKey && !signer.TrustedOffline && !signer.Ready, "Untrusted signer must not pass production preflight");
            var site = temp.CreateSubdirectory("site");
            await using var https = new TestUpdateSite(site.FullName);
            var pfx = Path.Combine(dir, "disposable.pfx");
            var exported = cert.Export(X509ContentType.Pfx);
            try { File.WriteAllBytes(pfx, exported); }
            finally { CryptographicOperations.ZeroMemory(exported); }
            var project = temp.CreateSubdirectory("Demo App");
            File.WriteAllText(Path.Combine(project.FullName, "Hello.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>
                  <TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType>
                </PropertyGroup></Project>
                """);
            File.WriteAllText(Path.Combine(project.FullName, "Program.cs"), "System.Console.WriteLine(\"Kapsel MSIX OK\");");
            File.WriteAllBytes(Path.Combine(dir, "logo.png"), Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAHgAAAA8CAYAAACtrX6oAAAAq0lEQVR4nO3RAQnAIAAAQWcWOy3xcmkKGTx3CR7+We+3B1nz7wDuMjjO4DiD4wyOMzjO4DiD4wyOMzjO4DiD4wyOMzjO4DiD4wyOMzjO4DiD4wyOMzjO4DiD4wyOMzjO4DiD4wyOMzjO4DiD4wyOMzjO4DiD4wyOMzjO4DiD4wyOMzjO4DiD4wyOMzjO4DiD4wyOMzjO4DiD4wyOMzjO4DiD4wyOMzjO4NF2ABxbArempcflAAAAAElFTkSuQmCC"));
            Task<string> RunTool(string tool, params string[] args) => Builder.RunProcess(dir, tool, args, timeout.Token);
            foreach (var (arch, version) in new[] { ("x64", "1.0.0"), ("x64", "1.0.1"), ("arm64", "1.0.0") })
            {
                if (deploy && arch != "x64") continue;
                var rid = "win-" + arch;
                var stage = temp.CreateSubdirectory(rid + "-" + version);
                var pub = stage.CreateSubdirectory("publish");
                var r = new Recipe { Product = new() { Name = "Demo App", Id = "org.awaui.KapselTest." + tag, Version = version, Publisher = publisher, Icon = "logo.png" } };
                var t = r.Enable(Catalog.All.Single(f => f.Key == rid + ":msix"));
                t.SigningProfile = "test-fixture";
                var feed = new UpdateFeed { Version = version + ".0", Uri = $"{https.Url}/{arch}.appinstaller", PackageUri = $"{https.Url}/{version}/{arch}.msix", OnLaunchHours = 0 };
                t.AppInstaller = feed;
                var builder = new Builder(new Workspace(r, dir, null), dir, _ => { });
                var package = Path.Combine(stage.FullName, t.Filename(r));
                var sidecar = Path.Combine(stage.FullName, t.AppInstallerName(r));
                // Small framework-dependent fixture: the regular self-contained publishing
                // and launch matrix is covered separately by package_smoke.py.
                await RunTool("dotnet", "publish", Path.Combine(project.FullName, "Hello.csproj"), "-c", "Release", "-p:Version=" + version, "-r", rid, "--self-contained", "false", "-o", pub.FullName);
                var main = Path.Combine(pub.FullName, "Hello.exe");
                Builder.VerifyCrossPublish(rid, main);
                File.WriteAllText(Path.Combine(pub.CreateSubdirectory("help").FullName, "readme.txt"), "Offline help");
                await RunTool("signtool", "sign", "/f", pfx, "/fd", "SHA256", main);
                await builder.PackMsix(t, pub.FullName, "Hello.exe", package, timeout.Token);
                Reject(() => Builder.CompleteMsix(t, r, package), "an unsigned package");
                Expect(!File.Exists(sidecar), "Unsigned package must not receive a feed");
                await RunTool("signtool", "sign", "/f", pfx, "/fd", "SHA256", package);
                Builder.CompleteMsix(t, r, package);
                Builder.CompleteMsix(t, r, package, received: true);
                var signature = Path.Combine(stage.FullName, "signature.bin");
                using (var zip = ZipFile.OpenRead(package)) zip.GetEntry("AppxSignature.p7x")!.ExtractToFile(signature);
                var check = Path.Combine(stage.FullName, "signature.ps1");
                File.WriteAllText(check, """
                    param($File, $Expected)
                    $ErrorActionPreference = 'Stop'
                    Add-Type -AssemblyName System.Security
                    $signed = [System.Security.Cryptography.Pkcs.SignedCms]::new()
                    $bytes = [IO.File]::ReadAllBytes($File)
                    if ([Text.Encoding]::ASCII.GetString($bytes, 0, 4) -ne 'PKCX') { throw 'Invalid P7X' }
                    $signed.Decode([byte[]]$bytes[4..($bytes.Length-1)])
                    $signed.CheckSignature($true)
                    if ($signed.SignerInfos.Count -ne 1 -or $signed.SignerInfos[0].Certificate.Thumbprint -ne $Expected) { throw 'Signer mismatch' }
                    """);
                await RunTool("powershell", "-NoProfile", "-NonInteractive", "-File", check, signature, cert.Thumbprint);
                var extracted = Path.Combine(stage.FullName, "unpacked");
                await RunTool("makeappx", "unpack", "/p", package, "/d", extracted);
                Expect(File.ReadAllText(Path.Combine(extracted, "help", "readme.txt")) == "Offline help", "Missing help");
                Expect(File.ReadAllBytes(main).SequenceEqual(File.ReadAllBytes(Path.Combine(extracted, "Hello.exe"))), "Executable mismatch");
                foreach (var size in new[] { 44, 50, 150 })
                {
                    var png = File.ReadAllBytes(Path.Combine(extracted, "KapselAssets", size + ".png"));
                    Expect(BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)) == size && BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)) == size, "Wrong icon dimensions");
                }
                var xml = XElement.Load(sidecar);
                var ns = xml.Name.Namespace;
                Expect((string?)xml.Element(ns + "MainPackage")?.Attribute("ProcessorArchitecture") == arch &&
                    (string?)xml.Element(ns + "MainPackage")?.Attribute("Publisher") == cert.Subject &&
                    (string?)xml.Element(ns + "MainPackage")?.Attribute("Uri") == feed.PackageUri &&
                    (int?)xml.Element(ns + "UpdateSettings")?.Element(ns + "OnLaunch")?.Attribute("HoursBetweenUpdateChecks") == 0, "App Installer settings");
                Artifact ArtifactFor(string file) => new(Path.GetFileName(file), new FileInfo(file).Length, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file))));
                var manifest = new PackageManifest(t.Key, r.Product.Name, version, t.Mode(r), [ArtifactFor(package), ArtifactFor(sidecar)], null, t.SigningProfile, false);
                File.WriteAllText(Path.Combine(stage.FullName, "manifest.json"), JsonSerializer.Serialize(manifest, CoreJson.Wire.PackageManifest));
                if (version == "1.0.1")
                {
                    var prior = await UpdateChannel.InspectAsync(r, t, false, null, https.Client, timeout.Token);
                    Expect(prior.Status == "older" && prior.PackageVersion == "1.0.0.0", "Identify an available channel upgrade");
                }
                // Exercise atomic promotion in a temporary site, separately from the
                // production trust gate, which must reject our disposable signer.
                var status = await UpdateChannel.CommitAsync(r, t, stage.FullName, site.FullName, timeout.Token);
                Expect(status.Status == "published", "Promote update");
                if (deploy) Console.WriteLine($"Published {status.PackageVersion} bytes={status.Bytes} SHA256={status.Sha256}");
                Expect((await UpdateChannel.CommitAsync(r, t, stage.FullName, site.FullName, timeout.Token)).Status == "unchanged", "Idempotent retry");
                var latest = await UpdateChannel.InspectAsync(r, t, false, null, https.Client, timeout.Token);
                Expect(latest.Status == "current" && latest.PackageVersion == version + ".0", "HTTPS descriptor");
                try { await UpdateChannel.InspectAsync(r, t, true, stage.FullName, https.Client, timeout.Token); throw new Exception("Trusted a test-only signer"); }
                catch (IOException ex) when (ex.Message.Contains("signtool", StringComparison.OrdinalIgnoreCase)) { }
                if (version == "1.0.1")
                {
                    var old = r.Snapshot(); var previous = old.Targets.Single();
                    old.Product.Version = "1.0.0";
                    previous.Identity!.Version = previous.AppInstaller!.Version = "1.0.0.0";
                    previous.AppInstaller.PackageUri = $"{https.Url}/1.0.0/{arch}.msix";
                    try { await UpdateChannel.CommitAsync(old, previous, Path.Combine(dir, rid + "-1.0.0"), site.FullName, timeout.Token); throw new Exception("Allowed rollback"); }
                    catch (InvalidDataException ex) when (ex.Message.Contains("降级")) { }
                    Expect((await UpdateChannel.InspectAsync(old, previous, false, null, https.Client, timeout.Token)).Status == "newer", "Keep the upgraded channel");
                    Expect((await https.Client.GetByteArrayAsync(previous.AppInstaller.PackageUri)).Length > 0, "Keep the old download available");
                }
                Console.WriteLine($"{rid} {version}: HTTPS update origin, HEAD, range, download, SHA-256 and rejection of untrusted signing passed.");
                feed.OnLaunchHours = 24;
                Reject(() => Builder.CompleteMsix(t, r, package, received: true), "a different update policy");
                t.Identity!.Version = "2.0.0.0";
                Reject(() => Builder.CompleteMsix(t, r, package), "an unexpected package version");
                Console.WriteLine($"{rid}: MakeAppx pack/unpack, test SignTool signature, CMS signer, assets and .appinstaller passed (test-only, not trusted or installed).");
            }
            File.Delete(pfx);
            if (deploy)
            {
                using var leaf = X509CertificateLoader.LoadCertificate(cert.RawData);
                cert.Dispose();
                key.Dispose();
                await WindowsMsixDeployment.Run(temp, site, https, tag, leaf);
            }
        }
        finally { temp.Delete(true); }
    }
}
