namespace Yeti.TimeStamping.Logging;

public static class ServiceConfiguration
{
    public const string DirectoryFileName = "configuration-directory.txt";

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
            return Path.Combine(contentRoot, "appsettings.json");
        }
        if (!Path.IsPathFullyQualified(directory) || directory.StartsWith(@"\\", StringComparison.Ordinal))
            throw new InvalidDataException("The installed configuration directory must be an absolute local path.");
        return Path.Combine(directory, component, "appsettings.json");
    }
}
