# Roda como admin: testa listas de resolucoes no Virtual Display Driver e mantem a maior que funciona.
$ErrorActionPreference = 'Continue'
$out = Join-Path $PSScriptRoot 'teste-resolucoes.log'
"inicio $(Get-Date)" | Set-Content $out
$W = 4096; $H = 2160
function R8($v) { [int]([Math]::Round($v / 8.0)) * 8 }

$main = New-Object System.Collections.Generic.List[string]
$strip = New-Object System.Collections.Generic.List[string]
for ($p = 50; $p -le 90; $p++) {
    $mw = R8 ($W * $p / 100); $mh = R8 ($H * $p / 100)
    $main.Add("$mw x $H"); $main.Add("$W x $mh")
    $strip.Add("$($W - $mw) x $H"); $strip.Add("$W x $($H - $mh)")
}
$main = $main | Select-Object -Unique
$stripOk = $strip | Select-Object -Unique | Where-Object { $a = $_ -split ' x '; [int]$a[0] -ge 720 -and [int]$a[1] -ge 720 }
$stripAll = $strip | Select-Object -Unique

$side = @($main | Where-Object { $_ -like "* x $H" })
$stacked = @($main | Where-Object { $_ -like "$W x *" })
$candidates = [ordered]@{
    'empilhado-41'          = $stacked
    'lado-41+empilhado-19'  = $side + @($stacked | Select-Object -First 19)
    'lado-41+faixa-lado-33' = $side + @($stripOk | Where-Object { $_ -like "* x $H" })
    'lado-41+empilhado-9'   = $side + @($stacked | Select-Object -First 9)
}
$results = @{}

function Write-Xml($list) {
    $res = ($list | ForEach-Object { $a = $_ -split ' x '; "        <resolution><width>$($a[0])</width><height>$($a[1])</height><refresh_rate>60</refresh_rate></resolution>" }) -join "`r`n"
    $xml = @"
<?xml version='1.0' encoding='utf-8'?>
<vdd_settings>
    <monitors>
        <count>1</count>
    </monitors>
    <gpu>
        <friendlyname>NVIDIA GeForce RTX 4070</friendlyname>
    </gpu>
    <global>
        <g_refresh_rate>60</g_refresh_rate>
    </global>
    <resolutions>
$res
        <resolution><width>1920</width><height>1080</height><refresh_rate>60</refresh_rate></resolution>
    </resolutions>
    <options>
        <CustomEdid>false</CustomEdid>
        <PreventSpoof>false</PreventSpoof>
        <EdidCeaOverride>false</EdidCeaOverride>
        <HardwareCursor>true</HardwareCursor>
        <SDR10bit>false</SDR10bit>
        <HDRPlus>false</HDRPlus>
        <logging>false</logging>
        <debuglogging>false</debuglogging>
    </options>
</vdd_settings>
"@
    [IO.File]::WriteAllText('C:\VirtualDisplayDriver\vdd_settings.xml', $xml, (New-Object Text.UTF8Encoding $false))
}

function Restart-Vdd {
    Get-PnpDevice -PresentOnly | Where-Object { $_.HardwareID -contains 'Root\MttVDD' } | ForEach-Object { pnputil /restart-device $_.InstanceId | Out-Null }
    Start-Sleep -Seconds 6
}

function Monitor-Up { [bool](Get-PnpDevice -Class Monitor -PresentOnly -EA SilentlyContinue | Where-Object { $_.InstanceId -like 'DISPLAY\MTT*' }) }

$winner = $null
foreach ($name in $candidates.Keys) {
    $list = $candidates[$name]
    Write-Xml $list
    Restart-Vdd
    $ok = Monitor-Up
    "$name ($($list.Count) resolucoes): $(if ($ok) { 'OK' } else { 'FALHOU' })" | Add-Content $out
    $results[$name] = $ok
}
$winner = ($candidates.Keys | Where-Object { $results[$_] } | Sort-Object { -$candidates[$_].Count } | Select-Object -First 1)
if ($winner) { Write-Xml $candidates[$winner]; Restart-Vdd }
else { Write-Xml $side; Restart-Vdd; "voltou para lado-41: $(if (Monitor-Up) { 'OK' } else { 'FALHOU' })" | Add-Content $out }
"vencedor: $winner" | Add-Content $out
"fim $(Get-Date)" | Add-Content $out
