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
    internal sealed class UpdateCheckResult
    {
        public bool Success;
        public bool UpdateAvailable;
        public string LatestTag;
        public string ReleaseUrl;
        public string PublishedAt;
        public string DownloadUrl;
        public string AssetName;
        public string ChecksumsUrl;
        public string ErrorMessage;
    }

    internal static class UpdateChecker
    {
        public const string PrimaryRepo = "YannikFroehlich/YFMirror";
        public const string FallbackRepo = "YannikFroehlich/scrcpy";
        // Shown by local builds; release builds get their version from release/build_windows.sh.
        private const string DevVersion = "0.0-dev";

        private static readonly Regex TagRegex = new Regex("\"tag_name\"\\s*:\\s*\"([^\"]+)\"");
        private static readonly Regex UrlRegex = new Regex("\"html_url\"\\s*:\\s*\"(https://github\\.com/[^\"]+/releases/tag/[^\"]+)\"");
        private static readonly Regex DateRegex = new Regex("\"published_at\"\\s*:\\s*\"([^\"]+)\"");
        private static readonly Regex DownloadUrlRegex = new Regex("\"browser_download_url\"\\s*:\\s*\"(https://github\\.com/[^\"]+)\"");

        public static bool Is64BitWindows()
        {
            if (IntPtr.Size == 8) return true;
            try
            {
                string wow = Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432");
                if (!string.IsNullOrEmpty(wow)) return true;
            }
            catch
            {
            }
            return false;
        }

        public static void ParseAssets(string json, bool is64Bit, out string downloadUrl, out string assetName, out string checksumsUrl)
        {
            downloadUrl = null;
            assetName = null;
            checksumsUrl = null;
            if (string.IsNullOrEmpty(json)) return;

            string preferredArch = is64Bit ? "win64" : "win32";
            string fallbackUrl = null;
            string fallbackName = null;

            MatchCollection matches = DownloadUrlRegex.Matches(json);
            foreach (Match m in matches)
            {
                string url = m.Groups[1].Value;
                int slash = url.LastIndexOf('/');
                string name = slash >= 0 ? url.Substring(slash + 1) : url;
                string lower = name.ToLowerInvariant();

                if (lower == "sha256sums.txt")
                {
                    checksumsUrl = url;
                }
                else if (lower.EndsWith(".zip") && lower.IndexOf(preferredArch, StringComparison.Ordinal) >= 0)
                {
                    downloadUrl = url;
                    assetName = name;
                }
                else if (lower.EndsWith(".zip") && lower.IndexOf("win32", StringComparison.Ordinal) >= 0 && fallbackUrl == null)
                {
                    fallbackUrl = url;
                    fallbackName = name;
                }
            }

            if (downloadUrl == null && fallbackUrl != null)
            {
                downloadUrl = fallbackUrl;
                assetName = fallbackName;
            }
        }

        public static string ParseSha256ForAsset(string checksumsText, string assetName)
        {
            if (string.IsNullOrEmpty(checksumsText) || string.IsNullOrEmpty(assetName)) return null;
            string[] lines = checksumsText.Split(new char[] { '\n' });
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length < 66) continue;
                int sp = line.IndexOfAny(new char[] { ' ', '\t' });
                if (sp != 64) continue;
                string hash = line.Substring(0, 64).Trim();
                string file = line.Substring(sp).Trim().TrimStart(new char[] { '*' });
                int slash = file.LastIndexOf('/');
                if (slash >= 0) file = file.Substring(slash + 1);
                if (string.Equals(file, assetName, StringComparison.OrdinalIgnoreCase))
                {
                    return hash.ToLowerInvariant();
                }
            }
            return null;
        }

        public static string ComputeFileSha256(string filePath)
        {
            using (SHA256Managed sha = new SHA256Managed())
            using (FileStream fs = File.OpenRead(filePath))
            {
                byte[] hash = sha.ComputeHash(fs);
                StringBuilder sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                {
                    sb.Append(hash[i].ToString("x2"));
                }
                return sb.ToString();
            }
        }

        public static bool CanWriteToDirectory(string dir)
        {
            try
            {
                string probe = Path.Combine(dir, ".yfmirror-update-test-" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static string FetchText(string url, string currentVersion)
        {
            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; } catch { }
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "YFMirror/" + currentVersion;
            req.AllowAutoRedirect = true;
            req.Timeout = 10000;
            req.ReadWriteTimeout = 10000;
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (Stream stream = resp.GetResponseStream())
            using (StreamReader reader = new StreamReader(stream))
            {
                return reader.ReadToEnd();
            }
        }

        public static void DownloadFileWithProgress(string url, string destinationPath, string currentVersion, Action<long, long> onProgress)
        {
            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; } catch { }
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "YFMirror/" + currentVersion;
            req.AllowAutoRedirect = true;
            req.Timeout = 15000;
            req.ReadWriteTimeout = 30000;

            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (Stream input = resp.GetResponseStream())
            using (FileStream output = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                long total = resp.ContentLength;
                long received = 0;
                byte[] buffer = new byte[32768];
                int lastReportedPct = -1;
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    output.Write(buffer, 0, read);
                    received += read;
                    int pct = total > 0 ? (int)((received * 100L) / total) : 0;
                    if (onProgress != null && (pct != lastReportedPct || total <= 0))
                    {
                        lastReportedPct = pct;
                        onProgress(received, total);
                    }
                }
                if (onProgress != null) onProgress(received, total > 0 ? total : received);
            }
        }

        public static string FindExtractedPayloadDir(string extractRoot)
        {
            if (File.Exists(Path.Combine(extractRoot, "YFMirror.exe")))
            {
                return extractRoot;
            }
            string[] subdirs = Directory.GetDirectories(extractRoot);
            foreach (string sub in subdirs)
            {
                if (File.Exists(Path.Combine(sub, "YFMirror.exe")))
                {
                    return sub;
                }
            }
            return null;
        }

        public static void ExtractZipWithPowerShell(string zipPath, string destinationDir)
        {
            if (Directory.Exists(destinationDir))
            {
                Directory.Delete(destinationDir, true);
            }
            Directory.CreateDirectory(destinationDir);

            ProcessStartInfo psi = new ProcessStartInfo(
                "powershell.exe",
                "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"Expand-Archive -LiteralPath $env:YFM_ZIP -DestinationPath $env:YFM_DST -Force\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };
            psi.EnvironmentVariables["YFM_ZIP"] = zipPath;
            psi.EnvironmentVariables["YFM_DST"] = destinationDir;

            using (Process p = Process.Start(psi))
            {
                string stderr = p.StandardError.ReadToEnd();
                p.WaitForExit(60000);
                if (p.ExitCode != 0)
                {
                    throw new Exception("Entpacken fehlgeschlagen: " + stderr.Trim());
                }
            }
        }

        // Closes the mirror windows of this installation, also those left over from an earlier YFMirror run.
        public static void StopScrcpyIn(string dir)
        {
            string root = dir.TrimEnd(new char[] { '\\' }) + "\\";
            foreach (Process p in Process.GetProcessesByName("scrcpy"))
            {
                using (p)
                {
                    try
                    {
                        if (!p.MainModule.FileName.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                        // Regular close first, so that scrcpy restores the device settings and finishes a recording.
                        if (p.CloseMainWindow() && p.WaitForExit(30000)) continue;
                        p.Kill();
                        p.WaitForExit(3000);
                    }
                    catch (InvalidOperationException)
                    {
                        // already gone
                    }
                    catch (Win32Exception)
                    {
                        // belongs to another user
                    }
                }
            }
        }

        // The paths reach the script through the environment, never as text in the file: cmd.exe reads batch
        // files in the OEM code page, so an umlaut in the user name would break an ANSI or UTF-8 script,
        // and a "%" in a path would be expanded.
        // Exit code 0 = updated, 1 = some files could not be replaced. The last line deletes the script itself, so
        // it must be one line and use "exit" ("exit /b" reads the file again and fails).
        internal const string ApplyScript =
            "@echo off\r\n" +
            "setlocal DisableDelayedExpansion\r\n" +
            "set \"PATH=%SystemRoot%\\System32;%PATH%\"\r\n" +
            "set /a TRIES=0\r\n" +
            ":waitloop\r\n" +
            "tasklist /FI \"PID eq %YFM_PID%\" /NH 2>NUL | find \" %YFM_PID% \" >NUL\r\n" +
            "if errorlevel 1 goto apply\r\n" +
            "set /a TRIES+=1\r\n" +
            "if %TRIES% GEQ 20 goto apply\r\n" +
            "ping -n 2 127.0.0.1 >NUL\r\n" +
            "goto waitloop\r\n" +
            ":apply\r\n" +
            "if exist \"%YFM_DST%\\adb.exe\" \"%YFM_DST%\\adb.exe\" kill-server >NUL 2>&1\r\n" +
            "ping -n 2 127.0.0.1 >NUL\r\n" +
            "set RESULT=0\r\n" +
            "robocopy \"%YFM_SRC%\" \"%YFM_DST%\" /E /R:10 /W:1 /NFL /NDL /NJH /NJS /NC /NS /NP >NUL\r\n" +
            "if errorlevel 8 set RESULT=1\r\n" +
            "if not defined YFM_NOSTART start \"\" \"%YFM_DST%\\YFMirror.exe\"\r\n" +
            "ping -n 3 127.0.0.1 >NUL\r\n" +
            "rmdir /s /q \"%YFM_WORK%\" >NUL 2>&1 & exit %RESULT%\r\n";

        public static Process LaunchApplyScript(string workRoot, string payloadDir, string targetDir, int currentPid, bool startAfterwards)
        {
            char[] slash = new char[] { '\\' };
            string scriptPath = Path.Combine(workRoot, "apply-update.cmd");
            File.WriteAllText(scriptPath, ApplyScript, Encoding.ASCII);

            ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", "/d /c \"\"" + scriptPath + "\"\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetTempPath()
            };
            psi.EnvironmentVariables["YFM_PID"] = currentPid.ToString();
            psi.EnvironmentVariables["YFM_SRC"] = payloadDir.TrimEnd(slash);
            psi.EnvironmentVariables["YFM_DST"] = targetDir.TrimEnd(slash);
            psi.EnvironmentVariables["YFM_WORK"] = workRoot.TrimEnd(slash);
            if (!startAfterwards) psi.EnvironmentVariables["YFM_NOSTART"] = "1";
            return Process.Start(psi);
        }

        // Throws unless the release lists a checksum for this file and it matches: without one, a damaged or
        // swapped download would be installed unnoticed.
        public static void VerifyChecksum(string checksumsText, string assetName, string filePath)
        {
            string expected = ParseSha256ForAsset(checksumsText, assetName);
            if (string.IsNullOrEmpty(expected))
            {
                throw new Exception("Das Release enthält keine SHA-256-Prüfsumme für " + assetName + ". Update aus Sicherheitsgründen abgebrochen.");
            }
            if (!string.Equals(expected, ComputeFileSha256(filePath), StringComparison.OrdinalIgnoreCase))
            {
                throw new Exception("SHA-256-Prüfsumme stimmt nicht überein! Update aus Sicherheitsgründen abgebrochen.");
            }
        }

        public static string GetCurrentVersion()
        {
            object[] attrs = Assembly.GetExecutingAssembly().GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), false);
            if (attrs != null && attrs.Length > 0)
            {
                AssemblyInformationalVersionAttribute info = attrs[0] as AssemblyInformationalVersionAttribute;
                if (info != null && !string.IsNullOrEmpty(info.InformationalVersion))
                {
                    return info.InformationalVersion.Trim();
                }
            }

            return DevVersion;
        }

        // The installer writes the version for "Apps" and YFAppCenter once; the in-app update only swaps files.
        // So an installed copy corrects the entry on start. Portable copies have no entry or another folder.
        public static void SyncInstalledVersion(string appDir, string version)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\YFMirror", true))
                {
                    string location = key == null ? null : key.GetValue("InstallLocation") as string;
                    char[] slash = new char[] { '\\' };
                    if (string.IsNullOrEmpty(location)
                        || !string.Equals(location.TrimEnd(slash), appDir.TrimEnd(slash), StringComparison.OrdinalIgnoreCase)) return;
                    key.SetValue("DisplayVersion", version.TrimStart(new char[] { 'v', 'V' }));
                }
            }
            catch
            {
            }
        }

        public static string FormatDisplayVersion(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "v" + DevVersion;
            string trimmed = raw.Trim();
            return (trimmed.StartsWith("v") || trimmed.StartsWith("V")) ? trimmed : "v" + trimmed;
        }

        public static UpdateCheckResult Check(string currentVersion)
        {
            // TLS 1.2 erzwingen (Enum-Wert 3072 fuer .NET 4.0 Kompatibilitaet)
            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
            }
            catch
            {
            }

            string json;
            string error;
            int statusCode;
            if (!FetchLatestRelease(PrimaryRepo, currentVersion, out json, out statusCode, out error))
            {
                if (statusCode == 404)
                {
                    if (!FetchLatestRelease(FallbackRepo, currentVersion, out json, out statusCode, out error))
                    {
                        return new UpdateCheckResult { Success = false, ErrorMessage = error };
                    }
                }
                else
                {
                    return new UpdateCheckResult { Success = false, ErrorMessage = error };
                }
            }

            Match tagMatch = TagRegex.Match(json);
            if (!tagMatch.Success)
            {
                return new UpdateCheckResult { Success = false, ErrorMessage = "Kein Release gefunden." };
            }

            string latestTag = tagMatch.Groups[1].Value;
            Match urlMatch = UrlRegex.Match(json);
            string releaseUrl = urlMatch.Success
                ? urlMatch.Groups[1].Value
                : "https://github.com/" + PrimaryRepo + "/releases";
            Match dateMatch = DateRegex.Match(json);
            string published = dateMatch.Success ? FormatIsoDate(dateMatch.Groups[1].Value) : "";

            string downloadUrl;
            string assetName;
            string checksumsUrl;
            ParseAssets(json, Is64BitWindows(), out downloadUrl, out assetName, out checksumsUrl);

            return new UpdateCheckResult
            {
                Success = true,
                LatestTag = latestTag,
                ReleaseUrl = releaseUrl,
                PublishedAt = published,
                DownloadUrl = downloadUrl,
                AssetName = assetName,
                ChecksumsUrl = checksumsUrl,
                UpdateAvailable = IsNewerVersion(latestTag, currentVersion)
            };
        }

        private static bool FetchLatestRelease(string repo, string currentVersion, out string json, out int statusCode, out string error)
        {
            json = null;
            statusCode = 0;
            error = null;
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create("https://api.github.com/repos/" + repo + "/releases/latest");
                req.UserAgent = "YFMirror/" + currentVersion;
                req.Accept = "application/vnd.github+json";
                req.Timeout = 8000;
                req.ReadWriteTimeout = 8000;

                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (Stream stream = resp.GetResponseStream())
                using (StreamReader reader = new StreamReader(stream))
                {
                    statusCode = (int)resp.StatusCode;
                    json = reader.ReadToEnd();
                    return true;
                }
            }
            catch (WebException ex)
            {
                HttpWebResponse httpResp = ex.Response as HttpWebResponse;
                if (httpResp != null)
                {
                    statusCode = (int)httpResp.StatusCode;
                    httpResp.Close();
                }
                error = statusCode == 404
                    ? "Kein öffentliches GitHub-Release gefunden (HTTP 404 – Repo privat oder noch kein Release)."
                    : statusCode > 0 ? "HTTP " + statusCode : ex.Message;
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static string FormatIsoDate(string iso)
        {
            DateTime dt;
            if (DateTime.TryParse(iso, out dt))
            {
                return dt.ToLocalTime().ToString("dd.MM.yyyy");
            }
            return "";
        }

        public static bool IsNewerVersion(string latestRaw, string currentRaw)
        {
            string latest = StripV(latestRaw);
            string current = StripV(currentRaw);
            if (string.Equals(latest, current, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            int[] lCore;
            int lCustom;
            bool lParsed = TryParseVersion(latest, out lCore, out lCustom);

            int[] cCore;
            int cCustom;
            bool cParsed = TryParseVersion(current, out cCore, out cCustom);

            if (!lParsed)
            {
                return false;
            }
            if (!cParsed)
            {
                return true;
            }

            for (int i = 0; i < 3; i++)
            {
                if (lCore[i] != cCore[i])
                {
                    return lCore[i] > cCore[i];
                }
            }

            if (lCustom != cCustom)
            {
                return lCustom > cCustom;
            }

            return !string.Equals(latest, current, StringComparison.OrdinalIgnoreCase);
        }

        private static string StripV(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Trim();
            if (s.StartsWith("v") || s.StartsWith("V")) return s.Substring(1);
            return s;
        }

        private static bool TryParseVersion(string v, out int[] core, out int customNum)
        {
            core = new int[] { 0, 0, 0 };
            customNum = 0;
            Match m = Regex.Match(v, @"^(\d+)(?:\.(\d+))?(?:\.(\d+))?(?:[-.](?:custom|yf|rev|build)\.?(\d+))?", RegexOptions.IgnoreCase);
            if (!m.Success) return false;

            int.TryParse(m.Groups[1].Value, out core[0]);
            if (m.Groups[2].Success) int.TryParse(m.Groups[2].Value, out core[1]);
            if (m.Groups[3].Success) int.TryParse(m.Groups[3].Value, out core[2]);
            if (m.Groups[4].Success) int.TryParse(m.Groups[4].Value, out customNum);
            return true;
        }
    }
}
