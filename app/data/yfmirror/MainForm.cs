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
        private const string UpdatesPageId = "updates";
        private const string AddressPlaceholder = "IP-Adresse:Port, z. B. 192.168.0.24:5555";
        private const string PairAddressPlaceholder = "Pairing IP:Port, z. B. 192.168.0.24:37123";
        private const string PairCodePlaceholder = "6-stelliger Code";
        private const string AppSearchPlaceholder = "App filtern (Name oder Paketname)...";

        private static readonly string AppDir = AppDomain.CurrentDomain.BaseDirectory;
        private static readonly Regex DeviceLine = new Regex(@"^(\S+)\s+(device|unauthorized|authorizing|offline)\b(.*)$");
        private static readonly Regex ModelRegex = new Regex(@"model:(\S+)");

        private readonly string currentVersion;
        private readonly AppSettings settings;
        private readonly bool startHidden;
        private readonly List<NavPage> pages = new List<NavPage>();
        // Laufende scrcpy-Prozesse; nur auf dem UI-Thread lesen und aendern.
        private readonly List<MirrorSession> sessions = new List<MirrorSession>();
        private readonly HashSet<string> knownReadyUsb = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Sidebar
        private readonly NavButton devicesNavButton;
        private readonly NavButton appsNavButton;
        private readonly NavButton settingsNavButton;
        private readonly NavButton updatesNavButton;
        private readonly Label sidebarStatusLabel;
        private readonly Label sidebarCountLabel;

        // Tray
        private readonly NotifyIcon trayIcon;
        private readonly ContextMenuStrip trayMenu;

        // Devices page
        private readonly Card updateBannerCard;
        private readonly Label updateBannerText;
        private readonly AccentProgressBar updateBannerProgress;
        private readonly PillButton bannerInstallButton;
        private readonly PillButton bannerBrowserButton;
        private readonly TileFlow deviceTiles;
        private readonly Label devicesEmptyLabel;
        private readonly Label actionErrorLabel;
        private readonly Label activeModeSummaryLabel;
        private readonly PillButton refreshButton;
        private readonly TextBox wifiAddressBox;
        private readonly PillButton wifiConnectButton;
        private readonly PillButton scanMdnsButton;
        private readonly Label wifiStatusLabel;
        private readonly TileFlow recentWifiFlow;
        private readonly Label recentWifiLabel;
        private readonly PillButton clearRecentWifiButton;
        private readonly TileFlow mdnsResultsFlow;
        private readonly TextBox pairAddressBox;
        private readonly TextBox pairCodeBox;
        private readonly PillButton pairButton;
        private readonly Label pairStatusLabel;

        // Apps & Camera page
        private readonly TileFlow appsDeviceFlow;
        private readonly Label appsDeviceHintLabel;
        private readonly ChoicePill camBackButton;
        private readonly ChoicePill camFrontButton;
        private readonly ChoicePill camExternalButton;
        private readonly ChoicePill camFpsAutoButton;
        private readonly ChoicePill camFps30Button;
        private readonly ChoicePill camFps60Button;
        private readonly ToggleSwitch camMicSwitch;
        private readonly PillButton startCameraButton;
        private readonly Label cameraErrorLabel;
        private readonly TileFlow pinnedAppsFlow;
        private readonly Label pinnedAppsLabel;
        private readonly PillButton loadAppsButton;
        private readonly TextBox appSearchBox;
        private readonly ToggleSwitch appForceStopSwitch;
        private readonly ToggleSwitch showSystemAppsSwitch;
        private readonly Label appsStatusLabel;
        private readonly TileFlow appsListFlow;
        private string selectedAppsDeviceSerial = null;
        private string selectedCameraFacing = "back";
        private int selectedCameraFps = 0;
        private List<DeviceAppEntry> loadedApps = new List<DeviceAppEntry>();
        private string loadedAppsSerial = null;
        private bool loadingApps;
        private bool pairingWifi;
        private bool scanningMdns;
        private bool switchingWifi;
        private bool pairAddrPlaceholderActive = true;
        private bool pairCodePlaceholderActive = true;
        private bool appSearchPlaceholderActive = true;

        // Settings page - Profile selector
        private readonly TileFlow profileSelectorFlow;
        private readonly Label profileHintLabel;
        private readonly PillButton resetProfileButton;
        private string selectedProfileSerial = null; // null = global default

        // Settings page - Display
        private readonly ToggleSwitch fullscreenSwitch;
        private readonly ChoicePill modeLetterboxButton;
        private readonly ChoicePill modeCoverButton;
        private readonly ChoicePill modeStretchedButton;
        private readonly ChoicePill modeVirtualButton;
        private readonly Label modeDescriptionLabel;

        // Settings page - Video quality
        private readonly ChoicePill sizeOrigButton;
        private readonly ChoicePill size1920Button;
        private readonly ChoicePill size1600Button;
        private readonly ChoicePill size1280Button;
        private readonly ChoicePill fpsAutoButton;
        private readonly ChoicePill fps60Button;
        private readonly ChoicePill fps90Button;
        private readonly ChoicePill fps120Button;
        private readonly ChoicePill bitAutoButton;
        private readonly ChoicePill bit4Button;
        private readonly ChoicePill bit12Button;
        private readonly ChoicePill bit16Button;
        private readonly ChoicePill bit24Button;
        private readonly ChoicePill codecH264Button;
        private readonly ChoicePill codecH265Button;
        private readonly ChoicePill codecAv1Button;

        // Settings page - Audio & Comfort
        private readonly ChoicePill audioOutputButton;
        private readonly ChoicePill audioDupButton;
        private readonly ChoicePill audioMicButton;
        private readonly ChoicePill audioOffButton;
        private readonly Label audioDescriptionLabel;
        private readonly ToggleSwitch turnScreenOffSwitch;
        private readonly ToggleSwitch stayAwakeSwitch;
        private readonly ToggleSwitch alwaysOnTopSwitch;
        private readonly ToggleSwitch borderlessSwitch;
        private readonly ToggleSwitch uhidKeyboardSwitch;

        // Settings page - System-Tray & Automatik
        private readonly ToggleSwitch minimizeToTraySwitch;
        private readonly ToggleSwitch startMinimizedSwitch;
        private readonly ToggleSwitch autoStartWindowsSwitch;
        private readonly ToggleSwitch autoMirrorUsbSwitch;

        // Updates page
        private readonly Label updateStatusLabel;
        private readonly Label updateDetailLabel;
        private readonly AccentProgressBar updatePageProgress;
        private readonly PillButton downloadUpdateButton;
        private readonly PillButton openReleaseBrowserButton;
        private readonly PillButton checkUpdatesButton;
        private UpdateCheckResult latestUpdateResult;
        private bool installingUpdate;

        private readonly System.Windows.Forms.Timer pollTimer;
        private readonly System.Windows.Forms.Timer autoUpdateTimer;

        private List<AdbDevice> lastDevices = new List<AdbDevice>();
        private bool hasInitialDevicePoll;
        private bool pollingDevices;
        private bool checkingUpdates;
        private bool connectingWifi;
        private bool bannerDismissed;
        private bool trayTipShown;
        private bool exiting;
        private bool updatingSettingsUi;
        private string shownDevicesKey = "";
        private string latestReleaseUrl = "https://github.com/" + UpdateChecker.PrimaryRepo + "/releases";
        private bool placeholderActive = true;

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
            trayMenu = new ContextMenuStrip
            {
                Renderer = new DarkMenuRenderer(),
                ShowImageMargin = true,
                Font = new Font("Segoe UI", 9.5f),
                BackColor = Theme.Card,
                ForeColor = Theme.Text
            };
            trayIcon = new NotifyIcon
            {
                Icon = appIcon ?? SystemIcons.Application,
                Text = "YFMirror",
                ContextMenuStrip = trayMenu,
                Visible = true
            };
            trayIcon.DoubleClick += delegate { RestoreFromTray(); };

            // --- Seitenleiste ---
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

            // --- Seite 1: Geraete ---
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
            activeModeSummaryLabel = Theme.Hint("", 660);
            activeModeSummaryLabel.Margin = Theme.Pad(0, 4, 0, 8);
            refreshButton = new PillButton("Aktualisieren", ButtonKind.Secondary, delegate
            {
                shownDevicesKey = "";
                PollDevicesAsync();
            });
            PillButton openDisplaySettingsButton = new PillButton("Einstellungen öffnen...", ButtonKind.Secondary, delegate
            {
                selectedProfileSerial = null;
                RefreshProfileSelector();
                RefreshSettingsUi();
                ShowPage(SettingsPageId);
            });

            // WLAN-Verbindungszeile im YFRemote-Stil
            wifiAddressBox = new TextBox
            {
                Font = new Font("Segoe UI", 11.5f),
                BackColor = Theme.Raised,
                ForeColor = Theme.Muted,
                BorderStyle = BorderStyle.None,
                Text = AddressPlaceholder,
                Dock = DockStyle.Fill
            };
            Panel addressField = new Panel
            {
                BackColor = Theme.Card,
                Padding = Theme.Pad(14, 8, 14, 6),
                Height = Theme.Px(40),
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Margin = Theme.Pad(0, 0, 10, 0),
                Cursor = Cursors.IBeam
            };
            addressField.Controls.Add(wifiAddressBox);
            addressField.Click += delegate { wifiAddressBox.Focus(); };
            addressField.Resize += delegate { addressField.Invalidate(); };
            addressField.Paint += delegate(object sender, PaintEventArgs pe)
            {
                pe.Graphics.Clear(Theme.Card);
                pe.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                RectangleF rect = new RectangleF(0.5f, 0.5f, addressField.Width - 1.5f, addressField.Height - 1.5f);
                using (GraphicsPath path = Theme.RoundedRectangle(rect, rect.Height / 2f))
                using (SolidBrush fill = new SolidBrush(Theme.Raised))
                using (Pen border = new Pen(wifiAddressBox.Focused ? Theme.Accent : Theme.Line))
                {
                    pe.Graphics.FillPath(fill, path);
                    pe.Graphics.DrawPath(border, path);
                }
            };
            wifiAddressBox.GotFocus += delegate
            {
                if (placeholderActive)
                {
                    placeholderActive = false;
                    wifiAddressBox.Text = "";
                    wifiAddressBox.ForeColor = Theme.Text;
                }
                addressField.Invalidate();
            };
            wifiAddressBox.LostFocus += delegate
            {
                if (string.IsNullOrEmpty(wifiAddressBox.Text.Trim()))
                {
                    placeholderActive = true;
                    wifiAddressBox.Text = AddressPlaceholder;
                    wifiAddressBox.ForeColor = Theme.Muted;
                }
                addressField.Invalidate();
            };
            wifiAddressBox.KeyDown += delegate(object sender, KeyEventArgs ke)
            {
                if (ke.KeyCode == Keys.Enter)
                {
                    ke.SuppressKeyPress = true;
                    ConnectWifiAsync();
                }
            };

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
            wifiRow.Controls.Add(addressField, 0, 0);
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
            Panel pairAddressField = CreatePillInput(PairAddressPlaceholder, out pairAddressBox,
                delegate { return pairAddrPlaceholderActive; },
                delegate(bool v) { pairAddrPlaceholderActive = v; },
                delegate { PairWifiAsync(); });
            Panel pairCodeField = CreatePillInput(PairCodePlaceholder, out pairCodeBox,
                delegate { return pairCodePlaceholderActive; },
                delegate(bool v) { pairCodePlaceholderActive = v; },
                delegate { PairWifiAsync(); });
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
            pairRow.Controls.Add(pairAddressField, 0, 0);
            pairRow.Controls.Add(pairCodeField, 1, 0);
            pairRow.Controls.Add(pairButton, 2, 0);

            pairStatusLabel = Theme.Hint("", 660);
            pairStatusLabel.Visible = false;

            Panel devicesPage = CreatePage(
                "Geräte",
                "Aktuell per USB oder WLAN verfügbare Android-Geräte direkt am PC spiegeln.",
                updateBannerCard,
                new Card(
                    "Verfügbare Geräte",
                    devicesEmptyLabel,
                    deviceTiles,
                    actionErrorLabel,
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
                    Theme.Hint("Am Handy unter Entwickleroptionen → WLAN-Debugging → „Gerät über Pairing-Code koppeln“ öffnen und Adresse + Code hier eintragen.", 660),
                    pairRow,
                    pairStatusLabel));

            // --- Seite 2: Apps & Kamera ---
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
            Panel appSearchField = CreatePillInput(AppSearchPlaceholder, out appSearchBox,
                delegate { return appSearchPlaceholderActive; },
                delegate(bool v) { appSearchPlaceholderActive = v; },
                delegate { RenderAppsList(); });
            appSearchBox.TextChanged += delegate { if (!appSearchPlaceholderActive) RenderAppsList(); };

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
            appToolbar.Controls.Add(appSearchField, 0, 0);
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

            Panel appsPage = CreatePage(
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

            // --- Seite 2: Einstellungen ---
            // Card 1: Geraete-Profile & Presets
            profileSelectorFlow = new TileFlow();
            profileHintLabel = Theme.Hint("", 660);
            profileHintLabel.Margin = Theme.Pad(0, 4, 0, 8);
            resetProfileButton = new PillButton("Auf Standard zurücksetzen", ButtonKind.Danger, ResetSelectedDeviceProfile, true);
            resetProfileButton.Visible = false;

            PillButton presetStandardBtn = new PillButton("Preset: Standard", ButtonKind.Secondary, delegate { ApplyPreset("standard"); }, true);
            PillButton presetGamingBtn = new PillButton("Preset: Gaming (120 FPS)", ButtonKind.Secondary, delegate { ApplyPreset("gaming"); }, true);
            PillButton presetWifiBtn = new PillButton("Preset: WLAN sparsam", ButtonKind.Secondary, delegate { ApplyPreset("wifi"); }, true);

            // Card 2: Anzeige & Vollbild
            fullscreenSwitch = new ToggleSwitch(
                "Im Vollbild starten",
                "Öffnet die Spiegelung direkt im Vollbild. Umschalten jederzeit mit F11 oder Alt+F.");
            fullscreenSwitch.CheckedChanged += delegate { EditProfile(delegate(MirrorProfile p) { p.StartFullscreen = fullscreenSwitch.Checked; }); };

            modeLetterboxButton = new ChoicePill("Einpassen", delegate { EditProfile(delegate(MirrorProfile p) { p.Mode = DisplayMode.Letterbox; }); });
            modeCoverButton = new ChoicePill("Ausfüllen (Zoom)", delegate { EditProfile(delegate(MirrorProfile p) { p.Mode = DisplayMode.Cover; }); });
            modeStretchedButton = new ChoicePill("Strecken", delegate { EditProfile(delegate(MirrorProfile p) { p.Mode = DisplayMode.Stretched; }); });
            modeVirtualButton = new ChoicePill("Virtuelles Display", delegate { EditProfile(delegate(MirrorProfile p) { p.Mode = DisplayMode.VirtualDisplay; }); });
            modeDescriptionLabel = Theme.Hint("", 660);
            modeDescriptionLabel.Margin = Theme.Pad(0, 2, 0, 4);

            // Card 3: Qualitaet & Video
            sizeOrigButton = new ChoicePill("Original", delegate { EditProfile(delegate(MirrorProfile p) { p.MaxSize = 0; }); });
            size1920Button = new ChoicePill("1920p", delegate { EditProfile(delegate(MirrorProfile p) { p.MaxSize = 1920; }); });
            size1600Button = new ChoicePill("1600p", delegate { EditProfile(delegate(MirrorProfile p) { p.MaxSize = 1600; }); });
            size1280Button = new ChoicePill("1280p", delegate { EditProfile(delegate(MirrorProfile p) { p.MaxSize = 1280; }); });

            fpsAutoButton = new ChoicePill("Standard", delegate { EditProfile(delegate(MirrorProfile p) { p.MaxFps = 0; }); });
            fps60Button = new ChoicePill("60 FPS", delegate { EditProfile(delegate(MirrorProfile p) { p.MaxFps = 60; }); });
            fps90Button = new ChoicePill("90 FPS", delegate { EditProfile(delegate(MirrorProfile p) { p.MaxFps = 90; }); });
            fps120Button = new ChoicePill("120 FPS", delegate { EditProfile(delegate(MirrorProfile p) { p.MaxFps = 120; }); });

            bitAutoButton = new ChoicePill("Standard (8M)", delegate { EditProfile(delegate(MirrorProfile p) { p.BitrateMbps = 0; }); });
            bit4Button = new ChoicePill("4 Mbit/s", delegate { EditProfile(delegate(MirrorProfile p) { p.BitrateMbps = 4; }); });
            bit12Button = new ChoicePill("12 Mbit/s", delegate { EditProfile(delegate(MirrorProfile p) { p.BitrateMbps = 12; }); });
            bit16Button = new ChoicePill("16 Mbit/s", delegate { EditProfile(delegate(MirrorProfile p) { p.BitrateMbps = 16; }); });
            bit24Button = new ChoicePill("24 Mbit/s", delegate { EditProfile(delegate(MirrorProfile p) { p.BitrateMbps = 24; }); });

            codecH264Button = new ChoicePill("H.264 (Standard)", delegate { EditProfile(delegate(MirrorProfile p) { p.Codec = VideoCodec.H264; }); });
            codecH265Button = new ChoicePill("H.265 (HEVC)", delegate { EditProfile(delegate(MirrorProfile p) { p.Codec = VideoCodec.H265; }); });
            codecAv1Button = new ChoicePill("AV1", delegate { EditProfile(delegate(MirrorProfile p) { p.Codec = VideoCodec.Av1; }); });

            // Card 4: Audio & Komfort
            audioOutputButton = new ChoicePill("Ausgabe", delegate { EditProfile(delegate(MirrorProfile p) { p.Audio = AudioMode.Output; }); });
            audioDupButton = new ChoicePill("Duplizieren", delegate { EditProfile(delegate(MirrorProfile p) { p.Audio = AudioMode.Duplicate; }); });
            audioMicButton = new ChoicePill("Mikrofon", delegate { EditProfile(delegate(MirrorProfile p) { p.Audio = AudioMode.Mic; }); });
            audioOffButton = new ChoicePill("Aus", delegate { EditProfile(delegate(MirrorProfile p) { p.Audio = AudioMode.Off; }); });
            audioDescriptionLabel = Theme.Hint("", 660);
            audioDescriptionLabel.Margin = Theme.Pad(0, 0, 0, 12);

            turnScreenOffSwitch = new ToggleSwitch(
                "Handy-Display beim Spiegeln ausschalten",
                "Schaltet den Bildschirm des Android-Geräts aus (spart Akku & schont OLED; mit Alt+O umschaltbar).");
            turnScreenOffSwitch.CheckedChanged += delegate { EditProfile(delegate(MirrorProfile p) { p.TurnScreenOff = turnScreenOffSwitch.Checked; }); };

            stayAwakeSwitch = new ToggleSwitch(
                "Gerät wach halten",
                "Verhindert automatisches Sperren während das Gerät per USB verbunden ist (--stay-awake).");
            stayAwakeSwitch.CheckedChanged += delegate { EditProfile(delegate(MirrorProfile p) { p.StayAwake = stayAwakeSwitch.Checked; }); };

            alwaysOnTopSwitch = new ToggleSwitch(
                "Fenster immer im Vordergrund",
                "Hält das Spiegelungsfenster über anderen Fenstern (--always-on-top).");
            alwaysOnTopSwitch.CheckedChanged += delegate { EditProfile(delegate(MirrorProfile p) { p.AlwaysOnTop = alwaysOnTopSwitch.Checked; }); };

            borderlessSwitch = new ToggleSwitch(
                "Rahmenloses Fenster",
                "Blendet Titelleiste und Fensterrahmen aus (--window-borderless).");
            borderlessSwitch.CheckedChanged += delegate { EditProfile(delegate(MirrorProfile p) { p.Borderless = borderlessSwitch.Checked; }); };

            uhidKeyboardSwitch = new ToggleSwitch(
                "Physische Tastatur (UHID)",
                "Simuliert eine echte USB-Tastatur für korrektes deutsches Tastaturlayout und Umlaute (--keyboard=uhid).");
            uhidKeyboardSwitch.CheckedChanged += delegate { EditProfile(delegate(MirrorProfile p) { p.UhidKeyboard = uhidKeyboardSwitch.Checked; }); };

            // Card 5: System-Tray & Automatik
            minimizeToTraySwitch = new ToggleSwitch(
                "Beim Schließen ins System-Tray minimieren",
                "Klick auf X versteckt YFMirror im Infobereich statt die App zu beenden. Komplett beenden über das Tray-Menü.");
            minimizeToTraySwitch.CheckedChanged += delegate
            {
                if (updatingSettingsUi) return;
                settings.MinimizeToTray = minimizeToTraySwitch.Checked;
                settings.Save();
            };

            startMinimizedSwitch = new ToggleSwitch(
                "Minimiert im System-Tray starten",
                "Startet YFMirror lautlos im Hintergrund im Infobereich (ideal zusammen mit Auto-Spiegeln).");
            startMinimizedSwitch.CheckedChanged += delegate
            {
                if (updatingSettingsUi) return;
                settings.StartMinimized = startMinimizedSwitch.Checked;
                settings.Save();
            };

            autoStartWindowsSwitch = new ToggleSwitch(
                "Mit Windows starten",
                "Startet YFMirror automatisch bei der Windows-Anmeldung minimiert im System-Tray.");
            autoStartWindowsSwitch.CheckedChanged += delegate
            {
                if (updatingSettingsUi) return;
                if (!AppSettings.SetWindowsAutoStart(autoStartWindowsSwitch.Checked))
                {
                    updatingSettingsUi = true;
                    autoStartWindowsSwitch.Checked = AppSettings.IsWindowsAutoStartEnabled();
                    updatingSettingsUi = false;
                }
            };

            autoMirrorUsbSwitch = new ToggleSwitch(
                "USB-Geräte automatisch spiegeln",
                "Startet die Spiegelung automatisch mit dem passenden Profil, sobald ein autorisiertes Android-Gerät per USB angesteckt wird.");
            autoMirrorUsbSwitch.CheckedChanged += delegate
            {
                if (updatingSettingsUi) return;
                settings.AutoMirrorUsb = autoMirrorUsbSwitch.Checked;
                settings.Save();
                RebuildTrayMenu();
                RefreshSettingsUi();
            };

            Panel settingsPage = CreatePage(
                "Einstellungen",
                "Geräte-Profile, Videoqualität, Audio, Komfort-Optionen und System-Tray-Verhalten.",
                new Card(
                    "Geräte-Profil & Schnell-Presets",
                    Theme.Hint("Wähle „Standard“ für alle Geräte oder ein einzelnes Gerät für eigene Einstellungen (z. B. Handy im Fenster, Tablet im Vollbild).", 660),
                    profileSelectorFlow,
                    profileHintLabel,
                    Theme.Row(presetStandardBtn, presetGamingBtn, presetWifiBtn, resetProfileButton)),
                new Card(
                    "Anzeige & Vollbild",
                    fullscreenSwitch,
                    Theme.FieldLabel("Anzeigemodus (gegen schwarze Balken)"),
                    Theme.Row(modeCoverButton, modeLetterboxButton, modeStretchedButton, modeVirtualButton),
                    modeDescriptionLabel),
                new Card(
                    "Qualität & Video",
                    Theme.FieldLabel("Maximale Auflösung"),
                    Theme.Row(sizeOrigButton, size1920Button, size1600Button, size1280Button),
                    Theme.FieldLabel("Bildrate (FPS-Limit)"),
                    Theme.Row(fpsAutoButton, fps60Button, fps90Button, fps120Button),
                    Theme.FieldLabel("Video-Bitrate"),
                    Theme.Row(bitAutoButton, bit4Button, bit12Button, bit16Button, bit24Button),
                    Theme.FieldLabel("Video-Codec"),
                    Theme.Row(codecH264Button, codecH265Button, codecAv1Button)),
                new Card(
                    "Audio & Komfort",
                    Theme.FieldLabel("Audio-Weiterleitung"),
                    Theme.Row(audioOutputButton, audioDupButton, audioMicButton, audioOffButton),
                    audioDescriptionLabel,
                    turnScreenOffSwitch,
                    stayAwakeSwitch,
                    alwaysOnTopSwitch,
                    borderlessSwitch,
                    uhidKeyboardSwitch),
                new Card(
                    "System-Tray & Automatik",
                    minimizeToTraySwitch,
                    startMinimizedSwitch,
                    autoStartWindowsSwitch,
                    autoMirrorUsbSwitch),
                new Card(
                    "Tastenkürzel im Spiegelungsfenster",
                    Theme.Hint(
                        "F11  oder  Alt + F  –  Vollbild umschalten\r\n" +
                        "Strg + Mausrad  oder  Alt + + / -  –  Live zoomen (100 % bis 400 %)\r\n" +
                        "Alt + 0  –  Zoom zurücksetzen (100 %)\r\n" +
                        "Alt + A  –  Anzeigemodus wechseln (Einpassen → Ausfüllen → Strecken)\r\n" +
                        "Alt + O  /  Alt + Shift + O  –  Handy-Display aus / wieder an",
                        660)));

            // --- Seite 3: Updates ---
            updateStatusLabel = new Label
            {
                AutoSize = true,
                Font = new Font("Segoe UI Semibold", 10.5f),
                ForeColor = Theme.Muted,
                Text = "Prüfe auf neue Versionen...",
                Margin = Theme.Pad(0, 0, 0, 4)
            };
            updateDetailLabel = Theme.Hint(
                "Installierte Version: " + UpdateChecker.FormatDisplayVersion(currentVersion),
                660);
            updatePageProgress = new AccentProgressBar { Visible = false };

            downloadUpdateButton = new PillButton("Jetzt aktualisieren", ButtonKind.Primary, InstallUpdateAsync);
            downloadUpdateButton.Visible = false;
            openReleaseBrowserButton = new PillButton("Im Browser öffnen", ButtonKind.Secondary, OpenLatestRelease);
            openReleaseBrowserButton.Visible = false;
            checkUpdatesButton = new PillButton("Jetzt prüfen", ButtonKind.Secondary, CheckUpdatesAsync);
            PillButton githubButton = new PillButton("GitHub Releases", ButtonKind.Secondary, OpenReleasesOverview);

            Panel updatesPage = CreatePage(
                "Updates",
                "Versionsstand, automatischer In-App-Updater und GitHub-Releases.",
                new Card(
                    "YFMirror-Version",
                    updateStatusLabel,
                    updateDetailLabel,
                    updatePageProgress,
                    Theme.Row(downloadUpdateButton, openReleaseBrowserButton, checkUpdatesButton, githubButton)),
                new Card(
                    "Über YFMirror",
                    Theme.Hint(
                        "YFMirror basiert auf scrcpy (Apache-2.0) mit eigener YF-Oberfläche im Stil von YFRemote, Geräte-Profilen, System-Tray-Modus und schwarzem Display-Padding.",
                        660)));

            // --- Content + Navigation zusammenbauen ---
            Panel content = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Background };
            devicesNavButton = AddPage(content, DevicesPageId, "Geräte", "\uE8EA", devicesPage);
            appsNavButton = AddPage(content, AppsPageId, "Apps & Kamera", "\uE71D", appsPage);
            settingsNavButton = AddPage(content, SettingsPageId, "Einstellungen", "\uE713", settingsPage);
            updatesNavButton = AddPage(content, UpdatesPageId, "Updates", "\uE895", updatesPage);

            TableLayoutPanel navigation = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                Padding = Theme.Pad(12, 20, 12, 16),
                BackColor = Theme.Inset
            };
            navigation.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            Panel spacer = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0), BackColor = Theme.Inset };
            Label sidebarHint = Theme.Hint("Gerät per USB oder WLAN verbinden und anklicken.", 190);
            sidebarHint.Margin = Theme.Pad(6, 0, 0, 0);

            Theme.AddRows(navigation,
                brand,
                devicesNavButton,
                appsNavButton,
                settingsNavButton,
                updatesNavButton,
                spacer,
                sidebarStatusLabel,
                sidebarCountLabel,
                sidebarHint);
            navigation.RowStyles[5] = new RowStyle(SizeType.Percent, 100f);

            Panel sidebar = new Panel
            {
                Dock = DockStyle.Left,
                Width = Theme.Px(228),
                BackColor = Theme.Inset
            };
            sidebar.Controls.Add(navigation);

            Controls.Add(content);
            Controls.Add(sidebar);

            pollTimer = new System.Windows.Forms.Timer { Interval = 2000 };
            pollTimer.Tick += delegate { PollDevicesAsync(); };

            autoUpdateTimer = new System.Windows.Forms.Timer { Interval = 6 * 60 * 60 * 1000 };
            autoUpdateTimer.Tick += delegate { CheckUpdatesAsync(); };

            RefreshProfileSelector();
            RefreshSettingsUi();
            RefreshRecentWifiUi();
            RefreshAppsDeviceSelector();
            RefreshCameraUi();
            RefreshPinnedAppsUi();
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
            else if (settings.PinnedApps.Count > 0)
            {
                AdbDevice targetDev = GetSelectedOrFirstReadyDevice();
                if (targetDev != null)
                {
                    ToolStripMenuItem appsRoot = new ToolStripMenuItem("Apps starten (" + targetDev.DisplayName + ")");
                    foreach (DeviceAppEntry app in settings.PinnedApps)
                    {
                        DeviceAppEntry capturedApp = app;
                        AdbDevice capturedDev = targetDev;
                        appsRoot.DropDownItems.Add(new ToolStripMenuItem(capturedApp.Name, null, delegate
                        {
                            LaunchAppOnDevice(capturedDev, capturedApp);
                        }));
                    }
                    trayMenu.Items.Add(appsRoot);
                }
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
                FlatStyle = FlatStyle.System,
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

        private static string ToolPath(string name)
        {
            string local = Path.Combine(AppDir, name + ".exe");
            return File.Exists(local) ? local : name;
        }

        private static string RunProcessCapture(string exe, string args)
        {
            ProcessStartInfo psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = AppDir
            };
            using (Process p = Process.Start(psi))
            {
                string stdout = p.StandardOutput.ReadToEnd();
                string stderr = p.StandardError.ReadToEnd();
                p.WaitForExit(5000);
                return string.IsNullOrEmpty(stdout) ? stderr : stdout;
            }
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
                    string output = RunProcessCapture(ToolPath("adb"), "devices -l");
                    string[] lines = output.Split(new char[] { '\n' });
                    foreach (string rawLine in lines)
                    {
                        Match m = DeviceLine.Match(rawLine.Trim());
                        if (!m.Success) continue;

                        string serial = m.Groups[1].Value;
                        string state = m.Groups[2].Value;
                        string extra = m.Groups[3].Value;
                        Match modelMatch = ModelRegex.Match(extra);
                        string displayName = modelMatch.Success
                            ? modelMatch.Groups[1].Value.Replace('_', ' ')
                            : serial;
                        bool wireless = serial.IndexOf(':') >= 0 || serial.IndexOf("_adb-tls-connect") >= 0;

                        devices.Add(new AdbDevice
                        {
                            Serial = serial,
                            State = state,
                            DisplayName = displayName,
                            IsWireless = wireless
                        });
                    }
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
                });
            });
        }

        private void ApplyDeviceList(List<AdbDevice> devices, string adbError)
        {
            if (adbError != null)
            {
                lastDevices = new List<AdbDevice>();
                sidebarStatusLabel.Text = "●  ADB nicht gefunden";
                sidebarStatusLabel.ForeColor = Theme.Danger;
                sidebarCountLabel.Text = "Keine Abfrage möglich";
                devicesNavButton.SetBadge(null, Theme.Success);

                devicesEmptyLabel.Text = adbError;
                devicesEmptyLabel.ForeColor = Theme.Danger;
                devicesEmptyLabel.Visible = true;
                ReplaceTiles(lastDevices);
                RebuildTrayMenu();
                shownDevicesKey = "__error__";
                return;
            }

            // Bekannte Namen fuer Geraete-Profile aktuell halten
            foreach (AdbDevice d in devices)
            {
                if (!string.IsNullOrEmpty(d.DisplayName))
                {
                    settings.DeviceNames[d.Serial] = d.DisplayName;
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
            knownReadyUsb.Clear();
            foreach (string s in currentReadyUsb) knownReadyUsb.Add(s);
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
                keys.Add(d.Key + "|" + (settings.HasDeviceProfile(d.Serial) ? "1" : "0"));
            }
            string newKey = string.Join("\n", keys.ToArray());

            if (newKey != shownDevicesKey)
            {
                ReplaceTiles(devices);
                shownDevicesKey = newKey;
                RefreshProfileSelector();
                RefreshAppsDeviceSelector();
                RefreshPinnedAppsUi();
                RebuildTrayMenu();
            }

            if (settings.AutoMirrorUsb && newlyAttachedUsb.Count > 0)
            {
                foreach (AdbDevice d in newlyAttachedUsb)
                {
                    StartMirror(d);
                }
            }
        }

        private void ReplaceTiles(List<AdbDevice> devices)
        {
            deviceTiles.SuspendLayout();
            try
            {
                List<Control> oldControls = new List<Control>();
                foreach (Control c in deviceTiles.Controls) oldControls.Add(c);
                deviceTiles.Controls.Clear();
                foreach (Control c in oldControls) c.Dispose();

                foreach (AdbDevice device in devices)
                {
                    AdbDevice captured = device;
                    bool custom = settings.HasDeviceProfile(captured.Serial);
                    bool active = false;
                    bool mirroring = false;
                    foreach (MirrorSession session in sessions)
                    {
                        if (!string.Equals(session.Serial, captured.Serial, StringComparison.OrdinalIgnoreCase)) continue;
                        active = true;
                        if (session.Kind == SessionKind.Mirror) mirroring = true;
                    }
                    Action stop = null;
                    if (active) stop = delegate { StopSessions(captured.Serial); };
                    DeviceTile tile = new DeviceTile(
                        captured,
                        custom,
                        delegate { StartMirror(captured); },
                        delegate { OpenProfileSettingsFor(captured.Serial, captured.DisplayName); },
                        delegate
                        {
                            if (captured.IsWireless) DisconnectWifiDeviceAsync(captured);
                            else SwitchDeviceToWifiAsync(captured);
                        },
                        stop,
                        mirroring);
                    deviceTiles.Controls.Add(tile);
                }

                deviceTiles.Visible = devices.Count > 0;
            }
            finally
            {
                deviceTiles.ResumeLayout(true);
            }
            if (deviceTiles.Parent != null)
            {
                deviceTiles.Parent.PerformLayout();
                if (deviceTiles.Parent.Parent != null)
                {
                    deviceTiles.Parent.Parent.PerformLayout();
                }
            }
        }

        private void OpenProfileSettingsFor(string serial, string displayName)
        {
            if (!string.IsNullOrEmpty(displayName))
            {
                settings.DeviceNames[serial] = displayName;
            }
            selectedProfileSerial = serial;
            RefreshProfileSelector();
            RefreshSettingsUi();
            ShowPage(SettingsPageId);
        }

        private string FriendlyNameForSerial(string serial)
        {
            string name;
            if (settings.DeviceNames.TryGetValue(serial, out name) && !string.IsNullOrEmpty(name))
            {
                return name;
            }
            foreach (AdbDevice d in lastDevices)
            {
                if (string.Equals(d.Serial, serial, StringComparison.OrdinalIgnoreCase))
                {
                    return d.DisplayName;
                }
            }
            return serial;
        }

        private void RefreshProfileSelector()
        {
            profileSelectorFlow.SuspendLayout();
            List<Control> old = new List<Control>();
            foreach (Control c in profileSelectorFlow.Controls) old.Add(c);
            profileSelectorFlow.Controls.Clear();
            foreach (Control c in old) c.Dispose();

            ChoicePill defaultPill = new ChoicePill("Standard (alle Geräte)", delegate
            {
                selectedProfileSerial = null;
                RefreshProfileSelector();
                RefreshSettingsUi();
            })
            {
                Selected = (selectedProfileSerial == null)
            };
            profileSelectorFlow.Controls.Add(defaultPill);

            // Alle verbundenen + gespeicherten Geraete sammeln
            List<string> serials = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (AdbDevice d in lastDevices)
            {
                if (seen.Add(d.Serial)) serials.Add(d.Serial);
            }
            foreach (string savedSerial in settings.DeviceProfiles.Keys)
            {
                if (seen.Add(savedSerial)) serials.Add(savedSerial);
            }
            if (selectedProfileSerial != null && seen.Add(selectedProfileSerial))
            {
                serials.Add(selectedProfileSerial);
            }

            foreach (string serial in serials)
            {
                string captured = serial;
                string label = FriendlyNameForSerial(captured);
                if (settings.HasDeviceProfile(captured))
                {
                    label += " •";
                }
                ChoicePill pill = new ChoicePill(label, delegate
                {
                    selectedProfileSerial = captured;
                    RefreshProfileSelector();
                    RefreshSettingsUi();
                })
                {
                    Selected = string.Equals(selectedProfileSerial, captured, StringComparison.OrdinalIgnoreCase)
                };
                profileSelectorFlow.Controls.Add(pill);
            }

            profileSelectorFlow.ResumeLayout(true);
            if (profileSelectorFlow.Parent != null)
            {
                profileSelectorFlow.Parent.PerformLayout();
            }
        }

        private MirrorProfile GetEditingProfileForRead()
        {
            return settings.GetEffectiveProfile(selectedProfileSerial);
        }

        private void EditProfile(Action<MirrorProfile> mutator)
        {
            if (updatingSettingsUi) return;
            bool wasCustom = settings.HasDeviceProfile(selectedProfileSerial);
            MirrorProfile target = selectedProfileSerial == null
                ? settings.DefaultProfile
                : settings.GetOrCreateDeviceProfile(selectedProfileSerial, FriendlyNameForSerial(selectedProfileSerial));
            mutator(target);
            settings.Save();
            if (selectedProfileSerial != null && !wasCustom)
            {
                RefreshProfileSelector();
                shownDevicesKey = "";
                ReplaceTiles(lastDevices);
            }
            RefreshSettingsUi();
        }

        private void ApplyPreset(string preset)
        {
            EditProfile(delegate(MirrorProfile p) { p.ApplyPreset(preset); });
        }

        private void ResetSelectedDeviceProfile()
        {
            if (selectedProfileSerial == null) return;
            settings.RemoveDeviceProfile(selectedProfileSerial);
            settings.Save();
            RefreshProfileSelector();
            RefreshSettingsUi();
            shownDevicesKey = "";
            ReplaceTiles(lastDevices);
        }

        private void RefreshSettingsUi()
        {
            updatingSettingsUi = true;
            try
            {
                MirrorProfile p = GetEditingProfileForRead();

                if (selectedProfileSerial == null)
                {
                    profileHintLabel.Text = "Standardprofil – gilt für alle Geräte ohne eigenes Profil. Aktuell: " + p.SummaryText();
                    resetProfileButton.Visible = false;
                }
                else
                {
                    string name = FriendlyNameForSerial(selectedProfileSerial);
                    bool custom = settings.HasDeviceProfile(selectedProfileSerial);
                    profileHintLabel.Text = custom
                        ? "Eigenes Profil für " + name + " (" + selectedProfileSerial + ") – überschreibt die Standardwerte."
                        : name + " nutzt derzeit noch das Standardprofil. Sobald du unten etwas änderst, wird ein eigenes Profil gespeichert.";
                    resetProfileButton.Visible = custom;
                }

                // Anzeige & Vollbild
                fullscreenSwitch.Checked = p.StartFullscreen;
                modeLetterboxButton.Selected = p.Mode == DisplayMode.Letterbox;
                modeCoverButton.Selected = p.Mode == DisplayMode.Cover;
                modeStretchedButton.Selected = p.Mode == DisplayMode.Stretched;
                modeVirtualButton.Selected = p.Mode == DisplayMode.VirtualDisplay;
                modeDescriptionLabel.Text = p.ModeDescription();

                // Video
                sizeOrigButton.Selected = p.MaxSize == 0;
                size1920Button.Selected = p.MaxSize == 1920;
                size1600Button.Selected = p.MaxSize == 1600;
                size1280Button.Selected = p.MaxSize == 1280;

                fpsAutoButton.Selected = p.MaxFps == 0;
                fps60Button.Selected = p.MaxFps == 60;
                fps90Button.Selected = p.MaxFps == 90;
                fps120Button.Selected = p.MaxFps == 120;

                bitAutoButton.Selected = p.BitrateMbps == 0;
                bit4Button.Selected = p.BitrateMbps == 4;
                bit12Button.Selected = p.BitrateMbps == 12;
                bit16Button.Selected = p.BitrateMbps == 16;
                bit24Button.Selected = p.BitrateMbps == 24;

                codecH264Button.Selected = p.Codec == VideoCodec.H264;
                codecH265Button.Selected = p.Codec == VideoCodec.H265;
                codecAv1Button.Selected = p.Codec == VideoCodec.Av1;

                // Audio & Komfort
                audioOutputButton.Selected = p.Audio == AudioMode.Output;
                audioDupButton.Selected = p.Audio == AudioMode.Duplicate;
                audioMicButton.Selected = p.Audio == AudioMode.Mic;
                audioOffButton.Selected = p.Audio == AudioMode.Off;
                audioDescriptionLabel.Text = p.AudioDescription();

                turnScreenOffSwitch.Checked = p.TurnScreenOff;
                stayAwakeSwitch.Checked = p.StayAwake;
                alwaysOnTopSwitch.Checked = p.AlwaysOnTop;
                borderlessSwitch.Checked = p.Borderless;
                uhidKeyboardSwitch.Checked = p.UhidKeyboard;

                // Tray & Automatik
                minimizeToTraySwitch.Checked = settings.MinimizeToTray;
                startMinimizedSwitch.Checked = settings.StartMinimized;
                autoStartWindowsSwitch.Checked = AppSettings.IsWindowsAutoStartEnabled();
                autoMirrorUsbSwitch.Checked = settings.AutoMirrorUsb;

                // Zusammenfassung auf Geraete-Seite
                string summary = "Standard: " + settings.DefaultProfile.SummaryText();
                if (settings.AutoMirrorUsb) summary += " · Auto-USB an";
                activeModeSummaryLabel.Text = summary;
            }
            finally
            {
                updatingSettingsUi = false;
            }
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
            if (exitCode == 0 || session.StopRequested) return;

            string message = session.Label + ": " + MirrorSession.DescribeFailure(exitCode, session.GetErrorLines());
            Label target = session.Kind == SessionKind.App ? appsStatusLabel
                : session.Kind == SessionKind.Camera ? cameraErrorLabel : actionErrorLabel;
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
            actionErrorLabel.Visible = false;
            if (!device.IsReady)
            {
                actionErrorLabel.Text = "Gerät ist im Zustand \"" + device.State + "\" – bitte zuerst USB-Debugging am Gerät bestätigen.";
                actionErrorLabel.Visible = true;
                return;
            }

            try
            {
                MirrorProfile profile = settings.GetEffectiveProfile(device.Serial);
                string args = profile.BuildScrcpyArgs(device);
                StartSession(new MirrorSession(device.Serial, SessionKind.Mirror, "", device.DisplayName), args);
            }
            catch (Exception ex)
            {
                actionErrorLabel.Text = "scrcpy.exe konnte nicht gestartet werden: " + ex.Message;
                actionErrorLabel.Visible = true;
            }
        }

        private static Panel CreatePillInput(string placeholder, out TextBox box, Func<bool> getPlaceholder, Action<bool> setPlaceholder, Action onEnter)
        {
            TextBox tb = new TextBox
            {
                Font = new Font("Segoe UI", 10.5f),
                BackColor = Theme.Raised,
                ForeColor = Theme.Muted,
                BorderStyle = BorderStyle.None,
                Text = placeholder,
                Dock = DockStyle.Fill
            };
            Panel field = new Panel
            {
                BackColor = Theme.Card,
                Padding = Theme.Pad(14, 8, 14, 6),
                Height = Theme.Px(40),
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Margin = Theme.Pad(0, 0, 10, 0),
                Cursor = Cursors.IBeam
            };
            field.Controls.Add(tb);
            field.Click += delegate { tb.Focus(); };
            field.Resize += delegate { field.Invalidate(); };
            field.Paint += delegate(object sender, PaintEventArgs pe)
            {
                pe.Graphics.Clear(Theme.Card);
                pe.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                RectangleF rect = new RectangleF(0.5f, 0.5f, field.Width - 1.5f, field.Height - 1.5f);
                using (GraphicsPath path = Theme.RoundedRectangle(rect, rect.Height / 2f))
                using (SolidBrush fill = new SolidBrush(Theme.Raised))
                using (Pen border = new Pen(tb.Focused ? Theme.Accent : Theme.Line))
                {
                    pe.Graphics.FillPath(fill, path);
                    pe.Graphics.DrawPath(border, path);
                }
            };
            tb.GotFocus += delegate
            {
                if (getPlaceholder())
                {
                    setPlaceholder(false);
                    tb.Text = "";
                    tb.ForeColor = Theme.Text;
                }
                field.Invalidate();
            };
            tb.LostFocus += delegate
            {
                if (string.IsNullOrEmpty(tb.Text.Trim()))
                {
                    setPlaceholder(true);
                    tb.Text = placeholder;
                    tb.ForeColor = Theme.Muted;
                }
                field.Invalidate();
            };
            tb.KeyDown += delegate(object sender, KeyEventArgs ke)
            {
                if (ke.KeyCode == Keys.Enter && onEnter != null)
                {
                    ke.SuppressKeyPress = true;
                    onEnter();
                }
            };
            box = tb;
            return field;
        }

        private void ConnectWifiAsync()
        {
            string address = placeholderActive ? "" : wifiAddressBox.Text.Trim();
            ConnectWifiAddressAsync(address, null);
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
                    resultText = RunProcessCapture(ToolPath("adb"), "connect \"" + address + "\"").Trim();
                    ok = resultText.IndexOf("connected to", StringComparison.OrdinalIgnoreCase) >= 0;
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
                    string routeOut = RunProcessCapture(ToolPath("adb"), "-s \"" + device.Serial + "\" shell ip route");
                    ip = AdbHelpers.ParseWifiIp(routeOut);
                    if (string.IsNullOrEmpty(ip))
                    {
                        string addrOut = RunProcessCapture(ToolPath("adb"), "-s \"" + device.Serial + "\" shell ip -f inet addr show wlan0");
                        ip = AdbHelpers.ParseWifiIp(addrOut);
                    }
                    if (string.IsNullOrEmpty(ip))
                    {
                        err = "Konnte keine WLAN-IP auf " + device.DisplayName + " finden. Ist das Gerät im selben WLAN?";
                    }
                    else
                    {
                        RunProcessCapture(ToolPath("adb"), "-s \"" + device.Serial + "\" tcpip 5555");
                        Thread.Sleep(1200);
                        string target = ip + ":5555";
                        connectOut = RunProcessCapture(ToolPath("adb"), "connect \"" + target + "\"").Trim();
                        ok = connectOut.IndexOf("connected to", StringComparison.OrdinalIgnoreCase) >= 0;
                        if (!ok)
                        {
                            // Ein zweiter kurzer Versuch, falls adbd auf dem Handy etwas laenger brauchte
                            Thread.Sleep(1000);
                            connectOut = RunProcessCapture(ToolPath("adb"), "connect \"" + target + "\"").Trim();
                            ok = connectOut.IndexOf("connected to", StringComparison.OrdinalIgnoreCase) >= 0;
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
            wifiStatusLabel.Text = "Trenne " + device.Serial + "...";
            wifiStatusLabel.ForeColor = Theme.Muted;
            wifiStatusLabel.Visible = true;

            ThreadPool.QueueUserWorkItem(delegate
            {
                string outText;
                try
                {
                    outText = RunProcessCapture(ToolPath("adb"), "disconnect \"" + device.Serial + "\"").Trim();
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

        private void PairWifiAsync()
        {
            if (pairingWifi) return;
            string addr = pairAddrPlaceholderActive ? "" : pairAddressBox.Text.Trim();
            string code = pairCodePlaceholderActive ? "" : pairCodeBox.Text.Trim();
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
                try
                {
                    resultText = RunProcessCapture(ToolPath("adb"), "pair \"" + addr + "\" \"" + code + "\"").Trim();
                    ok = resultText.IndexOf("Successfully paired", StringComparison.OrdinalIgnoreCase) >= 0;
                }
                catch (Exception ex)
                {
                    resultText = "Pairing fehlgeschlagen: " + ex.Message;
                }

                SafeUiInvoke(delegate
                {
                    pairingWifi = false;
                    pairButton.Enabled = true;
                    pairButton.Text = "Koppeln";
                    pairStatusLabel.Text = ok
                        ? resultText + " – jetzt oben mit dem normalen WLAN-Debugging-Port verbinden oder Netzwerk scannen."
                        : (string.IsNullOrEmpty(resultText) ? "Keine Antwort von ADB." : resultText);
                    pairStatusLabel.ForeColor = ok ? Theme.Success : Theme.Danger;
                    pairStatusLabel.Visible = true;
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
                    string output = RunProcessCapture(ToolPath("adb"), "mdns services");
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

                    mdnsResultsFlow.SuspendLayout();
                    List<Control> old = new List<Control>();
                    foreach (Control c in mdnsResultsFlow.Controls) old.Add(c);
                    mdnsResultsFlow.Controls.Clear();
                    foreach (Control c in old) c.Dispose();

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
                                    pairAddrPlaceholderActive = false;
                                    pairAddressBox.Text = captured.Address;
                                    pairAddressBox.ForeColor = Theme.Text;
                                    pairCodeBox.Focus();
                                }
                                else
                                {
                                    ConnectWifiAddressAsync(captured.Address, null);
                                }
                            }, true);
                            mdnsResultsFlow.Controls.Add(btn);
                        }
                        mdnsResultsFlow.Visible = true;
                    }
                    mdnsResultsFlow.ResumeLayout(true);
                    if (mdnsResultsFlow.Parent != null) mdnsResultsFlow.Parent.PerformLayout();
                });
            });
        }

        private void RefreshRecentWifiUi()
        {
            recentWifiFlow.SuspendLayout();
            List<Control> old = new List<Control>();
            foreach (Control c in recentWifiFlow.Controls) old.Add(c);
            recentWifiFlow.Controls.Clear();
            foreach (Control c in old) c.Dispose();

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
                recentWifiFlow.Controls.Add(btn);
            }

            bool hasAny = settings.RecentWifi.Count > 0;
            recentWifiLabel.Visible = hasAny;
            recentWifiFlow.Visible = hasAny;
            clearRecentWifiButton.Visible = hasAny;
            recentWifiFlow.ResumeLayout(true);
            if (recentWifiFlow.Parent != null) recentWifiFlow.Parent.PerformLayout();
        }

        private void ClearRecentWifi()
        {
            settings.RecentWifi.Clear();
            settings.Save();
            RefreshRecentWifiUi();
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

            appsDeviceFlow.SuspendLayout();
            List<Control> old = new List<Control>();
            foreach (Control c in appsDeviceFlow.Controls) old.Add(c);
            appsDeviceFlow.Controls.Clear();
            foreach (Control c in old) c.Dispose();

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
                appsDeviceFlow.Controls.Add(pill);
            }

            appsDeviceHintLabel.Text = ready == 0
                ? "Kein bereites Gerät verbunden. Verbinde ein Gerät auf der Seite „Geräte“."
                : "Aktiv gewähltes Gerät für Kamera & App-Starter:";
            startCameraButton.Enabled = ready > 0;
            loadAppsButton.Enabled = ready > 0 && !loadingApps;

            appsDeviceFlow.ResumeLayout(true);
            if (appsDeviceFlow.Parent != null) appsDeviceFlow.Parent.PerformLayout();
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
                MirrorProfile profile = settings.GetEffectiveProfile(dev.Serial);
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
                    string output = RunProcessCapture(ToolPath("scrcpy"), "-s \"" + dev.Serial + "\" --list-apps");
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
            appsListFlow.SuspendLayout();
            List<Control> old = new List<Control>();
            foreach (Control c in appsListFlow.Controls) old.Add(c);
            appsListFlow.Controls.Clear();
            foreach (Control c in old) c.Dispose();

            string q = appSearchPlaceholderActive ? "" : appSearchBox.Text.Trim().ToLowerInvariant();
            bool includeSystem = showSystemAppsSwitch.Checked;
            int shown = 0;

            foreach (DeviceAppEntry app in loadedApps)
            {
                if (app.IsSystem && !includeSystem) continue;
                if (!string.IsNullOrEmpty(q))
                {
                    bool hit = (app.Name != null && app.Name.ToLowerInvariant().IndexOf(q) >= 0)
                        || (app.PackageName != null && app.PackageName.ToLowerInvariant().IndexOf(q) >= 0);
                    if (!hit) continue;
                }
                if (shown >= 60) break;
                shown++;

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
                appsListFlow.Controls.Add(row);
            }

            if (loadedApps.Count > 0)
            {
                string devLabel = string.IsNullOrEmpty(loadedAppsSerial) ? "" : " (" + FriendlyNameForSerial(loadedAppsSerial) + ")";
                appsStatusLabel.Text = shown == 0
                    ? "Keine passenden Apps gefunden."
                    : shown + " App(s) angezeigt" + devLabel + " – anklicken zum Starten im virtuellen Display, ☆ zum Anheften.";
                appsStatusLabel.ForeColor = Theme.Muted;
            }

            appsListFlow.ResumeLayout(true);
            if (appsListFlow.Parent != null) appsListFlow.Parent.PerformLayout();
        }

        private void RefreshPinnedAppsUi()
        {
            pinnedAppsFlow.SuspendLayout();
            List<Control> old = new List<Control>();
            foreach (Control c in pinnedAppsFlow.Controls) old.Add(c);
            pinnedAppsFlow.Controls.Clear();
            foreach (Control c in old) c.Dispose();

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
                pinnedAppsFlow.Controls.Add(btn);
            }

            bool hasPinned = settings.PinnedApps.Count > 0;
            pinnedAppsLabel.Visible = hasPinned;
            pinnedAppsFlow.Visible = hasPinned;
            pinnedAppsFlow.ResumeLayout(true);
            if (pinnedAppsFlow.Parent != null) pinnedAppsFlow.Parent.PerformLayout();
        }

        private void LaunchAppOnDevice(AdbDevice device, DeviceAppEntry app)
        {
            try
            {
                MirrorProfile profile = settings.GetEffectiveProfile(device.Serial);
                string args = profile.BuildAppLaunchArgs(device, app.PackageName, app.Name, appForceStopSwitch.Checked);
                StartSession(new MirrorSession(device.Serial, SessionKind.App, app.PackageName, device.DisplayName + " – " + app.Name), args);
            }
            catch (Exception ex)
            {
                appsStatusLabel.Text = "App konnte nicht gestartet werden: " + ex.Message;
                appsStatusLabel.ForeColor = Theme.Danger;
            }
        }

        private void CheckUpdatesAsync()
        {
            if (checkingUpdates || IsDisposed) return;
            checkingUpdates = true;
            checkUpdatesButton.Enabled = false;
            checkUpdatesButton.Text = "Prüft...";
            updateStatusLabel.Text = "Prüfe auf neue Versionen...";
            updateStatusLabel.ForeColor = Theme.Muted;

            ThreadPool.QueueUserWorkItem(delegate
            {
                UpdateCheckResult result = UpdateChecker.Check(currentVersion);
                SafeUiInvoke(delegate
                {
                    checkingUpdates = false;
                    checkUpdatesButton.Enabled = true;
                    checkUpdatesButton.Text = "Jetzt prüfen";
                    ApplyUpdateResult(result);
                });
            });
        }

        private void ApplyUpdateResult(UpdateCheckResult result)
        {
            string installed = UpdateChecker.FormatDisplayVersion(currentVersion);

            if (!result.Success)
            {
                updateStatusLabel.Text = "Update-Prüfung fehlgeschlagen";
                updateStatusLabel.ForeColor = Theme.Warning;
                updateDetailLabel.Text = "Installiert: " + installed + " · " + result.ErrorMessage;
                downloadUpdateButton.Visible = false;
                return;
            }

            latestReleaseUrl = result.ReleaseUrl;
            latestUpdateResult = result;
            string latest = UpdateChecker.FormatDisplayVersion(result.LatestTag);
            string datePart = string.IsNullOrEmpty(result.PublishedAt) ? "" : " (vom " + result.PublishedAt + ")";
            bool canAutoInstall = !string.IsNullOrEmpty(result.DownloadUrl);

            if (result.UpdateAvailable)
            {
                updateStatusLabel.Text = "●  Neue Version verfügbar: " + latest;
                updateStatusLabel.ForeColor = Theme.Accent;
                updateDetailLabel.Text = canAutoInstall
                    ? "Du nutzt aktuell " + installed + ". Version " + latest + datePart + " kann direkt in der App heruntergeladen und installiert werden (" + result.AssetName + ")."
                    : "Du nutzt aktuell " + installed + ". Version " + latest + datePart + " steht auf GitHub bereit.";
                downloadUpdateButton.Text = canAutoInstall ? latest + " jetzt installieren" : latest + " öffnen";
                downloadUpdateButton.Visible = true;
                openReleaseBrowserButton.Visible = canAutoInstall;

                bannerInstallButton.Text = canAutoInstall ? latest + " jetzt installieren" : "Release öffnen";
                bannerBrowserButton.Visible = canAutoInstall;

                updatesNavButton.SetBadge("Neu", Theme.Accent);
                updateBannerText.Text = canAutoInstall
                    ? "Version " + latest + datePart + " ist verfügbar – direkt hier herunterladen, prüfen und automatisch neu starten (aktuell: " + installed + ")."
                    : "Version " + latest + datePart + " ist auf GitHub verfügbar (aktuell installiert: " + installed + ").";
                if (!bannerDismissed)
                {
                    updateBannerCard.Visible = true;
                }
            }
            else
            {
                updateStatusLabel.Text = "●  YFMirror ist aktuell";
                updateStatusLabel.ForeColor = Theme.Success;
                updateDetailLabel.Text = "Installiert: " + installed + " · Neuestes Release: " + latest + datePart;
                downloadUpdateButton.Visible = false;
                openReleaseBrowserButton.Visible = false;
                updatePageProgress.Visible = false;
                updateBannerProgress.Visible = false;
                updatesNavButton.SetBadge(null, Theme.Accent);
                updateBannerCard.Visible = false;
            }
        }

        private void SetUpdateProgressUi(bool active, int percent, string statusText, Color color)
        {
            updatePageProgress.Visible = active;
            updateBannerProgress.Visible = active;
            if (active)
            {
                updatePageProgress.Percent = percent;
                updateBannerProgress.Percent = percent;
            }
            updateStatusLabel.Text = statusText;
            updateStatusLabel.ForeColor = color;
            updateDetailLabel.Text = statusText;
            updateBannerText.Text = statusText;
        }

        private void InstallUpdateAsync()
        {
            if (installingUpdate) return;
            if (latestUpdateResult == null || string.IsNullOrEmpty(latestUpdateResult.DownloadUrl))
            {
                OpenLatestRelease();
                return;
            }

            if (!UpdateChecker.CanWriteToDirectory(AppDir))
            {
                SetUpdateProgressUi(
                    false,
                    0,
                    "Keine Schreibrechte im Programmordner (" + AppDir + "). Starte YFMirror als Administrator oder lade das Update im Browser herunter.",
                    Theme.Warning);
                return;
            }

            installingUpdate = true;
            downloadUpdateButton.Enabled = false;
            bannerInstallButton.Enabled = false;
            checkUpdatesButton.Enabled = false;
            SetUpdateProgressUi(true, 2, "Lade " + latestUpdateResult.AssetName + " herunter...", Theme.Accent);

            UpdateCheckResult target = latestUpdateResult;
            int myPid = Process.GetCurrentProcess().Id;

            ThreadPool.QueueUserWorkItem(delegate
            {
                string workRoot = Path.Combine(Path.GetTempPath(), "YFMirror-update-" + Guid.NewGuid().ToString("N"));
                try
                {
                    Directory.CreateDirectory(workRoot);
                    string zipPath = Path.Combine(workRoot, target.AssetName);

                    UpdateChecker.DownloadFileWithProgress(target.DownloadUrl, zipPath, currentVersion, delegate(long received, long total)
                    {
                        int pct = total > 0 ? Math.Min(80, Math.Max(2, (int)((received * 80L) / total))) : 40;
                        string mb = (received / (1024.0 * 1024.0)).ToString("0.0");
                        string msg = total > 0
                            ? "Lade " + target.AssetName + " herunter... " + ((int)((received * 100L) / total)) + " % (" + mb + " / " + (total / (1024.0 * 1024.0)).ToString("0.0") + " MB)"
                            : "Lade " + target.AssetName + " herunter... " + mb + " MB";
                        SafeUiInvoke(delegate { SetUpdateProgressUi(true, pct, msg, Theme.Accent); });
                    });

                    // SHA-256 verifizieren, falls SHA256SUMS.txt im Release vorhanden ist
                    if (!string.IsNullOrEmpty(target.ChecksumsUrl))
                    {
                        SafeUiInvoke(delegate { SetUpdateProgressUi(true, 85, "Prüfe SHA-256-Prüfsumme...", Theme.Accent); });
                        string sums = UpdateChecker.FetchText(target.ChecksumsUrl, currentVersion);
                        string expectedHash = UpdateChecker.ParseSha256ForAsset(sums, target.AssetName);
                        if (!string.IsNullOrEmpty(expectedHash))
                        {
                            string actualHash = UpdateChecker.ComputeFileSha256(zipPath);
                            if (!string.Equals(expectedHash, actualHash, StringComparison.OrdinalIgnoreCase))
                            {
                                throw new Exception("SHA-256-Prüfsumme stimmt nicht überein! Update aus Sicherheitsgründen abgebrochen.");
                            }
                        }
                    }

                    SafeUiInvoke(delegate { SetUpdateProgressUi(true, 92, "Entpacke Update...", Theme.Accent); });
                    string extractDir = Path.Combine(workRoot, "extracted");
                    UpdateChecker.ExtractZipWithPowerShell(zipPath, extractDir);

                    string payloadDir = UpdateChecker.FindExtractedPayloadDir(extractDir);
                    if (string.IsNullOrEmpty(payloadDir) || !File.Exists(Path.Combine(payloadDir, "scrcpy.exe")))
                    {
                        throw new Exception("Entpacktes Archiv enthält keine vollständige YFMirror-Installation.");
                    }

                    SafeUiInvoke(delegate { SetUpdateProgressUi(true, 100, "Installiere Update und starte YFMirror neu...", Theme.Success); });
                    UpdateChecker.LaunchApplyScript(workRoot, payloadDir, AppDir, myPid);

                    SafeUiInvoke(delegate { ExitApp(); });
                }
                catch (Exception ex)
                {
                    try { if (Directory.Exists(workRoot)) Directory.Delete(workRoot, true); } catch { }
                    SafeUiInvoke(delegate
                    {
                        installingUpdate = false;
                        downloadUpdateButton.Enabled = true;
                        bannerInstallButton.Enabled = true;
                        checkUpdatesButton.Enabled = true;
                        SetUpdateProgressUi(false, 0, "Update fehlgeschlagen: " + ex.Message, Theme.Danger);
                    });
                }
            });
        }

        private void DismissUpdateBanner()
        {
            bannerDismissed = true;
            updateBannerCard.Visible = false;
        }

        private void OpenLatestRelease()
        {
            OpenUrl(latestReleaseUrl);
        }

        private void OpenReleasesOverview()
        {
            OpenUrl("https://github.com/" + UpdateChecker.PrimaryRepo + "/releases");
        }

        private static void OpenUrl(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch
            {
            }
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
