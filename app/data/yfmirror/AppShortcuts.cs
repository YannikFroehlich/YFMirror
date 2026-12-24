using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;

namespace YFMirror
{
    // "Start this Android app on this device": the arguments of a Windows shortcut, also passed on to an instance of
    // YFMirror that is already running.
    internal sealed class LaunchRequest
    {
        private const string Flag = "--launch-app";
        private const int MaxNameLength = 100;

        // AdbDevice.HardwareKey, the same over USB and Wi-Fi
        public readonly string Device;
        public readonly string Package;
        public readonly string Name;

        // Throws if the device or package name is not valid: both can come from outside of YFMirror.
        public LaunchRequest(string device, string package, string name)
        {
            if (!AdbHelpers.IsSerial(device) || !AdbHelpers.IsPackageName(package)) throw new ArgumentException("Die Verknüpfung ist ungültig.");
            Device = device;
            Package = package;
            Name = CleanName(name, package);
        }

        // null without the flag. Throws ArgumentException if the values behind it are missing or not valid.
        public static LaunchRequest FromArgs(string[] args)
        {
            int flag = Array.IndexOf(args, Flag);
            if (flag < 0) return null;
            return new LaunchRequest(
                flag + 1 < args.Length ? args[flag + 1] : null,
                flag + 2 < args.Length ? args[flag + 2] : null,
                flag + 3 < args.Length ? args[flag + 3] : null);
        }

        public string ToArgs()
        {
            return Flag + " \"" + Device + "\" \"" + Package + "\" \"" + Name + "\"";
        }

        // The name is chosen by the app: it must not end the quotes around it or start a new line.
        private static string CleanName(string name, string package)
        {
            StringBuilder clean = new StringBuilder();
            foreach (char c in name ?? "")
            {
                if (clean.Length < MaxNameLength && c != '"') clean.Append(char.IsControl(c) ? ' ' : c);
            }
            string result = clean.ToString().Trim().TrimEnd('\\', ' ');
            return result.Length == 0 ? package : result;
        }

        // One pipe per Windows session, like the mutex for the single instance
        private static string PipeName()
        {
            using (Process self = Process.GetCurrentProcess()) return "YFMirror.LaunchApp." + self.SessionId;
        }

        // Throws if the running instance does not answer.
        public void SendToRunningInstance()
        {
            using (NamedPipeClientStream pipe = new NamedPipeClientStream(".", PipeName(), PipeDirection.Out))
            {
                pipe.Connect(10000);
                using (StreamWriter writer = new StreamWriter(pipe, new UTF8Encoding(false)))
                {
                    writer.WriteLine(Device);
                    writer.WriteLine(Package);
                    writer.WriteLine(Name);
                }
            }
        }

        // Calls onRequest on a background thread for every request of another instance.
        public static void Listen(Action<LaunchRequest> onRequest)
        {
            Thread listener = new Thread(delegate()
            {
                while (true)
                {
                    try
                    {
                        using (NamedPipeServerStream pipe = new NamedPipeServerStream(PipeName(), PipeDirection.In))
                        {
                            pipe.WaitForConnection();
                            using (StreamReader reader = new StreamReader(pipe, Encoding.UTF8))
                            {
                                onRequest(new LaunchRequest(reader.ReadLine(), reader.ReadLine(), reader.ReadLine()));
                            }
                        }
                    }
                    catch (ArgumentException)
                    {
                        // Not a valid request
                    }
                    catch (IOException)
                    {
                        // The other side is gone, or the pipe is still in use for a moment
                        Thread.Sleep(500);
                    }
                    catch (UnauthorizedAccessException)
                    {
                        // The pipe belongs to somebody else: shortcuts then report that YFMirror does not answer
                        return;
                    }
                }
            });
            listener.IsBackground = true;
            listener.Start();
        }
    }

    internal static class AppShortcuts
    {
        // Creates "App (device).lnk" in a folder and returns its path. An existing one is replaced.
        public static string Create(string folder, string exe, LaunchRequest request, string deviceName)
        {
            string path = Path.Combine(folder, Captures.SafeFileName(request.Name + " (" + deviceName + ")") + ".lnk");
            IShellLinkW link = (IShellLinkW)new ShellLink();
            try
            {
                link.SetPath(exe);
                link.SetArguments(request.ToArgs());
                link.SetWorkingDirectory(Path.GetDirectoryName(exe));
                link.SetDescription(request.Name + " auf " + deviceName + " mit YFMirror starten");
                ((IPersistFile)link).Save(path, true);
            }
            finally
            {
                Marshal.ReleaseComObject(link);
            }
            return path;
        }

        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        private class ShellLink
        {
        }

        // All methods up to the last one used, in the order of the COM interface.
        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int size, IntPtr findData, uint flags);
            void GetIDList(out IntPtr idList);
            void SetIDList(IntPtr idList);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, int size);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder folder, int size);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string folder);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int size);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
            void GetHotkey(out short hotkey);
            void SetHotkey(short hotkey);
            void GetShowCmd(out int command);
            void SetShowCmd(int command);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int size, out int index);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
            void Resolve(IntPtr window, uint flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
        }
    }
}
