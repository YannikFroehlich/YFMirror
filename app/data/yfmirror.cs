// YFMirror - Windows GUI for scrcpy in the visual style of YFRemote.
// Polls "adb devices -l" in the background, shows available USB/WLAN devices as cards,
// allows connecting to wireless ADB devices, and checks GitHub Releases for updates.
//
// Must stay compatible with C# 5 and .NET Framework 4.0 APIs so it compiles with both
// Mono mcs (Linux CI) and Windows csc.exe without bundling a runtime.
//
// Build: mcs (or csc) -target:winexe -win32icon:app/data/icon.ico
//        -r:System.Windows.Forms.dll -r:System.Drawing.dll
//        -out:YFMirror.exe app/data/yfmirror.cs [version.cs]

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
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("YFMirror")]
[assembly: AssemblyProduct("YFMirror")]
[assembly: AssemblyDescription("Android-Bildschirm am PC spiegeln (basiert auf scrcpy)")]

namespace YFMirror
{
    // Farben exakt aus YFRemote.Server/Tray/Theme.cs, damit YFMirror und YFRemote wie aus einem Guss wirken.
    internal static class Theme
    {
        public static readonly Color Background = Color.FromArgb(0x0b, 0x12, 0x20);
        public static readonly Color Card = Color.FromArgb(0x15, 0x1f, 0x31);
        public static readonly Color Raised = Color.FromArgb(0x1a, 0x25, 0x39);
        public static readonly Color Hover = Color.FromArgb(0x1e, 0x2b, 0x42);
        public static readonly Color Inset = Color.FromArgb(0x0f, 0x18, 0x28);
        public static readonly Color Line = Color.FromArgb(0x26, 0x31, 0x44);
        public static readonly Color Selection = Color.FromArgb(0x16, 0x32, 0x4a);
        public static readonly Color Text = Color.FromArgb(0xe8, 0xee, 0xf8);
        public static readonly Color Muted = Color.FromArgb(0x9a, 0xac, 0xc6);
        public static readonly Color Disabled = Color.FromArgb(0x5e, 0x6e, 0x86);
        public static readonly Color Accent = Color.FromArgb(0x38, 0xbd, 0xf8);
        public static readonly Color AccentStart = Color.FromArgb(0x5c, 0xcb, 0xfa);
        public static readonly Color AccentEnd = Color.FromArgb(0x22, 0xad, 0xef);
        public static readonly Color OnAccent = Color.FromArgb(0x04, 0x11, 0x1c);
        public static readonly Color Danger = Color.FromArgb(0xf8, 0x71, 0x71);
        public static readonly Color DangerSoft = Color.FromArgb(0x2a, 0x1b, 0x26);
        public static readonly Color Warning = Color.FromArgb(0xfb, 0xbf, 0x24);
        public static readonly Color Success = Color.FromArgb(0x4a, 0xde, 0x80);
        public static readonly Color Track = Color.FromArgb(0x2a, 0x37, 0x4d);
        public static readonly Color BannerBg = Color.FromArgb(0x13, 0x28, 0x3f);

        private static float dpiScale = 1f;

        public static float DpiScale
        {
            get { return dpiScale; }
        }

        public static void InitDpi(Control control)
        {
            using (Graphics g = control.CreateGraphics())
            {
                dpiScale = g.DpiX / 96f;
                if (dpiScale < 1f) dpiScale = 1f;
            }
        }

        public static int Px(int logical)
        {
            return (int)Math.Round(logical * dpiScale);
        }

        public static float PxF(float logical)
        {
            return logical * dpiScale;
        }

        public static Padding Pad(int left, int top, int right, int bottom)
        {
            return new Padding(Px(left), Px(top), Px(right), Px(bottom));
        }

        public static Padding Pad(int all)
        {
            int p = Px(all);
            return new Padding(p, p, p, p);
        }

        public static void Apply(Form form)
        {
            form.BackColor = Background;
            form.ForeColor = Text;
            form.Font = new Font("Segoe UI", 9.5f);
            form.HandleCreated += delegate { UseDarkTitleBar(form); };
        }

        public static void FitToWorkingArea(Form form)
        {
            Rectangle workingArea = Screen.FromControl(form).WorkingArea;
            form.Size = new Size(Math.Min(form.Width, workingArea.Width), Math.Min(form.Height, workingArea.Height));
            form.Location = new Point(
                Math.Max(workingArea.Left, workingArea.Left + (workingArea.Width - form.Width) / 2),
                Math.Max(workingArea.Top, workingArea.Top + (workingArea.Height - form.Height) / 2));
        }

        public static void UseDarkTitleBar(Form form)
        {
            int enabled = 1;
            if (DwmSetWindowAttribute(form.Handle, 20, ref enabled, sizeof(int)) != 0)
            {
                DwmSetWindowAttribute(form.Handle, 19, ref enabled, sizeof(int));
            }
        }

        public static void UseDarkScrollBars(Control control)
        {
            SetWindowTheme(control.Handle, "DarkMode_Explorer", null);
        }

        public static Label Hint(string text, int maxLogicalWidth)
        {
            return new Label
            {
                AutoSize = true,
                MaximumSize = new Size(Px(maxLogicalWidth), 0),
                ForeColor = Muted,
                Text = text,
                Margin = Pad(0, 0, 0, 10)
            };
        }

        public static void AddRows(TableLayoutPanel panel, params Control[] controls)
        {
            panel.RowCount = controls.Length;
            foreach (Control control in controls)
            {
                panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                panel.Controls.Add(control);
            }
        }

        public static FlowLayoutPanel Row(params Control[] controls)
        {
            FlowLayoutPanel row = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = true,
                Dock = DockStyle.Fill,
                Margin = new Padding(0)
            };
            row.Controls.AddRange(controls);
            return row;
        }

        public static GraphicsPath RoundedRectangle(RectangleF bounds, float radius)
        {
            float diameter = Math.Min(radius * 2f, Math.Min(bounds.Width, bounds.Height));
            if (diameter <= 0f) diameter = 1f;
            GraphicsPath path = new GraphicsPath();
            path.AddArc(bounds.X, bounds.Y, diameter, diameter, 180, 90);
            path.AddArc(bounds.Right - diameter, bounds.Y, diameter, diameter, 270, 90);
            path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hwnd, string appName, string idList);

        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        public static void EnableDpiAwareness()
        {
            try
            {
                // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = -4
                if (SetProcessDpiAwarenessContext(new IntPtr(-4)))
                {
                    return;
                }
            }
            catch
            {
            }

            try
            {
                SetProcessDPIAware();
            }
            catch
            {
            }
        }
    }

    internal enum ButtonKind
    {
        Primary,
        Secondary,
        Danger
    }

    // Abgerundete Karte wie Card in YFRemote.
    internal sealed class Card : TableLayoutPanel
    {
        private readonly Color cardBack;
        private readonly Color cardBorder;

        public Card(string title, params Control[] controls)
            : this(title, Theme.Card, Theme.Line, controls)
        {
        }

        public Card(string title, Color backColor, Color borderColor, params Control[] controls)
        {
            cardBack = backColor;
            cardBorder = borderColor;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Dock = DockStyle.Fill;
            ColumnCount = 1;
            BackColor = cardBack;
            Padding = Theme.Pad(18, 14, 18, 14);
            Margin = Theme.Pad(0, 0, 0, 14);
            ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            Label heading = new Label
            {
                AutoSize = true,
                UseMnemonic = false,
                Font = new Font("Segoe UI Semibold", 12f),
                ForeColor = Theme.Text,
                Text = title,
                Margin = Theme.Pad(0, 0, 0, 8)
            };

            Control[] all = new Control[controls.Length + 1];
            all[0] = heading;
            Array.Copy(controls, 0, all, 1, controls.Length);
            Theme.AddRows(this, all);

            foreach (Control control in Controls)
            {
                if (!(control is PillButton) && !(control is ChoicePill))
                {
                    control.BackColor = cardBack;
                }
            }
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            Color parentBg = Parent != null ? Parent.BackColor : Theme.Background;
            e.Graphics.Clear(parentBg);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = Theme.RoundedRectangle(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Theme.PxF(16f)))
            using (SolidBrush fill = new SolidBrush(cardBack))
            using (Pen border = new Pen(cardBorder))
            {
                e.Graphics.FillPath(fill, path);
                e.Graphics.DrawPath(border, path);
            }
        }
    }

    // PillButton wie in YFRemote: Pille mit Akzentverlauf oder dunkler Flaeche.
    internal sealed class PillButton : Button
    {
        private readonly ButtonKind kind;
        private bool hovered;
        private bool pressed;

        public PillButton(string text, ButtonKind kind, Action action)
        {
            this.kind = kind;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Text = text;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Cursor = Cursors.Hand;
            Font = new Font("Segoe UI Semibold", 9.5f);
            Margin = Theme.Pad(0, 0, 8, 6);
            if (action != null)
            {
                Click += delegate { action(); };
            }
        }

        public override Size GetPreferredSize(Size proposedSize)
        {
            Size textSize = TextRenderer.MeasureText(Text, Font);
            return new Size(textSize.Width + Theme.Px(32), textSize.Height + Theme.Px(16));
        }

        protected override void OnMouseEnter(EventArgs e) { hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hovered = false; pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { pressed = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Card);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF bounds = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (GraphicsPath path = Theme.RoundedRectangle(bounds, bounds.Height / 2f))
            {
                Color textColor;
                if (!Enabled)
                {
                    using (SolidBrush fill = new SolidBrush(Theme.Inset))
                    {
                        g.FillPath(fill, path);
                    }
                    textColor = Theme.Disabled;
                }
                else if (kind == ButtonKind.Primary)
                {
                    using (LinearGradientBrush fill = new LinearGradientBrush(
                        bounds,
                        pressed ? Theme.AccentEnd : Theme.AccentStart,
                        hovered ? Theme.Accent : Theme.AccentEnd,
                        LinearGradientMode.Vertical))
                    {
                        g.FillPath(fill, path);
                    }
                    textColor = Theme.OnAccent;
                }
                else
                {
                    bool danger = kind == ButtonKind.Danger;
                    Color fillColor = danger
                        ? Theme.DangerSoft
                        : pressed ? Theme.Inset : hovered ? Theme.Hover : Theme.Raised;
                    Color borderColor = danger
                        ? Color.FromArgb(90, Theme.Danger)
                        : hovered ? Color.FromArgb(70, Theme.Accent) : Theme.Line;
                    using (SolidBrush fill = new SolidBrush(fillColor))
                    using (Pen border = new Pen(borderColor))
                    {
                        g.FillPath(fill, path);
                        g.DrawPath(border, path);
                    }
                    textColor = danger ? Theme.Danger : Theme.Text;
                }

                if (Focused && ShowFocusCues)
                {
                    using (Pen focus = new Pen(Theme.Accent, 2f))
                    {
                        g.DrawPath(focus, path);
                    }
                }

                TextRenderer.DrawText(
                    g,
                    Text,
                    Font,
                    ClientRectangle,
                    textColor,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
        }
    }

    // Auswahl-Pille fuer den Anzeigemodus (wie aktive Navigation/Filter im YFRemote-Stil).
    internal sealed class ChoicePill : Button
    {
        private bool selected;
        private bool hovered;

        public ChoicePill(string text, Action action)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Text = text;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Cursor = Cursors.Hand;
            Font = new Font("Segoe UI Semibold", 9.5f);
            Margin = Theme.Pad(0, 0, 8, 8);
            if (action != null)
            {
                Click += delegate { action(); };
            }
        }

        public bool Selected
        {
            get { return selected; }
            set { if (selected != value) { selected = value; Invalidate(); } }
        }

        public override Size GetPreferredSize(Size proposedSize)
        {
            Size textSize = TextRenderer.MeasureText(Text, Font);
            return new Size(textSize.Width + Theme.Px(28), textSize.Height + Theme.Px(14));
        }

        protected override void OnMouseEnter(EventArgs e) { hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hovered = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Card);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF bounds = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (GraphicsPath path = Theme.RoundedRectangle(bounds, bounds.Height / 2f))
            {
                Color fillColor = selected
                    ? Color.FromArgb(44, Theme.Accent)
                    : hovered ? Theme.Hover : Theme.Raised;
                Color borderColor = selected
                    ? Theme.Accent
                    : hovered ? Color.FromArgb(80, Theme.Accent) : Theme.Line;
                using (SolidBrush fill = new SolidBrush(fillColor))
                using (Pen border = new Pen(borderColor, selected ? 1.5f : 1f))
                {
                    g.FillPath(fill, path);
                    g.DrawPath(border, path);
                }

                TextRenderer.DrawText(
                    g,
                    Text,
                    Font,
                    ClientRectangle,
                    selected ? Theme.Accent : Theme.Text,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
        }
    }

    // Schalter wie ToggleSwitch in YFRemote.Server/Tray/Theme.cs.
    internal sealed class ToggleSwitch : CheckBox
    {
        private readonly string description;
        private readonly Font titleFont = new Font("Segoe UI Semibold", 9.5f);

        public ToggleSwitch(string title, string description)
        {
            this.description = description;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Text = title;
            AutoSize = true;
            Cursor = Cursors.Hand;
            Margin = Theme.Pad(0, 0, 0, 12);
        }

        public override Size GetPreferredSize(Size proposedSize)
        {
            int textX = Theme.Px(52);
            int width = (proposedSize.Width > 1 && proposedSize.Width < int.MaxValue / 2)
                ? proposedSize.Width
                : (Parent == null ? Theme.Px(560) : Math.Max(Theme.Px(220), Parent.DisplayRectangle.Width - Margin.Horizontal));
            Size titleSize = TextRenderer.MeasureText(Text, titleFont);
            Size hintSize = TextRenderer.MeasureText(
                description,
                Font,
                new Size(Math.Max(Theme.Px(140), width - textX), int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            return new Size(textX + Math.Max(titleSize.Width, hintSize.Width), titleSize.Height + hintSize.Height + Theme.Px(4));
        }

        protected override void OnCheckedChanged(EventArgs e) { Invalidate(); base.OnCheckedChanged(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Card);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            RectangleF track = new RectangleF(0.5f, Theme.PxF(2f), Theme.PxF(38f), Theme.PxF(22f));
            using (GraphicsPath path = Theme.RoundedRectangle(track, track.Height / 2f))
            using (SolidBrush fill = new SolidBrush(!Enabled ? Theme.Inset : Checked ? Theme.AccentEnd : Theme.Track))
            {
                g.FillPath(fill, path);
            }

            float inset = Theme.PxF(3f);
            float knobSize = track.Height - inset * 2f;
            float knobX = Checked ? track.Right - inset - knobSize : track.X + inset;
            using (SolidBrush knob = new SolidBrush(!Enabled ? Theme.Disabled : Checked ? Theme.OnAccent : Theme.Muted))
            {
                g.FillEllipse(knob, knobX, track.Y + inset, knobSize, knobSize);
            }

            int textX = Theme.Px(52);
            int titleHeight = TextRenderer.MeasureText(Text, titleFont).Height;
            TextRenderer.DrawText(g, Text, titleFont, new Point(textX, 0), Enabled ? Theme.Text : Theme.Disabled, TextFormatFlags.NoPrefix);
            int descTop = titleHeight + Theme.Px(2);
            TextRenderer.DrawText(
                g,
                description,
                Font,
                new Rectangle(textX, descTop, Math.Max(0, Width - textX), Math.Max(0, Height - descTop)),
                Theme.Muted,
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                titleFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal enum DisplayMode
    {
        Letterbox,
        Cover,
        Stretched,
        VirtualDisplay
    }

    internal sealed class MirrorSettings
    {
        public DisplayMode Mode = DisplayMode.Cover;
        public bool StartFullscreen = false;

        private static string SettingsFilePath()
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "YFMirror");
            return Path.Combine(dir, "settings.ini");
        }

        public static MirrorSettings Load()
        {
            MirrorSettings s = new MirrorSettings();
            try
            {
                string path = SettingsFilePath();
                if (!File.Exists(path)) return s;
                string[] lines = File.ReadAllLines(path);
                foreach (string raw in lines)
                {
                    string line = raw.Trim();
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim().ToLowerInvariant();
                    string val = line.Substring(eq + 1).Trim().ToLowerInvariant();
                    if (key == "display_mode")
                    {
                        if (val == "letterbox") s.Mode = DisplayMode.Letterbox;
                        else if (val == "cover") s.Mode = DisplayMode.Cover;
                        else if (val == "stretched") s.Mode = DisplayMode.Stretched;
                        else if (val == "virtual") s.Mode = DisplayMode.VirtualDisplay;
                    }
                    else if (key == "fullscreen")
                    {
                        s.StartFullscreen = (val == "true" || val == "1");
                    }
                }
            }
            catch
            {
            }
            return s;
        }

        public void Save()
        {
            try
            {
                string path = SettingsFilePath();
                string dir = Path.GetDirectoryName(path);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                string modeVal = Mode == DisplayMode.Letterbox ? "letterbox"
                    : Mode == DisplayMode.Stretched ? "stretched"
                    : Mode == DisplayMode.VirtualDisplay ? "virtual"
                    : "cover";
                File.WriteAllText(path,
                    "display_mode=" + modeVal + "\r\n" +
                    "fullscreen=" + (StartFullscreen ? "true" : "false") + "\r\n");
            }
            catch
            {
            }
        }

        public string ModeDisplayName()
        {
            if (Mode == DisplayMode.Letterbox) return "Einpassen";
            if (Mode == DisplayMode.Cover) return "Ausfüllen (Zoom)";
            if (Mode == DisplayMode.Stretched) return "Strecken";
            return "Virtuelles Display";
        }

        public string ModeDescription()
        {
            if (Mode == DisplayMode.Letterbox)
                return "Zeigt das komplette Handy-Bild unverzerrt. Je nach Seitenverhältnis entstehen schwarze Balken. Im Fenster jederzeit mit Strg+Mausrad oder Alt++ zoombar.";
            if (Mode == DisplayMode.Cover)
                return "Skaliert proportional hoch, bis das Fenster bzw. Vollbild komplett ohne schwarze Balken ausgefüllt ist (überstehende Kanten werden abgeschnitten, nichts wird verzerrt).";
            if (Mode == DisplayMode.Stretched)
                return "Füllt das Fenster immer zu 100 % ohne Balken und ohne Abschneiden, streckt dabei aber das Seitenverhältnis.";
            return "Erstellt auf Android ein eigenes virtuelles Display genau in deiner PC-Fenster- oder Vollbildauflösung – komplett ohne Balken, ohne Verzerrung und ohne Abschneiden.";
        }

        public string SummaryText()
        {
            return "Anzeige: " + ModeDisplayName() + (StartFullscreen ? " · Vollbild" : " · Fenster");
        }

        public string BuildScrcpyArgs(AdbDevice device)
        {
            string safeTitle = device.DisplayName.Replace("\"", "");
            string args = "-s \"" + device.Serial + "\" --window-title=\"YFMirror - " + safeTitle + "\"";
            if (StartFullscreen)
            {
                args += " --fullscreen";
            }

            if (Mode == DisplayMode.Letterbox)
            {
                args += " --render-fit=letterbox";
            }
            else if (Mode == DisplayMode.Cover)
            {
                args += " --render-fit=cover --no-window-aspect-ratio-lock";
            }
            else if (Mode == DisplayMode.Stretched)
            {
                args += " --render-fit=stretched --no-window-aspect-ratio-lock";
            }
            else
            {
                args += " --new-display --flex-display --keep-active";
            }
            return args;
        }
    }

    // Seitenleisten-Button mit Segoe MDL2 Assets Symbol und optionalem Badge.
    internal sealed class NavButton : Button
    {
        private readonly string glyph;
        private readonly Font glyphFont = new Font("Segoe MDL2 Assets", 12f);
        private readonly Font badgeFont = new Font("Segoe UI Semibold", 8.5f);
        private bool active;
        private bool hovered;
        private string badge;
        private Color badgeColor = Theme.Success;

        public NavButton(string text, string glyph, Action action)
        {
            this.glyph = glyph;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Text = text;
            Font = new Font("Segoe UI Semibold", 10f);
            Cursor = Cursors.Hand;
            Anchor = AnchorStyles.Left | AnchorStyles.Right;
            Height = Theme.Px(42);
            Margin = Theme.Pad(0, 0, 0, 4);
            Click += delegate { action(); };
        }

        public bool Active
        {
            get { return active; }
            set { active = value; Invalidate(); }
        }

        public void SetBadge(string text, Color color)
        {
            if (badge != text || badgeColor != color)
            {
                badge = text;
                badgeColor = color;
                Invalidate();
            }
        }

        protected override void OnMouseEnter(EventArgs e) { hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hovered = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Inset);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF bounds = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);

            if (active || hovered)
            {
                using (GraphicsPath path = Theme.RoundedRectangle(bounds, Theme.PxF(10f)))
                using (SolidBrush fill = new SolidBrush(active ? Color.FromArgb(40, Theme.Accent) : Theme.Hover))
                {
                    g.FillPath(fill, path);
                }
            }

            if (Focused && ShowFocusCues)
            {
                using (GraphicsPath path = Theme.RoundedRectangle(bounds, Theme.PxF(10f)))
                using (Pen focus = new Pen(Theme.Accent, 2f))
                {
                    g.DrawPath(focus, path);
                }
            }

            const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;
            int glyphWidth = Theme.Px(40);
            TextRenderer.DrawText(g, glyph, glyphFont, new Rectangle(0, 0, glyphWidth, Height), active ? Theme.Accent : Theme.Muted, flags | TextFormatFlags.HorizontalCenter);
            TextRenderer.DrawText(g, Text, Font, new Rectangle(glyphWidth, 0, Width - glyphWidth, Height), active ? Theme.Text : Theme.Muted, flags);

            if (!string.IsNullOrEmpty(badge))
            {
                Size size = TextRenderer.MeasureText(badge, badgeFont);
                int h = Theme.Px(20);
                int w = Math.Max(h, size.Width + Theme.Px(10));
                RectangleF pill = new RectangleF(Width - w - Theme.Px(10), (Height - h) / 2f, w, h);
                using (GraphicsPath path = Theme.RoundedRectangle(pill, h / 2f))
                using (SolidBrush fill = new SolidBrush(Color.FromArgb(40, badgeColor)))
                {
                    g.FillPath(fill, path);
                }
                TextRenderer.DrawText(g, badge, badgeFont, Rectangle.Round(pill), badgeColor, flags | TextFormatFlags.HorizontalCenter);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                glyphFont.Dispose();
                badgeFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    // FlowLayoutPanel, das seine Hoehe sauber an die tatsaechliche Breite anpasst (aus YFRemote ControlPage).
    internal sealed class TileFlow : FlowLayoutPanel
    {
        public TileFlow()
        {
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            WrapContents = true;
            Dock = DockStyle.Fill;
            Margin = new Padding(0);
        }

        public override Size GetPreferredSize(Size proposedSize)
        {
            return base.GetPreferredSize(new Size(Math.Max(proposedSize.Width, Width), proposedSize.Height));
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if (GetPreferredSize(Size.Empty).Height != Height && Parent != null)
            {
                Parent.PerformLayout();
            }
        }
    }

    internal sealed class AdbDevice
    {
        public string Serial;
        public string State;
        public string DisplayName;
        public bool IsWireless;

        public string ConnectionLabel
        {
            get { return IsWireless ? "WLAN" : "USB"; }
        }

        public bool IsReady
        {
            get { return State == "device"; }
        }

        public string Key
        {
            get { return Serial + "|" + State + "|" + DisplayName; }
        }
    }

    // Geraetekachel wie DeviceTile in YFRemote: Symbol, Name, Seriennummer/Verbindung, Statuspunkt und Knopf.
    internal sealed class DeviceTile : Control
    {
        private readonly string subtitle;
        private readonly string glyph;
        private readonly string statusText;
        private readonly Color statusColor;
        private readonly Color dotColor;
        private readonly PillButton actionButton;
        private readonly Font titleFont = new Font("Segoe UI Semibold", 10.5f);
        private readonly Font glyphFont = new Font("Segoe MDL2 Assets", 14f);
        private bool hovered;

        public DeviceTile(AdbDevice device, Action onStart)
        {
            subtitle = device.Serial + " · " + device.ConnectionLabel;
            glyph = device.IsWireless ? "\uE701" : "\uE8EA";

            if (device.State == "device")
            {
                statusText = "Bereit";
                statusColor = Theme.Success;
                dotColor = Theme.Success;
            }
            else if (device.State == "unauthorized")
            {
                statusText = "Am Gerät erlauben";
                statusColor = Theme.Warning;
                dotColor = Theme.Warning;
            }
            else if (device.State == "authorizing")
            {
                statusText = "Autorisiert...";
                statusColor = Theme.Warning;
                dotColor = Theme.Warning;
            }
            else
            {
                statusText = "Offline";
                statusColor = Theme.Muted;
                dotColor = Theme.Disabled;
            }

            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Text = device.DisplayName;
            AutoSize = true;
            Margin = Theme.Pad(0, 0, 14, 14);
            BackColor = Theme.Raised;

            actionButton = new PillButton("Spiegeln", ButtonKind.Primary, onStart)
            {
                Enabled = device.IsReady,
                Margin = new Padding(0)
            };
            Controls.Add(actionButton);

            if (device.IsReady)
            {
                Cursor = Cursors.Hand;
                Click += delegate { onStart(); };
            }
        }

        public override Size GetPreferredSize(Size proposedSize)
        {
            return new Size(Theme.Px(300), Theme.Px(132));
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            SetHovered(true);
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            SetHovered(ClientRectangle.Contains(PointToClient(MousePosition)));
            base.OnMouseLeave(e);
        }

        private void SetHovered(bool value)
        {
            if (hovered != value && Cursor == Cursors.Hand)
            {
                hovered = value;
                Invalidate();
            }
        }

        protected override void OnLayout(LayoutEventArgs levent)
        {
            base.OnLayout(levent);
            int inset = Theme.Px(16);
            Size buttonSize = actionButton.GetPreferredSize(Size.Empty);
            actionButton.Bounds = new Rectangle(
                Width - inset - buttonSize.Width,
                Height - inset - buttonSize.Height,
                buttonSize.Width,
                buttonSize.Height);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Card);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            using (GraphicsPath path = Theme.RoundedRectangle(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Theme.PxF(14f)))
            using (SolidBrush fill = new SolidBrush(Theme.Raised))
            using (Pen border = new Pen(hovered ? Color.FromArgb(140, Theme.Accent) : Theme.Line))
            {
                g.FillPath(fill, path);
                g.DrawPath(border, path);
            }

            int inset = Theme.Px(16);
            RectangleF box = new RectangleF(inset, inset, Theme.Px(42), Theme.Px(42));
            using (GraphicsPath path = Theme.RoundedRectangle(box, Theme.PxF(11f)))
            using (SolidBrush fill = new SolidBrush(Color.FromArgb(30, Theme.Accent)))
            {
                g.FillPath(fill, path);
            }

            TextRenderer.DrawText(g, glyph, glyphFont, Rectangle.Round(box), Theme.Accent,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

            int textLeft = (int)box.Right + Theme.Px(12);
            int textWidth = Width - inset - textLeft;
            const TextFormatFlags flags = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            TextRenderer.DrawText(g, Text, titleFont, new Rectangle(textLeft, inset, textWidth, Theme.Px(22)), Theme.Text, flags);
            TextRenderer.DrawText(g, subtitle, Font, new Rectangle(textLeft, inset + Theme.Px(22), textWidth, Theme.Px(20)), Theme.Muted, flags);

            int dot = Theme.Px(8);
            int statusTop = actionButton.Top;
            int statusHeight = actionButton.Height;
            using (SolidBrush brush = new SolidBrush(dotColor))
            {
                g.FillEllipse(brush, inset, statusTop + (statusHeight - dot) / 2f, dot, dot);
            }

            TextRenderer.DrawText(
                g,
                statusText,
                Font,
                new Rectangle(inset + dot + Theme.Px(8), statusTop, Math.Max(0, actionButton.Left - inset - dot - Theme.Px(12)), statusHeight),
                statusColor,
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                titleFont.Dispose();
                glyphFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class UpdateCheckResult
    {
        public bool Success;
        public bool UpdateAvailable;
        public string LatestTag;
        public string ReleaseUrl;
        public string PublishedAt;
        public string ErrorMessage;
    }

    internal static class UpdateChecker
    {
        public const string PrimaryRepo = "YannikFroehlich/YFMirror";
        public const string FallbackRepo = "YannikFroehlich/scrcpy";

        private static readonly Regex TagRegex = new Regex("\"tag_name\"\\s*:\\s*\"([^\"]+)\"");
        private static readonly Regex UrlRegex = new Regex("\"html_url\"\\s*:\\s*\"(https://github\\.com/[^\"]+/releases/tag/[^\"]+)\"");
        private static readonly Regex DateRegex = new Regex("\"published_at\"\\s*:\\s*\"([^\"]+)\"");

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

            return "4.1";
        }

        public static string FormatDisplayVersion(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "v4.1";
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

            return new UpdateCheckResult
            {
                Success = true,
                LatestTag = latestTag,
                ReleaseUrl = releaseUrl,
                PublishedAt = published,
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
                // Lokaler Commit-Hash o. Ae. vs. echtes Release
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

    internal sealed class MainForm : Form
    {
        private const string DevicesPageId = "devices";
        private const string SettingsPageId = "settings";
        private const string UpdatesPageId = "updates";
        private const string AddressPlaceholder = "IP-Adresse:Port, z. B. 192.168.0.24:5555";

        private static readonly string AppDir = AppDomain.CurrentDomain.BaseDirectory;
        private static readonly Regex DeviceLine = new Regex(@"^(\S+)\s+(device|unauthorized|authorizing|offline)\b(.*)$");
        private static readonly Regex ModelRegex = new Regex(@"model:(\S+)");

        private readonly string currentVersion;
        private readonly MirrorSettings settings;
        private readonly List<NavPage> pages = new List<NavPage>();

        // Sidebar
        private readonly NavButton devicesNavButton;
        private readonly NavButton settingsNavButton;
        private readonly NavButton updatesNavButton;
        private readonly Label sidebarStatusLabel;
        private readonly Label sidebarCountLabel;

        // Devices page
        private readonly Card updateBannerCard;
        private readonly Label updateBannerText;
        private readonly TileFlow deviceTiles;
        private readonly Label devicesEmptyLabel;
        private readonly Label actionErrorLabel;
        private readonly Label activeModeSummaryLabel;
        private readonly PillButton refreshButton;
        private readonly TextBox wifiAddressBox;
        private readonly PillButton wifiConnectButton;
        private readonly Label wifiStatusLabel;

        // Settings page
        private readonly ToggleSwitch fullscreenSwitch;
        private readonly ChoicePill modeLetterboxButton;
        private readonly ChoicePill modeCoverButton;
        private readonly ChoicePill modeStretchedButton;
        private readonly ChoicePill modeVirtualButton;
        private readonly Label modeDescriptionLabel;

        // Updates page
        private readonly Label updateStatusLabel;
        private readonly Label updateDetailLabel;
        private readonly PillButton downloadUpdateButton;
        private readonly PillButton checkUpdatesButton;

        private readonly System.Windows.Forms.Timer pollTimer;
        private readonly System.Windows.Forms.Timer autoUpdateTimer;

        private bool pollingDevices;
        private bool checkingUpdates;
        private bool connectingWifi;
        private bool bannerDismissed;
        private string shownDevicesKey = "";
        private string latestReleaseUrl = "https://github.com/" + UpdateChecker.PrimaryRepo + "/releases";
        private bool placeholderActive = true;

        private sealed class NavPage
        {
            public string Id;
            public NavButton Button;
            public Control Page;
        }

        public MainForm()
        {
            currentVersion = UpdateChecker.GetCurrentVersion();
            settings = MirrorSettings.Load();
            Theme.InitDpi(this);

            Text = "YFMirror";
            Icon appIcon = ExtractAppIcon();
            if (appIcon != null)
            {
                Icon = appIcon;
            }
            ClientSize = new Size(Theme.Px(980), Theme.Px(700));
            MinimumSize = new Size(Theme.Px(760), Theme.Px(520));
            StartPosition = FormStartPosition.CenterScreen;
            Theme.Apply(this);

            // --- Seitenleiste ---
            TableLayoutPanel brand = new TableLayoutPanel
            {
                AutoSize = true,
                ColumnCount = 2,
                RowCount = 2,
                Margin = Theme.Pad(6, 0, 0, 22)
            };
            if (appIcon != null)
            {
                PictureBox logo = new PictureBox
                {
                    Image = new Icon(appIcon, 48, 48).ToBitmap(),
                    SizeMode = PictureBoxSizeMode.Zoom,
                    Size = new Size(Theme.Px(36), Theme.Px(36)),
                    Margin = Theme.Pad(0, 0, 10, 0)
                };
                brand.Controls.Add(logo, 0, 0);
                brand.SetRowSpan(logo, 2);
            }
            brand.Controls.Add(new Label
            {
                AutoSize = true,
                Text = "YFMirror",
                Font = new Font("Segoe UI Semibold", 12f),
                ForeColor = Theme.Text,
                Margin = new Padding(0)
            }, 1, 0);
            brand.Controls.Add(new Label
            {
                AutoSize = true,
                Text = UpdateChecker.FormatDisplayVersion(currentVersion),
                ForeColor = Theme.Muted,
                Margin = Theme.Pad(1, 0, 0, 0)
            }, 1, 1);

            sidebarStatusLabel = new Label
            {
                AutoSize = true,
                Font = new Font("Segoe UI Semibold", 9f),
                ForeColor = Theme.Accent,
                Text = "●  Suche Geräte...",
                Margin = Theme.Pad(6, 0, 0, 2)
            };
            sidebarCountLabel = new Label
            {
                AutoSize = true,
                ForeColor = Theme.Muted,
                Text = "Kein Gerät verfügbar",
                Margin = Theme.Pad(6, 0, 0, 12)
            };

            // --- Seite 1: Geraete ---
            updateBannerText = Theme.Hint("", 640);
            updateBannerText.ForeColor = Theme.Text;
            updateBannerCard = new Card(
                "Neue Version verfügbar",
                Theme.BannerBg,
                Color.FromArgb(120, Theme.Accent),
                updateBannerText,
                Theme.Row(
                    new PillButton("Release öffnen", ButtonKind.Primary, OpenLatestRelease),
                    new PillButton("Ausblenden", ButtonKind.Secondary, DismissUpdateBanner)));
            updateBannerCard.Visible = false;

            devicesEmptyLabel = Theme.Hint(
                "Suche nach Geräten... Verbinde ein Android-Gerät per USB mit aktiviertem USB-Debugging oder unten per WLAN.",
                640);
            deviceTiles = new TileFlow();
            actionErrorLabel = Theme.Hint("", 640);
            actionErrorLabel.ForeColor = Theme.Danger;
            actionErrorLabel.Visible = false;
            activeModeSummaryLabel = Theme.Hint(settings.SummaryText(), 640);
            activeModeSummaryLabel.Margin = Theme.Pad(0, 4, 0, 8);
            refreshButton = new PillButton("Aktualisieren", ButtonKind.Secondary, PollDevicesAsync);
            PillButton openDisplaySettingsButton = new PillButton("Anzeige anpassen...", ButtonKind.Secondary, delegate { ShowPage(SettingsPageId); });

            // WLAN-Verbindungszeile im YFRemote-Stil
            wifiAddressBox = new TextBox
            {
                Font = new Font("Segoe UI", 11.5f),
                BackColor = Theme.Card,
                ForeColor = Theme.Muted,
                BorderStyle = BorderStyle.None,
                Text = AddressPlaceholder,
                Dock = DockStyle.Fill
            };
            Panel addressField = new Panel
            {
                BackColor = Theme.Card,
                Padding = Theme.Pad(14, 8, 14, 6),
                Height = Theme.Px(40),
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Margin = Theme.Pad(0, 0, 10, 0),
                Cursor = Cursors.IBeam
            };
            addressField.Controls.Add(wifiAddressBox);
            addressField.Click += delegate { wifiAddressBox.Focus(); };
            addressField.Resize += delegate { addressField.Invalidate(); };
            addressField.Paint += delegate(object sender, PaintEventArgs pe)
            {
                pe.Graphics.Clear(Theme.Card);
                pe.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                RectangleF rect = new RectangleF(0.5f, 0.5f, addressField.Width - 1.5f, addressField.Height - 1.5f);
                using (GraphicsPath path = Theme.RoundedRectangle(rect, rect.Height / 2f))
                using (SolidBrush fill = new SolidBrush(Theme.Raised))
                using (Pen border = new Pen(wifiAddressBox.Focused ? Theme.Accent : Theme.Line))
                {
                    pe.Graphics.FillPath(fill, path);
                    pe.Graphics.DrawPath(border, path);
                }
            };
            wifiAddressBox.BackColor = Theme.Raised;
            wifiAddressBox.GotFocus += delegate
            {
                if (placeholderActive)
                {
                    placeholderActive = false;
                    wifiAddressBox.Text = "";
                    wifiAddressBox.ForeColor = Theme.Text;
                }
                addressField.Invalidate();
            };
            wifiAddressBox.LostFocus += delegate
            {
                if (string.IsNullOrEmpty(wifiAddressBox.Text.Trim()))
                {
                    placeholderActive = true;
                    wifiAddressBox.Text = AddressPlaceholder;
                    wifiAddressBox.ForeColor = Theme.Muted;
                }
                addressField.Invalidate();
            };
            wifiAddressBox.KeyDown += delegate(object sender, KeyEventArgs ke)
            {
                if (ke.KeyCode == Keys.Enter)
                {
                    ke.SuppressKeyPress = true;
                    ConnectWifiAsync();
                }
            };

            wifiConnectButton = new PillButton("Verbinden", ButtonKind.Primary, ConnectWifiAsync);
            wifiConnectButton.Margin = new Padding(0);

            TableLayoutPanel wifiRow = new TableLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
                Margin = Theme.Pad(0, 0, 0, 6)
            };
            wifiRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            wifiRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            wifiRow.Controls.Add(addressField, 0, 0);
            wifiRow.Controls.Add(wifiConnectButton, 1, 0);

            wifiStatusLabel = Theme.Hint("", 640);
            wifiStatusLabel.Visible = false;

            Panel devicesPage = CreatePage(
                "Geräte",
                "Aktuell per USB oder WLAN verfügbare Android-Geräte direkt am PC spiegeln.",
                updateBannerCard,
                new Card(
                    "Verfügbare Geräte",
                    devicesEmptyLabel,
                    deviceTiles,
                    actionErrorLabel,
                    activeModeSummaryLabel,
                    Theme.Row(refreshButton, openDisplaySettingsButton)),
                new Card(
                    "Per WLAN verbinden",
                    Theme.Hint("Adresse eines Geräts mit aktiviertem WLAN-Debugging eingeben (IP:Port).", 640),
                    wifiRow,
                    wifiStatusLabel));

            // --- Seite 2: Einstellungen ---
            fullscreenSwitch = new ToggleSwitch(
                "Im Vollbild starten",
                "Öffnet die Spiegelung direkt im Vollbild. Umschalten jederzeit mit F11 oder Alt+F.")
            {
                Checked = settings.StartFullscreen
            };
            fullscreenSwitch.Click += delegate
            {
                settings.StartFullscreen = fullscreenSwitch.Checked;
                settings.Save();
                RefreshSettingsUi();
            };

            Label modeHeading = new Label
            {
                AutoSize = true,
                Font = new Font("Segoe UI Semibold", 9.5f),
                ForeColor = Theme.Text,
                Text = "Anzeigemodus (gegen schwarze Balken)",
                Margin = Theme.Pad(0, 4, 0, 8)
            };

            modeLetterboxButton = new ChoicePill("Einpassen", delegate { SelectDisplayMode(DisplayMode.Letterbox); });
            modeCoverButton = new ChoicePill("Ausfüllen (Zoom)", delegate { SelectDisplayMode(DisplayMode.Cover); });
            modeStretchedButton = new ChoicePill("Strecken", delegate { SelectDisplayMode(DisplayMode.Stretched); });
            modeVirtualButton = new ChoicePill("Virtuelles Display", delegate { SelectDisplayMode(DisplayMode.VirtualDisplay); });
            modeDescriptionLabel = Theme.Hint("", 640);
            modeDescriptionLabel.Margin = Theme.Pad(0, 2, 0, 4);

            Panel settingsPage = CreatePage(
                "Einstellungen",
                "Vollbild, Anzeigemodus gegen schwarze Balken und Tastenkürzel im Spiegelungsfenster.",
                new Card(
                    "Anzeige & Vollbild",
                    fullscreenSwitch,
                    modeHeading,
                    Theme.Row(modeCoverButton, modeLetterboxButton, modeStretchedButton, modeVirtualButton),
                    modeDescriptionLabel),
                new Card(
                    "Tastenkürzel im Spiegelungsfenster",
                    Theme.Hint(
                        "F11  oder  Alt + F  –  Vollbild umschalten\r\n" +
                        "Strg + Mausrad  oder  Alt + + / -  –  Live zoomen (100 % bis 400 %)\r\n" +
                        "Alt + 0  –  Zoom zurücksetzen (100 %)\r\n" +
                        "Alt + A  –  Anzeigemodus wechseln (Einpassen → Ausfüllen → Strecken)",
                        640)));

            // --- Seite 3: Updates ---
            updateStatusLabel = new Label
            {
                AutoSize = true,
                Font = new Font("Segoe UI Semibold", 10.5f),
                ForeColor = Theme.Muted,
                Text = "Prüfe auf neue Versionen...",
                Margin = Theme.Pad(0, 0, 0, 4)
            };
            updateDetailLabel = Theme.Hint(
                "Installierte Version: " + UpdateChecker.FormatDisplayVersion(currentVersion),
                640);

            downloadUpdateButton = new PillButton("Neue Version öffnen", ButtonKind.Primary, OpenLatestRelease);
            downloadUpdateButton.Visible = false;
            checkUpdatesButton = new PillButton("Jetzt prüfen", ButtonKind.Secondary, CheckUpdatesAsync);
            PillButton githubButton = new PillButton("GitHub Releases", ButtonKind.Secondary, OpenReleasesOverview);

            Panel updatesPage = CreatePage(
                "Updates",
                "Versionsstand und Prüfung auf neue GitHub-Releases.",
                new Card(
                    "YFMirror-Version",
                    updateStatusLabel,
                    updateDetailLabel,
                    Theme.Row(downloadUpdateButton, checkUpdatesButton, githubButton)),
                new Card(
                    "Über YFMirror",
                    Theme.Hint(
                        "YFMirror basiert auf scrcpy (Apache-2.0) mit eigener YF-Oberfläche im Stil von YFRemote und schwarzem Display-Padding.",
                        640)));

            // --- Content + Navigation zusammenbauen ---
            Panel content = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Background };
            devicesNavButton = AddPage(content, DevicesPageId, "Geräte", "\uE8EA", devicesPage);
            settingsNavButton = AddPage(content, SettingsPageId, "Einstellungen", "\uE713", settingsPage);
            updatesNavButton = AddPage(content, UpdatesPageId, "Updates", "\uE895", updatesPage);

            TableLayoutPanel navigation = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                Padding = Theme.Pad(12, 20, 12, 16),
                BackColor = Theme.Inset
            };
            navigation.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            Panel spacer = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0), BackColor = Theme.Inset };
            Label sidebarHint = Theme.Hint("Gerät per USB oder WLAN verbinden und anklicken.", 190);
            sidebarHint.Margin = Theme.Pad(6, 0, 0, 0);

            Theme.AddRows(navigation,
                brand,
                devicesNavButton,
                settingsNavButton,
                updatesNavButton,
                spacer,
                sidebarStatusLabel,
                sidebarCountLabel,
                sidebarHint);
            navigation.RowStyles[4] = new RowStyle(SizeType.Percent, 100f);

            Panel sidebar = new Panel
            {
                Dock = DockStyle.Left,
                Width = Theme.Px(228),
                BackColor = Theme.Inset
            };
            sidebar.Controls.Add(navigation);

            // Fill zuerst, damit die Seitenleiste ihren Platz sauber einnimmt
            Controls.Add(content);
            Controls.Add(sidebar);

            pollTimer = new System.Windows.Forms.Timer { Interval = 2000 };
            pollTimer.Tick += delegate { PollDevicesAsync(); };

            autoUpdateTimer = new System.Windows.Forms.Timer { Interval = 6 * 60 * 60 * 1000 };
            autoUpdateTimer.Tick += delegate { CheckUpdatesAsync(); };

            RefreshSettingsUi();
            ShowPage(DevicesPageId);
            ActiveControl = devicesNavButton;

            Shown += delegate
            {
                PollDevicesAsync();
                pollTimer.Start();
                CheckUpdatesAsync();
                autoUpdateTimer.Start();
            };
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            Theme.FitToWorkingArea(this);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (pollTimer != null) pollTimer.Dispose();
                if (autoUpdateTimer != null) autoUpdateTimer.Dispose();
            }
            base.Dispose(disposing);
        }

        private static Icon ExtractAppIcon()
        {
            try
            {
                string path = Assembly.GetExecutingAssembly().Location;
                if (string.IsNullOrEmpty(path)) path = Application.ExecutablePath;
                return Icon.ExtractAssociatedIcon(path);
            }
            catch
            {
                return null;
            }
        }

        private NavButton AddPage(Panel content, string id, string title, string glyph, Control page)
        {
            content.Controls.Add(page);
            NavButton button = new NavButton(title, glyph, delegate { ShowPage(id); });
            pages.Add(new NavPage { Id = id, Button = button, Page = page });
            return button;
        }

        private void ShowPage(string id)
        {
            foreach (NavPage p in pages)
            {
                bool selected = p.Id == id;
                p.Button.Active = selected;
                p.Page.Visible = selected;
            }
        }

        private static Panel CreatePage(string title, string subtitle, params Control[] controls)
        {
            Panel scrollPanel = new Panel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true,
                Visible = false,
                BackColor = Theme.Background
            };

            TableLayoutPanel layout = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                Padding = Theme.Pad(28, 22, 28, 24),
                BackColor = Theme.Background
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            Label heading = new Label
            {
                AutoSize = true,
                Font = new Font("Segoe UI Semibold", 20f),
                ForeColor = Theme.Text,
                Text = title,
                FlatStyle = FlatStyle.System,
                Margin = new Padding(0)
            };
            Label subtitleLabel = Theme.Hint(subtitle, 640);
            subtitleLabel.Margin = Theme.Pad(0, 0, 0, 16);

            Control[] all = new Control[controls.Length + 2];
            all[0] = heading;
            all[1] = subtitleLabel;
            Array.Copy(controls, 0, all, 2, controls.Length);
            Theme.AddRows(layout, all);

            scrollPanel.Controls.Add(layout);
            scrollPanel.HandleCreated += delegate { Theme.UseDarkScrollBars(scrollPanel); };
            return scrollPanel;
        }

        private static string ToolPath(string name)
        {
            string local = Path.Combine(AppDir, name + ".exe");
            return File.Exists(local) ? local : name;
        }

        private static string RunProcessCapture(string exe, string args)
        {
            ProcessStartInfo psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = AppDir
            };
            using (Process p = Process.Start(psi))
            {
                string stdout = p.StandardOutput.ReadToEnd();
                string stderr = p.StandardError.ReadToEnd();
                p.WaitForExit(5000);
                return string.IsNullOrEmpty(stdout) ? stderr : stdout;
            }
        }

        private void PollDevicesAsync()
        {
            if (pollingDevices || IsDisposed) return;
            pollingDevices = true;

            ThreadPool.QueueUserWorkItem(delegate
            {
                List<AdbDevice> devices = new List<AdbDevice>();
                string adbError = null;
                try
                {
                    string output = RunProcessCapture(ToolPath("adb"), "devices -l");
                    // Explizites char[] wegen .NET Framework 4 Kompatibilitaet unter Mono mcs
                    string[] lines = output.Split(new char[] { '\n' });
                    foreach (string rawLine in lines)
                    {
                        Match m = DeviceLine.Match(rawLine.Trim());
                        if (!m.Success) continue;

                        string serial = m.Groups[1].Value;
                        string state = m.Groups[2].Value;
                        string extra = m.Groups[3].Value;
                        Match modelMatch = ModelRegex.Match(extra);
                        string displayName = modelMatch.Success
                            ? modelMatch.Groups[1].Value.Replace('_', ' ')
                            : serial;
                        bool wireless = serial.IndexOf(':') >= 0 || serial.IndexOf("_adb-tls-connect") >= 0;

                        devices.Add(new AdbDevice
                        {
                            Serial = serial,
                            State = state,
                            DisplayName = displayName,
                            IsWireless = wireless
                        });
                    }
                }
                catch (Win32Exception)
                {
                    adbError = "adb.exe wurde nicht gefunden. Stelle sicher, dass YFMirror vollständig entpackt ist.";
                }
                catch (Exception ex)
                {
                    adbError = "ADB-Abfrage fehlgeschlagen: " + ex.Message;
                }

                SafeUiInvoke(delegate
                {
                    pollingDevices = false;
                    ApplyDeviceList(devices, adbError);
                });
            });
        }

        private void ApplyDeviceList(List<AdbDevice> devices, string adbError)
        {
            if (adbError != null)
            {
                sidebarStatusLabel.Text = "●  ADB nicht gefunden";
                sidebarStatusLabel.ForeColor = Theme.Danger;
                sidebarCountLabel.Text = "Keine Abfrage möglich";
                devicesNavButton.SetBadge(null, Theme.Success);

                devicesEmptyLabel.Text = adbError;
                devicesEmptyLabel.ForeColor = Theme.Danger;
                devicesEmptyLabel.Visible = true;
                ReplaceTiles(new List<AdbDevice>());
                shownDevicesKey = "__error__";
                return;
            }

            int count = devices.Count;
            sidebarStatusLabel.Text = "●  ADB bereit";
            sidebarStatusLabel.ForeColor = count > 0 ? Theme.Success : Theme.Accent;
            sidebarCountLabel.Text = count == 0
                ? "Kein Gerät verfügbar"
                : count == 1 ? "1 Gerät verfügbar" : count + " Geräte verfügbar";
            devicesNavButton.SetBadge(count > 0 ? count.ToString() : null, Theme.Success);

            devicesEmptyLabel.ForeColor = Theme.Muted;
            devicesEmptyLabel.Text = "Kein Gerät gefunden. Verbinde ein Android-Gerät per USB mit aktiviertem USB-Debugging oder verbinde es unten per WLAN.";
            devicesEmptyLabel.Visible = count == 0;

            List<string> keys = new List<string>();
            foreach (AdbDevice d in devices) keys.Add(d.Key);
            string newKey = string.Join("\n", keys.ToArray());

            if (newKey != shownDevicesKey)
            {
                shownDevicesKey = newKey;
                ReplaceTiles(devices);
            }
        }

        private void ReplaceTiles(List<AdbDevice> devices)
        {
            deviceTiles.SuspendLayout();
            List<Control> oldControls = new List<Control>();
            foreach (Control c in deviceTiles.Controls) oldControls.Add(c);
            deviceTiles.Controls.Clear();
            foreach (Control c in oldControls) c.Dispose();

            foreach (AdbDevice device in devices)
            {
                AdbDevice captured = device;
                DeviceTile tile = new DeviceTile(captured, delegate { StartMirror(captured); });
                deviceTiles.Controls.Add(tile);
            }

            deviceTiles.Visible = devices.Count > 0;
            deviceTiles.ResumeLayout(true);
            if (deviceTiles.Parent != null)
            {
                deviceTiles.Parent.PerformLayout();
            }
        }

        private void SelectDisplayMode(DisplayMode mode)
        {
            settings.Mode = mode;
            settings.Save();
            RefreshSettingsUi();
        }

        private void RefreshSettingsUi()
        {
            fullscreenSwitch.Checked = settings.StartFullscreen;
            modeLetterboxButton.Selected = settings.Mode == DisplayMode.Letterbox;
            modeCoverButton.Selected = settings.Mode == DisplayMode.Cover;
            modeStretchedButton.Selected = settings.Mode == DisplayMode.Stretched;
            modeVirtualButton.Selected = settings.Mode == DisplayMode.VirtualDisplay;
            modeDescriptionLabel.Text = settings.ModeDescription();
            activeModeSummaryLabel.Text = settings.SummaryText();
        }

        private void StartMirror(AdbDevice device)
        {
            actionErrorLabel.Visible = false;
            if (!device.IsReady)
            {
                actionErrorLabel.Text = "Gerät ist im Zustand \"" + device.State + "\" – bitte zuerst USB-Debugging am Gerät bestätigen.";
                actionErrorLabel.Visible = true;
                return;
            }

            try
            {
                string args = settings.BuildScrcpyArgs(device);
                Process.Start(new ProcessStartInfo(ToolPath("scrcpy"), args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = AppDir
                });
            }
            catch (Exception ex)
            {
                actionErrorLabel.Text = "scrcpy.exe konnte nicht gestartet werden: " + ex.Message;
                actionErrorLabel.Visible = true;
            }
        }

        private void ConnectWifiAsync()
        {
            if (connectingWifi) return;
            string address = placeholderActive ? "" : wifiAddressBox.Text.Trim();
            if (string.IsNullOrEmpty(address))
            {
                wifiStatusLabel.Text = "Bitte zuerst IP-Adresse und Port eingeben.";
                wifiStatusLabel.ForeColor = Theme.Warning;
                wifiStatusLabel.Visible = true;
                return;
            }

            connectingWifi = true;
            wifiConnectButton.Enabled = false;
            wifiConnectButton.Text = "Verbindet...";
            wifiStatusLabel.Text = "Verbinde mit " + address + "...";
            wifiStatusLabel.ForeColor = Theme.Muted;
            wifiStatusLabel.Visible = true;

            ThreadPool.QueueUserWorkItem(delegate
            {
                string resultText;
                bool ok = false;
                try
                {
                    resultText = RunProcessCapture(ToolPath("adb"), "connect \"" + address + "\"").Trim();
                    ok = resultText.IndexOf("connected to", StringComparison.OrdinalIgnoreCase) >= 0;
                }
                catch (Exception ex)
                {
                    resultText = "Verbindung fehlgeschlagen: " + ex.Message;
                }

                SafeUiInvoke(delegate
                {
                    connectingWifi = false;
                    wifiConnectButton.Enabled = true;
                    wifiConnectButton.Text = "Verbinden";
                    wifiStatusLabel.Text = string.IsNullOrEmpty(resultText) ? "Keine Antwort von ADB." : resultText;
                    wifiStatusLabel.ForeColor = ok ? Theme.Success : Theme.Danger;
                    wifiStatusLabel.Visible = true;
                    if (ok)
                    {
                        PollDevicesAsync();
                    }
                });
            });
        }

        private void CheckUpdatesAsync()
        {
            if (checkingUpdates || IsDisposed) return;
            checkingUpdates = true;
            checkUpdatesButton.Enabled = false;
            checkUpdatesButton.Text = "Prüft...";
            updateStatusLabel.Text = "Prüfe auf neue Versionen...";
            updateStatusLabel.ForeColor = Theme.Muted;

            ThreadPool.QueueUserWorkItem(delegate
            {
                UpdateCheckResult result = UpdateChecker.Check(currentVersion);
                SafeUiInvoke(delegate
                {
                    checkingUpdates = false;
                    checkUpdatesButton.Enabled = true;
                    checkUpdatesButton.Text = "Jetzt prüfen";
                    ApplyUpdateResult(result);
                });
            });
        }

        private void ApplyUpdateResult(UpdateCheckResult result)
        {
            string installed = UpdateChecker.FormatDisplayVersion(currentVersion);

            if (!result.Success)
            {
                updateStatusLabel.Text = "Update-Prüfung fehlgeschlagen";
                updateStatusLabel.ForeColor = Theme.Warning;
                updateDetailLabel.Text = "Installiert: " + installed + " · " + result.ErrorMessage;
                downloadUpdateButton.Visible = false;
                return;
            }

            latestReleaseUrl = result.ReleaseUrl;
            string latest = UpdateChecker.FormatDisplayVersion(result.LatestTag);
            string datePart = string.IsNullOrEmpty(result.PublishedAt) ? "" : " (vom " + result.PublishedAt + ")";

            if (result.UpdateAvailable)
            {
                updateStatusLabel.Text = "●  Neue Version verfügbar: " + latest;
                updateStatusLabel.ForeColor = Theme.Accent;
                updateDetailLabel.Text = "Du nutzt aktuell " + installed + ". Version " + latest + datePart + " steht auf GitHub bereit.";
                downloadUpdateButton.Text = latest + " herunterladen";
                downloadUpdateButton.Visible = true;

                updatesNavButton.SetBadge("Neu", Theme.Accent);
                updateBannerText.Text = "Version " + latest + datePart + " ist auf GitHub verfügbar (aktuell installiert: " + installed + ").";
                if (!bannerDismissed)
                {
                    updateBannerCard.Visible = true;
                }
            }
            else
            {
                updateStatusLabel.Text = "●  YFMirror ist aktuell";
                updateStatusLabel.ForeColor = Theme.Success;
                updateDetailLabel.Text = "Installiert: " + installed + " · Neuestes Release: " + latest + datePart;
                downloadUpdateButton.Visible = false;
                updatesNavButton.SetBadge(null, Theme.Accent);
                updateBannerCard.Visible = false;
            }
        }

        private void DismissUpdateBanner()
        {
            bannerDismissed = true;
            updateBannerCard.Visible = false;
        }

        private void OpenLatestRelease()
        {
            OpenUrl(latestReleaseUrl);
        }

        private void OpenReleasesOverview()
        {
            OpenUrl("https://github.com/" + UpdateChecker.PrimaryRepo + "/releases");
        }

        private static void OpenUrl(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch
            {
            }
        }

        private void SafeUiInvoke(Action action)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke(action);
            }
            catch
            {
            }
        }

        [STAThread]
        private static void Main()
        {
            Theme.EnableDpiAwareness();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }
}
