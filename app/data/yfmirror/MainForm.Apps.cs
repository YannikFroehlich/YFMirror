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
        private string loadedAppsSerial = null;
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

            pinnedAppsLabel = Theme.FieldLabel("Angeheftete Apps (Schnellstart & Tray)");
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

            appsStatusLabel = Theme.Hint("Klicke auf „Apps vom Gerät laden“, um installierte Apps anzuzeigen und einzeln im eigenen PC-Fenster zu starten.", 660);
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
                    loadedAppsSerial = dev.Serial;
                    RenderAppsList();
                });
            });
        }

        private void RenderAppsList()
        {
            List<Control> tiles = new List<Control>();

            string q = appSearchBox.Value.ToLowerInvariant();
            bool includeSystem = showSystemAppsSwitch.Checked;
            int matches = 0;

            foreach (DeviceAppEntry app in loadedApps)
            {
                if (app.IsSystem && !includeSystem) continue;
                if (!string.IsNullOrEmpty(q))
                {
                    bool hit = (app.Name != null && app.Name.ToLowerInvariant().IndexOf(q) >= 0)
                        || (app.PackageName != null && app.PackageName.ToLowerInvariant().IndexOf(q) >= 0);
                    if (!hit) continue;
                }
                matches++;
                if (tiles.Count >= MaxShownApps) continue;

                DeviceAppEntry captured = app;
                bool pinned = settings.IsAppPinned(captured.PackageName);

                Panel row = new Panel
                {
                    Size = new Size(Theme.Px(310), Theme.Px(46)),
                    BackColor = Theme.Card,
                    Margin = Theme.Pad(0, 0, 10, 8)
                };
                PillButton pinBtn = new PillButton(pinned ? "★" : "☆", pinned ? ButtonKind.Primary : ButtonKind.Secondary, delegate
                {
                    settings.TogglePinnedApp(captured.PackageName, captured.Name);
                    settings.Save();
                    RefreshPinnedAppsUi();
                    RebuildTrayMenu();
                    RenderAppsList();
                }, true);
                pinBtn.Margin = new Padding(0);

                PillButton openBtn = new PillButton(captured.Name, ButtonKind.Secondary, delegate
                {
                    AdbDevice target = GetSelectedOrFirstReadyDevice();
                    if (target != null) LaunchAppOnDevice(target, captured);
                }, true);
                openBtn.Margin = new Padding(0);

                Size pinSize = pinBtn.GetPreferredSize(Size.Empty);
                pinBtn.Bounds = new Rectangle(0, Theme.Px(4), pinSize.Width, pinSize.Height);
                openBtn.Bounds = new Rectangle(pinBtn.Right + Theme.Px(6), Theme.Px(4), Math.Max(Theme.Px(140), row.Width - pinBtn.Right - Theme.Px(8)), pinSize.Height);
                row.Controls.Add(pinBtn);
                row.Controls.Add(openBtn);
                tiles.Add(row);
            }

            if (loadedApps.Count > 0)
            {
                string devLabel = string.IsNullOrEmpty(loadedAppsSerial) ? "" : " (" + FriendlyNameForSerial(loadedAppsSerial) + ")";
                string count = matches > tiles.Count ? tiles.Count + " von " + matches + " Apps (Suche grenzt ein)" : matches + " App(s) angezeigt";
                appsStatusLabel.Text = matches == 0
                    ? "Keine passenden Apps gefunden."
                    : count + devLabel + " – anklicken zum Starten im virtuellen Display, ☆ zum Anheften.";
                appsStatusLabel.ForeColor = Theme.Muted;
            }

            appsListFlow.ReplaceTiles(tiles);
        }

        private void RefreshPinnedAppsUi()
        {
            List<Control> tiles = new List<Control>();

            AdbDevice target = GetSelectedOrFirstReadyDevice();
            foreach (DeviceAppEntry app in settings.PinnedApps)
            {
                DeviceAppEntry captured = app;
                PillButton btn = new PillButton("★ " + captured.Name, ButtonKind.Secondary, delegate
                {
                    AdbDevice dev = GetSelectedOrFirstReadyDevice();
                    if (dev != null) LaunchAppOnDevice(dev, captured);
                }, true)
                {
                    Enabled = target != null
                };
                tiles.Add(btn);
            }

            bool hasPinned = settings.PinnedApps.Count > 0;
            pinnedAppsLabel.Visible = hasPinned;
            pinnedAppsFlow.Visible = hasPinned;
            pinnedAppsFlow.ReplaceTiles(tiles);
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
                appsStatusLabel.Text = "App konnte nicht gestartet werden: " + ex.Message;
                appsStatusLabel.ForeColor = Theme.Danger;
            }
        }
    }
}
