using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace BlueDevice
{
    /// <summary>主面板：顶部概览 + 设备卡片列表。全部自绘。</summary>
    public class MainForm : Form
    {
        private class Hot
        {
            public RectangleF Rect;
            public string Action = "";
            public object Tag;
            public int Id;
        }

        private const int W = 440;
        private static int H = 720;
        private const int HeaderH = 58;
        private const int HeroTop = 62;
        private const int HeroH = 160;
        private const int ListTop = 268;
        private const int FooterH = 52;
        private const int CardH = 86;
        private const int CardGap = 10;

        private readonly TrayApp _app;
        private readonly List<Hot> _hots = new List<Hot>();
        private int _hover = -1;
        private int _scroll;
        private int _pressed = -1;

        public MainForm(TrayApp app)
        {
            _app = app;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;

            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            int maxPhys = wa.Height - Ui.S(32);
            if (Ui.S(H) > maxPhys) H = Math.Max(440, (int)(maxPhys / Ui.Scale));

            ClientSize = new Size(W, H);
            BackColor = Ui.Bg;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            KeyPreview = true;
            Text = "BlueDevice";
            ShowInTaskbar = false;
            try { Icon = IconFactory.AppIcon(); } catch { }

            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

            _app.DevicesUpdated += OnDevicesUpdated;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ApplyDpiSize();   // 句柄创建后 WinForms 可能再缩放一次，这里校正
            CenterOnWorkArea();
        }

        /// <summary>窗口被拖到屏幕外时，拉回工作区（从侧栏展开时用）。</summary>
        public void EnsureOnScreen()
        {
            try
            {
                Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
                if (Width > wa.Width || Height > wa.Height) wa = Screen.PrimaryScreen.WorkingArea;
                int x = Math.Min(Math.Max(Left, wa.X), wa.Right - Width);
                int y = Math.Min(Math.Max(Top, wa.Y), wa.Bottom - Height);
                if (x != Left || y != Top) Location = new Point(x, y);
            }
            catch { }
        }

        /// <summary>
        /// 自己算居中位置。Form 的 CenterScreen 在 Per-Monitor DPI 下按逻辑坐标算，
        /// 125% 缩放时会整体偏到屏幕右边（实测窗口右边缘超出屏幕 50 像素），必须手动摆。
        /// </summary>
        private void CenterOnWorkArea()
        {
            try
            {
                Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
                if (Width > wa.Width || Height > wa.Height)
                    wa = Screen.PrimaryScreen.WorkingArea;
                int x = wa.X + (wa.Width - Width) / 2;
                int y = wa.Y + (wa.Height - Height) / 2;
                Location = new Point(Math.Max(wa.X, x), Math.Max(wa.Y, y));
            }
            catch { }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= 0x20000;   // CS_DROPSHADOW
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyDpiSize();
            Ui.ApplyDarkTitle(Handle);
        }

        /// <summary>按系统缩放调整窗口尺寸：绘制坐标始终使用 440x690 的逻辑空间。</summary>
        private void ApplyDpiSize()
        {
            _scale = Ui.Scale;
            ClientSize = new Size(Ui.S(W), Ui.S(H));

        }

        private float _scale = 1f;

        /// <summary>逻辑坐标下的字体（缩放由 Graphics 变换负责，避免二次放大）。</summary>
        private Font LF(float px)
        {
            return Ui.F(px / (Ui.Scale <= 0.01f ? 1f : Ui.Scale));
        }

        private Font LF(float px, FontStyle style)
        {
            return Ui.F(px / (Ui.Scale <= 0.01f ? 1f : Ui.Scale), style);
        }

        private void OnDevicesUpdated(object sender, EventArgs e)
        {
            if (IsDisposed) return;
            ClampScroll();
            Invalidate();
        }

        /// <summary>提示条统一走状态栏气泡（ToastForm）：面板收起或停在设置页时也看得见。</summary>
        public void Toast(string msg)
        {
            ToastForm.Show(msg);
        }

        // ------------------------------------------------------------ 绘制

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            _hots.Clear();

            using (SolidBrush b = new SolidBrush(Ui.Bg)) g.FillRectangle(b, ClientRectangle);
            g.ScaleTransform(_scale, _scale);
            Ui.DrawRect(g, Ui.Stroke, new RectangleF(0.5f, 0.5f, W - 1, H - 1), 10, 1);

            PaintHeader(g);
            PaintHero(g);
            PaintList(g);
            PaintFooter(g);
        }

        /// <summary>把物理像素坐标换成逻辑坐标。</summary>
        private PointF ToLogical(Point p)
        {
            if (_scale <= 0.01f) return new PointF(p.X, p.Y);
            return new PointF(p.X / _scale, p.Y / _scale);
        }

        private void AddHot(RectangleF r, string action, object tag)
        {
            Hot h = new Hot();
            h.Rect = r;
            h.Action = action;
            h.Tag = tag;
            h.Id = _hots.Count;
            _hots.Add(h);
        }

        private void PaintHeader(Graphics g)
        {
            using (Font ft = LF(16.5f, FontStyle.Bold))
                Ui.DrawText(g, "BlueDevice", ft, Ui.Text, new RectangleF(20, 13, 200, 24));

            string sub = _app.Svc.HasRadio
                ? (string.IsNullOrEmpty(_app.Svc.RadioName) ? "蓝牙已就绪" : _app.Svc.RadioName)
                : "未检测到蓝牙适配器";
            int online = 0;
            for (int i = 0; i < _app.Devices.Count; i++) if (_app.Devices[i].Connected) online++;
            sub = sub + " · " + online + " 台在线";

            using (Font fs = LF(11.5f))
                Ui.DrawText(g, sub, fs, Ui.Faint, new RectangleF(20, 34, W - 120, 16));

            // 右上角按钮：收起为侧栏 / 置顶 / 刷新 / 设置 / 关闭
            RectangleF rDock = new RectangleF(W - 190, 15, 28, 28);
            RectangleF rPin = new RectangleF(W - 154, 15, 28, 28);
            RectangleF rRefresh = new RectangleF(W - 118, 15, 28, 28);
            RectangleF rSet = new RectangleF(W - 82, 15, 28, 28);
            RectangleF rClose = new RectangleF(W - 46, 15, 28, 28);

            PaintIconButton(g, rDock, 0);
            PaintIconButton(g, rPin, 1);
            PaintIconButton(g, rRefresh, 2);
            PaintIconButton(g, rSet, 3);
            PaintIconButton(g, rClose, 4);

            using (Pen p = new Pen(Ui.Stroke, 1.6f))
            {
                p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;

                // 收起为侧栏：面板 + 侧栏分隔线
                PaintDockGlyph(g, rDock, _hover == 0 ? Ui.Text : Ui.Dim);

                // 置顶：图钉（钉住时高亮）
                PaintPinGlyph(g, rPin, _hover == 1 ? Ui.Text : (_app.Cfg.PinTop ? Ui.Accent : Ui.Dim),
                    _app.Cfg.PinTop);

                // 刷新：圆弧 + 箭头
                RectangleF a = new RectangleF(rRefresh.X + 8, rRefresh.Y + 8, 12, 12);
                Color c1 = _hover == 2 ? Ui.Text : Ui.Dim;
                using (Pen pp = new Pen(c1, 1.7f))
                {
                    pp.StartCap = LineCap.Round; pp.EndCap = LineCap.Round;
                    g.DrawArc(pp, a, 40, 280);
                    g.DrawLine(pp, a.Right - 1, a.Y + 1, a.Right + 1.6f, a.Y + 4.4f);
                    g.DrawLine(pp, a.Right - 1, a.Y + 1, a.Right - 4.4f, a.Y + 2.2f);
                }

                // 设置：滑块图标（三条横线 + 旋钮）
                PaintSliderGlyph(g, rSet, _hover == 3 ? Ui.Text : Ui.Dim);

                // 关闭：×
                Color c3 = _hover == 4 ? Ui.Text : Ui.Dim;
                using (Pen pp = new Pen(c3, 1.7f))
                {
                    pp.StartCap = LineCap.Round; pp.EndCap = LineCap.Round;
                    g.DrawLine(pp, rClose.X + 10, rClose.Y + 10, rClose.X + 18, rClose.Y + 18);
                    g.DrawLine(pp, rClose.X + 18, rClose.Y + 10, rClose.X + 10, rClose.Y + 18);
                }
            }

            AddHot(rDock, "dock", null);
            AddHot(rPin, "pin", null);
            AddHot(rRefresh, "refresh", null);
            AddHot(rSet, "settings", null);
            AddHot(rClose, "close", null);
        }

        /// <summary>收起为侧栏：面板 + 左侧分隔线。</summary>
        private void PaintDockGlyph(Graphics g, RectangleF r, Color c)
        {
            using (Pen p = new Pen(c, 1.5f))
            {
                p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                g.DrawPath(p, Ui.RoundRect(new RectangleF(r.X + 7, r.Y + 8, 14, 12), 2.6f));
                g.DrawLine(p, r.X + 11.6f, r.Y + 9.4f, r.X + 11.6f, r.Y + 18.6f);
            }
        }

        /// <summary>置顶：图钉。on = 钉住状态（实心 + 高亮色）。</summary>
        private void PaintPinGlyph(Graphics g, RectangleF r, Color c, bool on)
        {
            float cx = r.X + 14, top = r.Y + 7.5f;
            PointF[] head = new PointF[]
            {
                new PointF(cx - 4.6f, top),
                new PointF(cx + 4.6f, top),
                new PointF(cx + 2.6f, top + 4.8f),
                new PointF(cx - 2.6f, top + 4.8f),
            };
            using (Pen p = new Pen(c, 1.6f))
            using (GraphicsPath gp = new GraphicsPath())
            using (SolidBrush b = new SolidBrush(c))
            {
                p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                if (on)
                {
                    gp.AddPolygon(head);
                    g.FillPath(b, gp);
                }
                else
                {
                    gp.AddPolygon(head);
                    g.DrawPath(p, gp);
                }
                g.DrawLine(p, cx, top + 4.8f, cx, top + 11.2f);
            }
        }

        private void PaintIconButton(Graphics g, RectangleF r, int id)
        {
            if (_hover == id) Ui.Fill(g, ColorTranslator.FromHtml("#232833"), r, 8);
        }

        /// <summary>设置图标：三条滑块 + 旋钮。</summary>
        private void PaintSliderGlyph(Graphics g, RectangleF r, Color c)
        {
            using (Pen pp = new Pen(c, 1.5f))
            {
                pp.StartCap = LineCap.Round; pp.EndCap = LineCap.Round;
                float x0 = r.X + 8, x1 = r.X + 20;
                g.DrawLine(pp, x0, r.Y + 9, x1, r.Y + 9);
                g.DrawLine(pp, x0, r.Y + 14, x1, r.Y + 14);
                g.DrawLine(pp, x0, r.Y + 19, x1, r.Y + 19);
                using (SolidBrush bb = new SolidBrush(Ui.Bg))
                using (SolidBrush fb = new SolidBrush(c))
                {
                    g.FillEllipse(bb, x0 + 5.6f, r.Y + 6.6f, 5f, 5f);
                    g.FillEllipse(fb, x0 + 6.6f, r.Y + 7.6f, 3f, 3f);
                    g.FillEllipse(bb, x0 + 0.6f, r.Y + 11.6f, 5f, 5f);
                    g.FillEllipse(fb, x0 + 1.6f, r.Y + 12.6f, 3f, 3f);
                    g.FillEllipse(bb, x0 + 8.6f, r.Y + 16.6f, 5f, 5f);
                    g.FillEllipse(fb, x0 + 9.6f, r.Y + 17.6f, 3f, 3f);
                }
            }
        }

        private void PaintHero(Graphics g)
        {
            RectangleF card = new RectangleF(16, HeroTop, W - 32, HeroH);
            Ui.Fill(g, Ui.Card, card, 16);
            Ui.DrawRect(g, Ui.Stroke, card, 16, 1);

            // 右上角：设置入口
            RectangleF gear = new RectangleF(card.Right - 44, card.Y + 12, 28, 28);
            AddHot(gear, "settings", null);
            bool gearHot = _hover >= 0 && _hover < _hots.Count && _hots[_hover].Rect == gear;
            if (gearHot) Ui.Fill(g, ColorTranslator.FromHtml("#232833"), gear, 8);
            PaintSliderGlyph(g, gear, gearHot ? Ui.Text : Ui.Dim);

            BtDevice d = _app.PrimaryDevice();
            int pct = d != null && d.Battery.HasValue ? d.Battery.Value : -1;
            bool on = d != null && d.Connected;
            bool charging = d != null && d.Connected && d.Charging;

            // 圆环与卡片电量条同色：充电中琥珀色，在线绿色，离线灰色
            Color ringColor = pct < 0 ? Ui.Faint : Ui.ChargeColor(on, charging);

            float cx = card.X + 76, cy = card.Y + HeroH / 2f, rad = 44;
            RectangleF arc = new RectangleF(cx - rad, cy - rad, rad * 2, rad * 2);

            if (pct < 0)
            {
                // 无法获取电量：虚线圈，和实心电量环一眼区分（不显示 ≠ 0%）
                using (Pen p = new Pen(Color.FromArgb(170, 96, 110, 138), 2.4f))
                {
                    p.DashStyle = System.Drawing.Drawing2D.DashStyle.Dash;
                    g.DrawEllipse(p, arc);
                }
            }
            else
            {
                using (Pen p = new Pen(ColorTranslator.FromHtml("#2A3040"), 8f))
                {
                    p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                    g.DrawEllipse(p, arc);
                }
                using (Pen p = new Pen(ringColor, 8f))
                {
                    p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                    float sweep = 360f * Math.Max(0, Math.Min(100, pct)) / 100f;
                    if (sweep >= 359.5f) g.DrawEllipse(p, arc);
                    else if (sweep > 0.5f) g.DrawArc(p, arc, -90, sweep);
                }
            }

            using (Font fp = LF(24f, FontStyle.Bold))
            using (Font fu = LF(10.5f))
            {
                string big = pct >= 0 ? (charging && d.ChargeEstimate ? "≈" + pct : pct.ToString()) : "—";
                Ui.DrawText(g, big, fp, on ? Ui.Text : ColorTranslator.FromHtml("#B9C0CE"),
                    new RectangleF(cx - 40, cy - 18, 80, 30), StringAlignment.Center, StringAlignment.Center);
                if (pct >= 0)
                    Ui.DrawText(g, "%", fu, Ui.Faint, new RectangleF(cx - 40, cy + 12, 80, 14),
                        StringAlignment.Center, StringAlignment.Center);
            }

            float tx = card.X + 148;
            float tw = card.Width - 148 - 46;   // 右侧给设置按钮留位

            using (Font fn = LF(17f, FontStyle.Bold))
            {
                string name = d == null ? "未选择设备" : Ui.Trim(g, d.DisplayName, fn, tw);
                Ui.DrawText(g, name, fn, Ui.Text, new RectangleF(tx, card.Y + 36, tw, 24));
            }

            // 状态胶囊（可并排两个：连接状态 + 充电状态）
            string status = d == null ? "无设备" : (on ? "已连接" : "未连接");
            Color sc = d == null ? Ui.Faint : (on ? Ui.Good : Ui.Faint);
            using (Font fs = LF(11.5f))
            {
                SizeF sz = g.MeasureString(status, fs);
                RectangleF pill = new RectangleF(tx, card.Y + 66, sz.Width + 26, 22);
                Ui.Fill(g, Color.FromArgb(30, sc), pill, 11);
                using (SolidBrush b = new SolidBrush(sc))
                    g.FillEllipse(b, pill.X + 9, pill.Y + 8, 6, 6);
                Ui.DrawText(g, status, fs, sc, new RectangleF(pill.X + 20, pill.Y, sz.Width + 4, 22));

                // 充电 / 已充满：跟在后面，避免把「已连接」挤掉
                string cl = d == null ? "" : d.ChargeLabel;
                if (cl.Length > 0)
                {
                    bool bolt = d.Connected && d.Charging;
                    Color cc = bolt ? Ui.Charge : Ui.Good;
                    SizeF cz = g.MeasureString(cl, fs);
                    float pw = cz.Width + (bolt ? 32 : 22);
                    RectangleF p2 = new RectangleF(pill.Right + 8, pill.Y, pw, 22);
                    if (p2.Right > tx + tw) p2.Width = Math.Max(44, tx + tw - p2.X);
                    Ui.Fill(g, Color.FromArgb(34, cc), p2, 11);
                    float labelX = p2.X + 11;
                    if (bolt)
                    {
                        Ui.DrawBolt(g, new RectangleF(p2.X + 9, p2.Y + 4.5f, 7.5f, 13), cc);
                        labelX = p2.X + 20;
                    }
                    Ui.DrawText(g, cl, fs, cc, new RectangleF(labelX, p2.Y, p2.Right - labelX - 6, 22));
                }
            }

            if (d != null)
            {
                using (Font fs = LF(11.5f))
                {
                    string meta = d.LinkLabel + " · " + d.KindLabel
                        + (d.IsLocal ? "" : " · " + d.Address);
                    Ui.DrawText(g, Ui.Trim(g, meta, fs, tw), fs, Ui.Faint, new RectangleF(tx, card.Y + 96, tw, 16));

                    string hint;
                    if (d.ChargeEstimate)
                        hint = "充电中 · 设备充电时不更新电量，显示插线前读数";
                    else if (!d.Battery.HasValue || d.BatteryUpdated == DateTime.MinValue)
                        hint = Ui.NoBatteryHint;      // 由于限制暂时无法获取电量（Xbox 手柄 / U 盘等）
                    else
                    {
                        hint = (d.BatteryLive ? "实时电量 · " : "系统缓存 · ")
                             + d.BatteryUpdated.ToString("HH:mm:ss");
                        if (on && d.Charging) hint += d.ChargingKnown ? " · 设备上报充电中" : " · 充电中";
                        else if (on && d.ChargeFull) hint += " · 已充满";
                        // 不支持 Notify 的设备无从得知充电状态：直接说明，不让人干等 ⚡
                        else if (d.PushCap == false) hint = Ui.ChargeUnavailableHint;
                    }
                    Ui.DrawText(g, Ui.Trim(g, hint, fs, card.Width - 40), fs, Ui.Faint,
                        new RectangleF(card.X + 20, card.Bottom - 26, card.Width - 40, 16));
                }
            }

            // 右下角：托盘显示标记
            if (d != null && !_app.Cfg.LowestBatteryOnly &&
                string.Equals(d.Key, _app.Cfg.SelectedAddress, StringComparison.OrdinalIgnoreCase))
            {
                using (Font fs = LF(10.5f))
                {
                    string tag = "托盘显示中";
                    SizeF sz = g.MeasureString(tag, fs);
                    RectangleF r = new RectangleF(card.Right - sz.Width - 68, card.Y + 14, sz.Width + 16, 20);
                    Ui.Fill(g, Color.FromArgb(28, Ui.Accent), r, 10);
                    Ui.DrawText(g, tag, fs, Ui.Accent, new RectangleF(r.X + 8, r.Y, sz.Width + 2, 20));
                }
            }
        }

        private const int HeadH = 32;

        /// <summary>列表里的一行：分组标题（Dev == null）或设备卡片。</summary>
        private class Row
        {
            public string Head;
            public int Count;
            public Color Dot;
            public BtDevice Dev;
        }

        /// <summary>设备大类的分组圆点色：输入蓝 / 输出青 / 存储橙 / 显示紫 / 其它灰。</summary>
        private static Color GroupDot(BtDevice d)
        {
            switch (d.GroupRank)
            {
                case 0: return ColorTranslator.FromHtml("#5B9BFF");   // 输入设备
                case 1: return ColorTranslator.FromHtml("#2ED3C6");   // 输出设备
                case 2: return ColorTranslator.FromHtml("#FFB020");   // 存储设备
                case 3: return ColorTranslator.FromHtml("#A98BFF");   // 显示设备
                default: return ColorTranslator.FromHtml("#7C8698");  // 其它外设
            }
        }

        /// <summary>按设备类型分组（鼠标 / 输入设备 / 移动存储 / …）的可见行；绘制与滚动共用。</summary>
        private List<Row> BuildRows()
        {
            List<BtDevice> vis = new List<BtDevice>();
            for (int i = 0; i < _app.Devices.Count; i++)
            {
                BtDevice d = _app.Devices[i];
                if (!d.Connected && !_app.Cfg.ShowDisconnected) continue;
                // 列表里只有蓝牙设备和外接 USB / 2.4G 设备；板载设备不会进入 Devices
                if (d.IsLocal && !_app.Cfg.ShowLocal) continue;
                vis.Add(d);
            }

            List<Row> rows = new List<Row>();
            for (int rank = 0; rank <= 4; rank++)
            {
                List<BtDevice> g = new List<BtDevice>();
                for (int i = 0; i < vis.Count; i++)
                    if (vis[i].GroupRank == rank) g.Add(vis[i]);
                if (g.Count == 0) continue;

                Row head = new Row();
                head.Head = g[0].GroupTitle;
                head.Dot = GroupDot(g[0]);
                head.Count = g.Count;
                rows.Add(head);

                for (int i = 0; i < g.Count; i++)
                {
                    Row r = new Row();
                    r.Dev = g[i];
                    rows.Add(r);
                }
            }
            return rows;
        }

        private static float ContentHeight(List<Row> rows)
        {
            float h = 0;
            for (int i = 0; i < rows.Count; i++)
                h += rows[i].Dev == null ? HeadH : CardH + CardGap;
            return h;
        }

        private void PaintList(Graphics g)
        {
            List<Row> rows = BuildRows();
            int devs = 0;
            for (int i = 0; i < rows.Count; i++) if (rows[i].Dev != null) devs++;

            using (Font fs = LF(13f, FontStyle.Bold))
                Ui.DrawText(g, "设备列表", fs, Ui.Text, new RectangleF(20, ListTop - 32, 120, 20));
            using (Font fs = LF(11.5f))
                Ui.DrawText(g, devs + " 台 · " + _app.LastScanText, fs, Ui.Faint,
                    new RectangleF(W - 220, ListTop - 31, 200, 18), StringAlignment.Far);

            int viewTop = ListTop;
            int viewBottom = H - FooterH - 6;
            int viewH = viewBottom - viewTop;

            Rectangle clip = new Rectangle(8, viewTop, W - 16, viewH);
            Region old = g.Clip;
            g.SetClip(clip);

            if (devs == 0)
            {
                using (Font f1 = LF(13f))
                using (Font f2 = LF(11.5f))
                {
                    Ui.DrawText(g, "没有发现设备", f1, Ui.Dim,
                        new RectangleF(20, viewTop + viewH / 2 - 26, W - 40, 22), StringAlignment.Center);
                    Ui.DrawText(g, "蓝牙设备请先在 Windows 设置里配对；USB 设备插上就会出现在这里", f2, Ui.Faint,
                        new RectangleF(20, viewTop + viewH / 2 + 2, W - 40, 40), StringAlignment.Center,
                        StringAlignment.Near);
                }
            }

            float y = viewTop - _scroll;
            for (int i = 0; i < rows.Count; i++)
            {
                Row r = rows[i];
                if (r.Dev == null)
                {
                    if (y + HeadH > viewTop - 4 && y < viewBottom + 4)
                        PaintGroup(g, new RectangleF(16, y, W - 32, HeadH), r);
                    y += HeadH;
                    continue;
                }
                RectangleF card = new RectangleF(16, y, W - 32, CardH);
                if (card.Bottom > viewTop - 4 && card.Y < viewBottom + 4) PaintCard(g, card, r.Dev);
                y += CardH + CardGap;
            }

            // 自定义滚动条
            float contentH = ContentHeight(rows);
            if (contentH > viewH)
            {
                float trackH = viewH;
                float thumbH = Math.Max(40f, trackH * viewH / contentH);
                float maxScroll = contentH - viewH;
                float t = maxScroll <= 0 ? 0 : (float)_scroll / maxScroll;
                float thumbY = viewTop + (trackH - thumbH) * t;
                Ui.Fill(g, ColorTranslator.FromHtml("#242A36"), new RectangleF(W - 8, viewTop, 4, trackH), 2);
                Ui.Fill(g, ColorTranslator.FromHtml("#3E4757"), new RectangleF(W - 8, thumbY, 4, thumbH), 2);
            }

            g.Clip = old;
        }

        /// <summary>设备类别分组标题：彩色圆点 + 名称 + 数量 + 一条细线。</summary>
        private void PaintGroup(Graphics g, RectangleF r, Row row)
        {
            Color c = row.Dot;
            using (SolidBrush b = new SolidBrush(c))
                g.FillEllipse(b, r.X + 4, r.Y + 13, 6, 6);

            using (Font f = LF(11f, FontStyle.Bold))
            using (Font fc = LF(10.5f))
            {
                Ui.DrawText(g, row.Head, f, Ui.Dim, new RectangleF(r.X + 16, r.Y + 4, 220, 20));
                SizeF sz = g.MeasureString(row.Head, f);
                string cnt = row.Count + " 台";
                float x = r.X + 17 + sz.Width;
                Ui.DrawText(g, cnt, fc, Ui.Faint, new RectangleF(x, r.Y + 5, 60, 18));
                SizeF cz = g.MeasureString(cnt, fc);

                float lx = x + cz.Width + 8;
                float ly = r.Y + 14.5f;
                if (lx < r.Right - 6)
                {
                    using (Pen p = new Pen(Color.FromArgb(60, c), 1))
                        g.DrawLine(p, lx, ly, r.Right - 6, ly);
                }
            }
        }

        private void PaintCard(Graphics g, RectangleF card, BtDevice d)
        {
            Hot hov = (_hover >= 0 && _hover < _hots.Count) ? _hots[_hover] : null;
            bool hover = hov != null && hov.Tag == d && hov.Action == "select";
            bool selected = string.Equals(d.Key, _app.Cfg.SelectedAddress, StringComparison.OrdinalIgnoreCase);

            Ui.Fill(g, hover ? Ui.CardHover : Ui.Card, card, 14);
            if (selected) Ui.DrawRect(g, Color.FromArgb(120, Ui.Accent), card, 14, 1.4f);
            else Ui.DrawRect(g, Ui.Stroke, card, 14, 1);

            Color linkColor = Ui.LinkColor(d.Link);

            // 设备图标：外圈按连接方式上色（蓝牙蓝 / BLE 青 / 2.4G 橙 / USB 紫）
            RectangleF circle = new RectangleF(card.X + 14, card.Y + 23, 40, 40);
            Ui.Fill(g, ColorTranslator.FromHtml("#242A36"), circle, 20);
            using (Pen ring = new Pen(Color.FromArgb(d.Connected ? 110 : 45, linkColor), 1.4f))
                g.DrawEllipse(ring, circle);
            Color gc = d.Connected ? Ui.Good : Ui.Faint;
            IconFactory.DrawKindGlyph(g, new RectangleF(circle.X + 10, circle.Y + 9, 20, 22), d.Kind, gc, 1.8f);

            float tx = card.X + 66;
            float tw = card.Width - 66 - 104;

            using (Font fn = LF(14f, FontStyle.Regular))
            {
                string name = Ui.Trim(g, d.DisplayName, fn, tw);
                Ui.DrawText(g, name, fn, d.Connected ? Ui.Text : ColorTranslator.FromHtml("#B9C0CE"),
                    new RectangleF(tx, card.Y + 13, tw, 20));
            }

            // 第二行：● 连接方式 · 设备类型 · 状态
            using (Font fs = LF(11f))
            {
                string state = !d.Connected ? " · 未连接"
                    : (d.Charging ? " · 充电中" : (d.ChargeFull ? " · 已充满" : " · 已连接"));
                string meta = d.LinkLabel + " · " + d.KindLabel + state;
                Color mc = !d.Connected ? Ui.Faint : (d.Charging ? Ui.Charge : Ui.Good);
                using (SolidBrush b = new SolidBrush(linkColor))
                    g.FillEllipse(b, tx, card.Y + 40.5f, 5, 5);
                Ui.DrawText(g, Ui.Trim(g, meta, fs, tw - 10), fs, mc,
                    new RectangleF(tx + 10, card.Y + 34, tw - 10, 16));
            }

            // 电量条：充电中琥珀色，已连接绿色（实时值），未连接灰色（上次上报的旧值）
            float barY = card.Y + 58;
            bool noBat = !d.Battery.HasValue;
            float barW = noBat ? tw - 156 : tw - 46;
            RectangleF bar = new RectangleF(tx, barY, barW, 6);
            if (noBat)
            {
                // 无法获取电量：虚线空心轨道 + 统一提示，和实心电量条一眼区分（不显示 ≠ 0%）
                Ui.DrawNoBatteryTrack(g, bar, 3);
                using (Font fs = LF(10f))
                    Ui.DrawText(g, Ui.NoBatteryHint, fs, Ui.Faint,
                        new RectangleF(bar.Right + 6, barY - 6, tw - barW - 6, 18));
            }
            else
            {
                Ui.Fill(g, ColorTranslator.FromHtml("#2A3040"), bar, 3);

                int pct = d.Battery.Value;
                Color bc = Ui.ChargeColor(d.Connected, d.Charging);
                float w = barW * Math.Max(0, Math.Min(100, pct)) / 100f;
                if (w > 2) Ui.Fill(g, bc, new RectangleF(bar.X, bar.Y, w, 6), 3);

                float px = bar.Right + 6;
                if (d.Connected && d.Charging)
                {
                    Ui.DrawBolt(g, new RectangleF(px, barY - 5.5f, 7, 12.5f), Ui.Charge);
                    px += 10;
                }
                using (Font fs = LF(11.5f, FontStyle.Bold))
                    Ui.DrawText(g, pct + "%", fs, bc, new RectangleF(px, barY - 6, 40, 18));
            }

            RectangleF more = new RectangleF(card.Right - 30, card.Y + 26, 22, 34);

            // 热点命中从后往前（后加的优先），所以整卡卡片必须最先添加：
            // 否则它会盖住后面加的「断开 / 连接」按钮，点击永远落到「选中设备」上
            AddHot(card, "select", d);

            if (d.IsLocal)
            {
                // 外接设备插上即用、没有软件层面的「连接 / 断开」，这个位置放连接方式角标
                using (Font fb = LF(10.5f))
                {
                    string badge = d.LinkBadge;
                    SizeF sz = g.MeasureString(badge, fb);
                    RectangleF pill = new RectangleF(card.Right - 40 - (sz.Width + 18), card.Y + 30, sz.Width + 18, 24);
                    Ui.Fill(g, Color.FromArgb(30, linkColor), pill, 12);
                    Ui.DrawText(g, badge, fb, linkColor, pill, StringAlignment.Center, StringAlignment.Center);
                }
            }
            else
            {
                // 右侧按钮：连接 / 断开
                RectangleF btn = new RectangleF(card.Right - 92, card.Y + 30, 58, 26);
                string action = d.Connected ? "disconnect" : "connect";
                bool inBtn = hov != null && hov.Tag == d && hov.Action == action;
                string label = d.Connected ? "断开" : "连接";
                Color lb = d.Connected ? Ui.Dim : Ui.Accent;
                Ui.Fill(g, inBtn ? ColorTranslator.FromHtml("#2C3546") : ColorTranslator.FromHtml("#252B36"), btn, 8);
                using (Font fb = LF(12f))
                    Ui.DrawText(g, label, fb, lb, btn, StringAlignment.Center, StringAlignment.Center);
                AddHot(btn, action, d);
            }

            bool inMore = hov != null && hov.Tag == d && hov.Action == "more";
            using (SolidBrush b = new SolidBrush(inMore ? Ui.Text : Ui.Faint))
                for (int k = -1; k <= 1; k++)
                    g.FillEllipse(b, more.X + 8, more.Y + 15 + k * 5, 3.4f, 3.4f);

            AddHot(more, "more", d);
        }

        private static string ShortTime(DateTime t)
        {
            if (t.Date == DateTime.Today) return t.ToString("HH:mm");
            return t.ToString("MM-dd HH:mm");
        }

        private void PaintFooter(Graphics g)
        {
            using (Pen p = new Pen(Ui.Stroke, 1))
                g.DrawLine(p, 16, H - FooterH, W - 16, H - FooterH);

            using (SolidBrush b = new SolidBrush(Ui.Good))
                g.FillEllipse(b, 20, H - FooterH + 22, 6, 6);

            using (Font f = LF(11.5f))
            {
                Ui.DrawText(g, "每 " + _app.Cfg.RefreshSeconds + " 秒自动刷新", f, Ui.Faint,
                    new RectangleF(32, H - FooterH + 14, 180, 20));
                Ui.DrawText(g, "最后更新 " + _app.LastScanText, f, Ui.Faint,
                    new RectangleF(W - 220, H - FooterH + 14, 200, 20), StringAlignment.Far);
            }
        }

        // ------------------------------------------------------------ 交互

        private Hot HitTest(Point p)
        {
            PointF q = ToLogical(p);
            for (int i = _hots.Count - 1; i >= 0; i--)
                if (_hots[i].Rect.Contains(q)) return _hots[i];
            return null;
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == 0x0232)      // WM_EXITSIZEMOVE：拖动结束时判断有没有贴边
            {
                try { CheckDockEdge(); } catch { }
            }
        }

        /// <summary>窗口被拖到工作区左右边缘时，自动收成侧边栏。</summary>
        private void CheckDockEdge()
        {
            if (!Visible || WindowState != FormWindowState.Normal) return;
            Rectangle wa = Screen.FromControl(this).WorkingArea;
            int th = Ui.S(26);
            if (Left <= wa.Left + th) _app.CollapseToSide("left");
            else if (Right >= wa.Right - th) _app.CollapseToSide("right");
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            Hot h = HitTest(e.Location);
            int id = h == null ? -1 : h.Id;
            if (id != _hover)
            {
                _hover = id;
                Cursor = h == null ? Cursors.Default : Cursors.Hand;
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hover = -1;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                if (ToLogical(e.Location).Y < HeaderH && HitTest(e.Location) == null)
                {
                    Native.StartDrag(Handle);
                    return;
                }
                Hot h = HitTest(e.Location);
                _pressed = h == null ? -1 : h.Id;
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            Hot h = HitTest(e.Location);
            if (h != null && _pressed == h.Id) HandleAction(h);
            _pressed = -1;
            base.OnMouseUp(e);
        }

        private void HandleAction(Hot h)
        {
            BtDevice d = h.Tag as BtDevice;
            switch (h.Action)
            {
                case "close":
                    Hide();
                    break;
                case "refresh":
                    _app.RefreshNow(true);
                    Toast("已刷新");
                    break;
                case "settings":
                    _app.ShowSettings();
                    break;
                case "dock":
                    _app.CollapseToSide(_app.Cfg.SideDock);
                    break;
                case "pin":
                    _app.Cfg.PinTop = !_app.Cfg.PinTop;
                    _app.ApplyPinTop();
                    _app.SaveConfig();
                    Toast(_app.Cfg.PinTop ? "窗口已置顶" : "已取消置顶");
                    Invalidate();
                    break;
                case "select":
                    if (d != null)
                    {
                        _app.Cfg.SelectedAddress = d.Key;
                        _app.Cfg.Save();
                        _app.UpdateTrayIcon();
                        Toast("托盘显示：" + d.DisplayName);
                        Invalidate();
                    }
                    break;
                case "connect":
                    if (d != null) _app.ConnectDevice(d);
                    break;
                case "disconnect":
                    if (d != null) _app.DisconnectDevice(d);
                    break;
                case "openbt":
                    _app.OpenBluetoothSettings();
                    break;
                case "more":
                    if (d != null) ShowMoreMenu(d);
                    break;
            }
        }

        private void ShowMoreMenu(BtDevice d)
        {
            ContextMenuStrip m = new ContextMenuStrip();
            m.Renderer = new DarkRenderer();
            m.ShowImageMargin = false;
            m.Font = Ui.F(12.5f);
            m.BackColor = ColorTranslator.FromHtml("#20252F");
            m.ForeColor = Ui.Text;

            ToolStripMenuItem head = new ToolStripMenuItem(d.DisplayName);
            head.Enabled = false;
            m.Items.Add(head);
            m.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem pin = new ToolStripMenuItem("在托盘显示此设备");
            pin.Checked = string.Equals(d.Key, _app.Cfg.SelectedAddress, StringComparison.OrdinalIgnoreCase);
            pin.Click += delegate
            {
                _app.Cfg.SelectedAddress = d.Key;
                _app.Cfg.LowestBatteryOnly = false;
                _app.Cfg.Save();
                _app.UpdateTrayIcon();
                Toast("托盘显示：" + d.DisplayName);
                Invalidate();
            };
            m.Items.Add(pin);

            ToolStripMenuItem alias = new ToolStripMenuItem("设置别名…");
            alias.Click += delegate
            {
                string cur = string.IsNullOrEmpty(d.Alias) ? d.Name : d.Alias;
                string val = PromptForm.Ask(this, "设置别名", "给「" + d.DisplayName + "」起个短名字：", cur);
                if (val == null) return;
                if (val.Trim().Length == 0) _app.Cfg.Aliases.Remove(d.Name);
                else _app.Cfg.Aliases[d.Name] = val.Trim();
                _app.Cfg.Save();
                _app.ApplyAliases();
                _app.UpdateTrayIcon();
                Invalidate();
            };
            m.Items.Add(alias);

            ToolStripMenuItem copy = new ToolStripMenuItem("复制设备信息");
            copy.Click += delegate
            {
                string txt = d.DisplayName + "  " + d.LinkLabel
                    + (d.IsLocal ? "  " + (d.Id ?? "") : "  " + d.Address)
                    + "  " + (d.Battery.HasValue ? d.Battery.Value + "%" : Ui.NoBatteryHint)
                    + "  " + (d.Connected ? "已连接" : "未连接");
                try { Clipboard.SetText(txt); Toast("已复制到剪贴板"); } catch { }
            };
            m.Items.Add(copy);

            m.Items.Add(new ToolStripSeparator());

            if (d.IsLocal)
            {
                ToolStripMenuItem dm = new ToolStripMenuItem("在设备管理器中查看");
                dm.Click += delegate { _app.OpenDeviceManager(); };
                m.Items.Add(dm);
            }
            else
            {
                ToolStripMenuItem conn = new ToolStripMenuItem(d.Connected ? "断开连接" : "尝试连接");
                conn.Click += delegate
                {
                    if (d.Connected) _app.DisconnectDevice(d); else _app.ConnectDevice(d);
                };
                m.Items.Add(conn);

                // BLE 设备：加入 / 移出电量推送白名单（加入前自动探测是否支持）
                if (d.IsBle)
                {
                    bool inWl = _app.Cfg.NotifyWhitelist.Contains(Config.NormalizeAddress(d.Address));
                    ToolStripMenuItem wl = new ToolStripMenuItem(inWl ? "移出电量推送白名单" : "加入电量推送白名单…");
                    wl.Click += delegate { _app.ToggleNotifyWhitelist(d); };
                    m.Items.Add(wl);
                }

                ToolStripMenuItem unpair = new ToolStripMenuItem("解除配对…");                unpair.Click += delegate
                {
                    if (MessageBox.Show(this, "确定要从这台电脑删除「" + d.DisplayName + "」吗？\n删除后需要重新配对才能使用。",
                            "解除配对", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) == DialogResult.OK)
                        _app.UnpairDevice(d);
                };
                m.Items.Add(unpair);

                m.Items.Add(new ToolStripSeparator());
                ToolStripMenuItem settings = new ToolStripMenuItem("Windows 蓝牙设置");
                settings.Click += delegate { _app.OpenBluetoothSettings(); };
                m.Items.Add(settings);
            }

            m.Show(Cursor.Position);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            _scroll -= e.Delta / 3;
            ClampScroll();
            Invalidate();
            base.OnMouseWheel(e);
        }

        /// <summary>诊断用：把列表滚到指定位置后再截图。</summary>
        public void SetScrollForShot(int y)
        {
            _scroll = y;
            ClampScroll();
            Invalidate();
            Application.DoEvents();
        }

        private void ClampScroll()
        {
            int viewH = H - FooterH - 6 - ListTop;
            int contentH = (int)Math.Ceiling(ContentHeight(BuildRows()));
            int max = Math.Max(0, contentH - viewH);
            if (_scroll < 0) _scroll = 0;
            if (_scroll > max) _scroll = max;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) Hide();
            if (e.KeyCode == Keys.F5) { _app.RefreshNow(true); Toast("已刷新"); }
            base.OnKeyDown(e);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_app != null) _app.DevicesUpdated -= OnDevicesUpdated;
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>深色右键菜单渲染。</summary>
    public class DarkRenderer : ToolStripProfessionalRenderer
    {
        public DarkRenderer() : base(new DarkColors()) { }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Ui.Text : Ui.Faint;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            using (Pen p = new Pen(Ui.Stroke))
                e.Graphics.DrawRectangle(p, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        }

        private class DarkColors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground { get { return ColorTranslator.FromHtml("#20252F"); } }
            public override Color ImageMarginGradientBegin { get { return ColorTranslator.FromHtml("#20252F"); } }
            public override Color ImageMarginGradientMiddle { get { return ColorTranslator.FromHtml("#20252F"); } }
            public override Color ImageMarginGradientEnd { get { return ColorTranslator.FromHtml("#20252F"); } }
            public override Color MenuItemSelected { get { return ColorTranslator.FromHtml("#2C3546"); } }
            public override Color MenuItemSelectedGradientBegin { get { return ColorTranslator.FromHtml("#2C3546"); } }
            public override Color MenuItemSelectedGradientEnd { get { return ColorTranslator.FromHtml("#2C3546"); } }
            public override Color MenuItemBorder { get { return ColorTranslator.FromHtml("#2C3546"); } }
            public override Color SeparatorDark { get { return Ui.Stroke; } }
            public override Color SeparatorLight { get { return Ui.Stroke; } }
        }
    }
}
