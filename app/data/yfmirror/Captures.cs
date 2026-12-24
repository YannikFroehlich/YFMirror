using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace YFMirror
{
    // Screenshots and the file names of screenshots and recordings.
    internal static class Captures
    {
        private static readonly byte[] PngStart = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        private static readonly byte[] PngEnd = { 0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82 };

        public static string NewFile(string folder, string deviceName, string extension, DateTime now)
        {
            Directory.CreateDirectory(folder);
            return Path.Combine(folder, SafeFileName(deviceName) + " " + now.ToString("yyyy-MM-dd HH-mm-ss") + extension);
        }

        public static string SafeFileName(string text)
        {
            StringBuilder name = new StringBuilder();
            foreach (char c in text)
            {
                name.Append(c < ' ' || "\\/:*?\"<>|".IndexOf(c) >= 0 ? '_' : c);
            }
            return name.ToString().Trim();
        }

        // Takes a screenshot of the device and returns the PNG file.
        public static byte[] Screenshot(string adb, string serial, string workingDirectory)
        {
            using (Process p = new Process())
            {
                p.StartInfo = new ProcessStartInfo(adb, "-s \"" + serial + "\" exec-out screencap -p")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WorkingDirectory = workingDirectory
                };
                StringBuilder errors = new StringBuilder();
                p.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
                {
                    if (e.Data == null) return;
                    lock (errors) errors.Append(e.Data).Append(' ');
                };
                p.Start();
                p.BeginErrorReadLine();

                MemoryStream data = new MemoryStream();
                Stream output = p.StandardOutput.BaseStream;
                Thread reader = new Thread(delegate()
                {
                    try
                    {
                        output.CopyTo(data);
                    }
                    catch (IOException)
                    {
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                });
                reader.IsBackground = true;
                reader.Start();
                if (!p.WaitForExit(20000))
                {
                    try
                    {
                        p.Kill();
                    }
                    catch (InvalidOperationException)
                    {
                    }
                    throw new TimeoutException("Das Gerät antwortet nicht.");
                }
                if (!reader.Join(3000)) throw new TimeoutException("Das Bild wurde nicht vollständig übertragen.");

                byte[] png = ExtractPng(data.ToArray());
                if (png != null) return png;
                string detail;
                lock (errors) detail = errors.ToString().Trim();
                throw new Exception(detail.Length > 0 ? detail : "Das Gerät hat kein Bild geliefert.");
            }
        }

        // Some devices with several displays print a warning before the image. null if there is no complete image.
        public static byte[] ExtractPng(byte[] data)
        {
            int start = IndexOf(data, PngStart, 0);
            if (start < 0) return null;
            int end = data.Length - PngEnd.Length;
            while (end > start && !Matches(data, PngEnd, end)) end--;
            if (end <= start) return null;
            byte[] png = new byte[end + PngEnd.Length - start];
            Array.Copy(data, start, png, 0, png.Length);
            return png;
        }

        private static int IndexOf(byte[] data, byte[] pattern, int from)
        {
            for (int i = from; i <= data.Length - pattern.Length; i++)
            {
                if (Matches(data, pattern, i)) return i;
            }
            return -1;
        }

        private static bool Matches(byte[] data, byte[] pattern, int offset)
        {
            for (int i = 0; i < pattern.Length; i++)
            {
                if (data[offset + i] != pattern[i]) return false;
            }
            return true;
        }
    }
}
