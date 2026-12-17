# Builds chromium-tray, starts it, and has it start at sign-in. Run it again to update: the Chromium that
# is open keeps its tabs, and the new copy picks it up.
$ErrorActionPreference = "Stop"

$folder = "$env:LOCALAPPDATA\chromium-tray"
$exe = "$folder\chromium-tray.exe"

if (-not (Test-Path "$env:LOCALAPPDATA\Chromium\Application\chrome.exe")) {
	throw "Chromium is not installed. Run: winget install Hibbiki.Chromium"
}

& "$PSScriptRoot\build.ps1"

$running = Get-Process chromium-tray -ErrorAction SilentlyContinue | Where-Object Path -eq $exe
if ($running) {
	$running | Stop-Process -Force
	$running | Wait-Process
}

New-Item -ItemType Directory -Force $folder | Out-Null
Copy-Item "$PSScriptRoot\chromium-tray.exe" $exe
Set-ItemProperty "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run" ChromiumTray "`"$exe`""
Start-Process $exe
"chromium-tray is running. Look for its icon in the tray."
