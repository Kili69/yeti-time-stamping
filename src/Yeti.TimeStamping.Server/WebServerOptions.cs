using System.Net;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.StaticFiles;

namespace Yeti.TimeStamping.Server;

/// <summary>
/// Configuration of the web listener and the public home page, bound from the <c>WebServer</c> configuration section.
/// </summary>
public sealed class WebServerOptions
{
    /// <summary>Maps file extensions to MIME types; used to accept only image files for the branding assets.</summary>
    private static readonly FileExtensionContentTypeProvider ContentTypes = new();
    /// <summary>Name of the configuration section.</summary>
    public const string Section = "WebServer";
    /// <summary>Gets or sets the listener protocol, <c>https</c> (default) or <c>http</c> (case-insensitive).</summary>
    public string Protocol { get; set; } = "https";
    /// <summary>Gets or sets the listener port (1 to 65535); when <see langword="null"/> 443 is used for HTTPS and 80 for HTTP.</summary>
    public int? Port { get; set; }
    /// <summary>Gets or sets the address to listen on: <c>*</c> for all interfaces (default) or a single IP address.</summary>
    public string ListenAddress { get; set; } = "*";
    /// <summary>
    /// Gets or sets the thumbprint (40 hex characters) of the TLS certificate in LocalMachine\My; when empty the
    /// best valid certificate is selected automatically.
    /// </summary>
    public string? CertificateThumbprint { get; set; }
    /// <summary>Gets or sets the title shown on the home page; must not be blank.</summary>
    public string PageTitle { get; set; } = "Digital Time Stamping";
    /// <summary>Gets or sets the absolute local path of an optional page background image (served at /background-image).</summary>
    public string? BackgroundImagePath { get; set; }
    /// <summary>Gets the MIME type derived from the extension of <see cref="BackgroundImagePath"/>, or <see langword="null"/> if it is not an image.</summary>
    public string? BackgroundImageContentType => ImageContentType(BackgroundImagePath);
    /// <summary>Gets or sets the absolute local path of an optional header logo image (served at /header-logo).</summary>
    public string? HeaderLogoPath { get; set; }
    /// <summary>Gets the MIME type derived from the extension of <see cref="HeaderLogoPath"/>, or <see langword="null"/> if it is not an image.</summary>
    public string? HeaderLogoContentType => ImageContentType(HeaderLogoPath);
    /// <summary>
    /// Gets or sets the page background color in hex notation (<c>#rgb</c> or <c>#rrggbb</c>); the text palette
    /// of the theme is derived from its brightness.
    /// </summary>
    public string BackgroundColor { get; set; } = "#eaf4ff";
    /// <summary>Gets a value indicating whether the listener uses plain HTTP instead of HTTPS.</summary>
    public bool UseHttp => string.Equals(Protocol, "http", StringComparison.OrdinalIgnoreCase);

    /// <summary>Determines the image MIME type of a file name.</summary>
    /// <param name="path">A file path or name; only the extension is inspected.</param>
    /// <returns>The <c>image/*</c> MIME type, or <see langword="null"/> if the extension is unknown or not an image type.</returns>
    private static string? ImageContentType(string? path) =>
        ContentTypes.TryGetContentType(path ?? "", out var contentType) &&
        contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ? contentType : null;

    /// <summary>Validates an optional image path.</summary>
    /// <param name="path">The configured path.</param>
    /// <returns>
    /// <see langword="true"/> if the path is empty, or a fully qualified local (non-UNC) path to an existing file
    /// with an image extension. UNC paths are refused so the server never reads from a network share.
    /// </returns>
    private static bool IsValidOptionalImage(string? path) =>
        string.IsNullOrEmpty(path) ||
        Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\", StringComparison.Ordinal) &&
        ImageContentType(path) is not null && File.Exists(path);

    /// <summary>Parses a <c>#rgb</c> or <c>#rrggbb</c> hex color.</summary>
    /// <param name="value">The text to parse.</param>
    /// <param name="red">The red channel (0 to 255).</param>
    /// <param name="green">The green channel (0 to 255).</param>
    /// <param name="blue">The blue channel (0 to 255).</param>
    /// <returns><see langword="true"/> if the value is a valid hex color; otherwise all channels are 0.</returns>
    private static bool TryParseColor(string? value, out int red, out int green, out int blue)
    {
        red = green = blue = 0;
        if (value is not { Length: 4 or 7 } || value[0] != '#' || !value.Skip(1).All(char.IsAsciiHexDigit))
            return false;
        var width = value.Length == 4 ? 1 : 2;
        // In the short form each digit is doubled (#abc is #aabbcc).
        int Channel(int index)
        {
            var digits = value.Substring(1 + index * width, width);
            return Convert.ToInt32(width == 1 ? digits + digits : digits, 16);
        }
        (red, green, blue) = (Channel(0), Channel(1), Channel(2));
        return true;
    }

    /// <summary>
    /// Builds the CSS served at /theme.css: the background color plus a light or dark palette, chosen by the
    /// approximate brightness of <see cref="BackgroundColor"/> (weighted RGB luma below 0.5 is dark).
    /// </summary>
    /// <returns>A CSS <c>:root</c> rule defining the theme custom properties and <c>color-scheme</c>.</returns>
    /// <exception cref="InvalidOperationException"><see cref="BackgroundColor"/> is not a valid hex color.</exception>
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

    /// <summary>Validates a complete set of web server options (used for startup validation and before binding endpoints).</summary>
    /// <param name="options">The options to check.</param>
    /// <returns>
    /// <see langword="true"/> if the protocol is http or https, the port is unset or 1 to 65535, the listen address
    /// is <c>*</c> or an IP address, the thumbprint is empty or 40 hex characters, the page title is not blank, both
    /// image paths are valid (see <see cref="IsValidOptionalImage"/>) and the background color is a hex color.
    /// </returns>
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

    /// <summary>
    /// Binds Kestrel to the configured address and port, using HTTPS with the given certificate unless plain HTTP is configured.
    /// </summary>
    /// <param name="options">The Kestrel options to configure.</param>
    /// <param name="certificate">The TLS certificate; required unless <see cref="UseHttp"/> is set.</param>
    /// <exception cref="InvalidOperationException">The options are invalid, or HTTPS is configured without a certificate.</exception>
    public void ConfigureEndpoints(KestrelServerOptions options, X509Certificate2? certificate)
    {
        if (!IsValid(this))
            throw new InvalidOperationException("Configure valid WebServer listener settings, a nonempty PageTitle, a hex BackgroundColor and optional existing absolute local BackgroundImagePath and HeaderLogoPath files with image extensions.");
        if (!UseHttp && certificate is null)
            throw new InvalidOperationException("HTTPS requires a TLS server certificate.");
        // Configure Kestrel with an empty configuration so only the endpoint defined below is bound.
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
