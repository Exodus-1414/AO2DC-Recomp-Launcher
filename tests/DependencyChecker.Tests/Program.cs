using AO2DCLauncher;

void Require(bool condition, string label)
{
    if (!condition) throw new Exception("Dependency preflight test failed: " + label);
}

Require(DependencyChecker.SupportedCMake("cmake version 3.25.0"), "minimum CMake");
Require(DependencyChecker.SupportedCMake("cmake version 3.31.2\nCMake suite maintained and supported"), "newer CMake");
Require(DependencyChecker.SupportedCMake("cmake version 4.0.0"), "new major CMake");
Require(!DependencyChecker.SupportedCMake("cmake version 3.24.9"), "older CMake");
Require(!DependencyChecker.SupportedCMake("cmake not installed"), "invalid CMake output");

foreach (string id in new[] { "LLVM.LLVM", "Git.Git", "Kitware.CMake", "Ninja-build.Ninja", DependencyChecker.PythonPackageId })
{
    var argsForPackage = DependencyChecker.InstallArguments(id);
    Require(argsForPackage.SequenceEqual(new[] { "install", "--id", id, "--exact", "--source", "winget", "--interactive" }), "exact interactive package " + id);
}
Require(DependencyChecker.SupportedPython("Python 3.13.1"), "Python 3.13");
Require(DependencyChecker.SupportedPython("Python 3.12.5\r\n"), "Python 3.12 with newline");
Require(!DependencyChecker.SupportedPython("Python 2.7.18"), "reject Python 2");
Require(!DependencyChecker.SupportedPython("Python was not found; run without arguments to install"), "reject app-store alias text");
Require(!DependencyChecker.SupportedPython(""), "reject missing interpreter");
Require(!DependencyChecker.SupportedPython("Python 3.13.1\nunknown output"), "reject unexpected probe output");
bool rejected = false;
try { DependencyChecker.InstallArguments("Not.An.App"); } catch (ArgumentException) { rejected = true; }
Require(rejected, "reject unapproved package");

string abs = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "dependency-fixture"));
var paths = DependencyChecker.AbsoluteDirectories(new string?[] { null, "", ".", "relative", abs, abs + Path.DirectorySeparatorChar });
Require(paths.SequenceEqual(new[] { abs }), "absolute path filtering and deduplication");

var local = Path.Combine(abs, "Local");
var pf = Path.Combine(abs, "Program Files");
var alias = Path.Combine(local, "Microsoft", "WindowsApps");
var registered = Path.Combine(abs, "RegisteredPython");
var existing = Path.Combine(abs, "ExistingPath");
var pythonDir = Path.Combine(local, "Programs", "Python", "Python313");
var pythonCandidates = DependencyChecker.PythonCandidateDirectories(local, pf, pf + " (x86)",
    new[] { registered, registered + Path.DirectorySeparatorChar }, new[] { alias, Path.Combine(alias, "stub"), existing, "." });
Require(pythonCandidates.Contains(pythonDir), "discover default per-user Python even when PATH is stale");
Require(pythonCandidates.Contains(Path.Combine(pf, "Python313")), "discover all-users Python");
Require(pythonCandidates.Contains(registered) && pythonCandidates.Count(p => p == registered) == 1, "deduplicate registered Python");
Require(pythonCandidates.Contains(existing) && !pythonCandidates.Contains(alias) &&
    !pythonCandidates.Contains(Path.Combine(alias, "stub")) && !pythonCandidates.Contains("."), "skip Windows Store aliases and relative paths");
string? beforePath = Environment.GetEnvironmentVariable("PATH");
string childPath = DependencyChecker.BuildPathFor(new[] {
    new DependencyResult("Python 3", DependencyChecker.PythonPackageId, Path.Combine(pythonDir, "python.exe"), true, "Python 3.13.1")
}, new[] { existing, alias });
Require(childPath.Split(Path.PathSeparator).First() == pythonDir, "actual interpreter path precedes stale PATH and aliases");
Require(Environment.GetEnvironmentVariable("PATH") == beforePath, "build path computation does not change global PATH");

var report = new DependencyReport(new DependencyResult[]
{
    new("Visual Studio", null, null, false, "manual"),
    new("Git", "Git.Git", null, false, "missing"),
    new("CMake", "Kitware.CMake", "example", true, "detected")
}, "", null, null);
Require(!report.Ready && report.Installable.Count == 1 && report.Installable[0].PackageId == "Git.Git", "only missing allowlisted tools offered");
var pythonMissing = new DependencyReport(new DependencyResult[] {
    new("Python 3", DependencyChecker.PythonPackageId, null, false, "Not detected")
}, "", null, null);
Require(!pythonMissing.Ready && pythonMissing.Installable.Single().PackageId == "Python.Python.3.13", "Python required and installable");

if (args.Length == 2 && args[0] == "--python-smoke")
{
    // Optional real-interpreter test: explicit CI Python location, not an arbitrary user tool.
    string interpreter = Path.GetFullPath(args[1]);
    var probe = await DependencyChecker.ProbePythonAsync(new[] { Path.GetDirectoryName(interpreter) });
    Require(probe.Ready && probe.Executable is not null && DependencyChecker.SupportedPython(probe.Detail),
        "execute actual Python in isolated probe");
    Require(string.Equals(probe.Executable, interpreter, StringComparison.OrdinalIgnoreCase), "probe uses expected absolute interpreter");
    Console.WriteLine("Actual Python interpreter probe passed: " + probe.Detail);
}
Console.WriteLine("Dependency preflight policy tests passed. No tools were installed by the test.");

