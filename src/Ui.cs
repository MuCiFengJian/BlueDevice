using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace BlueDevice
{
    /// <summary>深色主题与绘图工具。</summary>
    public static class Ui
    {
        public static readonly Color Bg = ColorTranslator.FromHtml("#101216");
        public static readonly Color Surface = ColorTranslator.FromHtml("#181B21");
        public static readonly Color Card = ColorTranslator.FromHtml("#1D2129");
        public static readonly Color CardHover = ColorTranslator.FromHtml("#232833");
        public static readonly Color Stroke = ColorTranslator.FromHtml("#2A3040");
        public static readonly Color Text = ColorTranslator.FromHtml("#E9EDF5");
        public static readonly Color Dim = ColorTranslator.FromHtml("#8B93A7");
        public static readonly Color Faint = ColorTranslator.FromHtml("#5E6779");
        public static readonly Color Accent = ColorTranslator.FromHtml("#4C8DFF");
        public static readonly Color AccentDim = ColorTranslator.FromHtml("#2E4F8F");
        public static readonly Color Good = ColorTranslator.FromHtml("#35D07F");
        public static readonly Color Warn = ColorTranslator.FromHtml("#F5B942");
        public static readonly Color Bad = ColorTranslator.FromHtml("#FF5F5F");

        // 连接方式配色：蓝牙蓝、BLE 青、2.4G 橙、USB 紫、内置灰
        public static readonly Color LinkBt = ColorTranslator.FromHtml("#5B9BFF");
        public static readonly Color LinkBle = ColorTranslator.FromHtml("#2ED3C6");
        public static readonly Color LinkRecv = ColorTranslator.FromHtml("#FFB020");
        public static readonly Color LinkUsb = ColorTranslator.FromHtml("#A98BFF");
        public static readonly Color LinkBoard = ColorTranslator.FromHtml("#7C8698");

        public static Color LinkColor(LinkKind k)
        {
            switch (k)
            {
                case LinkKind.BluetoothClassic: return LinkBt;
                case LinkKind.BluetoothLe: return LinkBle;
                case LinkKind.Receiver: return LinkRecv;
                case LinkKind.Usb: return LinkUsb;
                case LinkKind.Onboard: return LinkBoard;
                default: return Faint;
            }
        }

        public static readonly string FontUI = "Microsoft YaHei UI";

        /// <summary>系统 DPI 缩放系数（96 DPI = 1.0）。</summary>
        public static float Scale = 1f;

        public static void InitScale()
        {
            try
            {
                using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
                    Scale = g.DpiX / 96f;
            }
            catch { }
            if (Scale < 1f) Scale = 1f;
            if (Scale > 2.5f) Scale = 2.5f;
        }

        public static int S(int v)
        {
            return (int)Math.Round(v * Scale);
        }

        public static float Sf(float v)
        {
            return v * Scale;
        }

        public static Font F(float px)
        {
            return new Font(FontUI, px * Scale, FontStyle.Regular, GraphicsUnit.Pixel);
        }

        public static Font F(float px, FontStyle style)
        {
            return new Font(FontUI, px * Scale, style, GraphicsUnit.Pixel);
        }

        public static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            GraphicsPath p = new GraphicsPath();
            float d = radius * 2f;
            if (d <= 0f) { p.AddRectangle(r); return p; }
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void Fill(Graphics g, Color c, RectangleF r, float radius)
        {
            using (GraphicsPath p = RoundRect(r, radius))
            using (SolidBrush b = new SolidBrush(c))
                g.FillPath(b, p);
        }

        public static void DrawRect(Graphics g, Color c, RectangleF r, float radius, float width)
        {
            RectangleF rr = new RectangleF(r.X + width / 2f, r.Y + width / 2f, r.Width - width, r.Height - width);
            using (GraphicsPath p = RoundRect(rr, radius))
            using (Pen pen = new Pen(c, width))
                g.DrawPath(pen, p);
        }

        /// <summary>
        /// 无法获取电量的设备专用「进度条」：虚线空心轨道。
        /// 与实心电量条一眼区分开——不显示电量 ≠ 电量为 0。
        /// </summary>
        public static void DrawNoBatteryTrack(Graphics g, RectangleF r, float radius)
        {
            RectangleF rr = new RectangleF(r.X + 1f, r.Y + 1f, r.Width - 2f, r.Height - 2f);
            using (GraphicsPath p = RoundRect(rr, radius))
            using (Pen pen = new Pen(Color.FromArgb(170, 96, 110, 138), 1.3f))
            {
                pen.DashStyle = System.Drawing.Drawing2D.DashStyle.Dash;
                g.DrawPath(pen, p);
            }
        }

        public static void DrawText(Graphics g, string s, Font f, Color c, RectangleF r,
            StringAlignment h = StringAlignment.Near, StringAlignment v = StringAlignment.Center)
        {
            using (Brush b = new SolidBrush(c))
            using (StringFormat sf = new StringFormat())
            {
                sf.Alignment = h;
                sf.LineAlignment = v;
                sf.Trimming = StringTrimming.EllipsisCharacter;
                sf.FormatFlags = StringFormatFlags.NoWrap;
                g.DrawString(s, f, b, r, sf);
            }
        }

        /// <summary>按像素宽度截断并加省略号。</summary>
        public static string Trim(Graphics g, string s, Font f, float maxWidth)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if (g.MeasureString(s, f).Width <= maxWidth) return s;
            string cur = s;
            while (cur.Length > 1 && g.MeasureString(cur + "…", f).Width > maxWidth)
                cur = cur.Substring(0, cur.Length - 1);
            return cur + "…";
        }

        public static Color BatteryColor(int pct, int threshold)
        {
            if (pct <= 10) return Bad;
            if (pct <= threshold) return Warn;
            return Good;
        }

        /// <summary>离线设备的电量进度色：灰色。</summary>
        public static readonly Color OffBar = ColorTranslator.FromHtml("#4A5163");

        /// <summary>充电状态强调色（黄色）。</summary>
        public static readonly Color Charge = ColorTranslator.FromHtml("#FFC53D");

        /// <summary>无法获取电量设备的统一提示（Xbox 手柄 / U 盘 / 未开放电量通道的设备）。</summary>
        public const string NoBatteryHint = "由于限制暂时无法获取电量";

        /// <summary>设备不支持电量推送（Notify）时的统一提示：充电状态无从得知。</summary>
        public const string ChargeUnavailableHint = "设备原因无法获取充电状态";

        /// <summary>
        /// 电量进度颜色：连接且充电中黄色，已连接绿色（实时值），未连接灰色（只是上次上报的旧值）。
        /// 充电色必须以「已连接」为前提：设备关机/断开后充电标志可能残留到下一轮采样，
        /// 若只看 charging 会留下关不掉的黄色进度条。
        /// </summary>
        public static Color ChargeColor(bool connected, bool charging)
        {
            if (connected && charging) return Charge;
            return connected ? Good : OffBar;
        }

        /// <summary>画一枚闪电（充电标志）。给定外接矩形，内部按比例填充。</summary>
        public static void DrawBolt(Graphics g, RectangleF r, Color c)
        {
            PointF[] pts = new PointF[]
            {
                new PointF(r.X + r.Width * 0.60f, r.Y),
                new PointF(r.X + r.Width * 0.14f, r.Y + r.Height * 0.58f),
                new PointF(r.X + r.Width * 0.45f, r.Y + r.Height * 0.58f),
                new PointF(r.X + r.Width * 0.34f, r.Y + r.Height),
                new PointF(r.X + r.Width * 0.86f, r.Y + r.Height * 0.40f),
                new PointF(r.X + r.Width * 0.53f, r.Y + r.Height * 0.40f),
                new PointF(r.X + r.Width * 0.74f, r.Y),
            };
            using (SolidBrush b = new SolidBrush(c))
                g.FillPolygon(b, pts);
        }

        public static void ApplyDarkTitle(IntPtr hwnd)
        {
            Native.EnableDarkTitleBar(hwnd);
            Native.EnableRoundCorners(hwnd);
        }
    }

    // ------------------------------------------------------------------ 开关

    public class Switch : Control
    {
        private bool _checked;
        private bool _hover;

        public event EventHandler CheckedChanged;

        public Switch()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Size = new Size(Ui.S(44), Ui.S(24));
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        public bool Checked
        {
            get { return _checked; }
            set
            {
                if (_checked == value) return;
                _checked = value;
                Invalidate();
                if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
            }
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnClick(EventArgs e)
        {
            Checked = !Checked;
            base.OnClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            RectangleF track = new RectangleF(1, 2, Width - 2, Height - 4);
            Color on = _checked ? Ui.Accent : ColorTranslator.FromHtml("#39404F");
            if (_hover) on = _checked ? ColorTranslator.FromHtml("#5F9BFF") : ColorTranslator.FromHtml("#454E60");
            Ui.Fill(g, on, track, track.Height / 2f);

            float d = track.Height - 6;
            float x = _checked ? track.Right - d - 3 : track.X + 3;
            using (SolidBrush b = new SolidBrush(Color.White))
                g.FillEllipse(b, x, track.Y + 3, d, d);
        }
    }

    // ------------------------------------------------------------------ 分段选择

    public class Segmented : Control
    {
        private string[] _items = new string[0];
        private int _index;
        private int _hover = -1;

        public event EventHandler SelectedIndexChanged;

        public Segmented()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Height = Ui.S(30);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        public string[] Items
        {
            get { return _items; }
            set { _items = value ?? new string[0]; Invalidate(); }
        }

        public int SelectedIndex
        {
            get { return _index; }
            set
            {
                if (value < 0) value = 0;
                if (_items.Length > 0 && value >= _items.Length) value = _items.Length - 1;
                if (_index == value) return;
                _index = value;
                Invalidate();
                if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
            }
        }

        private RectangleF ItemRect(int i)
        {
            float w = (Width - 6f) / Math.Max(1, _items.Length);
            return new RectangleF(3 + i * w, 3, w, Height - 6);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int idx = -1;
            for (int i = 0; i < _items.Length; i++)
                if (ItemRect(i).Contains(e.Location)) idx = i;
            if (idx != _hover) { _hover = idx; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnClick(EventArgs e)
        {
            for (int i = 0; i < _items.Length; i++)
                if (ItemRect(i).Contains(PointToClient(Cursor.Position))) { SelectedIndex = i; break; }
            base.OnClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            Ui.Fill(g, ColorTranslator.FromHtml("#232833"), new RectangleF(0, 0, Width, Height), 8);

            using (Font f = Ui.F(12f, FontStyle.Regular))
            {
                for (int i = 0; i < _items.Length; i++)
                {
                    RectangleF r = ItemRect(i);
                    if (i == _index) Ui.Fill(g, Ui.Accent, r, 6.5f);
                    else if (i == _hover) Ui.Fill(g, ColorTranslator.FromHtml("#2C3342"), r, 6.5f);
                    Ui.DrawText(g, _items[i], f, i == _index ? Color.White : Ui.Dim, r,
                        StringAlignment.Center, StringAlignment.Center);
                }
            }
        }
    }

    // ------------------------------------------------------------------ 数值步进

    public class Stepper : Control
    {
        private int _value = 10, _min, _max = 100, _step = 1;
        private string _suffix = "";
        private int _hover = -1;

        public event EventHandler ValueChanged;

        public Stepper()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Height = Ui.S(30);
            Width = Ui.S(110);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        public int Value
        {
            get { return _value; }
            set
            {
                int v = Math.Max(_min, Math.Min(_max, value));
                if (v == _value) return;
                _value = v;
                Invalidate();
                if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
            }
        }

        public int Minimum { get { return _min; } set { _min = value; Invalidate(); } }
        public int Maximum { get { return _max; } set { _max = value; Invalidate(); } }
        public int Step { get { return _step; } set { _step = Math.Max(1, value); } }
        public string Suffix { get { return _suffix; } set { _suffix = value ?? ""; Invalidate(); } }

        private RectangleF Minus { get { return new RectangleF(0, 0, Ui.S(30), Height); } }
        private RectangleF Plus { get { return new RectangleF(Width - Ui.S(30), 0, Ui.S(30), Height); } }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int h = -1;
            if (Minus.Contains(e.Location)) h = 0;
            else if (Plus.Contains(e.Location)) h = 1;
            if (h != _hover) { _hover = h; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnClick(EventArgs e)
        {
            Point p = PointToClient(Cursor.Position);
            if (Minus.Contains(p)) Value = _value - _step;
            else if (Plus.Contains(p)) Value = _value + _step;
            base.OnClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            Ui.Fill(g, ColorTranslator.FromHtml("#232833"), new RectangleF(0, 0, Width, Height), 8);
            using (Font fSign = Ui.F(15f))
            using (Font fs = Ui.F(13f))
            using (Font fPlus = Ui.F(14f))
            {
                Ui.DrawText(g, "−", fSign, _hover == 0 ? Ui.Text : Ui.Dim, Minus, StringAlignment.Center, StringAlignment.Center);
                Ui.DrawText(g, _value + _suffix, fs, Ui.Text,
                    new RectangleF(Ui.S(30), 0, Width - Ui.S(60), Height), StringAlignment.Center, StringAlignment.Center);
                Ui.DrawText(g, "+", fPlus, _hover == 1 ? Ui.Text : Ui.Dim, Plus, StringAlignment.Center, StringAlignment.Center);
            }
        }
    }

    // ------------------------------------------------------------------ 设置行

    public class SettingRow : Control
    {
        public string Title = "";
        public string Desc = "";
        public Control Attached;

        public SettingRow()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Height = Ui.S(46);
            SetStyle(ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        public void Attach(Control right)
        {
            Attached = right;
            Controls.Add(right);
            PlaceChild();
        }

        public void PlaceChild()
        {
            if (Attached == null) return;
            Attached.Location = new Point(Width - Attached.Width - 2, (Height - Attached.Height) / 2);
        }

        protected override void OnResize(EventArgs e) { PlaceChild(); base.OnResize(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            float textW = (Attached == null ? Width : Width - Attached.Width - Ui.S(10)) - Ui.S(4);
            if (string.IsNullOrEmpty(Desc))
            {
                using (Font f = Ui.F(13f))
                    Ui.DrawText(g, Title, f, Ui.Text, new RectangleF(0, 0, textW, Height));
            }
            else
            {
                // 紧凑两行：标题 + 说明（适配 38px 行高）
                using (Font f = Ui.F(12.5f))
                    Ui.DrawText(g, Title, f, Ui.Text, new RectangleF(0, Ui.S(3), textW, Ui.S(17)));
                using (Font f = Ui.F(11f))
                    Ui.DrawText(g, Desc, f, Ui.Faint, new RectangleF(0, Ui.S(21), textW, Ui.S(15)));
            }

            using (Pen p = new Pen(ColorTranslator.FromHtml("#232833"), 1))
                g.DrawLine(p, 0, Height - 1, Width, Height - 1);
        }
    }
}
