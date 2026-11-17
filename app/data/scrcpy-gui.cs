// Minimal device picker for scrcpy on Windows.
// Polls "adb devices" every 2 seconds and lists connected devices.
// Double-click a device (or press Start) to mirror it.
//
// It must only use APIs of .NET Framework 4: mcs compiles against Mono's
// libraries, which have more overloads, so a mismatch only fails at runtime.
//
// Build: mcs (or csc) -target:winexe -win32icon:icon.ico
//        -r:System.Windows.Forms.dll -r:System.Drawing.dll
//        -out:scrcpy-gui.exe scrcpy-gui.cs

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;

[assembly: AssemblyTitle("scrcpy")]
[assembly: AssemblyProduct("scrcpy")]

class Device {
    public string Serial, State, Label;
    public override string ToString() { return Label; }
}

class ScrcpyGui : Form {
    static readonly string Dir = AppDomain.CurrentDomain.BaseDirectory;
    static readonly Regex DeviceLine =
        new Regex(@"^(\S+)\s+(device|unauthorized|authorizing|offline)\b(.*)$");
    static readonly Regex Model = new Regex(@"model:(\S+)");

    readonly ListBox list = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
    readonly Button button = new Button { Text = "Start", Dock = DockStyle.Bottom };
    readonly Label status = new Label { Dock = DockStyle.Top, TextAlign = ContentAlignment.MiddleLeft };
    string shownLabels;

    ScrcpyGui() {
        float scale;
        using (Graphics g = CreateGraphics()) scale = g.DpiX / 96f;

        Text = "scrcpy";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Font = new Font("Segoe UI", 10);
        ClientSize = new Size((int) (360 * scale), (int) (280 * scale));
        StartPosition = FormStartPosition.CenterScreen;
        button.Height = (int) (40 * scale);
        status.Height = (int) (28 * scale);

        // The Fill control must come first so the docked bars keep their space
        Controls.AddRange(new Control[] { list, button, status });

        list.DoubleClick += (s, e) => StartMirror();
        button.Click += (s, e) => StartMirror();
        var timer = new Timer { Interval = 2000 };
        timer.Tick += (s, e) => UpdateDevices();
        Shown += (s, e) => { UpdateDevices(); timer.Start(); };
    }

    static string Tool(string name) {
        string local = Path.Combine(Dir, name + ".exe");
        return File.Exists(local) ? local : name;
    }

    static string AdbDevices() {
        var psi = new ProcessStartInfo(Tool("adb"), "devices -l") {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        };
        using (Process p = Process.Start(psi)) {
            string output = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return output;
        }
    }

    void UpdateDevices() {
        string output;
        try {
            output = AdbDevices();
        } catch (Win32Exception) {
            status.Text = "adb.exe not found";
            return;
        }

        var devices = new List<Device>();
        // Explicit char[]: mcs would otherwise bind Split(char, StringSplitOptions),
        // which Mono has but .NET Framework does not (MissingMethodException at runtime)
        foreach (string line in output.Split(new[] { '\n' })) {
            Match m = DeviceLine.Match(line.Trim());
            if (!m.Success) continue;
            string serial = m.Groups[1].Value, state = m.Groups[2].Value;
            Match model = Model.Match(m.Groups[3].Value);
            string name = model.Success ? model.Groups[1].Value.Replace('_', ' ') : serial;
            if (state != "device") name += " (" + state + ")";
            devices.Add(new Device { Serial = serial, State = state, Label = name + "  [" + serial + "]" });
        }

        string labels = string.Join("\n", devices.ConvertAll(d => d.Label));
        if (labels != shownLabels) {
            var selected = list.SelectedItem as Device;
            list.Items.Clear();
            list.Items.AddRange(devices.ToArray());
            int i = selected == null ? -1 : devices.FindIndex(d => d.Serial == selected.Serial);
            if (i < 0 && devices.Count == 1) i = 0;
            list.SelectedIndex = i;
            shownLabels = labels;
        }

        status.Text = devices.Count > 0
            ? devices.Count + " device(s) found - double-click to start"
            : "Searching... connect a phone with USB debugging enabled";
    }

    void StartMirror() {
        var device = list.SelectedItem as Device;
        if (device == null) return;
        if (device.State != "device") {
            status.Text = "Device is " + device.State + " - accept the prompt on the phone";
            return;
        }
        // ponytail: scrcpy runs without console, so its errors are not shown; run scrcpy.exe directly to debug
        Process.Start(new ProcessStartInfo(Tool("scrcpy"), "-s \"" + device.Serial + "\"") {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Dir,
        });
    }

    [DllImport("user32.dll")]
    static extern bool SetProcessDPIAware();

    [STAThread]
    static void Main() {
        SetProcessDPIAware();
        Application.EnableVisualStyles();
        Application.Run(new ScrcpyGui());
    }
}
