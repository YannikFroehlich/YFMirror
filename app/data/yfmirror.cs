// YFMirror - Windows GUI for scrcpy in the visual style of YFRemote.
// Polls "adb devices -l" in the background, shows available USB/WLAN devices as cards,
// supports per-device profiles, video/audio/comfort settings, system tray + auto-mirror on USB,
// wireless ADB connect, and GitHub Releases update checking.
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
    }

    internal sealed class AppSettings
    {
        public MirrorProfile DefaultProfile = new MirrorProfile();
        public Dictionary<string, MirrorProfile> DeviceProfiles = new Dictionary<string, MirrorProfile>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> DeviceNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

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
        private readonly Font titleFont = new Font("Segoe UI Semibold", 10.5f);
        private readonly Font glyphFont = new Font("Segoe MDL2 Assets", 14f);
        private readonly Font badgeFont = new Font("Segoe UI Semibold", 8f);
        private bool hovered;

        public DeviceTile(AdbDevice device, bool hasCustomProfile, Action onStart, Action onConfigureProfile)
        {
            this.hasCustomProfile = hasCustomProfile;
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

            profileButton = new PillButton("Profil", ButtonKind.Secondary, onConfigureProfile, true)
            {
                Margin = new Padding(0)
            };
            Controls.Add(profileButton);

            actionButton = new PillButton("Spiegeln", ButtonKind.Primary, onStart, true)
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
            return new Size(Theme.Px(316), Theme.Px(138));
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
            int inset = Theme.Px(14);
            int gap = Theme.Px(6);
            Size startSize = actionButton.GetPreferredSize(Size.Empty);
            Size profSize = profileButton.GetPreferredSize(Size.Empty);
            int y = Height - inset - Math.Max(startSize.Height, profSize.Height);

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
                new Rectangle(inset + dot + Theme.Px(8), statusTop, Math.Max(0, profileButton.Left - inset - dot - Theme.Px(10)), statusHeight),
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
        private readonly AppSettings settings;
        private readonly bool startHidden;
        private readonly List<NavPage> pages = new List<NavPage>();
        private readonly HashSet<string> knownReadyUsb = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Sidebar
        private readonly NavButton devicesNavButton;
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
        private readonly TileFlow deviceTiles;
        private readonly Label devicesEmptyLabel;
        private readonly Label actionErrorLabel;
        private readonly Label activeModeSummaryLabel;
        private readonly PillButton refreshButton;
        private readonly TextBox wifiAddressBox;
        private readonly PillButton wifiConnectButton;
        private readonly Label wifiStatusLabel;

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
        private readonly PillButton downloadUpdateButton;
        private readonly PillButton checkUpdatesButton;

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
                660);
            deviceTiles = new TileFlow();
            actionErrorLabel = Theme.Hint("", 660);
            actionErrorLabel.ForeColor = Theme.Danger;
            actionErrorLabel.Visible = false;
            activeModeSummaryLabel = Theme.Hint("", 660);
            activeModeSummaryLabel.Margin = Theme.Pad(0, 4, 0, 8);
            refreshButton = new PillButton("Aktualisieren", ButtonKind.Secondary, PollDevicesAsync);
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
                    Theme.Hint("Adresse eines Geräts mit aktiviertem WLAN-Debugging eingeben (IP:Port).", 660),
                    wifiRow,
                    wifiStatusLabel));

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
                        "YFMirror basiert auf scrcpy (Apache-2.0) mit eigener YF-Oberfläche im Stil von YFRemote, Geräte-Profilen, System-Tray-Modus und schwarzem Display-Padding.",
                        660)));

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

            Controls.Add(content);
            Controls.Add(sidebar);

            pollTimer = new System.Windows.Forms.Timer { Interval = 2000 };
            pollTimer.Tick += delegate { PollDevicesAsync(); };

            autoUpdateTimer = new System.Windows.Forms.Timer { Interval = 6 * 60 * 60 * 1000 };
            autoUpdateTimer.Tick += delegate { CheckUpdatesAsync(); };

            RefreshProfileSelector();
            RefreshSettingsUi();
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
            if (readyCount == 0)
            {
                ToolStripMenuItem noneItem = new ToolStripMenuItem("Kein Gerät bereit") { Enabled = false };
                trayMenu.Items.Add(noneItem);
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
                shownDevicesKey = newKey;
                ReplaceTiles(devices);
                RefreshProfileSelector();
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
            List<Control> oldControls = new List<Control>();
            foreach (Control c in deviceTiles.Controls) oldControls.Add(c);
            deviceTiles.Controls.Clear();
            foreach (Control c in oldControls) c.Dispose();

            foreach (AdbDevice device in devices)
            {
                AdbDevice captured = device;
                bool custom = settings.HasDeviceProfile(captured.Serial);
                DeviceTile tile = new DeviceTile(
                    captured,
                    custom,
                    delegate { StartMirror(captured); },
                    delegate
                    {
                        OpenProfileSettingsFor(captured.Serial, captured.DisplayName);
                    });
                deviceTiles.Controls.Add(tile);
            }

            deviceTiles.Visible = devices.Count > 0;
            deviceTiles.ResumeLayout(true);
            if (deviceTiles.Parent != null)
            {
                deviceTiles.Parent.PerformLayout();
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

            Theme.EnableDpiAwareness();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(forceMinimized));
            return 0;
        }
    }
}
