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
    internal sealed class AppSettings
    {
        public MirrorProfile DefaultProfile = new MirrorProfile();
        public Dictionary<string, MirrorProfile> DeviceProfiles = new Dictionary<string, MirrorProfile>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> DeviceNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public List<WifiEntry> RecentWifi = new List<WifiEntry>();
        public List<DeviceAppEntry> PinnedApps = new List<DeviceAppEntry>();

        // System-Tray & Automatik
        public bool MinimizeToTray = true;
        public bool StartMinimized = false;
        public bool AutoMirrorUsb = false;
        public bool AutoConnectWifi = true;
        public bool AutoMirrorWifi = false;

        // Recordings & screenshots; an empty folder stands for the default one
        public string RecordFolder = "";
        public bool RecordMp4 = false;
        public string ScreenshotFolder = "";
        public bool ScreenshotToClipboard = false;

        // Called after every Save() with the reason of the failure, or null.
        public Action<string> Saved;

        public string EffectiveRecordFolder
        {
            get { return RecordFolder.Length > 0 ? RecordFolder : DefaultFolder(Environment.SpecialFolder.MyVideos); }
        }

        public string EffectiveScreenshotFolder
        {
            get { return ScreenshotFolder.Length > 0 ? ScreenshotFolder : DefaultFolder(Environment.SpecialFolder.MyPictures); }
        }

        private static string DefaultFolder(Environment.SpecialFolder parent)
        {
            return Path.Combine(Environment.GetFolderPath(parent), "YFMirror");
        }

        private const string AutoStartRegPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AutoStartValueName = "YFMirror";

        private static string SettingsFilePath()
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "YFMirror");
            return Path.Combine(dir, "settings.ini");
        }

        public static AppSettings Load()
        {
            try
            {
                string path = SettingsFilePath();
                if (!File.Exists(path)) return new AppSettings();
                return ParseIni(File.ReadAllText(path, Encoding.UTF8));
            }
            catch
            {
                return new AppSettings();
            }
        }

        public static AppSettings ParseIni(string content)
        {
            AppSettings s = new AppSettings();
            if (string.IsNullOrEmpty(content)) return s;

            string section = "default";
            MirrorProfile currentProfile = s.DefaultProfile;
            string currentDeviceSerial = null;

            string[] lines = content.Split(new char[] { '\n' });
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;

                if (line.StartsWith("[") && line.EndsWith("]"))
                {
                    string header = line.Substring(1, line.Length - 2).Trim();
                    string lower = header.ToLowerInvariant();
                    if (lower == "default")
                    {
                        section = "default";
                        currentProfile = s.DefaultProfile;
                        currentDeviceSerial = null;
                    }
                    else if (lower == "tray")
                    {
                        section = "tray";
                        currentProfile = null;
                        currentDeviceSerial = null;
                    }
                    else if (lower == "wifi")
                    {
                        section = "wifi";
                        currentProfile = null;
                        currentDeviceSerial = null;
                    }
                    else if (lower == "capture")
                    {
                        section = "capture";
                        currentProfile = null;
                        currentDeviceSerial = null;
                    }
                    else if (lower == "apps")
                    {
                        section = "apps";
                        currentProfile = null;
                        currentDeviceSerial = null;
                    }
                    else if (lower.StartsWith("device:") && header.Length > 7)
                    {
                        section = "device";
                        currentDeviceSerial = header.Substring(7).Trim();
                        if (!s.DeviceProfiles.TryGetValue(currentDeviceSerial, out currentProfile))
                        {
                            currentProfile = s.DefaultProfile.Clone();
                            s.DeviceProfiles[currentDeviceSerial] = currentProfile;
                        }
                    }
                    continue;
                }

                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq).Trim().ToLowerInvariant();
                string rawVal = line.Substring(eq + 1).Trim();
                string val = rawVal.ToLowerInvariant();

                if (section == "tray")
                {
                    if (key == "minimize_to_tray") s.MinimizeToTray = MirrorProfile.ParseBool(val);
                    else if (key == "start_minimized") s.StartMinimized = MirrorProfile.ParseBool(val);
                    else if (key == "auto_mirror_usb") s.AutoMirrorUsb = MirrorProfile.ParseBool(val);
                    else if (key == "auto_connect_wifi") s.AutoConnectWifi = MirrorProfile.ParseBool(val);
                    else if (key == "auto_mirror_wifi") s.AutoMirrorWifi = MirrorProfile.ParseBool(val);
                }
                else if (section == "capture")
                {
                    if (key == "record_folder") s.RecordFolder = rawVal;
                    else if (key == "record_mp4") s.RecordMp4 = MirrorProfile.ParseBool(val);
                    else if (key == "screenshot_folder") s.ScreenshotFolder = rawVal;
                    else if (key == "screenshot_clipboard") s.ScreenshotToClipboard = MirrorProfile.ParseBool(val);
                }
                else if (section == "wifi" && key == "paused")
                {
                    s.PauseWifi(rawVal);
                }
                else if (section == "wifi" && key == "recent" && !string.IsNullOrEmpty(rawVal))
                {
                    int sep = rawVal.IndexOf('|');
                    string addr = sep >= 0 ? rawVal.Substring(0, sep).Trim() : rawVal.Trim();
                    string name = sep >= 0 ? rawVal.Substring(sep + 1).Trim() : "";
                    if (!string.IsNullOrEmpty(addr))
                    {
                        s.RecentWifi.Add(new WifiEntry { Address = addr, Name = name });
                    }
                }
                else if (section == "apps" && key == "pinned" && !string.IsNullOrEmpty(rawVal))
                {
                    int sep = rawVal.IndexOf('|');
                    string pkg = sep >= 0 ? rawVal.Substring(0, sep).Trim() : rawVal.Trim();
                    string name = sep >= 0 ? rawVal.Substring(sep + 1).Trim() : pkg;
                    if (!string.IsNullOrEmpty(pkg))
                    {
                        s.PinnedApps.Add(new DeviceAppEntry { PackageName = pkg, Name = name });
                    }
                }
                else if (section == "apps" && key == "pinned_on")
                {
                    string[] parts = rawVal.Split(new char[] { '|' }, 3);
                    if (parts.Length == 3 && parts[0].Length > 0 && parts[1].Length > 0)
                    {
                        s.PinnedApps.Add(new DeviceAppEntry { Device = parts[0], PackageName = parts[1], Name = parts[2] });
                    }
                }
                else if (currentProfile != null)
                {
                    if (section == "device" && key == "device_name" && !string.IsNullOrEmpty(currentDeviceSerial))
                    {
                        s.DeviceNames[currentDeviceSerial] = rawVal;
                    }
                    else
                    {
                        currentProfile.ParseKeyValue(key, val);
                    }
                }
            }

            return s;
        }

        public string SerializeIni()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("[default]");
            DefaultProfile.WriteTo(sb);
            sb.AppendLine();
            sb.AppendLine("[tray]");
            sb.AppendLine("minimize_to_tray=" + MirrorProfile.FormatBool(MinimizeToTray));
            sb.AppendLine("start_minimized=" + MirrorProfile.FormatBool(StartMinimized));
            sb.AppendLine("auto_mirror_usb=" + MirrorProfile.FormatBool(AutoMirrorUsb));
            sb.AppendLine("auto_connect_wifi=" + MirrorProfile.FormatBool(AutoConnectWifi));
            sb.AppendLine("auto_mirror_wifi=" + MirrorProfile.FormatBool(AutoMirrorWifi));
            sb.AppendLine();
            sb.AppendLine("[capture]");
            sb.AppendLine("record_folder=" + RecordFolder);
            sb.AppendLine("record_mp4=" + MirrorProfile.FormatBool(RecordMp4));
            sb.AppendLine("screenshot_folder=" + ScreenshotFolder);
            sb.AppendLine("screenshot_clipboard=" + MirrorProfile.FormatBool(ScreenshotToClipboard));

            if (RecentWifi.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("[wifi]");
                foreach (WifiEntry w in RecentWifi)
                {
                    sb.AppendLine("recent=" + w.Address + "|" + (w.Name ?? ""));
                    if (w.Paused) sb.AppendLine("paused=" + w.Address);
                }
            }

            if (PinnedApps.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("[apps]");
                foreach (DeviceAppEntry app in PinnedApps)
                {
                    sb.AppendLine((app.Device.Length == 0 ? "pinned=" : "pinned_on=" + app.Device + "|") + app.PackageName + "|" + (app.Name ?? app.PackageName));
                }
            }

            foreach (KeyValuePair<string, MirrorProfile> entry in DeviceProfiles)
            {
                sb.AppendLine();
                sb.AppendLine("[device:" + entry.Key + "]");
                string friendly;
                if (DeviceNames.TryGetValue(entry.Key, out friendly) && !string.IsNullOrEmpty(friendly))
                {
                    sb.AppendLine("device_name=" + friendly);
                }
                entry.Value.WriteTo(sb);
            }
            return sb.ToString();
        }

        public void Save()
        {
            string error = SaveTo(SettingsFilePath());
            if (Saved != null) Saved(error);
        }

        // Returns the reason if the settings could not be saved, otherwise null.
        public string SaveTo(string path)
        {
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                // Replaced in one step: a crash or full disk while writing must not cost the saved profiles.
                string temp = path + ".tmp";
                File.WriteAllText(temp, SerializeIni(), Encoding.UTF8);
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
                return null;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        // Key of the profile for a connected device. Over Wi-Fi this is the hardware serial, so the profile is the
        // same as over USB. A profile saved for the address itself (older versions) still wins.
        public string ProfileSerial(AdbDevice device)
        {
            return string.IsNullOrEmpty(device.HardwareSerial) || DeviceProfiles.ContainsKey(device.Serial)
                ? device.Serial
                : device.HardwareSerial;
        }

        public bool HasDeviceProfile(string serial)
        {
            return !string.IsNullOrEmpty(serial) && DeviceProfiles.ContainsKey(serial);
        }

        public MirrorProfile GetEffectiveProfile(string serial)
        {
            MirrorProfile custom;
            if (!string.IsNullOrEmpty(serial) && DeviceProfiles.TryGetValue(serial, out custom))
            {
                return custom;
            }
            return DefaultProfile;
        }

        public MirrorProfile GetOrCreateDeviceProfile(string serial, string displayName)
        {
            if (string.IsNullOrEmpty(serial)) return DefaultProfile;
            if (!string.IsNullOrEmpty(displayName))
            {
                DeviceNames[serial] = displayName;
            }
            MirrorProfile existing;
            if (DeviceProfiles.TryGetValue(serial, out existing))
            {
                return existing;
            }
            MirrorProfile created = DefaultProfile.Clone();
            DeviceProfiles[serial] = created;
            return created;
        }

        public void RemoveDeviceProfile(string serial)
        {
            if (string.IsNullOrEmpty(serial)) return;
            DeviceProfiles.Remove(serial);
        }

        public void AddRecentWifi(string address, string name)
        {
            if (string.IsNullOrEmpty(address)) return;
            string trimmed = address.Trim();
            for (int i = RecentWifi.Count - 1; i >= 0; i--)
            {
                if (string.Equals(RecentWifi[i].Address, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    if (string.IsNullOrEmpty(name)) name = RecentWifi[i].Name;
                    RecentWifi.RemoveAt(i);
                }
            }
            RecentWifi.Insert(0, new WifiEntry { Address = trimmed, Name = name ?? "" });
            while (RecentWifi.Count > 6) RecentWifi.RemoveAt(RecentWifi.Count - 1);
        }

        // Returns false if the address is not one of the recent ones.
        public bool PauseWifi(string address)
        {
            foreach (WifiEntry entry in RecentWifi)
            {
                if (!string.Equals(AdbHelpers.WithDefaultPort(entry.Address), AdbHelpers.WithDefaultPort(address), StringComparison.OrdinalIgnoreCase)) continue;
                entry.Paused = true;
                return true;
            }
            return false;
        }

        // The pinned apps of a device (AdbDevice.HardwareKey)
        public List<DeviceAppEntry> PinnedAppsOf(string device)
        {
            return PinnedApps.FindAll(delegate(DeviceAppEntry a)
            {
                return a.Device.Length == 0 || string.Equals(a.Device, device, StringComparison.OrdinalIgnoreCase);
            });
        }

        public bool IsAppPinned(string device, string packageName)
        {
            return PinnedAppsOf(device).Exists(delegate(DeviceAppEntry a) { return a.PackageName == packageName; });
        }

        public void TogglePinnedApp(string device, string packageName, string name)
        {
            List<DeviceAppEntry> pinned = PinnedAppsOf(device).FindAll(delegate(DeviceAppEntry a) { return a.PackageName == packageName; });
            foreach (DeviceAppEntry a in pinned) PinnedApps.Remove(a);
            if (pinned.Count > 0) return;
            PinnedApps.Add(new DeviceAppEntry
            {
                Device = device,
                PackageName = packageName,
                Name = string.IsNullOrEmpty(name) ? packageName : name
            });
        }

        public static bool IsWindowsAutoStartEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(AutoStartRegPath, false))
                {
                    if (key == null) return false;
                    object val = key.GetValue(AutoStartValueName);
                    return val != null && !string.IsNullOrEmpty(val.ToString());
                }
            }
            catch
            {
                return false;
            }
        }

        public static bool SetWindowsAutoStart(bool enabled)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(AutoStartRegPath, true))
                {
                    if (key == null) return false;
                    if (enabled)
                    {
                        string exe = Application.ExecutablePath;
                        key.SetValue(AutoStartValueName, "\"" + exe + "\" --minimized");
                    }
                    else
                    {
                        key.DeleteValue(AutoStartValueName, false);
                    }
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }
    }
}
