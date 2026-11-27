using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace InputGhost
{
    public class InputGhostContext : ApplicationContext
    {
        private const int HOTKEY_ID = 1;
        private int currentModifiers;
        private int currentKey;

        private AppConfig appConfig = new AppConfig();
        private IntPtr previousForegroundWindow = IntPtr.Zero;
        private Thread? monitorThread;
        private Thread? profileWatcherThread;
        private bool keepRunning = true;
        private string lastFocusState = "";
        // The only pause mechanism: menu events and the monitor use the same gate.
        private readonly object trayMonitorGate = new object();
        private volatile bool trayMenuOpen;
        private readonly InputDirectorPipeClient focusPipe = new InputDirectorPipeClient();


        private volatile bool cachedAutoOverlay = false;

        // Protection is selected once on LOCAL -> REMOTE and kept
        // unchanged until the matching REMOTE -> LOCAL transition.
        private volatile bool remoteSessionUsesOverlay = false;

        private string cachedForegroundExecutable = "";
        private volatile IntPtr lastSwitchedForegroundWindow = IntPtr.Zero;
        private string lastSwitchedExecutable = "";
        private readonly object profileLock = new object();
        private bool isEnabled = true;
        private bool hasReturnedToLocal = true;

        private Icon iconNormal = null!;
        private Icon iconDisabled = null!;
        private Icon iconOverlay = null!;
        private HiddenNativeWindow? hiddenWindow;
        private NotifyIcon notifyIcon = null!;
        private ContextMenuStrip contextMenuStrip = null!;
        private ToolStripMenuItem enabledMenuItem = null!;
        private ToolStripMenuItem detectedAppMenuItem = null!;
        private ToolStripMenuItem overlayProfileMenuItem = null!;

        private const int KEYEVENTF_KEYDOWN = 0x0000;
        private const int KEYEVENTF_KEYUP = 0x0002;
        private const byte VK_F18 = 0x81;

        // Debounce per hotkey (ms)
        private const int HOTKEY_DEBOUNCE_MS = 200;
        private DateTime lastHotkeyTime = DateTime.MinValue;

        #region WinAPI

        [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hWnd, int id, int fsModifiers, int vk);
        [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
        [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll", SetLastError = true)] private static extern void keybd_event(byte bVk, byte bScan, int dwFlags, int dwExtraInfo);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);

        #endregion

        public InputGhostContext()
        {
            InitializeContext();
            LoadSettings();
            ApplyConfig();
            RegisterHotkey();
            StartMonitorThread();
            StartProfileWatcherThread();
        }

        private void InitializeContext()
        {
            iconNormal = Properties.Resources.InputGhost;
            iconDisabled = Properties.Resources.InputGhostDisabled;
            iconOverlay = Properties.Resources.InputGhostOverlay;

            notifyIcon = new NotifyIcon
            {
                Icon = iconNormal,
                Visible = true,
                Text = "InputGhost"
            };

            contextMenuStrip = new ContextMenuStrip();

            enabledMenuItem = new ToolStripMenuItem("Disable");
            enabledMenuItem.Click += abilitaDisabilitaToolStripMenuItem_Click;
            contextMenuStrip.Items.Add(enabledMenuItem);

            detectedAppMenuItem = new ToolStripMenuItem("No application detected")
            {
                Enabled = false
            };
            contextMenuStrip.Items.Add(detectedAppMenuItem);

            overlayProfileMenuItem = new ToolStripMenuItem("Use Steam Overlay for this application")
            {
                CheckOnClick = false,
                Enabled = false
            };
            overlayProfileMenuItem.Click += overlayProfileMenuItem_Click;
            contextMenuStrip.Items.Add(overlayProfileMenuItem);

            contextMenuStrip.Items.Add("-");
            contextMenuStrip.Items.Add("Settings", null, configuraToolStripMenuItem_Click);
            contextMenuStrip.Items.Add("-");
            contextMenuStrip.Items.Add("Exit", null, esciToolStripMenuItem_Click);

            // Let NotifyIcon / WinForms own tray-menu activation so Windows
            // handles placement and dismissal using native tray behavior.
            contextMenuStrip.Opening += contextMenuStrip_Opening;
            contextMenuStrip.Closed += contextMenuStrip_Closed;
            notifyIcon.ContextMenuStrip = contextMenuStrip;
        }

        #region Monitoraggio InputDirector

        private void StartMonitorThread()
        {
            monitorThread = new Thread(() =>
            {
                while (keepRunning)
                {
                    try
                    {
                        // Non interrogare Input Director quando InputGhost e' disabilitato.
                        if (!isEnabled || trayMenuOpen)
                        {
                            Thread.Sleep(200);
                            continue;
                        }

                        string state = QueryFocusLocation();

                        lock (trayMonitorGate)
                        {
                            if (!trayMenuOpen && state != lastFocusState)
                            {
                            Debug.WriteLine($"[DEBUG] Cambio stato: {lastFocusState} → {state}");

                            bool isLocal = string.Equals(state, "LOCAL", StringComparison.OrdinalIgnoreCase);
                            bool wasLocal = string.Equals(lastFocusState, "LOCAL", StringComparison.OrdinalIgnoreCase);

                            // Select the protection only when leaving LOCAL.
                            // Do not let Steam Overlay / Explorer / tray focus changes alter
                            // the strategy halfway through the REMOTE session.
                            if (wasLocal && !isLocal)
                            {
                                // Foreground is the default. Overlay is used only when
                                // the current executable has an explicit Overlay profile.
                                remoteSessionUsesOverlay = cachedAutoOverlay;

                                if (remoteSessionUsesOverlay)
                                {
                                    // Capture the actual game HWND BEFORE F18 opens Steam Overlay.
                                    // Resolution to executable is done later by the background watcher.
                                    lastSwitchedForegroundWindow = GetForegroundWindow();
                                    SimulateF18();
                                }
                                else
                                {
                                    // BEGIN V1 FOREGROUND CORE - intentionally unchanged
                                    if (hasReturnedToLocal)
                                    {
                                        previousForegroundWindow = GetForegroundWindow();

                                        // Remember the same HWND without resolving it here.
                                        lastSwitchedForegroundWindow = previousForegroundWindow;

                                        hasReturnedToLocal = false;
                                    }

                                    EnsureHiddenFocusWindowExists();
                                    hiddenWindow!.Invoke(() =>
                                    {
                                        ForceSetForegroundWindow(hiddenWindow!.Handle);
                                    });
                                    // END V1 FOREGROUND CORE
                                }
                            }
                            else if (!wasLocal && isLocal)
                            {
                                // Match the exit strategy to the strategy that was actually
                                // activated on LOCAL -> REMOTE.
                                if (remoteSessionUsesOverlay)
                                {
                                    SimulateF18();
                                    hasReturnedToLocal = true;
                                }
                                else
                                {
                                    // BEGIN V1 FOREGROUND CORE - intentionally unchanged
                                    if (previousForegroundWindow != IntPtr.Zero && IsWindow(previousForegroundWindow))
                                    {
                                        ForceSetForegroundWindow(previousForegroundWindow);
                                    }
                                    hasReturnedToLocal = true;
                                    Thread.Sleep(100);
                                    // END V1 FOREGROUND CORE
                                }

                                remoteSessionUsesOverlay = false;
                            }
                            else
                            {
                                // REMOTE -> REMOTE (e.g. switching between Input Director clients):
                                // no toggle and no foreground operation.
                            }

                            lastFocusState = state;
                            }
                        }

                        Thread.Sleep(50);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[ERRORE] {ex.Message}");
                        Thread.Sleep(200); // evita il busy-loop in caso di errore
                    }
                }
            });

            monitorThread.IsBackground = true;
            monitorThread.Start();
        }

        private void StartProfileWatcherThread()
        {
            profileWatcherThread = new Thread(() =>
            {
                IntPtr lastResolvedSwitchedHwnd = IntPtr.Zero;

                while (keepRunning)
                {
                    if (trayMenuOpen)
                    {
                        Thread.Sleep(100);
                        continue;
                    }
                    try
                    {
                        // Resolve the HWND captured by the V1 critical path.
                        // This is the stable target shown in the tray profile menu.
                        IntPtr switchedHwnd = lastSwitchedForegroundWindow;
                        if (switchedHwnd != IntPtr.Zero &&
                            switchedHwnd != lastResolvedSwitchedHwnd &&
                            IsWindow(switchedHwnd))
                        {
                            string switchedExe = TryGetExecutableName(switchedHwnd);
                            if (!string.IsNullOrWhiteSpace(switchedExe) &&
                                !string.Equals(switchedExe, "InputGhost.exe", StringComparison.OrdinalIgnoreCase))
                            {
                                lock (profileLock)
                                {
                                    lastSwitchedExecutable = switchedExe;
                                }
                                lastResolvedSwitchedHwnd = switchedHwnd;
                            }
                        }

                        // While LOCAL, continue preparing the AUTO decision in advance.
                        // This keeps Process lookup completely outside the 50 ms V1 monitor path.
                        if (isEnabled && string.Equals(lastFocusState, "LOCAL", StringComparison.OrdinalIgnoreCase))
                        {
                            IntPtr hwnd = GetForegroundWindow();
                            string executable = TryGetExecutableName(hwnd);

                            if (!string.IsNullOrWhiteSpace(executable) &&
                                !IsIgnoredProfileExecutable(executable))
                            {
                                bool useOverlay = false;
                                lock (profileLock)
                                {
                                    cachedForegroundExecutable = executable;
                                    if (appConfig.ApplicationProfiles != null &&
                                        appConfig.ApplicationProfiles.TryGetValue(executable, out string mode))
                                    {
                                        useOverlay = string.Equals(mode, "Overlay", StringComparison.OrdinalIgnoreCase);
                                    }
                                }
                                cachedAutoOverlay = useOverlay;
                            }
                        }
                    }
                    catch { }

                    Thread.Sleep(250);
                }
            });

            profileWatcherThread.IsBackground = true;
            profileWatcherThread.Start();
        }

        private string TryGetExecutableName(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
                return "";

            GetWindowThreadProcessId(hwnd, out uint processId);
            if (processId == 0)
                return "";

            try
            {
                using (Process process = Process.GetProcessById((int)processId))
                {
                    return process.ProcessName + ".exe";
                }
            }
            catch
            {
                return "";
            }
        }

        private void EnsureHiddenFocusWindowExists()
        {
            if (hiddenWindow != null)
                return;

            hiddenWindow = new HiddenNativeWindow();
            hiddenWindow!.HotkeyPressed += OnHotkeyPressed;
        }

        #endregion

        #region Funzioni principali

        private void SimulateF18()
        {
            // Nome storico conservato per non cambiare la logica delle transizioni.
            // Non simuliamo piu' input Windows: chiediamo a Input Director di
            // consegnare la scorciatoia esclusivamente al Director locale.
            try
            {
                int configuredKey = appConfig.SteamOverlayKey is >= 1 and <= 255
                    ? appConfig.SteamOverlayKey : VK_F18;
                string keyName = InputDirectorKeyName(configuredKey);
                int modifiers = appConfig.SteamOverlayModifiers & 0x0007;
                var steps = new System.Collections.Generic.List<string>();
                if ((modifiers & 0x0002) != 0) steps.Add("LeftCtrl:D");
                if ((modifiers & 0x0001) != 0) steps.Add("LeftAlt:D");
                if ((modifiers & 0x0004) != 0) steps.Add("LeftShift:D");
                steps.Add(keyName);
                if ((modifiers & 0x0004) != 0) steps.Add("LeftShift:U");
                if ((modifiers & 0x0001) != 0) steps.Add("LeftAlt:U");
                if ((modifiers & 0x0002) != 0) steps.Add("LeftCtrl:U");

                // L'unico chiamante e' il thread monitor. La query FocusLocation
                // e SendKeys condividono quindi senza concorrenza la stessa pipe.
                focusPipe.SendKeysToDirector(string.Join("|", steps), TimeSpan.FromMilliseconds(1500));
            }
            catch (Exception ex)
            {
                // NON rilanciare: un timeout puo' verificarsi dopo l'invio dei
                // tasti. Ripetere la transizione rischia di richiudere l'overlay.
                Debug.WriteLine($"[Steam Overlay RPC] {ex.GetType().Name}: {ex.Message}");
            }
        }

        private static string InputDirectorKeyName(int key)
        {
            // Nomi conformi alla lista di IDCmd -sendkeys (Input Director).
            if (key is >= 0x41 and <= 0x5A || key is >= 0x30 and <= 0x39)
                return ((char)key).ToString();
            if (key is >= 0x70 and <= 0x87)
                return "F" + (key - 0x70 + 1).ToString();
            if (key is >= 0x60 and <= 0x69)
                return "Keypad" + (key - 0x60).ToString();
            return key switch
            {
                0x03 => "CtrlBrk",
                0x08 => "BckSpce",
                0x09 => "Tab",
                0x0C => "Clear",
                0x0D => "Enter",
                0x13 => "Pause",
                0x14 => "CapsLock",
                0x1B => "Esc",
                0x20 => "SpaceBar",
                0x21 => "PgUp",
                0x22 => "PgDn",
                0x23 => "End",
                0x24 => "Home",
                0x25 => "LeftArrow",
                0x26 => "UpArrow",
                0x27 => "RightArrow",
                0x28 => "DownArrow",
                0x2C => "PrintScr",
                0x2D => "Insert",
                0x2E => "Delete",
                0x5B => "LeftWin",
                0x5C => "RightWin",
                0x5D => "Apps",
                0x6A => "Keypad*",
                0x6B => "Keypad+",
                0x6C => "KeypadSep",
                0x6D => "Keypad-",
                0x6E => "Keypad.",
                0x6F => "Keypad/",
                0x90 => "Numlock",
                0x91 => "Scrolllock",
                0xA0 => "LeftShift",
                0xA1 => "RightShift",
                0xA2 => "LeftCtrl",
                0xA3 => "RightCtrl",
                0xA4 => "LeftAlt",
                0xA5 => "RightAlt",
                0xA6 => "BrowserBack",
                0xA7 => "BrowserForward",
                0xA8 => "BrowserRefresh",
                0xA9 => "BrowserStop",
                0xAA => "BrowserSearch",
                0xAB => "BrowserFavorites",
                0xAC => "BrowserStart",
                0xAD => "VolumeMute",
                0xAE => "VolumeDown",
                0xAF => "VolumeUp",
                0xB0 => "NextTrack",
                0xB1 => "PrevTrack",
                0xB2 => "StopMedia",
                0xB3 => "PlayPause",
                0xB4 => "Mail",
                0xB5 => "SelectMedia",
                0xB6 => "StartApp1",
                0xB7 => "StartApp2",
                0xBA => ";",
                0xBB => "=",
                0xBC => ",",
                0xBD => "-",
                0xBE => ".",
                0xBF => "/",
                0xC0 => "BackQuote",
                0xDB => "[",
                0xDC => "BackSlash",
                0xDD => "]",
                0xDE => "Apostrophe",
                _ => throw new NotSupportedException(
                    $"Tasto Steam Overlay 0x{key:X2} non mappato per Input Director.")
            };
        }

        private string QueryFocusLocation()
        {
            // Solo Named Pipe persistente; nessuna chiamata a IDCmd.
            return focusPipe.QueryFocusLocation(TimeSpan.FromMilliseconds(700));
        }
        private bool ForceSetForegroundWindow(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero || !IsWindow(hWnd))
                return false;

            IntPtr foregroundWindow = GetForegroundWindow();
            uint foregroundThread = GetWindowThreadProcessId(foregroundWindow, out _);
            uint currentThread = GetCurrentThreadId();
            bool attached = false;

            try
            {
                if (AttachThreadInput(currentThread, foregroundThread, true))
                {
                    attached = true;
                    ShowWindow(hWnd, 5); // SW_SHOW
                    BringWindowToTop(hWnd);
                    return SetForegroundWindow(hWnd);
                }
                else
                {
                    return SetForegroundWindow(hWnd);
                }
            }
            finally
            {
                if (attached)
                    AttachThreadInput(currentThread, foregroundThread, false);
            }
        }

        private void LoadSettings()
        {
            appConfig = ConfigManager.Load();
        }

        private void ApplyConfig()
        {
            currentModifiers = appConfig.HotkeyModifiers;
            currentKey = appConfig.HotkeyKey;

        }

        private void RegisterHotkey()
        {
            EnsureHiddenFocusWindowExists();

            if (currentKey == 0)
                return;

            if (!RegisterHotKey(hiddenWindow!.Handle, HOTKEY_ID, currentModifiers, currentKey))
            {
                MessageBox.Show(
                    "The configured hotkey is not available.",
                    "InputGhost",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }

        private void OnHotkeyPressed()
        {
            if (trayMenuOpen)
                return;
            if ((DateTime.Now - lastHotkeyTime).TotalMilliseconds < HOTKEY_DEBOUNCE_MS)
                return;

            lastHotkeyTime = DateTime.Now;

            // Toggle the protection profile of the application that is actually
            // in foreground at the moment the hotkey is pressed.
            IntPtr hwnd = GetForegroundWindow();
            string executable = TryGetExecutableName(hwnd);

            // If the hotkey is somehow triggered while a shell/InputGhost window
            // is foreground, fall back to the last game/application captured on switch.
            if (string.IsNullOrWhiteSpace(executable) ||
                IsIgnoredProfileExecutable(executable))
            {
                lock (profileLock)
                {
                    executable = lastSwitchedExecutable;
                }
            }

            if (string.IsNullOrWhiteSpace(executable) ||
                IsIgnoredProfileExecutable(executable))
                return;

            bool currentlyOverlay;
            lock (profileLock)
            {
                currentlyOverlay =
                    appConfig.ApplicationProfiles != null &&
                    appConfig.ApplicationProfiles.TryGetValue(executable, out string storedMode) &&
                    string.Equals(storedMode, "Overlay", StringComparison.OrdinalIgnoreCase);
            }

            SaveProfile(executable, currentlyOverlay ? null : "Overlay");

            // Keep the cached decision coherent immediately if this is the currently
            // prepared foreground application.
            if (string.Equals(cachedForegroundExecutable, executable, StringComparison.OrdinalIgnoreCase))
                cachedAutoOverlay = !currentlyOverlay;

            UpdateTrayIcon();
        }

        private bool IsIgnoredProfileExecutable(string executable)
        {
            if (string.IsNullOrWhiteSpace(executable))
                return true;

            return string.Equals(executable, "InputGhost.exe", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(executable, "explorer.exe", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(executable, "steam.exe", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(executable, "steamwebhelper.exe", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(executable, "ShellExperienceHost.exe", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(executable, "StartMenuExperienceHost.exe", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(executable, "SearchHost.exe", StringComparison.OrdinalIgnoreCase);
        }

        #endregion

        #region Menu e Tray

        private void contextMenuStrip_Opening(object sender, System.ComponentModel.CancelEventArgs e)
        {
            // Wait for any already-started transition before the menu becomes visible.
            lock (trayMonitorGate)
                trayMenuOpen = true;
            // Refresh dynamic profile state immediately before WinForms displays
            // the tray menu. Placement and dismissal are handled by NotifyIcon.
            PrepareProfileMenu();
        }

        private void contextMenuStrip_Closed(object? sender, ToolStripDropDownClosedEventArgs e)
        {
            lock (trayMonitorGate)
                trayMenuOpen = false;
        }

        private void PrepareProfileMenu()
        {
            string exe;
            bool useOverlay = false;

            lock (profileLock)
            {
                exe = !string.IsNullOrWhiteSpace(lastSwitchedExecutable)
                    ? lastSwitchedExecutable
                    : cachedForegroundExecutable;

                if (!string.IsNullOrWhiteSpace(exe) &&
                    appConfig.ApplicationProfiles != null &&
                    appConfig.ApplicationProfiles.TryGetValue(exe, out string storedMode))
                {
                    useOverlay = string.Equals(storedMode, "Overlay", StringComparison.OrdinalIgnoreCase);
                }
            }

            if (string.IsNullOrWhiteSpace(exe))
            {
                detectedAppMenuItem.Text = "No application detected";
                overlayProfileMenuItem.Enabled = false;
                overlayProfileMenuItem.Checked = false;
            }
            else
            {
                detectedAppMenuItem.Text = "Last switched application: " + exe;
                overlayProfileMenuItem.Enabled = true;
                overlayProfileMenuItem.Checked = useOverlay;
            }

            UpdateEnabledMenuText();
        }

        private void overlayProfileMenuItem_Click(object sender, EventArgs e)
        {
            string exe;

            lock (profileLock)
            {
                exe = !string.IsNullOrWhiteSpace(lastSwitchedExecutable)
                    ? lastSwitchedExecutable
                    : cachedForegroundExecutable;
            }

            if (string.IsNullOrWhiteSpace(exe))
                return;

            bool currentlyOverlay;
            lock (profileLock)
            {
                currentlyOverlay =
                    appConfig.ApplicationProfiles != null &&
                    appConfig.ApplicationProfiles.TryGetValue(exe, out string storedMode) &&
                    string.Equals(storedMode, "Overlay", StringComparison.OrdinalIgnoreCase);
            }

            // Unchecked means "no profile": Foreground is the implicit default.
            SaveProfile(exe, currentlyOverlay ? null : "Overlay");
            PrepareProfileMenu();
            UpdateTrayIcon();
        }

        private void abilitaDisabilitaToolStripMenuItem_Click(object sender, EventArgs e)
        {
            isEnabled = !isEnabled;
            UpdateEnabledMenuText();
            UpdateTrayIcon();
        }

        private void UpdateEnabledMenuText()
        {
            if (enabledMenuItem != null)
                enabledMenuItem.Text = isEnabled ? "Disable" : "Enable";
        }

        private void SaveProfile(string executable, string? mode)
        {
            lock (profileLock)
            {
                if (appConfig.ApplicationProfiles == null)
                {
                    appConfig.ApplicationProfiles =
                        new System.Collections.Generic.Dictionary<string, string>(
                            StringComparer.OrdinalIgnoreCase);
                }

                if (string.IsNullOrWhiteSpace(mode))
                    appConfig.ApplicationProfiles.Remove(executable);
                else
                    appConfig.ApplicationProfiles[executable] = mode;

                if (string.Equals(cachedForegroundExecutable, executable, StringComparison.OrdinalIgnoreCase))
                {
                    cachedAutoOverlay =
                        string.Equals(mode, "Overlay", StringComparison.OrdinalIgnoreCase);
                }

                ConfigManager.Save(appConfig);
            }
        }

        private void configuraToolStripMenuItem_Click(object sender, EventArgs e)
        {
            using (var configForm = new ConfigForm(appConfig))
            {
                configForm.PrepareSteamOverlaySettings(appConfig);
                if (configForm.ShowDialog() == DialogResult.OK)
                {
                    appConfig.HotkeyModifiers = configForm.SelectedModifiers;
                    appConfig.HotkeyKey = configForm.SelectedKey;
                    appConfig.SteamOverlayModifiers = configForm.SelectedSteamOverlayModifiers;
                    appConfig.SteamOverlayKey = configForm.SelectedSteamOverlayKey;

                    ConfigManager.Save(appConfig);
                    ApplyConfig();

                    // Avoid duplicate registration when settings are changed.
                    EnsureHiddenFocusWindowExists();
                    UnregisterHotKey(hiddenWindow!.Handle, HOTKEY_ID);
                    RegisterHotkey();
                }
            }
        }

        private void esciToolStripMenuItem_Click(object sender, EventArgs e)
        {
            ExitApplication();
        }

        private void UpdateTrayIcon()
        {
            if (!isEnabled)
                notifyIcon.Icon = iconDisabled;
            else if (cachedAutoOverlay)
                notifyIcon.Icon = iconOverlay;
            else
                notifyIcon.Icon = iconNormal;
        }

        #endregion

        #region Dispose / Exit

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                keepRunning = false;
                focusPipe.Dispose();
                if (hiddenWindow != null)
                    UnregisterHotKey(hiddenWindow!.Handle, HOTKEY_ID);
                hiddenWindow?.Dispose();
                notifyIcon?.Dispose();
                contextMenuStrip?.Dispose();
            }
            base.Dispose(disposing);
        }

        private void ExitApplication()
        {
            keepRunning = false;
            if (monitorThread?.IsAlive == true)
                monitorThread.Join(1000);
            if (profileWatcherThread?.IsAlive == true)
                profileWatcherThread.Join(1000);

            notifyIcon.Visible = false;
            Application.Exit();
        }

        #endregion

        #region HiddenNativeWindow (message-only)

        private class HiddenNativeWindow : NativeWindow, IDisposable
        {
            private bool _created = false;
            private static readonly IntPtr HWND_MESSAGE = new IntPtr(-3);
            public event Action? HotkeyPressed;

            public HiddenNativeWindow()
            {
                CreateParams cp = new CreateParams
                {
                    Caption = "",
                    ClassName = null,
                    Parent = HWND_MESSAGE
                };
                this.CreateHandle(cp);
                _created = true;
            }

            protected override void WndProc(ref Message m)
            {
                const int WM_HOTKEY = 0x0312;
                if (m.Msg == WM_HOTKEY)
                {
                    HotkeyPressed?.Invoke();
                }
                base.WndProc(ref m);
            }

            public void Invoke(MethodInvoker action)
            {
                action?.Invoke();
            }

            public void Dispose()
            {
                if (_created)
                {
                    try { this.DestroyHandle(); } catch { }
                    _created = false;
                }
            }
        }

        #endregion
    }

}
