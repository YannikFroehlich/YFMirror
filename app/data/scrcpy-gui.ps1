# Minimal device picker for scrcpy.
# Polls "adb devices" every 2 seconds and lists connected devices.
# Double-click a device (or press Start) to mirror it.

param([switch]$Hidden)

# Started from a visible console: restart without it, so only the device list window remains
if (-not $Hidden) {
    Start-Process powershell -WindowStyle Hidden -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-WindowStyle', 'Hidden', '-File', "`"$PSCommandPath`"", '-Hidden'
    exit
}

Add-Type -AssemblyName System.Windows.Forms
[Windows.Forms.Application]::EnableVisualStyles()

function Find-Tool($name) {
    $local = Join-Path $PSScriptRoot "$name.exe"
    if (Test-Path $local) { $local } else { $name }
}
$adb = Find-Tool adb
$scrcpy = Find-Tool scrcpy

$form = New-Object Windows.Forms.Form
$form.Text = 'scrcpy'
$form.ClientSize = '360,280'
$form.StartPosition = 'CenterScreen'
$form.Font = New-Object Drawing.Font('Segoe UI', 10)

$list = New-Object Windows.Forms.ListBox
$list.Dock = 'Fill'
$list.IntegralHeight = $false

$button = New-Object Windows.Forms.Button
$button.Text = 'Start'
$button.Dock = 'Bottom'
$button.Height = 40

$status = New-Object Windows.Forms.Label
$status.Dock = 'Top'
$status.Height = 28
$status.TextAlign = 'MiddleLeft'

# The Fill control must come first so the docked bars keep their space
$form.Controls.AddRange(@($list, $button, $status))

$script:devices = @()

function Update-Devices {
    $devices = @()
    foreach ($line in & $adb devices -l 2>$null) {
        if ($line -match '^(\S+)\s+(device|unauthorized|authorizing|offline)\b(.*)$') {
            $serial = $Matches[1]; $state = $Matches[2]; $rest = $Matches[3]
            $name = if ($rest -match 'model:(\S+)') { $Matches[1] -replace '_', ' ' } else { $serial }
            if ($state -ne 'device') { $name += " ($state)" }
            $devices += @{ Serial = $serial; State = $state; Label = "$name  [$serial]" }
        }
    }

    $labels = @($devices | ForEach-Object { $_.Label })
    if (($labels -join "`n") -ne (@($list.Items) -join "`n")) {
        $selected = if ($list.SelectedIndex -ge 0) { $script:devices[$list.SelectedIndex].Serial }
        $script:devices = $devices
        $list.Items.Clear()
        $list.Items.AddRange([object[]]$labels)
        $i = [array]::IndexOf(@($devices | ForEach-Object { $_.Serial }), $selected)
        if ($i -lt 0 -and $devices.Count -eq 1) { $i = 0 }
        $list.SelectedIndex = $i
    }

    $status.Text = if ($devices.Count) {
        "$($devices.Count) device(s) found - double-click to start"
    } else {
        'Searching... connect a phone with USB debugging enabled'
    }
}

function Start-Mirror {
    if ($list.SelectedIndex -lt 0) { return }
    $device = $script:devices[$list.SelectedIndex]
    if ($device.State -ne 'device') {
        $status.Text = "Device is $($device.State) - accept the prompt on the phone"
        return
    }
    # ponytail: scrcpy runs without console, so its errors are not shown; use scrcpy.exe directly to debug
    Start-Process $scrcpy -ArgumentList '-s', $device.Serial -WorkingDirectory $PSScriptRoot -WindowStyle Hidden
}

$timer = New-Object Windows.Forms.Timer
$timer.Interval = 2000
$timer.Add_Tick({ Update-Devices })
$form.Add_Shown({ Update-Devices; $timer.Start() })
$list.Add_DoubleClick({ Start-Mirror })
$button.Add_Click({ Start-Mirror })

[void]$form.ShowDialog()
