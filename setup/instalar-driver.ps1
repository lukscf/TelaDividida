# Roda como administrador: instala o Virtual Display Driver e configura o monitor de 3280x2160.
$ErrorActionPreference = 'Continue'
$log = Join-Path $PSScriptRoot 'install.log'
Start-Transcript -Path $log -Force | Out-Null

# pacote baixado por: winget install VirtualDrivers.Virtual-Display-Driver
$pkg = (Get-ChildItem "$env:LOCALAPPDATA\Microsoft\WinGet\Packages" -Directory -Filter 'VirtualDrivers.Virtual-Display-Driver*' -EA SilentlyContinue | Select-Object -First 1).FullName
if (-not $pkg) { throw 'Pacote do Virtual Display Driver nao encontrado. Rode antes: winget install VirtualDrivers.Virtual-Display-Driver' }
$cfgDir = 'C:\VirtualDisplayDriver'
New-Item -ItemType Directory -Force $cfgDir | Out-Null

$xml = @'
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
        <resolution><width>2456</width><height>2160</height><refresh_rate>60</refresh_rate></resolution>
        <resolution><width>2664</width><height>2160</height><refresh_rate>60</refresh_rate></resolution>
        <resolution><width>2864</width><height>2160</height><refresh_rate>60</refresh_rate></resolution>
        <resolution><width>3072</width><height>2160</height><refresh_rate>60</refresh_rate></resolution>
        <resolution><width>3280</width><height>2160</height><refresh_rate>60</refresh_rate></resolution>
        <resolution>
            <width>1920</width>
            <height>1080</height>
            <refresh_rate>60</refresh_rate>
        </resolution>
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
'@
Set-Content -Path (Join-Path $cfgDir 'vdd_settings.xml') -Value $xml -Encoding UTF8
Copy-Item (Join-Path $cfgDir 'vdd_settings.xml') (Join-Path $pkg 'SignedDrivers\x86\VDD\vdd_settings.xml') -Force

$existing = Get-PnpDevice -PresentOnly -EA SilentlyContinue | Where-Object { $_.HardwareID -contains 'Root\MttVDD' }
if ($existing) {
    "Driver ja instalado: $($existing.InstanceId) - reiniciando o dispositivo"
    pnputil /restart-device "$($existing.InstanceId)"
} else {
    & (Join-Path $pkg 'Dependencies\devcon.exe') install (Join-Path $pkg 'SignedDrivers\x86\VDD\MttVDD.inf') 'Root\MttVDD'
    "devcon exit: $LASTEXITCODE"
}
Start-Sleep -Seconds 3
Get-PnpDevice -PresentOnly | Where-Object { $_.HardwareID -contains 'Root\MttVDD' } | Format-List FriendlyName, Status, InstanceId
Stop-Transcript | Out-Null
