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

        private static readonly Dictionary<string, Size> measuredTexts = new Dictionary<string, Size>();

        // Text size, wrapped at wrapWidth (0 = one line). Remembers the results: WinForms asks for the preferred
        // sizes of nested panels again and again, which made opening the settings page take seconds.
        // UI thread only.
        public static Size MeasureText(string text, Font font, int wrapWidth)
        {
            string key = font.Name + "|" + font.SizeInPoints + "|" + wrapWidth + "|" + text;
            Size size;
            if (measuredTexts.TryGetValue(key, out size)) return size;

            size = wrapWidth == 0
                ? TextRenderer.MeasureText(text, font)
                : TextRenderer.MeasureText(text, font, new Size(wrapWidth, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            if (measuredTexts.Count >= 2000) measuredTexts.Clear();
            measuredTexts[key] = size;
            return size;
        }

        public static Label Hint(string text, int maxLogicalWidth)
        {
            return new Label
            {
                AutoSize = true,
                MaximumSize = new Size(Px(maxLogicalWidth), 0),
                UseMnemonic = false,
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
                UseMnemonic = false,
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
}
