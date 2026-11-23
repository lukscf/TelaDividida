using System.Diagnostics;
using Microsoft.Win32;

namespace TelaDividida;

/// <summary>
/// Where Windows shows the admin (UAC) prompt. By default it opens on the "secure desktop" (the dimmed screen),
/// always on the primary monitor. When the primary is a virtual monitor the app can only show it on the TV by
/// capturing it, and the secure desktop cannot be captured: the prompt is invisible.
/// With PromptOnSecureDesktop = 0 the prompt is an ordinary window on the user's desktop, so the capture shows it.
/// </summary>
public static class UacPrompt
{
    const string PolicyKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System";
    const string Value = "PromptOnSecureDesktop";

    /// <summary>True when the admin prompt opens on the normal desktop (visible through the split).</summary>
    public static bool OnNormalDesktop
    {
        get
        {
            try
            {
                using var k = Registry.LocalMachine.OpenSubKey(PolicyKey);
                return k?.GetValue(Value) is int v && v == 0;
            }
            catch { return false; }
        }
    }

    /// <summary>Changes the setting through one admin prompt; true on success.</summary>
    public static bool Set(bool onNormalDesktop)
    {
        if (OnNormalDesktop == onNormalDesktop) return true;
        // While the prompt still uses the secure desktop it would open invisible on a virtual primary: undo the split first.
        bool wasRunning = Config.IsRunning;
        bool stopFirst = wasRunning && !OnNormalDesktop;
        if (stopFirst) SplitControl.Stop();
        bool ok = false;
        try
        {
            var proc = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"--uac {(onNormalDesktop ? 0 : 1)}")
            { UseShellExecute = true, Verb = "runas", WorkingDirectory = Path.GetDirectoryName(Environment.ProcessPath!)! });
            proc!.WaitForExit();
            ok = proc.ExitCode == 0;
            if (!ok) Log.W($"uac setup exit {proc.ExitCode}");
        }
        catch (System.ComponentModel.Win32Exception) { Log.W("uac setup: admin prompt declined"); }
        if (stopFirst) SplitControl.Start();
        return ok;
    }

    /// <summary>Elevated entry point: "--uac 0|1" (value of PromptOnSecureDesktop).</summary>
    public static int Run(string value)
    {
        try
        {
            int v = value == "0" ? 0 : 1;
            using var k = Registry.LocalMachine.CreateSubKey(PolicyKey);
            k.SetValue(Value, v, RegistryValueKind.DWord);
            Log.W($"uac: {Value} = {v}");
            return 0;
        }
        catch (Exception e)
        {
            Log.W("uac setup failed: " + e);
            return 1;
        }
    }
}
