using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Build.Framework;

/// <summary>
/// MSBuild task that computes the product and numeric version of one component (server or clock monitor).
/// </summary>
/// <remarks>
/// <para>
/// The product version has the form <c>&lt;major&gt;.&lt;yyyyMMdd&gt;&lt;counter&gt;[-&lt;branch&gt;]</c>, for example
/// <c>1.2026121001</c>: a manually raised major shared by both components, the UTC build date, a two-digit
/// daily counter (01-99, reset every day and kept separately per component) and, outside <c>main</c>,
/// a suffix derived from the branch name.
/// </para>
/// <para>
/// The numeric version (<c>major.yyyy.MMdd.counter</c>) is the four-part form required for assembly and file
/// versions. The task is invoked from <c>Directory.Build.targets</c> and compiled by the RoslynCodeTaskFactory,
/// so it deliberately stays a single self-contained file.
/// </para>
/// </remarks>
public sealed class GenerateComponentVersion : Microsoft.Build.Utilities.Task
{
    /// <summary>Manually increased major version, shared by both components (1-65534).</summary>
    [Required] public int Major { get; set; }

    /// <summary>Component name, either <c>server</c> or <c>clock-monitor</c>; selects the daily counter state.</summary>
    [Required] public string Component { get; set; } = "";

    /// <summary>Repository root; used as the git working directory and as the default state location.</summary>
    [Required] public string RepositoryRoot { get; set; } = "";

    /// <summary>Optional directory holding the persisted daily counters; defaults to <c>.build-version</c> in the repository root.</summary>
    public string StateDirectory { get; set; } = "";

    /// <summary>Optional build date (<c>yyyyMMdd</c>) overriding the current UTC date, e.g. for reproducible CI builds.</summary>
    public string BuildDate { get; set; } = "";

    /// <summary>Optional two-digit counter (<c>01</c>-<c>99</c>) overriding the persisted daily counter.</summary>
    public string BuildCounter { get; set; } = "";

    /// <summary>Optional branch name overriding git detection; required for detached checkouts.</summary>
    public string BuildBranch { get; set; } = "";

    /// <summary>Resulting product version, e.g. <c>1.2026121001</c> or <c>1.2026121001-feature-x</c>.</summary>
    [Output] public string ProductVersion { get; set; } = "";

    /// <summary>Resulting four-part numeric version, e.g. <c>1.2026.1210.1</c>, for assembly and file versions.</summary>
    [Output] public string NumericVersion { get; set; } = "";

    /// <summary>
    /// Validates the inputs, determines date, branch suffix and daily counter and sets the output properties.
    /// </summary>
    /// <returns><c>true</c> on success; <c>false</c> after logging an error when the version cannot be formed.</returns>
    public override bool Execute()
    {
        try
        {
            if (Major < 1 || Major > 65534 || (Component != "server" && Component != "clock-monitor"))
                throw new InvalidOperationException("Invalid shared major version or component.");
            var date = string.IsNullOrEmpty(BuildDate) ? DateTime.UtcNow :
                DateTime.ParseExact(BuildDate, "yyyyMMdd", CultureInfo.InvariantCulture);
            var day = date.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            // Branch precedence: explicit property, then environment (CI), then git.
            var branch = string.IsNullOrEmpty(BuildBranch)
                ? Environment.GetEnvironmentVariable("VERSION_BUILD_BRANCH") : BuildBranch;
            if (string.IsNullOrEmpty(branch))
                branch = ReadBranch();
            if (string.IsNullOrWhiteSpace(branch) || branch == "HEAD")
                throw new InvalidOperationException("Set BuildBranch for a detached checkout.");
            // Only builds outside main carry a suffix, restricted to characters valid in a SemVer pre-release label.
            var suffix = "";
            if (branch != "main")
            {
                suffix = Regex.Replace(branch, "[^0-9A-Za-z-]+", "-").Trim('-');
                if (suffix.Length == 0)
                    throw new InvalidOperationException("The branch name cannot form a version suffix.");
                // Purely numeric identifiers with leading zeros are invalid in SemVer pre-release labels.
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
        // Expected configuration and environment failures become build errors; anything else is a defect and propagates.
        catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException ||
            exception is InvalidOperationException || exception is ArgumentException ||
            exception is FormatException || exception is System.ComponentModel.Win32Exception)
        {
            Log.LogErrorFromException(exception, false);
            return false;
        }
    }

    /// <summary>
    /// Reads, increments and persists the daily counter of this component.
    /// </summary>
    /// <param name="day">Build day in <c>yyyyMMdd</c> form; a different day than the stored one restarts at 1.</param>
    /// <returns>The next counter value (1-99) for <paramref name="day"/>.</returns>
    /// <remarks>
    /// The state file contains <c>yyyyMMdd|NN</c>. A lock file serializes concurrent builds (for example parallel
    /// project builds), and the new state is written to a temporary file and swapped in so a crash never leaves
    /// a half-written counter.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The state is corrupt or all 99 counters of the day are used.</exception>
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
                // Strictly validate the persisted value instead of silently restarting the counter.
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

    /// <summary>
    /// Takes an exclusive lock on <paramref name="path"/> by opening the file without sharing; the lock is held
    /// until the returned stream is disposed.
    /// </summary>
    /// <param name="path">Lock file path (created when missing).</param>
    /// <returns>The open stream that represents the lock.</returns>
    /// <exception cref="IOException">The lock could not be acquired within 10 seconds.</exception>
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
                // Another build holds the lock; retry until the timeout expires, then the exception propagates.
                Thread.Sleep(50);
            }
        }
    }

    /// <summary>
    /// Determines the current git branch with <c>git rev-parse --abbrev-ref HEAD</c>.
    /// </summary>
    /// <returns>The branch name, or <c>HEAD</c> for a detached checkout.</returns>
    /// <exception cref="InvalidOperationException">Git cannot be started, times out (5 s) or fails.</exception>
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
