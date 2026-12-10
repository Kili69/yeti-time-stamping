namespace Yeti.TimeStamping.Logging;

/// <summary>
/// Resolves which <c>appsettings.json</c> a service loads.
/// </summary>
/// <remarks>
/// An installed service reads its configuration from a protected directory outside the program folder; the installer
/// records that directory in <c>configuration-directory.txt</c> next to the program directory. Windows services never
/// fall back to the bundled template, so a missing locator fails startup instead of running with package defaults.
/// </remarks>
public static class ServiceConfiguration
{
    /// <summary>Name of the locator file in the program root that contains the configuration directory path.</summary>
    public const string DirectoryFileName = "configuration-directory.txt";

    /// <summary>Returns the full path of the <c>appsettings.json</c> to load for a component.</summary>
    /// <param name="component"><c>Server</c> or <c>ClockMonitor</c>; selects the subdirectory.</param>
    /// <param name="executableDirectory">Directory of the service executable; the locator file lies one level above it.</param>
    /// <param name="contentRoot">Content root used for the bundled template in console/development runs.</param>
    /// <param name="windowsService"><c>true</c> when running as a Windows service (no fallback to the bundled file).</param>
    /// <returns>The installed configuration path, or the content-root template for non-service runs without a locator.</returns>
    /// <exception cref="ArgumentException">Unknown component name.</exception>
    /// <exception cref="FileNotFoundException">A Windows service has no locator file.</exception>
    /// <exception cref="InvalidDataException">The locator does not contain an absolute local path.</exception>
    public static string ResolvePath(string component, string executableDirectory, string contentRoot,
        bool windowsService)
    {
        if (component is not ("Server" or "ClockMonitor"))
            throw new ArgumentException("Unknown service component.", nameof(component));
        var directoryFile = Path.GetFullPath(Path.Combine(executableDirectory, "..", DirectoryFileName));
        string directory;
        try
        {
            directory = File.ReadAllText(directoryFile).Trim();
        }
        catch (FileNotFoundException) when (!windowsService)
        {
            // Console and development runs use the bundled template; services must not.
            return Path.Combine(contentRoot, "appsettings.json");
        }
        // The locator must be an absolute local path, which rules out UNC and relative redirects.
        if (!Path.IsPathFullyQualified(directory) || directory.StartsWith(@"\\", StringComparison.Ordinal))
            throw new InvalidDataException("The installed configuration directory must be an absolute local path.");
        return Path.Combine(directory, component, "appsettings.json");
    }
}
