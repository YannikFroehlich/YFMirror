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
    internal enum SessionKind
    {
        Mirror,
        Camera,
        App
    }

    // Ein laufender scrcpy-Prozess. Liest stdout/stderr mit (sonst liefe der Puffer voll und scrcpy
    // bliebe stehen) und meldet das Ende ueber onExited, das auf einem Hintergrund-Thread laeuft.
    internal sealed class MirrorSession
    {
        private const int MaxErrorLines = 20;
        private const int SwRestore = 9;

        public readonly string Serial;
        public readonly SessionKind Kind;
        public readonly string Key;
        public readonly string Label;

        private readonly Process process = new Process();
        private readonly List<string> errorLines = new List<string>();
        private volatile bool stopRequested;

        // Set before Start()
        public string RecordPath;
        public SessionLog Log;

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hwnd, int command);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hwnd);

        public MirrorSession(string serial, SessionKind kind, string target, string label)
        {
            Serial = serial;
            Kind = kind;
            Key = MakeKey(serial, kind, target);
            Label = label;
        }

        public static string MakeKey(string serial, SessionKind kind, string target)
        {
            return serial + "|" + kind + "|" + target;
        }

        public bool StopRequested
        {
            get { return stopRequested; }
        }

        public void Start(string exe, string args, string workingDirectory, Action<MirrorSession, int> onExited)
        {
            process.StartInfo = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = workingDirectory
            };
            process.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e) { CollectLine(e.Data); };
            process.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e) { CollectLine(e.Data); };
            process.EnableRaisingEvents = true;
            process.Exited += delegate
            {
                // Die letzten Zeilen kommen evtl. erst nach dem Ende an. Nicht WaitForExit() ohne Zeitlimit:
                // Ein von scrcpy gestarteter adb-Server erbt die Pipe und haelt sie offen.
                Thread.Sleep(250);
                onExited(this, process.ExitCode);
            };
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }

        private void CollectLine(string line)
        {
            if (line == null) return;
            if (Log != null) Log.Add(Label, line);
            if (line.IndexOf("ERROR:", StringComparison.Ordinal) < 0) return;
            lock (errorLines)
            {
                if (errorLines.Count < MaxErrorLines) errorLines.Add(line.Trim());
            }
        }

        public string[] GetErrorLines()
        {
            lock (errorLines)
            {
                return errorLines.ToArray();
            }
        }

        // false, solange scrcpy noch kein Fenster geoeffnet hat.
        public bool Focus()
        {
            try
            {
                process.Refresh();
                IntPtr window = process.MainWindowHandle;
                if (window == IntPtr.Zero) return false;
                if (IsIconic(window)) ShowWindow(window, SwRestore);
                return SetForegroundWindow(window);
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        // Schliesst das Fenster regulaer, damit scrcpy am Geraet aufraeumt; haengt es, wird es beendet.
        public void Stop()
        {
            stopRequested = true;
            // Killed while it finishes the file, scrcpy would leave a damaged recording behind.
            int timeoutMs = RecordPath != null ? 30000 : 3000;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    process.Refresh();
                    if (!process.CloseMainWindow() || !process.WaitForExit(timeoutMs)) process.Kill();
                }
                catch (InvalidOperationException)
                {
                }
                catch (Win32Exception)
                {
                }
            });
        }

        // Lesbare Meldung zu einem fehlgeschlagenen Lauf; der Originaltext von scrcpy steht in Klammern dahinter.
        public static string DescribeFailure(int exitCode, string[] errorLines)
        {
            StringBuilder all = new StringBuilder();
            string detail = "";
            foreach (string line in errorLines)
            {
                string text = line.Substring(line.IndexOf("ERROR:", StringComparison.Ordinal) + 6).Trim();
                all.Append(text.ToLowerInvariant()).Append('\n');
                // Die erste Zeile nennt die Ursache, spaetere sind Folgefehler.
                if (detail.Length == 0) detail = text;
            }
            string log = all.ToString();

            string hint;
            if (exitCode == 2) hint = "Die Verbindung zum Gerät wurde getrennt.";
            else if (log.Contains("unauthorized")) hint = "Das Gerät hat diesen PC noch nicht erlaubt. Bestätige USB-Debugging am Gerät.";
            else if (log.Contains("camera")) hint = "Die Kamera konnte nicht geöffnet werden. Sie ist evtl. belegt, gesperrt oder wird nicht unterstützt (ab Android 12).";
            else if (log.Contains("virtual display")) hint = "Das Gerät unterstützt kein virtuelles Display (ab Android 10).";
            else if (log.Contains("encoder") || log.Contains("codec")) hint = "Das Gerät unterstützt den gewählten Codec nicht. Wähle im Profil einen anderen, z. B. H.264.";
            else if (log.Contains("adb")) hint = "ADB konnte das Gerät nicht erreichen. Prüfe Kabel oder WLAN-Verbindung.";
            else hint = "scrcpy wurde unerwartet beendet (Code " + exitCode + ").";

            return detail.Length == 0 ? hint : hint + " (" + detail + ")";
        }
    }
}
