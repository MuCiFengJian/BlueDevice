using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace BlueDevice
{
    /// <summary>
    /// 电量推送白名单：勾选的设备只用 GATT 推送、不再轮询；名单为空时全部自动。
    /// 打开时会自动探测每台设备支不支持 Notify（不订阅，只读特征属性）。
    /// </summary>
    public class NotifyForm : Form
    {
        private const int W = 520;
        private const int HeadH = 104;
        private const int RowH = 64;
        private const int FootH = 96;
        private const int PadX = 20;

        private readonly TrayApp _app;
        private readonly Config _cfg;
        private readonly List<NotifyRow> _rows = new List<NotifyRow>();
        private readonly int _H;

        private int _scroll;
        private int _contentH;
        private int _viewH;

        public NotifyForm(TrayApp app)
        {
            _app = app;
            _cfg = app.Cfg;

            int n = 0;
            for (int i = 0; i < app.Devices.Count; i++)
                if (!string.IsNullOrEmpty(app.Devices[i].Address)) n++;
            n = Math.Max(1, n);
            int want = HeadH + n * RowH + FootH;
            int maxLog = 620;
            try
            {
                Rectangle wa = Screen.PrimaryScreen.WorkingArea;
                maxLog = (int)(wa.Height / Ui.Scale) - 24;
            }
            catch { }
            _H = Math.Max(400, Math.Min(want, maxLog));

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(Ui.S(W), Ui.S(_H));
            BackColor = Ui.Bg;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            ShowInTaskbar = false;
            KeyPreview = true;
            Text = "电量推送白名单";
            try { Icon = IconFactory.AppIcon(); } catch { }

            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

            _viewH = _H - HeadH - FootH;
            _contentH = n * RowH;

            BuildRows();
            BuildFooter();
        }

        // ------------------------------------------------------------ 构建

        private void BuildRows()
        {
            for (int i = 0; i < _app.Devices.Count; i++)
            {
                // 只有蓝牙设备有 GATT 电池服务；外接 USB 设备没有推送这回事
                if (string.IsNullOrEmpty(_app.Devices[i].Address)) continue;
                NotifyRow row = new NotifyRow();
                row.Dev = _app.Devices[i];
                row.Probing = true;
                row.Width = Ui.S(W - PadX * 2);
                row.Height = Ui.S(RowH);
                row.InList = _cfg.NotifyWhitelist.Contains(Config.NormalizeAddress(row.Dev.Address));
                bool? cap = Gatt.Capability(row.Dev.Address);
                row.Capability = cap;
                row.Probing = cap == null;
                row.Toggled = OnRowToggled;
                row.CreateSwitch();
                row.Sw.Checked = row.InList;
                row.Loading = false;
                row.Sw.Enabled = cap != false;
                row.MouseWheel += delegate(object s, MouseEventArgs e) { ScrollBy(-e.Delta); };
                Controls.Add(row);
                _rows.Add(row);
            }
            LayoutRows();
            ProbeAll();
        }

        private void BuildFooter()
        {
            ButtonLink btnClear = new ButtonLink();
            btnClear.Text = "清空白名单";
            btnClear.Width = Ui.S(112); btnClear.Height = Ui.S(34);
            btnClear.Location = new Point(Ui.S(PadX), Ui.S(_H - 46));
            btnClear.Click += delegate
            {
                _cfg.SetNotifyWhitelist(null);
                _cfg.Save();
                _app.ApplyNotifyWhitelist();
                for (int i = 0; i < _rows.Count; i++)
                {
                    _rows[i].Loading = true;
                    _rows[i].InList = false;
                    _rows[i].Sw.Checked = false;
                    _rows[i].Loading = false;
                    _rows[i].Invalidate();
                }
                RefreshHint();
            };
            Controls.Add(btnClear);

            ButtonLink btnOk = new ButtonLink();
            btnOk.Text = "完成";
            btnOk.Accent = true;
            btnOk.Width = Ui.S(88); btnOk.Height = Ui.S(34);
            btnOk.Location = new Point(Ui.S(W - PadX - 88), Ui.S(_H - 46));
            btnOk.Click += delegate { Close(); };
            Controls.Add(btnOk);

            Switch swMaster = new Switch();
            swMaster.Checked = _cfg.ChargeNotify;
            swMaster.Location = new Point(Ui.S(W - PadX - 44), Ui.S(72));
            swMaster.CheckedChanged += delegate
            {
                _cfg.ChargeNotify = swMaster.Checked;
                Gatt.Notify = swMaster.Checked;
                Gatt.Kick();
                _cfg.Save();
                Invalidate();
                RefreshHint();
            };
            Controls.Add(swMaster);
        }

        private void LayoutRows()
        {
            for (int i = 0; i < _rows.Count; i++)
            {
                NotifyRow r = _rows[i];
                r.Location = new Point(Ui.S(PadX), Ui.S(HeadH + i * RowH - _scroll));
                r.Visible = (HeadH + i * RowH - _scroll) + RowH > HeadH &&
                            (HeadH + i * RowH - _scroll) < _H - FootH;
            }
        }

        private void ScrollBy(int delta)
        {
            int max = Math.Max(0, _contentH - _viewH);
            int v = _scroll + delta;
            if (v < 0) v = 0;
            if (v > max) v = max;
            if (v == _scroll) return;
            _scroll = v;
            LayoutRows();
        }

        /// <summary>后台探测每台设备支不支持推送，结果回填到行上。</summary>
        private void ProbeAll()
        {
            List<NotifyRow> rows = new List<NotifyRow>(_rows);
            Thread t = new Thread(delegate()
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    NotifyRow r = rows[i];
                    bool? cap = null;
                    try { cap = Gatt.ProbeNotify(r.Dev.Address); }
                    catch { }
                    try
                    {
                        if (IsDisposed || !IsHandleCreated) return;
                        NotifyRow row = r;
                        bool? c = cap;
                        BeginInvoke(new MethodInvoker(delegate
                        {
                            if (row.IsDisposed) return;
                            row.Probing = false;
                            row.Capability = c;
                            row.Sw.Enabled = c != false;
                            row.Invalidate();
                            RefreshHint();
                        }));
                    }
                    catch { }
                }
            });
            t.IsBackground = true;
            t.Name = "NotifyProbe";
            t.Start();
        }

        private void OnRowToggled(NotifyRow row, bool on)
        {
            List<string> list = new List<string>(_cfg.NotifyWhitelist);
            string mac = Config.NormalizeAddress(row.Dev.Address);
            if (on)
            {
                if (!list.Contains(mac)) list.Add(mac);
            }
            else list.Remove(mac);

            _cfg.SetNotifyWhitelist(list);
            _cfg.Save();
            _app.ApplyNotifyWhitelist();
            row.InList = on;
            row.Invalidate();
            RefreshHint();
            Invalidate();
        }

        /// <summary>底部那句"当前生效方式"的说明。</summary>
        private string Hint()
        {
            if (!_cfg.ChargeNotify) return "推送已关闭：所有设备都按 5~10 秒轮询";
            int n = _cfg.NotifyWhitelist.Count;
            if (n == 0) return "白名单为空：支持推送的设备自动订阅，其余轮询";
            int no = 0;
            for (int i = 0; i < _rows.Count; i++)
                if (_rows[i].Capability == false) no++;
            string extra = no > 0 ? "，其中 " + no + " 台不支持推送仍会轮询" : "";
            return "白名单 " + n + " 台：只有它们使用推送，其余设备轮询" + extra;
        }

        private void RefreshHint() { try { Invalidate(); } catch { } }

        // ------------------------------------------------------------ 绘制

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            using (SolidBrush b = new SolidBrush(Ui.Bg)) g.FillRectangle(b, ClientRectangle);
            g.ScaleTransform(Ui.Scale, Ui.Scale);
            Ui.DrawRect(g, Ui.Stroke, new RectangleF(0.5f, 0.5f, W - 1, _H - 1), 10, 1);

            using (Font ft = Ui.F(15f / Ui.Scale, FontStyle.Bold))
                Ui.DrawText(g, "电量推送白名单", ft, Ui.Text, new RectangleF(PadX, 18, 300, 24));
            using (Font fs = Ui.F(11f / Ui.Scale))
                Ui.DrawText(g, "勾选的设备只用推送、不再轮询；打开时会自动检测每台设备是否支持", fs, Ui.Faint,
                    new RectangleF(PadX, 42, W - PadX * 2 - 40, 16));

            using (Font fm = Ui.F(12.5f / Ui.Scale))
                Ui.DrawText(g, "启用推送订阅", fm, Ui.Text, new RectangleF(PadX, 68, 200, 24));
            using (Font fd = Ui.F(11f / Ui.Scale))
                Ui.DrawText(g, "关闭后全部设备都按 5~10 秒轮询", fd, Ui.Faint,
                    new RectangleF(PadX, 86, 320, 14));

            using (Pen p = new Pen(Ui.Stroke, 1))
                g.DrawLine(p, PadX, HeadH - 2, W - PadX, HeadH - 2);

            // 底部说明 + 分隔线
            using (Pen p = new Pen(Ui.Stroke, 1))
                g.DrawLine(p, PadX, _H - 92, W - PadX, _H - 92);
            using (Font fh = Ui.F(11f / Ui.Scale))
                Ui.DrawText(g, Hint(), fh, Ui.Dim,
                    new RectangleF(PadX, _H - 84, W - PadX * 2, 14), StringAlignment.Near);

            // 关闭按钮
            float cx = W - 34, cy = 24;
            using (Pen p = new Pen(Ui.Dim, 1.7f))
            {
                p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                g.DrawLine(p, cx - 5, cy - 5, cx + 5, cy + 5);
                g.DrawLine(p, cx + 5, cy - 5, cx - 5, cy + 5);
            }

            // 滚动提示
            if (_contentH > _viewH)
            {
                using (Font fs2 = Ui.F(10.5f / Ui.Scale))
                    Ui.DrawText(g, "滚动查看更多", fs2, Ui.Faint,
                        new RectangleF(W - PadX - 110, _H - 84, 110, 14), StringAlignment.Far);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Y < Ui.S(HeadH - 10)) Native.StartDrag(Handle);
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.X > Ui.S(W - 52) && e.X < Ui.S(W - 14) && e.Y > Ui.S(8) && e.Y < Ui.S(42)) Close();
            base.OnMouseUp(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            ScrollBy(-e.Delta / 120 * RowH);
            base.OnMouseWheel(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) Close();
            base.OnKeyDown(e);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ClientSize = new Size(Ui.S(W), Ui.S(_H));
            Ui.ApplyDarkTitle(Handle);
            ClampOnScreen();
        }

        private void ClampOnScreen()
        {
            try
            {
                Rectangle wa = Screen.FromControl(this).WorkingArea;
                int x = Math.Min(Left, wa.Right - Width - Ui.S(8));
                int y = Math.Min(Top, wa.Bottom - Height - Ui.S(8));
                x = Math.Max(wa.X + Ui.S(8), x);
                y = Math.Max(wa.Y + Ui.S(8), y);
                Location = new Point(x, y);
            }
            catch { }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= 0x20000;
                return cp;
            }
        }
    }

    /// <summary>白名单里的一行：设备名 + MAC / 状态 + 能力标签 + 开关。</summary>
    public class NotifyRow : Control
    {
        public BtDevice Dev;
        public bool? Capability;          // true 支持 / false 不支持 / null 未知
        public bool Probing;
        public bool InList;
        public Switch Sw;
        public Action<NotifyRow, bool> Toggled;

        private bool _loading = true;

        /// <summary>批量赋值期间置 true，避免每改一次开关就写一遍配置。</summary>
        public bool Loading { get { return _loading; } set { _loading = value; } }

        public NotifyRow()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        public void CreateSwitch()
        {
            Sw = new Switch();
            Sw.Location = new Point(Width - Sw.Width - Ui.S(12), (Height - Sw.Height) / 2);
            Sw.CheckedChanged += delegate
            {
                if (_loading) return;
                if (Toggled != null) Toggled(this, Sw.Checked);
            };
            Controls.Add(Sw);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            bool on = Dev != null && Dev.Connected;
            int swW = Sw == null ? Ui.S(44) : Sw.Width;

            float badgeW = Ui.S(74);
            float nameW = Width - swW - badgeW - Ui.S(30);

            using (Font fn = Ui.F(13.5f))
                Ui.DrawText(g, Ui.Trim(g, Dev == null ? "" : Dev.DisplayName, fn, nameW), fn,
                    on ? Ui.Text : Ui.Dim, new RectangleF(0, Ui.S(11), nameW, Ui.S(18)));

            StringBuilder sb = new StringBuilder();
            sb.Append(Dev == null ? "" : Dev.Address);
            sb.Append(on ? " · 已连接" : " · 未连接");
            if (Dev != null && Dev.Battery.HasValue) sb.Append(" · " + Dev.Battery.Value + "%");
            using (Font fs = Ui.F(11f))
                Ui.DrawText(g, sb.ToString(), fs, Ui.Faint, new RectangleF(0, Ui.S(32), nameW, Ui.S(15)));

            string badge;
            Color bc;
            if (Probing) { badge = "检测中…"; bc = Ui.Faint; }
            else if (Capability == true) { badge = "支持推送"; bc = Ui.Good; }
            else if (Capability == false) { badge = "不支持"; bc = Ui.Warn; }
            else { badge = "无法检测"; bc = Ui.Faint; }

            using (Font fb = Ui.F(11f))
                Ui.DrawText(g, badge, fb, bc,
                    new RectangleF(Width - swW - Ui.S(18) - badgeW, Ui.S(22), badgeW, Ui.S(16)),
                    StringAlignment.Far);

            using (Pen p = new Pen(ColorTranslator.FromHtml("#232833"), 1))
                g.DrawLine(p, 0, Height - 1, Width, Height - 1);
        }
    }
}
