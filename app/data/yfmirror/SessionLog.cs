using System;
using System.Collections.Generic;

namespace YFMirror
{
    // The latest output of all scrcpy sessions, for the log page. Written from background threads.
    internal sealed class SessionLog
    {
        internal const int MaxLines = 2000;

        private readonly Queue<string> lines = new Queue<string>();
        private int version;

        public int Version
        {
            get { lock (lines) return version; }
        }

        public void Add(string source, string text)
        {
            lock (lines)
            {
                lines.Enqueue(DateTime.Now.ToString("HH:mm:ss") + "  [" + source + "]  " + text);
                if (lines.Count > MaxLines) lines.Dequeue();
                version++;
            }
        }

        public void Clear()
        {
            lock (lines)
            {
                lines.Clear();
                version++;
            }
        }

        public string GetText()
        {
            lock (lines) return string.Join("\r\n", lines.ToArray());
        }
    }
}
