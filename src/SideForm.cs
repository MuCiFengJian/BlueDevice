using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Text;
using System.Windows.Forms;

namespace BlueDevice
{
    /// <summary>
    /// 贴边 / 悬浮的窄条（类似火绒的悬浮条）：平时只有一条窄窄的电量数显，
    /// 鼠标悬停才展开显示设备名、状态和电量条；按住可以拖到屏幕任意位置，位置会被记住。
    /// 单击展开控制面板，右键有菜单。
    /// </summary>
    public class SideForm : Form
    {
        // 常态（竖直细条）与悬停展开两种尺寸
        private const int NW = 30, NH = 128;
        private const int EW = 76, EH = 160;

        private readonly TrayApp _app;
        private bool _expanded;      // 悬停展开中
        private float _scale = 1f;

        private Rectangle _rest;     // 常态矩形（屏幕坐标）
        private bool _down, _dragging;
        private Point _downScreen, _downLoc;
        private Rectangle _downRest;

        /// <summary>停靠边：left / right（仅在没有自由位置时使用）。</summary>
        public string Edge = "right";

        public SideForm(TrayApp app)
        {
            _app = app;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = Ui.Bg;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            Text = "BlueDevice 侧栏";
            try { Icon = IconFactory.AppIcon(); } catch { }

            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

            _scale = Ui.Scale <= 0.01f ? 1f : Ui.Scale;
            _rest = DefaultRest(Edge);
            Apply();

            _app.DevicesUpdated += delegate { if (!IsDisposed) Invalidate(); };
        }

        // ------------------------------------------------------------ 位置

        private int SW { get { return Ui.S(NW); } }
        private int SH { get { return Ui.S(NH); } }

        private static Rectangle DefaultRest(string edge)
        {
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            int w = Ui.S(NW), h = Ui.S(NH);
            int x = edge == "left" ? wa.X + Ui.S(6) : wa.Right - w - Ui.S(6);
            int y = wa.Y + (wa.Height - h) / 2;
            return new Rectangle(x, y, w, h);
        }

        /// <summary>悬停展开状态（截图自检时可直接切换）。</summary>
        public bool Expanded
        {
            get { return _expanded; }
            set { SetExpanded(value); }
        }

        /// <summary>按配置恢复位置：拖动过的用记忆坐标，否则贴到 remembered 的边。</summary>
        public void Restore(Config cfg)
        {
            Edge = string.Equals(cfg.SideDock, "left", StringComparison.OrdinalIgnoreCase) ? "left" : "right";
            if (cfg.SideX >= 0 && cfg.SideY >= 0)
                _rest = new Rectangle(cfg.SideX, cfg.SideY, SW, SH);
            else
                _rest = DefaultRest(Edge);
            _rest = ClampRest(_rest);
            _expanded = false;
            Apply();
        }

        /// <summary>贴到指定屏幕边缘的中间位置（右键菜单 / 拖到边缘收起）。</summary>
        public void DockTo(string edge)
        {
            Edge = string.Equals(edge, "left", StringComparison.OrdinalIgnoreCase) ? "left" : "right";
            _rest = DefaultRest(Edge);
            _expanded = false;
            Apply();
        }

        /// <summary>记住当前常态位置。</summary>
        public void SavePosition(Config cfg)
        {
            cfg.SideX = _rest.X;
            cfg.SideY = _rest.Y;
            cfg.SideDock = Edge;
        }

        /// <summary>把窄条完整收回屏幕工作区（拖动松手 / 恢复配置时用）。</summary>
        private static Rectangle ClampRest(Rectangle r)
        {
            Rectangle wa = Screen.FromRectangle(r).WorkingArea;
            if (wa.Width <= 0) wa = Screen.PrimaryScreen.WorkingArea;
            r.X = Math.Max(wa.Left, Math.Min(r.X, wa.Right - r.Width));
            r.Y = Math.Max(wa.Top, Math.Min(r.Y, wa.Bottom - r.Height));
            return r;
        }

        /// <summary>悬停展开后的矩形：以常态矩形为中心放大，并夹在屏幕工作区内（一定仍包含常态矩形）。</summary>
        private Rectangle ExpandedRect()
        {
            int w = Ui.S(EW), h = Ui.S(EH);
            Rectangle wa = Screen.FromRectangle(_rest).WorkingArea;
            if (wa.Width <= 0) wa = Screen.PrimaryScreen.WorkingArea;
            int x = _rest.X + _rest.Width / 2 - w / 2;
            int y = _rest.Y + _rest.Height / 2 - h / 2;
            x = Math.Max(wa.Left, Math.Min(x, wa.Right - w));
            y = Math.Max(wa.Top, Math.Min(y, wa.Bottom - h));
            return new Rectangle(x, y, w, h);
        }

        private void Apply()
        {
            Bounds = _expanded ? ExpandedRect() : _rest;
            ApplyRegion();
        }

        private void ApplyRegion()
        {
            _scale = Ui.Scale <= 0.01f ? 1f : Ui.Scale;
            using (GraphicsPath p = Ui.RoundRect(new RectangleF(0, 0, Width, Height), Ui.Sf(12)))
                Region = new Region(p);
            Invalidate();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Apply();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Apply();        // WinForms 在 OnLoad 期间会再缩放一次，这里定死尺寸与位置
        }

        private Font LF(float px)
        {
            return Ui.F(px / _scale);
        }

        private Font LF(float px, FontStyle s)
        {
            return Ui.F(px / _scale, s);
        }

        // ------------------------------------------------------------ 悬停 / 拖动

        private void SetExpanded(bool on)
        {
            if (_expanded == on) return;
            _expanded = on;
            Apply();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            Cursor = Cursors.Hand;
            if (!_down) SetExpanded(true);
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (!_down && !_dragging)
            {
                Cursor = Cursors.Default;
                SetExpanded(false);
                Invalidate();
            }
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                _down = true;
                _dragging = false;
                _downScreen = Cursor.Position;
                _downLoc = Location;
                _downRest = _rest;
                Capture = true;
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_down)
            {
                Point p = Cursor.Position;
                int dx = p.X - _downScreen.X;
                int dy = p.Y - _downScreen.Y;
                if (!_dragging && Math.Abs(dx) + Math.Abs(dy) > 4)
                {
                    _dragging = true;
                    Cursor = Cursors.SizeAll;
                }
                if (_dragging)
                {
                    Rectangle wa = Screen.FromPoint(p).WorkingArea;
                    int x = _downLoc.X + dx;
                    int y = _downLoc.Y + dy;
                    // 拖动时至少留三分之一在屏幕内
                    int minVis = Math.Max(12, Width / 3);
                    x = Math.Max(wa.Left - Width + minVis, Math.Min(x, wa.Right - minVis));
                    y = Math.Max(wa.Top, Math.Min(y, wa.Bottom - Math.Max(12, Height / 3)));
                    Location = new Point(x, y);
                    _rest = new Rectangle(_downRest.X + (x - _downLoc.X), _downRest.Y + (y - _downLoc.Y),
                        _rest.Width, _rest.Height);
                }
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            bool wasDragging = _dragging;
            _down = false;
            _dragging = false;
            Capture = false;

            if (e.Button == MouseButtons.Left)
            {
                if (wasDragging)
                {
                    _rest = ClampRest(_rest);
                    _app.SaveSidePosition();
                    if (!_expanded) Bounds = _rest;
                    Cursor = Cursors.Hand;
                }
                else
                {
                    _app.ExpandPanel();
                }
            }
            else if (e.Button == MouseButtons.Right)
            {
                ShowMenu();
            }
            base.OnMouseUp(e);
        }

        // ------------------------------------------------------------ 绘制

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            using (SolidBrush b = new SolidBrush(Ui.Bg)) g.FillRectangle(b, ClientRectangle);
            g.ScaleTransform(_scale, _scale);

            BtDevice d = _app.PrimaryDevice();
            int pct = d != null && d.Battery.HasValue ? d.Battery.Value : -1;
            bool on = d != null && d.Connected;
            bool charging = d != null && on && d.Charging;
            bool full = d != null && on && d.ChargeFull;

            if (_expanded) PaintWide(g, d, pct, on, charging, full);
            else PaintBar(g, pct, on, charging);
        }

        /// <summary>常态：一条竖直细条，只有电量数显和竖向电量条。</summary>
        private void PaintBar(Graphics g, int pct, bool on, bool charging)
        {
            Color state = pct < 0 ? Ui.Faint : Ui.ChargeColor(on, charging);

            RectangleF card = new RectangleF(0.5f, 0.5f, NW - 1, NH - 1);
            Ui.Fill(g, Ui.Card, card, 10);
            Ui.DrawRect(g, Ui.Stroke, card, 10, 1);

            // 顶部：充电时一颗黄色闪电，否则三点握把（提示可拖）
            if (charging)
            {
                Ui.DrawBolt(g, new RectangleF(NW / 2f - 3, 8, 6, 9), Ui.Charge);
            }
            else
            {
                using (SolidBrush b = new SolidBrush(Ui.Faint))
                    for (int i = -1; i <= 1; i++)
                        g.FillEllipse(b, NW / 2f + i * 4 - 1, 11, 2, 2);
            }

            // 数字 + %
            string big = pct >= 0 ? pct.ToString() : "—";
            float fs = big.Length >= 3 ? 10.5f : 13f;
            using (Font f = LF(fs, FontStyle.Bold))
                Ui.DrawText(g, big, f, state, new RectangleF(0, 25, NW, 18),
                    StringAlignment.Center, StringAlignment.Center);
            using (Font f = LF(7f))
                Ui.DrawText(g, pct >= 0 ? "%" : "", f, Ui.Faint, new RectangleF(0, 42, NW, 9),
                    StringAlignment.Center, StringAlignment.Center);

            // 竖向电量条：从底部往上填；无法获取电量时画虚线空心条（不显示 ≠ 0%）
            float bw = 5, bx = (NW - bw) / 2f, by = 60, bh = 56;
            if (pct < 0)
            {
                Ui.DrawNoBatteryTrack(g, new RectangleF(bx, by, bw, bh), 2.5f);
            }
            else
            {
                Ui.Fill(g, ColorTranslator.FromHtml("#2A3040"), new RectangleF(bx, by, bw, bh), 2.5f);
                if (pct > 0)
                {
                    float h = bh * Math.Max(0, Math.Min(100, pct)) / 100f;
                    if (h > 2) Ui.Fill(g, state, new RectangleF(bx, by + bh - h, bw, h), 2.5f);
                }
            }
        }

        /// <summary>悬停展开：完整信息。</summary>
        private void PaintWide(Graphics g, BtDevice d, int pct, bool on, bool charging, bool full)
        {
            Color state = pct < 0 ? Ui.Faint : Ui.ChargeColor(on, charging);

            RectangleF card = new RectangleF(0.5f, 0.5f, EW - 1, EH - 1);
            Ui.Fill(g, Ui.CardHover, card, 12);
            Ui.DrawRect(g, Ui.Stroke, card, 12, 1);

            // 顶部一条连接方式色带：蓝牙蓝 / BLE 青 / 2.4G 橙 / USB 紫 / 内置灰
            Color lc = d == null ? Ui.Faint : Ui.LinkColor(d.Link);
            using (Pen p = new Pen(Color.FromArgb(190, lc), 2.2f))
            {
                p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                g.DrawLine(p, 13, 4.5f, EW - 13, 4.5f);
            }

            // 设备类型图标
            DeviceKind kind = d == null ? DeviceKind.Unknown : d.Kind;
            IconFactory.DrawKindGlyph(g, new RectangleF(EW / 2f - 11, 10, 22, 22),
                kind, on ? Ui.Good : Ui.Faint, 1.6f);

            // 设备名（最多两行）
            using (Font fn = LF(9.5f))
            {
                string name = d == null ? "无设备" : d.DisplayName;
                float inner = EW - 10;
                string l1, l2;
                SplitTwoLines(g, name, fn, inner, out l1, out l2);
                Ui.DrawText(g, l1, fn, Ui.Dim, new RectangleF(5, 34, inner, 13),
                    StringAlignment.Center, StringAlignment.Center);
                if (l2.Length > 0)
                    Ui.DrawText(g, l2, fn, Ui.Dim, new RectangleF(5, 47, inner, 13),
                        StringAlignment.Center, StringAlignment.Center);
            }

            // 数显（带 ≈ 前缀时整体缩一号，避免两侧贴边）
            string big = pct >= 0 ? (d.ChargeEstimate && charging ? "≈" + pct : pct.ToString()) : "—";
            using (Font fbig = LF(big.Length >= 4 ? 19f : (pct >= 100 ? 21f : 26f), FontStyle.Bold))
                Ui.DrawText(g, big, fbig, state, new RectangleF(3, 62, EW - 6, 30),
                    StringAlignment.Center, StringAlignment.Center);

            if (pct >= 0)
            {
                using (Font funit = LF(8.5f))
                    Ui.DrawText(g, "%", funit, Ui.Faint,
                        new RectangleF(2, 92, EW - 4, 12), StringAlignment.Center, StringAlignment.Center);
            }
            else
            {
                // 无法获取电量：统一提示（侧栏只有 76px 宽，12 字拆两行放）
                using (Font funit = LF(6.5f))
                {
                    Ui.DrawText(g, Ui.NoBatteryHint.Substring(0, 10), funit, Ui.Faint,
                        new RectangleF(1, 89, EW - 2, 10), StringAlignment.Center, StringAlignment.Center);
                    Ui.DrawText(g, Ui.NoBatteryHint.Substring(10), funit, Ui.Faint,
                        new RectangleF(1, 98, EW - 2, 10), StringAlignment.Center, StringAlignment.Center);
                }
            }

            // 状态（无电量提示占了两行，状态行下移一点）
            string status = d == null ? "无设备"
                : (!on ? "未连接" : (charging ? "充电中" : (full ? "已充满" : "已连接")));
            using (Font fst = LF(9.5f))
            {
                Color sc = !on ? Ui.Faint : (charging ? Ui.Charge : Ui.Good);
                Ui.DrawText(g, status, fst, sc, new RectangleF(2, pct < 0 ? 111 : 107, EW - 4, 13),
                    StringAlignment.Center, StringAlignment.Center);
            }

            // 电量条：无法获取电量时画虚线空心轨道，和实心电量条一眼区分
            float bw = EW - 18, bx = 9, by = 130;
            if (pct < 0)
            {
                Ui.DrawNoBatteryTrack(g, new RectangleF(bx, by, bw, 5), 2.5f);
            }
            else
            {
                Ui.Fill(g, ColorTranslator.FromHtml("#2A3040"), new RectangleF(bx, by, bw, 5), 2.5f);
                float w = bw * Math.Max(0, Math.Min(100, pct)) / 100f;
                if (w > 2) Ui.Fill(g, state, new RectangleF(bx, by, w, 5), 2.5f);
            }

            // 底部：提示「可拖动 / 单击打开」的小点
            using (SolidBrush b = new SolidBrush(Ui.Faint))
                for (int i = -1; i <= 1; i++)
                    g.FillEllipse(b, EW / 2f + i * 4 - 1, EH - 14, 2, 2);
        }

        /// <summary>把设备名拆成两行：优先在空格处断，实在放不下才截字加省略号。</summary>
        private static void SplitTwoLines(Graphics g, string s, Font f, float maxW, out string l1, out string l2)
        {
            l1 = "";
            l2 = "";
            if (string.IsNullOrEmpty(s)) return;
            if (g.MeasureString(s, f).Width <= maxW) { l1 = s; return; }

            string[] words = s.Split(' ');
            if (words.Length > 1)
            {
                StringBuilder head = new StringBuilder();
                int i = 0;
                for (; i < words.Length; i++)
                {
                    string next = head.Length == 0 ? words[i] : head + " " + words[i];
                    if (g.MeasureString(next, f).Width > maxW) break;
                    head.Clear();
                    head.Append(next);
                }
                if (i > 0 && i < words.Length)
                {
                    l1 = head.ToString();
                    string rest = string.Join(" ", words, i, words.Length - i);
                    l2 = Ui.Trim(g, rest, f, maxW);
                    return;
                }
            }

            // 单个长词 / 中文名：按字符切
            int n = 0;
            while (n < s.Length && g.MeasureString(s.Substring(0, n + 1), f).Width <= maxW) n++;
            if (n <= 0) n = 1;
            l1 = s.Substring(0, n);
            string tail = s.Substring(n);
            l2 = tail.Length == 0 ? "" : Ui.Trim(g, tail, f, maxW);
        }

        private void ShowMenu()
        {
            ContextMenuStrip m = new ContextMenuStrip();
            m.Renderer = new DarkRenderer();
            m.ShowImageMargin = false;
            m.Font = Ui.F(12.5f);
            m.BackColor = ColorTranslator.FromHtml("#20252F");
            m.ForeColor = Ui.Text;

            ToolStripMenuItem open = new ToolStripMenuItem("展开控制面板");
            open.Font = Ui.F(12.5f, FontStyle.Bold);
            open.Click += delegate { _app.ExpandPanel(); };
            m.Items.Add(open);

            ToolStripMenuItem other = new ToolStripMenuItem(Edge == "left" ? "贴到屏幕右侧" : "贴到屏幕左侧");
            other.Click += delegate
            {
                DockTo(Edge == "left" ? "right" : "left");
                _app.SaveSidePosition();
            };
            m.Items.Add(other);

            ToolStripMenuItem refresh = new ToolStripMenuItem("刷新电量");
            refresh.Click += delegate { _app.RefreshNow(true); };
            m.Items.Add(refresh);

            m.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem exit = new ToolStripMenuItem("退出");
            exit.Click += delegate { _app.ExitApp(); };
            m.Items.Add(exit);

            m.Show(Cursor.Position);
        }
    }
}
