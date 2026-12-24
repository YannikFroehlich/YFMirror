// Page "Geräte": device polling, tiles, running scrcpy sessions, Wi-Fi connect and pairing.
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
        // Devices page
        private TileFlow deviceTiles;
        private Label devicesEmptyLabel;
        private Label actionErrorLabel;
        private Label activeModeSummaryLabel;
        private PillButton refreshButton;
        private PillTextBox wifiAddressBox;
        private PillButton wifiConnectButton;
        private PillButton scanMdnsButton;
        private Label wifiStatusLabel;
        private TileFlow recentWifiFlow;
        private Label recentWifiLabel;
        private PillButton clearRecentWifiButton;
        private TileFlow mdnsResultsFlow;
        private PillTextBox pairAddressBox;
        private PillTextBox pairCodeBox;
        private PillButton pairButton;
        private Label pairStatusLabel;
        private bool pairingWifi;
        private bool scanningMdns;
        private bool switchingWifi;
        private bool hasInitialDevicePoll;
        private bool pollingDevices;
        private bool connectingWifi;
        private string shownDevicesKey = "";
        // adb address -> hardware serial of the Wi-Fi devices; only used by the poll thread.
        private Dictionary<string, string> hardwareSerials = new Dictionary<string, string>();
        private readonly WifiReconnect wifiReconnect = new WifiReconnect();
        private bool autoConnectingWifi;
        // Hardware keys of all devices that were ready in the last poll
        private readonly HashSet<string> knownReadyHardware = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> knownReadyUsb = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // adb serial -> information for the tile; null while it is being read. Only used by the UI thread.
        private readonly Dictionary<string, DeviceInfo> deviceInfos = new Dictionary<string, DeviceInfo>();
        // adb serial -> running transfer of dropped files. Only used by the UI thread.
        private readonly Dictionary<string, KeyValuePair<string, int>> transfers = new Dictionary<string, KeyValuePair<string, int>>();
        private const string AddressPlaceholder = "IP-Adresse:Port, z. B. 192.168.0.24:5555";
        private const string PairAddressPlaceholder = "Pairing IP:Port, z. B. 192.168.0.24:37123";
        private const string PairCodePlaceholder = "6-stelliger Code";

        private Panel BuildDevicesPage()
        {
            updateBannerText = Theme.Hint("", 640);
            updateBannerText.ForeColor = Theme.Text;
            updateBannerProgress = new AccentProgressBar { Visible = false };
            bannerInstallButton = new PillButton("Jetzt aktualisieren", ButtonKind.Primary, InstallUpdateAsync);
            bannerBrowserButton = new PillButton("Im Browser", ButtonKind.Secondary, OpenLatestRelease);
            updateBannerCard = new Card(
                "Neue Version verfügbar",
                Theme.BannerBg,
                Color.FromArgb(120, Theme.Accent),
                updateBannerText,
                updateBannerProgress,
                Theme.Row(
                    bannerInstallButton,
                    bannerBrowserButton,
                    new PillButton("Ausblenden", ButtonKind.Secondary, DismissUpdateBanner)));
            updateBannerCard.Visible = false;

            devicesEmptyLabel = Theme.Hint(
                "Suche nach Geräten... Verbinde ein Android-Gerät per USB mit aktiviertem USB-Debugging oder unten per WLAN.",
                660);
            deviceTiles = new TileFlow();
            actionErrorLabel = Theme.Hint("", 660);
            actionErrorLabel.ForeColor = Theme.Danger;
            actionErrorLabel.Visible = false;
            captureStatusLabel = Theme.Hint("", 660);
            captureStatusLabel.Visible = false;
            openCaptureButton = new PillButton("Ordner öffnen", ButtonKind.Secondary, OpenCaptureFolder, true);
            openCaptureButton.Visible = false;
            activeModeSummaryLabel = Theme.Hint("", 660);
            activeModeSummaryLabel.Margin = Theme.Pad(0, 4, 0, 8);
            refreshButton = new PillButton("Aktualisieren", ButtonKind.Secondary, delegate
            {
                shownDevicesKey = "";
                deviceInfos.Clear();
                PollDevicesAsync();
            });
            PillButton openDisplaySettingsButton = new PillButton("Einstellungen öffnen...", ButtonKind.Secondary, delegate
            {
                selectedProfileSerial = null;
                RefreshProfileSelector();
                RefreshSettingsUi();
                ShowPage(SettingsPageId);
            });

            wifiAddressBox = new PillTextBox(AddressPlaceholder, ConnectWifiAsync);
            wifiConnectButton = new PillButton("Verbinden", ButtonKind.Primary, ConnectWifiAsync);
            wifiConnectButton.Margin = new Padding(0);

            TableLayoutPanel wifiRow = new TableLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
                Margin = Theme.Pad(0, 0, 0, 6)
            };
            wifiRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            wifiRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            wifiRow.Controls.Add(wifiAddressBox, 0, 0);
            wifiRow.Controls.Add(wifiConnectButton, 1, 0);

            wifiStatusLabel = Theme.Hint("", 660);
            wifiStatusLabel.Visible = false;

            scanMdnsButton = new PillButton("Netzwerk scannen (mDNS)", ButtonKind.Secondary, ScanMdnsAsync, true);
            clearRecentWifiButton = new PillButton("Verlauf leeren", ButtonKind.Secondary, ClearRecentWifi, true);
            clearRecentWifiButton.Visible = false;
            recentWifiLabel = Theme.FieldLabel("Zuletzt verbunden (1-Klick-Reconnect)");
            recentWifiLabel.Visible = false;
            recentWifiFlow = new TileFlow();
            recentWifiFlow.Visible = false;
            mdnsResultsFlow = new TileFlow();
            mdnsResultsFlow.Visible = false;

            // Android 11+ Pairing-Zeile
            pairAddressBox = new PillTextBox(PairAddressPlaceholder, PairWifiAsync);
            pairCodeBox = new PillTextBox(PairCodePlaceholder, PairWifiAsync);
            pairButton = new PillButton("Koppeln", ButtonKind.Primary, PairWifiAsync);
            pairButton.Margin = new Padding(0);

            TableLayoutPanel pairRow = new TableLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                ColumnCount = 3,
                RowCount = 1,
                Margin = Theme.Pad(0, 0, 0, 6)
            };
            pairRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62f));
            pairRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38f));
            pairRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            pairRow.Controls.Add(pairAddressBox, 0, 0);
            pairRow.Controls.Add(pairCodeBox, 1, 0);
            pairRow.Controls.Add(pairButton, 2, 0);

            pairStatusLabel = Theme.Hint("", 660);
            pairStatusLabel.Visible = false;

            return CreatePage(
                "Geräte",
                "Aktuell per USB oder WLAN verfügbare Android-Geräte direkt am PC spiegeln. Dateien auf eine Kachel ziehen: APKs werden installiert, alles andere landet im Ordner „Download“.",
                updateBannerCard,
                new Card(
                    "Verfügbare Geräte",
                    devicesEmptyLabel,
                    deviceTiles,
                    actionErrorLabel,
                    captureStatusLabel,
                    openCaptureButton,
                    activeModeSummaryLabel,
                    Theme.Row(refreshButton, openDisplaySettingsButton)),
                new Card(
                    "Per WLAN verbinden",
                    Theme.Hint("Adresse eingeben (IP:Port), per mDNS im Netzwerk suchen oder ein USB-Gerät oben per 1-Klick-Button „WLAN“ umstellen.", 660),
                    wifiRow,
                    Theme.Row(scanMdnsButton, clearRecentWifiButton),
                    wifiStatusLabel,
                    mdnsResultsFlow,
                    recentWifiLabel,
                    recentWifiFlow),
                new Card(
                    "Mit Pairing-Code koppeln (Android 11+)",
                    Theme.Hint("Am Handy unter Entwickleroptionen → WLAN-Debugging → „Gerät über Pairing-Code koppeln“ öffnen und Adresse + Code hier eintragen. YFMirror verbindet das Gerät danach automatisch.", 660),
                    pairRow,
                    pairStatusLabel));
        }

        private static string RunAdb(string args)
        {
            // Longer than adb itself waits for an unreachable address in "adb connect".
            return AdbHelpers.RunCapture(ToolPath("adb"), args, AppDir, 30000);
        }

        private void PollDevicesAsync()
        {
            if (pollingDevices || IsDisposed) return;
            pollingDevices = true;

            ThreadPool.QueueUserWorkItem(delegate
            {
                List<AdbDevice> devices = new List<AdbDevice>();
                string adbError = null;
                try
                {
                    devices = AdbHelpers.ParseDeviceList(AdbHelpers.RunCapture(ToolPath("adb"), "devices -l", AppDir, 15000));
                    ResolveHardwareSerials(devices);
                }
                catch (Win32Exception)
                {
                    adbError = "adb.exe wurde nicht gefunden. Stelle sicher, dass YFMirror vollständig entpackt ist.";
                }
                catch (Exception ex)
                {
                    adbError = "ADB-Abfrage fehlgeschlagen: " + ex.Message;
                }

                SafeUiInvoke(delegate
                {
                    pollingDevices = false;
                    ApplyDeviceList(devices, adbError);
                    TryPendingLaunch();
                });
            });
        }

        // Over Wi-Fi the adb serial is only an address that changes. The hardware serial is the one also seen over
        // USB, so both connections share one profile. Runs on the poll thread, one poll at a time.
        private void ResolveHardwareSerials(List<AdbDevice> devices)
        {
            Dictionary<string, string> resolved = new Dictionary<string, string>();
            foreach (AdbDevice d in devices)
            {
                if (!d.IsWireless || !d.IsReady) continue;
                string hardware;
                if (!hardwareSerials.TryGetValue(d.Serial, out hardware))
                {
                    hardware = AdbHelpers.ParseMdnsSerial(d.Serial);
                    if (hardware == null)
                    {
                        try
                        {
                            hardware = AdbHelpers.ParseSerialProperty(AdbHelpers.RunCapture(
                                ToolPath("adb"), "-s \"" + d.Serial + "\" shell getprop ro.serialno", AppDir, 5000));
                        }
                        catch (Exception)
                        {
                            // Falls back to the address until the device reconnects
                            hardware = "";
                        }
                    }
                }
                resolved[d.Serial] = hardware;
                d.HardwareSerial = hardware;
            }
            hardwareSerials = resolved;
        }

        private void ApplyDeviceList(List<AdbDevice> devices, string adbError)
        {
            if (adbError != null)
            {
                string errorKey = "error:" + adbError;
                if (shownDevicesKey == errorKey) return;
                shownDevicesKey = errorKey;
                lastDevices = new List<AdbDevice>();
                sidebarStatusLabel.Text = "●  ADB-Fehler";
                sidebarStatusLabel.ForeColor = Theme.Danger;
                sidebarCountLabel.Text = "Keine Abfrage möglich";
                devicesNavButton.SetBadge(null, Theme.Success);

                devicesEmptyLabel.Text = adbError;
                devicesEmptyLabel.ForeColor = Theme.Danger;
                devicesEmptyLabel.Visible = true;
                ReplaceTiles(lastDevices);
                RebuildTrayMenu();
                return;
            }

            // Bekannte Namen fuer Geraete-Profile aktuell halten
            foreach (AdbDevice d in devices)
            {
                if (!string.IsNullOrEmpty(d.DisplayName))
                {
                    settings.DeviceNames[settings.ProfileSerial(d)] = d.DisplayName;
                }
            }

            // Auto-Spiegeln fuer neu angesteckte bereite USB-Geraete
            HashSet<string> currentReadyUsb = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<AdbDevice> newlyAttachedUsb = new List<AdbDevice>();
            foreach (AdbDevice d in devices)
            {
                if (d.IsReady && !d.IsWireless)
                {
                    currentReadyUsb.Add(d.Serial);
                    if (hasInitialDevicePoll && !knownReadyUsb.Contains(d.Serial))
                    {
                        newlyAttachedUsb.Add(d);
                    }
                }
            }
            List<AdbDevice> newlyConnectedWifi = hasInitialDevicePoll
                ? WifiReconnect.NewlyReady(devices, knownReadyHardware)
                : new List<AdbDevice>();
            // "adb tcpip" restarts adbd: a device that is being switched to Wi-Fi vanishes from USB for a moment
            // and must not count as newly attached afterwards.
            if (!switchingWifi)
            {
                knownReadyUsb.Clear();
                knownReadyHardware.Clear();
            }
            foreach (string s in currentReadyUsb) knownReadyUsb.Add(s);
            foreach (AdbDevice d in devices)
            {
                if (d.IsReady) knownReadyHardware.Add(d.HardwareKey);
            }
            hasInitialDevicePoll = true;

            lastDevices = devices;
            int count = devices.Count;
            sidebarStatusLabel.Text = "●  ADB bereit";
            sidebarStatusLabel.ForeColor = count > 0 ? Theme.Success : Theme.Accent;
            sidebarCountLabel.Text = count == 0
                ? "Kein Gerät verfügbar"
                : count == 1 ? "1 Gerät verfügbar" : count + " Geräte verfügbar";
            devicesNavButton.SetBadge(count > 0 ? count.ToString() : null, Theme.Success);

            devicesEmptyLabel.ForeColor = Theme.Muted;
            devicesEmptyLabel.Text = "Kein Gerät gefunden. Verbinde ein Android-Gerät per USB mit aktiviertem USB-Debugging oder verbinde es unten per WLAN.";
            devicesEmptyLabel.Visible = count == 0;

            List<string> keys = new List<string>();
            foreach (AdbDevice d in devices)
            {
                keys.Add(d.Key + "|" + (settings.HasDeviceProfile(settings.ProfileSerial(d)) ? "1" : "0"));
            }
            string newKey = string.Join("\n", keys.ToArray());

            if (newKey != shownDevicesKey)
            {
                ReplaceTiles(devices);
                shownDevicesKey = newKey;
                RefreshProfileSelector();
                RefreshAppsDeviceSelector();
                RefreshStayAwakeHint();
                RebuildTrayMenu();
            }

            LoadDeviceInfos();

            if (settings.AutoMirrorUsb && newlyAttachedUsb.Count > 0)
            {
                foreach (AdbDevice d in newlyAttachedUsb)
                {
                    StartMirror(d);
                }
            }
            if (settings.AutoMirrorWifi)
            {
                foreach (AdbDevice d in newlyConnectedWifi)
                {
                    string serial = d.Serial;
                    // After a short dropout the window may still be open: do not bring it to the front.
                    if (!sessions.Exists(delegate(MirrorSession s) { return s.Serial == serial; })) StartMirror(d);
                }
            }
            AutoConnectWifiAsync();
        }

        // Reads battery, Android version and resolution once per connection. Quiet: without them, the tile just shows less.
        private void LoadDeviceInfos()
        {
            HashSet<string> ready = new HashSet<string>();
            foreach (AdbDevice d in lastDevices)
            {
                if (!d.IsReady) continue;
                ready.Add(d.Serial);
                if (deviceInfos.ContainsKey(d.Serial)) continue;
                deviceInfos[d.Serial] = null;
                string serial = d.Serial;
                ThreadPool.QueueUserWorkItem(delegate
                {
                    DeviceInfo info;
                    try
                    {
                        info = AdbHelpers.ParseDeviceInfo(RunAdb("-s \"" + serial + "\" shell \"" + AdbHelpers.DeviceInfoCommand + "\""));
                    }
                    catch (Exception ex)
                    {
                        sessionLog.Add("ADB", "Geräteinfos von " + serial + ": " + ex.Message);
                        return;
                    }
                    SafeUiInvoke(delegate
                    {
                        if (!deviceInfos.ContainsKey(serial)) return;
                        deviceInfos[serial] = info;
                        UpdateTileState(serial);
                    });
                });
            }
            foreach (string serial in new List<string>(deviceInfos.Keys))
            {
                if (!ready.Contains(serial)) deviceInfos.Remove(serial);
            }
        }

        // Shows the device information and the running transfer on the tiles of a device.
        private void UpdateTileState(string serial)
        {
            foreach (Control control in deviceTiles.Controls)
            {
                if ((string)control.Tag == serial) ApplyTileState((DeviceTile)control, serial);
            }
        }

        private void ApplyTileState(DeviceTile tile, string serial)
        {
            DeviceInfo info;
            if (deviceInfos.TryGetValue(serial, out info) && info != null) tile.SetInfo(info.Summary);
            KeyValuePair<string, int> transfer;
            bool running = transfers.TryGetValue(serial, out transfer);
            tile.SetTransfer(running ? transfer.Key : null, transfer.Value);
        }

        private void ShowTransfer(string serial, string text, int percent)
        {
            transfers[serial] = new KeyValuePair<string, int>(text, percent);
            UpdateTileState(serial);
        }

        // Installs dropped APK files and copies all other files to the device, one after the other.
        private void SendFilesAsync(AdbDevice device, string[] files)
        {
            string serial = device.Serial;
            if (transfers.ContainsKey(serial)) return;
            ShowTransfer(serial, "Übertragung startet...", 0);

            ThreadPool.QueueUserWorkItem(delegate
            {
                List<string> done = new List<string>();
                List<string> failed = new List<string>();
                for (int i = 0; i < files.Length; i++)
                {
                    string file = files[i];
                    string label = (files.Length > 1 ? (i + 1) + "/" + files.Length + " " : "")
                        + (Transfers.IsApk(file) ? "Installiere " : "Kopiere ") + Path.GetFileName(file);
                    Action<int> show = delegate(int percent)
                    {
                        SafeUiInvoke(delegate { ShowTransfer(serial, percent > 0 ? percent + " % · " + label : label, percent); });
                    };
                    show(0);
                    try
                    {
                        done.Add(Transfers.Send(ToolPath("adb"), AppDir, serial, file, show));
                        sessionLog.Add(device.DisplayName, done[done.Count - 1]);
                    }
                    catch (Exception ex)
                    {
                        failed.Add(Path.GetFileName(file) + ": " + ex.Message);
                        sessionLog.Add(device.DisplayName, "Übertragung fehlgeschlagen: " + failed[failed.Count - 1]);
                    }
                }

                SafeUiInvoke(delegate
                {
                    transfers.Remove(serial);
                    UpdateTileState(serial);
                    string text = done.Count == 1 ? done[0] + "." : done.Count > 1 ? done.Count + " Dateien übertragen." : "";
                    if (failed.Count > 0) text = (text + " Fehlgeschlagen: " + string.Join(" – ", failed.ToArray())).Trim();
                    ShowCaptureStatus(device.DisplayName + ": " + text, failed.Count > 0 ? Theme.Danger : Theme.Success, null);
                });
            });
        }

        // Connects recently used Wi-Fi devices again. Quiet: an unreachable device is not an error here.
        private void AutoConnectWifiAsync()
        {
            if (!settings.AutoConnectWifi || autoConnectingWifi || connectingWifi || switchingWifi) return;
            List<string> due = wifiReconnect.Due(settings.RecentWifi, lastDevices, DateTime.UtcNow);
            if (due.Count == 0) return;
            autoConnectingWifi = true;

            ThreadPool.QueueUserWorkItem(delegate
            {
                foreach (string address in due)
                {
                    try
                    {
                        if (AdbHelpers.IsConnectSuccess(RunAdb("connect \"" + address + "\"")))
                            sessionLog.Add("WLAN", "Automatisch verbunden: " + address);
                    }
                    catch (Exception ex)
                    {
                        sessionLog.Add("WLAN", address + ": " + ex.Message);
                    }
                }
                SafeUiInvoke(delegate
                {
                    autoConnectingWifi = false;
                    foreach (string address in due) wifiReconnect.Tried(address, DateTime.UtcNow);
                    PollDevicesAsync();
                });
            });
        }

        private void ReplaceTiles(List<AdbDevice> devices)
        {
            List<Control> tiles = new List<Control>();
            foreach (AdbDevice device in devices)
            {
                AdbDevice captured = device;
                string profileSerial = settings.ProfileSerial(captured);
                bool custom = settings.HasDeviceProfile(profileSerial);
                bool active = false;
                bool mirroring = false;
                bool recording = false;
                foreach (MirrorSession session in sessions)
                {
                    if (!string.Equals(session.Serial, captured.Serial, StringComparison.OrdinalIgnoreCase)) continue;
                    active = true;
                    if (session.Kind == SessionKind.Mirror) mirroring = true;
                    if (session.RecordPath != null) recording = true;
                }
                Action stop = null;
                if (active) stop = delegate { StopSessions(captured.Serial); };
                DeviceTile tile = new DeviceTile(
                    captured,
                    custom,
                    delegate { StartMirror(captured); },
                    delegate { OpenProfileSettingsFor(profileSerial, captured.DisplayName); },
                    delegate
                    {
                        if (captured.IsWireless) DisconnectWifiDeviceAsync(captured);
                        else SwitchDeviceToWifiAsync(captured);
                    },
                    stop,
                    mirroring,
                    delegate { TakeScreenshotAsync(captured); },
                    delegate { StartMirror(captured, true); },
                    recording,
                    delegate(string[] files) { SendFilesAsync(captured, files); });
                tile.Tag = captured.Serial;
                ApplyTileState(tile, captured.Serial);
                tiles.Add(tile);
            }
            deviceTiles.Visible = devices.Count > 0;
            deviceTiles.ReplaceTiles(tiles);
        }

        // Startet scrcpy oder holt das Fenster nach vorne, wenn genau das schon laeuft.
        private void StartSession(MirrorSession session, string args)
        {
            foreach (MirrorSession running in sessions)
            {
                if (running.Key == session.Key && !running.StopRequested)
                {
                    running.Focus();
                    return;
                }
            }
            session.Log = sessionLog;
            sessionLog.Add(session.Label, "scrcpy " + args);
            session.Start(ToolPath("scrcpy"), args, AppDir, delegate(MirrorSession ended, int exitCode)
            {
                SafeUiInvoke(delegate { OnSessionExited(ended, exitCode); });
            });
            sessions.Add(session);
            // Verzoegert: Der Aufruf kommt oft aus dem Klick auf eine Kachel, die hier ersetzt wird.
            SafeUiInvoke(RefreshSessionUi);
        }

        private void StopSessions(string serial)
        {
            foreach (MirrorSession session in sessions)
            {
                if (string.Equals(session.Serial, serial, StringComparison.OrdinalIgnoreCase)) session.Stop();
            }
        }

        private void RefreshSessionUi()
        {
            ReplaceTiles(lastDevices);
            RebuildTrayMenu();
        }

        private void OnSessionExited(MirrorSession session, int exitCode)
        {
            sessions.Remove(session);
            RefreshSessionUi();
            sessionLog.Add(session.Label, "Beendet (Code " + exitCode + ")");
            ShowRecordingResult(session);
            if (exitCode == 0 || session.StopRequested) return;

            // 2 = connection lost. If the device is already back, the next poll must see it as new: it was not
            // mirrored again as long as this window was still open.
            if (exitCode == 2)
            {
                foreach (AdbDevice d in lastDevices)
                {
                    if (d.Serial == session.Serial) knownReadyHardware.Remove(d.HardwareKey);
                }
            }

            string message = session.Label + ": " + MirrorSession.DescribeFailure(exitCode, session.GetErrorLines());
            ShowError(session.Kind == SessionKind.App ? appsStatusLabel
                : session.Kind == SessionKind.Camera ? cameraErrorLabel : actionErrorLabel, message);
        }

        private void ShowError(Label target, string message)
        {
            target.Text = message;
            target.ForeColor = Theme.Danger;
            target.Visible = true;

            // Im Tray oder auf einer anderen Seite (Visible ist dann false) waere die Meldung nicht zu sehen.
            if (WindowState == FormWindowState.Minimized || !target.Visible)
            {
                trayIcon.ShowBalloonTip(5000, "YFMirror", message, ToolTipIcon.Error);
            }
        }

        private void StartMirror(AdbDevice device)
        {
            StartMirror(device, false);
        }

        private void StartMirror(AdbDevice device, bool record)
        {
            actionErrorLabel.Visible = false;
            if (!device.IsReady)
            {
                actionErrorLabel.Text = "Gerät ist im Zustand \"" + device.State + "\" – bitte zuerst USB-Debugging am Gerät bestätigen.";
                actionErrorLabel.Visible = true;
                return;
            }

            try
            {
                MirrorProfile profile = settings.GetEffectiveProfile(settings.ProfileSerial(device));
                string args = profile.BuildScrcpyArgs(device);
                MirrorSession session = new MirrorSession(device.Serial, SessionKind.Mirror, "", device.DisplayName);
                if (record)
                {
                    session.RecordPath = Captures.NewFile(settings.EffectiveRecordFolder, device.DisplayName, settings.RecordMp4 ? ".mp4" : ".mkv", DateTime.Now);
                    args += MirrorProfile.RecordArgs(session.RecordPath);
                }
                StartSession(session, args);
            }
            catch (Exception ex)
            {
                actionErrorLabel.Text = "Spiegelung konnte nicht gestartet werden: " + ex.Message;
                actionErrorLabel.Visible = true;
            }
        }

        private void ConnectWifiAsync()
        {
            ConnectWifiAddressAsync(wifiAddressBox.Value, null);
        }

        private void ConnectWifiAddressAsync(string address, string friendlyName)
        {
            if (connectingWifi) return;
            if (string.IsNullOrEmpty(address))
            {
                wifiStatusLabel.Text = "Bitte zuerst IP-Adresse und Port eingeben.";
                wifiStatusLabel.ForeColor = Theme.Warning;
                wifiStatusLabel.Visible = true;
                return;
            }

            connectingWifi = true;
            wifiConnectButton.Enabled = false;
            wifiConnectButton.Text = "Verbindet...";
            wifiStatusLabel.Text = "Verbinde mit " + address + "...";
            wifiStatusLabel.ForeColor = Theme.Muted;
            wifiStatusLabel.Visible = true;

            ThreadPool.QueueUserWorkItem(delegate
            {
                string resultText;
                bool ok = false;
                try
                {
                    resultText = RunAdb("connect \"" + address + "\"").Trim();
                    ok = AdbHelpers.IsConnectSuccess(resultText);
                }
                catch (Exception ex)
                {
                    resultText = "Verbindung fehlgeschlagen: " + ex.Message;
                }

                SafeUiInvoke(delegate
                {
                    connectingWifi = false;
                    wifiConnectButton.Enabled = true;
                    wifiConnectButton.Text = "Verbinden";
                    wifiStatusLabel.Text = string.IsNullOrEmpty(resultText) ? "Keine Antwort von ADB." : resultText;
                    wifiStatusLabel.ForeColor = ok ? Theme.Success : Theme.Danger;
                    wifiStatusLabel.Visible = true;
                    if (ok)
                    {
                        settings.AddRecentWifi(address, friendlyName);
                        settings.Save();
                        RefreshRecentWifiUi();
                        PollDevicesAsync();
                    }
                });
            });
        }

        private void SwitchDeviceToWifiAsync(AdbDevice device)
        {
            if (switchingWifi || !device.IsReady) return;
            switchingWifi = true;
            wifiStatusLabel.Text = "Stelle " + device.DisplayName + " auf WLAN um (IP ermitteln & Port 5555 aktivieren)...";
            wifiStatusLabel.ForeColor = Theme.Muted;
            wifiStatusLabel.Visible = true;

            ThreadPool.QueueUserWorkItem(delegate
            {
                string ip = null;
                string connectOut = null;
                string err = null;
                bool ok = false;
                try
                {
                    string routeOut = RunAdb("-s \"" + device.Serial + "\" shell ip route");
                    ip = AdbHelpers.ParseWifiIp(routeOut);
                    if (string.IsNullOrEmpty(ip))
                    {
                        string addrOut = RunAdb("-s \"" + device.Serial + "\" shell ip -f inet addr show wlan0");
                        ip = AdbHelpers.ParseWifiIp(addrOut);
                    }
                    if (string.IsNullOrEmpty(ip))
                    {
                        err = "Konnte keine WLAN-IP auf " + device.DisplayName + " finden. Ist das Gerät im selben WLAN?";
                    }
                    else
                    {
                        RunAdb("-s \"" + device.Serial + "\" tcpip 5555");
                        Thread.Sleep(1200);
                        string target = ip + ":5555";
                        connectOut = RunAdb("connect \"" + target + "\"").Trim();
                        ok = AdbHelpers.IsConnectSuccess(connectOut);
                        if (!ok)
                        {
                            // Ein zweiter kurzer Versuch, falls adbd auf dem Handy etwas laenger brauchte
                            Thread.Sleep(1000);
                            connectOut = RunAdb("connect \"" + target + "\"").Trim();
                            ok = AdbHelpers.IsConnectSuccess(connectOut);
                        }
                    }
                }
                catch (Exception ex)
                {
                    err = "WLAN-Wechsel fehlgeschlagen: " + ex.Message;
                }

                SafeUiInvoke(delegate
                {
                    switchingWifi = false;
                    if (ok && !string.IsNullOrEmpty(ip))
                    {
                        string addr = ip + ":5555";
                        wifiStatusLabel.Text = "Verbunden mit " + addr + " (" + device.DisplayName + ") – USB-Kabel kann jetzt abgezogen werden.";
                        wifiStatusLabel.ForeColor = Theme.Success;
                        wifiStatusLabel.Visible = true;
                        settings.AddRecentWifi(addr, device.DisplayName);
                        settings.Save();
                        RefreshRecentWifiUi();
                        PollDevicesAsync();
                    }
                    else
                    {
                        wifiStatusLabel.Text = !string.IsNullOrEmpty(err) ? err : (string.IsNullOrEmpty(connectOut) ? "WLAN-Verbindung fehlgeschlagen." : connectOut);
                        wifiStatusLabel.ForeColor = Theme.Danger;
                        wifiStatusLabel.Visible = true;
                    }
                });
            });
        }

        private void DisconnectWifiDeviceAsync(AdbDevice device)
        {
            if (settings.PauseWifi(device.Serial)) settings.Save();
            wifiStatusLabel.Text = "Trenne " + device.Serial + "...";
            wifiStatusLabel.ForeColor = Theme.Muted;
            wifiStatusLabel.Visible = true;

            ThreadPool.QueueUserWorkItem(delegate
            {
                string outText;
                try
                {
                    outText = RunAdb("disconnect \"" + device.Serial + "\"").Trim();
                }
                catch (Exception ex)
                {
                    outText = "Trennen fehlgeschlagen: " + ex.Message;
                }

                SafeUiInvoke(delegate
                {
                    wifiStatusLabel.Text = string.IsNullOrEmpty(outText) ? "WLAN-Verbindung getrennt." : outText;
                    wifiStatusLabel.ForeColor = Theme.Muted;
                    wifiStatusLabel.Visible = true;
                    PollDevicesAsync();
                });
            });
        }

        // Waits until the device announces its address after pairing, and connects it. Returns the address,
        // "" if adb connected the device itself, or null if it was not found.
        private static string ConnectPairedDevice(string pairOutput, string pairAddress)
        {
            string guid = AdbHelpers.ParsePairGuid(pairOutput);
            string seen = null;
            for (int i = 0; i < 10; i++)
            {
                Thread.Sleep(1000);
                foreach (AdbDevice d in AdbHelpers.ParseDeviceList(RunAdb("devices -l")))
                {
                    if (guid != null && d.IsReady && d.Serial.StartsWith(guid + ".", StringComparison.Ordinal)) return "";
                }
                MdnsEntry entry = AdbHelpers.FindPaired(AdbHelpers.ParseMdnsServices(RunAdb("mdns services")), guid, pairAddress);
                if (entry == null) continue;
                // adb usually connects a paired device itself: only step in if it has not done so a second later.
                if (seen != entry.Address)
                {
                    seen = entry.Address;
                    continue;
                }
                if (AdbHelpers.IsConnectSuccess(RunAdb("connect \"" + entry.Address + "\""))) return entry.Address;
            }
            return null;
        }

        private void PairWifiAsync()
        {
            if (pairingWifi) return;
            string addr = pairAddressBox.Value;
            string code = pairCodeBox.Value;
            if (string.IsNullOrEmpty(addr) || string.IsNullOrEmpty(code))
            {
                pairStatusLabel.Text = "Bitte Pairing-Adresse (IP:Port) und 6-stelligen Code eingeben.";
                pairStatusLabel.ForeColor = Theme.Warning;
                pairStatusLabel.Visible = true;
                return;
            }

            pairingWifi = true;
            pairButton.Enabled = false;
            pairButton.Text = "Koppelt...";
            pairStatusLabel.Text = "Kopple mit " + addr + "...";
            pairStatusLabel.ForeColor = Theme.Muted;
            pairStatusLabel.Visible = true;

            ThreadPool.QueueUserWorkItem(delegate
            {
                string resultText;
                bool ok = false;
                string connected = null;
                try
                {
                    resultText = RunAdb("pair \"" + addr + "\" \"" + code + "\"").Trim();
                    ok = resultText.IndexOf("Successfully paired", StringComparison.OrdinalIgnoreCase) >= 0;
                }
                catch (Exception ex)
                {
                    resultText = "Pairing fehlgeschlagen: " + ex.Message;
                }
                if (ok)
                {
                    SafeUiInvoke(delegate { pairStatusLabel.Text = "Gekoppelt. Verbinde..."; });
                    try
                    {
                        connected = ConnectPairedDevice(resultText, addr);
                    }
                    catch (Exception ex)
                    {
                        sessionLog.Add("WLAN", "Verbinden nach dem Koppeln fehlgeschlagen: " + ex.Message);
                    }
                }

                SafeUiInvoke(delegate
                {
                    pairingWifi = false;
                    pairButton.Enabled = true;
                    pairButton.Text = "Koppeln";
                    pairStatusLabel.Text = connected != null
                        ? "Gekoppelt und verbunden."
                        : ok ? "Gekoppelt, aber das Gerät wurde im Netzwerk nicht gefunden. Verbinde es oben mit der Adresse, die unter „WLAN-Debugging“ am Handy steht."
                        : (string.IsNullOrEmpty(resultText) ? "Keine Antwort von ADB." : resultText);
                    pairStatusLabel.ForeColor = connected != null ? Theme.Success : ok ? Theme.Warning : Theme.Danger;
                    pairStatusLabel.Visible = true;
                    if (!string.IsNullOrEmpty(connected))
                    {
                        settings.AddRecentWifi(connected, null);
                        settings.Save();
                        RefreshRecentWifiUi();
                    }
                    if (ok)
                    {
                        PollDevicesAsync();
                    }
                });
            });
        }

        private void ScanMdnsAsync()
        {
            if (scanningMdns) return;
            scanningMdns = true;
            scanMdnsButton.Enabled = false;
            scanMdnsButton.Text = "Scannt...";
            wifiStatusLabel.Text = "Suche WLAN-Debugging-Geräte per mDNS...";
            wifiStatusLabel.ForeColor = Theme.Muted;
            wifiStatusLabel.Visible = true;

            ThreadPool.QueueUserWorkItem(delegate
            {
                List<MdnsEntry> found = new List<MdnsEntry>();
                string err = null;
                try
                {
                    string output = RunAdb("mdns services");
                    found = AdbHelpers.ParseMdnsServices(output);
                }
                catch (Exception ex)
                {
                    err = "mDNS-Scan fehlgeschlagen: " + ex.Message;
                }

                SafeUiInvoke(delegate
                {
                    scanningMdns = false;
                    scanMdnsButton.Enabled = true;
                    scanMdnsButton.Text = "Netzwerk scannen (mDNS)";

                    List<Control> tiles = new List<Control>();

                    if (err != null)
                    {
                        wifiStatusLabel.Text = err;
                        wifiStatusLabel.ForeColor = Theme.Danger;
                        mdnsResultsFlow.Visible = false;
                    }
                    else if (found.Count == 0)
                    {
                        wifiStatusLabel.Text = "Keine WLAN-Debugging-Dienste per mDNS gefunden. Stelle sicher, dass WLAN-Debugging am Handy aktiv ist.";
                        wifiStatusLabel.ForeColor = Theme.Muted;
                        mdnsResultsFlow.Visible = false;
                    }
                    else
                    {
                        wifiStatusLabel.Text = found.Count + " mDNS-Dienst(e) gefunden – anklicken zum Verbinden oder Koppeln:";
                        wifiStatusLabel.ForeColor = Theme.Success;
                        foreach (MdnsEntry entry in found)
                        {
                            MdnsEntry captured = entry;
                            string text = (captured.IsPairing ? "Koppeln: " : "Verbinden: ") + captured.Address;
                            PillButton btn = new PillButton(text, ButtonKind.Secondary, delegate
                            {
                                if (captured.IsPairing)
                                {
                                    pairAddressBox.Value = captured.Address;
                                    pairCodeBox.Focus();
                                }
                                else
                                {
                                    ConnectWifiAddressAsync(captured.Address, null);
                                }
                            }, true);
                            tiles.Add(btn);
                        }
                        mdnsResultsFlow.Visible = true;
                    }
                    mdnsResultsFlow.ReplaceTiles(tiles);
                });
            });
        }

        private void RefreshRecentWifiUi()
        {
            List<Control> tiles = new List<Control>();

            foreach (WifiEntry w in settings.RecentWifi)
            {
                WifiEntry captured = w;
                string label = string.IsNullOrEmpty(captured.Name)
                    ? captured.Address
                    : captured.Name + " · " + captured.Address;
                PillButton btn = new PillButton(label, ButtonKind.Secondary, delegate
                {
                    ConnectWifiAddressAsync(captured.Address, captured.Name);
                }, true);
                tiles.Add(btn);
            }

            bool hasAny = settings.RecentWifi.Count > 0;
            recentWifiLabel.Visible = hasAny;
            recentWifiFlow.Visible = hasAny;
            clearRecentWifiButton.Visible = hasAny;
            recentWifiFlow.ReplaceTiles(tiles);
        }

        private void ClearRecentWifi()
        {
            settings.RecentWifi.Clear();
            settings.Save();
            RefreshRecentWifiUi();
        }
    }
}
