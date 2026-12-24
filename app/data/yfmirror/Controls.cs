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
            Size textSize = Theme.MeasureText(Text, Font, 0);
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
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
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
            Size textSize = Theme.MeasureText(Text, Font, 0);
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
            Size titleSize = Theme.MeasureText(Text, titleFont, 0);
            Size hintSize = Theme.MeasureText(description, Font, Math.Max(Theme.Px(140), width - textX));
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

    // Abgerundetes Eingabefeld mit Platzhaltertext.
    internal sealed class PillTextBox : Panel
    {
        private readonly TextBox box;
        private readonly string placeholder;
        private bool placeholderShown = true;

        public event EventHandler ValueChanged;

        public PillTextBox(string placeholder, Action onEnter)
        {
            this.placeholder = placeholder;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Card;
            Padding = Theme.Pad(14, 8, 14, 6);
            Height = Theme.Px(40);
            Anchor = AnchorStyles.Left | AnchorStyles.Right;
            Margin = Theme.Pad(0, 0, 10, 0);
            Cursor = Cursors.IBeam;

            box = new TextBox
            {
                Font = new Font("Segoe UI", 11f),
                BackColor = Theme.Raised,
                ForeColor = Theme.Muted,
                BorderStyle = BorderStyle.None,
                Text = placeholder,
                AccessibleName = placeholder,
                Dock = DockStyle.Fill
            };
            box.GotFocus += delegate
            {
                if (placeholderShown) SetText("", false);
                Invalidate();
            };
            box.LostFocus += delegate
            {
                if (box.Text.Trim().Length == 0) SetText(this.placeholder, true);
                Invalidate();
            };
            box.TextChanged += delegate
            {
                if (!placeholderShown && ValueChanged != null) ValueChanged(this, EventArgs.Empty);
            };
            box.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true;
                onEnter();
            };
            Controls.Add(box);
        }

        // Getrimmter Text, leer solange der Platzhalter sichtbar ist.
        public string Value
        {
            get { return placeholderShown ? "" : box.Text.Trim(); }
            set
            {
                bool empty = string.IsNullOrEmpty(value) && !box.Focused;
                SetText(empty ? placeholder : value, empty);
            }
        }

        private void SetText(string text, bool isPlaceholder)
        {
            placeholderShown = isPlaceholder;
            box.ForeColor = isPlaceholder ? Theme.Muted : Theme.Text;
            box.Text = text;
        }

        // Den Fokus bekommt immer das Textfeld, auch ueber Focus() von aussen.
        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            box.Focus();
        }

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            box.Focus();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.Card);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (GraphicsPath path = Theme.RoundedRectangle(rect, rect.Height / 2f))
            using (SolidBrush fill = new SolidBrush(Theme.Raised))
            using (Pen border = new Pen(box.Focused ? Theme.Accent : Theme.Line))
            {
                e.Graphics.FillPath(fill, path);
                e.Graphics.DrawPath(border, path);
            }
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

        // Disposes the current tiles and shows the new ones.
        public void ReplaceTiles(List<Control> tiles)
        {
            SuspendLayout();
            Control[] old = new Control[Controls.Count];
            Controls.CopyTo(old, 0);
            Controls.Clear();
            foreach (Control c in old) c.Dispose();
            Controls.AddRange(tiles.ToArray());
            ResumeLayout(true);
            if (Parent == null) return;
            Parent.PerformLayout();
            if (Parent.Parent != null) Parent.Parent.PerformLayout();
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
        private readonly PillButton screenshotButton;
        private readonly PillButton recordButton;
        private readonly bool hasCaptureRow;
        private readonly AccentProgressBar transferBar;
        private string infoText = "";
        private string transferText;
        private bool dropTarget;
        private readonly Font titleFont = new Font("Segoe UI Semibold", 10.5f);
        private readonly Font glyphFont = new Font("Segoe MDL2 Assets", 14f);
        private readonly Font badgeFont = new Font("Segoe UI Semibold", 8f);
        private bool hovered;

        // onStop != null: Das Geraet wird gerade gespiegelt; "Beenden" steht dann anstelle der WLAN-Taste.
        // mirroring: Davon ist eine normale Spiegelung, die sich nach vorne holen laesst.
        // onRecord startet eine Spiegelung mit Aufnahme, deshalb nur, solange keine laeuft.
        // onDropFiles gets the paths of files dragged onto the tile.
        public DeviceTile(AdbDevice device, bool hasCustomProfile, Action onStart, Action onConfigureProfile, Action onWifiAction, Action onStop, bool mirroring, Action onScreenshot, Action onRecord, bool recording, Action<string[]> onDropFiles)
        {
            this.hasCustomProfile = hasCustomProfile;
            subtitle = device.Serial + " · " + device.ConnectionLabel;
            glyph = device.IsWireless ? "\uE701" : "\uE8EA";
            hasCaptureRow = device.IsReady;

            if (recording)
            {
                statusText = "Nimmt auf";
                statusColor = Theme.Danger;
                dotColor = Theme.Danger;
            }
            else if (onStop != null)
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

            // Without a usable device, the space is needed for the status text ("Am Gerät erlauben")
            wifiActionButton.Visible = wifiActionButton.Enabled;

            Controls.Add(wifiActionButton);
            Controls.Add(profileButton);
            Controls.Add(actionButton);

            screenshotButton = new PillButton("Screenshot", ButtonKind.Secondary, onScreenshot, true)
            {
                Visible = device.IsReady,
                Margin = new Padding(0)
            };
            recordButton = new PillButton("Mit Aufnahme spiegeln", ButtonKind.Secondary, onRecord, true)
            {
                Visible = device.IsReady,
                Enabled = !mirroring,
                Margin = new Padding(0)
            };
            Controls.Add(screenshotButton);
            Controls.Add(recordButton);
            transferBar = new AccentProgressBar { Visible = false, Margin = new Padding(0), Anchor = AnchorStyles.None };
            Controls.Add(transferBar);
            ResumeLayout(true);

            if (device.IsReady)
            {
                AllowDrop = true;
                DragEnter += delegate(object sender, DragEventArgs e)
                {
                    bool usable = transferText == null && e.Data.GetDataPresent(DataFormats.FileDrop) && (e.AllowedEffect & DragDropEffects.Copy) != 0;
                    e.Effect = usable ? DragDropEffects.Copy : DragDropEffects.None;
                    SetDropTarget(usable);
                };
                DragLeave += delegate { SetDropTarget(false); };
                DragDrop += delegate(object sender, DragEventArgs e)
                {
                    SetDropTarget(false);
                    string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
                    if (files != null && files.Length > 0) onDropFiles(files);
                };
                Cursor = Cursors.Hand;
                Click += delegate { onStart(); };
            }
        }

        public override Size GetPreferredSize(Size proposedSize)
        {
            return new Size(Theme.Px(360), Theme.Px(168));
        }

        // Battery, Android version and resolution, shown below the serial number.
        public void SetInfo(string text)
        {
            infoText = text;
            Invalidate();
        }

        // Shows a running transfer instead of the serial number and the device information; null ends it.
        public void SetTransfer(string text, int percent)
        {
            transferText = text;
            transferBar.Visible = text != null;
            transferBar.Percent = percent;
            Invalidate();
        }

        private void SetDropTarget(bool value)
        {
            dropTarget = value;
            Invalidate();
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
            if (actionButton == null || profileButton == null || wifiActionButton == null || recordButton == null || transferBar == null)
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

            if (hasCaptureRow)
            {
                Size recordSize = recordButton.GetPreferredSize(Size.Empty);
                Size shotSize = screenshotButton.GetPreferredSize(Size.Empty);
                recordButton.Bounds = new Rectangle(Width - inset - recordSize.Width, y, recordSize.Width, recordSize.Height);
                screenshotButton.Bounds = new Rectangle(recordButton.Left - gap - shotSize.Width, y, shotSize.Width, shotSize.Height);
                y -= rowH + gap;
            }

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

            int barLeft = inset + Theme.Px(54);
            transferBar.Bounds = new Rectangle(barLeft, inset + Theme.Px(49), Width - inset - barLeft, Theme.Px(6));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Card);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            using (GraphicsPath path = Theme.RoundedRectangle(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Theme.PxF(14f)))
            using (SolidBrush fill = new SolidBrush(Theme.Raised))
            using (Pen border = new Pen(dropTarget ? Theme.Accent : hovered ? Color.FromArgb(140, Theme.Accent) : Theme.Line, dropTarget ? 2f : 1f))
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
            int lineWidth = Width - inset - textLeft;
            TextRenderer.DrawText(g, transferText ?? subtitle, Font, new Rectangle(textLeft, inset + Theme.Px(22), lineWidth, Theme.Px(20)), transferText != null ? Theme.Text : Theme.Muted, flags);
            if (transferText == null) TextRenderer.DrawText(g, infoText, Font, new Rectangle(textLeft, inset + Theme.Px(42), lineWidth, Theme.Px(20)), Theme.Muted, flags);

            int dot = Theme.Px(8);
            int statusTop = actionButton.Top;
            int statusHeight = actionButton.Height;
            int statusRight = (wifiActionButton.Enabled ? wifiActionButton : profileButton).Left;
            using (SolidBrush brush = new SolidBrush(dotColor))
            {
                g.FillEllipse(brush, inset, statusTop + (statusHeight - dot) / 2f, dot, dot);
            }

            TextRenderer.DrawText(
                g,
                statusText,
                Font,
                new Rectangle(inset + dot + Theme.Px(8), statusTop, Math.Max(0, statusRight - inset - dot - Theme.Px(10)), statusHeight),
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
}
