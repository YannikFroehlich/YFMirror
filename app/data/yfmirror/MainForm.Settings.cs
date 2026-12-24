// Page "Einstellungen": default and device profiles, tray options.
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
        // Settings page - Profile selector
        private TileFlow profileSelectorFlow;
        private Label profileHintLabel;
        private PillButton resetProfileButton;
        private string selectedProfileSerial = null; // null = global default

        // Settings page - Display
        private ToggleSwitch fullscreenSwitch;
        private ChoicePill modeLetterboxButton;
        private ChoicePill modeCoverButton;
        private ChoicePill modeStretchedButton;
        private ChoicePill modeVirtualButton;
        private Label modeDescriptionLabel;

        // Settings page - Video quality
        private ChoicePill sizeOrigButton;
        private ChoicePill size1920Button;
        private ChoicePill size1600Button;
        private ChoicePill size1280Button;
        private ChoicePill fpsAutoButton;
        private ChoicePill fps60Button;
        private ChoicePill fps90Button;
        private ChoicePill fps120Button;
        private ChoicePill bitAutoButton;
        private ChoicePill bit4Button;
        private ChoicePill bit12Button;
        private ChoicePill bit16Button;
        private ChoicePill bit24Button;
        private ChoicePill codecH264Button;
        private ChoicePill codecH265Button;
        private ChoicePill codecAv1Button;

        // Settings page - Audio & Comfort
        private ChoicePill audioOutputButton;
        private ChoicePill audioDupButton;
        private ChoicePill audioMicButton;
        private ChoicePill audioOffButton;
        private Label audioDescriptionLabel;
        private ToggleSwitch turnScreenOffSwitch;
        private ToggleSwitch stayAwakeSwitch;
        private ToggleSwitch alwaysOnTopSwitch;
        private ToggleSwitch borderlessSwitch;
        private ToggleSwitch uhidKeyboardSwitch;
        private ToggleSwitch uhidMouseSwitch;
        private ToggleSwitch uhidGamepadSwitch;
        private ToggleSwitch powerOffOnCloseSwitch;
        private ToggleSwitch clipboardSyncSwitch;
        private Label stayAwakeHintLabel;

        // Settings page - System-Tray & Automatik
        private ToggleSwitch minimizeToTraySwitch;
        private ToggleSwitch startMinimizedSwitch;
        private ToggleSwitch autoStartWindowsSwitch;
        private ToggleSwitch autoMirrorUsbSwitch;
        private ToggleSwitch autoConnectWifiSwitch;
        private ToggleSwitch autoMirrorWifiSwitch;
        private bool updatingSettingsUi;

        private Panel BuildSettingsPage()
        {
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
                "Verhindert automatisches Sperren, solange das Gerät geladen wird, z. B. über das USB-Kabel (--stay-awake).");
            stayAwakeSwitch.CheckedChanged += delegate { EditProfile(delegate(MirrorProfile p) { p.StayAwake = stayAwakeSwitch.Checked; }); };
            stayAwakeHintLabel = Theme.Hint("Über WLAN wirkt „Gerät wach halten“ nur, während das Gerät geladen wird. Ohne Ladekabel sperrt es sich wie gewohnt.", 660);
            stayAwakeHintLabel.ForeColor = Theme.Warning;
            stayAwakeHintLabel.Visible = false;

            powerOffOnCloseSwitch = new ToggleSwitch(
                "Handy-Display beim Beenden ausschalten",
                "Schaltet den Bildschirm aus, sobald die Spiegelung endet. So bleibt das Gerät nicht entsperrt liegen (--power-off-on-close).");
            powerOffOnCloseSwitch.CheckedChanged += delegate { EditProfile(delegate(MirrorProfile p) { p.PowerOffOnClose = powerOffOnCloseSwitch.Checked; }); };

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

            uhidMouseSwitch = new ToggleSwitch(
                "Physische Maus (UHID)",
                "Simuliert eine echte Maus mit eigenem Zeiger auf dem Gerät. Der PC-Mauszeiger wird im Fenster gefangen; die linke Alt-Taste gibt ihn frei (--mouse=uhid).");
            uhidMouseSwitch.CheckedChanged += delegate { EditProfile(delegate(MirrorProfile p) { p.UhidMouse = uhidMouseSwitch.Checked; }); };

            uhidGamepadSwitch = new ToggleSwitch(
                "Gamepad durchreichen (UHID)",
                "Am PC angeschlossene Controller steuern direkt das Android-Gerät (--gamepad=uhid).");
            uhidGamepadSwitch.CheckedChanged += delegate { EditProfile(delegate(MirrorProfile p) { p.UhidGamepad = uhidGamepadSwitch.Checked; }); };

            clipboardSyncSwitch = new ToggleSwitch(
                "Zwischenablage abgleichen",
                "Kopierter Text steht automatisch auf PC und Gerät bereit. Ausschalten, wenn sensible Inhalte nicht übertragen werden sollen.");
            clipboardSyncSwitch.CheckedChanged += delegate { EditProfile(delegate(MirrorProfile p) { p.ClipboardSync = clipboardSyncSwitch.Checked; }); };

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

            autoConnectWifiSwitch = new ToggleSwitch(
                "WLAN-Geräte automatisch verbinden",
                "Verbindet zuletzt genutzte Geräte beim Start und nach einem Abbruch wieder. Von Hand getrennte Geräte bleiben getrennt.");
            autoConnectWifiSwitch.CheckedChanged += delegate
            {
                if (updatingSettingsUi) return;
                settings.AutoConnectWifi = autoConnectWifiSwitch.Checked;
                settings.Save();
            };

            autoMirrorWifiSwitch = new ToggleSwitch(
                "WLAN-Geräte automatisch spiegeln",
                "Startet die Spiegelung mit dem passenden Profil, sobald ein Gerät per WLAN neu verbunden ist.");
            autoMirrorWifiSwitch.CheckedChanged += delegate
            {
                if (updatingSettingsUi) return;
                settings.AutoMirrorWifi = autoMirrorWifiSwitch.Checked;
                settings.Save();
                RefreshSettingsUi();
            };

            return CreatePage(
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
                    Theme.FieldLabel("Anzeigemodus"),
                    Theme.Row(modeLetterboxButton, modeCoverButton, modeStretchedButton, modeVirtualButton),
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
                    powerOffOnCloseSwitch,
                    stayAwakeSwitch,
                    stayAwakeHintLabel,
                    alwaysOnTopSwitch,
                    borderlessSwitch,
                    uhidKeyboardSwitch,
                    uhidMouseSwitch,
                    uhidGamepadSwitch,
                    clipboardSyncSwitch),
                BuildCaptureSettingsCard(),
                new Card(
                    "System-Tray & Automatik",
                    minimizeToTraySwitch,
                    startMinimizedSwitch,
                    autoStartWindowsSwitch,
                    autoMirrorUsbSwitch,
                    autoConnectWifiSwitch,
                    autoMirrorWifiSwitch),
                new Card(
                    "Tastenkürzel im Spiegelungsfenster",
                    Theme.Hint(
                        "F11  oder  Alt + F  –  Vollbild umschalten\r\n" +
                        "Strg + Mausrad  oder  Alt + + / -  –  Live zoomen (100 % bis 400 %, das Mausrad zoomt zum Mauszeiger)\r\n" +
                        "Alt + linke Maustaste ziehen  –  Ausschnitt verschieben (bei Zoom oder „Ausfüllen“)\r\n" +
                        "Alt + 0  –  Zoom und Ausschnitt zurücksetzen\r\n" +
                        "Alt + A  –  Anzeigemodus wechseln (Einpassen → Ausfüllen → Strecken)\r\n" +
                        "Alt + O  /  Alt + Shift + O  –  Handy-Display aus / wieder an",
                        660)));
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
            List<Control> tiles = new List<Control>();

            ChoicePill defaultPill = new ChoicePill("Standard (alle Geräte)", delegate
            {
                selectedProfileSerial = null;
                RefreshProfileSelector();
                RefreshSettingsUi();
            })
            {
                Selected = (selectedProfileSerial == null)
            };
            tiles.Add(defaultPill);

            // Alle verbundenen + gespeicherten Geraete sammeln
            List<string> serials = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (AdbDevice d in lastDevices)
            {
                string profileSerial = settings.ProfileSerial(d);
                if (seen.Add(profileSerial)) serials.Add(profileSerial);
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
                tiles.Add(pill);
            }

            profileSelectorFlow.ReplaceTiles(tiles);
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

        // Shown if the profile being edited applies to a device that is connected over Wi-Fi only.
        private void RefreshStayAwakeHint()
        {
            bool visible = false;
            if (GetEditingProfileForRead().StayAwake)
            {
                foreach (AdbDevice d in lastDevices)
                {
                    string serial = settings.ProfileSerial(d);
                    bool applies = selectedProfileSerial == null
                        ? !settings.HasDeviceProfile(serial)
                        : string.Equals(serial, selectedProfileSerial, StringComparison.OrdinalIgnoreCase);
                    if (d.IsWireless && applies && !lastDevices.Exists(delegate(AdbDevice other) { return !other.IsWireless && other.Serial == d.HardwareKey; }))
                    {
                        visible = true;
                    }
                }
            }
            stayAwakeHintLabel.Visible = visible;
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
                uhidMouseSwitch.Checked = p.UhidMouse;
                uhidGamepadSwitch.Checked = p.UhidGamepad;
                powerOffOnCloseSwitch.Checked = p.PowerOffOnClose;
                clipboardSyncSwitch.Checked = p.ClipboardSync;
                RefreshStayAwakeHint();
                RefreshCaptureSettingsUi();

                // Tray & Automatik
                minimizeToTraySwitch.Checked = settings.MinimizeToTray;
                startMinimizedSwitch.Checked = settings.StartMinimized;
                autoStartWindowsSwitch.Checked = AppSettings.IsWindowsAutoStartEnabled();
                autoMirrorUsbSwitch.Checked = settings.AutoMirrorUsb;
                autoConnectWifiSwitch.Checked = settings.AutoConnectWifi;
                autoMirrorWifiSwitch.Checked = settings.AutoMirrorWifi;

                // Zusammenfassung auf Geraete-Seite
                string summary = "Standard: " + settings.DefaultProfile.SummaryText();
                if (settings.AutoMirrorUsb) summary += " · Auto-USB an";
                if (settings.AutoMirrorWifi) summary += " · Auto-WLAN an";
                activeModeSummaryLabel.Text = summary;
            }
            finally
            {
                updatingSettingsUi = false;
            }
        }
    }
}
