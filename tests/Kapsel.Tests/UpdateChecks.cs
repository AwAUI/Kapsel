using Kapsel.Core;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

static class UpdateChecks
{
    static void Expect(bool value, string message)
    {
        if (!value) throw new Exception(message);
    }
    public static void Run()
    {
        var recipe = new Recipe { Product = new() { Id = "org.example.demo", Name = "Demo", Publisher = "Demo" } };
        var t = recipe.Enable(Catalog.All.Single(f => f.Key == "win-x64:msix"));
        t.SigningProfile = "demo-release";
        t.AppInstaller = new() { Uri = "https://download.example/app.appinstaller", PackageUri = "https://download.example/1.0.0/app.msix", Version = "1.0.0.0" };
        var hosted = Automation.Workflow([t]);
        Expect(hosted.Contains("cert check") && hosted.Contains("updates publish") && hosted.Contains("updates verify") &&
            hosted.Contains("inputs.update_action != 'verify'") && !hosted.Contains("vars.KAPSEL_UPDATES_ROOT"), "Hosted runner stages only");
        t.Executor = "selfHosted";
        var self = Automation.Workflow([t]);
        Expect(self.Contains("vars.KAPSEL_UPDATES_ROOT") && self.Contains("inputs.update_action == 'publish'") &&
            self.Contains("github.event_name == 'workflow_dispatch'") && self.Contains("secrets.KAPSEL_DEMO_RELEASE_THUMBPRINT"), "Manual self-hosted publish");
        Expect(UpdateServer.ByteRange("bytes=0-3", 8) == (0, 4) && UpdateServer.ByteRange("bytes=-3", 8) == (5, 3) &&
            UpdateServer.ByteRange("bytes=2-", 8) == (2, 6) && UpdateServer.ByteRange("bytes=8-", 8) == null &&
            UpdateServer.ByteRange("bytes=1-2,3-4", 8) == null, "HTTP byte ranges");
        foreach (var input in new[] { "/../test.msix", "/%2e%2e/secret.msix", "/hidden%5cname.msix", "/.data/a.msix", "/C:/etc.msix", "/%2fetc.msix" })
        {
            try { UpdateChannel.RelativePath(input); throw new Exception("Accepted " + input); } catch (InvalidDataException) { }
        }
        const string xml = """
            <AppInstaller xmlns="http://schemas.microsoft.com/appx/appinstaller/2018" Uri="https://download.example/app.appinstaller" Version="1.0.0.0">
              <MainPackage Name="org.example.demo" Publisher="CN=Demo" Version="1.0.0.0" ProcessorArchitecture="x64" Uri="https://download.example/1.0.0/app.msix" />
              <UpdateSettings><OnLaunch HoursBetweenUpdateChecks="24" /></UpdateSettings>
            </AppInstaller>
            """;
        UpdateChannel.Descriptor Read(string text) => UpdateChannel.Parse(t, new MemoryStream(Encoding.UTF8.GetBytes(text)));
        Expect(Read(xml).Hours == 24, "Read update settings");
        foreach (var bad in new[] { xml.Replace("CN=Demo", "CN=Wrong"), xml.Replace("x64", "arm64"), xml.Replace("https://", "http://"),
            xml.Replace("24", "256"), "<!DOCTYPE test>" + xml, xml.Replace("org.example.demo", "another.app") })
        {
            try { Read(bad); throw new Exception("Accepted invalid update"); } catch (InvalidDataException) { }
        }
        var now = DateTimeOffset.UtcNow;
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Demo", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = request.CreateSelfSigned(now.AddDays(-1), now.AddDays(2));
        var report = WindowsCertificates.Inspect(cert, now);
        Expect(!report.Ready && !report.CodeSigning && report.ExpiringSoon && !report.TrustedOffline, "Reject untrusted non-code-signing leaf");
        using var publicOnly = X509CertificateLoader.LoadCertificate(cert.RawData);
        Expect(!WindowsCertificates.Inspect(publicOnly, now).HasPrivateKey && WindowsCertificates.Inspect(cert, now.AddDays(3)).Problems.Any(p => p.Contains("过期")), "Expiration and missing key");
        Expect(WindowsCertificates.Assess(t, "fixture", report with { Subject = "CN=Other" }).Problems.Any(p => p.Contains("主题")), "Reject MSIX publisher mismatch");
        Console.WriteLine("Signing certificate and App Installer policy checks passed.");
    }
}
