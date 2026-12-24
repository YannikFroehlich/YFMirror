using System;
using System.Collections.Generic;

namespace YFMirror
{
    // Decides when a recently used Wi-Fi address is tried again. An unreachable device is tried less and less
    // often, a device that was connected and got lost is tried again at once. UI thread only.
    internal sealed class WifiReconnect
    {
        private const int FirstDelaySeconds = 5;
        private const int MaxDelaySeconds = 300;

        private sealed class Attempt
        {
            public DateTime Next;
            public int Delay;
        }

        private readonly Dictionary<string, Attempt> attempts = new Dictionary<string, Attempt>(StringComparer.OrdinalIgnoreCase);

        public List<string> Due(List<WifiEntry> recent, List<AdbDevice> devices, DateTime now)
        {
            HashSet<string> present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (AdbDevice d in devices) present.Add(d.Serial);

            List<string> due = new List<string>();
            foreach (WifiEntry entry in recent)
            {
                string address = AdbHelpers.WithDefaultPort(entry.Address);
                Attempt attempt;
                if (entry.Paused || present.Contains(address)) attempts.Remove(address);
                else if (!attempts.TryGetValue(address, out attempt) || now >= attempt.Next) due.Add(address);
            }
            return due;
        }

        // To be called after every attempt; a successful one is forgotten as soon as the device is listed.
        public void Tried(string address, DateTime now)
        {
            Attempt attempt;
            if (attempts.TryGetValue(address, out attempt))
            {
                attempt.Delay = Math.Min(attempt.Delay * 2, MaxDelaySeconds);
            }
            else
            {
                attempt = new Attempt { Delay = FirstDelaySeconds };
                attempts[address] = attempt;
            }
            attempt.Next = now.AddSeconds(attempt.Delay);
        }

        // Wi-Fi devices that were not reachable before, neither over USB nor over another address.
        public static List<AdbDevice> NewlyReady(List<AdbDevice> devices, HashSet<string> knownHardware)
        {
            HashSet<string> skip = new HashSet<string>(knownHardware, StringComparer.OrdinalIgnoreCase);
            foreach (AdbDevice d in devices)
            {
                if (d.IsReady && !d.IsWireless) skip.Add(d.HardwareKey);
            }
            List<AdbDevice> result = new List<AdbDevice>();
            foreach (AdbDevice d in devices)
            {
                if (d.IsReady && d.IsWireless && skip.Add(d.HardwareKey)) result.Add(d);
            }
            return result;
        }
    }
}
