# Draws the settings window into docs\settings-*.png, without showing it. Run build.cmd first, then:
#   powershell -File docs\screenshots.ps1
# Needs Windows PowerShell (not pwsh), which runs on the same .NET Framework as Lupa.
param([string]$OutputFolder = $PSScriptRoot, [int]$Dpi = 144)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$lupa = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Join-Path $PSScriptRoot '..\Lupa.exe')))
$private = [Reflection.BindingFlags]'NonPublic, Instance'

foreach ($name in 'dark', 'light') {
    $lupa.GetType('Theme').GetField('DarkOverride').SetValue($null, [bool]($name -eq 'dark'))
    $settings = [Activator]::CreateInstance($lupa.GetType('Settings'))
    $settings.GetType().GetField("SmoothZoom").SetValue($settings, $true)
    $window = [Activator]::CreateInstance($lupa.GetType('SettingsWindow'), @($settings, [Drawing.SystemIcons]::Application))
    # Creating the window lays it out for the real screen, so do that before asking for another DPI.
    $window.CreateControl()
    $null = $window.Handle
    $window.GetType().GetMethod('Build', $private).Invoke($window, @($Dpi)) | Out-Null

    $image = New-Object Drawing.Bitmap $window.ClientSize.Width, $window.ClientSize.Height
    $canvas = [Drawing.Graphics]::FromImage($image)
    $canvas.Clear($window.BackColor)
    # A hidden window doesn't draw what's in it, so draw each control separately.
    function Add-Controls($parent, $x, $y) {
        foreach ($control in $parent.Controls) {
            $left = $x + $control.Left; $top = $y + $control.Top
            if ($control.Controls.Count) { Add-Controls $control $left $top; continue }
            $part = New-Object Drawing.Bitmap $control.Width, $control.Height
            $control.DrawToBitmap($part, (New-Object Drawing.Rectangle 0, 0, $control.Width, $control.Height))
            $canvas.DrawImage($part, $left, $top, $control.Width, $control.Height)
            $part.Dispose()
        }
    }
    Add-Controls $window 0 0
    $canvas.Dispose()
    $image.Save((Join-Path $OutputFolder "settings-$name.png"))
    $window.Dispose()
}
