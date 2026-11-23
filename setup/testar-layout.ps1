# Uso: testar-layout.ps1 -Posicao esquerda -Divisao 72 -Real faixa
# Religa o app com a configuracao pedida, mostra a geometria, testa o mouse atravessando e tira print da TV.
param([string]$Posicao = 'direita', [int]$Divisao = 70, [string]$Real = 'faixa', [string]$Print = '')
$exe = Join-Path (Split-Path $PSScriptRoot) 'app\TelaDividida.exe'
$log = "$env:LOCALAPPDATA\TelaDividida\log.txt"
$cfg = "$env:LOCALAPPDATA\TelaDividida\config.txt"
function SetCfg($k, $v) { $c = Get-Content $cfg | Where-Object { $_ -notmatch "^$k=" }; $c += "$k=$v"; Set-Content $cfg $c }

& $exe --stop | Out-Null
Start-Sleep 1
SetCfg 'posicao' $Posicao; SetCfg 'divisao' $Divisao; SetCfg 'real' $Real
Start-Process $exe
Start-Sleep 9
$geo = Get-Content $log | Select-String 'geometry|apply failed|attempt' | Select-Object -Last 1
$geo.Line

Add-Type -AssemblyName System.Drawing
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class TL {
 [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr v);
 [DllImport("user32.dll")] public static extern bool SetCursorPos(int x,int y);
 [DllImport("user32.dll")] public static extern bool GetCursorPos(out P p);
 [StructLayout(LayoutKind.Sequential)] public struct P { public int X, Y; }
 [StructLayout(LayoutKind.Sequential)] struct MI { public int dx, dy, data, flags, time; public IntPtr extra; }
 [StructLayout(LayoutKind.Sequential)] struct IN { public int type; public MI mi; }
 [DllImport("user32.dll")] static extern uint SendInput(uint n, IN[] i, int size);
 public static void Move(int dx,int dy){ var a=new IN[1]; a[0].type=0; a[0].mi.dx=dx; a[0].mi.dy=dy; a[0].mi.flags=1; SendInput(1,a,Marshal.SizeOf(typeof(IN))); }
}
'@
[TL]::SetThreadDpiAwarenessContext([IntPtr]-4) | Out-Null
if ($geo.Line -match 'virtual=\((-?\d+),(-?\d+)\)-\((-?\d+),(-?\d+)\).*tv=\((-?\d+),(-?\d+)\)-\((-?\d+),(-?\d+)\).*real=\((-?\d+),(-?\d+)\)-\((-?\d+),(-?\d+)\)') {
    $v = @([int]$Matches[1], [int]$Matches[2], [int]$Matches[3], [int]$Matches[4])
    $tv = @([int]$Matches[5], [int]$Matches[6], [int]$Matches[7], [int]$Matches[8])
    $r = @([int]$Matches[9], [int]$Matches[10], [int]$Matches[11], [int]$Matches[12])
    $orig = New-Object TL+P; [TL]::GetCursorPos([ref]$orig) | Out-Null
    function Pos { $p = New-Object TL+P; [TL]::GetCursorPos([ref]$p) | Out-Null; "$($p.X),$($p.Y)" }
    # start 3px inside the virtual monitor, at the edge it shares with the TV, then push across
    $vertical = $Posicao -eq 'baixo'
    if ($vertical) { $sx = [int](($v[0] + $v[2]) / 2); if ($v[3] -eq $tv[1]) { $sy = $v[3] - 3; $d = @(0, 1) } else { $sy = $v[1] + 2; $d = @(0, -1) } }
    else { $sy = 1000; if ($v[2] -eq $tv[0]) { $sx = $v[2] - 3; $d = @(1, 0) } else { $sx = $v[0] + 2; $d = @(-1, 0) } }
    [TL]::SetCursorPos($sx, $sy) | Out-Null; Start-Sleep -m 80
    $a = Pos
    1..3 | ForEach-Object { [TL]::Move(10 * $d[0], 10 * $d[1]); Start-Sleep -m 30 }; Start-Sleep -m 80
    $b = Pos
    1..6 | ForEach-Object { [TL]::Move(-10 * $d[0], -10 * $d[1]); Start-Sleep -m 30 }; Start-Sleep -m 80
    $c = Pos
    [TL]::SetCursorPos($orig.X, $orig.Y) | Out-Null
    "mouse: inicio no virtual $a -> empurrando para a TV $b (real: $($r -join ',')) -> voltando $c (virtual: $($v -join ','))"

    if ($Print) {
        $bmp = New-Object System.Drawing.Bitmap ($tv[2] - $tv[0]), ($tv[3] - $tv[1])
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.CopyFromScreen($tv[0], $tv[1], 0, 0, $bmp.Size)
        $s = New-Object System.Drawing.Bitmap $bmp, 1024, 540
        $s.Save($Print)
        "print: $Print"
    }
}
