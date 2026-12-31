using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace AO2DCLauncher;

internal sealed record DependencyResult(string Name, string? PackageId, string? Executable, bool Ready, string Detail);
internal sealed record DependencyReport(IReadOnlyList<DependencyResult> Items, string BuildPath, string? WingetPath, string? VisualStudioInstaller)
{
    public bool Ready => Items.All(i => i.Ready);
    public IReadOnlyList<DependencyResult> Installable => Items.Where(i => !i.Ready && i.PackageId is not null).ToArray();
    public string Missing => string.Join(", ", Items.Where(i => !i.Ready).Select(i => i.Name));
}

internal static class DependencyChecker
{
    // Only these known WinGet package IDs can be installed through the launcher.
    private static readonly HashSet<string> PackageIds = new(StringComparer.Ordinal)
        { "LLVM.LLVM", "Git.Git", "Kitware.CMake", "Ninja-build.Ninja" };

    internal static string[] InstallArguments(string package)
    {
        if (!PackageIds.Contains(package)) throw new ArgumentException("Unapproved dependency package.", nameof(package));
        // Leave installer dialogs, source agreements, UAC and cancellation under the user's control.
        return new[] { "install", "--id", package, "--exact", "--source", "winget", "--interactive" };
    }

    internal static bool SupportedCMake(string output)
    {
        var match = Regex.Match(output, @"(?im)^cmake version\s+(\d+)\.(\d+)(?:\.(\d+))?");
        return match.Success && int.TryParse(match.Groups[1].Value, out int major) &&
            int.TryParse(match.Groups[2].Value, out int minor) && (major > 3 || (major == 3 && minor >= 25));
    }

    internal static string[] AbsoluteDirectories(IEnumerable<string?> paths)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (string? value in paths)
        {
            if (string.IsNullOrWhiteSpace(value)) continue;
            string path = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));
            if (!Path.IsPathFullyQualified(path)) continue; // No current-directory or relative executable lookup.
            try { path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { continue; }
            if (seen.Add(path)) result.Add(path);
        }
        return result.ToArray();
    }

    private static string? ReadPath(EnvironmentVariableTarget target)
    {
        try { return Environment.GetEnvironmentVariable("Path", target); }
        catch { return null; }
    }
    internal static string[] CurrentDirectories() => AbsoluteDirectories(new[]
        { ReadPath(EnvironmentVariableTarget.Machine), ReadPath(EnvironmentVariableTarget.User), ReadPath(EnvironmentVariableTarget.Process) }
        .Where(p => p is not null).SelectMany(p => p!.Split(Path.PathSeparator)));

    private static string? Under(string? root, params string[] parts) =>
        string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root) ? null : Path.Combine(new[] { root }.Concat(parts).ToArray());

    private static async Task<string?> RunProbe(string executable, params string[] args)
    {
        try
        {
            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                WorkingDirectory = Environment.SystemDirectory
            };
            foreach (string arg in args) start.ArgumentList.Add(arg);
            using var process = Process.Start(start);
            if (process is null) return null;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                await Task.WhenAll(stdout, stderr).WaitAsync(timeout.Token).ConfigureAwait(false);
                if (process.ExitCode != 0) return null;
                return (await stdout.ConfigureAwait(false)).Trim();
            }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
                return null;
            }
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        { return null; }
    }

    private static async Task<DependencyResult> ProbeTool(string name, string package, string executable,
        IEnumerable<string?> preferred, string[] path, Func<string, bool>? validate = null)
    {
        string? rejected = null;
        foreach (string dir in AbsoluteDirectories(preferred.Concat(path)))
        {
            string candidate = Path.Combine(dir, executable);
            if (!File.Exists(candidate)) continue;
            string? output = await RunProbe(candidate, "--version").ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(output)) { rejected = "Found but could not run " + candidate; continue; }
            string firstLine = output.Split('\n')[0].Trim();
            if (validate is not null && !validate(output)) { rejected = firstLine + " — requires CMake 3.25+"; continue; }
            return new(name, package, candidate, true, firstLine);
        }
        return new(name, package, null, false, rejected ?? "Not detected");
    }

    internal static async Task<DependencyReport> ScanAsync()
    {
        string[] path = CurrentDirectories();
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pfx86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string? vswhere = Under(pfx86, "Microsoft Visual Studio", "Installer", "vswhere.exe");
        string? vsInstaller = Under(pfx86, "Microsoft Visual Studio", "Installer", "setup.exe");
        if (!File.Exists(vsInstaller)) vsInstaller = null;
        string? vs = null;
        if (File.Exists(vswhere))
        {
            vs = await RunProbe(vswhere!, "-latest", "-products", "*", "-requires",
                "Microsoft.VisualStudio.Component.VC.Tools.x86.x64", "-property", "installationPath").ConfigureAwait(false);
        }
        string? vcvars = Under(vs, "VC", "Auxiliary", "Build", "vcvars64.bat");
        bool vsReady = File.Exists(vcvars);
        var results = new List<DependencyResult>
        {
            new("Visual Studio C++ x64", null, vsReady ? vcvars : null, vsReady,
                vsReady ? "C++ x64 tools detected; the native build checks SDK/linker" : "Install or modify Desktop development with C++")
        };
        string? cmakeBase = Under(vs, "Common7", "IDE", "CommonExtensions", "Microsoft", "CMake");
        var probes = await Task.WhenAll(
            ProbeTool("LLVM / Clang", "LLVM.LLVM", "clang.exe", new[] { Under(pf, "LLVM", "bin"), Under(local, "Programs", "LLVM", "bin") }, path),
            ProbeTool("Git", "Git.Git", "git.exe", new[] { Under(pf, "Git", "cmd"), Under(local, "Programs", "Git", "cmd"), Under(pfx86, "Git", "cmd") }, path),
            ProbeTool("CMake", "Kitware.CMake", "cmake.exe", new[] { Under(pf, "CMake", "bin"), Under(cmakeBase, "CMake", "bin") }, path, SupportedCMake),
            ProbeTool("Ninja", "Ninja-build.Ninja", "ninja.exe", new[] { Under(cmakeBase, "Ninja"), Under(local, "Microsoft", "WinGet", "Links") }, path)
        ).ConfigureAwait(false);
        results.AddRange(probes);
        // Keep the verified tool directories first and preserve the existing environment. No registry or global PATH changes.
        var toolDirs = probes.Where(r => r.Ready && r.Executable is not null).Select(r => Path.GetDirectoryName(r.Executable));
        string buildPath = string.Join(Path.PathSeparator, AbsoluteDirectories(toolDirs.Concat(path)));
        // Use the standard Windows App Installer alias rather than arbitrary winget.exe in the game directory.
        string? winget = Under(local, "Microsoft", "WindowsApps", "winget.exe");
        if (!File.Exists(winget)) winget = null;
        return new(results, buildPath, winget, vsInstaller);
    }
}
