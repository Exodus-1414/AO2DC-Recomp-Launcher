using System.Diagnostics;
using AO2DCLauncher;

int checkedCount = 0;
void Require(bool condition, string label)
{
    checkedCount++;
    if (!condition) throw new Exception("Build recovery test failed: " + label);
}

var reachable = new GitProbeResult(GitRemote.FidelityFx, GitProbeStatus.Reachable);
var unavailable = new GitProbeResult(GitRemote.FidelityFx, GitProbeStatus.Unavailable);
var sdkOnly = new GitProbeResult(GitRemote.ReXGlue, GitProbeStatus.Reachable);
Require(BuildRecovery.ParsePreference(null) == FsrPreference.Auto, "default auto");
Require(BuildRecovery.ParsePreference("garbage") == FsrPreference.Auto, "invalid preference defaults safely");
Require(BuildRecovery.ParsePreference("Enabled\n") == FsrPreference.Enabled, "persisted enable");
Require(BuildRecovery.ParsePreference("Disabled") == FsrPreference.Disabled, "persisted disable");

Require(BuildRecovery.NeedsFsrProbe(FsrPreference.Auto, 96, null), "auto checks optional remote");
Require(!BuildRecovery.NeedsFsrProbe(FsrPreference.Auto, 97, null), "long path skips FSR probe");
Require(!BuildRecovery.NeedsFsrProbe(FsrPreference.Auto, 60, "0"), "legacy environment opt-out avoids probe");
Require(!BuildRecovery.NeedsFsrProbe(FsrPreference.Disabled, 60, null), "explicit disable avoids probe");
Require(!BuildRecovery.NeedsFsrProbe(FsrPreference.Enabled, 60, null), "explicit enable may use existing SDK cache");
Require(BuildRecovery.Decide(FsrPreference.Auto, 96, null, reachable).Enabled, "auto enable reachable optional remote");
Require(!BuildRecovery.Decide(FsrPreference.Auto, 96, null, unavailable).Enabled, "auto skip unavailable optional remote");
Require(!BuildRecovery.Decide(FsrPreference.Auto, 96, null, new(GitRemote.FidelityFx, GitProbeStatus.TimedOut)).Enabled, "auto skip timeout");
Require(!BuildRecovery.Decide(FsrPreference.Auto, 96, null, sdkOnly).Enabled, "SDK availability does not imply FSR access");
Require(!BuildRecovery.Decide(FsrPreference.Auto, 60, null, null).Enabled, "no probe result is not success");
Require(!BuildRecovery.Decide(FsrPreference.Auto, 97, null, reachable).Enabled, "long project path automatically disables optional feature");
Require(!BuildRecovery.Decide(FsrPreference.Auto, 60, "0", reachable).Enabled, "respect user's previous temporary workaround");
Require(!BuildRecovery.Decide(FsrPreference.Disabled, 100, null, reachable).Enabled, "disabled permits long path");
Require(BuildRecovery.Decide(FsrPreference.Enabled, 60, "0", unavailable).Enabled, "explicit enable overrides legacy flag and auto fallback");
bool refused = false;
try { BuildRecovery.Decide(FsrPreference.Enabled, 97, null, null); } catch (IOException) { refused = true; }
Require(refused, "explicit require FSR respects upstream path guard");

var start = new ProcessStartInfo("cmd.exe");
BuildRecovery.ApplyBuildEnvironment(start, "synthetic-path", false);
Require(start.Environment["AO2DC_FSR"] == "0" && start.Environment["AO2DC_NO_PAUSE"] == "1" &&
        start.Environment["PATH"] == "synthetic-path", "child build env with FSR disabled");
Require(start.Environment["GIT_TERMINAL_PROMPT"] == "0" && start.Environment["GCM_INTERACTIVE"] == "Never", "noninteractive public build");
BuildRecovery.ApplyBuildEnvironment(start, "synthetic-path", true);
Require(start.Environment["AO2DC_FSR"] == "1", "explicit FSR enabled for child");

foreach (var remote in new[] { GitRemote.ReXGlue, GitRemote.FidelityFx })
{
    var probeStart = BuildRecovery.CreateProbeStart("synthetic-git", "synthetic-path", remote);
    Require(probeStart.ArgumentList.SequenceEqual(new[] { "-c", "credential.helper=", "-c", "core.askPass=", "ls-remote", BuildRecovery.Url(remote), "HEAD" }),
        "probe uses only public fixed remote and no credentials");
    Require(probeStart.Environment["GIT_TERMINAL_PROMPT"] == "0" && probeStart.Environment["GCM_INTERACTIVE"] == "Never" &&
        !probeStart.Environment.ContainsKey("GIT_ASKPASS") && !probeStart.UseShellExecute && probeStart.CreateNoWindow,
        "probe cannot request interactive Git credentials");
}
Require(BuildRecovery.ClassifyProbe(0, new string('a', 40) + "\tHEAD\n", "") == GitProbeStatus.Reachable, "SHA1 HEAD");
Require(BuildRecovery.ClassifyProbe(0, new string('a', 64) + "\tHEAD\n", "") == GitProbeStatus.Reachable, "SHA256 HEAD");
Require(BuildRecovery.ClassifyProbe(0, "", "") == GitProbeStatus.Failed, "empty output is not success");
Require(BuildRecovery.ClassifyProbe(128, "", "remote: Repository not found.") == GitProbeStatus.Unavailable, "404-like remote error");
Require(BuildRecovery.ClassifyProbe(128, "", "Could not resolve host: github.com") == GitProbeStatus.NetworkError, "network error distinct from unavailable");
Require(BuildRecovery.ClassifyProbe(128, "", "SSL certificate problem") == GitProbeStatus.NetworkError, "TLS error distinct");
Require(BuildRecovery.ClassifyProbe(128, "", "fatal: generic failure") == GitProbeStatus.Failed, "unclassified error");

var log = new BuildAttemptLog();
Require(log.Observe("[5/7] Configuring and recompiling the game code ...") == "Step 5/7 — Configuring and recompiling the game code ...", "real build stage shape");
Require(log.Observe("[1/7] Building CXX object something.obj") == null && log.Stage!.StartsWith("Step 5/7"), "ignore Ninja progress masquerading as native stage");
log.Observe("CMake Warning: no v* tag reachable from HEAD.");
log.Observe("Build step for fidelityfx failed: 1");
log.Observe("fatal: repository 'https://github.com/rexglue/rexglue-sdk.git/' not found");
Require(!log.FidelityFxDownloadFailed, "generic warnings and different remote never trigger optional retry");
log.Observe("fatal: repository 'https://github.com/rexglue/FidelityFX-SDK.git/' not found");
Require(log.FidelityFxDownloadFailed, "exact observed upstream optional clone failure");
Require(BuildRecovery.ShouldRetry(FsrPreference.Auto, true, 1, log), "case from user log");
Require(!BuildRecovery.ShouldRetry(FsrPreference.Enabled, true, 1, log), "explicit enabled must not fall back");
Require(!BuildRecovery.ShouldRetry(FsrPreference.Auto, false, 1, log), "disabled attempt must not retry");
Require(!BuildRecovery.ShouldRetry(FsrPreference.Auto, true, 0, log), "successful result must not retry");
Require(BuildRecovery.FidelityFxCloneFailure("Failed to clone repository: 'https://github.com/rexglue/FidelityFX-SDK.git'"), "CMake clone error");
Require(!BuildRecovery.FidelityFxCloneFailure("FidelityFX shader compile failed: error C0000409"), "do not retry shader compile failures");

var pythonLog = new BuildAttemptLog();
pythonLog.Observe("Could NOT find PkgConfig (missing: PKG_CONFIG_EXECUTABLE)");
pythonLog.Observe("Could NOT find LibUSB (missing: LibUSB_LIBRARY LibUSB_INCLUDE_PATH)");
Require(!pythonLog.PythonInterpreterMissing, "optional PkgConfig/LibUSB warnings are not Python errors");
pythonLog.Observe("Could NOT find PythonInterp (missing: PYTHON_EXECUTABLE) (Required is at");
Require(pythonLog.PythonInterpreterMissing, "exact reported glslang Python error");
Require(!BuildRecovery.ShouldRetry(FsrPreference.Auto, true, 1, pythonLog), "missing Python must not trigger FSR retry");
var modernPythonLog = new BuildAttemptLog();
modernPythonLog.Observe("Could NOT find Python3 (missing: Python3_EXECUTABLE Interpreter)");
Require(modernPythonLog.PythonInterpreterMissing, "modern CMake Python3 lookup error also recognized");

var calls = new List<bool>();
int retries = 0;
Task<NativeBuildResult> Fail(bool enabled)
{
    calls.Add(enabled);
    return Task.FromResult(new NativeBuildResult(1, log, enabled));
}
var failed = await BuildRecovery.RunWithFallbackAsync(FsrPreference.Auto, true, Fail, () => retries++);
Require(calls.SequenceEqual(new[] { true, false }) && retries == 1 && failed.ExitCode != 0 && !failed.FsrEnabled, "only one retry even if retry fails");
calls.Clear(); retries = 0;
var success = await BuildRecovery.RunWithFallbackAsync(FsrPreference.Auto, true,
    enabled => { calls.Add(enabled); return Task.FromResult(new NativeBuildResult(enabled ? 1 : 0, enabled ? log : new(), enabled)); }, () => retries++);
Require(calls.SequenceEqual(new[] { true, false }) && retries == 1 && success.ExitCode == 0 && !success.FsrEnabled, "successful fallback result records FSR disabled");
calls.Clear(); retries = 0;
await BuildRecovery.RunWithFallbackAsync(FsrPreference.Enabled, true, Fail, () => retries++);
Require(calls.SequenceEqual(new[] { true }) && retries == 0, "forced build only once");
calls.Clear(); retries = 0;
await BuildRecovery.RunWithFallbackAsync(FsrPreference.Auto, true,
    enabled => { calls.Add(enabled); return Task.FromResult(new NativeBuildResult(1, new(), enabled)); }, () => retries++);
Require(calls.SequenceEqual(new[] { true }) && retries == 0, "unrelated failure runs once");

Require(BuildRecovery.MarkerFsr(BuildRecovery.Marker("example-hash", true)) == true, "FSR enabled build marker");
Require(BuildRecovery.MarkerFsr(BuildRecovery.Marker("example-hash", false)) == false, "FSR disabled build marker");
Require(BuildRecovery.MarkerFsr("example-hash") == null, "legacy marker still supported");
Console.WriteLine($"Build recovery policy tests passed ({checkedCount} assertions). No game data, Git sign-in or native build used.");

