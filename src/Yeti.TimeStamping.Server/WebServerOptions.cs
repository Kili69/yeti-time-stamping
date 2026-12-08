using System.Net;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace Yeti.TimeStamping.Server;

public sealed class WebServerOptions
{
    public const string Section = "WebServer";
    public string Protocol { get; set; } = "https";
    public int? Port { get; set; }
    public string ListenAddress { get; set; } = "*";
    public string? CertificateThumbprint { get; set; }
    public bool UseHttp => string.Equals(Protocol, "http", StringComparison.OrdinalIgnoreCase);

    public static bool IsValid(WebServerOptions options) =>
        (options.UseHttp || string.Equals(options.Protocol, "https", StringComparison.OrdinalIgnoreCase)) &&
        options.Port is null or >= 1 and <= 65535 &&
        (options.ListenAddress == "*" || IPAddress.TryParse(options.ListenAddress, out _)) &&
        (string.IsNullOrEmpty(options.CertificateThumbprint) ||
            options.CertificateThumbprint.Length == 40 && options.CertificateThumbprint.All(char.IsAsciiHexDigit));

    public void ConfigureEndpoints(KestrelServerOptions options, X509Certificate2? certificate)
    {
        if (!IsValid(this))
            throw new InvalidOperationException("Configure WebServer.Protocol (https/http), an IP address or *, port and optional TLS thumbprint.");
        if (!UseHttp && certificate is null)
            throw new InvalidOperationException("HTTPS requires a TLS server certificate.");
        options.Configure(new ConfigurationBuilder().Build());
        void ConfigureEndpoint(ListenOptions endpoint)
        {
            if (!UseHttp && certificate is not null)
                endpoint.UseHttps(certificate);
        }
        var port = Port ?? (UseHttp ? 80 : 443);
        if (ListenAddress == "*")
            options.ListenAnyIP(port, ConfigureEndpoint);
        else
            options.Listen(IPAddress.Parse(ListenAddress), port, ConfigureEndpoint);
    }
}
