using Microsoft.Win32;

namespace TelaDividida;

public enum RealPart { Principal, Faixa1, Faixa2 }

/// <summary>Plain key=value file at %LOCALAPPDATA%\TelaDividida\config.txt, shared by the app and the panel.</summary>
public static class Config
{
    public static readonly int[] Splits = { 60, 65, 70, 75, 80 }; // quick presets in the panel
    public const int MinSplit = 50, MaxSplit = 90;
    static string FilePath => Path.Combine(Log.Dir, "config.txt");
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string MutexName = @"Local\TelaDividida";
    public const string StopEventName = @"Local\TelaDividida-stop";

    static Dictionary<string, string> Read()
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(FilePath))
                foreach (var line in File.ReadAllLines(FilePath))
                {
                    var t = line.Trim();
                    if (t.StartsWith('#')) continue;
                    int i = t.IndexOf('=');
                    if (i > 0) d[t[..i].Trim()] = t[(i + 1)..].Trim();
                }
        }
        catch { }
        return d;
    }

    static void Write(string key, string value)
    {
        var d = Read();
        d[key] = value;
        Directory.CreateDirectory(Log.Dir);
        var lines = new List<string>
        {
            "# Tela Dividida. Prefira mudar pelo painel (atalho na area de trabalho).",
            "# divisao: porcentagem do lado principal (50 a 90)",
            "# posicao: onde fica a faixa real da TV (direita, esquerda ou baixo)",
            "# encaixe: 1 = puxa janelas e tela cheia da TV para a faixa; 0 = nao mexe",
        };
        lines.AddRange(d.Select(kv => $"{kv.Key}={kv.Value}"));
        File.WriteAllLines(FilePath, lines);
    }

    public static int Split
    {
        get => Read().TryGetValue("divisao", out var v) && int.TryParse(v, out int p) && p >= MinSplit && p <= MaxSplit ? p : 70;
        set => Write("divisao", Math.Clamp(value, MinSplit, MaxSplit).ToString());
    }

    public static StripSide Side
    {
        get => Read().TryGetValue("posicao", out var v) && Enum.TryParse<StripSide>(v, true, out var s) ? s : StripSide.Direita;
        set => Write("posicao", value.ToString().ToLowerInvariant());
    }

    /// <summary>Which piece is the real TV output; the others are virtual monitors. "faixa" (strip not split) = Faixa2.</summary>
    public static RealPart Real
    {
        get
        {
            var v = Read().TryGetValue("real", out var s) ? s.ToLowerInvariant() : "faixa";
            return v switch { "principal" => RealPart.Principal, "faixa1" => RealPart.Faixa1, _ => RealPart.Faixa2 };
        }
        set => Write("real", value switch { RealPart.Principal => "principal", RealPart.Faixa1 => "faixa1", _ => "faixa2" });
    }

    public static bool MainIsReal
    {
        get => Real == RealPart.Principal;
        set => Real = value ? RealPart.Principal : RealPart.Faixa2;
    }

    /// <summary>Strip split in two pieces (3 monitors in total).</summary>
    public static bool SplitStrip
    {
        get => Read().TryGetValue("faixa_dividida", out var v) && v == "1";
        set => Write("faixa_dividida", value ? "1" : "0");
    }

    /// <summary>Size of the strip's first piece (top for a side strip, left for a bottom strip), percent.</summary>
    public static int StripSplit
    {
        get => Read().TryGetValue("faixa_divisao", out var v) && int.TryParse(v, out int p) && p >= 10 && p <= 90 ? p : 30;
        set => Write("faixa_divisao", Math.Clamp(value, 10, 90).ToString());
    }

    /// <summary>Driver resolution list was generated for this TV size ("4096x2160"), empty if never.</summary>
    public static string DriverSizes
    {
        get => Read().TryGetValue("driver", out var v) ? v : "";
        set => Write("driver", value);
    }

    public static bool FitWindows
    {
        get => !Read().TryGetValue("encaixe", out var v) || v != "0";
        set => Write("encaixe", value ? "1" : "0");
    }

    public static bool StartWithWindows
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue("TelaDividida") != null; }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) k.SetValue("TelaDividida", $"\"{Environment.ProcessPath}\"");
            else k.DeleteValue("TelaDividida", false);
        }
    }

    public static bool IsRunning
    {
        get
        {
            try { using var m = Mutex.OpenExisting(MutexName); return true; }
            catch { return false; }
        }
    }
}
