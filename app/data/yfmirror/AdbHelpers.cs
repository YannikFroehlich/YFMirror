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
    internal sealed class WifiEntry
    {
        public string Address;
        public string Name;
        // Disconnected by hand: not connected automatically until the user connects it again.
        public bool Paused;
    }

    internal sealed class DeviceAppEntry
    {
        public string PackageName;
        public string Name;
        public bool IsSystem;
        // Only for pinned apps: AdbDevice.HardwareKey; empty for all devices (pinned with an older version).
        public string Device = "";
    }

    internal sealed class MdnsEntry
    {
        public string ServiceName;
        public string Type;
        public string Address;

        public bool IsPairing
        {
            get { return Type != null && Type.IndexOf("pairing", StringComparison.OrdinalIgnoreCase) >= 0; }
        }
    }

    internal sealed class ToolResult
    {
        public int ExitCode;
        public string Stdout;
        public string Stderr;
    }

    // Read once when a device appears; an empty or -1 value is unknown.
    internal sealed class DeviceInfo
    {
        public string AndroidVersion = "";
        public string Resolution = "";
        public int BatteryPercent = -1;
        public bool Charging;

        public string Summary
        {
            get
            {
                List<string> parts = new List<string>();
                if (BatteryPercent >= 0) parts.Add("Akku " + BatteryPercent + " %" + (Charging ? " (lädt)" : ""));
                if (AndroidVersion.Length > 0) parts.Add("Android " + AndroidVersion);
                if (Resolution.Length > 0) parts.Add(Resolution);
                return string.Join(" · ", parts.ToArray());
            }
        }
    }

    internal static class AdbHelpers
    {
        // Prints everything ParseDeviceInfo() needs. "wm size" and "dumpsys battery" name their values themselves.
        public const string DeviceInfoCommand = "echo android: $(getprop ro.build.version.release); wm size; dumpsys battery";

        private static readonly Regex AndroidVersionRegex = new Regex(@"^android: (\S+)\s*$", RegexOptions.Multiline);
        private static readonly Regex ResolutionRegex = new Regex(@"^(Physical|Override) size: (\d+)x(\d+)\s*$", RegexOptions.Multiline);
        private static readonly Regex BatteryRegex = new Regex(@"^\s*(present|level|scale|status): (\S+)\s*$", RegexOptions.Multiline);
        private static readonly Regex DeviceLine = new Regex(@"^(\S+)\s+(device|unauthorized|authorizing|offline)\b(.*)$");
        private static readonly Regex ModelRegex = new Regex(@"model:(\S+)");
        private static readonly Regex MdnsSerialRegex = new Regex(@"^adb-(.+)-[^-.]+\._adb-tls-connect\b");
        private static readonly Regex SerialRegex = new Regex(@"^[A-Za-z0-9._:-]+$");
        private static readonly Regex RouteSrcRegex = new Regex(@"\bsrc\s+(\d{1,3}(?:\.\d{1,3}){3})\b");
        private static readonly Regex InetAddrRegex = new Regex(@"\binet\s+(\d{1,3}(?:\.\d{1,3}){3})/");
        private static readonly Regex MdnsLineRegex = new Regex(@"^(\S+)\s+(_adb-tls-(?:connect|pairing)\._tcp\.?)\s+(\S+:\d+)\s*$");
        private static readonly Regex PkgRegex = new Regex(@"^[a-zA-Z][a-zA-Z0-9_]*(\.[a-zA-Z0-9_]+)+$");
        private static readonly Regex PairGuidRegex = new Regex(@"\[guid=([^\]\s]+)\]");

        public static bool IsSerial(string value)
        {
            return value != null && SerialRegex.IsMatch(value);
        }

        public static bool IsPackageName(string value)
        {
            return value != null && PkgRegex.IsMatch(value);
        }

        // Runs a command line tool and returns stdout, or stderr if stdout is empty.
        // Throws TimeoutException (and ends the tool) if it does not finish in time.
        public static string RunCapture(string exe, string args, string workingDirectory, int timeoutMs)
        {
            ToolResult result = RunTool(exe, args, workingDirectory, timeoutMs, null);
            return result.Stdout.Trim().Length == 0 ? result.Stderr : result.Stdout;
        }

        // Runs a command line tool. onTick is called about four times per second while it runs; when it returns true,
        // the tool has made progress and the time limit starts again.
        public static ToolResult RunTool(string exe, string args, string workingDirectory, int timeoutMs, Func<Process, bool> onTick)
        {
            StringBuilder stdout = new StringBuilder();
            StringBuilder stderr = new StringBuilder();
            object gate = new object();
            int openStreams = 2;

            using (Process p = new Process())
            {
                p.StartInfo = new ProcessStartInfo(exe, args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    // adb and scrcpy write UTF-8 (app names with umlauts)
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                    WorkingDirectory = workingDirectory
                };
                // Both streams are read at the same time: a full stderr buffer would block the tool otherwise.
                Action<StringBuilder, string> collect = delegate(StringBuilder target, string line)
                {
                    lock (gate)
                    {
                        if (line != null)
                        {
                            target.Append(line).Append('\n');
                            return;
                        }
                        openStreams--;
                        Monitor.PulseAll(gate);
                    }
                };
                p.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e) { collect(stdout, e.Data); };
                p.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e) { collect(stderr, e.Data); };
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();

                bool exited = onTick == null && p.WaitForExit(timeoutMs);
                Stopwatch idle = Stopwatch.StartNew();
                while (onTick != null && !exited && idle.ElapsedMilliseconds < timeoutMs)
                {
                    exited = p.WaitForExit(250);
                    if (!exited && onTick(p)) idle.Restart();
                }
                if (!exited)
                {
                    try
                    {
                        p.Kill();
                    }
                    catch (InvalidOperationException)
                    {
                    }
                    catch (Win32Exception)
                    {
                    }
                    throw new TimeoutException(Path.GetFileNameWithoutExtension(exe) + " antwortet nicht (Zeitlimit " + timeoutMs / 1000 + " s).");
                }

                // The last lines may arrive after the exit. Never wait without a limit: an adb server started by
                // this call can inherit the pipes and keep them open.
                lock (gate)
                {
                    Stopwatch waited = Stopwatch.StartNew();
                    while (openStreams > 0 && waited.ElapsedMilliseconds < 1000)
                    {
                        Monitor.Wait(gate, 100);
                    }
                    return new ToolResult { ExitCode = p.ExitCode, Stdout = stdout.ToString(), Stderr = stderr.ToString() };
                }
            }
        }

        // Parses the output of DeviceInfoCommand. Missing parts (e.g. a TV without battery) stay unknown.
        public static DeviceInfo ParseDeviceInfo(string output)
        {
            DeviceInfo info = new DeviceInfo();
            output = output ?? "";
            Match android = AndroidVersionRegex.Match(output);
            if (android.Success) info.AndroidVersion = android.Groups[1].Value;
            // "Override" comes last and is the resolution in use
            foreach (Match m in ResolutionRegex.Matches(output))
            {
                info.Resolution = m.Groups[2].Value + " × " + m.Groups[3].Value;
            }

            // Some vendors add more blocks with the same names: the first value counts.
            Dictionary<string, string> battery = new Dictionary<string, string>();
            foreach (Match m in BatteryRegex.Matches(output))
            {
                if (!battery.ContainsKey(m.Groups[1].Value)) battery[m.Groups[1].Value] = m.Groups[2].Value;
            }
            string value;
            int level, scale;
            if (battery.TryGetValue("present", out value) && value == "false") return info;
            if (!battery.TryGetValue("level", out value) || !int.TryParse(value, out level) || level < 0) return info;
            if (!battery.TryGetValue("scale", out value) || !int.TryParse(value, out scale) || scale <= 0) scale = 100;
            info.BatteryPercent = Math.Min(100, (int)(level * 100L / scale));
            // BatteryManager.BATTERY_STATUS_CHARGING
            info.Charging = battery.TryGetValue("status", out value) && value == "2";
            return info;
        }

        // Parses the output of "adb devices -l".
        public static List<AdbDevice> ParseDeviceList(string output)
        {
            List<AdbDevice> result = new List<AdbDevice>();
            if (string.IsNullOrEmpty(output)) return result;
            foreach (string raw in output.Split(new char[] { '\n' }))
            {
                Match m = DeviceLine.Match(raw.Trim());
                if (!m.Success) continue;
                string serial = m.Groups[1].Value;
                Match model = ModelRegex.Match(m.Groups[3].Value);
                result.Add(new AdbDevice
                {
                    Serial = serial,
                    State = m.Groups[2].Value,
                    DisplayName = model.Success ? model.Groups[1].Value.Replace('_', ' ') : serial,
                    IsWireless = serial.IndexOf(':') >= 0 || serial.IndexOf("_adb-tls-connect", StringComparison.Ordinal) >= 0
                });
            }
            return result;
        }

        // "adb-R5CR12345-AbCdEf._adb-tls-connect._tcp" contains the hardware serial; null for "IP:port".
        public static string ParseMdnsSerial(string adbSerial)
        {
            Match m = MdnsSerialRegex.Match(adbSerial ?? "");
            return m.Success ? m.Groups[1].Value : null;
        }

        // Parses the output of "getprop ro.serialno"; "" if it is not a usable serial (e.g. an adb error).
        public static string ParseSerialProperty(string output)
        {
            string value = (output ?? "").Trim();
            return SerialRegex.IsMatch(value) && value != "unknown" ? value : "";
        }

        // Parses "ip route" or "ip addr". Prefers wlan interfaces: with mobile data on, the first route often
        // belongs to the mobile network, which the PC cannot reach.
        public static string ParseWifiIp(string output)
        {
            if (string.IsNullOrEmpty(output)) return null;
            string[] lines = output.Split(new char[] { '\n' });
            string firstRoute = null;
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                Match m = RouteSrcRegex.Match(line);
                if (m.Success)
                {
                    string ip = m.Groups[1].Value;
                    if (ip.StartsWith("127.")) continue;
                    if (line.IndexOf(" dev wlan", StringComparison.Ordinal) >= 0) return ip;
                    if (firstRoute == null) firstRoute = ip;
                }
            }
            if (firstRoute != null) return firstRoute;
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                Match m = InetAddrRegex.Match(line);
                if (m.Success)
                {
                    string ip = m.Groups[1].Value;
                    if (!ip.StartsWith("127.")) return ip;
                }
            }
            return null;
        }

        // adb lists "192.168.1.5" as "192.168.1.5:5555".
        public static string WithDefaultPort(string address)
        {
            return address.IndexOf(':') < 0 ? address + ":5555" : address;
        }

        public static bool IsConnectSuccess(string output)
        {
            return output != null && output.IndexOf("connected to", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // "Successfully paired to 192.168.1.5:37123 [guid=adb-R5CR12345-AbC12d]"; null if there is no guid.
        public static string ParsePairGuid(string output)
        {
            Match m = PairGuidRegex.Match(output ?? "");
            return m.Success ? m.Groups[1].Value : null;
        }

        // The service to connect to after pairing: the same device, or at least the same IP address.
        public static MdnsEntry FindPaired(List<MdnsEntry> services, string guid, string pairAddress)
        {
            int colon = pairAddress.LastIndexOf(':');
            string host = (colon < 0 ? pairAddress : pairAddress.Substring(0, colon)) + ":";
            MdnsEntry sameHost = null;
            foreach (MdnsEntry entry in services)
            {
                if (entry.IsPairing) continue;
                if (guid != null && entry.ServiceName == guid) return entry;
                if (entry.Address.StartsWith(host, StringComparison.Ordinal)) sameHost = entry;
            }
            return sameHost;
        }

        public static List<MdnsEntry> ParseMdnsServices(string output)
        {
            List<MdnsEntry> result = new List<MdnsEntry>();
            if (string.IsNullOrEmpty(output)) return result;
            string[] lines = output.Split(new char[] { '\n' });
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                Match m = MdnsLineRegex.Match(line);
                if (!m.Success) continue;
                result.Add(new MdnsEntry
                {
                    ServiceName = m.Groups[1].Value,
                    Type = m.Groups[2].Value,
                    Address = m.Groups[3].Value
                });
            }
            return result;
        }

        // Parst die Ausgabe von "scrcpy --list-apps" (inkl. umgebrochener Namen >= 30 Zeichen).
        public static List<DeviceAppEntry> ParseScrcpyAppList(string output)
        {
            List<DeviceAppEntry> result = new List<DeviceAppEntry>();
            if (string.IsNullOrEmpty(output)) return result;

            string[] lines = output.Split(new char[] { '\n' });
            string pendingName = null;
            bool pendingSystem = false;

            foreach (string raw in lines)
            {
                string trimmed = raw.TrimEnd(new char[] { '\r' });
                if (string.IsNullOrEmpty(trimmed.Trim())) continue;

                // Umgebrochene Folgezeile mit reinem Paketnamen
                if (pendingName != null)
                {
                    string pkgCandidate = trimmed.Trim();
                    if (PkgRegex.IsMatch(pkgCandidate))
                    {
                        result.Add(new DeviceAppEntry
                        {
                            Name = pendingName,
                            PackageName = pkgCandidate,
                            IsSystem = pendingSystem
                        });
                        pendingName = null;
                        continue;
                    }
                    pendingName = null;
                }

                string lead = trimmed.TrimStart((char[])null);
                if (!lead.StartsWith("* ") && !lead.StartsWith("- ")) continue;

                bool isSystem = lead.StartsWith("* ");
                string rest = lead.Substring(2).Trim();
                if (rest.Length == 0) continue;

                // Trennung zwischen App-Name und Paketname: mindestens 1 Leerzeichen vor gueltigem Paketnamen am Ende
                int lastSpace = rest.LastIndexOf(' ');
                if (lastSpace > 0)
                {
                    string maybePkg = rest.Substring(lastSpace + 1).Trim();
                    string maybeName = rest.Substring(0, lastSpace).Trim();
                    if (maybeName.Length > 0 && PkgRegex.IsMatch(maybePkg))
                    {
                        result.Add(new DeviceAppEntry
                        {
                            Name = maybeName,
                            PackageName = maybePkg,
                            IsSystem = isSystem
                        });
                        continue;
                    }
                }

                // Langer Name (>= 30 Zeichen) -> Paketname folgt in der naechsten Zeile
                pendingName = rest;
                pendingSystem = isSystem;
            }
            return result;
        }
    }

    internal sealed class AdbDevice
    {
        public string Serial;
        public string State;
        public string DisplayName;
        public bool IsWireless;
        // Only set for Wi-Fi devices, whose Serial is just an address; empty if it could not be read.
        public string HardwareSerial;

        // The same for all connections of a device, if its hardware serial is known.
        public string HardwareKey
        {
            get { return string.IsNullOrEmpty(HardwareSerial) ? Serial : HardwareSerial; }
        }

        public string ConnectionLabel
        {
            get { return IsWireless ? "WLAN" : "USB"; }
        }

        public bool IsReady
        {
            get { return State == "device"; }
        }

        public string Key
        {
            get { return Serial + "|" + State + "|" + DisplayName; }
        }
    }
}
