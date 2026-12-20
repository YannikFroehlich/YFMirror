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

        private static int RunSelfTest()
        {
            try
            {
                // 1-8: settings, profiles, parsers and updater (also run in CI, see LogicTests)
                LogicTests.Run();

                AdbDevice d = new AdbDevice { Serial = "R5CR12345", State = "device", DisplayName = "Galaxy Tab S7" };

                // 9. UI smoke test: DeviceTile construction & layout for USB and Wi-Fi devices
                using (TileFlow testFlow = new TileFlow { Size = new Size(760, 200) })
                using (DeviceTile usbTile = new DeviceTile(d, true, delegate { }, delegate { }, delegate { }, null, false))
                using (DeviceTile activeTile = new DeviceTile(d, true, delegate { }, delegate { }, delegate { }, delegate { }, true))
                using (DeviceTile wifiTile = new DeviceTile(
                    new AdbDevice { Serial = "192.168.178.42:5555", State = "device", DisplayName = "SM T970", IsWireless = true },
                    false, delegate { }, delegate { }, delegate { }, null, false))
                {
                    testFlow.Controls.Add(usbTile);
                    testFlow.Controls.Add(wifiTile);
                    testFlow.Controls.Add(activeTile);
                    testFlow.PerformLayout();
                    if (usbTile.Width <= 0 || usbTile.Height <= 0 || wifiTile.Width <= 0 || wifiTile.Height <= 0)
                        throw new Exception("DeviceTile collapsed to zero size");
                    if (usbTile.Controls.Count != 3 || wifiTile.Controls.Count != 3)
                        throw new Exception("DeviceTile missing action buttons");
                    if (activeTile.Controls[0].Text != "Beenden" || activeTile.Controls[2].Text != "Fokussieren")
                        throw new Exception("Active DeviceTile has wrong buttons");
                    foreach (DeviceTile tile in new DeviceTile[] { usbTile, activeTile })
                    {
                        foreach (Control btn in tile.Controls)
                        {
                            if (btn.Width <= 0 || btn.Height <= 0 || btn.Left < 0 || btn.Right > tile.Width)
                                throw new Exception("DeviceTile button bounds invalid: " + btn.Text + " " + btn.Bounds);
                        }
                    }
                }

                // 10. Session tracking: exit code and stderr of a real process, Stop(), readable messages
                string failure = RunTestSession("/c echo INFO: x& echo ERROR: Could not open codec 1>&2& exit 1", false);
                if (failure != "1|ERROR: Could not open codec") throw new Exception("Session exit capture failed: " + failure);
                if (RunTestSession("/c ping -n 30 127.0.0.1", true) == null) throw new Exception("Session did not stop");
                if (MirrorSession.DescribeFailure(1, new string[] { "[server] ERROR: Camera mirroring is not supported" }).IndexOf("Kamera", StringComparison.Ordinal) < 0
                    || MirrorSession.DescribeFailure(2, new string[0]).IndexOf("getrennt", StringComparison.Ordinal) < 0
                    || MirrorSession.DescribeFailure(1, new string[0]).IndexOf("Code 1", StringComparison.Ordinal) < 0)
                    throw new Exception("DescribeFailure failed");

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
