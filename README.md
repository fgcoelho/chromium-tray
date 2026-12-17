# chromium-tray

A Chromium for your AI agents that stays out of your way on Windows. It runs in the background with its
own profile, and its window comes to the screen only when you click its icon in the tray.

It is made for [browse](https://github.com/anomalyco/browse), the extension that lets an agent use a real
browser. The agent opens pages, clicks and takes screenshots while you work, and nothing shows up on your
screen, in the taskbar or in Alt+Tab. When a site needs you, for a login or a captcha, you click the icon
and do it in the same window.

## Install

You need Windows on x64. It is tested on Windows 11. The script builds the program with the C# compiler
that comes with Windows, so there is no SDK to install.

```powershell
winget install Hibbiki.Chromium
git clone https://github.com/fgcoelho/chromium-tray
powershell -ExecutionPolicy Bypass -File chromium-tray\install.ps1
```

The program goes to `%LOCALAPPDATA%\chromium-tray`, starts right away, and starts again every time you
sign in.

## Connect browse

1. Click the icon in the tray to bring the window to the screen.
2. Add [browse](https://chromewebstore.google.com/detail/mfnicocicmmlkpjnaffgihfjhdgjkdjg) from the
   Chrome Web Store.
3. Run `bunx @opencode/browse install`, or `npx @opencode/browse install`, and follow its steps.
4. Sign in to the sites your agents need, then click the icon again to send the window away.

The profile starts empty, so the agents see only the accounts you sign in to here.

## Use

| You do this                         | This happens                                            |
| ----------------------------------- | ------------------------------------------------------- |
| Click the icon                      | The window comes to the screen, or goes away again      |
| Minimize the window                 | It goes away, and Chromium keeps running                |
| Close the window                    | Its tabs close, and Chromium reopens in the background  |
| Right-click the icon, choose Quit   | Chromium and the tray icon close                        |

browse has a handoff, where the agent stops and waits for you. The window does not come up by itself then.
Click the icon to see the page that is waiting.

## How it works

Hiding a window is not enough. In a hidden window, Chromium gives a new tab a viewport of 0x0, and a
screenshot never returns. So the window stays visible to Windows and is parked 20,000 pixels off the
screen. Occlusion tracking is turned off, so Chromium keeps drawing the page there.

Chromium also brings itself forward at times, such as when it opens a window. The program listens for
those window events, parks the window again and hands the focus to the window behind it.

All of it is in [`chromium-tray.cs`](chromium-tray.cs).

## Update and uninstall

To update the program, pull and run `install.ps1` again. The tabs that are open stay open.

This build of Chromium does not update itself. Run `winget upgrade Hibbiki.Chromium` from time to time.

To uninstall, choose Quit in the tray menu and run this. It deletes the profile and its logins too.

```powershell
Remove-ItemProperty HKCU:\Software\Microsoft\Windows\CurrentVersion\Run ChromiumTray
Remove-Item -Recurse $env:LOCALAPPDATA\chromium-tray
```

## Test

`test.ps1` moves the window of a throwaway copy in every way it can move and checks where it ends. It takes
the focus for about a minute, so run it when you are not using the computer.

```powershell
powershell -ExecutionPolicy Bypass -File test.ps1
```

## License

[MIT](LICENSE)
