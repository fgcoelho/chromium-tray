# Builds chromium-tray.exe next to this script, with the C# compiler that comes with Windows.
$ErrorActionPreference = "Stop"

$compiler = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& $compiler /nologo /target:winexe "/out:$PSScriptRoot\chromium-tray.exe" `
	/r:System.Windows.Forms.dll /r:System.Drawing.dll "$PSScriptRoot\chromium-tray.cs"
if ($LASTEXITCODE -ne 0) { throw "The build failed." }
