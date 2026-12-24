// YFMirror - Windows GUI for scrcpy in the visual style of YFRemote.
// Polls "adb devices -l" in the background, shows available USB/WLAN devices as cards,
// supports per-device profiles, video/audio/comfort settings, system tray + auto-mirror on USB,
// wireless ADB connect, and GitHub Releases update checking.
//
// Must stay compatible with C# 5 and .NET Framework 4.0 APIs so it compiles with both
// Mono mcs (Linux CI) and Windows csc.exe without bundling a runtime.
// mcs also knows TrimStart()/TrimEnd() and Trim*/Split(char), which .NET Framework lacks: they compile but
// throw MissingMethodException on Windows. Pass a char[] (or (char[])null for whitespace) instead.
//
// Build: mcs (or csc) -target:winexe -win32icon:app/data/icon.ico
//        -r:System.Windows.Forms.dll -r:System.Drawing.dll
//        -out:YFMirror.exe app/data/yfmirror/*.cs [version.cs]
// Tests: release/test_gui.sh (logic tests under Mono), YFMirror.exe --selftest (incl. UI, Windows only)
//
// Files: Program.cs (entry point, single instance), MainForm.cs (window, tray), MainForm.*.cs (one file per page),
// SelfTest.cs (--selftest), LogicTests.cs, Theme.cs, Controls.cs, Profiles.cs,
// Settings.cs, AdbHelpers.cs, Sessions.cs, Updater.cs.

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

[assembly: AssemblyTitle("YFMirror")]
[assembly: AssemblyProduct("YFMirror")]
[assembly: AssemblyDescription("Android-Bildschirm am PC spiegeln (basiert auf scrcpy)")]

namespace YFMirror
{
    internal sealed partial class MainForm
    {
        [STAThread]
        private static int Main(string[] args)
        {
            bool forceMinimized = false;
            if (args != null)
            {
                foreach (string arg in args)
                {
                    if (string.Equals(arg, "--selftest", StringComparison.OrdinalIgnoreCase))
                    {
                        return RunSelfTest();
                    }
                    if (string.Equals(arg, "--minimized", StringComparison.OrdinalIgnoreCase))
                    {
                        forceMinimized = true;
                    }
                }
            }

            LaunchRequest launch;
            try
            {
                launch = LaunchRequest.FromArgs(args ?? new string[0]);
            }
            catch (ArgumentException ex)
            {
                MessageBox.Show(ex.Message, "YFMirror", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }

            // Only one YFMirror per user session: a second start brings the
            // running instance back from the tray and exits.
            bool ownsInstance;
            Mutex instanceMutex = new Mutex(true, InstanceMutexName, out ownsInstance);
            if (!ownsInstance)
            {
                try
                {
                    // Free if the previous owner exited (e.g. self-update restart)
                    ownsInstance = instanceMutex.WaitOne(0, false);
                }
                catch (AbandonedMutexException)
                {
                    ownsInstance = true;
                }
            }
            if (!ownsInstance && launch != null)
            {
                // Started by a shortcut: the running instance starts the app
                AllowSetForegroundWindow(-1);
                try
                {
                    launch.SendToRunningInstance();
                    return 0;
                }
                catch (Exception ex)
                {
                    MessageBox.Show("„" + launch.Name + "“ konnte nicht gestartet werden: Das laufende YFMirror antwortet nicht. (" + ex.Message + ")", "YFMirror", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return 1;
                }
            }
            if (!ownsInstance)
            {
                if (!forceMinimized)
                {
                    try
                    {
                        // Let the running instance take the foreground
                        AllowSetForegroundWindow(-1);
                        using (EventWaitHandle show = EventWaitHandle.OpenExisting(InstanceShowEventName))
                        {
                            show.Set();
                        }
                    }
                    catch
                    {
                    }
                }
                return 0;
            }

            Theme.EnableDpiAwareness();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            // With a shortcut only the window of the app appears, YFMirror itself stays in the tray.
            MainForm form = new MainForm(forceMinimized || launch != null);
            ListenForShowRequests(form);
            form.Shown += delegate
            {
                if (launch != null) form.RequestAppLaunch(launch);
                LaunchRequest.Listen(delegate(LaunchRequest request)
                {
                    form.SafeUiInvoke(delegate { form.RequestAppLaunch(request); });
                });
            };
            Application.Run(form);
            GC.KeepAlive(instanceMutex);
            return 0;
        }

        private const string InstanceMutexName = "Local\\YFMirror.SingleInstance";
        private const string InstanceShowEventName = "Local\\YFMirror.ShowWindow";

        [DllImport("user32.dll")]
        private static extern bool AllowSetForegroundWindow(int dwProcessId);

        private static void ListenForShowRequests(MainForm form)
        {
            EventWaitHandle show = new EventWaitHandle(false, EventResetMode.AutoReset, InstanceShowEventName);
            Thread listener = new Thread(delegate ()
            {
                while (show.WaitOne())
                {
                    try
                    {
                        if (form.IsDisposed) return;
                        form.BeginInvoke(new MethodInvoker(form.RestoreFromTray));
                    }
                    catch
                    {
                    }
                }
            });
            listener.IsBackground = true;
            listener.Start();
        }
    }
}
