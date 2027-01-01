using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace AO2DCLauncher;

internal sealed record BuildResourceSnapshot(int LogicalProcessors, long? TotalMemory, long? AvailableMemory,
    long? KitFreeSpace, long? SystemFreeSpace, bool SameVolume);
internal sealed record BuildResourcePlan(int Jobs, int RecommendedJobs, string[] Warnings, string? BlockReason);
internal sealed record NinjaBatch(int Completed, int Total);

internal static class BuildResources
{
    internal const long GiB = 1024L * 1024 * 1024;
    internal const long RecommendedMemory = 16 * GiB; // Upstream's free-memory recommendation for code generation.
    internal const long RecommendedDisk = 15 * GiB; // Conservative interpretation of upstream's ~15 GB build recommendation.
    internal const long MinimumBuildDisk = 2 * GiB; // Launcher safety guard; not a guarantee that 2 GiB is sufficient.
    internal const int MaxJobs = 32;

    // A zero preference means Auto, not unlimited concurrency.
    internal static int ParsePreference(string? value) =>
        int.TryParse(value?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int jobs)
            && jobs >= 1 && jobs <= MaxJobs ? jobs : 0;
    internal static string PreferenceTag(int jobs) => jobs == 0 ? "Auto" : jobs.ToString(CultureInfo.InvariantCulture);

    internal static int RecommendedJobs(BuildResourceSnapshot hardware)
    {
        int cpu = Math.Clamp(hardware.LogicalProcessors, 1, MaxJobs);
        if (hardware.AvailableMemory is not long available)
            return Math.Min(cpu, 2);
        // Heuristic, not a measured per-file RAM requirement. Retain 2 GiB of currently free RAM
        // and budget 3 GiB per concurrent job; cap Auto more tightly on smaller-memory machines.
        long memoryJobs = Math.Max(1, (Math.Max(0, available) - 2 * GiB) / (3 * GiB));
        int ceiling = hardware.TotalMemory is >= 24 * GiB ? 8 : 4;
        return (int)Math.Min(Math.Min(cpu, ceiling), memoryJobs);
    }

    internal static BuildResourcePlan Plan(BuildResourceSnapshot hardware, int preference)
    {
        int recommended = RecommendedJobs(hardware);
        int jobs = preference >= 1 && preference <= MaxJobs
            ? Math.Min(preference, Math.Clamp(hardware.LogicalProcessors, 1, MaxJobs)) : recommended;
        var warnings = new List<string>();
        string? block = null;
        if (hardware.AvailableMemory is long ram && ram < RecommendedMemory)
            warnings.Add($"Available physical RAM: {FormatGiB(ram)}. The code generator itself recommends about 16 GB free; a job limit cannot cap its memory.");
        else if (hardware.AvailableMemory is null)
            warnings.Add("Available physical RAM could not be measured. Automatic mode uses a conservative job limit.");
        if (preference > 0 && jobs > recommended)
            warnings.Add($"{jobs} jobs exceeds the current conservative recommendation ({recommended}). Higher parallelism may cause paging or slow down the build.");
        if (hardware.KitFreeSpace is long kit)
        {
            if (kit < MinimumBuildDisk)
                block = $"Only {FormatGiB(kit)} is free on the build-kit drive. Free at least 2 GiB before starting; approximately 15 GB is recommended for the build, beyond the existing game files. No files were deleted.";
            else if (kit < RecommendedDisk)
                warnings.Add($"Build-kit drive free: {FormatGiB(kit)}. The first build recommends about 15 GB of free storage. Incremental builds may need less.");
        }
        else warnings.Add("Build-kit free space could not be measured. Check the drive manually before starting.");
        if (!hardware.SameVolume && hardware.SystemFreeSpace is long system && system < 5 * GiB)
            warnings.Add($"Windows system drive free: {FormatGiB(system)}. System-managed virtual memory may need additional space even if the build is on another drive.");
        return new(jobs, recommended, warnings.ToArray(), block);
    }

    internal static string FormatGiB(long? bytes) => bytes is long value ? $"{value / (double)GiB:F1} GiB" : "unknown";
    internal static string Summary(BuildResourceSnapshot hardware, BuildResourcePlan plan) =>
        $"{hardware.LogicalProcessors} logical processors • RAM available {FormatGiB(hardware.AvailableMemory)} / {FormatGiB(hardware.TotalMemory)} • Build drive free {FormatGiB(hardware.KitFreeSpace)}" +
        (hardware.SameVolume ? "" : $" • System drive free {FormatGiB(hardware.SystemFreeSpace)}") +
        $" • Next build: {plan.Jobs} job{(plan.Jobs == 1 ? "" : "s")}";

    internal static void ApplyJobLimit(ProcessStartInfo start, int jobs)
    {
        if (jobs < 1 || jobs > MaxJobs) throw new ArgumentOutOfRangeException(nameof(jobs));
        // The upstream batch invokes cmake --build without --parallel. Only set child environment.
        start.Environment["CMAKE_BUILD_PARALLEL_LEVEL"] = jobs.ToString(CultureInfo.InvariantCulture);
    }

    internal static NinjaBatch? ParseNinjaBatch(string line)
    {
        // Match native Ninja task counters, not the upstream [n/7] stage headings.
        var match = Regex.Match(line, @"^\s*\[(\d+)/(\d+)\]\s+(?:Building|Linking|Generating|Running|Copying|Performing)\b");
        if (!match.Success || !int.TryParse(match.Groups[1].Value, out int done) ||
            !int.TryParse(match.Groups[2].Value, out int total) || total <= 0 || done < 0 || done > total) return null;
        return new(done, total);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    private static (long? Total, long? Available) PhysicalMemory()
    {
        if (!OperatingSystem.IsWindows()) return (null, null);
        try
        {
            var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
            if (GlobalMemoryStatusEx(ref status) && status.TotalPhysical > 0 && status.TotalPhysical <= long.MaxValue &&
                status.AvailablePhysical <= status.TotalPhysical)
                return ((long)status.TotalPhysical, (long)status.AvailablePhysical);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { }
        return (null, null);
    }

    private static string? VolumeRoot(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try { return Path.GetPathRoot(Path.GetFullPath(path)); }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException or System.Security.SecurityException) { return null; }
    }
    private static long? FreeSpace(string? root)
    {
        if (string.IsNullOrWhiteSpace(root)) return null;
        try { return new DriveInfo(root).AvailableFreeSpace; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException) { return null; }
    }

    internal static BuildResourceSnapshot Read(string? kitPath)
    {
        var (total, available) = PhysicalMemory();
        string? kit = VolumeRoot(kitPath);
        string? system = VolumeRoot(Environment.SystemDirectory);
        bool same = kit is not null && system is not null && string.Equals(kit, system, StringComparison.OrdinalIgnoreCase);
        long? kitFree = FreeSpace(kit);
        return new(Math.Max(1, Environment.ProcessorCount), total, available, kitFree,
            same ? kitFree : FreeSpace(system), same);
    }
}
