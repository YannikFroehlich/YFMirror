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
        // Runs cmd.exe as a session; returns "exit code|error lines", or null after 10 seconds.
        private static string RunTestSession(string args, bool stop)
        {
            using (ManualResetEvent done = new ManualResetEvent(false))
            {
                string result = null;
                MirrorSession session = new MirrorSession("test", SessionKind.Mirror, "", "Test");
                session.Start("cmd.exe", args, Path.GetTempPath(), delegate(MirrorSession ended, int exitCode)
                {
                    result = exitCode + "|" + string.Join("\n", ended.GetErrorLines());
                    done.Set();
                });
                if (stop) session.Stop();
                return done.WaitOne(10000) ? result : null;
            }
        }

        // Runs the real update script on folders with characters that broke it before.
        private static void TestApplyScript()
        {
            string root = Path.Combine(Path.GetTempPath(), "YFMirror-test-" + Guid.NewGuid().ToString("N"));
            string work = Path.Combine(root, "Jörg & Söhne 100% (Temp)");
            string source = Path.Combine(work, "extracted");
            string target = Path.Combine(root, "Größe %PATH% ł!");
            Process blocker = null;
            try
            {
                Directory.CreateDirectory(Path.Combine(source, "sub"));
                Directory.CreateDirectory(target);
                File.WriteAllText(Path.Combine(source, "sub", "new.txt"), "new");
                File.WriteAllText(Path.Combine(source, "scrcpy.exe"), "new");

                // A running "scrcpy.exe" in the target folder keeps its file locked until StopScrcpyIn()
                string locked = Path.Combine(target, "scrcpy.exe");
                File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), locked);
                blocker = Process.Start(new ProcessStartInfo(locked, "/k") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true });
                UpdateChecker.StopScrcpyIn(Path.Combine(root, "Größe"));
                if (blocker.HasExited) throw new Exception("StopScrcpyIn ended a process of another folder");
                UpdateChecker.StopScrcpyIn(target);
                if (!blocker.WaitForExit(2000)) throw new Exception("StopScrcpyIn left scrcpy running");

                using (Process script = UpdateChecker.LaunchApplyScript(work, source, target, blocker.Id, false))
                {
                    if (!script.WaitForExit(60000)) throw new Exception("Update script did not finish");
                    if (script.ExitCode != 0) throw new Exception("Update script failed: " + script.ExitCode);
                }
                if (File.ReadAllText(locked) != "new" || File.ReadAllText(Path.Combine(target, "sub", "new.txt")) != "new")
                    throw new Exception("Update script did not copy the files");
                if (Directory.Exists(work)) throw new Exception("Update script left its work folder behind");
            }
            finally
            {
                if (blocker != null) blocker.Dispose();
                Directory.Delete(root, true);
            }
        }

        private static void TestRunCapture()
        {
            string temp = Path.GetTempPath();
            // More output on stderr than the pipe holds, before stdout: must not block
            string output = AdbHelpers.RunCapture("cmd.exe", "/d /c \"(for /L %i in (1,1,3000) do @echo filler line %i 1>&2) & echo done\"", temp, 30000);
            if (output.Trim() != "done") throw new Exception("RunCapture failed: " + output);
            if (AdbHelpers.RunCapture("cmd.exe", "/d /c echo problem 1>&2", temp, 10000).Trim() != "problem")
                throw new Exception("RunCapture must return stderr if stdout is empty");

            Stopwatch elapsed = Stopwatch.StartNew();
            bool timedOut = false;
            try
            {
                AdbHelpers.RunCapture("ping.exe", "-n 30 127.0.0.1", temp, 500);
            }
            catch (TimeoutException)
            {
                timedOut = true;
            }
            if (!timedOut || elapsed.ElapsedMilliseconds > 10000) throw new Exception("RunCapture did not end a hanging tool");
        }

        private static DragDropEffects DragEffect(IDropTarget target, DataObject data)
        {
            DragEventArgs e = new DragEventArgs(data, 0, 0, 0, DragDropEffects.Copy | DragDropEffects.Move, DragDropEffects.None);
            target.OnDragEnter(e);
            return e.Effect;
        }

        // Creates a shortcut with special characters and starts it: it must pass on exactly the same values.
        private static void TestShortcut()
        {
            string folder = Path.Combine(Path.GetTempPath(), "YFMirror-lnk-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                string script = Path.Combine(folder, "args.cmd");
                File.WriteAllText(script, "@echo %*>\"%~dp0args.txt\"");
                LaunchRequest request = new LaunchRequest("S1", "com.a", "A/B 日本");
                string path = AppShortcuts.Create(folder, script, request, "Tab: 7");
                if (Path.GetFileName(path) != "A_B 日本 (Tab_ 7).lnk") throw new Exception("Wrong shortcut name: " + path);
                using (Process p = Process.Start(new ProcessStartInfo(path) { WindowStyle = ProcessWindowStyle.Hidden }))
                {
                    if (p == null || !p.WaitForExit(10000)) throw new Exception("Shortcut did not start");
                }
                string args = File.ReadAllText(Path.Combine(folder, "args.txt"));
                if (!args.StartsWith("--launch-app \"S1\" \"com.a\" \"A/B ", StringComparison.Ordinal)) throw new Exception("Wrong shortcut arguments: " + args);
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        private static int RunSelfTest()
        {
            try
            {
                // Settings, profiles, parsers and updater (also run in CI, see LogicTests)
                LogicTests.Run();

                AdbDevice d = new AdbDevice { Serial = "R5CR12345", State = "device", DisplayName = "Galaxy Tab S7" };

                // 9. UI smoke test: DeviceTile construction & layout for USB and Wi-Fi devices
                using (TileFlow testFlow = new TileFlow { Size = new Size(760, 200) })
                using (DeviceTile usbTile = new DeviceTile(d, true, delegate { }, delegate { }, delegate { }, null, false, delegate { }, delegate { }, false, delegate { }))
                using (DeviceTile activeTile = new DeviceTile(d, true, delegate { }, delegate { }, delegate { }, delegate { }, true, delegate { }, delegate { }, true, delegate { }))
                using (DeviceTile wifiTile = new DeviceTile(
                    new AdbDevice { Serial = "192.168.178.42:5555", State = "device", DisplayName = "SM T970", IsWireless = true },
                    false, delegate { }, delegate { }, delegate { }, null, false, delegate { }, delegate { }, false, delegate { }))
                {
                    testFlow.Controls.Add(usbTile);
                    testFlow.Controls.Add(wifiTile);
                    testFlow.Controls.Add(activeTile);
                    testFlow.PerformLayout();
                    if (usbTile.Width <= 0 || usbTile.Height <= 0 || wifiTile.Width <= 0 || wifiTile.Height <= 0)
                        throw new Exception("DeviceTile collapsed to zero size");
                    if (usbTile.Controls.Count != 6 || wifiTile.Controls.Count != 6)
                        throw new Exception("DeviceTile missing action buttons");
                    if (activeTile.Controls[0].Text != "Beenden" || activeTile.Controls[2].Text != "Fokussieren")
                        throw new Exception("Active DeviceTile has wrong buttons");
                    foreach (DeviceTile tile in new DeviceTile[] { usbTile, activeTile })
                    {
                        foreach (Control btn in tile.Controls)
                        {
                            if (btn is AccentProgressBar) continue;
                            if (btn.Width <= 0 || btn.Height <= 0 || btn.Left < 0 || btn.Right > tile.Width)
                                throw new Exception("DeviceTile button bounds invalid: " + btn.Text + " " + btn.Bounds);
                        }
                    }
                }

                // Dropping files on a tile: only for a ready device and while nothing is being transferred
                string[] dropped = null;
                DataObject files = new DataObject(DataFormats.FileDrop, new string[] { "C:\\a.apk" });
                using (DeviceTile tile = new DeviceTile(d, false, delegate { }, delegate { }, delegate { }, null, false, delegate { }, delegate { }, false, delegate(string[] f) { dropped = f; }))
                {
                    if (DragEffect(tile, files) != DragDropEffects.Copy) throw new Exception("DeviceTile refuses files");
                    if (DragEffect(tile, new DataObject("text")) != DragDropEffects.None) throw new Exception("DeviceTile accepts text");
                    ((IDropTarget)tile).OnDragDrop(new DragEventArgs(files, 0, 0, 0, DragDropEffects.Copy, DragDropEffects.Copy));
                    if (dropped == null || dropped.Length != 1) throw new Exception("DeviceTile lost the dropped files");
                    tile.SetTransfer("a", 5);
                    if (DragEffect(tile, files) != DragDropEffects.None) throw new Exception("DeviceTile accepts files during a transfer");
                }

                // 10. Session tracking: exit code and stderr of a real process, Stop(), readable messages
                string failure = RunTestSession("/c echo INFO: x& echo ERROR: Could not open codec 1>&2& exit 1", false);
                if (failure != "1|ERROR: Could not open codec") throw new Exception("Session exit capture failed: " + failure);
                if (RunTestSession("/c ping -n 30 127.0.0.1", true) == null) throw new Exception("Session did not stop");
                if (MirrorSession.DescribeFailure(1, new string[] { "[server] ERROR: Camera mirroring is not supported" }).IndexOf("Kamera", StringComparison.Ordinal) < 0
                    || MirrorSession.DescribeFailure(2, new string[0]).IndexOf("getrennt", StringComparison.Ordinal) < 0
                    || MirrorSession.DescribeFailure(1, new string[0]).IndexOf("Code 1", StringComparison.Ordinal) < 0)
                    throw new Exception("DescribeFailure failed");

                TestShortcut();

                // 11. Tools that hang or fill stderr, and the update script with a locked file and special characters
                TestRunCapture();
                TestApplyScript();

                return 0;
            }
            catch (Exception ex)
            {
                File.WriteAllText(Path.Combine(Path.GetTempPath(), "yfmirror-selftest-error.txt"), ex.ToString());
                return 1;
            }
        }
    }
}
