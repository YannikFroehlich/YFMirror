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
    }

    internal sealed class DeviceAppEntry
    {
        public string PackageName;
        public string Name;
        public bool IsSystem;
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

    internal static class AdbHelpers
    {
        private static readonly Regex RouteSrcRegex = new Regex(@"\bsrc\s+(\d{1,3}(?:\.\d{1,3}){3})\b");
        private static readonly Regex InetAddrRegex = new Regex(@"\binet\s+(\d{1,3}(?:\.\d{1,3}){3})/");
        private static readonly Regex MdnsLineRegex = new Regex(@"^(\S+)\s+(_adb-tls-(?:connect|pairing)\._tcp\.?)\s+(\S+:\d+)\s*$");
        private static readonly Regex PkgRegex = new Regex(@"^[a-zA-Z][a-zA-Z0-9_]*(\.[a-zA-Z0-9_]+)+$");

        public static string ParseWifiIp(string output)
        {
            if (string.IsNullOrEmpty(output)) return null;
            string[] lines = output.Split(new char[] { '\n' });
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                Match m = RouteSrcRegex.Match(line);
                if (m.Success)
                {
                    string ip = m.Groups[1].Value;
                    if (!ip.StartsWith("127.")) return ip;
                }
            }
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
