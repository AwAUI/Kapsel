using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Kapsel.Core;

/// <summary>Loopback HTTPS proxy for Windows integration tests. The temporary
/// CA is trusted only by this HttpClient, never by the operating system.</summary>
sealed class TestUpdateSite : IAsyncDisposable
{
    readonly CancellationTokenSource _stop = new();
    readonly TcpListener _proxy = new(IPAddress.Loopback, 0);
    readonly X509Certificate2 _ca, _leaf;
    readonly Task _origin, _pump;
    public string Url => $"https://{_proxy.LocalEndpoint}";
    public string LoopbackOrigin { get; }
    public HttpClient Client { get; }

    public TestUpdateSite(string root)
    {
        var now = DateTimeOffset.UtcNow;
        using var ca = RSA.Create(2048);
        var issuer = new CertificateRequest("CN=Kapsel ephemeral HTTPS test", ca, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        issuer.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        issuer.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        _ca = issuer.CreateSelfSigned(now.AddHours(-1), now.AddHours(2));
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder(); san.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, true));
        using var publicCert = request.Create(_ca, now.AddMinutes(-1), now.AddHours(1), RandomNumberGenerator.GetBytes(16));
        // Schannel needs a provider-backed key. Use the temporary user keyset
        // lifetime (no PersistKeySet), and do not add the certificate to a store.
        using var signed = publicCert.CopyWithPrivateKey(key);
        var pfx = signed.Export(X509ContentType.Pfx);
        try { _leaf = X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.UserKeySet); }
        finally { CryptographicOperations.ZeroMemory(pfx); }
        var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false };
        handler.SslOptions.CertificateChainPolicy = new X509ChainPolicy
        {
            TrustMode = X509ChainTrustMode.CustomRootTrust, CustomTrustStore = { _ca },
            RevocationMode = X509RevocationMode.NoCheck, DisableCertificateDownloads = true
        };
        Client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
        using var portProbe = new TcpListener(IPAddress.Loopback, 0);
        portProbe.Start();
        var origin = (IPEndPoint)portProbe.LocalEndpoint;
        LoopbackOrigin = $"http://{origin}";
        portProbe.Stop();
        _origin = UpdateServer.RunAsync(root, origin.Port, _ => { }, _stop.Token);
        if (_origin.IsFaulted) _origin.GetAwaiter().GetResult();
        _proxy.Start();
        Client.DefaultRequestHeaders.Host = origin.ToString();
        Client.DefaultRequestHeaders.ConnectionClose = true;
        _pump = Pump(origin, _stop.Token);
    }

    async Task Pump(IPEndPoint origin, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                using var incoming = await _proxy.AcceptTcpClientAsync(token);
                using var ssl = new SslStream(incoming.GetStream());
                await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = _leaf }, token);
                using var local = new TcpClient();
                await local.ConnectAsync(origin, token);
                using var stream = local.GetStream();
                using var relay = CancellationTokenSource.CreateLinkedTokenSource(token);
                var send = ssl.CopyToAsync(stream, relay.Token);
                await stream.CopyToAsync(ssl, token);
                relay.Cancel();
                try { await send; } catch (OperationCanceledException) when (relay.IsCancellationRequested) { }
            }
        }
        catch (Exception ex) when (token.IsCancellationRequested && ex is OperationCanceledException or IOException or ObjectDisposedException or SocketException) { }
    }
    public async ValueTask DisposeAsync()
    {
        _stop.Cancel(); Client.Dispose(); _proxy.Stop();
        try { await Task.WhenAll(_origin, _pump); }
        finally { _leaf.Dispose(); _ca.Dispose(); _stop.Dispose(); }
    }
}
