using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Build.Framework;

public sealed class GenerateComponentVersion : Microsoft.Build.Utilities.Task
{
    [Required] public int Major { get; set; }
    [Required] public string Component { get; set; } = "";
    [Required] public string RepositoryRoot { get; set; } = "";
    public string StateDirectory { get; set; } = "";
    public string BuildDate { get; set; } = "";
    public string BuildCounter { get; set; } = "";
    public string BuildBranch { get; set; } = "";
    [Output] public string ProductVersion { get; set; } = "";
    [Output] public string NumericVersion { get; set; } = "";

    public override bool Execute()
    {
        try
        {
            if (Major < 1 || Major > 65534 || (Component != "server" && Component != "clock-monitor"))
                throw new InvalidOperationException("Invalid shared major version or component.");
            var date = string.IsNullOrEmpty(BuildDate) ? DateTime.UtcNow :
                DateTime.ParseExact(BuildDate, "yyyyMMdd", CultureInfo.InvariantCulture);
            var day = date.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            var branch = string.IsNullOrEmpty(BuildBranch)
                ? Environment.GetEnvironmentVariable("VERSION_BUILD_BRANCH") : BuildBranch;
            if (string.IsNullOrEmpty(branch))
                branch = ReadBranch();
            if (string.IsNullOrWhiteSpace(branch) || branch == "HEAD")
                throw new InvalidOperationException("Set BuildBranch for a detached checkout.");
            var suffix = "";
            if (branch != "main")
            {
                suffix = Regex.Replace(branch, "[^0-9A-Za-z-]+", "-").Trim('-');
                if (suffix.Length == 0)
                    throw new InvalidOperationException("The branch name cannot form a version suffix.");
                if (Regex.IsMatch(suffix, "^0[0-9]+$"))
                    suffix = "branch-" + suffix;
                suffix = "-" + suffix;
            }
            int counter;
            if (!string.IsNullOrEmpty(BuildCounter))
            {
                if (!Regex.IsMatch(BuildCounter, "^[0-9]{2}$"))
                    throw new InvalidOperationException("BuildCounter must contain exactly two digits.");
                counter = int.Parse(BuildCounter, CultureInfo.InvariantCulture);
            }
            else
            {
                counter = NextCounter(day);
            }
            if (counter < 1 || counter > 99)
                throw new InvalidOperationException("Daily build counter must be between 01 and 99; no rollover is allowed.");
            ProductVersion = Major.ToString(CultureInfo.InvariantCulture) + "." + day +
                counter.ToString("D2", CultureInfo.InvariantCulture) + suffix;
            NumericVersion = Major.ToString(CultureInfo.InvariantCulture) + "." +
                date.ToString("yyyy", CultureInfo.InvariantCulture) + "." +
                date.ToString("MMdd", CultureInfo.InvariantCulture) + "." +
                counter.ToString(CultureInfo.InvariantCulture);
            return true;
        }
        catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException ||
            exception is InvalidOperationException || exception is ArgumentException ||
            exception is FormatException || exception is System.ComponentModel.Win32Exception)
        {
            Log.LogErrorFromException(exception, false);
            return false;
        }
    }

    private int NextCounter(string day)
    {
        var directory = string.IsNullOrEmpty(StateDirectory)
            ? Path.Combine(RepositoryRoot, ".build-version") : StateDirectory;
        Directory.CreateDirectory(directory);
        var state = Path.Combine(directory, Component + ".txt");
        using (var ownership = AcquireLock(state + ".lock"))
        {
            var counter = 1;
            if (File.Exists(state))
            {
                var previous = File.ReadAllText(state).Trim().Split('|');
                if (previous.Length != 2 || !Regex.IsMatch(previous[0], "^[0-9]{8}$") ||
                    !Regex.IsMatch(previous[1], "^[0-9]{2}$"))
                    throw new InvalidOperationException("Invalid persisted version counter: " + state);
                DateTime.ParseExact(previous[0], "yyyyMMdd", CultureInfo.InvariantCulture);
                var last = int.Parse(previous[1], CultureInfo.InvariantCulture);
                if (last < 1 || last > 99)
                    throw new InvalidOperationException("Invalid persisted daily counter.");
                if (previous[0] == day)
                    counter = last + 1;
            }
            if (counter > 99)
                throw new InvalidOperationException("Daily build counter exhausted for " + Component + ".");
            var temporary = state + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, day + "|" + counter.ToString("D2", CultureInfo.InvariantCulture));
                if (File.Exists(state))
                    File.Replace(temporary, state, null);
                else
                    File.Move(temporary, state);
            }
            finally
            {
                File.Delete(temporary);
            }
            return counter;
        }
    }

    private static FileStream AcquireLock(string path)
    {
        var timer = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
            }
            catch (IOException) when (timer.Elapsed < TimeSpan.FromSeconds(10))
            {
                Thread.Sleep(50);
            }
        }
    }

    private string ReadBranch()
    {
        using (var process = Process.Start(new ProcessStartInfo("git", "rev-parse --abbrev-ref HEAD")
        {
            WorkingDirectory = RepositoryRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        }))
        {
            if (process == null)
                throw new InvalidOperationException("Cannot start git to determine the build branch.");
            if (!process.WaitForExit(5000))
            {
                process.Kill();
                throw new InvalidOperationException("Git branch detection timed out.");
            }
            if (process.ExitCode != 0)
                throw new InvalidOperationException("Git branch detection failed: " + process.StandardError.ReadToEnd());
            return process.StandardOutput.ReadToEnd().Trim();
        }
    }
}
