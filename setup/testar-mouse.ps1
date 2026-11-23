# Testa o mouse atravessando cada fronteira entre pecas vizinhas (le a geometria do log do app).
$log = "$env:LOCALAPPDATA\TelaDividida\log.txt"
$line = (Get-Content $log | Select-String 'geometry side=' | Select-Object -Last 1).Line
$tiles = @()
foreach ($m in [regex]::Matches($line, '(\w+)\*? vis=\((-?\d+),(-?\d+)\)-\((-?\d+),(-?\d+)\) \S+ desk=\((-?\d+),(-?\d+)\)-\((-?\d+),(-?\d+)\)')) {
    $g = $m.Groups
    $tiles += [pscustomobject]@{ Name = $g[1].Value
        VL = [int]$g[2].Value; VT = [int]$g[3].Value; VR = [int]$g[4].Value; VB = [int]$g[5].Value
        DL = [int]$g[6].Value; DT = [int]$g[7].Value; DR = [int]$g[8].Value; DB = [int]$g[9].Value }
}
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class TM {
 [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr v);
 [DllImport("user32.dll")] public static extern bool SetCursorPos(int x,int y);
 [DllImport("user32.dll")] public static extern bool GetCursorPos(out P p);
 [DllImport("user32.dll")] public static extern int SystemParametersInfo(int a, int b, int[] c, int d);
 [StructLayout(LayoutKind.Sequential)] public struct P { public int X, Y; }
 [StructLayout(LayoutKind.Sequential)] struct MI { public int dx, dy, data, flags, time; public IntPtr extra; }
 [StructLayout(LayoutKind.Sequential)] struct IN { public int type; public MI mi; }
 [DllImport("user32.dll")] static extern uint SendInput(uint n, IN[] i, int size);
 public static void Move(int dx,int dy){ var a=new IN[1]; a[0].type=0; a[0].mi.dx=dx; a[0].mi.dy=dy; a[0].mi.flags=1; SendInput(1,a,Marshal.SizeOf(typeof(IN))); }
}
'@
[TM]::SetThreadDpiAwarenessContext([IntPtr]-4) | Out-Null
function InTile($t, $x, $y) { $x -ge $t.DL -and $x -lt $t.DR -and $y -ge $t.DT -and $y -lt $t.DB }
function Pos { $p = New-Object TM+P; [TM]::GetCursorPos([ref]$p) | Out-Null; $p }
$orig = Pos
$fails = 0
foreach ($a in $tiles) { foreach ($b in $tiles) {
    if ($a -eq $b) { continue }
    # visual neighbours: shared vertical or horizontal edge with overlap
    $dir = $null
    $ovY = [Math]::Min($a.VB, $b.VB) - [Math]::Max($a.VT, $b.VT); $ovX = [Math]::Min($a.VR, $b.VR) - [Math]::Max($a.VL, $b.VL)
    if ($a.VR -eq $b.VL -and $ovY -gt 0) { $dir = @(1, 0); $vx = $a.VR - 3; $vy = [Math]::Max($a.VT, $b.VT) + [int]($ovY / 2) }
    elseif ($a.VL -eq $b.VR -and $ovY -gt 0) { $dir = @(-1, 0); $vx = $a.VL + 2; $vy = [Math]::Max($a.VT, $b.VT) + [int]($ovY / 2) }
    elseif ($a.VB -eq $b.VT -and $ovX -gt 0) { $dir = @(0, 1); $vy = $a.VB - 3; $vx = [Math]::Max($a.VL, $b.VL) + [int]($ovX / 2) }
    elseif ($a.VT -eq $b.VB -and $ovX -gt 0) { $dir = @(0, -1); $vy = $a.VT + 2; $vx = [Math]::Max($a.VL, $b.VL) + [int]($ovX / 2) }
    if (-not $dir) { continue }
    $sx = $a.DL + $vx - $a.VL; $sy = $a.DT + $vy - $a.VT
    [TM]::SetCursorPos($sx, $sy) | Out-Null; Start-Sleep -m 60
    1..3 | ForEach-Object { [TM]::Move(8 * $dir[0], 8 * $dir[1]); Start-Sleep -m 30 }
    Start-Sleep -m 60
    $p = Pos
    $ok = InTile $b $p.X $p.Y
    if (-not $ok) { $fails++ }
    "{0,-10} -> {1,-10} {2}  (cursor {3},{4})" -f $a.Name, $b.Name, $(if ($ok) { 'OK' } else { 'FALHOU' }), $p.X, $p.Y
} }
[TM]::SetCursorPos($orig.X, $orig.Y) | Out-Null
"falhas: $fails"
