using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace AO2DCLauncher;

internal enum FsrPreference { Auto, Enabled, Disabled }
internal enum GitRemote { ReXGlue, FidelityFx }
internal enum GitProbeStatus { Reachable, Unavailable, NetworkError, TimedOut, Failed }
internal sealed record GitProbeResult(GitRemote Remote, GitProbeStatus Status)
{
    public bool Reachable => Status == GitProbeStatus.Reachable;
    public string Description => Status switch
    {
        GitProbeStatus.Reachable => "reachable",
        GitProbeStatus.Unavailable => "not found or access denied",
        GitProbeStatus.NetworkError => "network / TLS / proxy error",
        GitProbeStatus.TimedOut => "connection timed out",
        _ => "Git could not read the public remote"
    };
}
internal sealed record FsrDecision(bool Enabled, string Reason);
internal sealed record NativeBuildResult(int ExitCode, BuildAttemptLog Log, bool FsrEnabled);

internal static class BuildRecovery
{
    internal const string ReXGlueUrl = "https://github.com/rexglue/rexglue-sdk.git";
    internal const string FidelityFxUrl = "https://github.com/rexglue/FidelityFX-SDK.git";
    internal const int MaxFsrPath = 96;
    internal static string Url(GitRemote remote) => remote switch
    {
        GitRemote.ReXGlue => ReXGlueUrl,
        GitRemote.FidelityFx => FidelityFxUrl,
        _ => throw new ArgumentOutOfRangeException(nameof(remote))
    };
    internal static FsrPreference ParsePreference(string? value) => value?.Trim() switch
    {
        "Enabled" => FsrPreference.Enabled,
        "Disabled" => FsrPreference.Disabled,
        _ => FsrPreference.Auto
    };

    internal static bool NeedsFsrProbe(FsrPreference preference, int pathLength, string? legacyFlag) =>
        preference == FsrPreference.Auto && pathLength <= MaxFsrPath && legacyFlag != "0";

    internal static FsrDecision Decide(FsrPreference preference, int pathLength, string? legacyFlag, GitProbeResult? probe)
    {
        if (preference == FsrPreference.Disabled) return new(false, "disabled in launcher settings");
        if (preference == FsrPreference.Enabled)
        {
            if (pathLength > MaxFsrPath)
                throw new IOException("FSR requires a project path of at most 96 characters. Choose a shorter kit path or set FidelityFX build support to Automatic or Disabled in Settings.");
            return new(true, "explicitly enabled in launcher settings");
        }

        if (legacyFlag == "0") return new(false, "existing AO2DC_FSR=0 environment preference");
        if (pathLength > MaxFsrPath) return new(false, "project path exceeds the upstream FSR path limit");
        if (probe?.Remote == GitRemote.FidelityFx && probe.Reachable) return new(true, "optional FidelityFX remote is reachable");
        return new(false, "optional FidelityFX remote " + (probe?.Description ?? "could not be checked"));
    }

    internal static void ApplyBuildEnvironment(ProcessStartInfo start, string buildPath, bool enableFsr)
    {
        start.Environment["AO2DC_NO_PAUSE"] = "1";
        start.Environment["AO2DC_FSR"] = enableFsr ? "1" : "0";
        start.Environment["PATH"] = buildPath;
        PreventGitPrompts(start);
    }

    // Only change the child process environment. Do not touch Git's global config, credentials or TLS verification.
    private static void PreventGitPrompts(ProcessStartInfo start)
    {
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GCM_INTERACTIVE"] = "Never";
    }

    internal static ProcessStartInfo CreateProbeStart(string gitExe, string buildPath, GitRemote remote)
    {
        var start = new ProcessStartInfo(gitExe)
        {
            WorkingDirectory = Environment.SystemDirectory,
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true
        };
        // These probes use public, fixed URLs and do not retrieve or store credentials.
        foreach (string arg in new[] { "-c", "credential.helper=", "-c", "core.askPass=", "ls-remote", Url(remote), "HEAD" })
            start.ArgumentList.Add(arg);
        start.Environment["PATH"] = buildPath;
        start.Environment.Remove("GIT_ASKPASS");
        start.Environment.Remove("SSH_ASKPASS");
        PreventGitPrompts(start);
        return start;
    }

    internal static GitProbeStatus ClassifyProbe(int exitCode, string output, string error)
    {
        if (exitCode == 0 && Regex.IsMatch(output, @"(?m)^[0-9a-fA-F]{40}(?:[0-9a-fA-F]{24})?\s+HEAD\s*$"))
            return GitProbeStatus.Reachable;
        if (Has(error, "Repository not found", "Authentication failed", "could not read Username", "could not read Password", "access denied", "403", "404") ||
            Has(error, "fatal: repository") && Has(error, "not found"))
            return GitProbeStatus.Unavailable;
        if (Has(error, "Could not resolve", "Failed to connect", "Connection timed out", "SSL", "TLS", "proxy", "network", "Connection reset", "schannel"))
            return GitProbeStatus.NetworkError;
        return GitProbeStatus.Failed;
    }

    internal static async Task<GitProbeResult> ProbeAsync(string gitExe, string buildPath, GitRemote remote)
    {
        try
        {
            using var process = Process.Start(CreateProbeStart(gitExe, buildPath, remote));
            if (process is null) return new(remote, GitProbeStatus.Failed);
            process.StandardInput.Close();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            try
            {
                var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
                var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
                await Task.WhenAll(process.WaitForExitAsync(timeout.Token), stdout, stderr).WaitAsync(timeout.Token).ConfigureAwait(false);
                return new(remote, ClassifyProbe(process.ExitCode, stdout.Result, stderr.Result));
            }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
                return new(remote, GitProbeStatus.TimedOut);
            }
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        { return new(remote, GitProbeStatus.Failed); }
    }

    internal static bool Has(string text, params string[] phrases) =>
        phrases.Any(phrase => text.Contains(phrase, StringComparison.OrdinalIgnoreCase));

    internal static bool FidelityFxCloneFailure(string line) =>
        line.Contains(FidelityFxUrl, StringComparison.OrdinalIgnoreCase) &&
        Has(line, "Failed to clone repository", "fatal: repository", "unable to access");

    // No retries for other errors, forced FSR, or an already-disabled attempt.
    internal static bool ShouldRetry(FsrPreference preference, bool enabled, int exitCode, BuildAttemptLog log) =>
        preference == FsrPreference.Auto && enabled && exitCode != 0 && log.FidelityFxDownloadFailed;

    internal static async Task<NativeBuildResult> RunWithFallbackAsync(FsrPreference preference, bool enabled,
        Func<bool, Task<NativeBuildResult>> run, Action onRetry)
    {
        NativeBuildResult attempt = await run(enabled);
        if (ShouldRetry(preference, enabled, attempt.ExitCode, attempt.Log))
        {
            onRetry();
            // Never loop: only the exact optional clone failure can trigger one disabled retry.
            attempt = await run(false);
        }
        return attempt;
    }

    internal static string Marker(string tuHash, bool fsrEnabled) =>
        tuHash + Environment.NewLine + (fsrEnabled ? "fsr=on" : "fsr=off");

    internal static bool? MarkerFsr(string marker) => marker.Split('\n').Skip(1).FirstOrDefault()?.Trim() switch
    {
        "fsr=on" => true, "fsr=off" => false, _ => null
    };
}

// One instance per attempt. Only observed upstream stages and explicit clone-error lines are used.
internal sealed class BuildAttemptLog
{
    internal string? Stage { get; private set; }
    internal bool FidelityFxDownloadFailed { get; private set; }
    internal bool PythonInterpreterMissing { get; private set; }
    internal string? Observe(string line)
    {
        if (BuildRecovery.FidelityFxCloneFailure(line)) FidelityFxDownloadFailed = true;
        if (BuildRecovery.Has(line, "Could NOT find PythonInterp", "Could NOT find Python3")
            && BuildRecovery.Has(line, "PYTHON_EXECUTABLE", "Python3_EXECUTABLE", "Interpreter"))
            PythonInterpreterMissing = true;
        var match = Regex.Match(line, @"^\s*\[([1-7])/7\]\s*(.+)$");
        if (!match.Success) return null;
        // Ninja can also print [n/7]; recognize only the documented kit stage headers.
        string expected = match.Groups[1].Value switch
        {
            "1" => "Checking the dump", "2" => "Verifying SHA-256", "3" => "Finding the build tools",
            "4" => "Checking the ReXGlue SDK", "5" => "Configuring and recompiling",
            "6" => "Compiling ...", "7" => "Checking the result", _ => ""
        };
        if (!match.Groups[2].Value.StartsWith(expected, StringComparison.OrdinalIgnoreCase)) return null;
        Stage = "Step " + match.Groups[1].Value + "/7 — " + match.Groups[2].Value.Trim();
        return Stage;
    }
}

