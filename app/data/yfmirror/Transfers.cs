using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace YFMirror
{
    // Installs APK files on a device and copies files to its Download folder.
    internal static class Transfers
    {
        private const string TargetFolder = "/sdcard/Download/";
        // Without any progress. Installing a large app takes minutes after the last byte was read.
        private const int IdleTimeoutMs = 10 * 60 * 1000;

        // Line of "adb ls": mode, size and time in hex, then the name
        private static readonly Regex ListLine = new Regex(@"^[0-9a-f]{8} [0-9a-f]{8,16} [0-9a-f]{8,16} (.+)$");
        private static readonly Regex InstallCode = new Regex(@"\bINSTALL_[A-Z0-9_]+");

        private static readonly string[,] InstallHints =
        {
            { "INSTALL_FAILED_UPDATE_INCOMPATIBLE", "Die App ist bereits mit einer anderen Signatur installiert. Deinstalliere sie zuerst am Gerät." },
            { "INSTALL_FAILED_VERSION_DOWNGRADE", "Auf dem Gerät ist bereits eine neuere Version installiert." },
            { "INSTALL_FAILED_OLDER_SDK", "Die App braucht eine neuere Android-Version." },
            { "INSTALL_FAILED_INSUFFICIENT_STORAGE", "Auf dem Gerät ist zu wenig Speicher frei." },
            { "INSTALL_FAILED_NO_MATCHING_ABIS", "Die App passt nicht zum Prozessor des Geräts." },
            { "INSTALL_FAILED_USER_RESTRICTED", "Das Gerät hat die Installation abgelehnt. Erlaube in den Entwickleroptionen die Installation über USB." },
            { "INSTALL_FAILED_MISSING_SPLIT", "Die APK ist nur ein Teil einer App und lässt sich nicht einzeln installieren." },
            { "INSTALL_FAILED_INVALID_APK", "Die APK ist beschädigt oder ungültig." },
            { "INSTALL_PARSE_FAILED", "Die APK ist beschädigt, ungültig oder nicht signiert." }
        };

        [StructLayout(LayoutKind.Sequential)]
        private struct IoCounters
        {
            public ulong ReadOperations;
            public ulong WriteOperations;
            public ulong OtherOperations;
            public ulong ReadBytes;
            public ulong WriteBytes;
            public ulong OtherBytes;
        }

        [DllImport("kernel32.dll")]
        private static extern bool GetProcessIoCounters(IntPtr process, out IoCounters counters);

        public static bool IsApk(string path)
        {
            return path.EndsWith(".apk", StringComparison.OrdinalIgnoreCase) && !Directory.Exists(path);
        }

        // Installs an APK file, or copies any other file or folder to the Download folder without replacing anything
        // there. Returns the result for the user; throws if it failed.
        public static string Send(string adb, string workingDirectory, string serial, string path, Action<int> onProgress)
        {
            string name = Path.GetFileName(path);
            // A drive ("D:\") has no name, and its backslash would also escape the closing quote of the argument.
            if (name.Length == 0 || path.IndexOf('"') >= 0) throw new Exception("Nur Dateien und Ordner lassen sich übertragen.");

            string device = "-s \"" + serial + "\" ";
            if (IsApk(path))
            {
                ToolResult install = Run(adb, device + "install -r \"" + path + "\"", workingDirectory, path, onProgress);
                if (install.ExitCode != 0) throw new Exception(DescribeInstallFailure(install.Stdout + "\n" + install.Stderr));
                return name + " installiert";
            }

            // Through the sync protocol, like "push": the names never reach a shell on the device.
            ToolResult list = AdbHelpers.RunTool(adb, device + "ls " + TargetFolder, workingDirectory, 30000, null);
            if (list.ExitCode != 0) throw new Exception(LastLine(list.Stderr));
            string target = FreeName(name, ParseNames(list.Stdout));
            ToolResult push = Run(adb, device + "push \"" + path + "\" \"" + TargetFolder + target + "\"", workingDirectory, path, onProgress);
            if (push.ExitCode != 0) throw new Exception(DescribePushFailure(push.Stdout + "\n" + push.Stderr));
            return target + " in „Download“ kopiert";
        }

        // adb shows no progress when its output is redirected. Instead, the bytes it has read so far are compared
        // with the size of the file.
        private static ToolResult Run(string adb, string args, string workingDirectory, string path, Action<int> onProgress)
        {
            long total = SizeOf(path);
            ulong lastRead = 0;
            return AdbHelpers.RunTool(adb, args, workingDirectory, IdleTimeoutMs, delegate(Process p)
            {
                IoCounters io;
                if (!GetProcessIoCounters(p.Handle, out io) || io.ReadBytes == lastRead) return false;
                lastRead = io.ReadBytes;
                onProgress(Percent(io.ReadBytes, total));
                return true;
            });
        }

        // Ends at 99: the device still has work to do after the last byte was read.
        public static int Percent(ulong done, long total)
        {
            return total <= 0 ? 0 : (int)Math.Min(99.0, done * 100.0 / total);
        }

        // 0 if it is unknown, then there is no progress but the transfer still works.
        private static long SizeOf(string path)
        {
            try
            {
                if (!Directory.Exists(path)) return new FileInfo(path).Length;
                long sum = 0;
                foreach (FileInfo file in new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories)) sum += file.Length;
                return sum;
            }
            catch (IOException)
            {
                return 0;
            }
            catch (UnauthorizedAccessException)
            {
                return 0;
            }
        }

        // Parses the output of "adb ls".
        public static HashSet<string> ParseNames(string output)
        {
            // The shared storage of Android ignores case
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in output.Split('\n'))
            {
                Match m = ListLine.Match(raw.TrimEnd('\r'));
                if (m.Success) names.Add(m.Groups[1].Value);
            }
            return names;
        }

        // "a.txt", or "a (1).txt" if that already exists.
        public static string FreeName(string name, HashSet<string> existing)
        {
            string candidate = name;
            for (int i = 1; existing.Contains(candidate); i++)
            {
                candidate = Path.GetFileNameWithoutExtension(name) + " (" + i.ToString(CultureInfo.InvariantCulture) + ")" + Path.GetExtension(name);
            }
            return candidate;
        }

        public static string DescribeInstallFailure(string output)
        {
            Match code = InstallCode.Match(output);
            if (!code.Success) return LastLine(output);
            for (int i = 0; i < InstallHints.GetLength(0); i++)
            {
                if (code.Value.StartsWith(InstallHints[i, 0], StringComparison.Ordinal)) return InstallHints[i, 1] + " (" + code.Value + ")";
            }
            return "Das Gerät hat die Installation abgelehnt. (" + code.Value + ")";
        }

        public static string DescribePushFailure(string output)
        {
            if (output.IndexOf("No space left", StringComparison.OrdinalIgnoreCase) >= 0) return "Auf dem Gerät ist zu wenig Speicher frei.";
            return LastLine(output);
        }

        private static string LastLine(string output)
        {
            string[] lines = output.Trim().Split('\n');
            string last = lines[lines.Length - 1].Trim();
            return last.Length == 0 ? "ADB hat keinen Grund genannt." : last;
        }
    }
}
