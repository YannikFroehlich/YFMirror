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

        public static Label FieldLabel(string text)
        {
            return new Label
            {
                AutoSize = true,
                Font = new Font("Segoe UI Semibold", 9.5f),
                ForeColor = Text,
                Text = text,
                Margin = Pad(0, 6, 0, 6)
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

    internal sealed class DarkMenuColorTable : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Theme.Card; } }
        public override Color MenuBorder { get { return Theme.Line; } }
        public override Color MenuItemBorder { get { return Color.Transparent; } }
        public override Color MenuItemSelected { get { return Theme.Hover; } }
        public override Color MenuItemSelectedGradientBegin { get { return Theme.Hover; } }
        public override Color MenuItemSelectedGradientEnd { get { return Theme.Hover; } }
        public override Color MenuItemPressedGradientBegin { get { return Theme.Selection; } }
        public override Color MenuItemPressedGradientEnd { get { return Theme.Selection; } }
        public override Color ImageMarginGradientBegin { get { return Theme.Card; } }
        public override Color ImageMarginGradientMiddle { get { return Theme.Card; } }
        public override Color ImageMarginGradientEnd { get { return Theme.Card; } }
        public override Color SeparatorDark { get { return Theme.Line; } }
        public override Color SeparatorLight { get { return Theme.Line; } }
        public override Color CheckBackground { get { return Color.FromArgb(44, Theme.Accent); } }
        public override Color CheckSelectedBackground { get { return Color.FromArgb(64, Theme.Accent); } }
    }

    internal sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer() : base(new DarkMenuColorTable())
        {
            RoundedEdges = false;
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Theme.Text : Theme.Disabled;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = e.ImageRectangle;
            using (SolidBrush fill = new SolidBrush(Color.FromArgb(50, Theme.Accent)))
            using (Pen check = new Pen(Theme.Accent, 2f))
            {
                g.FillEllipse(fill, r);
                g.DrawLines(check, new Point[]
                {
                    new Point(r.Left + 4, r.Top + r.Height / 2),
                    new Point(r.Left + r.Width / 2 - 1, r.Bottom - 4),
                    new Point(r.Right - 4, r.Top + 4)
                });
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
        private readonly bool compact;
        private bool hovered;
        private bool pressed;

        public PillButton(string text, ButtonKind kind, Action action)
            : this(text, kind, action, false)
        {
        }

        public PillButton(string text, ButtonKind kind, Action action, bool compact)
        {
            this.kind = kind;
            this.compact = compact;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Text = text;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Cursor = Cursors.Hand;
            Font = new Font("Segoe UI Semibold", compact ? 8.8f : 9.5f);
            Margin = Theme.Pad(0, 0, 8, 6);
            if (action != null)
            {
                Click += delegate { action(); };
            }
        }

        public override Size GetPreferredSize(Size proposedSize)
        {
            Size textSize = TextRenderer.MeasureText(Text, Font);
            int padX = compact ? Theme.Px(20) : Theme.Px(32);
            int padY = compact ? Theme.Px(12) : Theme.Px(16);
            return new Size(textSize.Width + padX, textSize.Height + padY);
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

    // Auswahl-Pille fuer Modi, Qualitaetsstufen und Geraeteprofile.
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
            Font = new Font("Segoe UI Semibold", 9.2f);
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
            return new Size(textSize.Width + Theme.Px(26), textSize.Height + Theme.Px(14));
        }

        protected override void OnMouseEnter(EventArgs e) { hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hovered = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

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

    internal enum VideoCodec
    {
        H264,
        H265,
        Av1
    }

    internal enum AudioMode
    {
        Output,
        Duplicate,
        Mic,
        Off
    }

    internal sealed class MirrorProfile
    {
        public DisplayMode Mode = DisplayMode.Cover;
        public bool StartFullscreen = false;

        // Qualitaet & Video (0 = scrcpy-Standard)
        public int MaxSize = 0;
        public int MaxFps = 0;
        public int BitrateMbps = 0;
        public VideoCodec Codec = VideoCodec.H264;

        // Audio & Komfort
        public AudioMode Audio = AudioMode.Output;
        public bool TurnScreenOff = false;
        public bool StayAwake = false;
        public bool AlwaysOnTop = false;
        public bool Borderless = false;
        public bool UhidKeyboard = false;

        public MirrorProfile Clone()
        {
            return (MirrorProfile)MemberwiseClone();
        }

        public void ApplyPreset(string preset)
        {
            if (preset == "gaming")
            {
                Mode = DisplayMode.Cover;
                MaxSize = 0;
                MaxFps = 120;
                BitrateMbps = 16;
                Codec = VideoCodec.H265;
                Audio = AudioMode.Output;
                StayAwake = true;
                UhidKeyboard = true;
            }
            else if (preset == "wifi")
            {
                Mode = DisplayMode.Cover;
                MaxSize = 1280;
                MaxFps = 60;
                BitrateMbps = 4;
                Codec = VideoCodec.H265;
                Audio = AudioMode.Output;
            }
            else
            {
                Mode = DisplayMode.Cover;
                StartFullscreen = false;
                MaxSize = 0;
                MaxFps = 0;
                BitrateMbps = 0;
                Codec = VideoCodec.H264;
                Audio = AudioMode.Output;
                TurnScreenOff = false;
                StayAwake = false;
                AlwaysOnTop = false;
                Borderless = false;
                UhidKeyboard = false;
            }
        }

        public void ParseKeyValue(string key, string val)
        {
            if (key == "display_mode")
            {
                if (val == "letterbox") Mode = DisplayMode.Letterbox;
                else if (val == "cover") Mode = DisplayMode.Cover;
                else if (val == "stretched") Mode = DisplayMode.Stretched;
                else if (val == "virtual") Mode = DisplayMode.VirtualDisplay;
            }
            else if (key == "fullscreen") StartFullscreen = ParseBool(val);
            else if (key == "max_size") { int v; if (int.TryParse(val, out v) && v >= 0) MaxSize = v; }
            else if (key == "max_fps") { int v; if (int.TryParse(val, out v) && v >= 0) MaxFps = v; }
            else if (key == "bitrate_mbps") { int v; if (int.TryParse(val, out v) && v >= 0) BitrateMbps = v; }
            else if (key == "video_codec")
            {
                if (val == "h265") Codec = VideoCodec.H265;
                else if (val == "av1") Codec = VideoCodec.Av1;
                else Codec = VideoCodec.H264;
            }
            else if (key == "audio_mode")
            {
                if (val == "duplicate") Audio = AudioMode.Duplicate;
                else if (val == "mic") Audio = AudioMode.Mic;
                else if (val == "off") Audio = AudioMode.Off;
                else Audio = AudioMode.Output;
            }
            else if (key == "turn_screen_off") TurnScreenOff = ParseBool(val);
            else if (key == "stay_awake") StayAwake = ParseBool(val);
            else if (key == "always_on_top") AlwaysOnTop = ParseBool(val);
            else if (key == "borderless") Borderless = ParseBool(val);
            else if (key == "uhid_keyboard") UhidKeyboard = ParseBool(val);
        }

        public void WriteTo(StringBuilder sb)
        {
            string modeVal = Mode == DisplayMode.Letterbox ? "letterbox"
                : Mode == DisplayMode.Stretched ? "stretched"
                : Mode == DisplayMode.VirtualDisplay ? "virtual"
                : "cover";
            string codecVal = Codec == VideoCodec.H265 ? "h265"
                : Codec == VideoCodec.Av1 ? "av1"
                : "h264";
            string audioVal = Audio == AudioMode.Duplicate ? "duplicate"
                : Audio == AudioMode.Mic ? "mic"
                : Audio == AudioMode.Off ? "off"
                : "output";

            sb.AppendLine("display_mode=" + modeVal);
            sb.AppendLine("fullscreen=" + FormatBool(StartFullscreen));
            sb.AppendLine("max_size=" + MaxSize);
            sb.AppendLine("max_fps=" + MaxFps);
            sb.AppendLine("bitrate_mbps=" + BitrateMbps);
            sb.AppendLine("video_codec=" + codecVal);
            sb.AppendLine("audio_mode=" + audioVal);
            sb.AppendLine("turn_screen_off=" + FormatBool(TurnScreenOff));
            sb.AppendLine("stay_awake=" + FormatBool(StayAwake));
            sb.AppendLine("always_on_top=" + FormatBool(AlwaysOnTop));
            sb.AppendLine("borderless=" + FormatBool(Borderless));
            sb.AppendLine("uhid_keyboard=" + FormatBool(UhidKeyboard));
        }

        public static bool ParseBool(string val)
        {
            return val == "true" || val == "1";
        }

        public static string FormatBool(bool val)
        {
            return val ? "true" : "false";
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

        public string AudioDescription()
        {
            if (Audio == AudioMode.Output)
                return "Leitet den gesamten Android-Ton an den PC weiter (Gerät bleibt dabei stumm; Android 11+).";
            if (Audio == AudioMode.Duplicate)
                return "Spielt Medien-Audio gleichzeitig am PC und auf dem Android-Gerät ab (Android 13+, Apps können Opt-Out setzen).";
            if (Audio == AudioMode.Mic)
                return "Überträgt das Mikrofon des Android-Geräts statt der Medienausgabe.";
            return "Kein Audio übertragen – spart Bandbreite und Akkuleistung.";
        }

        public string SummaryText()
        {
            List<string> parts = new List<string>();
            parts.Add(ModeDisplayName());
            parts.Add(StartFullscreen ? "Vollbild" : "Fenster");
            if (MaxSize > 0) parts.Add(MaxSize + "p");
            if (MaxFps > 0) parts.Add(MaxFps + " FPS");
            if (BitrateMbps > 0) parts.Add(BitrateMbps + " Mbit/s");
            if (Codec == VideoCodec.H265) parts.Add("H.265");
            else if (Codec == VideoCodec.Av1) parts.Add("AV1");
            if (Audio == AudioMode.Off) parts.Add("Ton aus");
            else if (Audio == AudioMode.Duplicate) parts.Add("Ton doppelt");
            else if (Audio == AudioMode.Mic) parts.Add("Mikrofon");
            if (TurnScreenOff) parts.Add("Display aus");
            return string.Join(" · ", parts.ToArray());
        }

        public string BuildScrcpyArgs(AdbDevice device)
        {
            string safeTitle = device.DisplayName.Replace("\"", "");
            StringBuilder sb = new StringBuilder();
            sb.Append("-s \"").Append(device.Serial).Append("\" --window-title=\"YFMirror - ").Append(safeTitle).Append("\"");

            if (StartFullscreen) sb.Append(" --fullscreen");
            if (AlwaysOnTop) sb.Append(" --always-on-top");
            if (Borderless) sb.Append(" --window-borderless");

            if (Mode == DisplayMode.Letterbox)
            {
                sb.Append(" --render-fit=letterbox");
            }
            else if (Mode == DisplayMode.Cover)
            {
                sb.Append(" --render-fit=cover --no-window-aspect-ratio-lock");
            }
            else if (Mode == DisplayMode.Stretched)
            {
                sb.Append(" --render-fit=stretched --no-window-aspect-ratio-lock");
            }
            else
            {
                sb.Append(" --new-display --flex-display --keep-active");
            }

            if (MaxSize > 0) sb.Append(" --max-size=").Append(MaxSize);
            if (MaxFps > 0) sb.Append(" --max-fps=").Append(MaxFps);
            if (BitrateMbps > 0) sb.Append(" --video-bit-rate=").Append(BitrateMbps).Append("M");
            if (Codec == VideoCodec.H265) sb.Append(" --video-codec=h265");
            else if (Codec == VideoCodec.Av1) sb.Append(" --video-codec=av1");

            if (Audio == AudioMode.Off) sb.Append(" --no-audio");
            else if (Audio == AudioMode.Duplicate) sb.Append(" --audio-source=playback --audio-dup");
            else if (Audio == AudioMode.Mic) sb.Append(" --audio-source=mic");

            if (TurnScreenOff) sb.Append(" --turn-screen-off");
            if (StayAwake) sb.Append(" --stay-awake");
            if (UhidKeyboard) sb.Append(" --keyboard=uhid");

            return sb.ToString();
        }

        public string BuildAppLaunchArgs(AdbDevice device, string packageName, string appName, bool forceStop)
        {
            string safeTitle = (string.IsNullOrEmpty(appName) ? packageName : appName).Replace("\"", "");
            string safePkg = packageName.Replace("\"", "").Trim();
            StringBuilder sb = new StringBuilder();
            sb.Append("-s \"").Append(device.Serial).Append("\" --window-title=\"YFMirror - ").Append(safeTitle).Append("\"");
            sb.Append(" --new-display --flex-display --keep-active");
            sb.Append(" --start-app=\"").Append(forceStop ? "+" : "").Append(safePkg).Append("\"");

            if (StartFullscreen) sb.Append(" --fullscreen");
            if (AlwaysOnTop) sb.Append(" --always-on-top");
            if (Borderless) sb.Append(" --window-borderless");

            if (MaxFps > 0) sb.Append(" --max-fps=").Append(MaxFps);
            if (BitrateMbps > 0) sb.Append(" --video-bit-rate=").Append(BitrateMbps).Append("M");
            if (Codec == VideoCodec.H265) sb.Append(" --video-codec=h265");
            else if (Codec == VideoCodec.Av1) sb.Append(" --video-codec=av1");

            if (Audio == AudioMode.Off) sb.Append(" --no-audio");
            else if (Audio == AudioMode.Duplicate) sb.Append(" --audio-source=playback --audio-dup");
            else if (Audio == AudioMode.Mic) sb.Append(" --audio-source=mic");

            if (StayAwake) sb.Append(" --stay-awake");
            if (UhidKeyboard) sb.Append(" --keyboard=uhid");

            return sb.ToString();
        }

        public string BuildCameraArgs(AdbDevice device, string facing, int cameraFps, bool includeMic)
        {
            string safeTitle = device.DisplayName.Replace("\"", "");
            string safeFacing = (facing == "front" || facing == "external") ? facing : "back";
            StringBuilder sb = new StringBuilder();
            sb.Append("-s \"").Append(device.Serial).Append("\" --window-title=\"YFMirror Kamera - ").Append(safeTitle).Append("\"");
            sb.Append(" --video-source=camera --camera-facing=").Append(safeFacing);

            if (cameraFps > 0) sb.Append(" --camera-fps=").Append(cameraFps);
            if (StartFullscreen) sb.Append(" --fullscreen");
            if (AlwaysOnTop) sb.Append(" --always-on-top");
            if (Borderless) sb.Append(" --window-borderless");

            if (Mode == DisplayMode.Letterbox) sb.Append(" --render-fit=letterbox");
            else if (Mode == DisplayMode.Stretched) sb.Append(" --render-fit=stretched --no-window-aspect-ratio-lock");
            else sb.Append(" --render-fit=cover --no-window-aspect-ratio-lock");

            if (BitrateMbps > 0) sb.Append(" --video-bit-rate=").Append(BitrateMbps).Append("M");
            if (Codec == VideoCodec.H265) sb.Append(" --video-codec=h265");
            else if (Codec == VideoCodec.Av1) sb.Append(" --video-codec=av1");

            if (includeMic) sb.Append(" --audio-source=mic");
            else sb.Append(" --no-audio");

            return sb.ToString();
        }
    }

    internal sealed class WifiEntry
    {
        public string Address;
        public string Name;
    }

    internal sealed class DeviceAppEntry
    {
        public string PackageName;
        public string Name;
        public bool IsSystem;
    }

    internal sealed class MdnsEntry
    {
        public string ServiceName;
        public string Type;
        public string Address;

        public bool IsPairing
        {
            get { return Type != null && Type.IndexOf("pairing", StringComparison.OrdinalIgnoreCase) >= 0; }
        }
    }

    internal static class AdbHelpers
    {
        private static readonly Regex RouteSrcRegex = new Regex(@"\bsrc\s+(\d{1,3}(?:\.\d{1,3}){3})\b");
        private static readonly Regex InetAddrRegex = new Regex(@"\binet\s+(\d{1,3}(?:\.\d{1,3}){3})/");
        private static readonly Regex MdnsLineRegex = new Regex(@"^(\S+)\s+(_adb-tls-(?:connect|pairing)\._tcp\.?)\s+(\S+:\d+)\s*$");
        private static readonly Regex PkgRegex = new Regex(@"^[a-zA-Z][a-zA-Z0-9_]*(\.[a-zA-Z0-9_]+)+$");

        public static string ParseWifiIp(string output)
        {
            if (string.IsNullOrEmpty(output)) return null;
            string[] lines = output.Split(new char[] { '\n' });
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                Match m = RouteSrcRegex.Match(line);
                if (m.Success)
                {
                    string ip = m.Groups[1].Value;
                    if (!ip.StartsWith("127.")) return ip;
                }
            }
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                Match m = InetAddrRegex.Match(line);
                if (m.Success)
                {
                    string ip = m.Groups[1].Value;
                    if (!ip.StartsWith("127.")) return ip;
                }
            }
            return null;
        }

        public static List<MdnsEntry> ParseMdnsServices(string output)
        {
            List<MdnsEntry> result = new List<MdnsEntry>();
            if (string.IsNullOrEmpty(output)) return result;
            string[] lines = output.Split(new char[] { '\n' });
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                Match m = MdnsLineRegex.Match(line);
                if (!m.Success) continue;
                result.Add(new MdnsEntry
                {
                    ServiceName = m.Groups[1].Value,
                    Type = m.Groups[2].Value,
                    Address = m.Groups[3].Value
                });
            }
            return result;
        }

        // Parst die Ausgabe von "scrcpy --list-apps" (inkl. umgebrochener Namen >= 30 Zeichen).
        public static List<DeviceAppEntry> ParseScrcpyAppList(string output)
        {
            List<DeviceAppEntry> result = new List<DeviceAppEntry>();
            if (string.IsNullOrEmpty(output)) return result;

            string[] lines = output.Split(new char[] { '\n' });
            string pendingName = null;
            bool pendingSystem = false;

            foreach (string raw in lines)
            {
                string trimmed = raw.TrimEnd(new char[] { '\r' });
                if (string.IsNullOrEmpty(trimmed.Trim())) continue;

                // Umgebrochene Folgezeile mit reinem Paketnamen
                if (pendingName != null)
                {
                    string pkgCandidate = trimmed.Trim();
                    if (PkgRegex.IsMatch(pkgCandidate))
                    {
                        result.Add(new DeviceAppEntry
                        {
                            Name = pendingName,
                            PackageName = pkgCandidate,
                            IsSystem = pendingSystem
                        });
                        pendingName = null;
                        continue;
                    }
                    pendingName = null;
                }

                string lead = trimmed.TrimStart((char[])null);
                if (!lead.StartsWith("* ") && !lead.StartsWith("- ")) continue;

                bool isSystem = lead.StartsWith("* ");
                string rest = lead.Substring(2).Trim();
                if (rest.Length == 0) continue;

                // Trennung zwischen App-Name und Paketname: mindestens 1 Leerzeichen vor gueltigem Paketnamen am Ende
                int lastSpace = rest.LastIndexOf(' ');
                if (lastSpace > 0)
                {
                    string maybePkg = rest.Substring(lastSpace + 1).Trim();
                    string maybeName = rest.Substring(0, lastSpace).Trim();
                    if (maybeName.Length > 0 && PkgRegex.IsMatch(maybePkg))
                    {
                        result.Add(new DeviceAppEntry
                        {
                            Name = maybeName,
                            PackageName = maybePkg,
                            IsSystem = isSystem
                        });
                        continue;
                    }
                }

                // Langer Name (>= 30 Zeichen) -> Paketname folgt in der naechsten Zeile
                pendingName = rest;
                pendingSystem = isSystem;
            }
            return result;
        }
    }

    internal sealed class AppSettings
    {
        public MirrorProfile DefaultProfile = new MirrorProfile();
        public Dictionary<string, MirrorProfile> DeviceProfiles = new Dictionary<string, MirrorProfile>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> DeviceNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public List<WifiEntry> RecentWifi = new List<WifiEntry>();
        public List<DeviceAppEntry> PinnedApps = new List<DeviceAppEntry>();

        // System-Tray & Automatik
        public bool MinimizeToTray = true;
        public bool StartMinimized = false;
        public bool AutoMirrorUsb = false;

        private const string AutoStartRegPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AutoStartValueName = "YFMirror";

        private static string SettingsFilePath()
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "YFMirror");
            return Path.Combine(dir, "settings.ini");
        }

        public static AppSettings Load()
        {
            try
            {
                string path = SettingsFilePath();
                if (!File.Exists(path)) return new AppSettings();
                return ParseIni(File.ReadAllText(path, Encoding.UTF8));
            }
            catch
            {
                return new AppSettings();
            }
        }

        public static AppSettings ParseIni(string content)
        {
            AppSettings s = new AppSettings();
            if (string.IsNullOrEmpty(content)) return s;

            string section = "default";
            MirrorProfile currentProfile = s.DefaultProfile;
            string currentDeviceSerial = null;

            string[] lines = content.Split(new char[] { '\n' });
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;

                if (line.StartsWith("[") && line.EndsWith("]"))
                {
                    string header = line.Substring(1, line.Length - 2).Trim();
                    string lower = header.ToLowerInvariant();
                    if (lower == "default")
                    {
                        section = "default";
                        currentProfile = s.DefaultProfile;
                        currentDeviceSerial = null;
                    }
                    else if (lower == "tray")
                    {
                        section = "tray";
                        currentProfile = null;
                        currentDeviceSerial = null;
                    }
                    else if (lower == "wifi")
                    {
                        section = "wifi";
                        currentProfile = null;
                        currentDeviceSerial = null;
                    }
                    else if (lower == "apps")
                    {
                        section = "apps";
                        currentProfile = null;
                        currentDeviceSerial = null;
                    }
                    else if (lower.StartsWith("device:") && header.Length > 7)
                    {
                        section = "device";
                        currentDeviceSerial = header.Substring(7).Trim();
                        if (!s.DeviceProfiles.TryGetValue(currentDeviceSerial, out currentProfile))
                        {
                            currentProfile = s.DefaultProfile.Clone();
                            s.DeviceProfiles[currentDeviceSerial] = currentProfile;
                        }
                    }
                    continue;
                }

                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq).Trim().ToLowerInvariant();
                string rawVal = line.Substring(eq + 1).Trim();
                string val = rawVal.ToLowerInvariant();

                if (section == "tray")
                {
                    if (key == "minimize_to_tray") s.MinimizeToTray = MirrorProfile.ParseBool(val);
                    else if (key == "start_minimized") s.StartMinimized = MirrorProfile.ParseBool(val);
                    else if (key == "auto_mirror_usb") s.AutoMirrorUsb = MirrorProfile.ParseBool(val);
                }
                else if (section == "wifi" && key == "recent" && !string.IsNullOrEmpty(rawVal))
                {
                    int sep = rawVal.IndexOf('|');
                    string addr = sep >= 0 ? rawVal.Substring(0, sep).Trim() : rawVal.Trim();
                    string name = sep >= 0 ? rawVal.Substring(sep + 1).Trim() : "";
                    if (!string.IsNullOrEmpty(addr))
                    {
                        s.RecentWifi.Add(new WifiEntry { Address = addr, Name = name });
                    }
                }
                else if (section == "apps" && key == "pinned" && !string.IsNullOrEmpty(rawVal))
                {
                    int sep = rawVal.IndexOf('|');
                    string pkg = sep >= 0 ? rawVal.Substring(0, sep).Trim() : rawVal.Trim();
                    string name = sep >= 0 ? rawVal.Substring(sep + 1).Trim() : pkg;
                    if (!string.IsNullOrEmpty(pkg))
                    {
                        s.PinnedApps.Add(new DeviceAppEntry { PackageName = pkg, Name = name });
                    }
                }
                else if (currentProfile != null)
                {
                    if (section == "device" && key == "device_name" && !string.IsNullOrEmpty(currentDeviceSerial))
                    {
                        s.DeviceNames[currentDeviceSerial] = rawVal;
                    }
                    else
                    {
                        currentProfile.ParseKeyValue(key, val);
                    }
                }
            }

            return s;
        }

        public string SerializeIni()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("[default]");
            DefaultProfile.WriteTo(sb);
            sb.AppendLine();
            sb.AppendLine("[tray]");
            sb.AppendLine("minimize_to_tray=" + MirrorProfile.FormatBool(MinimizeToTray));
            sb.AppendLine("start_minimized=" + MirrorProfile.FormatBool(StartMinimized));
            sb.AppendLine("auto_mirror_usb=" + MirrorProfile.FormatBool(AutoMirrorUsb));

            if (RecentWifi.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("[wifi]");
                foreach (WifiEntry w in RecentWifi)
                {
                    sb.AppendLine("recent=" + w.Address + "|" + (w.Name ?? ""));
                }
            }

            if (PinnedApps.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("[apps]");
                foreach (DeviceAppEntry app in PinnedApps)
                {
                    sb.AppendLine("pinned=" + app.PackageName + "|" + (app.Name ?? app.PackageName));
                }
            }

            foreach (KeyValuePair<string, MirrorProfile> entry in DeviceProfiles)
            {
                sb.AppendLine();
                sb.AppendLine("[device:" + entry.Key + "]");
                string friendly;
                if (DeviceNames.TryGetValue(entry.Key, out friendly) && !string.IsNullOrEmpty(friendly))
                {
                    sb.AppendLine("device_name=" + friendly);
                }
                entry.Value.WriteTo(sb);
            }
            return sb.ToString();
        }

        public void Save()
        {
            try
            {
                string path = SettingsFilePath();
                string dir = Path.GetDirectoryName(path);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(path, SerializeIni(), Encoding.UTF8);
            }
            catch
            {
            }
        }

        public bool HasDeviceProfile(string serial)
        {
            return !string.IsNullOrEmpty(serial) && DeviceProfiles.ContainsKey(serial);
        }

        public MirrorProfile GetEffectiveProfile(string serial)
        {
            MirrorProfile custom;
            if (!string.IsNullOrEmpty(serial) && DeviceProfiles.TryGetValue(serial, out custom))
            {
                return custom;
            }
            return DefaultProfile;
        }

        public MirrorProfile GetOrCreateDeviceProfile(string serial, string displayName)
        {
            if (string.IsNullOrEmpty(serial)) return DefaultProfile;
            if (!string.IsNullOrEmpty(displayName))
            {
                DeviceNames[serial] = displayName;
            }
            MirrorProfile existing;
            if (DeviceProfiles.TryGetValue(serial, out existing))
            {
                return existing;
            }
            MirrorProfile created = DefaultProfile.Clone();
            DeviceProfiles[serial] = created;
            return created;
        }

        public void RemoveDeviceProfile(string serial)
        {
            if (string.IsNullOrEmpty(serial)) return;
            DeviceProfiles.Remove(serial);
        }

        public void AddRecentWifi(string address, string name)
        {
            if (string.IsNullOrEmpty(address)) return;
            string trimmed = address.Trim();
            for (int i = RecentWifi.Count - 1; i >= 0; i--)
            {
                if (string.Equals(RecentWifi[i].Address, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    if (string.IsNullOrEmpty(name)) name = RecentWifi[i].Name;
                    RecentWifi.RemoveAt(i);
                }
            }
            RecentWifi.Insert(0, new WifiEntry { Address = trimmed, Name = name ?? "" });
            while (RecentWifi.Count > 6) RecentWifi.RemoveAt(RecentWifi.Count - 1);
        }

        public bool IsAppPinned(string packageName)
        {
            foreach (DeviceAppEntry a in PinnedApps)
            {
                if (string.Equals(a.PackageName, packageName, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        public void TogglePinnedApp(string packageName, string name)
        {
            for (int i = PinnedApps.Count - 1; i >= 0; i--)
            {
                if (string.Equals(PinnedApps[i].PackageName, packageName, StringComparison.OrdinalIgnoreCase))
                {
                    PinnedApps.RemoveAt(i);
                    return;
                }
            }
            PinnedApps.Add(new DeviceAppEntry
            {
                PackageName = packageName,
                Name = string.IsNullOrEmpty(name) ? packageName : name
            });
        }

        public static bool IsWindowsAutoStartEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(AutoStartRegPath, false))
                {
                    if (key == null) return false;
                    object val = key.GetValue(AutoStartValueName);
                    return val != null && !string.IsNullOrEmpty(val.ToString());
                }
            }
            catch
            {
                return false;
            }
        }

        public static bool SetWindowsAutoStart(bool enabled)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(AutoStartRegPath, true))
                {
                    if (key == null) return false;
                    if (enabled)
                    {
                        string exe = Application.ExecutablePath;
                        key.SetValue(AutoStartValueName, "\"" + exe + "\" --minimized");
                    }
                    else
                    {
                        key.DeleteValue(AutoStartValueName, false);
                    }
                    return true;
                }
            }
            catch
            {
                return false;
            }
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
            if (line == null || line.IndexOf("ERROR:", StringComparison.Ordinal) < 0) return;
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
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    process.Refresh();
                    if (!process.CloseMainWindow() || !process.WaitForExit(3000)) process.Kill();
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

    // Geraetekachel wie DeviceTile in YFRemote: Symbol, Name, Profil-Hinweis, Statuspunkt und Knoepfe.
    internal sealed class DeviceTile : Control
    {
        private readonly string subtitle;
        private readonly string glyph;
        private readonly string statusText;
        private readonly Color statusColor;
        private readonly Color dotColor;
        private readonly bool hasCustomProfile;
        private readonly PillButton actionButton;
        private readonly PillButton profileButton;
        private readonly PillButton wifiActionButton;
        private readonly Font titleFont = new Font("Segoe UI Semibold", 10.5f);
        private readonly Font glyphFont = new Font("Segoe MDL2 Assets", 14f);
        private readonly Font badgeFont = new Font("Segoe UI Semibold", 8f);
        private bool hovered;

        // onStop != null: Das Geraet wird gerade gespiegelt; "Beenden" steht dann anstelle der WLAN-Taste.
        // mirroring: Davon ist eine normale Spiegelung, die sich nach vorne holen laesst.
        public DeviceTile(AdbDevice device, bool hasCustomProfile, Action onStart, Action onConfigureProfile, Action onWifiAction, Action onStop, bool mirroring)
        {
            this.hasCustomProfile = hasCustomProfile;
            subtitle = device.Serial + " · " + device.ConnectionLabel;
            glyph = device.IsWireless ? "\uE701" : "\uE8EA";

            if (onStop != null)
            {
                statusText = "Aktiv";
                statusColor = Theme.Accent;
                dotColor = Theme.Accent;
            }
            else if (device.State == "device")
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
            SuspendLayout();
            Text = device.DisplayName;
            AutoSize = true;
            Size = GetPreferredSize(Size.Empty);
            Margin = Theme.Pad(0, 0, 14, 14);
            BackColor = Theme.Raised;

            wifiActionButton = new PillButton(
                onStop != null ? "Beenden" : device.IsWireless ? "Trennen" : "WLAN",
                onStop != null || device.IsWireless ? ButtonKind.Danger : ButtonKind.Secondary,
                onStop ?? onWifiAction,
                true)
            {
                Enabled = onStop != null || device.IsWireless || device.IsReady,
                Margin = new Padding(0)
            };

            profileButton = new PillButton("Profil", ButtonKind.Secondary, onConfigureProfile, true)
            {
                Margin = new Padding(0)
            };

            actionButton = new PillButton(mirroring ? "Fokussieren" : "Spiegeln", ButtonKind.Primary, onStart, true)
            {
                Enabled = device.IsReady || mirroring,
                Margin = new Padding(0)
            };

            Controls.Add(wifiActionButton);
            Controls.Add(profileButton);
            Controls.Add(actionButton);
            ResumeLayout(true);

            if (device.IsReady)
            {
                Cursor = Cursors.Hand;
                Click += delegate { onStart(); };
            }
        }

        public override Size GetPreferredSize(Size proposedSize)
        {
            return new Size(Theme.Px(360), Theme.Px(140));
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
            if (actionButton == null || profileButton == null || wifiActionButton == null)
            {
                return;
            }
            int inset = Theme.Px(14);
            int gap = Theme.Px(6);
            Size startSize = actionButton.GetPreferredSize(Size.Empty);
            Size profSize = profileButton.GetPreferredSize(Size.Empty);
            Size wifiSize = wifiActionButton.GetPreferredSize(Size.Empty);
            int rowH = Math.Max(startSize.Height, Math.Max(profSize.Height, wifiSize.Height));
            int y = Height - inset - rowH;

            actionButton.Bounds = new Rectangle(
                Width - inset - startSize.Width,
                y,
                startSize.Width,
                startSize.Height);

            profileButton.Bounds = new Rectangle(
                actionButton.Left - gap - profSize.Width,
                y,
                profSize.Width,
                profSize.Height);

            wifiActionButton.Bounds = new Rectangle(
                profileButton.Left - gap - wifiSize.Width,
                y,
                wifiSize.Width,
                wifiSize.Height);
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

            int inset = Theme.Px(14);
            RectangleF box = new RectangleF(inset, inset, Theme.Px(42), Theme.Px(42));
            using (GraphicsPath path = Theme.RoundedRectangle(box, Theme.PxF(11f)))
            using (SolidBrush fill = new SolidBrush(Color.FromArgb(30, Theme.Accent)))
            {
                g.FillPath(fill, path);
            }

            TextRenderer.DrawText(g, glyph, glyphFont, Rectangle.Round(box), Theme.Accent,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

            int textLeft = (int)box.Right + Theme.Px(12);
            int textRight = Width - inset;

            if (hasCustomProfile)
            {
                string tag = "Profil";
                Size tagSize = TextRenderer.MeasureText(tag, badgeFont);
                int th = Theme.Px(19);
                int tw = tagSize.Width + Theme.Px(10);
                RectangleF pill = new RectangleF(Width - inset - tw, inset + Theme.Px(1), tw, th);
                using (GraphicsPath pillPath = Theme.RoundedRectangle(pill, th / 2f))
                using (SolidBrush fill = new SolidBrush(Color.FromArgb(36, Theme.Accent)))
                {
                    g.FillPath(fill, pillPath);
                }
                TextRenderer.DrawText(g, tag, badgeFont, Rectangle.Round(pill), Theme.Accent,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                textRight = (int)pill.Left - Theme.Px(6);
            }

            int textWidth = Math.Max(0, textRight - textLeft);
            const TextFormatFlags flags = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            TextRenderer.DrawText(g, Text, titleFont, new Rectangle(textLeft, inset, textWidth, Theme.Px(22)), Theme.Text, flags);
            TextRenderer.DrawText(g, subtitle, Font, new Rectangle(textLeft, inset + Theme.Px(22), Width - inset - textLeft, Theme.Px(20)), Theme.Muted, flags);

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
                new Rectangle(inset + dot + Theme.Px(8), statusTop, Math.Max(0, wifiActionButton.Left - inset - dot - Theme.Px(10)), statusHeight),
                statusColor,
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                titleFont.Dispose();
                glyphFont.Dispose();
                badgeFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class AccentProgressBar : Control
    {
        private int percent;

        public AccentProgressBar()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Height = Theme.Px(10);
            Anchor = AnchorStyles.Left | AnchorStyles.Right;
            Margin = Theme.Pad(0, 4, 0, 10);
        }

        public int Percent
        {
            get { return percent; }
            set
            {
                int clamped = value < 0 ? 0 : value > 100 ? 100 : value;
                if (percent != clamped)
                {
                    percent = clamped;
                    Invalidate();
                }
            }
        }

        public override Size GetPreferredSize(Size proposedSize)
        {
            return new Size(Theme.Px(420), Theme.Px(10));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Card);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF track = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (GraphicsPath trackPath = Theme.RoundedRectangle(track, track.Height / 2f))
            using (SolidBrush trackFill = new SolidBrush(Theme.Track))
            {
                g.FillPath(trackFill, trackPath);
            }

            if (percent > 0)
            {
                float fillW = Math.Max(track.Height, track.Width * (percent / 100f));
                if (fillW > track.Width) fillW = track.Width;
                RectangleF bar = new RectangleF(track.X, track.Y, fillW, track.Height);
                using (GraphicsPath barPath = Theme.RoundedRectangle(bar, bar.Height / 2f))
                using (LinearGradientBrush fill = new LinearGradientBrush(bar, Theme.AccentStart, Theme.AccentEnd, LinearGradientMode.Horizontal))
                {
                    g.FillPath(fill, barPath);
                }
            }
        }
    }

    internal sealed class UpdateCheckResult
    {
        public bool Success;
        public bool UpdateAvailable;
        public string LatestTag;
        public string ReleaseUrl;
        public string PublishedAt;
        public string DownloadUrl;
        public string AssetName;
        public string ChecksumsUrl;
        public string ErrorMessage;
    }

    internal static class UpdateChecker
    {
        public const string PrimaryRepo = "YannikFroehlich/YFMirror";
        public const string FallbackRepo = "YannikFroehlich/scrcpy";

        private static readonly Regex TagRegex = new Regex("\"tag_name\"\\s*:\\s*\"([^\"]+)\"");
        private static readonly Regex UrlRegex = new Regex("\"html_url\"\\s*:\\s*\"(https://github\\.com/[^\"]+/releases/tag/[^\"]+)\"");
        private static readonly Regex DateRegex = new Regex("\"published_at\"\\s*:\\s*\"([^\"]+)\"");
        private static readonly Regex DownloadUrlRegex = new Regex("\"browser_download_url\"\\s*:\\s*\"(https://github\\.com/[^\"]+)\"");

        public static bool Is64BitWindows()
        {
            if (IntPtr.Size == 8) return true;
            try
            {
                string wow = Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432");
                if (!string.IsNullOrEmpty(wow)) return true;
            }
            catch
            {
            }
            return false;
        }

        public static void ParseAssets(string json, bool is64Bit, out string downloadUrl, out string assetName, out string checksumsUrl)
        {
            downloadUrl = null;
            assetName = null;
            checksumsUrl = null;
            if (string.IsNullOrEmpty(json)) return;

            string preferredArch = is64Bit ? "win64" : "win32";
            string fallbackUrl = null;
            string fallbackName = null;

            MatchCollection matches = DownloadUrlRegex.Matches(json);
            foreach (Match m in matches)
            {
                string url = m.Groups[1].Value;
                int slash = url.LastIndexOf('/');
                string name = slash >= 0 ? url.Substring(slash + 1) : url;
                string lower = name.ToLowerInvariant();

                if (lower == "sha256sums.txt")
                {
                    checksumsUrl = url;
                }
                else if (lower.EndsWith(".zip") && lower.IndexOf(preferredArch, StringComparison.Ordinal) >= 0)
                {
                    downloadUrl = url;
                    assetName = name;
                }
                else if (lower.EndsWith(".zip") && lower.IndexOf("win32", StringComparison.Ordinal) >= 0 && fallbackUrl == null)
                {
                    fallbackUrl = url;
                    fallbackName = name;
                }
            }

            if (downloadUrl == null && fallbackUrl != null)
            {
                downloadUrl = fallbackUrl;
                assetName = fallbackName;
            }
        }

        public static string ParseSha256ForAsset(string checksumsText, string assetName)
        {
            if (string.IsNullOrEmpty(checksumsText) || string.IsNullOrEmpty(assetName)) return null;
            string[] lines = checksumsText.Split(new char[] { '\n' });
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length < 66) continue;
                int sp = line.IndexOfAny(new char[] { ' ', '\t' });
                if (sp != 64) continue;
                string hash = line.Substring(0, 64).Trim();
                string file = line.Substring(sp).Trim().TrimStart(new char[] { '*' });
                int slash = file.LastIndexOf('/');
                if (slash >= 0) file = file.Substring(slash + 1);
                if (string.Equals(file, assetName, StringComparison.OrdinalIgnoreCase))
                {
                    return hash.ToLowerInvariant();
                }
            }
            return null;
        }

        public static string ComputeFileSha256(string filePath)
        {
            using (SHA256Managed sha = new SHA256Managed())
            using (FileStream fs = File.OpenRead(filePath))
            {
                byte[] hash = sha.ComputeHash(fs);
                StringBuilder sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                {
                    sb.Append(hash[i].ToString("x2"));
                }
                return sb.ToString();
            }
        }

        public static bool CanWriteToDirectory(string dir)
        {
            try
            {
                string probe = Path.Combine(dir, ".yfmirror-update-test-" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static string FetchText(string url, string currentVersion)
        {
            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; } catch { }
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "YFMirror/" + currentVersion;
            req.AllowAutoRedirect = true;
            req.Timeout = 10000;
            req.ReadWriteTimeout = 10000;
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (Stream stream = resp.GetResponseStream())
            using (StreamReader reader = new StreamReader(stream))
            {
                return reader.ReadToEnd();
            }
        }

        public static void DownloadFileWithProgress(string url, string destinationPath, string currentVersion, Action<long, long> onProgress)
        {
            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; } catch { }
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "YFMirror/" + currentVersion;
            req.AllowAutoRedirect = true;
            req.Timeout = 15000;
            req.ReadWriteTimeout = 30000;

            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (Stream input = resp.GetResponseStream())
            using (FileStream output = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                long total = resp.ContentLength;
                long received = 0;
                byte[] buffer = new byte[32768];
                int lastReportedPct = -1;
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    output.Write(buffer, 0, read);
                    received += read;
                    int pct = total > 0 ? (int)((received * 100L) / total) : 0;
                    if (onProgress != null && (pct != lastReportedPct || total <= 0))
                    {
                        lastReportedPct = pct;
                        onProgress(received, total);
                    }
                }
                if (onProgress != null) onProgress(received, total > 0 ? total : received);
            }
        }

        public static string FindExtractedPayloadDir(string extractRoot)
        {
            if (File.Exists(Path.Combine(extractRoot, "YFMirror.exe")))
            {
                return extractRoot;
            }
            string[] subdirs = Directory.GetDirectories(extractRoot);
            foreach (string sub in subdirs)
            {
                if (File.Exists(Path.Combine(sub, "YFMirror.exe")))
                {
                    return sub;
                }
            }
            return null;
        }

        public static void ExtractZipWithPowerShell(string zipPath, string destinationDir)
        {
            if (Directory.Exists(destinationDir))
            {
                Directory.Delete(destinationDir, true);
            }
            Directory.CreateDirectory(destinationDir);

            ProcessStartInfo psi = new ProcessStartInfo(
                "powershell.exe",
                "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"Expand-Archive -LiteralPath $env:YFM_ZIP -DestinationPath $env:YFM_DST -Force\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };
            psi.EnvironmentVariables["YFM_ZIP"] = zipPath;
            psi.EnvironmentVariables["YFM_DST"] = destinationDir;

            using (Process p = Process.Start(psi))
            {
                string stderr = p.StandardError.ReadToEnd();
                p.WaitForExit(60000);
                if (p.ExitCode != 0)
                {
                    throw new Exception("Entpacken fehlgeschlagen: " + stderr.Trim());
                }
            }
        }

        public static void LaunchApplyScript(string workRoot, string payloadDir, string targetDir, int currentPid)
        {
            string cleanTarget = targetDir.TrimEnd(new char[] { '\\' });
            string cleanSource = payloadDir.TrimEnd(new char[] { '\\' });
            string scriptPath = Path.Combine(workRoot, "apply-update.cmd");

            StringBuilder cmd = new StringBuilder();
            cmd.AppendLine("@echo off");
            cmd.AppendLine("setlocal");
            cmd.AppendLine("set \"PID=" + currentPid + "\"");
            cmd.AppendLine("set \"SRC=" + cleanSource + "\"");
            cmd.AppendLine("set \"DST=" + cleanTarget + "\"");
            cmd.AppendLine("set /a TRIES=0");
            cmd.AppendLine(":waitloop");
            cmd.AppendLine("tasklist /FI \"PID eq %PID%\" 2>NUL | find /I \"%PID%\" >NUL");
            cmd.AppendLine("if not errorlevel 1 (");
            cmd.AppendLine("  set /a TRIES+=1");
            cmd.AppendLine("  if %TRIES% LSS 20 (");
            cmd.AppendLine("    timeout /t 1 /nobreak >NUL");
            cmd.AppendLine("    goto waitloop");
            cmd.AppendLine("  )");
            cmd.AppendLine(")");
            cmd.AppendLine("if exist \"%DST%\\adb.exe\" \"%DST%\\adb.exe\" kill-server >NUL 2>&1");
            cmd.AppendLine("timeout /t 1 /nobreak >NUL");
            cmd.AppendLine("robocopy \"%SRC%\" \"%DST%\" /E /R:5 /W:1 /NFL /NDL /NJH /NJS /NC /NS /NP >NUL");
            cmd.AppendLine("if %ERRORLEVEL% GEQ 8 (");
            cmd.AppendLine("  xcopy /E /Y /I /Q \"%SRC%\\*\" \"%DST%\\\" >NUL");
            cmd.AppendLine(")");
            cmd.AppendLine("start \"\" \"%DST%\\YFMirror.exe\"");
            cmd.AppendLine("timeout /t 2 /nobreak >NUL");
            cmd.AppendLine("rmdir /s /q \"" + workRoot.TrimEnd(new char[] { '\\' }) + "\" >NUL 2>&1");

            File.WriteAllText(scriptPath, cmd.ToString(), Encoding.Default);

            Process.Start(new ProcessStartInfo("cmd.exe", "/c \"" + scriptPath + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetTempPath()
            });
        }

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

        // The installer writes the version for "Apps" and YFAppCenter once; the in-app update only swaps files.
        // So an installed copy corrects the entry on start. Portable copies have no entry or another folder.
        public static void SyncInstalledVersion(string appDir, string version)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\YFMirror", true))
                {
                    string location = key == null ? null : key.GetValue("InstallLocation") as string;
                    char[] slash = new char[] { '\\' };
                    if (string.IsNullOrEmpty(location)
                        || !string.Equals(location.TrimEnd(slash), appDir.TrimEnd(slash), StringComparison.OrdinalIgnoreCase)) return;
                    key.SetValue("DisplayVersion", version.TrimStart(new char[] { 'v', 'V' }));
                }
            }
            catch
            {
            }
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

            string downloadUrl;
            string assetName;
            string checksumsUrl;
            ParseAssets(json, Is64BitWindows(), out downloadUrl, out assetName, out checksumsUrl);

            return new UpdateCheckResult
            {
                Success = true,
                LatestTag = latestTag,
                ReleaseUrl = releaseUrl,
                PublishedAt = published,
                DownloadUrl = downloadUrl,
                AssetName = assetName,
                ChecksumsUrl = checksumsUrl,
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
        private const string AppsPageId = "apps";
        private const string SettingsPageId = "settings";
        private const string UpdatesPageId = "updates";
        private const string AddressPlaceholder = "IP-Adresse:Port, z. B. 192.168.0.24:5555";
        private const string PairAddressPlaceholder = "Pairing IP:Port, z. B. 192.168.0.24:37123";
        private const string PairCodePlaceholder = "6-stelliger Code";
        private const string AppSearchPlaceholder = "App filtern (Name oder Paketname)...";

        private static readonly string AppDir = AppDomain.CurrentDomain.BaseDirectory;
        private static readonly Regex DeviceLine = new Regex(@"^(\S+)\s+(device|unauthorized|authorizing|offline)\b(.*)$");
        private static readonly Regex ModelRegex = new Regex(@"model:(\S+)");

        private readonly string currentVersion;
        private readonly AppSettings settings;
        private readonly bool startHidden;
        private readonly List<NavPage> pages = new List<NavPage>();
        // Laufende scrcpy-Prozesse; nur auf dem UI-Thread lesen und aendern.
        private readonly List<MirrorSession> sessions = new List<MirrorSession>();
        private readonly HashSet<string> knownReadyUsb = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Sidebar
        private readonly NavButton devicesNavButton;
        private readonly NavButton appsNavButton;
        private readonly NavButton settingsNavButton;
        private readonly NavButton updatesNavButton;
        private readonly Label sidebarStatusLabel;
        private readonly Label sidebarCountLabel;

        // Tray
        private readonly NotifyIcon trayIcon;
        private readonly ContextMenuStrip trayMenu;

        // Devices page
        private readonly Card updateBannerCard;
        private readonly Label updateBannerText;
        private readonly AccentProgressBar updateBannerProgress;
        private readonly PillButton bannerInstallButton;
        private readonly PillButton bannerBrowserButton;
        private readonly TileFlow deviceTiles;
        private readonly Label devicesEmptyLabel;
        private readonly Label actionErrorLabel;
        private readonly Label activeModeSummaryLabel;
        private readonly PillButton refreshButton;
        private readonly TextBox wifiAddressBox;
        private readonly PillButton wifiConnectButton;
        private readonly PillButton scanMdnsButton;
        private readonly Label wifiStatusLabel;
        private readonly TileFlow recentWifiFlow;
        private readonly Label recentWifiLabel;
        private readonly PillButton clearRecentWifiButton;
        private readonly TileFlow mdnsResultsFlow;
        private readonly TextBox pairAddressBox;
        private readonly TextBox pairCodeBox;
        private readonly PillButton pairButton;
        private readonly Label pairStatusLabel;

        // Apps & Camera page
        private readonly TileFlow appsDeviceFlow;
        private readonly Label appsDeviceHintLabel;
        private readonly ChoicePill camBackButton;
        private readonly ChoicePill camFrontButton;
        private readonly ChoicePill camExternalButton;
        private readonly ChoicePill camFpsAutoButton;
        private readonly ChoicePill camFps30Button;
        private readonly ChoicePill camFps60Button;
        private readonly ToggleSwitch camMicSwitch;
        private readonly PillButton startCameraButton;
        private readonly Label cameraErrorLabel;
        private readonly TileFlow pinnedAppsFlow;
        private readonly Label pinnedAppsLabel;
        private readonly PillButton loadAppsButton;
        private readonly TextBox appSearchBox;
        private readonly ToggleSwitch appForceStopSwitch;
        private readonly ToggleSwitch showSystemAppsSwitch;
        private readonly Label appsStatusLabel;
        private readonly TileFlow appsListFlow;
        private string selectedAppsDeviceSerial = null;
        private string selectedCameraFacing = "back";
        private int selectedCameraFps = 0;
        private List<DeviceAppEntry> loadedApps = new List<DeviceAppEntry>();
        private string loadedAppsSerial = null;
        private bool loadingApps;
        private bool pairingWifi;
        private bool scanningMdns;
        private bool switchingWifi;
        private bool pairAddrPlaceholderActive = true;
        private bool pairCodePlaceholderActive = true;
        private bool appSearchPlaceholderActive = true;

        // Settings page - Profile selector
        private readonly TileFlow profileSelectorFlow;
        private readonly Label profileHintLabel;
        private readonly PillButton resetProfileButton;
        private string selectedProfileSerial = null; // null = global default

        // Settings page - Display
        private readonly ToggleSwitch fullscreenSwitch;
        private readonly ChoicePill modeLetterboxButton;
        private readonly ChoicePill modeCoverButton;
        private readonly ChoicePill modeStretchedButton;
        private readonly ChoicePill modeVirtualButton;
        private readonly Label modeDescriptionLabel;

        // Settings page - Video quality
        private readonly ChoicePill sizeOrigButton;
        private readonly ChoicePill size1920Button;
        private readonly ChoicePill size1600Button;
        private readonly ChoicePill size1280Button;
        private readonly ChoicePill fpsAutoButton;
        private readonly ChoicePill fps60Button;
        private readonly ChoicePill fps90Button;
        private readonly ChoicePill fps120Button;
        private readonly ChoicePill bitAutoButton;
        private readonly ChoicePill bit4Button;
        private readonly ChoicePill bit12Button;
        private readonly ChoicePill bit16Button;
        private readonly ChoicePill bit24Button;
        private readonly ChoicePill codecH264Button;
        private readonly ChoicePill codecH265Button;
        private readonly ChoicePill codecAv1Button;

        // Settings page - Audio & Comfort
        private readonly ChoicePill audioOutputButton;
        private readonly ChoicePill audioDupButton;
        private readonly ChoicePill audioMicButton;
        private readonly ChoicePill audioOffButton;
        private readonly Label audioDescriptionLabel;
        private readonly ToggleSwitch turnScreenOffSwitch;
        private readonly ToggleSwitch stayAwakeSwitch;
        private readonly ToggleSwitch alwaysOnTopSwitch;
        private readonly ToggleSwitch borderlessSwitch;
        private readonly ToggleSwitch uhidKeyboardSwitch;

        // Settings page - System-Tray & Automatik
        private readonly ToggleSwitch minimizeToTraySwitch;
        private readonly ToggleSwitch startMinimizedSwitch;
        private readonly ToggleSwitch autoStartWindowsSwitch;
        private readonly ToggleSwitch autoMirrorUsbSwitch;

        // Updates page
        private readonly Label updateStatusLabel;
        private readonly Label updateDetailLabel;
        private readonly AccentProgressBar updatePageProgress;
        private readonly PillButton downloadUpdateButton;
        private readonly PillButton openReleaseBrowserButton;
        private readonly PillButton checkUpdatesButton;
        private UpdateCheckResult latestUpdateResult;
        private bool installingUpdate;

        private readonly System.Windows.Forms.Timer pollTimer;
        private readonly System.Windows.Forms.Timer autoUpdateTimer;

        private List<AdbDevice> lastDevices = new List<AdbDevice>();
        private bool hasInitialDevicePoll;
        private bool pollingDevices;
        private bool checkingUpdates;
        private bool connectingWifi;
        private bool bannerDismissed;
        private bool trayTipShown;
        private bool exiting;
        private bool updatingSettingsUi;
        private string shownDevicesKey = "";
        private string latestReleaseUrl = "https://github.com/" + UpdateChecker.PrimaryRepo + "/releases";
        private bool placeholderActive = true;

        private sealed class NavPage
        {
            public string Id;
            public NavButton Button;
            public Control Page;
        }

        public MainForm(bool forceMinimized)
        {
            currentVersion = UpdateChecker.GetCurrentVersion();
            UpdateChecker.SyncInstalledVersion(AppDir, currentVersion);
            settings = AppSettings.Load();
            startHidden = forceMinimized || settings.StartMinimized;
            Theme.InitDpi(this);

            Text = "YFMirror";
            Icon appIcon = ExtractAppIcon();
            if (appIcon != null)
            {
                Icon = appIcon;
            }
            ClientSize = new Size(Theme.Px(1000), Theme.Px(740));
            MinimumSize = new Size(Theme.Px(780), Theme.Px(540));
            StartPosition = FormStartPosition.CenterScreen;
            Theme.Apply(this);

            // --- System-Tray ---
            trayMenu = new ContextMenuStrip
            {
                Renderer = new DarkMenuRenderer(),
                ShowImageMargin = true,
                Font = new Font("Segoe UI", 9.5f),
                BackColor = Theme.Card,
                ForeColor = Theme.Text
            };
            trayIcon = new NotifyIcon
            {
                Icon = appIcon ?? SystemIcons.Application,
                Text = "YFMirror",
                ContextMenuStrip = trayMenu,
                Visible = true
            };
            trayIcon.DoubleClick += delegate { RestoreFromTray(); };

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
            updateBannerProgress = new AccentProgressBar { Visible = false };
            bannerInstallButton = new PillButton("Jetzt aktualisieren", ButtonKind.Primary, InstallUpdateAsync);
            bannerBrowserButton = new PillButton("Im Browser", ButtonKind.Secondary, OpenLatestRelease);
            updateBannerCard = new Card(
                "Neue Version verfügbar",
                Theme.BannerBg,
                Color.FromArgb(120, Theme.Accent),
                updateBannerText,
                updateBannerProgress,
                Theme.Row(
                    bannerInstallButton,
                    bannerBrowserButton,
                    new PillButton("Ausblenden", ButtonKind.Secondary, DismissUpdateBanner)));
            updateBannerCard.Visible = false;

            devicesEmptyLabel = Theme.Hint(
                "Suche nach Geräten... Verbinde ein Android-Gerät per USB mit aktiviertem USB-Debugging oder unten per WLAN.",
                660);
            deviceTiles = new TileFlow();
            actionErrorLabel = Theme.Hint("", 660);
            actionErrorLabel.ForeColor = Theme.Danger;
            actionErrorLabel.Visible = false;
            activeModeSummaryLabel = Theme.Hint("", 660);
            activeModeSummaryLabel.Margin = Theme.Pad(0, 4, 0, 8);
            refreshButton = new PillButton("Aktualisieren", ButtonKind.Secondary, delegate
            {
                shownDevicesKey = "";
                PollDevicesAsync();
            });
            PillButton openDisplaySettingsButton = new PillButton("Einstellungen öffnen...", ButtonKind.Secondary, delegate
            {
                selectedProfileSerial = null;
                RefreshProfileSelector();
                RefreshSettingsUi();
                ShowPage(SettingsPageId);
            });

            // WLAN-Verbindungszeile im YFRemote-Stil
            wifiAddressBox = new TextBox
            {
                Font = new Font("Segoe UI", 11.5f),
                BackColor = Theme.Raised,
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

            wifiStatusLabel = Theme.Hint("", 660);
            wifiStatusLabel.Visible = false;

            scanMdnsButton = new PillButton("Netzwerk scannen (mDNS)", ButtonKind.Secondary, ScanMdnsAsync, true);
            clearRecentWifiButton = new PillButton("Verlauf leeren", ButtonKind.Secondary, ClearRecentWifi, true);
            clearRecentWifiButton.Visible = false;
            recentWifiLabel = Theme.FieldLabel("Zuletzt verbunden (1-Klick-Reconnect)");
            recentWifiLabel.Visible = false;
            recentWifiFlow = new TileFlow();
            recentWifiFlow.Visible = false;
            mdnsResultsFlow = new TileFlow();
            mdnsResultsFlow.Visible = false;

            // Android 11+ Pairing-Zeile
            Panel pairAddressField = CreatePillInput(PairAddressPlaceholder, out pairAddressBox,
                delegate { return pairAddrPlaceholderActive; },
                delegate(bool v) { pairAddrPlaceholderActive = v; },
                delegate { PairWifiAsync(); });
            Panel pairCodeField = CreatePillInput(PairCodePlaceholder, out pairCodeBox,
                delegate { return pairCodePlaceholderActive; },
                delegate(bool v) { pairCodePlaceholderActive = v; },
                delegate { PairWifiAsync(); });
            pairButton = new PillButton("Koppeln", ButtonKind.Primary, PairWifiAsync);
            pairButton.Margin = new Padding(0);

            TableLayoutPanel pairRow = new TableLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                ColumnCount = 3,
                RowCount = 1,
                Margin = Theme.Pad(0, 0, 0, 6)
            };
            pairRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62f));
            pairRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38f));
            pairRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            pairRow.Controls.Add(pairAddressField, 0, 0);
            pairRow.Controls.Add(pairCodeField, 1, 0);
            pairRow.Controls.Add(pairButton, 2, 0);

            pairStatusLabel = Theme.Hint("", 660);
            pairStatusLabel.Visible = false;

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
                    Theme.Hint("Adresse eingeben (IP:Port), per mDNS im Netzwerk suchen oder ein USB-Gerät oben per 1-Klick-Button „WLAN“ umstellen.", 660),
                    wifiRow,
                    Theme.Row(scanMdnsButton, clearRecentWifiButton),
                    wifiStatusLabel,
                    mdnsResultsFlow,
                    recentWifiLabel,
                    recentWifiFlow),
                new Card(
                    "Mit Pairing-Code koppeln (Android 11+)",
                    Theme.Hint("Am Handy unter Entwickleroptionen → WLAN-Debugging → „Gerät über Pairing-Code koppeln“ öffnen und Adresse + Code hier eintragen.", 660),
                    pairRow,
                    pairStatusLabel));

            // --- Seite 2: Apps & Kamera ---
            appsDeviceFlow = new TileFlow();
            appsDeviceHintLabel = Theme.Hint("Wähle ein bereites Gerät für Kamera-Spiegelung oder einzelne Apps im virtuellen Display.", 660);

            camBackButton = new ChoicePill("Rückkamera", delegate { selectedCameraFacing = "back"; RefreshCameraUi(); });
            camFrontButton = new ChoicePill("Frontkamera", delegate { selectedCameraFacing = "front"; RefreshCameraUi(); });
            camExternalButton = new ChoicePill("Extern", delegate { selectedCameraFacing = "external"; RefreshCameraUi(); });

            camFpsAutoButton = new ChoicePill("Standard", delegate { selectedCameraFps = 0; RefreshCameraUi(); });
            camFps30Button = new ChoicePill("30 FPS", delegate { selectedCameraFps = 30; RefreshCameraUi(); });
            camFps60Button = new ChoicePill("60 FPS", delegate { selectedCameraFps = 60; RefreshCameraUi(); });

            camMicSwitch = new ToggleSwitch(
                "Mikrofon mitübertragen",
                "Überträgt zusätzlich das Handy-Mikrofon zum Kamera-Bild (--audio-source=mic).");
            startCameraButton = new PillButton("Kamera spiegeln", ButtonKind.Primary, StartCameraForSelectedDevice);
            cameraErrorLabel = Theme.Hint("", 660);
            cameraErrorLabel.ForeColor = Theme.Danger;
            cameraErrorLabel.Visible = false;

            pinnedAppsLabel = Theme.FieldLabel("Angeheftete Apps (Schnellstart & Tray)");
            pinnedAppsLabel.Visible = false;
            pinnedAppsFlow = new TileFlow();
            pinnedAppsFlow.Visible = false;

            loadAppsButton = new PillButton("Apps vom Gerät laden", ButtonKind.Primary, LoadAppsAsync);
            Panel appSearchField = CreatePillInput(AppSearchPlaceholder, out appSearchBox,
                delegate { return appSearchPlaceholderActive; },
                delegate(bool v) { appSearchPlaceholderActive = v; },
                delegate { RenderAppsList(); });
            appSearchBox.TextChanged += delegate { if (!appSearchPlaceholderActive) RenderAppsList(); };

            TableLayoutPanel appToolbar = new TableLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
                Margin = Theme.Pad(0, 4, 0, 8)
            };
            appToolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            appToolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            appToolbar.Controls.Add(appSearchField, 0, 0);
            appToolbar.Controls.Add(loadAppsButton, 1, 0);
            loadAppsButton.Margin = new Padding(0);

            appForceStopSwitch = new ToggleSwitch(
                "App beim Start neu öffnen (+)",
                "Schließt eine bereits offene Instanz auf dem Handy, damit sie direkt im virtuellen PC-Fenster erscheint.")
            {
                Checked = true
            };
            showSystemAppsSwitch = new ToggleSwitch(
                "System-Apps anzeigen",
                "Blendet zusätzlich vorinstallierte Android-System-Apps in der Liste ein.");
            showSystemAppsSwitch.CheckedChanged += delegate { RenderAppsList(); };

            appsStatusLabel = Theme.Hint("Klicke auf „Apps vom Gerät laden“, um installierte Apps anzuzeigen und einzeln im eigenen PC-Fenster zu starten.", 660);
            appsListFlow = new TileFlow();

            Panel appsPage = CreatePage(
                "Apps & Kamera",
                "Einzelne Android-Apps im eigenen virtuellen Fenster öffnen oder die Handy-Kamera spiegeln.",
                new Card(
                    "Zielgerät",
                    appsDeviceHintLabel,
                    appsDeviceFlow),
                new Card(
                    "Kamera spiegeln (Android 12+)",
                    Theme.FieldLabel("Kamera-Auswahl"),
                    Theme.Row(camBackButton, camFrontButton, camExternalButton),
                    Theme.FieldLabel("Bildrate"),
                    Theme.Row(camFpsAutoButton, camFps30Button, camFps60Button),
                    camMicSwitch,
                    Theme.Row(startCameraButton),
                    cameraErrorLabel),
                new Card(
                    "App im eigenen Fenster starten",
                    pinnedAppsLabel,
                    pinnedAppsFlow,
                    appToolbar,
                    appForceStopSwitch,
                    showSystemAppsSwitch,
                    appsStatusLabel,
                    appsListFlow));

            // --- Seite 2: Einstellungen ---
            // Card 1: Geraete-Profile & Presets
            profileSelectorFlow = new TileFlow();
            profileHintLabel = Theme.Hint("", 660);
            profileHintLabel.Margin = Theme.Pad(0, 4, 0, 8);
            resetProfileButton = new PillButton("Auf Standard zurücksetzen", ButtonKind.Danger, ResetSelectedDeviceProfile, true);
            resetProfileButton.Visible = false;

            PillButton presetStandardBtn = new PillButton("Preset: Standard", ButtonKind.Secondary, delegate { ApplyPreset("standard"); }, true);
            PillButton presetGamingBtn = new PillButton("Preset: Gaming (120 FPS)", ButtonKind.Secondary, delegate { ApplyPreset("gaming"); }, true);
            PillButton presetWifiBtn = new PillButton("Preset: WLAN sparsam", ButtonKind.Secondary, delegate { ApplyPreset("wifi"); }, true);

            // Card 2: Anzeige & Vollbild
            fullscreenSwitch = new ToggleSwitch(
                "Im Vollbild starten",
                "Öffnet die Spiegelung direkt im Vollbild. Umschalten jederzeit mit F11 oder Alt+F.");
            fullscreenSwitch.CheckedChanged += delegate { EditProfile(delegate(MirrorProfile p) { p.StartFullscreen = fullscreenSwitch.Checked; }); };

            modeLetterboxButton = new ChoicePill("Einpassen", delegate { EditProfile(delegate(MirrorProfile p) { p.Mode = DisplayMode.Letterbox; }); });
            modeCoverButton = new ChoicePill("Ausfüllen (Zoom)", delegate { EditProfile(delegate(MirrorProfile p) { p.Mode = DisplayMode.Cover; }); });
            modeStretchedButton = new ChoicePill("Strecken", delegate { EditProfile(delegate(MirrorProfile p) { p.Mode = DisplayMode.Stretched; }); });
            modeVirtualButton = new ChoicePill("Virtuelles Display", delegate { EditProfile(delegate(MirrorProfile p) { p.Mode = DisplayMode.VirtualDisplay; }); });
            modeDescriptionLabel = Theme.Hint("", 660);
            modeDescriptionLabel.Margin = Theme.Pad(0, 2, 0, 4);

            // Card 3: Qualitaet & Video
            sizeOrigButton = new ChoicePill("Original", delegate { EditProfile(delegate(MirrorProfile p) { p.MaxSize = 0; }); });
            size1920Button = new ChoicePill("1920p", delegate { EditProfile(delegate(MirrorProfile p) { p.MaxSize = 1920; }); });
            size1600Button = new ChoicePill("1600p", delegate { EditProfile(delegate(MirrorProfile p) { p.MaxSize = 1600; }); });
            size1280Button = new ChoicePill("1280p", delegate { EditProfile(delegate(MirrorProfile p) { p.MaxSize = 1280; }); });

            fpsAutoButton = new ChoicePill("Standard", delegate { EditProfile(delegate(MirrorProfile p) { p.MaxFps = 0; }); });
            fps60Button = new ChoicePill("60 FPS", delegate { EditProfile(delegate(MirrorProfile p) { p.MaxFps = 60; }); });
            fps90Button = new ChoicePill("90 FPS", delegate { EditProfile(delegate(MirrorProfile p) { p.MaxFps = 90; }); });
            fps120Button = new ChoicePill("120 FPS", delegate { EditProfile(delegate(MirrorProfile p) { p.MaxFps = 120; }); });

            bitAutoButton = new ChoicePill("Standard (8M)", delegate { EditProfile(delegate(MirrorProfile p) { p.BitrateMbps = 0; }); });
            bit4Button = new ChoicePill("4 Mbit/s", delegate { EditProfile(delegate(MirrorProfile p) { p.BitrateMbps = 4; }); });
            bit12Button = new ChoicePill("12 Mbit/s", delegate { EditProfile(delegate(MirrorProfile p) { p.BitrateMbps = 12; }); });
            bit16Button = new ChoicePill("16 Mbit/s", delegate { EditProfile(delegate(MirrorProfile p) { p.BitrateMbps = 16; }); });
            bit24Button = new ChoicePill("24 Mbit/s", delegate { EditProfile(delegate(MirrorProfile p) { p.BitrateMbps = 24; }); });

            codecH264Button = new ChoicePill("H.264 (Standard)", delegate { EditProfile(delegate(MirrorProfile p) { p.Codec = VideoCodec.H264; }); });
            codecH265Button = new ChoicePill("H.265 (HEVC)", delegate { EditProfile(delegate(MirrorProfile p) { p.Codec = VideoCodec.H265; }); });
            codecAv1Button = new ChoicePill("AV1", delegate { EditProfile(delegate(MirrorProfile p) { p.Codec = VideoCodec.Av1; }); });

            // Card 4: Audio & Komfort
            audioOutputButton = new ChoicePill("Ausgabe", delegate { EditProfile(delegate(MirrorProfile p) { p.Audio = AudioMode.Output; }); });
            audioDupButton = new ChoicePill("Duplizieren", delegate { EditProfile(delegate(MirrorProfile p) { p.Audio = AudioMode.Duplicate; }); });
            audioMicButton = new ChoicePill("Mikrofon", delegate { EditProfile(delegate(MirrorProfile p) { p.Audio = AudioMode.Mic; }); });
            audioOffButton = new ChoicePill("Aus", delegate { EditProfile(delegate(MirrorProfile p) { p.Audio = AudioMode.Off; }); });
            audioDescriptionLabel = Theme.Hint("", 660);
            audioDescriptionLabel.Margin = Theme.Pad(0, 0, 0, 12);

            turnScreenOffSwitch = new ToggleSwitch(
                "Handy-Display beim Spiegeln ausschalten",
                "Schaltet den Bildschirm des Android-Geräts aus (spart Akku & schont OLED; mit Alt+O umschaltbar).");
            turnScreenOffSwitch.CheckedChanged += delegate { EditProfile(delegate(MirrorProfile p) { p.TurnScreenOff = turnScreenOffSwitch.Checked; }); };

            stayAwakeSwitch = new ToggleSwitch(
                "Gerät wach halten",
                "Verhindert automatisches Sperren während das Gerät per USB verbunden ist (--stay-awake).");
            stayAwakeSwitch.CheckedChanged += delegate { EditProfile(delegate(MirrorProfile p) { p.StayAwake = stayAwakeSwitch.Checked; }); };

            alwaysOnTopSwitch = new ToggleSwitch(
                "Fenster immer im Vordergrund",
                "Hält das Spiegelungsfenster über anderen Fenstern (--always-on-top).");
            alwaysOnTopSwitch.CheckedChanged += delegate { EditProfile(delegate(MirrorProfile p) { p.AlwaysOnTop = alwaysOnTopSwitch.Checked; }); };

            borderlessSwitch = new ToggleSwitch(
                "Rahmenloses Fenster",
                "Blendet Titelleiste und Fensterrahmen aus (--window-borderless).");
            borderlessSwitch.CheckedChanged += delegate { EditProfile(delegate(MirrorProfile p) { p.Borderless = borderlessSwitch.Checked; }); };

            uhidKeyboardSwitch = new ToggleSwitch(
                "Physische Tastatur (UHID)",
                "Simuliert eine echte USB-Tastatur für korrektes deutsches Tastaturlayout und Umlaute (--keyboard=uhid).");
            uhidKeyboardSwitch.CheckedChanged += delegate { EditProfile(delegate(MirrorProfile p) { p.UhidKeyboard = uhidKeyboardSwitch.Checked; }); };

            // Card 5: System-Tray & Automatik
            minimizeToTraySwitch = new ToggleSwitch(
                "Beim Schließen ins System-Tray minimieren",
                "Klick auf X versteckt YFMirror im Infobereich statt die App zu beenden. Komplett beenden über das Tray-Menü.");
            minimizeToTraySwitch.CheckedChanged += delegate
            {
                if (updatingSettingsUi) return;
                settings.MinimizeToTray = minimizeToTraySwitch.Checked;
                settings.Save();
            };

            startMinimizedSwitch = new ToggleSwitch(
                "Minimiert im System-Tray starten",
                "Startet YFMirror lautlos im Hintergrund im Infobereich (ideal zusammen mit Auto-Spiegeln).");
            startMinimizedSwitch.CheckedChanged += delegate
            {
                if (updatingSettingsUi) return;
                settings.StartMinimized = startMinimizedSwitch.Checked;
                settings.Save();
            };

            autoStartWindowsSwitch = new ToggleSwitch(
                "Mit Windows starten",
                "Startet YFMirror automatisch bei der Windows-Anmeldung minimiert im System-Tray.");
            autoStartWindowsSwitch.CheckedChanged += delegate
            {
                if (updatingSettingsUi) return;
                if (!AppSettings.SetWindowsAutoStart(autoStartWindowsSwitch.Checked))
                {
                    updatingSettingsUi = true;
                    autoStartWindowsSwitch.Checked = AppSettings.IsWindowsAutoStartEnabled();
                    updatingSettingsUi = false;
                }
            };

            autoMirrorUsbSwitch = new ToggleSwitch(
                "USB-Geräte automatisch spiegeln",
                "Startet die Spiegelung automatisch mit dem passenden Profil, sobald ein autorisiertes Android-Gerät per USB angesteckt wird.");
            autoMirrorUsbSwitch.CheckedChanged += delegate
            {
                if (updatingSettingsUi) return;
                settings.AutoMirrorUsb = autoMirrorUsbSwitch.Checked;
                settings.Save();
                RebuildTrayMenu();
                RefreshSettingsUi();
            };

            Panel settingsPage = CreatePage(
                "Einstellungen",
                "Geräte-Profile, Videoqualität, Audio, Komfort-Optionen und System-Tray-Verhalten.",
                new Card(
                    "Geräte-Profil & Schnell-Presets",
                    Theme.Hint("Wähle „Standard“ für alle Geräte oder ein einzelnes Gerät für eigene Einstellungen (z. B. Handy im Fenster, Tablet im Vollbild).", 660),
                    profileSelectorFlow,
                    profileHintLabel,
                    Theme.Row(presetStandardBtn, presetGamingBtn, presetWifiBtn, resetProfileButton)),
                new Card(
                    "Anzeige & Vollbild",
                    fullscreenSwitch,
                    Theme.FieldLabel("Anzeigemodus (gegen schwarze Balken)"),
                    Theme.Row(modeCoverButton, modeLetterboxButton, modeStretchedButton, modeVirtualButton),
                    modeDescriptionLabel),
                new Card(
                    "Qualität & Video",
                    Theme.FieldLabel("Maximale Auflösung"),
                    Theme.Row(sizeOrigButton, size1920Button, size1600Button, size1280Button),
                    Theme.FieldLabel("Bildrate (FPS-Limit)"),
                    Theme.Row(fpsAutoButton, fps60Button, fps90Button, fps120Button),
                    Theme.FieldLabel("Video-Bitrate"),
                    Theme.Row(bitAutoButton, bit4Button, bit12Button, bit16Button, bit24Button),
                    Theme.FieldLabel("Video-Codec"),
                    Theme.Row(codecH264Button, codecH265Button, codecAv1Button)),
                new Card(
                    "Audio & Komfort",
                    Theme.FieldLabel("Audio-Weiterleitung"),
                    Theme.Row(audioOutputButton, audioDupButton, audioMicButton, audioOffButton),
                    audioDescriptionLabel,
                    turnScreenOffSwitch,
                    stayAwakeSwitch,
                    alwaysOnTopSwitch,
                    borderlessSwitch,
                    uhidKeyboardSwitch),
                new Card(
                    "System-Tray & Automatik",
                    minimizeToTraySwitch,
                    startMinimizedSwitch,
                    autoStartWindowsSwitch,
                    autoMirrorUsbSwitch),
                new Card(
                    "Tastenkürzel im Spiegelungsfenster",
                    Theme.Hint(
                        "F11  oder  Alt + F  –  Vollbild umschalten\r\n" +
                        "Strg + Mausrad  oder  Alt + + / -  –  Live zoomen (100 % bis 400 %)\r\n" +
                        "Alt + 0  –  Zoom zurücksetzen (100 %)\r\n" +
                        "Alt + A  –  Anzeigemodus wechseln (Einpassen → Ausfüllen → Strecken)\r\n" +
                        "Alt + O  /  Alt + Shift + O  –  Handy-Display aus / wieder an",
                        660)));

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
                660);
            updatePageProgress = new AccentProgressBar { Visible = false };

            downloadUpdateButton = new PillButton("Jetzt aktualisieren", ButtonKind.Primary, InstallUpdateAsync);
            downloadUpdateButton.Visible = false;
            openReleaseBrowserButton = new PillButton("Im Browser öffnen", ButtonKind.Secondary, OpenLatestRelease);
            openReleaseBrowserButton.Visible = false;
            checkUpdatesButton = new PillButton("Jetzt prüfen", ButtonKind.Secondary, CheckUpdatesAsync);
            PillButton githubButton = new PillButton("GitHub Releases", ButtonKind.Secondary, OpenReleasesOverview);

            Panel updatesPage = CreatePage(
                "Updates",
                "Versionsstand, automatischer In-App-Updater und GitHub-Releases.",
                new Card(
                    "YFMirror-Version",
                    updateStatusLabel,
                    updateDetailLabel,
                    updatePageProgress,
                    Theme.Row(downloadUpdateButton, openReleaseBrowserButton, checkUpdatesButton, githubButton)),
                new Card(
                    "Über YFMirror",
                    Theme.Hint(
                        "YFMirror basiert auf scrcpy (Apache-2.0) mit eigener YF-Oberfläche im Stil von YFRemote, Geräte-Profilen, System-Tray-Modus und schwarzem Display-Padding.",
                        660)));

            // --- Content + Navigation zusammenbauen ---
            Panel content = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Background };
            devicesNavButton = AddPage(content, DevicesPageId, "Geräte", "\uE8EA", devicesPage);
            appsNavButton = AddPage(content, AppsPageId, "Apps & Kamera", "\uE71D", appsPage);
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
                appsNavButton,
                settingsNavButton,
                updatesNavButton,
                spacer,
                sidebarStatusLabel,
                sidebarCountLabel,
                sidebarHint);
            navigation.RowStyles[5] = new RowStyle(SizeType.Percent, 100f);

            Panel sidebar = new Panel
            {
                Dock = DockStyle.Left,
                Width = Theme.Px(228),
                BackColor = Theme.Inset
            };
            sidebar.Controls.Add(navigation);

            Controls.Add(content);
            Controls.Add(sidebar);

            pollTimer = new System.Windows.Forms.Timer { Interval = 2000 };
            pollTimer.Tick += delegate { PollDevicesAsync(); };

            autoUpdateTimer = new System.Windows.Forms.Timer { Interval = 6 * 60 * 60 * 1000 };
            autoUpdateTimer.Tick += delegate { CheckUpdatesAsync(); };

            RefreshProfileSelector();
            RefreshSettingsUi();
            RefreshRecentWifiUi();
            RefreshAppsDeviceSelector();
            RefreshCameraUi();
            RefreshPinnedAppsUi();
            RebuildTrayMenu();
            ShowPage(DevicesPageId);
            ActiveControl = devicesNavButton;

            if (startHidden)
            {
                WindowState = FormWindowState.Minimized;
                ShowInTaskbar = false;
            }

            Shown += delegate
            {
                PollDevicesAsync();
                pollTimer.Start();
                CheckUpdatesAsync();
                autoUpdateTimer.Start();
                if (startHidden)
                {
                    Hide();
                }
            };
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            Theme.FitToWorkingArea(this);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!exiting && e.CloseReason == CloseReason.UserClosing && settings.MinimizeToTray)
            {
                e.Cancel = true;
                ShowInTaskbar = false;
                Hide();
                if (!trayTipShown)
                {
                    trayTipShown = true;
                    try
                    {
                        trayIcon.ShowBalloonTip(
                            2500,
                            "YFMirror läuft im Hintergrund",
                            "Klicke auf das Symbol im Infobereich zum Öffnen oder Beenden.",
                            ToolTipIcon.Info);
                    }
                    catch
                    {
                    }
                }
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (pollTimer != null) pollTimer.Dispose();
                if (autoUpdateTimer != null) autoUpdateTimer.Dispose();
                if (trayIcon != null)
                {
                    trayIcon.Visible = false;
                    trayIcon.Dispose();
                }
                if (trayMenu != null) trayMenu.Dispose();
            }
            base.Dispose(disposing);
        }

        private void RestoreFromTray()
        {
            ShowInTaskbar = true;
            Show();
            if (WindowState == FormWindowState.Minimized)
            {
                WindowState = FormWindowState.Normal;
            }
            Activate();
        }

        private void ExitApp()
        {
            exiting = true;
            Close();
        }

        private void RebuildTrayMenu()
        {
            trayMenu.Items.Clear();

            ToolStripMenuItem openItem = new ToolStripMenuItem("YFMirror öffnen", null, delegate { RestoreFromTray(); });
            openItem.Font = new Font(trayMenu.Font, FontStyle.Bold);
            trayMenu.Items.Add(openItem);
            trayMenu.Items.Add(new ToolStripSeparator());

            int readyCount = 0;
            foreach (AdbDevice device in lastDevices)
            {
                if (!device.IsReady) continue;
                readyCount++;
                AdbDevice captured = device;
                string label = captured.DisplayName + " (" + captured.ConnectionLabel + ")";
                trayMenu.Items.Add(new ToolStripMenuItem(label, null, delegate { StartMirror(captured); }));
            }
            foreach (MirrorSession session in sessions)
            {
                MirrorSession running = session;
                ToolStripMenuItem sessionItem = new ToolStripMenuItem("● " + running.Label);
                sessionItem.DropDownItems.Add(new ToolStripMenuItem("Fokussieren", null, delegate { running.Focus(); }));
                sessionItem.DropDownItems.Add(new ToolStripMenuItem("Beenden", null, delegate { running.Stop(); }));
                trayMenu.Items.Add(sessionItem);
            }
            if (readyCount == 0)
            {
                ToolStripMenuItem noneItem = new ToolStripMenuItem("Kein Gerät bereit") { Enabled = false };
                trayMenu.Items.Add(noneItem);
            }
            else if (settings.PinnedApps.Count > 0)
            {
                AdbDevice targetDev = GetSelectedOrFirstReadyDevice();
                if (targetDev != null)
                {
                    ToolStripMenuItem appsRoot = new ToolStripMenuItem("Apps starten (" + targetDev.DisplayName + ")");
                    foreach (DeviceAppEntry app in settings.PinnedApps)
                    {
                        DeviceAppEntry capturedApp = app;
                        AdbDevice capturedDev = targetDev;
                        appsRoot.DropDownItems.Add(new ToolStripMenuItem(capturedApp.Name, null, delegate
                        {
                            LaunchAppOnDevice(capturedDev, capturedApp);
                        }));
                    }
                    trayMenu.Items.Add(appsRoot);
                }
            }

            trayMenu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem autoUsbItem = new ToolStripMenuItem("Auto-Spiegeln (USB)")
            {
                Checked = settings.AutoMirrorUsb
            };
            autoUsbItem.Click += delegate
            {
                settings.AutoMirrorUsb = !settings.AutoMirrorUsb;
                settings.Save();
                RefreshSettingsUi();
                RebuildTrayMenu();
            };
            trayMenu.Items.Add(autoUsbItem);

            trayMenu.Items.Add(new ToolStripMenuItem("Einstellungen", null, delegate
            {
                RestoreFromTray();
                ShowPage(SettingsPageId);
            }));

            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add(new ToolStripMenuItem("Beenden", null, delegate { ExitApp(); }));

            string tip = readyCount == 0
                ? "YFMirror – Kein Gerät bereit"
                : readyCount == 1 ? "YFMirror – 1 Gerät bereit" : "YFMirror – " + readyCount + " Geräte bereit";
            if (sessions.Count > 0) tip += ", " + sessions.Count + " aktiv";
            trayIcon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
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
            Label subtitleLabel = Theme.Hint(subtitle, 660);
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
                lastDevices = new List<AdbDevice>();
                sidebarStatusLabel.Text = "●  ADB nicht gefunden";
                sidebarStatusLabel.ForeColor = Theme.Danger;
                sidebarCountLabel.Text = "Keine Abfrage möglich";
                devicesNavButton.SetBadge(null, Theme.Success);

                devicesEmptyLabel.Text = adbError;
                devicesEmptyLabel.ForeColor = Theme.Danger;
                devicesEmptyLabel.Visible = true;
                ReplaceTiles(lastDevices);
                RebuildTrayMenu();
                shownDevicesKey = "__error__";
                return;
            }

            // Bekannte Namen fuer Geraete-Profile aktuell halten
            foreach (AdbDevice d in devices)
            {
                if (!string.IsNullOrEmpty(d.DisplayName))
                {
                    settings.DeviceNames[d.Serial] = d.DisplayName;
                }
            }

            // Auto-Spiegeln fuer neu angesteckte bereite USB-Geraete
            HashSet<string> currentReadyUsb = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<AdbDevice> newlyAttachedUsb = new List<AdbDevice>();
            foreach (AdbDevice d in devices)
            {
                if (d.IsReady && !d.IsWireless)
                {
                    currentReadyUsb.Add(d.Serial);
                    if (hasInitialDevicePoll && !knownReadyUsb.Contains(d.Serial))
                    {
                        newlyAttachedUsb.Add(d);
                    }
                }
            }
            knownReadyUsb.Clear();
            foreach (string s in currentReadyUsb) knownReadyUsb.Add(s);
            hasInitialDevicePoll = true;

            lastDevices = devices;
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
            foreach (AdbDevice d in devices)
            {
                keys.Add(d.Key + "|" + (settings.HasDeviceProfile(d.Serial) ? "1" : "0"));
            }
            string newKey = string.Join("\n", keys.ToArray());

            if (newKey != shownDevicesKey)
            {
                ReplaceTiles(devices);
                shownDevicesKey = newKey;
                RefreshProfileSelector();
                RefreshAppsDeviceSelector();
                RefreshPinnedAppsUi();
                RebuildTrayMenu();
            }

            if (settings.AutoMirrorUsb && newlyAttachedUsb.Count > 0)
            {
                foreach (AdbDevice d in newlyAttachedUsb)
                {
                    StartMirror(d);
                }
            }
        }

        private void ReplaceTiles(List<AdbDevice> devices)
        {
            deviceTiles.SuspendLayout();
            try
            {
                List<Control> oldControls = new List<Control>();
                foreach (Control c in deviceTiles.Controls) oldControls.Add(c);
                deviceTiles.Controls.Clear();
                foreach (Control c in oldControls) c.Dispose();

                foreach (AdbDevice device in devices)
                {
                    AdbDevice captured = device;
                    bool custom = settings.HasDeviceProfile(captured.Serial);
                    bool active = false;
                    bool mirroring = false;
                    foreach (MirrorSession session in sessions)
                    {
                        if (!string.Equals(session.Serial, captured.Serial, StringComparison.OrdinalIgnoreCase)) continue;
                        active = true;
                        if (session.Kind == SessionKind.Mirror) mirroring = true;
                    }
                    Action stop = null;
                    if (active) stop = delegate { StopSessions(captured.Serial); };
                    DeviceTile tile = new DeviceTile(
                        captured,
                        custom,
                        delegate { StartMirror(captured); },
                        delegate { OpenProfileSettingsFor(captured.Serial, captured.DisplayName); },
                        delegate
                        {
                            if (captured.IsWireless) DisconnectWifiDeviceAsync(captured);
                            else SwitchDeviceToWifiAsync(captured);
                        },
                        stop,
                        mirroring);
                    deviceTiles.Controls.Add(tile);
                }

                deviceTiles.Visible = devices.Count > 0;
            }
            finally
            {
                deviceTiles.ResumeLayout(true);
            }
            if (deviceTiles.Parent != null)
            {
                deviceTiles.Parent.PerformLayout();
                if (deviceTiles.Parent.Parent != null)
                {
                    deviceTiles.Parent.Parent.PerformLayout();
                }
            }
        }

        private void OpenProfileSettingsFor(string serial, string displayName)
        {
            if (!string.IsNullOrEmpty(displayName))
            {
                settings.DeviceNames[serial] = displayName;
            }
            selectedProfileSerial = serial;
            RefreshProfileSelector();
            RefreshSettingsUi();
            ShowPage(SettingsPageId);
        }

        private string FriendlyNameForSerial(string serial)
        {
            string name;
            if (settings.DeviceNames.TryGetValue(serial, out name) && !string.IsNullOrEmpty(name))
            {
                return name;
            }
            foreach (AdbDevice d in lastDevices)
            {
                if (string.Equals(d.Serial, serial, StringComparison.OrdinalIgnoreCase))
                {
                    return d.DisplayName;
                }
            }
            return serial;
        }

        private void RefreshProfileSelector()
        {
            profileSelectorFlow.SuspendLayout();
            List<Control> old = new List<Control>();
            foreach (Control c in profileSelectorFlow.Controls) old.Add(c);
            profileSelectorFlow.Controls.Clear();
            foreach (Control c in old) c.Dispose();

            ChoicePill defaultPill = new ChoicePill("Standard (alle Geräte)", delegate
            {
                selectedProfileSerial = null;
                RefreshProfileSelector();
                RefreshSettingsUi();
            })
            {
                Selected = (selectedProfileSerial == null)
            };
            profileSelectorFlow.Controls.Add(defaultPill);

            // Alle verbundenen + gespeicherten Geraete sammeln
            List<string> serials = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (AdbDevice d in lastDevices)
            {
                if (seen.Add(d.Serial)) serials.Add(d.Serial);
            }
            foreach (string savedSerial in settings.DeviceProfiles.Keys)
            {
                if (seen.Add(savedSerial)) serials.Add(savedSerial);
            }
            if (selectedProfileSerial != null && seen.Add(selectedProfileSerial))
            {
                serials.Add(selectedProfileSerial);
            }

            foreach (string serial in serials)
            {
                string captured = serial;
                string label = FriendlyNameForSerial(captured);
                if (settings.HasDeviceProfile(captured))
                {
                    label += " •";
                }
                ChoicePill pill = new ChoicePill(label, delegate
                {
                    selectedProfileSerial = captured;
                    RefreshProfileSelector();
                    RefreshSettingsUi();
                })
                {
                    Selected = string.Equals(selectedProfileSerial, captured, StringComparison.OrdinalIgnoreCase)
                };
                profileSelectorFlow.Controls.Add(pill);
            }

            profileSelectorFlow.ResumeLayout(true);
            if (profileSelectorFlow.Parent != null)
            {
                profileSelectorFlow.Parent.PerformLayout();
            }
        }

        private MirrorProfile GetEditingProfileForRead()
        {
            return settings.GetEffectiveProfile(selectedProfileSerial);
        }

        private void EditProfile(Action<MirrorProfile> mutator)
        {
            if (updatingSettingsUi) return;
            bool wasCustom = settings.HasDeviceProfile(selectedProfileSerial);
            MirrorProfile target = selectedProfileSerial == null
                ? settings.DefaultProfile
                : settings.GetOrCreateDeviceProfile(selectedProfileSerial, FriendlyNameForSerial(selectedProfileSerial));
            mutator(target);
            settings.Save();
            if (selectedProfileSerial != null && !wasCustom)
            {
                RefreshProfileSelector();
                shownDevicesKey = "";
                ReplaceTiles(lastDevices);
            }
            RefreshSettingsUi();
        }

        private void ApplyPreset(string preset)
        {
            EditProfile(delegate(MirrorProfile p) { p.ApplyPreset(preset); });
        }

        private void ResetSelectedDeviceProfile()
        {
            if (selectedProfileSerial == null) return;
            settings.RemoveDeviceProfile(selectedProfileSerial);
            settings.Save();
            RefreshProfileSelector();
            RefreshSettingsUi();
            shownDevicesKey = "";
            ReplaceTiles(lastDevices);
        }

        private void RefreshSettingsUi()
        {
            updatingSettingsUi = true;
            try
            {
                MirrorProfile p = GetEditingProfileForRead();

                if (selectedProfileSerial == null)
                {
                    profileHintLabel.Text = "Standardprofil – gilt für alle Geräte ohne eigenes Profil. Aktuell: " + p.SummaryText();
                    resetProfileButton.Visible = false;
                }
                else
                {
                    string name = FriendlyNameForSerial(selectedProfileSerial);
                    bool custom = settings.HasDeviceProfile(selectedProfileSerial);
                    profileHintLabel.Text = custom
                        ? "Eigenes Profil für " + name + " (" + selectedProfileSerial + ") – überschreibt die Standardwerte."
                        : name + " nutzt derzeit noch das Standardprofil. Sobald du unten etwas änderst, wird ein eigenes Profil gespeichert.";
                    resetProfileButton.Visible = custom;
                }

                // Anzeige & Vollbild
                fullscreenSwitch.Checked = p.StartFullscreen;
                modeLetterboxButton.Selected = p.Mode == DisplayMode.Letterbox;
                modeCoverButton.Selected = p.Mode == DisplayMode.Cover;
                modeStretchedButton.Selected = p.Mode == DisplayMode.Stretched;
                modeVirtualButton.Selected = p.Mode == DisplayMode.VirtualDisplay;
                modeDescriptionLabel.Text = p.ModeDescription();

                // Video
                sizeOrigButton.Selected = p.MaxSize == 0;
                size1920Button.Selected = p.MaxSize == 1920;
                size1600Button.Selected = p.MaxSize == 1600;
                size1280Button.Selected = p.MaxSize == 1280;

                fpsAutoButton.Selected = p.MaxFps == 0;
                fps60Button.Selected = p.MaxFps == 60;
                fps90Button.Selected = p.MaxFps == 90;
                fps120Button.Selected = p.MaxFps == 120;

                bitAutoButton.Selected = p.BitrateMbps == 0;
                bit4Button.Selected = p.BitrateMbps == 4;
                bit12Button.Selected = p.BitrateMbps == 12;
                bit16Button.Selected = p.BitrateMbps == 16;
                bit24Button.Selected = p.BitrateMbps == 24;

                codecH264Button.Selected = p.Codec == VideoCodec.H264;
                codecH265Button.Selected = p.Codec == VideoCodec.H265;
                codecAv1Button.Selected = p.Codec == VideoCodec.Av1;

                // Audio & Komfort
                audioOutputButton.Selected = p.Audio == AudioMode.Output;
                audioDupButton.Selected = p.Audio == AudioMode.Duplicate;
                audioMicButton.Selected = p.Audio == AudioMode.Mic;
                audioOffButton.Selected = p.Audio == AudioMode.Off;
                audioDescriptionLabel.Text = p.AudioDescription();

                turnScreenOffSwitch.Checked = p.TurnScreenOff;
                stayAwakeSwitch.Checked = p.StayAwake;
                alwaysOnTopSwitch.Checked = p.AlwaysOnTop;
                borderlessSwitch.Checked = p.Borderless;
                uhidKeyboardSwitch.Checked = p.UhidKeyboard;

                // Tray & Automatik
                minimizeToTraySwitch.Checked = settings.MinimizeToTray;
                startMinimizedSwitch.Checked = settings.StartMinimized;
                autoStartWindowsSwitch.Checked = AppSettings.IsWindowsAutoStartEnabled();
                autoMirrorUsbSwitch.Checked = settings.AutoMirrorUsb;

                // Zusammenfassung auf Geraete-Seite
                string summary = "Standard: " + settings.DefaultProfile.SummaryText();
                if (settings.AutoMirrorUsb) summary += " · Auto-USB an";
                activeModeSummaryLabel.Text = summary;
            }
            finally
            {
                updatingSettingsUi = false;
            }
        }

        // Startet scrcpy oder holt das Fenster nach vorne, wenn genau das schon laeuft.
        private void StartSession(MirrorSession session, string args)
        {
            foreach (MirrorSession running in sessions)
            {
                if (running.Key == session.Key && !running.StopRequested)
                {
                    running.Focus();
                    return;
                }
            }
            session.Start(ToolPath("scrcpy"), args, AppDir, delegate(MirrorSession ended, int exitCode)
            {
                SafeUiInvoke(delegate { OnSessionExited(ended, exitCode); });
            });
            sessions.Add(session);
            // Verzoegert: Der Aufruf kommt oft aus dem Klick auf eine Kachel, die hier ersetzt wird.
            SafeUiInvoke(RefreshSessionUi);
        }

        private void StopSessions(string serial)
        {
            foreach (MirrorSession session in sessions)
            {
                if (string.Equals(session.Serial, serial, StringComparison.OrdinalIgnoreCase)) session.Stop();
            }
        }

        private void RefreshSessionUi()
        {
            ReplaceTiles(lastDevices);
            RebuildTrayMenu();
        }

        private void OnSessionExited(MirrorSession session, int exitCode)
        {
            sessions.Remove(session);
            RefreshSessionUi();
            if (exitCode == 0 || session.StopRequested) return;

            string message = session.Label + ": " + MirrorSession.DescribeFailure(exitCode, session.GetErrorLines());
            Label target = session.Kind == SessionKind.App ? appsStatusLabel
                : session.Kind == SessionKind.Camera ? cameraErrorLabel : actionErrorLabel;
            target.Text = message;
            target.ForeColor = Theme.Danger;
            target.Visible = true;

            // Im Tray oder auf einer anderen Seite (Visible ist dann false) waere die Meldung nicht zu sehen.
            if (WindowState == FormWindowState.Minimized || !target.Visible)
            {
                trayIcon.ShowBalloonTip(5000, "YFMirror", message, ToolTipIcon.Error);
            }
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
                MirrorProfile profile = settings.GetEffectiveProfile(device.Serial);
                string args = profile.BuildScrcpyArgs(device);
                StartSession(new MirrorSession(device.Serial, SessionKind.Mirror, "", device.DisplayName), args);
            }
            catch (Exception ex)
            {
                actionErrorLabel.Text = "scrcpy.exe konnte nicht gestartet werden: " + ex.Message;
                actionErrorLabel.Visible = true;
            }
        }

        private static Panel CreatePillInput(string placeholder, out TextBox box, Func<bool> getPlaceholder, Action<bool> setPlaceholder, Action onEnter)
        {
            TextBox tb = new TextBox
            {
                Font = new Font("Segoe UI", 10.5f),
                BackColor = Theme.Raised,
                ForeColor = Theme.Muted,
                BorderStyle = BorderStyle.None,
                Text = placeholder,
                Dock = DockStyle.Fill
            };
            Panel field = new Panel
            {
                BackColor = Theme.Card,
                Padding = Theme.Pad(14, 8, 14, 6),
                Height = Theme.Px(40),
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Margin = Theme.Pad(0, 0, 10, 0),
                Cursor = Cursors.IBeam
            };
            field.Controls.Add(tb);
            field.Click += delegate { tb.Focus(); };
            field.Resize += delegate { field.Invalidate(); };
            field.Paint += delegate(object sender, PaintEventArgs pe)
            {
                pe.Graphics.Clear(Theme.Card);
                pe.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                RectangleF rect = new RectangleF(0.5f, 0.5f, field.Width - 1.5f, field.Height - 1.5f);
                using (GraphicsPath path = Theme.RoundedRectangle(rect, rect.Height / 2f))
                using (SolidBrush fill = new SolidBrush(Theme.Raised))
                using (Pen border = new Pen(tb.Focused ? Theme.Accent : Theme.Line))
                {
                    pe.Graphics.FillPath(fill, path);
                    pe.Graphics.DrawPath(border, path);
                }
            };
            tb.GotFocus += delegate
            {
                if (getPlaceholder())
                {
                    setPlaceholder(false);
                    tb.Text = "";
                    tb.ForeColor = Theme.Text;
                }
                field.Invalidate();
            };
            tb.LostFocus += delegate
            {
                if (string.IsNullOrEmpty(tb.Text.Trim()))
                {
                    setPlaceholder(true);
                    tb.Text = placeholder;
                    tb.ForeColor = Theme.Muted;
                }
                field.Invalidate();
            };
            tb.KeyDown += delegate(object sender, KeyEventArgs ke)
            {
                if (ke.KeyCode == Keys.Enter && onEnter != null)
                {
                    ke.SuppressKeyPress = true;
                    onEnter();
                }
            };
            box = tb;
            return field;
        }

        private void ConnectWifiAsync()
        {
            string address = placeholderActive ? "" : wifiAddressBox.Text.Trim();
            ConnectWifiAddressAsync(address, null);
        }

        private void ConnectWifiAddressAsync(string address, string friendlyName)
        {
            if (connectingWifi) return;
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
                        settings.AddRecentWifi(address, friendlyName);
                        settings.Save();
                        RefreshRecentWifiUi();
                        PollDevicesAsync();
                    }
                });
            });
        }

        private void SwitchDeviceToWifiAsync(AdbDevice device)
        {
            if (switchingWifi || !device.IsReady) return;
            switchingWifi = true;
            wifiStatusLabel.Text = "Stelle " + device.DisplayName + " auf WLAN um (IP ermitteln & Port 5555 aktivieren)...";
            wifiStatusLabel.ForeColor = Theme.Muted;
            wifiStatusLabel.Visible = true;

            ThreadPool.QueueUserWorkItem(delegate
            {
                string ip = null;
                string connectOut = null;
                string err = null;
                bool ok = false;
                try
                {
                    string routeOut = RunProcessCapture(ToolPath("adb"), "-s \"" + device.Serial + "\" shell ip route");
                    ip = AdbHelpers.ParseWifiIp(routeOut);
                    if (string.IsNullOrEmpty(ip))
                    {
                        string addrOut = RunProcessCapture(ToolPath("adb"), "-s \"" + device.Serial + "\" shell ip -f inet addr show wlan0");
                        ip = AdbHelpers.ParseWifiIp(addrOut);
                    }
                    if (string.IsNullOrEmpty(ip))
                    {
                        err = "Konnte keine WLAN-IP auf " + device.DisplayName + " finden. Ist das Gerät im selben WLAN?";
                    }
                    else
                    {
                        RunProcessCapture(ToolPath("adb"), "-s \"" + device.Serial + "\" tcpip 5555");
                        Thread.Sleep(1200);
                        string target = ip + ":5555";
                        connectOut = RunProcessCapture(ToolPath("adb"), "connect \"" + target + "\"").Trim();
                        ok = connectOut.IndexOf("connected to", StringComparison.OrdinalIgnoreCase) >= 0;
                        if (!ok)
                        {
                            // Ein zweiter kurzer Versuch, falls adbd auf dem Handy etwas laenger brauchte
                            Thread.Sleep(1000);
                            connectOut = RunProcessCapture(ToolPath("adb"), "connect \"" + target + "\"").Trim();
                            ok = connectOut.IndexOf("connected to", StringComparison.OrdinalIgnoreCase) >= 0;
                        }
                    }
                }
                catch (Exception ex)
                {
                    err = "WLAN-Wechsel fehlgeschlagen: " + ex.Message;
                }

                SafeUiInvoke(delegate
                {
                    switchingWifi = false;
                    if (ok && !string.IsNullOrEmpty(ip))
                    {
                        string addr = ip + ":5555";
                        wifiStatusLabel.Text = "Verbunden mit " + addr + " (" + device.DisplayName + ") – USB-Kabel kann jetzt abgezogen werden.";
                        wifiStatusLabel.ForeColor = Theme.Success;
                        wifiStatusLabel.Visible = true;
                        settings.AddRecentWifi(addr, device.DisplayName);
                        settings.Save();
                        RefreshRecentWifiUi();
                        PollDevicesAsync();
                    }
                    else
                    {
                        wifiStatusLabel.Text = !string.IsNullOrEmpty(err) ? err : (string.IsNullOrEmpty(connectOut) ? "WLAN-Verbindung fehlgeschlagen." : connectOut);
                        wifiStatusLabel.ForeColor = Theme.Danger;
                        wifiStatusLabel.Visible = true;
                    }
                });
            });
        }

        private void DisconnectWifiDeviceAsync(AdbDevice device)
        {
            wifiStatusLabel.Text = "Trenne " + device.Serial + "...";
            wifiStatusLabel.ForeColor = Theme.Muted;
            wifiStatusLabel.Visible = true;

            ThreadPool.QueueUserWorkItem(delegate
            {
                string outText;
                try
                {
                    outText = RunProcessCapture(ToolPath("adb"), "disconnect \"" + device.Serial + "\"").Trim();
                }
                catch (Exception ex)
                {
                    outText = "Trennen fehlgeschlagen: " + ex.Message;
                }

                SafeUiInvoke(delegate
                {
                    wifiStatusLabel.Text = string.IsNullOrEmpty(outText) ? "WLAN-Verbindung getrennt." : outText;
                    wifiStatusLabel.ForeColor = Theme.Muted;
                    wifiStatusLabel.Visible = true;
                    PollDevicesAsync();
                });
            });
        }

        private void PairWifiAsync()
        {
            if (pairingWifi) return;
            string addr = pairAddrPlaceholderActive ? "" : pairAddressBox.Text.Trim();
            string code = pairCodePlaceholderActive ? "" : pairCodeBox.Text.Trim();
            if (string.IsNullOrEmpty(addr) || string.IsNullOrEmpty(code))
            {
                pairStatusLabel.Text = "Bitte Pairing-Adresse (IP:Port) und 6-stelligen Code eingeben.";
                pairStatusLabel.ForeColor = Theme.Warning;
                pairStatusLabel.Visible = true;
                return;
            }

            pairingWifi = true;
            pairButton.Enabled = false;
            pairButton.Text = "Koppelt...";
            pairStatusLabel.Text = "Kopple mit " + addr + "...";
            pairStatusLabel.ForeColor = Theme.Muted;
            pairStatusLabel.Visible = true;

            ThreadPool.QueueUserWorkItem(delegate
            {
                string resultText;
                bool ok = false;
                try
                {
                    resultText = RunProcessCapture(ToolPath("adb"), "pair \"" + addr + "\" \"" + code + "\"").Trim();
                    ok = resultText.IndexOf("Successfully paired", StringComparison.OrdinalIgnoreCase) >= 0;
                }
                catch (Exception ex)
                {
                    resultText = "Pairing fehlgeschlagen: " + ex.Message;
                }

                SafeUiInvoke(delegate
                {
                    pairingWifi = false;
                    pairButton.Enabled = true;
                    pairButton.Text = "Koppeln";
                    pairStatusLabel.Text = ok
                        ? resultText + " – jetzt oben mit dem normalen WLAN-Debugging-Port verbinden oder Netzwerk scannen."
                        : (string.IsNullOrEmpty(resultText) ? "Keine Antwort von ADB." : resultText);
                    pairStatusLabel.ForeColor = ok ? Theme.Success : Theme.Danger;
                    pairStatusLabel.Visible = true;
                    if (ok)
                    {
                        PollDevicesAsync();
                    }
                });
            });
        }

        private void ScanMdnsAsync()
        {
            if (scanningMdns) return;
            scanningMdns = true;
            scanMdnsButton.Enabled = false;
            scanMdnsButton.Text = "Scannt...";
            wifiStatusLabel.Text = "Suche WLAN-Debugging-Geräte per mDNS...";
            wifiStatusLabel.ForeColor = Theme.Muted;
            wifiStatusLabel.Visible = true;

            ThreadPool.QueueUserWorkItem(delegate
            {
                List<MdnsEntry> found = new List<MdnsEntry>();
                string err = null;
                try
                {
                    string output = RunProcessCapture(ToolPath("adb"), "mdns services");
                    found = AdbHelpers.ParseMdnsServices(output);
                }
                catch (Exception ex)
                {
                    err = "mDNS-Scan fehlgeschlagen: " + ex.Message;
                }

                SafeUiInvoke(delegate
                {
                    scanningMdns = false;
                    scanMdnsButton.Enabled = true;
                    scanMdnsButton.Text = "Netzwerk scannen (mDNS)";

                    mdnsResultsFlow.SuspendLayout();
                    List<Control> old = new List<Control>();
                    foreach (Control c in mdnsResultsFlow.Controls) old.Add(c);
                    mdnsResultsFlow.Controls.Clear();
                    foreach (Control c in old) c.Dispose();

                    if (err != null)
                    {
                        wifiStatusLabel.Text = err;
                        wifiStatusLabel.ForeColor = Theme.Danger;
                        mdnsResultsFlow.Visible = false;
                    }
                    else if (found.Count == 0)
                    {
                        wifiStatusLabel.Text = "Keine WLAN-Debugging-Dienste per mDNS gefunden. Stelle sicher, dass WLAN-Debugging am Handy aktiv ist.";
                        wifiStatusLabel.ForeColor = Theme.Muted;
                        mdnsResultsFlow.Visible = false;
                    }
                    else
                    {
                        wifiStatusLabel.Text = found.Count + " mDNS-Dienst(e) gefunden – anklicken zum Verbinden oder Koppeln:";
                        wifiStatusLabel.ForeColor = Theme.Success;
                        foreach (MdnsEntry entry in found)
                        {
                            MdnsEntry captured = entry;
                            string text = (captured.IsPairing ? "Koppeln: " : "Verbinden: ") + captured.Address;
                            PillButton btn = new PillButton(text, ButtonKind.Secondary, delegate
                            {
                                if (captured.IsPairing)
                                {
                                    pairAddrPlaceholderActive = false;
                                    pairAddressBox.Text = captured.Address;
                                    pairAddressBox.ForeColor = Theme.Text;
                                    pairCodeBox.Focus();
                                }
                                else
                                {
                                    ConnectWifiAddressAsync(captured.Address, null);
                                }
                            }, true);
                            mdnsResultsFlow.Controls.Add(btn);
                        }
                        mdnsResultsFlow.Visible = true;
                    }
                    mdnsResultsFlow.ResumeLayout(true);
                    if (mdnsResultsFlow.Parent != null) mdnsResultsFlow.Parent.PerformLayout();
                });
            });
        }

        private void RefreshRecentWifiUi()
        {
            recentWifiFlow.SuspendLayout();
            List<Control> old = new List<Control>();
            foreach (Control c in recentWifiFlow.Controls) old.Add(c);
            recentWifiFlow.Controls.Clear();
            foreach (Control c in old) c.Dispose();

            foreach (WifiEntry w in settings.RecentWifi)
            {
                WifiEntry captured = w;
                string label = string.IsNullOrEmpty(captured.Name)
                    ? captured.Address
                    : captured.Name + " · " + captured.Address;
                PillButton btn = new PillButton(label, ButtonKind.Secondary, delegate
                {
                    ConnectWifiAddressAsync(captured.Address, captured.Name);
                }, true);
                recentWifiFlow.Controls.Add(btn);
            }

            bool hasAny = settings.RecentWifi.Count > 0;
            recentWifiLabel.Visible = hasAny;
            recentWifiFlow.Visible = hasAny;
            clearRecentWifiButton.Visible = hasAny;
            recentWifiFlow.ResumeLayout(true);
            if (recentWifiFlow.Parent != null) recentWifiFlow.Parent.PerformLayout();
        }

        private void ClearRecentWifi()
        {
            settings.RecentWifi.Clear();
            settings.Save();
            RefreshRecentWifiUi();
        }

        private AdbDevice GetSelectedOrFirstReadyDevice()
        {
            if (!string.IsNullOrEmpty(selectedAppsDeviceSerial))
            {
                foreach (AdbDevice d in lastDevices)
                {
                    if (d.IsReady && string.Equals(d.Serial, selectedAppsDeviceSerial, StringComparison.OrdinalIgnoreCase))
                        return d;
                }
            }
            foreach (AdbDevice d in lastDevices)
            {
                if (d.IsReady) return d;
            }
            return null;
        }

        private void RefreshAppsDeviceSelector()
        {
            AdbDevice current = GetSelectedOrFirstReadyDevice();
            selectedAppsDeviceSerial = current != null ? current.Serial : null;

            appsDeviceFlow.SuspendLayout();
            List<Control> old = new List<Control>();
            foreach (Control c in appsDeviceFlow.Controls) old.Add(c);
            appsDeviceFlow.Controls.Clear();
            foreach (Control c in old) c.Dispose();

            int ready = 0;
            foreach (AdbDevice d in lastDevices)
            {
                if (!d.IsReady) continue;
                ready++;
                AdbDevice captured = d;
                ChoicePill pill = new ChoicePill(captured.DisplayName + " (" + captured.ConnectionLabel + ")", delegate
                {
                    selectedAppsDeviceSerial = captured.Serial;
                    RefreshAppsDeviceSelector();
                })
                {
                    Selected = string.Equals(selectedAppsDeviceSerial, captured.Serial, StringComparison.OrdinalIgnoreCase)
                };
                appsDeviceFlow.Controls.Add(pill);
            }

            appsDeviceHintLabel.Text = ready == 0
                ? "Kein bereites Gerät verbunden. Verbinde ein Gerät auf der Seite „Geräte“."
                : "Aktiv gewähltes Gerät für Kamera & App-Starter:";
            startCameraButton.Enabled = ready > 0;
            loadAppsButton.Enabled = ready > 0 && !loadingApps;

            appsDeviceFlow.ResumeLayout(true);
            if (appsDeviceFlow.Parent != null) appsDeviceFlow.Parent.PerformLayout();
        }

        private void RefreshCameraUi()
        {
            camBackButton.Selected = selectedCameraFacing == "back";
            camFrontButton.Selected = selectedCameraFacing == "front";
            camExternalButton.Selected = selectedCameraFacing == "external";
            camFpsAutoButton.Selected = selectedCameraFps == 0;
            camFps30Button.Selected = selectedCameraFps == 30;
            camFps60Button.Selected = selectedCameraFps == 60;
        }

        private void StartCameraForSelectedDevice()
        {
            cameraErrorLabel.Visible = false;
            AdbDevice dev = GetSelectedOrFirstReadyDevice();
            if (dev == null)
            {
                cameraErrorLabel.Text = "Kein bereites Gerät ausgewählt.";
                cameraErrorLabel.Visible = true;
                return;
            }

            try
            {
                MirrorProfile profile = settings.GetEffectiveProfile(dev.Serial);
                string args = profile.BuildCameraArgs(dev, selectedCameraFacing, selectedCameraFps, camMicSwitch.Checked);
                StartSession(new MirrorSession(dev.Serial, SessionKind.Camera, "", dev.DisplayName + " – Kamera"), args);
            }
            catch (Exception ex)
            {
                cameraErrorLabel.Text = "Kamera-Spiegelung konnte nicht gestartet werden: " + ex.Message;
                cameraErrorLabel.Visible = true;
            }
        }

        private void LoadAppsAsync()
        {
            if (loadingApps) return;
            AdbDevice dev = GetSelectedOrFirstReadyDevice();
            if (dev == null)
            {
                appsStatusLabel.Text = "Bitte zuerst ein Android-Gerät verbinden.";
                appsStatusLabel.ForeColor = Theme.Warning;
                return;
            }

            loadingApps = true;
            loadAppsButton.Enabled = false;
            loadAppsButton.Text = "Lädt Apps...";
            appsStatusLabel.Text = "Lade installierte Apps von " + dev.DisplayName + "...";
            appsStatusLabel.ForeColor = Theme.Muted;

            ThreadPool.QueueUserWorkItem(delegate
            {
                List<DeviceAppEntry> apps = new List<DeviceAppEntry>();
                string err = null;
                try
                {
                    string output = RunProcessCapture(ToolPath("scrcpy"), "-s \"" + dev.Serial + "\" --list-apps");
                    apps = AdbHelpers.ParseScrcpyAppList(output);
                    if (apps.Count == 0 && !string.IsNullOrEmpty(output) && output.IndexOf("ERROR", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        err = "App-Liste konnte nicht gelesen werden: " + output.Trim();
                    }
                }
                catch (Exception ex)
                {
                    err = "scrcpy --list-apps fehlgeschlagen: " + ex.Message;
                }

                SafeUiInvoke(delegate
                {
                    loadingApps = false;
                    loadAppsButton.Enabled = GetSelectedOrFirstReadyDevice() != null;
                    loadAppsButton.Text = "Apps vom Gerät laden";

                    if (err != null)
                    {
                        appsStatusLabel.Text = err;
                        appsStatusLabel.ForeColor = Theme.Danger;
                        return;
                    }

                    loadedApps = apps;
                    loadedAppsSerial = dev.Serial;
                    RenderAppsList();
                });
            });
        }

        private void RenderAppsList()
        {
            appsListFlow.SuspendLayout();
            List<Control> old = new List<Control>();
            foreach (Control c in appsListFlow.Controls) old.Add(c);
            appsListFlow.Controls.Clear();
            foreach (Control c in old) c.Dispose();

            string q = appSearchPlaceholderActive ? "" : appSearchBox.Text.Trim().ToLowerInvariant();
            bool includeSystem = showSystemAppsSwitch.Checked;
            int shown = 0;

            foreach (DeviceAppEntry app in loadedApps)
            {
                if (app.IsSystem && !includeSystem) continue;
                if (!string.IsNullOrEmpty(q))
                {
                    bool hit = (app.Name != null && app.Name.ToLowerInvariant().IndexOf(q) >= 0)
                        || (app.PackageName != null && app.PackageName.ToLowerInvariant().IndexOf(q) >= 0);
                    if (!hit) continue;
                }
                if (shown >= 60) break;
                shown++;

                DeviceAppEntry captured = app;
                bool pinned = settings.IsAppPinned(captured.PackageName);

                Panel row = new Panel
                {
                    Size = new Size(Theme.Px(310), Theme.Px(46)),
                    BackColor = Theme.Card,
                    Margin = Theme.Pad(0, 0, 10, 8)
                };
                PillButton pinBtn = new PillButton(pinned ? "★" : "☆", pinned ? ButtonKind.Primary : ButtonKind.Secondary, delegate
                {
                    settings.TogglePinnedApp(captured.PackageName, captured.Name);
                    settings.Save();
                    RefreshPinnedAppsUi();
                    RebuildTrayMenu();
                    RenderAppsList();
                }, true);
                pinBtn.Margin = new Padding(0);

                PillButton openBtn = new PillButton(captured.Name, ButtonKind.Secondary, delegate
                {
                    AdbDevice target = GetSelectedOrFirstReadyDevice();
                    if (target != null) LaunchAppOnDevice(target, captured);
                }, true);
                openBtn.Margin = new Padding(0);

                Size pinSize = pinBtn.GetPreferredSize(Size.Empty);
                pinBtn.Bounds = new Rectangle(0, Theme.Px(4), pinSize.Width, pinSize.Height);
                openBtn.Bounds = new Rectangle(pinBtn.Right + Theme.Px(6), Theme.Px(4), Math.Max(Theme.Px(140), row.Width - pinBtn.Right - Theme.Px(8)), pinSize.Height);
                row.Controls.Add(pinBtn);
                row.Controls.Add(openBtn);
                appsListFlow.Controls.Add(row);
            }

            if (loadedApps.Count > 0)
            {
                string devLabel = string.IsNullOrEmpty(loadedAppsSerial) ? "" : " (" + FriendlyNameForSerial(loadedAppsSerial) + ")";
                appsStatusLabel.Text = shown == 0
                    ? "Keine passenden Apps gefunden."
                    : shown + " App(s) angezeigt" + devLabel + " – anklicken zum Starten im virtuellen Display, ☆ zum Anheften.";
                appsStatusLabel.ForeColor = Theme.Muted;
            }

            appsListFlow.ResumeLayout(true);
            if (appsListFlow.Parent != null) appsListFlow.Parent.PerformLayout();
        }

        private void RefreshPinnedAppsUi()
        {
            pinnedAppsFlow.SuspendLayout();
            List<Control> old = new List<Control>();
            foreach (Control c in pinnedAppsFlow.Controls) old.Add(c);
            pinnedAppsFlow.Controls.Clear();
            foreach (Control c in old) c.Dispose();

            AdbDevice target = GetSelectedOrFirstReadyDevice();
            foreach (DeviceAppEntry app in settings.PinnedApps)
            {
                DeviceAppEntry captured = app;
                PillButton btn = new PillButton("★ " + captured.Name, ButtonKind.Secondary, delegate
                {
                    AdbDevice dev = GetSelectedOrFirstReadyDevice();
                    if (dev != null) LaunchAppOnDevice(dev, captured);
                }, true)
                {
                    Enabled = target != null
                };
                pinnedAppsFlow.Controls.Add(btn);
            }

            bool hasPinned = settings.PinnedApps.Count > 0;
            pinnedAppsLabel.Visible = hasPinned;
            pinnedAppsFlow.Visible = hasPinned;
            pinnedAppsFlow.ResumeLayout(true);
            if (pinnedAppsFlow.Parent != null) pinnedAppsFlow.Parent.PerformLayout();
        }

        private void LaunchAppOnDevice(AdbDevice device, DeviceAppEntry app)
        {
            try
            {
                MirrorProfile profile = settings.GetEffectiveProfile(device.Serial);
                string args = profile.BuildAppLaunchArgs(device, app.PackageName, app.Name, appForceStopSwitch.Checked);
                StartSession(new MirrorSession(device.Serial, SessionKind.App, app.PackageName, device.DisplayName + " – " + app.Name), args);
            }
            catch (Exception ex)
            {
                appsStatusLabel.Text = "App konnte nicht gestartet werden: " + ex.Message;
                appsStatusLabel.ForeColor = Theme.Danger;
            }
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
            latestUpdateResult = result;
            string latest = UpdateChecker.FormatDisplayVersion(result.LatestTag);
            string datePart = string.IsNullOrEmpty(result.PublishedAt) ? "" : " (vom " + result.PublishedAt + ")";
            bool canAutoInstall = !string.IsNullOrEmpty(result.DownloadUrl);

            if (result.UpdateAvailable)
            {
                updateStatusLabel.Text = "●  Neue Version verfügbar: " + latest;
                updateStatusLabel.ForeColor = Theme.Accent;
                updateDetailLabel.Text = canAutoInstall
                    ? "Du nutzt aktuell " + installed + ". Version " + latest + datePart + " kann direkt in der App heruntergeladen und installiert werden (" + result.AssetName + ")."
                    : "Du nutzt aktuell " + installed + ". Version " + latest + datePart + " steht auf GitHub bereit.";
                downloadUpdateButton.Text = canAutoInstall ? latest + " jetzt installieren" : latest + " öffnen";
                downloadUpdateButton.Visible = true;
                openReleaseBrowserButton.Visible = canAutoInstall;

                bannerInstallButton.Text = canAutoInstall ? latest + " jetzt installieren" : "Release öffnen";
                bannerBrowserButton.Visible = canAutoInstall;

                updatesNavButton.SetBadge("Neu", Theme.Accent);
                updateBannerText.Text = canAutoInstall
                    ? "Version " + latest + datePart + " ist verfügbar – direkt hier herunterladen, prüfen und automatisch neu starten (aktuell: " + installed + ")."
                    : "Version " + latest + datePart + " ist auf GitHub verfügbar (aktuell installiert: " + installed + ").";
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
                openReleaseBrowserButton.Visible = false;
                updatePageProgress.Visible = false;
                updateBannerProgress.Visible = false;
                updatesNavButton.SetBadge(null, Theme.Accent);
                updateBannerCard.Visible = false;
            }
        }

        private void SetUpdateProgressUi(bool active, int percent, string statusText, Color color)
        {
            updatePageProgress.Visible = active;
            updateBannerProgress.Visible = active;
            if (active)
            {
                updatePageProgress.Percent = percent;
                updateBannerProgress.Percent = percent;
            }
            updateStatusLabel.Text = statusText;
            updateStatusLabel.ForeColor = color;
            updateDetailLabel.Text = statusText;
            updateBannerText.Text = statusText;
        }

        private void InstallUpdateAsync()
        {
            if (installingUpdate) return;
            if (latestUpdateResult == null || string.IsNullOrEmpty(latestUpdateResult.DownloadUrl))
            {
                OpenLatestRelease();
                return;
            }

            if (!UpdateChecker.CanWriteToDirectory(AppDir))
            {
                SetUpdateProgressUi(
                    false,
                    0,
                    "Keine Schreibrechte im Programmordner (" + AppDir + "). Starte YFMirror als Administrator oder lade das Update im Browser herunter.",
                    Theme.Warning);
                return;
            }

            installingUpdate = true;
            downloadUpdateButton.Enabled = false;
            bannerInstallButton.Enabled = false;
            checkUpdatesButton.Enabled = false;
            SetUpdateProgressUi(true, 2, "Lade " + latestUpdateResult.AssetName + " herunter...", Theme.Accent);

            UpdateCheckResult target = latestUpdateResult;
            int myPid = Process.GetCurrentProcess().Id;

            ThreadPool.QueueUserWorkItem(delegate
            {
                string workRoot = Path.Combine(Path.GetTempPath(), "YFMirror-update-" + Guid.NewGuid().ToString("N"));
                try
                {
                    Directory.CreateDirectory(workRoot);
                    string zipPath = Path.Combine(workRoot, target.AssetName);

                    UpdateChecker.DownloadFileWithProgress(target.DownloadUrl, zipPath, currentVersion, delegate(long received, long total)
                    {
                        int pct = total > 0 ? Math.Min(80, Math.Max(2, (int)((received * 80L) / total))) : 40;
                        string mb = (received / (1024.0 * 1024.0)).ToString("0.0");
                        string msg = total > 0
                            ? "Lade " + target.AssetName + " herunter... " + ((int)((received * 100L) / total)) + " % (" + mb + " / " + (total / (1024.0 * 1024.0)).ToString("0.0") + " MB)"
                            : "Lade " + target.AssetName + " herunter... " + mb + " MB";
                        SafeUiInvoke(delegate { SetUpdateProgressUi(true, pct, msg, Theme.Accent); });
                    });

                    // SHA-256 verifizieren, falls SHA256SUMS.txt im Release vorhanden ist
                    if (!string.IsNullOrEmpty(target.ChecksumsUrl))
                    {
                        SafeUiInvoke(delegate { SetUpdateProgressUi(true, 85, "Prüfe SHA-256-Prüfsumme...", Theme.Accent); });
                        string sums = UpdateChecker.FetchText(target.ChecksumsUrl, currentVersion);
                        string expectedHash = UpdateChecker.ParseSha256ForAsset(sums, target.AssetName);
                        if (!string.IsNullOrEmpty(expectedHash))
                        {
                            string actualHash = UpdateChecker.ComputeFileSha256(zipPath);
                            if (!string.Equals(expectedHash, actualHash, StringComparison.OrdinalIgnoreCase))
                            {
                                throw new Exception("SHA-256-Prüfsumme stimmt nicht überein! Update aus Sicherheitsgründen abgebrochen.");
                            }
                        }
                    }

                    SafeUiInvoke(delegate { SetUpdateProgressUi(true, 92, "Entpacke Update...", Theme.Accent); });
                    string extractDir = Path.Combine(workRoot, "extracted");
                    UpdateChecker.ExtractZipWithPowerShell(zipPath, extractDir);

                    string payloadDir = UpdateChecker.FindExtractedPayloadDir(extractDir);
                    if (string.IsNullOrEmpty(payloadDir) || !File.Exists(Path.Combine(payloadDir, "scrcpy.exe")))
                    {
                        throw new Exception("Entpacktes Archiv enthält keine vollständige YFMirror-Installation.");
                    }

                    SafeUiInvoke(delegate { SetUpdateProgressUi(true, 100, "Installiere Update und starte YFMirror neu...", Theme.Success); });
                    UpdateChecker.LaunchApplyScript(workRoot, payloadDir, AppDir, myPid);

                    SafeUiInvoke(delegate { ExitApp(); });
                }
                catch (Exception ex)
                {
                    try { if (Directory.Exists(workRoot)) Directory.Delete(workRoot, true); } catch { }
                    SafeUiInvoke(delegate
                    {
                        installingUpdate = false;
                        downloadUpdateButton.Enabled = true;
                        bannerInstallButton.Enabled = true;
                        checkUpdatesButton.Enabled = true;
                        SetUpdateProgressUi(false, 0, "Update fehlgeschlagen: " + ex.Message, Theme.Danger);
                    });
                }
            });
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
                // 1. Backwards-compatible parse of legacy flat settings.ini
                AppSettings legacy = AppSettings.ParseIni("display_mode=virtual\r\nfullscreen=true\r\n");
                if (legacy.DefaultProfile.Mode != DisplayMode.VirtualDisplay || !legacy.DefaultProfile.StartFullscreen)
                    throw new Exception("Legacy parse failed");

                // 2. Round-trip serialization with device overrides + tray flags
                AppSettings s = new AppSettings();
                s.MinimizeToTray = false;
                s.StartMinimized = true;
                s.AutoMirrorUsb = true;
                s.DefaultProfile.ApplyPreset("gaming");
                MirrorProfile dev = s.GetOrCreateDeviceProfile("R5CR12345", "Galaxy Tab S7");
                dev.Mode = DisplayMode.Letterbox;
                dev.StartFullscreen = true;
                dev.MaxSize = 1600;
                dev.Audio = AudioMode.Duplicate;
                dev.TurnScreenOff = true;
                dev.AlwaysOnTop = true;
                dev.Borderless = true;

                AppSettings loaded = AppSettings.ParseIni(s.SerializeIni());
                if (loaded.MinimizeToTray || !loaded.StartMinimized || !loaded.AutoMirrorUsb)
                    throw new Exception("Tray settings roundtrip failed");
                if (loaded.DefaultProfile.MaxFps != 120 || loaded.DefaultProfile.BitrateMbps != 16 || loaded.DefaultProfile.Codec != VideoCodec.H265)
                    throw new Exception("Default profile roundtrip failed");
                if (!loaded.HasDeviceProfile("R5CR12345"))
                    throw new Exception("Device profile missing after roundtrip");
                MirrorProfile loadedDev = loaded.GetEffectiveProfile("R5CR12345");
                if (loadedDev.Mode != DisplayMode.Letterbox || loadedDev.Audio != AudioMode.Duplicate || !loadedDev.TurnScreenOff || !loadedDev.Borderless)
                    throw new Exception("Device profile fields mismatch");

                // 3. CLI argument generation
                AdbDevice d = new AdbDevice { Serial = "R5CR12345", State = "device", DisplayName = "Galaxy Tab S7" };
                string args = loadedDev.BuildScrcpyArgs(d);
                string[] expected = new string[]
                {
                    "--fullscreen", "--always-on-top", "--window-borderless",
                    "--render-fit=letterbox", "--max-size=1600", "--max-fps=120",
                    "--video-bit-rate=16M", "--video-codec=h265",
                    "--audio-source=playback --audio-dup", "--turn-screen-off",
                    "--stay-awake", "--keyboard=uhid"
                };
                foreach (string flag in expected)
                {
                    if (args.IndexOf(flag, StringComparison.Ordinal) < 0)
                        throw new Exception("Missing flag: " + flag + " in " + args);
                }

                // 4. Version comparison
                if (!UpdateChecker.IsNewerVersion("v4.2", "4.1") || UpdateChecker.IsNewerVersion("v4.1", "4.1"))
                    throw new Exception("UpdateChecker comparison failed");

                // 5. WiFi IP & mDNS parsing
                string ip1 = AdbHelpers.ParseWifiIp("default via 192.168.178.1 dev wlan0\n192.168.178.0/24 dev wlan0 proto kernel scope link src 192.168.178.42");
                if (ip1 != "192.168.178.42") throw new Exception("ParseWifiIp route failed: " + ip1);
                string ip2 = AdbHelpers.ParseWifiIp("    inet 10.0.0.15/24 brd 10.0.0.255 scope global wlan0");
                if (ip2 != "10.0.0.15") throw new Exception("ParseWifiIp addr failed: " + ip2);

                List<MdnsEntry> mdns = AdbHelpers.ParseMdnsServices(
                    "List of discovered mdns services\n" +
                    "adb-R5CR-123\t_adb-tls-connect._tcp\t192.168.178.42:40123\n" +
                    "studio-pair\t_adb-tls-pairing._tcp.\t192.168.178.42:37891\n");
                if (mdns.Count != 2 || mdns[0].IsPairing || !mdns[1].IsPairing || mdns[0].Address != "192.168.178.42:40123")
                    throw new Exception("ParseMdnsServices failed");

                // 6. scrcpy --list-apps parsing (single-line + wrapped >= 30 chars)
                List<DeviceAppEntry> apps = AdbHelpers.ParseScrcpyAppList(
                    "List of apps:\n" +
                    " * Settings                       com.android.settings\n" +
                    " - WhatsApp                       com.whatsapp\n" +
                    " - Very Long Application Title Over 30 Chars\n" +
                    "                                  com.example.very_long_app\n");
                if (apps.Count != 3 || !apps[0].IsSystem || apps[1].PackageName != "com.whatsapp" || apps[2].PackageName != "com.example.very_long_app")
                    throw new Exception("ParseScrcpyAppList failed: count=" + apps.Count);

                // 7. App launch & camera args + [wifi]/[apps] INI roundtrip
                string appArgs = loadedDev.BuildAppLaunchArgs(d, "com.whatsapp", "WhatsApp", true);
                if (appArgs.IndexOf("--new-display", StringComparison.Ordinal) < 0 || appArgs.IndexOf("--start-app=\"+com.whatsapp\"", StringComparison.Ordinal) < 0)
                    throw new Exception("BuildAppLaunchArgs failed: " + appArgs);
                string camArgs = loadedDev.BuildCameraArgs(d, "front", 60, true);
                if (camArgs.IndexOf("--video-source=camera --camera-facing=front", StringComparison.Ordinal) < 0
                    || camArgs.IndexOf("--camera-fps=60", StringComparison.Ordinal) < 0
                    || camArgs.IndexOf("--turn-screen-off", StringComparison.Ordinal) >= 0)
                    throw new Exception("BuildCameraArgs failed: " + camArgs);

                s.AddRecentWifi("192.168.178.42:5555", "Galaxy Tab S7");
                s.TogglePinnedApp("com.whatsapp", "WhatsApp");
                AppSettings loaded2 = AppSettings.ParseIni(s.SerializeIni());
                if (loaded2.RecentWifi.Count != 1 || !loaded2.IsAppPinned("com.whatsapp"))
                    throw new Exception("Wifi/Apps INI roundtrip failed");

                // 8. In-app updater asset parsing & SHA-256 verification
                string fakeReleaseJson =
                    "{\"tag_name\":\"v4.1-custom.8\",\"assets\":[" +
                    "{\"browser_download_url\":\"https://github.com/YannikFroehlich/YFMirror/releases/download/v4.1-custom.8/SHA256SUMS.txt\"}," +
                    "{\"browser_download_url\":\"https://github.com/YannikFroehlich/YFMirror/releases/download/v4.1-custom.8/YFMirror-win32-v4.1-custom.8.zip\"}," +
                    "{\"browser_download_url\":\"https://github.com/YannikFroehlich/YFMirror/releases/download/v4.1-custom.8/YFMirror-win64-v4.1-custom.8.zip\"}" +
                    "]}";
                string dl64, name64, sumsUrl;
                UpdateChecker.ParseAssets(fakeReleaseJson, true, out dl64, out name64, out sumsUrl);
                if (name64 != "YFMirror-win64-v4.1-custom.8.zip" || string.IsNullOrEmpty(sumsUrl))
                    throw new Exception("ParseAssets 64-bit failed: " + name64);
                string dl32, name32, sums32;
                UpdateChecker.ParseAssets(fakeReleaseJson, false, out dl32, out name32, out sums32);
                if (name32 != "YFMirror-win32-v4.1-custom.8.zip")
                    throw new Exception("ParseAssets 32-bit failed: " + name32);

                string tmpFile = Path.Combine(Path.GetTempPath(), "yfmirror-sha-test.bin");
                File.WriteAllText(tmpFile, "yfmirror-test", Encoding.ASCII);
                string actualSha = UpdateChecker.ComputeFileSha256(tmpFile);
                File.Delete(tmpFile);
                string fakeSums = actualSha + "  YFMirror-win64-v4.1-custom.8.zip\n";
                if (UpdateChecker.ParseSha256ForAsset(fakeSums, "YFMirror-win64-v4.1-custom.8.zip") != actualSha)
                    throw new Exception("ParseSha256ForAsset failed");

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
            MainForm form = new MainForm(forceMinimized);
            ListenForShowRequests(form);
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
