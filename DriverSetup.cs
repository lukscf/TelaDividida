using System.Diagnostics;
using System.Text;

namespace TelaDividida;

/// <summary>
/// The Virtual Display Driver only accepts ~42 resolutions (more and the virtual monitor dies; measured).
/// Strip not split: 1 virtual monitor, and the driver holds the 41 sizes of the current family
/// (side-by-side or stacked × which part is virtual), so the slider never needs admin.
/// Strip split: 2 virtual monitors with the exact sizes of the current pieces; changing sizes needs admin.
/// </summary>
public static class DriverSetup
{
    const string ConfigDir = @"C:\VirtualDisplayDriver";

    /// <summary>What the drivers should hold for the current config: VirtualDrivers resolutions (always one
    /// monitor: it gets slow with two) and, for 3 screens, the Parsec custom size for the second virtual piece.</summary>
    public static (List<(int w, int h)> vdd, (int w, int h)? parsec) Desired()
    {
        var (W, H) = Layout.TvSize() ?? (4096, 2160);
        var plan = Layout.MakePlan(W, H);
        if (!Config.SplitStrip)
            return (Layout.FamilySizes(W, H, Config.Side == StripSide.Baixo, Config.MainIsReal), null);
        var pieces = plan.VirtualPieces.OrderByDescending(p => (long)p.Vis.Width * p.Vis.Height).ToList();
        var first = (pieces[0].Vis.Width, pieces[0].Vis.Height);
        (int, int)? second = pieces.Count > 1 ? (pieces[1].Vis.Width, pieces[1].Vis.Height) : null;
        return (new List<(int w, int h)> { first }, second);
    }

    static string List((int w, int h) s) => $"{s.w}x{s.h}";
    static string Key(List<(int w, int h)> vdd, (int w, int h)? parsec) =>
        "v5:" + string.Join(",", vdd.Select(List)) + "|" + (parsec is { } p ? List(p) : "-");

    /// <summary>True when the drivers already hold every size the current config needs.</summary>
    public static bool UpToDate
    {
        get
        {
            var (vdd, parsec) = Desired();
            var stored = Config.DriverSizes;
            HashSet<string> have; string storedParsec = "-";
            if (stored.StartsWith("v5:"))
            {
                var parts = stored[3..].Split('|');
                have = parts[0].Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
                storedParsec = parts.Length > 1 ? parts[1] : "-";
            }
            else if (stored.StartsWith("v4:1:")) have = stored[5..].Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
            else if (stored.StartsWith("v3:") && !Config.SplitStrip)
            {
                var (W, H) = Layout.TvSize() ?? (4096, 2160);
                return stored == $"v3:{W}x{H}:{(Config.Side == StripSide.Baixo ? "empilhado" : "lado")}:{(Config.MainIsReal ? "principal" : "faixa")}";
            }
            else return false;
            if (!vdd.All(s => have.Contains(List(s)))) return false;
            return parsec is not { } p || storedParsec == List(p);
        }
    }

    /// <summary>Runs the elevated part for the current config and waits; true on success.</summary>
    public static bool RunElevated()
    {
        var (vdd, parsec) = Desired();
        // The admin prompt opens on the primary monitor's secure desktop. If the primary is a virtual
        // monitor, that desktop cannot be captured and the prompt is invisible: undo the split first.
        if (Config.IsRunning) SplitControl.Stop();
        try
        {
            string args = $"--driver 1 {string.Join(",", vdd.Select(List))}" + (parsec is { } p ? $" {List(p)}" : "");
            var proc = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, args)
            { UseShellExecute = true, Verb = "runas", WorkingDirectory = Path.GetDirectoryName(Environment.ProcessPath!)! });
            proc!.WaitForExit();
            if (proc.ExitCode == 0)
            {
                // keep what the driver already had for the other parts of the key
                Config.DriverSizes = Key(vdd, parsec);
                return true;
            }
            Log.W($"driver setup exit {proc.ExitCode}");
        }
        catch (System.ComponentModel.Win32Exception) { Log.W("driver setup: admin prompt declined"); }
        return false;
    }

    /// <summary>Elevated entry point: "--driver COUNT WxH,WxH,... [ParsecWxH]".</summary>
    public static int Run(int count, string list, string? parsecSize = null)
    {
        try
        {
            if (parsecSize != null)
            {
                var a = parsecSize.Split('x');
                using var k = Microsoft.Win32.Registry.LocalMachine.CreateSubKey(ParsecVdd.RegKey + @"\0");
                k.SetValue("width", int.Parse(a[0]), Microsoft.Win32.RegistryValueKind.DWord);
                k.SetValue("height", int.Parse(a[1]), Microsoft.Win32.RegistryValueKind.DWord);
                k.SetValue("hz", 60, Microsoft.Win32.RegistryValueKind.DWord);
                Log.W($"parsec: custom resolution 0 = {parsecSize}@60");
            }
            var sizes = list.Split(',', StringSplitOptions.RemoveEmptyEntries)
                            .Select(s => s.Split('x')).Select(a => (w: int.Parse(a[0]), h: int.Parse(a[1]))).ToList();
            var sb = new StringBuilder();
            sb.AppendLine("<?xml version='1.0' encoding='utf-8'?>");
            sb.AppendLine("<vdd_settings>");
            sb.AppendLine($"    <monitors>\n        <count>{count}</count>\n    </monitors>");
            sb.AppendLine("    <gpu>\n        <friendlyname>NVIDIA GeForce RTX 4070</friendlyname>\n    </gpu>");
            sb.AppendLine("    <global>\n        <g_refresh_rate>60</g_refresh_rate>\n    </global>");
            sb.AppendLine("    <resolutions>");
            foreach (var (w, h) in sizes)
                sb.AppendLine($"        <resolution><width>{w}</width><height>{h}</height><refresh_rate>60</refresh_rate></resolution>");
            sb.AppendLine("    </resolutions>");
            sb.AppendLine("    <options>\n        <CustomEdid>false</CustomEdid>\n        <PreventSpoof>false</PreventSpoof>\n        <EdidCeaOverride>false</EdidCeaOverride>\n        <HardwareCursor>true</HardwareCursor>\n        <SDR10bit>false</SDR10bit>\n        <HDRPlus>false</HDRPlus>\n        <logging>false</logging>\n        <debuglogging>false</debuglogging>\n    </options>");
            sb.AppendLine("</vdd_settings>");
            Directory.CreateDirectory(ConfigDir);
            File.WriteAllText(Path.Combine(ConfigDir, "vdd_settings.xml"), sb.ToString(), new UTF8Encoding(false));
            Log.W($"driver: {count} monitor(s), {sizes.Count} resolutions: {list}");

            if (Config.IsRunning) SplitControl.Stop();

            var ps = new ProcessStartInfo("powershell.exe",
                "-NoProfile -Command \"Get-PnpDevice -PresentOnly | Where-Object { $_.HardwareID -contains 'Root\\MttVDD' -or $_.FriendlyName -like 'Parsec Virtual Display*' } | ForEach-Object { pnputil /restart-device $_.InstanceId }\"")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            using var proc = Process.Start(ps)!;
            string output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit();
            Log.W("driver restart: " + output.Replace(Environment.NewLine, " | "));

            // wait for the virtual monitors to come back before the caller restarts the split
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 15000 && MonitorsPresent() < count) Thread.Sleep(500);
            int present = MonitorsPresent();
            Log.W($"driver: {present}/{count} monitor(s) present after {sw.ElapsedMilliseconds} ms");
            Thread.Sleep(1500);
            return present >= count ? 0 : 2;
        }
        catch (Exception e)
        {
            Log.W("driver setup failed: " + e);
            return 1;
        }
    }

    static int MonitorsPresent()
    {
        try
        {
            using var s = new System.Management.ManagementObjectSearcher("SELECT PNPDeviceID FROM Win32_PnPEntity WHERE PNPDeviceID LIKE 'DISPLAY\\\\MTT%'");
            return s.Get().Count;
        }
        catch { return 99; }
    }
}
