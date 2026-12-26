# Installs Lupa from dist\, starts it, and uninstalls it while it's running.
# Meant for CI: on your own PC it would replace and then remove the Lupa you use.
$ErrorActionPreference = 'Stop'

function Assert($condition, $message) {
    if (-not $condition) { throw "Failed: $message" }
    Write-Host "ok: $message"
}

$version = (Get-Item target\release\lupa.exe).VersionInfo.FileVersionRaw
$folder = Join-Path $env:LOCALAPPDATA 'Programs\Lupa'
$settings = Join-Path $env:APPDATA 'Lupa'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'

$setup = Start-Process "dist\LupaSetup-$version.exe" '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' -Wait -PassThru
Assert ($setup.ExitCode -eq 0) "version $version installs"
Assert (Test-Path "$folder\Lupa.exe") 'the app is in place'
Assert ((Get-ItemProperty $runKey).Lupa -like '*Lupa.exe*--startup') 'it starts with Windows'

$app = Start-Process "$folder\Lupa.exe" '--startup' -PassThru
Start-Sleep 5
Assert (-not $app.HasExited) 'the app keeps running'
New-Item -ItemType Directory -Force $settings | Out-Null
Set-Content (Join-Path $settings 'Lupa.ini') 'start_zoom = 3'

# The uninstaller copies itself elsewhere and returns early, so wait for the result instead.
Start-Process "$folder\unins000.exe" '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' -Wait
for ($i = 0; $i -lt 30 -and ((Test-Path "$folder\Lupa.exe") -or (Test-Path $settings)); $i++) { Start-Sleep 1 }
Assert $app.HasExited 'uninstalling closes the app'
Assert (-not (Test-Path "$folder\Lupa.exe")) 'the app is gone'
Assert (-not (Test-Path $settings)) 'its settings are gone'
Assert (-not (Get-ItemProperty $runKey).PSObject.Properties['Lupa']) 'it no longer starts with Windows'
