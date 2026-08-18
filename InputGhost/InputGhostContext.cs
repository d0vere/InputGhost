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
        private string inputDirectorPath = string.Empty;
        private AppConfig appConfig = new AppConfig();
        private IntPtr previousForegroundWindow = IntPtr.Zero;
        private Thread? monitorThread;
        private Thread? profileWatcherThread;
        private bool keepRunning = true;
        private string lastFocusState = "";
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
                        string state = QueryFocusLocation();

                        if (!isEnabled)
                        {
                            Thread.Sleep(200);
                            continue;
                        }

                        if (state != lastFocusState)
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

                        Thread.Sleep(50);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[ERRORE] {ex.Message}");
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
            keybd_event(VK_F18, 0, KEYEVENTF_KEYDOWN, 0);
            keybd_event(VK_F18, 0, KEYEVENTF_KEYUP, 0);
        }

        private string QueryFocusLocation()
        {
            using (var process = new Process())
            {
                if (string.IsNullOrEmpty(inputDirectorPath) || !File.Exists(inputDirectorPath))
                {
                    Debug.WriteLine("[ERROR] Input Director command path is invalid.");
                    return string.IsNullOrEmpty(lastFocusState) ? "UNKNOWN" : lastFocusState;
                }

                process.StartInfo.FileName = inputDirectorPath;
                process.StartInfo.Arguments = "-queryFocusLocation";
                process.StartInfo.RedirectStandardOutput = true;
                process.StartInfo.UseShellExecute = false;
                process.StartInfo.CreateNoWindow = true;

                process.Start();
                string output = process.StandardOutput.ReadToEnd().Trim();
                process.WaitForExit();

                Debug.WriteLine($"[DEBUG] Current Input Director state: {output}");
                return output;
            }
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
            inputDirectorPath = appConfig.InputDirectorPath;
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
            // Refresh dynamic profile state immediately before WinForms displays
            // the tray menu. Placement and dismissal are handled by NotifyIcon.
            PrepareProfileMenu();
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
                if (configForm.ShowDialog() == DialogResult.OK)
                {
                    appConfig.HotkeyModifiers = configForm.SelectedModifiers;
                    appConfig.HotkeyKey = configForm.SelectedKey;
                    appConfig.InputDirectorPath = configForm.InputDirectorPath;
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
