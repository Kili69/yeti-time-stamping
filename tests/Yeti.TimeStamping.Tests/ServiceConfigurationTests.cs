using Microsoft.Extensions.Configuration;
using Yeti.TimeStamping.Logging;

namespace Yeti.TimeStamping.Tests;

public sealed class ServiceConfigurationTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("Yeti.Configuration.Tests.");

    [Theory]
    [InlineData("Server", true)]
    [InlineData("ClockMonitor", true)]
    [InlineData("Server", false)]
    [InlineData("ClockMonitor", false)]
    public void InstalledConfigurationOverridesNeitherDataNorContentRootWithPackageDefaults(string component, bool service)
    {
        var executableDirectory = CreateProgramDirectory(component);
        File.WriteAllText(Path.Combine(executableDirectory, "appsettings.json"), """{"Value":"package default"}""");
        var configurationDirectory = Path.Combine(directory.FullName, "Custom data", "Config");
        var componentDirectory = Directory.CreateDirectory(Path.Combine(configurationDirectory, component));
        File.WriteAllText(Path.Combine(componentDirectory.FullName, "appsettings.json"), """{"Value":"installed setting"}""");
        File.WriteAllText(Path.Combine(executableDirectory, "..", ServiceConfiguration.DirectoryFileName), configurationDirectory);

        var selected = ServiceConfiguration.ResolvePath(component, executableDirectory, executableDirectory, service);
        using var configuration = new ConfigurationManager();
        configuration.AddJsonFile(selected, optional: false);
        Assert.Equal("installed setting", configuration["Value"]);
        Assert.Equal(Path.Combine(componentDirectory.FullName, "appsettings.json"), selected);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MissingInstalledJsonNeverFallsBackToThePackageTemplate(bool service)
    {
        var executableDirectory = CreateProgramDirectory("Server");
        File.WriteAllText(Path.Combine(executableDirectory, "appsettings.json"), """{"Value":"unsafe fallback"}""");
        var configurationDirectory = Directory.CreateDirectory(Path.Combine(directory.FullName, "Data", "Config"));
        Directory.CreateDirectory(Path.Combine(configurationDirectory.FullName, "Server"));
        File.WriteAllText(Path.Combine(executableDirectory, "..", ServiceConfiguration.DirectoryFileName),
            configurationDirectory.FullName);
        var selected = ServiceConfiguration.ResolvePath("Server", executableDirectory, executableDirectory, service);
        Assert.Throws<FileNotFoundException>(() =>
            new ConfigurationBuilder().AddJsonFile(selected, optional: false).Build());
    }

    [Theory]
    [InlineData("")]
    [InlineData("relative")]
    [InlineData(@"\\server\share")]
    public void InvalidInstalledLocatorFailsInsteadOfLoadingLocalDefaults(string path)
    {
        var executableDirectory = CreateProgramDirectory("ClockMonitor");
        File.WriteAllText(Path.Combine(executableDirectory, "..", ServiceConfiguration.DirectoryFileName), path);
        Assert.Throws<InvalidDataException>(() =>
            ServiceConfiguration.ResolvePath("ClockMonitor", executableDirectory, executableDirectory, windowsService: false));
    }

    [Fact]
    public void ServicesRequireTheLocatorWhileDevelopmentKeepsItsContentRootConfiguration()
    {
        var executableDirectory = CreateProgramDirectory("Server");
        var contentRoot = Directory.CreateDirectory(Path.Combine(directory.FullName, "Source"));
        File.WriteAllText(Path.Combine(contentRoot.FullName, "appsettings.json"), """{"Value":"development"}""");
        Assert.Throws<FileNotFoundException>(() =>
            ServiceConfiguration.ResolvePath("Server", executableDirectory, contentRoot.FullName, windowsService: true));
        var selected = ServiceConfiguration.ResolvePath("Server", executableDirectory, contentRoot.FullName, windowsService: false);
        using var configuration = new ConfigurationManager();
        configuration.AddJsonFile(selected, optional: false);
        Assert.Equal("development", configuration["Value"]);
    }

    private string CreateProgramDirectory(string component) =>
        Directory.CreateDirectory(Path.Combine(directory.FullName, "Programs", component)).FullName;

    public void Dispose() => directory.Delete(recursive: true);
}
