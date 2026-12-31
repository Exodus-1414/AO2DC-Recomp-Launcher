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

foreach (string id in new[] { "LLVM.LLVM", "Git.Git", "Kitware.CMake", "Ninja-build.Ninja" })
{
    var argsForPackage = DependencyChecker.InstallArguments(id);
    Require(argsForPackage.SequenceEqual(new[] { "install", "--id", id, "--exact", "--source", "winget", "--interactive" }), "exact interactive package " + id);
}
bool rejected = false;
try { DependencyChecker.InstallArguments("Not.An.App"); } catch (ArgumentException) { rejected = true; }
Require(rejected, "reject unapproved package");

string abs = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "dependency-fixture"));
var paths = DependencyChecker.AbsoluteDirectories(new string?[] { null, "", ".", "relative", abs, abs + Path.DirectorySeparatorChar });
Require(paths.SequenceEqual(new[] { abs }), "absolute path filtering and deduplication");

var report = new DependencyReport(new DependencyResult[]
{
    new("Visual Studio", null, null, false, "manual"),
    new("Git", "Git.Git", null, false, "missing"),
    new("CMake", "Kitware.CMake", "example", true, "detected")
}, "", null, null);
Require(!report.Ready && report.Installable.Count == 1 && report.Installable[0].PackageId == "Git.Git", "only missing allowlisted tools offered");
Console.WriteLine("Dependency preflight policy tests passed. No actual tools were installed.");
