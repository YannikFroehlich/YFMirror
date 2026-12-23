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
    // Platform-independent checks for settings, profiles, parsers and the updater.
    // Run by the in-app --selftest and, under Mono, by app/data/yfmirror/tests/TestRunner.cs in CI.
    // Throws on the first failure.
    internal static class LogicTests
    {
        public static void Run()
        {
            // 1. Backwards-compatible parse of legacy flat settings.ini
            AppSettings legacy = AppSettings.ParseIni("display_mode=virtual\r\nfullscreen=true\r\n");
            if (legacy.DefaultProfile.Mode != DisplayMode.VirtualDisplay || !legacy.DefaultProfile.StartFullscreen)
                throw new Exception("Legacy parse failed");

            // 2. Round-trip serialization with device overrides + tray flags
            AppSettings s = new AppSettings();
            s.MinimizeToTray = false;
            s.StartMinimized = true;
            s.AutoMirrorUsb = true;
            s.DefaultProfile.ApplyPreset("gaming");
            MirrorProfile dev = s.GetOrCreateDeviceProfile("R5CR12345", "Galaxy Tab S7");
            dev.Mode = DisplayMode.Letterbox;
            dev.StartFullscreen = true;
            dev.MaxSize = 1600;
            dev.Audio = AudioMode.Duplicate;
            dev.TurnScreenOff = true;
            dev.AlwaysOnTop = true;
            dev.Borderless = true;

            AppSettings loaded = AppSettings.ParseIni(s.SerializeIni());
            if (loaded.MinimizeToTray || !loaded.StartMinimized || !loaded.AutoMirrorUsb)
                throw new Exception("Tray settings roundtrip failed");
            if (loaded.DefaultProfile.MaxFps != 120 || loaded.DefaultProfile.BitrateMbps != 16 || loaded.DefaultProfile.Codec != VideoCodec.H265)
                throw new Exception("Default profile roundtrip failed");
            if (!loaded.HasDeviceProfile("R5CR12345"))
                throw new Exception("Device profile missing after roundtrip");
            MirrorProfile loadedDev = loaded.GetEffectiveProfile("R5CR12345");
            if (loadedDev.Mode != DisplayMode.Letterbox || loadedDev.Audio != AudioMode.Duplicate || !loadedDev.TurnScreenOff || !loadedDev.Borderless)
                throw new Exception("Device profile fields mismatch");

            // 3. CLI argument generation
            AdbDevice d = new AdbDevice { Serial = "R5CR12345", State = "device", DisplayName = "Galaxy Tab S7" };
            string args = loadedDev.BuildScrcpyArgs(d);
            string[] expected = new string[]
            {
                "--fullscreen", "--always-on-top", "--window-borderless",
                "--render-fit=letterbox", "--max-size=1600", "--max-fps=120",
                "--video-bit-rate=16M", "--video-codec=h265",
                "--audio-source=playback --audio-dup", "--turn-screen-off",
                "--stay-awake", "--keyboard=uhid"
            };
            foreach (string flag in expected)
            {
                if (args.IndexOf(flag, StringComparison.Ordinal) < 0)
                    throw new Exception("Missing flag: " + flag + " in " + args);
            }

            // 4. Version comparison
            if (!UpdateChecker.IsNewerVersion("v4.2", "4.1") || UpdateChecker.IsNewerVersion("v4.1", "4.1"))
                throw new Exception("UpdateChecker comparison failed");

            // 5. WiFi IP & mDNS parsing
            string ip1 = AdbHelpers.ParseWifiIp("default via 192.168.178.1 dev wlan0\n192.168.178.0/24 dev wlan0 proto kernel scope link src 192.168.178.42");
            if (ip1 != "192.168.178.42") throw new Exception("ParseWifiIp route failed: " + ip1);
            string ip2 = AdbHelpers.ParseWifiIp("    inet 10.0.0.15/24 brd 10.0.0.255 scope global wlan0");
            if (ip2 != "10.0.0.15") throw new Exception("ParseWifiIp addr failed: " + ip2);

            List<MdnsEntry> mdns = AdbHelpers.ParseMdnsServices(
                "List of discovered mdns services\n" +
                "adb-R5CR-123\t_adb-tls-connect._tcp\t192.168.178.42:40123\n" +
                "studio-pair\t_adb-tls-pairing._tcp.\t192.168.178.42:37891\n");
            if (mdns.Count != 2 || mdns[0].IsPairing || !mdns[1].IsPairing || mdns[0].Address != "192.168.178.42:40123")
                throw new Exception("ParseMdnsServices failed");

            // 6. scrcpy --list-apps parsing (single-line + wrapped >= 30 chars)
            List<DeviceAppEntry> apps = AdbHelpers.ParseScrcpyAppList(
                "List of apps:\n" +
                " * Settings                       com.android.settings\n" +
                " - WhatsApp                       com.whatsapp\n" +
                " - Very Long Application Title Over 30 Chars\n" +
                "                                  com.example.very_long_app\n");
            if (apps.Count != 3 || !apps[0].IsSystem || apps[1].PackageName != "com.whatsapp" || apps[2].PackageName != "com.example.very_long_app")
                throw new Exception("ParseScrcpyAppList failed: count=" + apps.Count);

            // 7. App launch & camera args + [wifi]/[apps] INI roundtrip
            string appArgs = loadedDev.BuildAppLaunchArgs(d, "com.whatsapp", "WhatsApp", true);
            if (appArgs.IndexOf("--new-display", StringComparison.Ordinal) < 0 || appArgs.IndexOf("--start-app=\"+com.whatsapp\"", StringComparison.Ordinal) < 0)
                throw new Exception("BuildAppLaunchArgs failed: " + appArgs);
            string camArgs = loadedDev.BuildCameraArgs(d, "front", 60, true);
            if (camArgs.IndexOf("--video-source=camera --camera-facing=front", StringComparison.Ordinal) < 0
                || camArgs.IndexOf("--camera-fps=60", StringComparison.Ordinal) < 0
                || camArgs.IndexOf("--turn-screen-off", StringComparison.Ordinal) >= 0)
                throw new Exception("BuildCameraArgs failed: " + camArgs);

            s.AddRecentWifi("192.168.178.42:5555", "Galaxy Tab S7");
            s.TogglePinnedApp("com.whatsapp", "WhatsApp");
            AppSettings loaded2 = AppSettings.ParseIni(s.SerializeIni());
            if (loaded2.RecentWifi.Count != 1 || !loaded2.IsAppPinned("com.whatsapp"))
                throw new Exception("Wifi/Apps INI roundtrip failed");

            // 8. In-app updater asset parsing & SHA-256 verification
            string fakeReleaseJson =
                "{\"tag_name\":\"v4.1-custom.8\",\"assets\":[" +
                "{\"browser_download_url\":\"https://github.com/YannikFroehlich/YFMirror/releases/download/v4.1-custom.8/SHA256SUMS.txt\"}," +
                "{\"browser_download_url\":\"https://github.com/YannikFroehlich/YFMirror/releases/download/v4.1-custom.8/YFMirror-win32-v4.1-custom.8.zip\"}," +
                "{\"browser_download_url\":\"https://github.com/YannikFroehlich/YFMirror/releases/download/v4.1-custom.8/YFMirror-win64-v4.1-custom.8.zip\"}" +
                "]}";
            string dl64, name64, sumsUrl;
            UpdateChecker.ParseAssets(fakeReleaseJson, true, out dl64, out name64, out sumsUrl);
            if (name64 != "YFMirror-win64-v4.1-custom.8.zip" || string.IsNullOrEmpty(sumsUrl))
                throw new Exception("ParseAssets 64-bit failed: " + name64);
            string dl32, name32, sums32;
            UpdateChecker.ParseAssets(fakeReleaseJson, false, out dl32, out name32, out sums32);
            if (name32 != "YFMirror-win32-v4.1-custom.8.zip")
                throw new Exception("ParseAssets 32-bit failed: " + name32);

            string tmpFile = Path.Combine(Path.GetTempPath(), "yfmirror-sha-test.bin");
            File.WriteAllText(tmpFile, "yfmirror-test", Encoding.ASCII);
            string actualSha = UpdateChecker.ComputeFileSha256(tmpFile);
            File.Delete(tmpFile);
            string fakeSums = actualSha + "  YFMirror-win64-v4.1-custom.8.zip\n";
            if (UpdateChecker.ParseSha256ForAsset(fakeSums, "YFMirror-win64-v4.1-custom.8.zip") != actualSha)
                throw new Exception("ParseSha256ForAsset failed");

            // 9. Other display/audio modes and a quote in the device name
            MirrorProfile p = new MirrorProfile();
            AdbDevice quoted = new AdbDevice { Serial = "abc", State = "device", DisplayName = "Pixel \"9\"" };
            p.Mode = DisplayMode.VirtualDisplay;
            p.Audio = AudioMode.Off;
            string vArgs = p.BuildScrcpyArgs(quoted);
            Expect(vArgs, "--new-display --flex-display --keep-active");
            Expect(vArgs, "--no-audio");
            Expect(vArgs, "--window-title=\"YFMirror - Pixel 9\"");
            if (vArgs.IndexOf("--render-fit", StringComparison.Ordinal) >= 0)
                throw new Exception("Virtual display must not set --render-fit: " + vArgs);
            p.Mode = DisplayMode.Cover;
            p.Audio = AudioMode.Mic;
            string cArgs = p.BuildScrcpyArgs(quoted);
            Expect(cArgs, "--render-fit=cover --no-window-aspect-ratio-lock");
            Expect(cArgs, "--audio-source=mic");

            // 10. Parser edge cases
            if (AdbHelpers.ParseWifiIp(null) != null || AdbHelpers.ParseWifiIp("    inet 127.0.0.1/8 scope host lo") != null)
                throw new Exception("ParseWifiIp must ignore empty output and loopback");
            if (AdbHelpers.ParseMdnsServices("List of discovered mdns services\nnot a service line\n").Count != 0)
                throw new Exception("ParseMdnsServices must ignore unrelated lines");
            AppSettings junk = AppSettings.ParseIni("garbage\r\n[unknown]\r\nfoo=bar\r\nmax_fps=abc\r\n");
            if (junk == null || junk.DefaultProfile == null)
                throw new Exception("ParseIni must tolerate unknown and invalid entries");

            // 11. Fork version numbering across scrcpy upgrades
            if (!UpdateChecker.IsNewerVersion("v5.1-custom.1", "v4.1-custom.12")
                || !UpdateChecker.IsNewerVersion("v4.1-custom.12", "v4.1-custom.11")
                || UpdateChecker.IsNewerVersion("v4.1-custom.11", "v4.1-custom.12"))
                throw new Exception("UpdateChecker custom version comparison failed");

            RunDeviceTests();
            RunChecksumTests();
        }

        private static void RunDeviceTests()
        {
            // 12. Device list and hardware serials
            List<AdbDevice> devices = AdbHelpers.ParseDeviceList(
                "* daemon started successfully\r\n" +
                "List of devices attached\r\n" +
                "R5CR12345              device product:gts7l model:SM_T870 device:gts7l transport_id:1\r\n" +
                "192.168.178.42:5555    device product:gts7l model:SM_T870 device:gts7l transport_id:2\r\n" +
                "adb-R5CR12345-AbC12d._adb-tls-connect._tcp device model:SM_T870 transport_id:3\r\n" +
                "ZY22                   unauthorized transport_id:4\r\n");
            if (devices.Count != 4 || devices[0].DisplayName != "SM T870" || devices[0].IsWireless
                || !devices[1].IsWireless || !devices[2].IsWireless || devices[3].IsReady || devices[3].DisplayName != "ZY22")
                throw new Exception("ParseDeviceList failed: " + devices.Count);
            if (AdbHelpers.ParseMdnsSerial(devices[2].Serial) != "R5CR12345" || AdbHelpers.ParseMdnsSerial(devices[1].Serial) != null)
                throw new Exception("ParseMdnsSerial failed");
            if (AdbHelpers.ParseSerialProperty("R5CR12345\r\n") != "R5CR12345"
                || AdbHelpers.ParseSerialProperty("error: device offline") != "" || AdbHelpers.ParseSerialProperty(null) != "")
                throw new Exception("ParseSerialProperty failed");

            // Same profile over USB and Wi-Fi, but an old profile for the address keeps working
            AppSettings s = new AppSettings();
            devices[1].HardwareSerial = "R5CR12345";
            s.GetOrCreateDeviceProfile("R5CR12345", "Tab");
            if (s.ProfileSerial(devices[0]) != "R5CR12345" || s.ProfileSerial(devices[1]) != "R5CR12345")
                throw new Exception("ProfileSerial must be the hardware serial");
            s.GetOrCreateDeviceProfile("192.168.178.42:5555", "Tab");
            if (s.ProfileSerial(devices[1]) != "192.168.178.42:5555")
                throw new Exception("ProfileSerial must prefer an existing address profile");

            // 13. Wi-Fi address with mobile data on
            string routes = "10.64.3.0/30 dev rmnet_data1 proto kernel scope link src 10.64.3.2\n"
                + "192.168.178.0/24 dev wlan0 proto kernel scope link src 192.168.178.42\n";
            if (AdbHelpers.ParseWifiIp(routes) != "192.168.178.42")
                throw new Exception("ParseWifiIp must prefer the wlan route: " + AdbHelpers.ParseWifiIp(routes));

            // 14. Quality presets keep the display mode, the default shows the whole screen
            MirrorProfile p = new MirrorProfile();
            if (p.Mode != DisplayMode.Letterbox) throw new Exception("Default display mode must not crop");
            p.Mode = DisplayMode.Stretched;
            p.ApplyPreset("gaming");
            p.ApplyPreset("wifi");
            if (p.Mode != DisplayMode.Stretched) throw new Exception("Quality presets must keep the display mode");
        }

        private static void RunChecksumTests()
        {
            // 15. An update without a matching checksum must never be installed
            string file = Path.Combine(Path.GetTempPath(), "yfmirror-verify-" + Guid.NewGuid().ToString("N") + ".zip");
            File.WriteAllText(file, "yfmirror-test", Encoding.ASCII);
            try
            {
                string good = UpdateChecker.ComputeFileSha256(file);
                UpdateChecker.VerifyChecksum(good + "  a.zip\n", "a.zip", file);
                foreach (string sums in new string[] { "", good + "  other.zip\n", new string('0', 64) + "  a.zip\n" })
                {
                    bool rejected = false;
                    try
                    {
                        UpdateChecker.VerifyChecksum(sums, "a.zip", file);
                    }
                    catch (Exception)
                    {
                        rejected = true;
                    }
                    if (!rejected) throw new Exception("VerifyChecksum accepted: " + sums);
                }
            }
            finally
            {
                File.Delete(file);
            }
        }

        private static void Expect(string args, string flag)
        {
            if (args.IndexOf(flag, StringComparison.Ordinal) < 0)
                throw new Exception("Missing " + flag + " in " + args);
        }
    }
}
