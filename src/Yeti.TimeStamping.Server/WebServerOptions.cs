using System.Net;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.StaticFiles;

namespace Yeti.TimeStamping.Server;

public sealed class WebServerOptions
{
    private static readonly FileExtensionContentTypeProvider ContentTypes = new();
    public const string Section = "WebServer";
    public string Protocol { get; set; } = "https";
    public int? Port { get; set; }
    public string ListenAddress { get; set; } = "*";
    public string? CertificateThumbprint { get; set; }
    public string PageTitle { get; set; } = "yeti-time-stamping";
    public string? BackgroundImagePath { get; set; }
    public string? BackgroundImageContentType => ImageContentType(BackgroundImagePath);
    public string? HeaderLogoPath { get; set; }
    public string? HeaderLogoContentType => ImageContentType(HeaderLogoPath);
    public string BackgroundColor { get; set; } = "#eaf4ff";
    public bool UseHttp => string.Equals(Protocol, "http", StringComparison.OrdinalIgnoreCase);

    private static string? ImageContentType(string? path) =>
        ContentTypes.TryGetContentType(path ?? "", out var contentType) &&
        contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ? contentType : null;

    private static bool IsValidOptionalImage(string? path) =>
        string.IsNullOrEmpty(path) ||
        Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\", StringComparison.Ordinal) &&
        ImageContentType(path) is not null && File.Exists(path);

    private static bool TryParseColor(string? value, out int red, out int green, out int blue)
    {
        red = green = blue = 0;
        if (value is not { Length: 4 or 7 } || value[0] != '#' || !value.Skip(1).All(char.IsAsciiHexDigit))
            return false;
        var width = value.Length == 4 ? 1 : 2;
        int Channel(int index)
        {
            var digits = value.Substring(1 + index * width, width);
            return Convert.ToInt32(width == 1 ? digits + digits : digits, 16);
        }
        (red, green, blue) = (Channel(0), Channel(1), Channel(2));
        return true;
    }

    // The color is restricted to hex notation, so it can be written into CSS without injection risk.
    public string ToThemeCss()
    {
        if (!TryParseColor(BackgroundColor, out var red, out var green, out var blue))
            throw new InvalidOperationException("WebServer.BackgroundColor must be a hex color such as #101927.");
        var dark = (0.2126 * red + 0.7152 * green + 0.0722 * blue) / 255 < 0.5;
        var palette = dark
            ? "--fg:#e7eef8;--muted:#9fc0e3;--card:rgba(255,255,255,.07);--border:rgba(255,255,255,.16);--accent:#a7d6ff;--accent-text:#101927;--code:rgba(0,0,0,.35);"
            : "--fg:#17283c;--muted:#4a6785;--card:rgba(255,255,255,.9);--border:rgba(47,143,255,.22);--accent:#1565c0;--accent-text:#ffffff;--code:rgba(47,143,255,.1);";
        return $":root{{--bg:{BackgroundColor};{palette}color-scheme:{(dark ? "dark" : "light")};}}\n";
    }

    public static bool IsValid(WebServerOptions options) =>
        (options.UseHttp || string.Equals(options.Protocol, "https", StringComparison.OrdinalIgnoreCase)) &&
        options.Port is null or >= 1 and <= 65535 &&
        (options.ListenAddress == "*" || IPAddress.TryParse(options.ListenAddress, out _)) &&
        (string.IsNullOrEmpty(options.CertificateThumbprint) ||
            options.CertificateThumbprint.Length == 40 && options.CertificateThumbprint.All(char.IsAsciiHexDigit)) &&
        !string.IsNullOrWhiteSpace(options.PageTitle) &&
        IsValidOptionalImage(options.BackgroundImagePath) &&
        IsValidOptionalImage(options.HeaderLogoPath) &&
        TryParseColor(options.BackgroundColor, out _, out _, out _);

    public void ConfigureEndpoints(KestrelServerOptions options, X509Certificate2? certificate)
    {
        if (!IsValid(this))
            throw new InvalidOperationException("Configure valid WebServer listener settings, a nonempty PageTitle, a hex BackgroundColor and optional existing absolute local BackgroundImagePath and HeaderLogoPath files with image extensions.");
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
