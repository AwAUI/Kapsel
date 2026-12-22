using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Kapsel.Core;

public sealed record SigningCertificate(string Subject, string Issuer, string Thumbprint, DateTimeOffset NotBefore,
    DateTimeOffset NotAfter, bool HasPrivateKey, bool CodeSigning, bool TrustedOffline, string[] Problems)
{
    public bool Ready => Problems.Length == 0;
    public bool ExpiringSoon => NotAfter > DateTimeOffset.UtcNow && NotAfter <= DateTimeOffset.UtcNow.AddDays(30);
}

// Never include the selected thumbprint in check/build logs (including JSON on runners).
public sealed record SigningCheck(string Target, string Profile, string Source, string? Subject,
    DateTimeOffset? NotAfter, bool ExpiringSoon, bool TrustedOffline, string[] Problems)
{
    public bool Ready => Problems.Length == 0;
}

/// <summary>Read only public signing metadata. Binding changes a local alias, not a certificate store.</summary>
public static class WindowsCertificates
{
    const string CodeSigningOid = "1.3.6.1.5.5.7.3.3";
    public const string Store = @"CurrentUser\My";
    static string BindingFile(string profile)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("请在 Windows 构建机管理签名证书。");
        if (!Planning.IsId(profile)) throw new ArgumentException("请指定有效的签名别名。");
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!Path.IsPathFullyQualified(local)) throw new IOException("找不到本机应用数据目录。");
        return Planning.Resolve(local, "Kapsel/signing/profile-" + profile + ".thumbprint");
    }

    public static string? BoundThumbprint(string profile)
    {
        var path = BindingFile(profile);
        return File.Exists(path) ? Builder.WindowsThumbprint(File.ReadAllText(path)) : null;
    }

    public static void Bind(string profile, string thumbprint)
    {
        var path = BindingFile(profile);
        var certificate = Find(thumbprint);
        if (!certificate.Ready) throw new InvalidDataException(string.Join("；", certificate.Problems));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N");
        try { File.WriteAllText(temp, certificate.Thumbprint); File.Move(temp, path, true); }
        finally { File.Delete(temp); }
    }
    public static void Unbind(string profile) => File.Delete(BindingFile(profile));

    internal static (string? Value, string Source) Resolve(Target t, bool ci)
    {
        var name = Automation.Variable(t, "THUMBPRINT");
        if (Environment.GetEnvironmentVariable(name) is { } env) return (env, name);
        // A runner must never fall back to the interactive user's signing identity.
        if (!ci && OperatingSystem.IsWindows() && t.SigningProfile is { } profile && Planning.IsId(profile) &&
            BoundThumbprint(profile) is { } local) return (local, "local");
        return (null, name);
    }

    static bool CanSignCode(X509Certificate2 cert) => cert.Extensions.OfType<X509EnhancedKeyUsageExtension>()
        .Any(e => e.EnhancedKeyUsages.Cast<Oid>().Any(o => o.Value == CodeSigningOid));

    internal static SigningCertificate Inspect(X509Certificate2 cert, DateTimeOffset now)
    {
        var issues = new List<string>();
        var signing = CanSignCode(cert);
        if (!signing) issues.Add("证书未声明代码签名用途。");
        if (cert.Extensions.OfType<X509BasicConstraintsExtension>().Any(e => e.CertificateAuthority)) issues.Add("不能使用 CA 证书签名。");
        if (cert.Extensions.OfType<X509KeyUsageExtension>().Any(e => !e.KeyUsages.HasFlag(X509KeyUsageFlags.DigitalSignature)))
            issues.Add("证书不允许数字签名。");
        if (!cert.HasPrivateKey) issues.Add("缺少关联的签名私钥。");
        if (cert.NotBefore.ToUniversalTime() > now) issues.Add("证书尚未生效。");
        if (cert.NotAfter.ToUniversalTime() <= now) issues.Add("证书已过期。");
        using var chain = new X509Chain();
        chain.ChainPolicy.DisableCertificateDownloads = true;
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid(CodeSigningOid));
        chain.ChainPolicy.VerificationTime = now.UtcDateTime;
        var trusted = chain.Build(cert);
        if (!trusted) issues.Add("本机离线证书链不受信任或不完整：" + string.Join(", ", chain.ChainStatus.Select(s => s.Status.ToString())));
        return new(cert.Subject, cert.Issuer, cert.Thumbprint, cert.NotBefore, cert.NotAfter, cert.HasPrivateKey, signing, trusted, [.. issues]);
    }

    public static SigningCertificate[] List() => Read(null);
    static SigningCertificate Find(string thumbprint)
    {
        var id = Builder.WindowsThumbprint(thumbprint) ?? throw new InvalidDataException("需要 40 位十六进制证书指纹。");
        var matches = Read(id);
        return matches.Length == 1 ? matches[0] : throw new InvalidDataException(@"CurrentUser\My 中找不到唯一匹配的签名证书。");
    }
    static SigningCertificate[] Read(string? id)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("请在 Windows 构建机读取个人签名证书。");
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
        var certs = store.Certificates;
        try
        {
            var now = DateTimeOffset.UtcNow;
            return certs.Cast<X509Certificate2>().Where(c => id == null ? CanSignCode(c) : c.Thumbprint.Equals(id, StringComparison.OrdinalIgnoreCase))
                .Select(c => Inspect(c, now)).OrderByDescending(c => c.Ready).ThenByDescending(c => c.NotAfter).ToArray();
        }
        finally { foreach (var certificate in certs) certificate.Dispose(); }
    }

    public static SigningCheck Check(Target t, bool ci = false) => Check(t, ci, out _);
    internal static SigningCheck Check(Target t, bool ci, out string? thumbprint)
    {
        if (t.Platform != "win" || !Planning.IsId(t.SigningProfile ?? "")) throw new InvalidDataException("请选择已设置签名别名的 Windows 目标。");
        var (value, source) = Resolve(t, ci);
        thumbprint = null;
        try
        {
            if (string.IsNullOrWhiteSpace(value)) throw new InvalidDataException("未指定构建机变量：" + source + (ci ? "" : "，也没有可用的本机绑定。"));
            var cert = Find(value);
            var report = Assess(t, source, cert);
            if (report.Ready) thumbprint = cert.Thumbprint;
            return report;
        }
        catch (Exception e) when (e is InvalidDataException or PlatformNotSupportedException or CryptographicException)
        {
            return new(t.Key, t.SigningProfile!, source, null, null, false, false, [e.Message]);
        }
    }
    internal static SigningCheck Assess(Target t, string source, SigningCertificate cert)
    {
        var issues = cert.Problems.ToList();
        if (t.Format == "msix" && t.Identity?.Publisher != cert.Subject) issues.Add("MSIX 发布者与签名证书主题不一致。");
        return new(t.Key, t.SigningProfile!, source, cert.Subject, cert.NotAfter, cert.ExpiringSoon, cert.TrustedOffline, [.. issues]);
    }
}
