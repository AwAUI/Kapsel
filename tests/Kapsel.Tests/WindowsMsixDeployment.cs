using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Xml.Linq;
using Kapsel.Core;

/// <summary>Manual test on a disposable Windows desktop. Never used by the CLI or CI.</summary>
static class WindowsMsixDeployment
{
    public static void RequireTestDesktop()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            throw new PlatformNotSupportedException("MSIX deployment requires a Windows x64 test desktop.");
        using var process = Process.GetCurrentProcess();
        if (process.SessionId == 0 || !Environment.UserInteractive || Environment.GetEnvironmentVariable("CI") != null ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != null)
            throw new InvalidOperationException("Use an interactive Windows desktop, not SSH, a service or CI. No trust changes made.");
        using var user = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator))
            throw new InvalidOperationException("Start an administrator terminal on the test desktop for temporary TrustedPeople access.");
    }

    public static async Task Run(DirectoryInfo temp, DirectoryInfo site, TestUpdateSite https, string tag, X509Certificate2 leaf)
    {
        RequireTestDesktop();
        if (leaf.HasPrivateKey || leaf.Subject != "CN=KapselUpgrade-" + tag ||
            leaf.Extensions.OfType<X509BasicConstraintsExtension>().Single().CertificateAuthority ||
            leaf.Extensions.OfType<X509EnhancedKeyUsageExtension>().Single().EnhancedKeyUsages.Cast<System.Security.Cryptography.Oid>()
                .Select(oid => oid.Value).Single() != "1.3.6.1.5.5.7.3.3" || temp.GetFiles("*.pfx").Length != 0)
            throw new InvalidDataException("Expected a generated, public-only code signing leaf; remove the PFX before deployment.");

        var script = Path.Combine(temp.FullName, "TestDeployment.ps1");
        using (var input = typeof(WindowsMsixDeployment).Assembly.GetManifestResourceStream("TestDeployment.ps1")!)
        using (var output = File.Create(script)) input.CopyTo(output);
        async Task Step(string action)
        {
            // Cleanup has its own deadline, independent of a failed install or update.
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var result = await Builder.RunProcess(temp.FullName, "powershell",
                ["-NoProfile", "-NonInteractive", "-File", script, action, tag, https.LoopbackOrigin], limit.Token);
            Console.Write(result);
        }

        // Keep the real HTTPS channel intact. Windows fetches the same signed MSIX
        // files from the loopback origin; a test-only alias avoids trusting a TLS CA.
        void Promote(string version)
        {
            var stage = new DirectoryInfo(Path.Combine(temp.FullName, "win-x64-" + version));
            var feed = XElement.Load(stage.GetFiles("*.appinstaller").Single().FullName);
            var main = feed.Element(feed.Name.Namespace + "MainPackage")!;
            var path = $"/{version}/x64.msix";
            if ((string?)main.Attribute("Uri") != https.Url + path || (string?)main.Attribute("Publisher") != leaf.Subject ||
                (string?)main.Attribute("Name") != "org.awaui.KapselTest." + tag || (string?)main.Attribute("Version") != version + ".0")
                throw new InvalidDataException("Unexpected deployment fixture");
            var uri = https.LoopbackOrigin + "/desktop.appinstaller";
            feed.SetAttributeValue("Uri", uri);
            main.SetAttributeValue("Uri", https.LoopbackOrigin + path);
            var next = Path.Combine(site.FullName, "desktop.tmp");
            feed.Save(next);
            File.Move(next, Path.Combine(site.FullName, "desktop.appinstaller"), overwrite: true);
            Console.WriteLine($"{DateTimeOffset.UtcNow:O} {uri} -> {path}");
        }

        await Step("Check");
        Promote("1.0.0");
        using var store = new X509Store(StoreName.TrustedPeople, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadWrite | OpenFlags.OpenExistingOnly);
        bool Present() => store.Certificates.Find(X509FindType.FindByThumbprint, leaf.Thumbprint, false).Count != 0;
        if (Present()) throw new InvalidOperationException("Refusing to reuse an existing certificate.");
        Console.WriteLine($"Temporary LocalMachine\\TrustedPeople\\{leaf.Thumbprint} for org.awaui.KapselTest.{tag}");
        Console.Out.Flush(); // Leave the exact identity for independent cleanup even if deployment fails.
        using var cancel = new CancellationTokenSource();
        void Cancel(object? _, ConsoleCancelEventArgs e) { e.Cancel = true; cancel.Cancel(); }
        Console.CancelKeyPress += Cancel;
        try
        {
            try
            {
                store.Add(leaf);
                if (!Present()) throw new InvalidOperationException("Test certificate was not imported.");
                cancel.Token.ThrowIfCancellationRequested();
                await Step("Install");
                cancel.Token.ThrowIfCancellationRequested();
                Promote("1.0.1");
                await Step("Upgrade");
            }
            finally
            {
                try { await Step("Remove"); }
                finally
                {
                    store.Remove(leaf);
                    if (Present()) throw new InvalidOperationException($"Test certificate still present: {leaf.Thumbprint}");
                    Console.WriteLine($"Removed test certificate {leaf.Thumbprint}.");
                }
            }
        }
        finally { Console.CancelKeyPress -= Cancel; }
        cancel.Token.ThrowIfCancellationRequested();
        Console.WriteLine("Windows App Installer: in-place 1.0.0.0 -> 1.0.1.0 and cleanup passed.");
    }
}
