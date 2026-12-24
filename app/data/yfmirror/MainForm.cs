using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace YFMirror
{
    internal sealed partial class MainForm : Form
    {
        private const string DevicesPageId = "devices";
        private const string AppsPageId = "apps";
        private const string SettingsPageId = "settings";
        private const string LogPageId = "log";
        private const string UpdatesPageId = "updates";

        private static readonly string AppDir = AppDomain.CurrentDomain.BaseDirectory;

        private readonly string currentVersion;
        private readonly AppSettings settings;
        private readonly bool startHidden;
        private readonly List<NavPage> pages = new List<NavPage>();
        // Laufende scrcpy-Prozesse; nur auf dem UI-Thread lesen und aendern.
        private readonly List<MirrorSession> sessions = new List<MirrorSession>();

        // Sidebar
        private readonly NavButton devicesNavButton;
        private readonly NavButton appsNavButton;
        private readonly NavButton settingsNavButton;
        private readonly NavButton logNavButton;
        private readonly NavButton updatesNavButton;
        private Label sidebarStatusLabel;
        private Label sidebarCountLabel;
        private Label saveErrorLabel;

        // Tray
        private readonly NotifyIcon trayIcon;
        private readonly ContextMenuStrip trayMenu;
        // Menu of a single app on the apps page, filled when it opens
        private readonly ContextMenuStrip appMenu;

        private readonly System.Windows.Forms.Timer pollTimer;
        private readonly System.Windows.Forms.Timer autoUpdateTimer;

        private List<AdbDevice> lastDevices = new List<AdbDevice>();
        private bool trayTipShown;
        private bool exiting;

        private sealed class NavPage
        {
            public string Id;
            public NavButton Button;
            public Control Page;
        }

        public MainForm(bool forceMinimized)
        {
            currentVersion = UpdateChecker.GetCurrentVersion();
            UpdateChecker.SyncInstalledVersion(AppDir, currentVersion);
            settings = AppSettings.Load();
            settings.Saved = ShowSaveResult;
            startHidden = forceMinimized || settings.StartMinimized;
            Theme.InitDpi(this);

            Text = "YFMirror";
            Icon appIcon = ExtractAppIcon();
            if (appIcon != null)
            {
                Icon = appIcon;
            }
            ClientSize = new Size(Theme.Px(1000), Theme.Px(740));
            MinimumSize = new Size(Theme.Px(780), Theme.Px(540));
            StartPosition = FormStartPosition.CenterScreen;
            Theme.Apply(this);

            // --- System-Tray ---
            trayMenu = CreateMenu(true);
            appMenu = CreateMenu(false);
            trayIcon = new NotifyIcon
            {
                Icon = appIcon ?? SystemIcons.Application,
                Text = "YFMirror",
                ContextMenuStrip = trayMenu,
                Visible = true
            };
            trayIcon.DoubleClick += delegate { RestoreFromTray(); };

            // --- Content + Navigation zusammenbauen ---
            Panel content = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Background };
            devicesNavButton = AddPage(content, DevicesPageId, "Geräte", "\uE8EA", BuildDevicesPage());
            appsNavButton = AddPage(content, AppsPageId, "Apps & Kamera", "\uE71D", BuildAppsPage());
            settingsNavButton = AddPage(content, SettingsPageId, "Einstellungen", "\uE713", BuildSettingsPage());
            logNavButton = AddPage(content, LogPageId, "Protokoll", "\uE7C3", BuildLogPage());
            updatesNavButton = AddPage(content, UpdatesPageId, "Updates", "\uE895", BuildUpdatesPage());

            Panel sidebar = BuildSidebar(appIcon);

            Controls.Add(content);
            Controls.Add(sidebar);

            pollTimer = new System.Windows.Forms.Timer { Interval = 2000 };
            pollTimer.Tick += delegate
            {
                PollDevicesAsync();
                RefreshLogUi();
            };

            autoUpdateTimer = new System.Windows.Forms.Timer { Interval = 6 * 60 * 60 * 1000 };
            autoUpdateTimer.Tick += delegate { CheckUpdatesAsync(); };

            RefreshProfileSelector();
            RefreshSettingsUi();
            RefreshRecentWifiUi();
            RefreshAppsDeviceSelector();
            RefreshCameraUi();
            RebuildTrayMenu();
            ShowPage(DevicesPageId);
            ActiveControl = devicesNavButton;

            if (startHidden)
            {
                WindowState = FormWindowState.Minimized;
                ShowInTaskbar = false;
            }

            Shown += delegate
            {
                PollDevicesAsync();
                pollTimer.Start();
                CheckUpdatesAsync();
                autoUpdateTimer.Start();
                if (startHidden)
                {
                    Hide();
                }
            };
        }

        private static ContextMenuStrip CreateMenu(bool imageMargin)
        {
            return new ContextMenuStrip
            {
                Renderer = new DarkMenuRenderer(),
                ShowImageMargin = imageMargin,
                Font = new Font("Segoe UI", 9.5f),
                BackColor = Theme.Card,
                ForeColor = Theme.Text
            };
        }

        private Panel BuildSidebar(Icon appIcon)
        {
            TableLayoutPanel brand = new TableLayoutPanel
            {
                AutoSize = true,
                ColumnCount = 2,
                RowCount = 2,
                Margin = Theme.Pad(6, 0, 0, 22)
            };
            if (appIcon != null)
            {
                PictureBox logo = new PictureBox
                {
                    Image = new Icon(appIcon, 48, 48).ToBitmap(),
                    SizeMode = PictureBoxSizeMode.Zoom,
                    Size = new Size(Theme.Px(36), Theme.Px(36)),
                    Margin = Theme.Pad(0, 0, 10, 0)
                };
                brand.Controls.Add(logo, 0, 0);
                brand.SetRowSpan(logo, 2);
            }
            brand.Controls.Add(new Label
            {
                AutoSize = true,
                Text = "YFMirror",
                Font = new Font("Segoe UI Semibold", 12f),
                ForeColor = Theme.Text,
                Margin = new Padding(0)
            }, 1, 0);
            brand.Controls.Add(new Label
            {
                AutoSize = true,
                Text = UpdateChecker.FormatDisplayVersion(currentVersion),
                ForeColor = Theme.Muted,
                Margin = Theme.Pad(1, 0, 0, 0)
            }, 1, 1);

            sidebarStatusLabel = new Label
            {
                AutoSize = true,
                Font = new Font("Segoe UI Semibold", 9f),
                ForeColor = Theme.Accent,
                Text = "●  Suche Geräte...",
                Margin = Theme.Pad(6, 0, 0, 2)
            };
            sidebarCountLabel = new Label
            {
                AutoSize = true,
                ForeColor = Theme.Muted,
                Text = "Kein Gerät verfügbar",
                Margin = Theme.Pad(6, 0, 0, 12)
            };

            TableLayoutPanel navigation = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                Padding = Theme.Pad(12, 20, 12, 16),
                BackColor = Theme.Inset
            };
            navigation.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            saveErrorLabel = Theme.Hint("", 190);
            saveErrorLabel.ForeColor = Theme.Danger;
            saveErrorLabel.Margin = Theme.Pad(6, 0, 0, 12);
            saveErrorLabel.Visible = false;

            Panel spacer = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0), BackColor = Theme.Inset };
            Label sidebarHint = Theme.Hint("Gerät per USB oder WLAN verbinden und anklicken.", 190);
            sidebarHint.Margin = Theme.Pad(6, 0, 0, 0);

            Theme.AddRows(navigation,
                brand,
                devicesNavButton,
                appsNavButton,
                settingsNavButton,
                logNavButton,
                updatesNavButton,
                spacer,
                saveErrorLabel,
                sidebarStatusLabel,
                sidebarCountLabel,
                sidebarHint);
            navigation.RowStyles[6] = new RowStyle(SizeType.Percent, 100f);

            Panel sidebar = new Panel
            {
                Dock = DockStyle.Left,
                Width = Theme.Px(228),
                BackColor = Theme.Inset
            };
            sidebar.Controls.Add(navigation);
            return sidebar;
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            Theme.FitToWorkingArea(this);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!exiting && e.CloseReason == CloseReason.UserClosing && settings.MinimizeToTray)
            {
                e.Cancel = true;
                ShowInTaskbar = false;
                Hide();
                if (!trayTipShown)
                {
                    trayTipShown = true;
                    try
                    {
                        trayIcon.ShowBalloonTip(
                            2500,
                            "YFMirror läuft im Hintergrund",
                            "Klicke auf das Symbol im Infobereich zum Öffnen oder Beenden.",
                            ToolTipIcon.Info);
                    }
                    catch
                    {
                    }
                }
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (pollTimer != null) pollTimer.Dispose();
                if (autoUpdateTimer != null) autoUpdateTimer.Dispose();
                if (trayIcon != null)
                {
                    trayIcon.Visible = false;
                    trayIcon.Dispose();
                }
                if (trayMenu != null) trayMenu.Dispose();
                if (appMenu != null) appMenu.Dispose();
            }
            base.Dispose(disposing);
        }

        private void RestoreFromTray()
        {
            ShowInTaskbar = true;
            Show();
            if (WindowState == FormWindowState.Minimized)
            {
                WindowState = FormWindowState.Normal;
            }
            Activate();
        }

        private void ExitApp()
        {
            exiting = true;
            Close();
        }

        private void RebuildTrayMenu()
        {
            trayMenu.Items.Clear();

            ToolStripMenuItem openItem = new ToolStripMenuItem("YFMirror öffnen", null, delegate { RestoreFromTray(); });
            openItem.Font = new Font(trayMenu.Font, FontStyle.Bold);
            trayMenu.Items.Add(openItem);
            trayMenu.Items.Add(new ToolStripSeparator());

            int readyCount = 0;
            foreach (AdbDevice device in lastDevices)
            {
                if (!device.IsReady) continue;
                readyCount++;
                AdbDevice captured = device;
                string label = captured.DisplayName + " (" + captured.ConnectionLabel + ")";
                trayMenu.Items.Add(new ToolStripMenuItem(label, null, delegate { StartMirror(captured); }));

                List<DeviceAppEntry> pinned = settings.PinnedAppsOf(captured.HardwareKey);
                if (pinned.Count == 0) continue;
                ToolStripMenuItem appsItem = new ToolStripMenuItem("Apps starten – " + label);
                foreach (DeviceAppEntry app in pinned)
                {
                    DeviceAppEntry capturedApp = app;
                    ToolStripMenuItem appItem = new ToolStripMenuItem(null, null, delegate { LaunchAppOnDevice(captured, capturedApp); });
                    appItem.Text = capturedApp.Name.Replace("&", "&&");
                    appsItem.DropDownItems.Add(appItem);
                }
                trayMenu.Items.Add(appsItem);
            }
            foreach (MirrorSession session in sessions)
            {
                MirrorSession running = session;
                ToolStripMenuItem sessionItem = new ToolStripMenuItem("● " + running.Label);
                sessionItem.DropDownItems.Add(new ToolStripMenuItem("Fokussieren", null, delegate { running.Focus(); }));
                sessionItem.DropDownItems.Add(new ToolStripMenuItem("Beenden", null, delegate { running.Stop(); }));
                trayMenu.Items.Add(sessionItem);
            }
            if (readyCount == 0)
            {
                ToolStripMenuItem noneItem = new ToolStripMenuItem("Kein Gerät bereit") { Enabled = false };
                trayMenu.Items.Add(noneItem);
            }

            trayMenu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem autoUsbItem = new ToolStripMenuItem("Auto-Spiegeln (USB)")
            {
                Checked = settings.AutoMirrorUsb
            };
            autoUsbItem.Click += delegate
            {
                settings.AutoMirrorUsb = !settings.AutoMirrorUsb;
                settings.Save();
                RefreshSettingsUi();
                RebuildTrayMenu();
            };
            trayMenu.Items.Add(autoUsbItem);

            trayMenu.Items.Add(new ToolStripMenuItem("Einstellungen", null, delegate
            {
                RestoreFromTray();
                ShowPage(SettingsPageId);
            }));

            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add(new ToolStripMenuItem("Beenden", null, delegate { ExitApp(); }));

            string tip = readyCount == 0
                ? "YFMirror – Kein Gerät bereit"
                : readyCount == 1 ? "YFMirror – 1 Gerät bereit" : "YFMirror – " + readyCount + " Geräte bereit";
            if (sessions.Count > 0) tip += ", " + sessions.Count + " aktiv";
            trayIcon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
        }

        private static Icon ExtractAppIcon()
        {
            try
            {
                string path = Assembly.GetExecutingAssembly().Location;
                if (string.IsNullOrEmpty(path)) path = Application.ExecutablePath;
                return Icon.ExtractAssociatedIcon(path);
            }
            catch
            {
                return null;
            }
        }

        private NavButton AddPage(Panel content, string id, string title, string glyph, Control page)
        {
            content.Controls.Add(page);
            NavButton button = new NavButton(title, glyph, delegate { ShowPage(id); });
            pages.Add(new NavPage { Id = id, Button = button, Page = page });
            return button;
        }

        private void ShowPage(string id)
        {
            foreach (NavPage p in pages)
            {
                bool selected = p.Id == id;
                p.Button.Active = selected;
                p.Page.Visible = selected;
            }
            if (id == LogPageId) RefreshLogUi();
        }

        private static Panel CreatePage(string title, string subtitle, params Control[] controls)
        {
            Panel scrollPanel = new Panel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true,
                Visible = false,
                BackColor = Theme.Background
            };

            TableLayoutPanel layout = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                Padding = Theme.Pad(28, 22, 28, 24),
                BackColor = Theme.Background
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            Label heading = new Label
            {
                AutoSize = true,
                Font = new Font("Segoe UI Semibold", 20f),
                ForeColor = Theme.Text,
                Text = title,
                UseMnemonic = false,
                Margin = new Padding(0)
            };
            Label subtitleLabel = Theme.Hint(subtitle, 660);
            subtitleLabel.Margin = Theme.Pad(0, 0, 0, 16);

            Control[] all = new Control[controls.Length + 2];
            all[0] = heading;
            all[1] = subtitleLabel;
            Array.Copy(controls, 0, all, 2, controls.Length);
            Theme.AddRows(layout, all);

            scrollPanel.Controls.Add(layout);
            scrollPanel.HandleCreated += delegate { Theme.UseDarkScrollBars(scrollPanel); };
            return scrollPanel;
        }

        private void ShowSaveResult(string error)
        {
            saveErrorLabel.Visible = error != null;
            if (error == null) return;
            saveErrorLabel.Text = "Einstellungen nicht gespeichert: " + error;
            sessionLog.Add("YFMirror", saveErrorLabel.Text);
        }

        private static string ToolPath(string name)
        {
            string local = Path.Combine(AppDir, name + ".exe");
            return File.Exists(local) ? local : name;
        }

        private void SafeUiInvoke(Action action)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke(action);
            }
            catch
            {
            }
        }
    }
}
