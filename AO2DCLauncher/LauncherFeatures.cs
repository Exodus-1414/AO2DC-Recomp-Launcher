using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace AO2DCLauncher;

internal static class LauncherFeatures
{
    // These are runtime settings documented or defined by the pinned upstream 1.7 kit.
    internal static readonly (string Key, string Label, string Default)[] Bindings =
    {
        ("keybind_lstick_up", "Move forward", "W"), ("keybind_lstick_down", "Move backward", "S"),
        ("keybind_lstick_left", "Move left", "A"), ("keybind_lstick_right", "Move right", "D"),
        ("keybind_lstick_press", "Dash", "Shift"), ("keybind_right_trigger", "Fire", "LMB"),
        ("keybind_left_trigger", "Aim", "RMB"), ("keybind_a", "Cover / confirm", "Space,Return"),
        ("keybind_b", "Back", "Backspace,F"), ("keybind_x", "Action / reload", "R,E"),
        ("keybind_y", "Switch weapon", "Q"), ("keybind_left_shoulder", "Left bumper", "G"),
        ("keybind_right_shoulder", "Right bumper", "V"), ("keybind_rstick_press", "Right stick click", "MMB,C"),
        ("keybind_dpad_up", "D-pad up", "1,Up"), ("keybind_dpad_down", "D-pad down", "2,Down"),
        ("keybind_dpad_left", "D-pad left", "3,Left"), ("keybind_dpad_right", "D-pad right", "4,Right"),
        ("keybind_start", "Pause", "Escape"), ("keybind_back", "TWO vision / back", "Tab"),
        ("keybind_rstick_up", "Look up (keys)", "Numpad8"), ("keybind_rstick_down", "Look down (keys)", "Numpad2"),
        ("keybind_rstick_left", "Look left (keys)", "Numpad4"), ("keybind_rstick_right", "Look right (keys)", "Numpad6")
    };
    private static Regex Assignment(string key) => new(@"(?m)^[ \t]*" + Regex.Escape(key) + @"[ \t]*=");
    private static Regex Value(string key) => new(@"(?m)^(?<prefix>[ \t]*" + Regex.Escape(key) + @"[ \t]*=[ \t]*)(?<v>""[^""\r\n]*""|true|false|-?[0-9]+(?:\.[0-9]+)?)(?<suffix>[ \t]*(?:#[^\r\n]*)?)(?=\r?$)");
    internal static string? Read(string text, string key)
    {
        if (Assignment(key).Matches(text).Count != 1) return null;
        var matches = Value(key).Matches(text);
        return matches.Count == 1 ? matches[0].Groups["v"].Value.Trim('"') : null;
    }
    internal static string Apply(string original, IReadOnlyDictionary<string,string> values)
    {
        if (Regex.IsMatch(original, @"(?m)^\s*\[|""""""|'''")) throw new IOException("Only flat, single-line hardware.toml settings are supported.");
        string text = original;
        foreach (var (key, value) in values)
        {
            if (!Regex.IsMatch(key, @"\A[a-z][a-z0-9_]*\z") || !Regex.IsMatch(value, @"\A(?:""[A-Za-z0-9_ ,.-]*""|true|false|-?[0-9]+(?:\.[0-9]+)?)\z")) throw new IOException("Invalid setting value.");
            int assignments = Assignment(key).Matches(text).Count;
            if (assignments == 0)
            {
                string nl = text.Contains("\r\n") ? "\r\n" : "\n";
                text = text.TrimEnd('\r','\n') + nl + key + " = " + value + nl;
            }
            else
            {
                if (assignments != 1 || Value(key).Matches(text).Count != 1) throw new IOException("Duplicate or unsupported setting: " + key);
                text = Value(key).Replace(text, m => m.Groups["prefix"].Value + value + m.Groups["suffix"].Value);
            }
        }
        return text;
    }
    internal static IReadOnlyDictionary<string,string> Preset(string name)
    {
        if (name is not ("Low-end" or "Performance" or "Balanced" or "Quality")) throw new ArgumentException("Unknown preset.");
        var v = new Dictionary<string,string> { ["gpu_backend"] = "\"d3d12\"", ["resolution_scale"] = name == "Quality" ? "2" : "1", ["ao2dc_frame_rate"] = "0", ["readback_resolve"] = name is "Low-end" or "Performance" ? "\"fast\"" : "\"full\"", ["present_effect"] = "\"bilinear\"", ["vsync"] = name == "Performance" ? "false" : "true", ["show_fps"] = "true" };
        if (name == "Low-end") { v["window_width"] = "1280"; v["window_height"] = "720"; }
        return v;
    }
    internal static string Sensitivity(string value)
    {
        if (!double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double d) || !double.IsFinite(d) || d < 0.1 || d > 5) throw new IOException("Enter a mouse sensitivity from 0.1 to 5.0 (decimal point).");
        return d.ToString("0.00###", CultureInfo.InvariantCulture);
    }
    internal static string BindingValue(string value)
    {
        var keys = value.Split(',', StringSplitOptions.TrimEntries);
        if (keys.Length > 5 || keys.Any(k => !Regex.IsMatch(k, @"\A(?:[A-Z0-9]|Space|Return|Backspace|Escape|Tab|Shift|Up|Down|Left|Right|LMB|RMB|MMB|Numpad[0-9])\z"))) throw new IOException("Use letters A–Z, digits, Space, Return, Backspace, Escape, Tab, Shift, arrows, LMB/RMB/MMB or Numpad0–9. Separate alternatives with commas (up to five).");
        return "\"" + string.Join(",", keys.Distinct(StringComparer.Ordinal)) + "\"";
    }
    internal static string Duration(long seconds) => $"{Math.Max(0, seconds) / 3600}h {Math.Max(0, seconds) % 3600 / 60:00}m";
    internal static bool IsStagingName(string name) => Regex.IsMatch(name, @"\A\.(?:tu-)?import-[a-fA-F0-9]{32}\z");
    internal static void NoLinks(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked files or folders are not supported: " + Path.GetFileName(path));
        if (Directory.Exists(path)) foreach (string child in Directory.EnumerateFileSystemEntries(path)) NoLinks(child);
    }
    internal static void AtomicWrite(string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(tmp, text); File.Move(tmp, file, true); }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
    // Read only the bounded suffix; a game can write a very large log while playing.
    internal static string Tail(string file, int bytes = 65536)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        stream.Seek(Math.Max(0, stream.Length - bytes), SeekOrigin.Begin);
        using var reader = new StreamReader(stream);
        char[] buffer = new char[bytes];
        int count = reader.ReadBlock(buffer, 0, buffer.Length);
        return new string(buffer, 0, count);
    }
}
