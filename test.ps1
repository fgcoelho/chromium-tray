# Moves the window of a throwaway copy in every way it can move, and checks where it ends. The copy has its
# own folder and profile, so the installed one is left alone. Run it with the computer free: for a minute its
# window comes to the screen and takes the focus.
$ErrorActionPreference = "Stop"

Add-Type -Namespace Win -Name Api -MemberDefinition @'
[StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
public delegate bool EnumProc(System.IntPtr window, System.IntPtr unused);
[DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc each, System.IntPtr unused);
[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern System.IntPtr FindWindowEx(System.IntPtr parent, System.IntPtr after, string className, string title);
[DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(System.IntPtr window, out uint pid);
[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(System.IntPtr window, System.Text.StringBuilder name, int size);
[DllImport("user32.dll")] public static extern bool IsWindowVisible(System.IntPtr window);
[DllImport("user32.dll")] public static extern bool IsIconic(System.IntPtr window);
[DllImport("user32.dll")] public static extern System.IntPtr GetWindow(System.IntPtr window, uint relation);
[DllImport("user32.dll")] public static extern bool GetWindowRect(System.IntPtr window, out Rect rect);
[DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern System.IntPtr GetWindowLongPtr(System.IntPtr window, int index);
[DllImport("user32.dll")] public static extern bool ShowWindow(System.IntPtr window, int command);
[DllImport("user32.dll")] public static extern System.IntPtr GetForegroundWindow();
[DllImport("user32.dll")] public static extern bool SetForegroundWindow(System.IntPtr window);
[DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint x, uint y, uint data, System.IntPtr extra);
[DllImport("user32.dll")] public static extern bool PostMessage(System.IntPtr window, uint message, System.IntPtr wide, System.IntPtr extra);
'@

$chromium = "$env:LOCALAPPDATA\Chromium\Application\chrome.exe"
$folder = Join-Path (Get-Item $env:TEMP).FullName "chromium-tray-test-$PID"
$minimize = 6
$maximize = 3

function Get-TopWindow([int]$ProcessId) {
	$found = New-Object System.Collections.ArrayList
	[void][Win.Api]::EnumWindows({
		param($window, $unused)
		$owner = 0
		[void][Win.Api]::GetWindowThreadProcessId($window, [ref]$owner)
		if ($owner -eq $ProcessId) { [void]$found.Add($window) }
		$true
	}, [IntPtr]::Zero)
	$found
}

# Chromium names a message-only window after its profile folder.
function Get-BrowserId {
	$window = [Win.Api]::FindWindowEx([IntPtr](-3), [IntPtr]::Zero, "Chrome_MessageWindow", "$folder\profile")
	$owner = 0
	[void][Win.Api]::GetWindowThreadProcessId($window, [ref]$owner)
	$owner
}

function Get-BrowserWindow {
	$browser = Get-BrowserId
	if (-not $browser) { return }
	foreach ($window in Get-TopWindow $browser) {
		$name = New-Object System.Text.StringBuilder 64
		[void][Win.Api]::GetClassName($window, $name, 64)
		$isOwned = [Win.Api]::GetWindow($window, 4) -ne [IntPtr]::Zero
		if ($name.ToString() -eq "Chrome_WidgetWin_1" -and [Win.Api]::IsWindowVisible($window) -and -not $isOwned) { $window }
	}
}

function Get-State($Window) {
	if ([Win.Api]::IsIconic($Window)) { return "minimized" }
	$rect = New-Object Win.Api+Rect
	[void][Win.Api]::GetWindowRect($Window, [ref]$rect)
	$isInTaskbar = ([Win.Api]::GetWindowLongPtr($Window, -20).ToInt64() -band 0x80) -eq 0
	if ($rect.Left -lt -10000 -and -not $isInTaskbar) { return "parked" }
	if ($rect.Left -gt -10000 -and $isInTaskbar) { return "shown" }
	"at $($rect.Left),$($rect.Top) with taskbar button $isInTaskbar"
}

# The state has to hold for a second, because Chromium moves a window a few times as it opens.
function Assert-State([string]$Step, [int]$Count, [string]$Expected) {
	$deadline = (Get-Date).AddSeconds(20)
	$held = 0
	while ($held -lt 5) {
		Start-Sleep -Milliseconds 200
		$states = @(Get-BrowserWindow | ForEach-Object { Get-State $_ })
		$isRight = $states.Count -eq $Count -and -not ($states | Where-Object { $_ -ne $Expected })
		if ($isRight) { $held++ } else { $held = 0 }
		if ((Get-Date) -gt $deadline) { throw "$Step. Expected $Count $Expected, got: $($states -join '; ')" }
	}
	if ($Expected -eq "parked" -and [Win.Api]::GetForegroundWindow() -in @(Get-BrowserWindow)) {
		throw "$Step. The window is parked and still has the foreground."
	}
	"ok  $Step"
}

# Windows lets the process that sent the last input take the foreground. This input moves nothing.
function Set-Foreground($Window) {
	foreach ($attempt in 1..10) {
		[Win.Api]::mouse_event(1, 0, 0, 0, [IntPtr]::Zero)
		if ([Win.Api]::SetForegroundWindow($Window)) { return }
		Start-Sleep -Milliseconds 100
	}
	throw "Windows did not give the foreground to the window."
}

# Posts what the taskbar sends to the icon on a left click: button down, then up.
function Invoke-TrayClick {
	foreach ($window in Get-TopWindow $tray.Id) {
		foreach ($button in 0x201, 0x202) { [void][Win.Api]::PostMessage($window, 0x800, [IntPtr]1, [IntPtr]$button) }
	}
}

& "$PSScriptRoot\build.ps1"
New-Item -ItemType Directory $folder | Out-Null
Copy-Item "$PSScriptRoot\chromium-tray.exe" $folder
$tray = Start-Process "$folder\chromium-tray.exe" -PassThru

try {
	Assert-State "starts parked" 1 parked
	$window = Get-BrowserWindow

	Invoke-TrayClick
	Assert-State "a click on the icon shows it" 1 shown
	Set-Foreground $window
	Invoke-TrayClick
	Assert-State "a second click parks it" 1 parked

	foreach ($time in 1..3) {
		Set-Foreground $window
		Assert-State "given the foreground while parked, it stays parked ($time)" 1 parked
	}

	[void][Win.Api]::ShowWindow($window, $minimize)
	Assert-State "minimized while parked, it is parked again" 1 parked

	Invoke-TrayClick
	Assert-State "the icon still shows it" 1 shown
	Set-Foreground $window
	[void][Win.Api]::ShowWindow($window, $minimize)
	Assert-State "minimized while shown, it is parked" 1 parked

	Invoke-TrayClick
	Assert-State "the icon shows it once more" 1 shown
	Set-Foreground $window
	[void][Win.Api]::ShowWindow($window, $maximize)
	[void][Win.Api]::ShowWindow($window, $minimize)
	Assert-State "maximized and then minimized, it is parked" 1 parked

	& $chromium "--user-data-dir=$folder\profile" --new-window about:blank
	Assert-State "a window opened while parked stays parked" 2 parked

	$before = Get-BrowserId
	foreach ($open in Get-BrowserWindow) { [void][Win.Api]::PostMessage($open, 0x10, [IntPtr]::Zero, [IntPtr]::Zero) }
	$deadline = (Get-Date).AddSeconds(20)
	while ((Get-BrowserId) -in 0, $before) {
		if ((Get-Date) -gt $deadline) { throw "Chromium did not open again after its windows were closed." }
		Start-Sleep -Milliseconds 200
	}
	Assert-State "closed, it opens again parked" 1 parked

	$before = Get-BrowserId
	Stop-Process $tray.Id -Force
	$tray.WaitForExit()
	$tray = Start-Process "$folder\chromium-tray.exe" -PassThru
	Start-Sleep 1
	Invoke-TrayClick
	Assert-State "a restarted tray controls the Chromium that was open" 1 shown
	if ((Get-BrowserId) -ne $before) { throw "The restarted tray opened another Chromium." }
}
finally {
	Stop-Process $tray.Id -Force -ErrorAction SilentlyContinue
	$browser = Get-BrowserId
	if ($browser) { Stop-Process $browser -Force }
	foreach ($attempt in 1..20) {
		Start-Sleep -Milliseconds 500
		Remove-Item $folder -Recurse -Force -ErrorAction SilentlyContinue
		if (-not (Test-Path $folder)) { break }
	}
}
