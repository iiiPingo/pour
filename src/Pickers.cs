using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Pour
{
    static partial class Theme
    {
        // the family's accent colours, the same set Echoa offers, with Pour's own terracotta first
        public static readonly Color[] Presets =
        {
            Color.FromArgb(208, 100, 74),       // Pour terracotta (Theme.DefaultAccent; written out, as statics in other files may not be set yet)
            Color.FromArgb(217, 154, 98),       // Echoa cocoa
            Color.FromArgb(76, 168, 255),       // blue
            Color.FromArgb(61, 219, 176),       // mint
            Color.FromArgb(95, 208, 104),       // Juice green
            Color.FromArgb(242, 193, 78),       // honey
            Color.FromArgb(255, 138, 61),       // Pulp tangerine
            Color.FromArgb(242, 95, 92),        // cherry red
            Color.FromArgb(255, 92, 158),       // Fizz pink
            Color.FromArgb(176, 124, 255),      // ube
            Color.FromArgb(200, 200, 200),      // silver
        };

        public static readonly string[] PresetNames =
            { "Pour terracotta", "Cocoa", "Blue", "Mint", "Green", "Honey", "Tangerine", "Cherry", "Pink", "Ube", "Silver" };

        // picker sizes (named, so the family's shared look can replace them later)
        public const float PickerThemeCardsDp = 100f, PickerSwatchRowDp = 36f, PickerSwatchMaxDp = 36f;
    }

    // Settings > Appearance: Fizz's theme picker (a live mini window for each theme) and Echoa's accent row (the family
    // colours as discs, plus a custom colour that opens Pour's own dark colour picker). Painted into the Settings page
    // with the panel's own hit boxes, so hovers fade with the rest when Smooth is on.
    partial class PourPanel
    {
        static readonly ThemeMode[] ThemeOrder = { ThemeMode.Dark, ThemeMode.Oled, ThemeMode.Light };
        static string ThemeName(ThemeMode m) => m == ThemeMode.Oled ? "OLED" : m == ThemeMode.Light ? "Light" : "Dark";

        // for tests: what a custom pick returns, without opening the dialog (tests never open a modal window)
        internal Func<Color, Color?> AskCustomAccent = null;

        internal int PickersHeight => S(12) + S(20) + S(6) + S(Theme.PickerThemeCardsDp) + S(14) + S(20) + S(4) + S(Theme.PickerSwatchRowDp) + S(12);

        // draws both pickers in this card and returns nothing; the card is already drawn
        void PaintPickers(Graphics g, Rectangle card)
        {
            var st = app.S;
            int x = card.X + S(14), w = card.Width - S(28);
            int y = card.Y + S(12);
            Centre.Text(g, "Theme", fBody, new Rectangle(x, y, w, S(20)), Theme.Text, L);
            y += S(20) + S(6);

            int gap = S(10), n = ThemeOrder.Length, each = (w - (n - 1) * gap) / n;
            for (int i = 0; i < n; i++)
            {
                var cell = new Rectangle(x + i * (each + gap), y, i == n - 1 ? w - i * (each + gap) : each, S(Theme.PickerThemeCardsDp));
                PaintThemeCard(g, cell, ThemeOrder[i], st.ThemeMode == ThemeOrder[i]);
                var m = ThemeOrder[i];
                AddHit(cell, "themecard" + i, () => PickTheme(m));
            }
            y += S(Theme.PickerThemeCardsDp) + S(14);

            Centre.Text(g, "Accent colour", fBody, new Rectangle(x, y, w, S(20)), Theme.Text, L);
            if (st.OsuMode) Centre.Text(g, "osu! Mode keeps its pink", fSmall, new Rectangle(x, y, w, S(20)), Theme.Sub, R);
            y += S(20) + S(4);
            PaintSwatches(g, new Rectangle(x, y, w, S(Theme.PickerSwatchRowDp)));
        }

        internal void PickTheme(ThemeMode m)
        {
            if (app.S.ThemeMode == m) return;
            app.S.ThemeMode = m;
            app.S.Save();
            app.RefreshAppearance();
            Invalidate();
        }

        internal void PickAccent(Color c)
        {
            string hex = Theme.Hex(Color.FromArgb(255, c));
            if (string.Equals(app.S.Accent, hex, StringComparison.OrdinalIgnoreCase)) return;
            app.S.Accent = hex;
            app.S.Save();
            app.RefreshAppearance();   // osu! Mode keeps its pink until it is turned off
            Invalidate();
        }

        void PaintThemeCard(Graphics g, Rectangle c, ThemeMode mode, bool sel)
        {
            var pal = Palette.For(mode);
            int idx = Array.IndexOf(ThemeOrder, mode);
            float h = HotT("themecard" + idx);
            float rad = S(9);
            int labelH = fSmall.Height + S(10);
            var outer = new RectangleF(c.X + 0.5f, c.Y + 0.5f, c.Width - 1, c.Height - 1);
            if (sel) Theme.Halo(g, outer, rad, Theme.Accent, S(3), 70);
            Color face = sel ? Theme.MixA(Theme.Glass(Theme.CardHi), Color.FromArgb(Theme.Glass(Theme.CardHi).A, Theme.Accent), Theme.IsLight ? 0.08 : 0.12)
                             : Theme.Between(Theme.CardSoft, Theme.CardHi, h);
            Theme.Fill(g, outer, face, rad);
            Color edge = sel ? Theme.Accent : Theme.MixA(Theme.Hairline, Theme.Sub, h * 0.6f);   // keeps the hairline see-through at rest
            Theme.Stroke(g, outer, edge, rad, sel ? Math.Max(1.5f, S(2)) : Math.Max(1, s));

            // the mini window: that theme's own page, side menu and card, with an accent switch
            var win = new RectangleF(outer.X + S(8), outer.Y + S(8), outer.Width - S(16), outer.Height - labelH - S(8));
            if (win.Width > 8 && win.Height > 8)
            {
                using (var path = Theme.Round(win, S(5)))
                {
                    var keep = g.Save();
                    g.SetClip(path, CombineMode.Intersect);
                    using (var b = new LinearGradientBrush(new RectangleF(win.X, win.Y - 1, win.Width, win.Height + 2), pal.CanvasTop, pal.CanvasBottom, 90f))
                        g.FillRectangle(b, win);
                    using (var b = new SolidBrush(pal.NavShade)) g.FillRectangle(b, win.X, win.Y, win.Width * 0.24f, win.Height);
                    g.Restore(keep);
                }
                Theme.Stroke(g, win, pal.Hairline, S(5), 1f);
                float navW = win.Width * 0.24f, lh = Math.Max(2f, S(3.5f));
                for (int k = 0; k < 3; k++)
                    Theme.Fill(g, new RectangleF(win.X + S(5), win.Y + S(8) + k * lh * 2.4f, navW - S(10), lh), k == 0 ? Theme.Accent : pal.Dim, lh / 2);
                var card = new RectangleF(win.X + navW + S(6), win.Y + S(6), win.Width - navW - S(12), win.Height - S(12));
                if (card.Width > 8 && card.Height > 8)
                {
                    Theme.Fill(g, card, pal.Card, S(4));
                    Theme.Stroke(g, card, pal.Hairline, S(4), 1f);
                    Theme.Fill(g, new RectangleF(card.X + S(6), card.Y + S(6), card.Width * 0.55f, lh), pal.Text, lh / 2);
                    Theme.Fill(g, new RectangleF(card.X + S(6), card.Y + S(6) + lh * 2.2f, card.Width * 0.38f, lh), pal.Sub, lh / 2);
                    float th = S(9), tw = S(16);
                    if (card.Height > th + S(12)) Theme.AccentFill(g, new RectangleF(card.Right - tw - S(6), card.Bottom - th - S(6), tw, th), th / 2);
                }
            }
            // the name, and a dot on the right for the chosen one, on the same middle line
            var lr = new Rectangle((int)outer.X + S(10), (int)outer.Bottom - labelH, (int)outer.Width - S(20), labelH - S(2));
            Centre.Text(g, ThemeName(mode), sel ? fBold : fSmall, lr, sel ? Theme.Text : Theme.Mix(Theme.Sub, Theme.Text, h), L);
            if (sel)
            {
                float d = S(7);
                using (var b = new SolidBrush(Theme.Accent)) g.FillEllipse(b, lr.Right - d, lr.Y + (lr.Height - d) / 2f, d, d);
            }
        }

        internal static int SelectedSwatch(Color accent)
        {
            for (int i = 0; i < Theme.Presets.Length; i++) if (Theme.Presets[i].ToArgb() == Color.FromArgb(255, accent).ToArgb()) return i;
            return Theme.Presets.Length;   // the custom circle
        }

        void PaintSwatches(Graphics g, Rectangle row)
        {
            int count = Theme.Presets.Length + 1, custom = Theme.Presets.Length;
            Color current = app.S.AccentColor;
            int selected = SelectedSwatch(current);
            bool isPreset = selected < custom;
            float cellW = Math.Min(S(Theme.PickerSwatchMaxDp), row.Width / (float)count);
            float k = cellW / S(Theme.PickerSwatchMaxDp);
            float x0 = row.X;
            for (int i = 0; i < count; i++)
            {
                var cell = new Rectangle((int)Math.Round(x0 + i * cellW), row.Y, (int)Math.Round(cellW), row.Height);
                string key = i == custom ? "swatch+" : "swatch" + i;
                bool sel = i == selected;
                float hv = HotT(key), pv = pressed == key && hover == key ? 1f : 0f;
                Color col = i == custom ? (isPreset ? Theme.CardHi : current) : Theme.Presets[i];
                var center = new PointF(cell.X + cell.Width / 2f, cell.Y + cell.Height / 2f + pv * 0.7f * s);
                float ring = Math.Max(sel ? 1f : 0f, hv * 0.75f);
                if (ring > 0.02f)
                {
                    float outerR = (13.6f + 1.8f * ring - 0.5f * pv) * s * k;
                    Color rc = Theme.Mix(Theme.Mix(Theme.Card, Theme.Text, 0.35f), Theme.Text, sel ? 1f : 0f);
                    float pw = Math.Max(1.5f, 1.8f * s * k);
                    using (var pen = new Pen(Color.FromArgb((int)Math.Round(255 * Math.Min(1, ring)), rc), pw))
                        g.DrawEllipse(pen, center.X - outerR + pw / 2, center.Y - outerR + pw / 2, 2 * outerR - pw, 2 * outerR - pw);
                }
                float r = (10.8f + 1.2f * hv - 0.8f * pv) * s * k;
                var dr = new RectangleF(center.X - r, center.Y - r, 2 * r, 2 * r);
                if (i == custom && isPreset)
                {
                    using (var b = new SolidBrush(Theme.Glass(Theme.Between(Theme.CardHi, Theme.CardHover, hv)))) g.FillEllipse(b, dr);
                    using (var p = new Pen(Theme.Hairline, Math.Max(1, s))) g.DrawEllipse(p, dr);
                    DrawPlus(g, center, r * 0.45f, Theme.Mix(Theme.Sub, Theme.Text, hv));
                }
                else
                {
                    if (hv > 0.05f) Theme.Halo(g, dr, r, col, S(2.5f) * k, (int)(60 * hv));
                    Theme.AccentFill(g, dr, r, 0, 255, col);
                }
                int idx = i;
                AddHit(cell, key, () => ChooseSwatch(idx), null, i == custom ? "Custom colour" : Theme.PresetNames[i]);
            }
        }

        // a plus drawn on the pixel grid, so it sits dead centre at every zoom (a font's + rides low)
        void DrawPlus(Graphics g, PointF c, float half, Color col)
        {
            float cx = (float)Math.Round(c.X), cy = (float)Math.Round(c.Y);
            using (var p = new Pen(col, Math.Max(1.25f, 1.5f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawLine(p, cx - half, cy, cx + half, cy);
                g.DrawLine(p, cx, cy - half, cx, cy + half);
            }
        }

        internal void ChooseSwatch(int i)
        {
            int custom = Theme.Presets.Length;
            if (i < 0 || i > custom) return;
            if (i < custom) { PickAccent(Theme.Presets[i]); return; }
            Color start = app.S.AccentColor;
            Color? got;
            if (AskCustomAccent != null) got = AskCustomAccent(start);
            else
            {
                hover = pressed = null;
                using (var dlg = new ColourDialog(start, s)) got = dlg.ShowDialog(this) == DialogResult.OK ? dlg.Value : (Color?)null;
            }
            if (got != null) PickAccent(got.Value);
            else Invalidate();
        }
    }

    // a small double-buffered control drawn by hand, at the panel's scale
    class PourCtl : Control
    {
        protected readonly float s;
        protected int S(float v) => (int)Math.Round(v * s);
        public PourCtl(float scale)
        {
            s = scale;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }
    }

    // Pour's own dark colour picker (as in Fizz, Echoa and Tonic): a saturation and brightness square, a hue bar, the old
    // and new colour side by side (click the old half to go back), a hex box and the family colours. Enter or OK keeps
    // it, Esc or Cancel doesn't.
    sealed class ColourDialog : Form
    {
        readonly float s;
        readonly Color initial;
        readonly ColourPad pad;
        readonly TextBox hex;
        readonly Panel hexFrame;
        readonly SwatchStrip strip;
        readonly Preview preview;
        readonly FlatBtn okBtn, cancelBtn;
        bool settingHex;
        public Color Value => pad.Value;
        int S(float v) => (int)Math.Round(v * s);

        public ColourDialog(Color start, float scale)
        {
            s = Math.Max(0.5f, scale);
            initial = Color.FromArgb(255, start);
            Text = "Pick a colour";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ShowIcon = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            ClientSize = new Size(S(460), S(386));
            KeyPreview = true;
            var boxFont = Theme.Ui(Weight.Medium, 10f, s);

            pad = new ColourPad(s) { Location = new Point(S(24), S(22)), Size = new Size(S(412), S(200)), BackColor = Theme.Bg };
            pad.Value = initial;
            preview = new Preview(s) { Location = new Point(S(24), S(238)), Size = new Size(S(96), S(36)), Old = initial, BackColor = Theme.Bg };
            hexFrame = new Panel { Bounds = new Rectangle(S(129), S(235), S(146), S(42)), BackColor = Theme.Bg };   // room round the box for its glow
            hex = new TextBox
            {
                BorderStyle = BorderStyle.None,
                BackColor = Theme.Field,
                ForeColor = Theme.Text,
                Font = boxFont,
                MaxLength = 7,
                Location = new Point(S(15), (S(42) - boxFont.Height) / 2),
                Width = S(116),
            };
            hexFrame.Controls.Add(hex);
            hexFrame.Paint += (o, e) =>
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Theme.Bg);
                // a real text box, so it gets Pour's field look with the accent glow while the caret is in it
                Theme.FieldBox(g, new RectangleF(S(3), S(3), hexFrame.Width - S(6), hexFrame.Height - S(6)), S(7), s, hex.Focused);
            };
            hex.GotFocus += (o, e) => hexFrame.Invalidate();
            hex.LostFocus += (o, e) => hexFrame.Invalidate();
            strip = new SwatchStrip(s) { Location = new Point(S(24), S(290)), Size = new Size(S(412), S(30)), BackColor = Theme.Bg };
            cancelBtn = new FlatBtn("Cancel", s, false) { Bounds = new Rectangle(S(254), S(338), S(88), S(32)), BackColor = Theme.Bg };
            okBtn = new FlatBtn("OK", s, true) { Bounds = new Rectangle(S(348), S(338), S(88), S(32)), BackColor = Theme.Bg };
            cancelBtn.Click += (o, e) => { DialogResult = DialogResult.Cancel; Close(); };
            okBtn.Click += (o, e) => { DialogResult = DialogResult.OK; Close(); };
            Controls.Add(pad); Controls.Add(preview); Controls.Add(hexFrame); Controls.Add(strip); Controls.Add(cancelBtn); Controls.Add(okBtn);

            pad.Changed += () => { ShowHex(); preview.New = pad.Value; strip.Now = pad.Value; };
            preview.Back += () => pad.Value = initial;
            strip.Picked += c => pad.Value = c;
            hex.TextChanged += (o, e) =>
            {
                if (!settingHex && Theme.TryHex(Hexed(hex.Text), out var c)) { pad.SetQuiet(c); preview.New = c; strip.Now = c; }
            };
            KeyDown += (o, e) =>
            {
                if (e.KeyCode == Keys.Enter) { DialogResult = DialogResult.OK; Close(); e.Handled = e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); e.Handled = e.SuppressKeyPress = true; }
            };
            ShowHex();
            preview.New = initial; strip.Now = initial;
        }

        static string Hexed(string t) { t = (t ?? "").Trim(); return t.StartsWith("#") ? t : "#" + t; }
        void ShowHex()
        {
            settingHex = true;
            try { hex.Text = Theme.Hex(pad.Value); hex.SelectionStart = hex.Text.Length; }
            finally { settingHex = false; }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { Theme.ApplyWindowChrome(Handle); } catch (Exception ex) { Log.Crash(ex); }
        }

        internal void TypeHexForTest(string t) => hex.Text = t;
        internal void PickSwatchForTest(int i) => strip.Choose(i);
        internal void DragForTest(PointF svFraction, float hueFraction) => pad.SetFractions(svFraction, hueFraction);
        internal void BackForTest() => pad.Value = initial;

        // old | new, side by side
        sealed class Preview : PourCtl
        {
            public Color Old;
            Color now;
            public Color New { get => now; set { now = value; Invalidate(); } }
            public event Action Back;
            public Preview(float scale) : base(scale) { Cursor = Cursors.Hand; }
            protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); if (e.Button == MouseButtons.Left && e.X < Width / 2) Back?.Invoke(); }
            protected override void OnPaint(PaintEventArgs e)
            {
                if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(BackColor);
                var r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
                using (var path = Theme.Round(r, S(8)))
                {
                    var keep = g.Save();
                    g.SetClip(path);
                    using (var b = new SolidBrush(Old)) g.FillRectangle(b, 0, 0, Width / 2f, Height);
                    using (var b = new SolidBrush(now)) g.FillRectangle(b, Width / 2f, 0, Width / 2f, Height);
                    g.Restore(keep);
                }
                Theme.Stroke(g, r, Theme.Hairline, S(8), Math.Max(1, s));
            }
        }

        // the family colours, smaller, inside the dialog
        sealed class SwatchStrip : PourCtl
        {
            Color now;
            public Color Now { get => now; set { now = value; Invalidate(); } }
            public event Action<Color> Picked;
            int hover = -1;
            public SwatchStrip(float scale) : base(scale) { Cursor = Cursors.Hand; }
            float CellW => Width / (float)Theme.Presets.Length;
            RectangleF Disc(int i)
            {
                float d = Math.Min(CellW - S(8), Height - S(8));
                return new RectangleF(i * CellW + (CellW - d) / 2f, (Height - d) / 2f, d, d);
            }
            int Hit(Point p) { int i = (int)(p.X / CellW); return i >= 0 && i < Theme.Presets.Length ? i : -1; }
            public void Choose(int i) { if (i < 0 || i >= Theme.Presets.Length) return; Picked?.Invoke(Theme.Presets[i]); }
            protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); int h = Hit(e.Location); if (h != hover) { hover = h; Invalidate(); } }
            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = -1; Invalidate(); }
            protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); if (e.Button == MouseButtons.Left) Choose(Hit(e.Location)); }
            protected override void OnPaint(PaintEventArgs e)
            {
                if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(BackColor);
                for (int i = 0; i < Theme.Presets.Length; i++)
                {
                    var d = Disc(i);
                    var c = Theme.Presets[i];
                    bool on = c.ToArgb() == now.ToArgb();
                    if (on || i == hover)
                        using (var pen = new Pen(on ? Theme.Text : Theme.Sub, Math.Max(1.5f, S(1.6f))))
                            g.DrawEllipse(pen, d.X - S(2.5f), d.Y - S(2.5f), d.Width + S(5), d.Height + S(5));
                    Theme.AccentFill(g, d, d.Width / 2, 0, 255, c);
                }
            }
        }
    }

    // the dialog's Cancel and OK
    sealed class FlatBtn : PourCtl
    {
        readonly bool primary;
        bool hot, down;
        public FlatBtn(string text, float scale, bool primary) : base(scale)
        {
            Text = text;
            this.primary = primary;
            Cursor = Cursors.Hand;
            Font = Theme.Ui(Weight.Bold, 10f, scale);
        }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hot = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hot = down = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); down = e.Button == MouseButtons.Left; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); down = false; Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);
            var r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            if (primary) Theme.AccentFill(g, r, S(8), down ? -0.6 : hot ? 1 : 0);
            else
            {
                Color fill = down ? Theme.Selected : hot ? Theme.CardHover : Theme.Card;
                using (var p = Theme.Round(r, S(8))) using (var b = new SolidBrush(fill)) g.FillPath(b, p);
                Theme.Stroke(g, r, Theme.Hairline, S(8), Math.Max(1, s));
            }
            Centre.Text(g, Text, Font, ClientRectangle, primary ? Theme.OnAccent : Theme.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }
    }

    // the saturation and brightness square and the hue bar beside it
    sealed class ColourPad : PourCtl
    {
        float hue, sat, val;
        Bitmap svCache, hueCache;
        float svHue = -1;
        Size svSize, hueSize;
        int drag;   // 1 the square, 2 the hue bar
        public event Action Changed;
        public ColourPad(float scale) : base(scale) { Cursor = Cursors.Hand; }
        public Color Value { get => FromHsv(hue, sat, val); set { ToHsv(value, out hue, out sat, out val); Invalidate(); Changed?.Invoke(); } }
        public void SetQuiet(Color c) { ToHsv(c, out hue, out sat, out val); Invalidate(); }
        public void SetFractions(PointF sv, float h) { sat = Clamp01(sv.X); val = 1 - Clamp01(sv.Y); hue = Clamp01(h) * 359.999f; Invalidate(); Changed?.Invoke(); }
        Rectangle SvRect => new Rectangle(0, 0, Math.Max(1, Width - S(46)), Math.Max(1, Height));
        Rectangle HueRect => new Rectangle(Width - S(30), 0, S(30), Math.Max(1, Height));
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (SvRect.Contains(e.Location)) { drag = 1; PickSv(e.Location); Capture = true; }
            else if (HueRect.Contains(e.Location)) { drag = 2; PickHue(e.Y); Capture = true; }
        }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (drag == 1) PickSv(e.Location); else if (drag == 2) PickHue(e.Y); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); drag = 0; Capture = false; }
        void PickSv(Point p)
        {
            var r = SvRect;
            sat = Clamp01((p.X - r.X) / (float)Math.Max(1, r.Width - 1));
            val = 1f - Clamp01((p.Y - r.Y) / (float)Math.Max(1, r.Height - 1));
            Invalidate(); Changed?.Invoke();
        }
        void PickHue(int y)
        {
            var r = HueRect;
            hue = Clamp01((y - r.Y) / (float)Math.Max(1, r.Height - 1)) * 359.999f;
            Invalidate(); Changed?.Invoke();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            try
            {
                var g = e.Graphics;
                g.Clear(BackColor);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var sv = SvRect; var hr = HueRect;
                EnsureSv(sv.Size); EnsureHue(hr.Size);
                Clipped(g, sv, S(8), svCache);
                Clipped(g, hr, S(6), hueCache);
                float cx = sv.X + sat * (sv.Width - 1), cy = sv.Y + (1 - val) * (sv.Height - 1), rr = S(7);
                using (var p1 = new Pen(Color.FromArgb(160, 0, 0, 0), S(3))) g.DrawEllipse(p1, cx - rr, cy - rr, rr * 2, rr * 2);
                using (var p2 = new Pen(Color.White, Math.Max(1.5f, S(1.6f)))) g.DrawEllipse(p2, cx - rr, cy - rr, rr * 2, rr * 2);
                float hy = hr.Y + hue / 360f * (hr.Height - 1);
                var knob = new RectangleF(hr.X - S(3), hy - S(3), hr.Width + S(6), S(6));
                using (var p = Theme.Round(knob, S(3))) using (var b = new SolidBrush(Color.White)) g.FillPath(b, p);
                Theme.Stroke(g, knob, Color.FromArgb(140, 0, 0, 0), S(3));
            }
            catch (Exception ex) { Log.Crash(ex); }
        }
        void Clipped(Graphics g, Rectangle r, float rad, Bitmap b)
        {
            using (var path = Theme.Round(r, rad))
            {
                var keep = g.Save();
                g.SetClip(path);
                g.DrawImageUnscaled(b, r.Location);
                g.Restore(keep);
            }
            Theme.Stroke(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), Theme.Hairline, rad, 1f);
        }
        void EnsureSv(Size size)
        {
            if (svCache != null && svHue == hue && svSize == size) return;
            svCache?.Dispose();
            int w = Math.Max(1, size.Width), h = Math.Max(1, size.Height);
            svCache = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            var data = svCache.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                var row = new int[w];
                for (int y = 0; y < h; y++)
                {
                    float v = 1f - y / (float)Math.Max(1, h - 1);
                    for (int x = 0; x < w; x++) row[x] = FromHsv(hue, x / (float)Math.Max(1, w - 1), v).ToArgb();
                    Marshal.Copy(row, 0, data.Scan0 + y * data.Stride, w);
                }
            }
            finally { svCache.UnlockBits(data); }
            svHue = hue; svSize = size;
        }
        void EnsureHue(Size size)
        {
            if (hueCache != null && hueSize == size) return;
            hueCache?.Dispose();
            int w = Math.Max(1, size.Width), h = Math.Max(1, size.Height);
            hueCache = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(hueCache))
                for (int y = 0; y < h; y++)
                    using (var p = new Pen(FromHsv(y / (float)Math.Max(1, h - 1) * 359.999f, 1, 1))) g.DrawLine(p, 0, y, w, y);
            hueSize = size;
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) { svCache?.Dispose(); svCache = null; hueCache?.Dispose(); hueCache = null; }
            base.Dispose(disposing);
        }

        static float Clamp01(float v) => v < 0 ? 0 : v > 1 ? 1 : v;
        public static void ToHsv(Color c, out float h, out float s, out float v)
        {
            float r = c.R / 255f, g = c.G / 255f, b = c.B / 255f;
            float max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
            v = max;
            s = max <= 0 ? 0 : d / max;
            if (d <= 0) { h = 0; return; }
            if (max == r) h = 60f * (((g - b) / d) % 6f);
            else if (max == g) h = 60f * ((b - r) / d + 2f);
            else h = 60f * ((r - g) / d + 4f);
            if (h < 0) h += 360f;
            if (h >= 360f) h -= 360f;
        }
        public static Color FromHsv(float h, float s, float v)
        {
            h = ((h % 360f) + 360f) % 360f;
            s = Clamp01(s); v = Clamp01(v);
            float c = v * s, x = c * (1 - Math.Abs((h / 60f) % 2f - 1)), m = v - c;
            float r, g, b;
            if (h < 60) { r = c; g = x; b = 0; }
            else if (h < 120) { r = x; g = c; b = 0; }
            else if (h < 180) { r = 0; g = c; b = x; }
            else if (h < 240) { r = 0; g = x; b = c; }
            else if (h < 300) { r = x; g = 0; b = c; }
            else { r = c; g = 0; b = x; }
            int B(float f) { int i = (int)Math.Round(f * 255f); return i < 0 ? 0 : i > 255 ? 255 : i; }
            return Color.FromArgb(255, B(r + m), B(g + m), B(b + m));
        }
    }
}
