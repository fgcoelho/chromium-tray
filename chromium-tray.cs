// Keeps a Chromium with its own profile running out of sight, for agents to drive through the browse
// extension, and brings its window to the screen from the tray.
//
// The window is parked off-screen instead of hidden: in a hidden window a new tab gets a 0x0 viewport
// and a screenshot never returns. For the same reason Chromium runs with occlusion tracking off.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

static class ChromiumTray
{
	const int Parked = -20000;
	const int ExStyle = -20;
	// WS_EX_TOOLWINDOW keeps a window out of the taskbar and Alt+Tab, and WS_EX_NOACTIVATE stops
	// Windows from picking it when the window in front closes.
	const long ParkedStyle = 0x80 | 0x08000000;

	const uint ForegroundEvent = 0x0003, MinimizeEvent = 0x0016, ShowEvent = 0x8002, MoveEvent = 0x800B;
	const int SwHide = 0, SwNormal = 1, SwMaximize = 3, SwShowNoActivate = 4, SwShow = 5, SwMinimize = 6, SwShowNA = 8;

	static readonly string Chromium = Path.Combine(
		Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Chromium\Application\chrome.exe");
	static readonly string Profile = Path.Combine(Application.StartupPath, "profile");

	static readonly Dictionary<IntPtr, WindowPlacement> placements = new Dictionary<IntPtr, WindowPlacement>();
	static readonly WinEventProc onWindowEvent = OnWindowEvent;
	static readonly List<IntPtr> hooks = new List<IntPtr>();
	static readonly Stopwatch uptime = new Stopwatch();
	static Control ui;
	static NotifyIcon tray;
	static Process browser;
	static bool shown, quitting;

	[STAThread]
	static void Main()
	{
		bool first;
		// One copy per profile. The name of a mutex takes no backslash.
		using (new Mutex(true, "chromium-tray " + Profile.Replace('\\', '/'), out first))
		{
			if (!first) return;
			SetProcessDPIAware();
			ui = new Control();
			ui.CreateControl();
			IntPtr handle = ui.Handle;

			var menu = new ContextMenuStrip();
			menu.Items.Add("Show or hide", null, delegate { Toggle(); });
			menu.Items.Add("Quit", null, delegate { Quit(); });
			tray = new NotifyIcon
			{
				Icon = File.Exists(Chromium) ? Icon.ExtractAssociatedIcon(Chromium) : SystemIcons.Application,
				Text = "Chromium for agents",
				ContextMenuStrip = menu,
				Visible = true,
			};
			tray.MouseClick += delegate(object sender, MouseEventArgs e)
			{
				if (e.Button == MouseButtons.Left) Toggle();
			};
			SystemEvents.SessionEnding += delegate { quitting = true; };
			SystemEvents.DisplaySettingsChanged += delegate { ui.BeginInvoke(new Action(Arrange)); };

			Launch();
			Application.Run();
			tray.Visible = false;
		}
	}

	static void Launch()
	{
		int running = FindRunning();
		try
		{
			browser = running != 0
				? Process.GetProcessById(running)
				: Process.Start(new ProcessStartInfo(Chromium, string.Join(" ", new[] {
					"--user-data-dir=\"" + Profile + "\"",
					"--window-position=" + Parked + "," + Parked,
					"--window-size=1280,900",
					"--disable-features=CalculateNativeWinOcclusion",
					"--disable-backgrounding-occluded-windows",
					"--hide-crash-restore-bubble",
					"--no-first-run",
					"--no-default-browser-check",
				})) { UseShellExecute = false });
		}
		catch (Exception error)
		{
			browser = null;
			tray.ShowBalloonTip(10000, "Chromium did not open", error.Message, ToolTipIcon.Error);
			return;
		}
		uptime.Restart();
		browser.EnableRaisingEvents = true;
		browser.Exited += delegate { ui.BeginInvoke(new Action(OnExit)); };
		foreach (uint name in new[] { ForegroundEvent, MinimizeEvent, ShowEvent, MoveEvent })
			hooks.Add(SetWinEventHook(name, name, IntPtr.Zero, onWindowEvent, (uint)browser.Id, 0, 0));
		Arrange();
	}

	// Chromium names a message-only window after its profile folder, and finds a running copy by it.
	static int FindRunning()
	{
		IntPtr window = FindWindowEx(new IntPtr(-3), IntPtr.Zero, "Chrome_MessageWindow", Profile);
		uint pid = 0;
		if (window != IntPtr.Zero) GetWindowThreadProcessId(window, out pid);
		return (int)pid;
	}

	static void OnExit()
	{
		foreach (IntPtr hook in hooks) UnhookWinEvent(hook);
		hooks.Clear();
		placements.Clear();
		browser = null;
		shown = false;
		if (quitting) return;
		if (uptime.ElapsedMilliseconds > 5000) Launch();
		else tray.ShowBalloonTip(10000, "Chromium closed right after it opened", "Click the icon to try again.", ToolTipIcon.Error);
	}

	static void Quit()
	{
		quitting = true;
		if (browser != null)
		{
			foreach (IntPtr window in FindWindows())
				if (!IsOwned(window)) PostMessage(window, 0x0010, IntPtr.Zero, IntPtr.Zero);
			browser.WaitForExit(5000);
		}
		Application.Exit();
	}

	static void Toggle()
	{
		shown = !shown;
		if (browser == null) Launch();
		else Arrange();
	}

	static void Arrange()
	{
		foreach (IntPtr window in FindWindows()) Place(window);
	}

	static void Place(IntPtr window)
	{
		if (shown) Unpark(window);
		else Park(window);
	}

	static void OnWindowEvent(IntPtr hook, uint name, IntPtr window, int item, int child, uint thread, uint time)
	{
		if (item != 0 || child != 0 || !IsBrowserWindow(window)) return;
		if (name == MinimizeEvent && shown) Toggle();
		// Chromium pulls a bubble back onto the screen when it lays it out.
		else if (name != MoveEvent || !shown) Place(window);
		// Chromium takes the foreground for a window it opens. Only the tray brings a window to the screen,
		// and what the user types must not go to a parked one.
		if (name == ForegroundEvent && !shown && GetForegroundWindow() == window) Conceal(window);
	}

	static void Park(IntPtr window)
	{
		if (IsParked(window)) return;
		if (IsOwned(window))
		{
			Move(window, Parked, Parked);
			return;
		}
		long style = GetWindowLongPtr(window, ExStyle).ToInt64();
		if ((style & ParkedStyle) != ParkedStyle && !IsOffScreen(window))
		{
			var placement = new WindowPlacement { Length = Marshal.SizeOf(typeof(WindowPlacement)) };
			if (GetWindowPlacement(window, ref placement)) placements[window] = placement;
		}
		Conceal(window);
	}

	static void Conceal(IntPtr window)
	{
		if (GetForegroundWindow() == window)
		{
			// Minimizing hands the foreground to the next window, and hiding does not. Windows only lets the
			// process that sent the last input do it, so send one that moves the mouse by nothing.
			mouse_event(1, 0, 0, 0, IntPtr.Zero);
			ShowWindow(window, SwMinimize);
		}
		// The taskbar notices the new style when the window is hidden and shown again.
		ShowWindow(window, SwHide);
		if (!IsOwned(window))
			SetWindowLongPtr(window, ExStyle, new IntPtr(GetWindowLongPtr(window, ExStyle).ToInt64() | ParkedStyle));
		Move(window, Parked, Parked);
		ShowWindow(window, IsIconic(window) ? SwShowNoActivate : SwShowNA);
		Move(window, Parked, Parked);
	}

	static void Unpark(IntPtr window)
	{
		if (IsOwned(window) || !IsOffScreen(window)) return;
		ShowWindow(window, SwHide);
		SetWindowLongPtr(window, ExStyle, new IntPtr(GetWindowLongPtr(window, ExStyle).ToInt64() & ~ParkedStyle));
		WindowPlacement placement;
		if (placements.TryGetValue(window, out placement))
		{
			bool maximized = placement.ShowCommand == SwMaximize || (placement.Flags & 2) != 0;
			placement.ShowCommand = maximized ? SwMaximize : SwNormal;
			SetWindowPlacement(window, ref placement);
		}
		else
		{
			Rect size;
			GetWindowRect(window, out size);
			Rectangle area = Screen.FromPoint(Cursor.Position).WorkingArea;
			Move(window,
				area.Left + Math.Max(0, (area.Width - (size.Right - size.Left)) / 2),
				area.Top + Math.Max(0, (area.Height - (size.Bottom - size.Top)) / 2));
			ShowWindow(window, SwShow);
		}
		SetForegroundWindow(window);
	}

	static bool IsParked(IntPtr window)
	{
		bool styled = (GetWindowLongPtr(window, ExStyle).ToInt64() & ParkedStyle) == ParkedStyle;
		return IsOffScreen(window) && (styled || IsOwned(window)) && !IsIconic(window);
	}

	static bool IsOffScreen(IntPtr window)
	{
		Rect rect;
		// A minimized window sits at -32000, and that is not parked.
		return GetWindowRect(window, out rect) && rect.Left < Parked / 2 && !IsIconic(window);
	}

	// A menu, a bubble or a dialog belongs to a browser window and follows it by itself.
	static bool IsOwned(IntPtr window)
	{
		return GetWindow(window, 4) != IntPtr.Zero;
	}

	static void Move(IntPtr window, int x, int y)
	{
		SetWindowPos(window, IntPtr.Zero, x, y, 0, 0, 0x0001 | 0x0004 | 0x0010);
	}

	static bool IsBrowserWindow(IntPtr window)
	{
		var name = new StringBuilder(64);
		GetClassName(window, name, name.Capacity);
		return IsWindowVisible(window) && name.ToString() == "Chrome_WidgetWin_1";
	}

	static List<IntPtr> FindWindows()
	{
		var found = new List<IntPtr>();
		if (browser == null) return found;
		EnumWindows(delegate(IntPtr window, IntPtr unused)
		{
			uint pid;
			GetWindowThreadProcessId(window, out pid);
			if (pid == browser.Id && IsBrowserWindow(window)) found.Add(window);
			return true;
		}, IntPtr.Zero);
		return found;
	}

	[StructLayout(LayoutKind.Sequential)]
	struct Rect { public int Left, Top, Right, Bottom; }

	[StructLayout(LayoutKind.Sequential)]
	struct WindowPlacement
	{
		public int Length, Flags, ShowCommand;
		public Point Minimized, Maximized;
		public Rect Normal;
	}

	delegate bool EnumWindowsProc(IntPtr window, IntPtr unused);
	delegate void WinEventProc(IntPtr hook, uint name, IntPtr window, int item, int child, uint thread, uint time);

	[DllImport("user32.dll")] static extern void mouse_event(uint flags, uint x, uint y, uint data, IntPtr extra);
	[DllImport("user32.dll")] static extern bool SetProcessDPIAware();
	[DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc each, IntPtr unused);
	[DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string title);
	[DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
	[DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr window, StringBuilder name, int size);
	[DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
	[DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
	[DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, uint relation);
	[DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out Rect rect);
	[DllImport("user32.dll")] static extern bool GetWindowPlacement(IntPtr window, ref WindowPlacement placement);
	[DllImport("user32.dll")] static extern bool SetWindowPlacement(IntPtr window, ref WindowPlacement placement);
	[DllImport("user32.dll")] static extern bool ShowWindow(IntPtr window, int command);
	[DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
	[DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
	[DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
	[DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
	[DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);
	[DllImport("user32.dll")] static extern bool PostMessage(IntPtr window, uint message, IntPtr wide, IntPtr extra);
	[DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint from, uint to, IntPtr module, WinEventProc each, uint pid, uint thread, uint flags);
	[DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
}
