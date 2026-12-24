// Page "Apps & Kamera": app launcher and camera mirroring.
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
    internal sealed partial class MainForm
    {
        // Apps & Camera page
        private TileFlow appsDeviceFlow;
        private Label appsDeviceHintLabel;
        private ChoicePill camBackButton;
        private ChoicePill camFrontButton;
        private ChoicePill camExternalButton;
        private ChoicePill camFpsAutoButton;
        private ChoicePill camFps30Button;
        private ChoicePill camFps60Button;
        private ToggleSwitch camMicSwitch;
        private PillButton startCameraButton;
        private Label cameraErrorLabel;
        private TileFlow pinnedAppsFlow;
        private Label pinnedAppsLabel;
        private PillButton loadAppsButton;
        private PillTextBox appSearchBox;
        private ToggleSwitch appForceStopSwitch;
        private ToggleSwitch showSystemAppsSwitch;
        private Label appsStatusLabel;
        private TileFlow appsListFlow;
        private string selectedAppsDeviceSerial = null;
        private string selectedCameraFacing = "back";
        private int selectedCameraFps = 0;
        private List<DeviceAppEntry> loadedApps = new List<DeviceAppEntry>();
        // AdbDevice.HardwareKey of the device the list was loaded from
        private string loadedAppsDevice = null;
        // Request of a shortcut that waits for its device (e.g. right after the start of YFMirror)
        // ponytail: a second request within these seconds replaces the first one, use a queue if that ever matters
        private LaunchRequest pendingLaunch;
        private DateTime pendingLaunchEnd;
        private const int LaunchWaitSeconds = 15;
        private const string AppsIntro = "Klicke auf „Apps vom Gerät laden“, um installierte Apps anzuzeigen und einzeln im eigenen PC-Fenster zu starten.";
        private bool loadingApps;
        private const string AppSearchPlaceholder = "App filtern (Name oder Paketname)...";
        private const int MaxShownApps = 300;

        private Panel BuildAppsPage()
        {
            appsDeviceFlow = new TileFlow();
            appsDeviceHintLabel = Theme.Hint("Wähle ein bereites Gerät für Kamera-Spiegelung oder einzelne Apps im virtuellen Display.", 660);

            camBackButton = new ChoicePill("Rückkamera", delegate { selectedCameraFacing = "back"; RefreshCameraUi(); });
            camFrontButton = new ChoicePill("Frontkamera", delegate { selectedCameraFacing = "front"; RefreshCameraUi(); });
            camExternalButton = new ChoicePill("Extern", delegate { selectedCameraFacing = "external"; RefreshCameraUi(); });

            camFpsAutoButton = new ChoicePill("Standard", delegate { selectedCameraFps = 0; RefreshCameraUi(); });
            camFps30Button = new ChoicePill("30 FPS", delegate { selectedCameraFps = 30; RefreshCameraUi(); });
            camFps60Button = new ChoicePill("60 FPS", delegate { selectedCameraFps = 60; RefreshCameraUi(); });

            camMicSwitch = new ToggleSwitch(
                "Mikrofon mitübertragen",
                "Überträgt zusätzlich das Handy-Mikrofon zum Kamera-Bild (--audio-source=mic).");
            startCameraButton = new PillButton("Kamera spiegeln", ButtonKind.Primary, StartCameraForSelectedDevice);
            cameraErrorLabel = Theme.Hint("", 660);
            cameraErrorLabel.ForeColor = Theme.Danger;
            cameraErrorLabel.Visible = false;

            pinnedAppsLabel = Theme.FieldLabel("Angeheftete Apps dieses Geräts (auch im Tray, Rechtsklick für Verknüpfung)");
            pinnedAppsLabel.Visible = false;
            pinnedAppsFlow = new TileFlow();
            pinnedAppsFlow.Visible = false;

            loadAppsButton = new PillButton("Apps vom Gerät laden", ButtonKind.Primary, LoadAppsAsync);
            appSearchBox = new PillTextBox(AppSearchPlaceholder, RenderAppsList);
            appSearchBox.ValueChanged += delegate { RenderAppsList(); };

            TableLayoutPanel appToolbar = new TableLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
                Margin = Theme.Pad(0, 4, 0, 8)
            };
            appToolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            appToolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            appToolbar.Controls.Add(appSearchBox, 0, 0);
            appToolbar.Controls.Add(loadAppsButton, 1, 0);
            loadAppsButton.Margin = new Padding(0);

            appForceStopSwitch = new ToggleSwitch(
                "App beim Start neu öffnen (+)",
                "Schließt eine bereits offene Instanz auf dem Handy, damit sie direkt im virtuellen PC-Fenster erscheint.")
            {
                Checked = true
            };
            showSystemAppsSwitch = new ToggleSwitch(
                "System-Apps anzeigen",
                "Blendet zusätzlich vorinstallierte Android-System-Apps in der Liste ein.");
            showSystemAppsSwitch.CheckedChanged += delegate { RenderAppsList(); };

            appsStatusLabel = Theme.Hint(AppsIntro, 660);
            appsListFlow = new TileFlow();

            return CreatePage(
                "Apps & Kamera",
                "Einzelne Android-Apps im eigenen virtuellen Fenster öffnen oder die Handy-Kamera spiegeln.",
                new Card(
                    "Zielgerät",
                    appsDeviceHintLabel,
                    appsDeviceFlow),
                new Card(
                    "Kamera spiegeln (Android 12+)",
                    Theme.FieldLabel("Kamera-Auswahl"),
                    Theme.Row(camBackButton, camFrontButton, camExternalButton),
                    Theme.FieldLabel("Bildrate"),
                    Theme.Row(camFpsAutoButton, camFps30Button, camFps60Button),
                    camMicSwitch,
                    Theme.Row(startCameraButton),
                    cameraErrorLabel),
                new Card(
                    "App im eigenen Fenster starten",
                    pinnedAppsLabel,
                    pinnedAppsFlow,
                    appToolbar,
                    appForceStopSwitch,
                    showSystemAppsSwitch,
                    appsStatusLabel,
                    appsListFlow));
        }

        private AdbDevice GetSelectedOrFirstReadyDevice()
        {
            if (!string.IsNullOrEmpty(selectedAppsDeviceSerial))
            {
                foreach (AdbDevice d in lastDevices)
                {
                    if (d.IsReady && string.Equals(d.Serial, selectedAppsDeviceSerial, StringComparison.OrdinalIgnoreCase))
                        return d;
                }
            }
            foreach (AdbDevice d in lastDevices)
            {
                if (d.IsReady) return d;
            }
            return null;
        }

        private void RefreshAppsDeviceSelector()
        {
            AdbDevice current = GetSelectedOrFirstReadyDevice();
            selectedAppsDeviceSerial = current != null ? current.Serial : null;

            List<Control> tiles = new List<Control>();

            int ready = 0;
            foreach (AdbDevice d in lastDevices)
            {
                if (!d.IsReady) continue;
                ready++;
                AdbDevice captured = d;
                ChoicePill pill = new ChoicePill(captured.DisplayName + " (" + captured.ConnectionLabel + ")", delegate
                {
                    selectedAppsDeviceSerial = captured.Serial;
                    RefreshAppsDeviceSelector();
                })
                {
                    Selected = string.Equals(selectedAppsDeviceSerial, captured.Serial, StringComparison.OrdinalIgnoreCase)
                };
                tiles.Add(pill);
            }

            appsDeviceHintLabel.Text = ready == 0
                ? "Kein bereites Gerät verbunden. Verbinde ein Gerät auf der Seite „Geräte“."
                : "Aktiv gewähltes Gerät für Kamera & App-Starter:";
            startCameraButton.Enabled = ready > 0;
            loadAppsButton.Enabled = ready > 0 && !loadingApps;

            appsDeviceFlow.ReplaceTiles(tiles);
            DropForeignAppList();
            RefreshPinnedAppsUi();
        }

        // The app list belongs to one device. While no device is connected, it stays.
        private void DropForeignAppList()
        {
            AdbDevice current = GetSelectedOrFirstReadyDevice();
            if (loadedAppsDevice == null || current == null || current.HardwareKey == loadedAppsDevice) return;
            loadedAppsDevice = null;
            loadedApps = new List<DeviceAppEntry>();
            appsStatusLabel.Text = AppsIntro;
            appsStatusLabel.ForeColor = Theme.Muted;
            RenderAppsList();
        }

        private void RefreshCameraUi()
        {
            camBackButton.Selected = selectedCameraFacing == "back";
            camFrontButton.Selected = selectedCameraFacing == "front";
            camExternalButton.Selected = selectedCameraFacing == "external";
            camFpsAutoButton.Selected = selectedCameraFps == 0;
            camFps30Button.Selected = selectedCameraFps == 30;
            camFps60Button.Selected = selectedCameraFps == 60;
        }

        private void StartCameraForSelectedDevice()
        {
            cameraErrorLabel.Visible = false;
            AdbDevice dev = GetSelectedOrFirstReadyDevice();
            if (dev == null)
            {
                cameraErrorLabel.Text = "Kein bereites Gerät ausgewählt.";
                cameraErrorLabel.Visible = true;
                return;
            }

            try
            {
                MirrorProfile profile = settings.GetEffectiveProfile(settings.ProfileSerial(dev));
                string args = profile.BuildCameraArgs(dev, selectedCameraFacing, selectedCameraFps, camMicSwitch.Checked);
                StartSession(new MirrorSession(dev.Serial, SessionKind.Camera, "", dev.DisplayName + " – Kamera"), args);
            }
            catch (Exception ex)
            {
                cameraErrorLabel.Text = "Kamera-Spiegelung konnte nicht gestartet werden: " + ex.Message;
                cameraErrorLabel.Visible = true;
            }
        }

        private void LoadAppsAsync()
        {
            if (loadingApps) return;
            AdbDevice dev = GetSelectedOrFirstReadyDevice();
            if (dev == null)
            {
                appsStatusLabel.Text = "Bitte zuerst ein Android-Gerät verbinden.";
                appsStatusLabel.ForeColor = Theme.Warning;
                return;
            }

            loadingApps = true;
            loadAppsButton.Enabled = false;
            loadAppsButton.Text = "Lädt Apps...";
            appsStatusLabel.Text = "Lade installierte Apps von " + dev.DisplayName + "...";
            appsStatusLabel.ForeColor = Theme.Muted;

            ThreadPool.QueueUserWorkItem(delegate
            {
                List<DeviceAppEntry> apps = new List<DeviceAppEntry>();
                string err = null;
                try
                {
                    string output = AdbHelpers.RunCapture(ToolPath("scrcpy"), "-s \"" + dev.Serial + "\" --list-apps", AppDir, 60000);
                    apps = AdbHelpers.ParseScrcpyAppList(output);
                    if (apps.Count == 0 && !string.IsNullOrEmpty(output) && output.IndexOf("ERROR", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        err = "App-Liste konnte nicht gelesen werden: " + output.Trim();
                    }
                }
                catch (Exception ex)
                {
                    err = "scrcpy --list-apps fehlgeschlagen: " + ex.Message;
                }

                SafeUiInvoke(delegate
                {
                    loadingApps = false;
                    loadAppsButton.Enabled = GetSelectedOrFirstReadyDevice() != null;
                    loadAppsButton.Text = "Apps vom Gerät laden";

                    if (err != null)
                    {
                        appsStatusLabel.Text = err;
                        appsStatusLabel.ForeColor = Theme.Danger;
                        return;
                    }

                    loadedApps = apps;
                    loadedAppsDevice = dev.HardwareKey;
                    RenderAppsList();
                    DropForeignAppList();
                });
            });
        }

        private void RenderAppsList()
        {
            List<Control> tiles = new List<Control>();

            string q = appSearchBox.Value.ToLowerInvariant();
            bool includeSystem = showSystemAppsSwitch.Checked;
            int matches = 0;

            // Pinned apps first
            Predicate<DeviceAppEntry> isPinned = delegate(DeviceAppEntry a) { return settings.IsAppPinned(loadedAppsDevice, a.PackageName); };
            List<DeviceAppEntry> ordered = loadedApps.FindAll(isPinned);
            int pinnedCount = ordered.Count;
            ordered.AddRange(loadedApps.FindAll(delegate(DeviceAppEntry a) { return !isPinned(a); }));

            for (int i = 0; i < ordered.Count; i++)
            {
                DeviceAppEntry app = ordered[i];
                bool pinned = i < pinnedCount;
                if (app.IsSystem && !includeSystem && !pinned) continue;
                if (!string.IsNullOrEmpty(q))
                {
                    bool hit = (app.Name != null && app.Name.ToLowerInvariant().IndexOf(q) >= 0)
                        || (app.PackageName != null && app.PackageName.ToLowerInvariant().IndexOf(q) >= 0);
                    if (!hit) continue;
                }
                matches++;
                if (tiles.Count >= MaxShownApps) continue;

                DeviceAppEntry captured = app;
                Panel row = new Panel
                {
                    Size = new Size(Theme.Px(310), Theme.Px(46)),
                    BackColor = Theme.Card,
                    Margin = Theme.Pad(0, 0, 10, 8)
                };
                PillButton pinBtn = new PillButton(pinned ? "★" : "☆", pinned ? ButtonKind.Primary : ButtonKind.Secondary, delegate
                {
                    TogglePin(loadedAppsDevice, captured);
                }, true);
                pinBtn.Margin = new Padding(0);

                PillButton openBtn = new PillButton(captured.Name, ButtonKind.Secondary, delegate
                {
                    AdbDevice target = GetSelectedOrFirstReadyDevice();
                    if (target != null) LaunchAppOnDevice(target, captured);
                }, true);
                openBtn.Margin = new Padding(0);

                PillButton menuBtn = new PillButton("…", ButtonKind.Secondary, null, true)
                {
                    Margin = new Padding(0),
                    AccessibleName = "Weitere Aktionen für " + captured.Name
                };
                menuBtn.Click += delegate { ShowAppMenu(menuBtn, captured); };
                AddAppMenu(openBtn, captured);

                Size pinSize = pinBtn.GetPreferredSize(Size.Empty);
                Size menuSize = menuBtn.GetPreferredSize(Size.Empty);
                // A long name is cut off, so that the menu button always fits behind it.
                openBtn.AutoSize = false;
                int openWidth = Math.Min(openBtn.GetPreferredSize(Size.Empty).Width, row.Width - pinSize.Width - menuSize.Width - Theme.Px(12));
                pinBtn.Bounds = new Rectangle(0, Theme.Px(4), pinSize.Width, pinSize.Height);
                openBtn.Bounds = new Rectangle(pinBtn.Right + Theme.Px(6), Theme.Px(4), openWidth, pinSize.Height);
                menuBtn.Bounds = new Rectangle(openBtn.Right + Theme.Px(6), Theme.Px(4), menuSize.Width, pinSize.Height);
                row.Controls.Add(pinBtn);
                row.Controls.Add(openBtn);
                row.Controls.Add(menuBtn);
                tiles.Add(row);
            }

            if (loadedApps.Count > 0)
            {
                string devLabel = string.IsNullOrEmpty(loadedAppsDevice) ? "" : " (" + FriendlyNameForSerial(loadedAppsDevice) + ")";
                string count = matches > tiles.Count ? tiles.Count + " von " + matches + " Apps (Suche grenzt ein)" : matches + " App(s) angezeigt";
                appsStatusLabel.Text = matches == 0
                    ? "Keine passenden Apps gefunden."
                    : count + devLabel + " – anklicken zum Starten im virtuellen Display, ☆ zum Anheften, … für eine Windows-Verknüpfung.";
                appsStatusLabel.ForeColor = Theme.Muted;
            }

            appsListFlow.ReplaceTiles(tiles);
        }

        private void RefreshPinnedAppsUi()
        {
            List<Control> tiles = new List<Control>();

            AdbDevice target = GetSelectedOrFirstReadyDevice();
            if (target != null)
            {
                foreach (DeviceAppEntry app in settings.PinnedAppsOf(target.HardwareKey))
                {
                    DeviceAppEntry captured = app;
                    PillButton btn = new PillButton("★ " + captured.Name, ButtonKind.Secondary, delegate
                    {
                        AdbDevice dev = GetSelectedOrFirstReadyDevice();
                        if (dev != null) LaunchAppOnDevice(dev, captured);
                    }, true);
                    AddAppMenu(btn, captured);
                    tiles.Add(btn);
                }
            }

            bool hasPinned = tiles.Count > 0;
            pinnedAppsLabel.Visible = hasPinned;
            pinnedAppsFlow.Visible = hasPinned;
            pinnedAppsFlow.ReplaceTiles(tiles);
        }

        private void TogglePin(string device, DeviceAppEntry app)
        {
            settings.TogglePinnedApp(device, app.PackageName, app.Name);
            settings.Save();
            RefreshPinnedAppsUi();
            RebuildTrayMenu();
            RenderAppsList();
        }

        private void AddAppMenu(Control control, DeviceAppEntry app)
        {
            control.MouseUp += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Right) ShowAppMenu(control, app);
            };
        }

        private void ShowAppMenu(Control control, DeviceAppEntry app)
        {
            AdbDevice device = GetSelectedOrFirstReadyDevice();
            if (device == null) return;
            appMenu.Items.Clear();
            appMenu.Items.Add(new ToolStripMenuItem("Verknüpfung auf dem Desktop erstellen", null, delegate
            {
                CreateAppShortcut(device, app, Environment.SpecialFolder.DesktopDirectory, "auf dem Desktop");
            }));
            appMenu.Items.Add(new ToolStripMenuItem("Verknüpfung im Startmenü erstellen", null, delegate
            {
                CreateAppShortcut(device, app, Environment.SpecialFolder.Programs, "im Startmenü");
            }));
            appMenu.Items.Add(new ToolStripMenuItem(settings.IsAppPinned(device.HardwareKey, app.PackageName) ? "Nicht mehr anheften" : "Anheften", null, delegate
            {
                TogglePin(device.HardwareKey, app);
            }));
            appMenu.Show(control, new Point(0, control.Height));
        }

        private void CreateAppShortcut(AdbDevice device, DeviceAppEntry app, Environment.SpecialFolder folder, string place)
        {
            try
            {
                LaunchRequest request = new LaunchRequest(device.HardwareKey, app.PackageName, app.Name);
                string path = AppShortcuts.Create(Environment.GetFolderPath(folder), Application.ExecutablePath, request, device.DisplayName);
                appsStatusLabel.Text = "Verknüpfung „" + Path.GetFileNameWithoutExtension(path) + "“ " + place + " erstellt.";
                appsStatusLabel.ForeColor = Theme.Success;
            }
            catch (Exception ex)
            {
                ShowError(appsStatusLabel, "Verknüpfung konnte nicht erstellt werden: " + ex.Message);
            }
        }

        // Starts the app of a shortcut, or waits a moment for its device.
        private void RequestAppLaunch(LaunchRequest request)
        {
            pendingLaunch = request;
            pendingLaunchEnd = DateTime.UtcNow.AddSeconds(LaunchWaitSeconds);
            TryPendingLaunch();
        }

        // Called after every poll
        private void TryPendingLaunch()
        {
            if (pendingLaunch == null) return;
            LaunchRequest request = pendingLaunch;
            AdbDevice target = LaunchTarget(lastDevices, request.Device);
            if (target != null)
            {
                pendingLaunch = null;
                LaunchAppOnDevice(target, new DeviceAppEntry { PackageName = request.Package, Name = request.Name });
            }
            else if (DateTime.UtcNow >= pendingLaunchEnd)
            {
                pendingLaunch = null;
                ShowError(appsStatusLabel, request.Name + " wurde nicht gestartet: Das Gerät (" + request.Device + ") ist nicht verbunden.");
            }
        }

        // The connection to use for a device: USB is faster than Wi-Fi. null if it is not ready.
        public static AdbDevice LaunchTarget(List<AdbDevice> devices, string hardwareKey)
        {
            List<AdbDevice> matches = devices.FindAll(delegate(AdbDevice d)
            {
                return d.IsReady && string.Equals(d.HardwareKey, hardwareKey, StringComparison.OrdinalIgnoreCase);
            });
            return matches.Find(delegate(AdbDevice d) { return !d.IsWireless; }) ?? (matches.Count > 0 ? matches[0] : null);
        }

        private void LaunchAppOnDevice(AdbDevice device, DeviceAppEntry app)
        {
            try
            {
                MirrorProfile profile = settings.GetEffectiveProfile(settings.ProfileSerial(device));
                string args = profile.BuildAppLaunchArgs(device, app.PackageName, app.Name, appForceStopSwitch.Checked);
                StartSession(new MirrorSession(device.Serial, SessionKind.App, app.PackageName, device.DisplayName + " – " + app.Name), args);
            }
            catch (Exception ex)
            {
                ShowError(appsStatusLabel, "App konnte nicht gestartet werden: " + ex.Message);
            }
        }
    }
}
