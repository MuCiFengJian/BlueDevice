using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace BlueDevice
{
    /// <summary>设置面板。</summary>
    public class SettingsForm : Form
    {
        private const int W = 460;
        private const int H = 792;      // 1080p@125% 工作区约 825 逻辑像素，控制在范围内
        private const int RowH = 38;
        private const int SectionH = 22;
        private const int TopY = 60;

        private readonly TrayApp _app;
        private readonly Config _cfg;
        private bool _closeHover;

        public SettingsForm(TrayApp app)
        {
            _app = app;
            _cfg = app.Cfg;

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(Ui.S(W), Ui.S(H));
            BackColor = Ui.Bg;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            ShowInTaskbar = false;
            KeyPreview = true;
            Text = "BlueDevice 设置";
            try { Icon = IconFactory.AppIcon(); } catch { }

            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

            int y = TopY;

            // ---- 托盘与外观 ----
            AddSection("托盘与外观", ref y);

            Segmented seg = new Segmented();
            seg.Items = new string[] { "蓝牙", "数字", "圆环", "电池", "图片" };
            seg.Width = 300;
            seg.SelectedIndex = StyleIndex(_cfg.IconStyle);
            seg.SelectedIndexChanged += delegate
            {
                _cfg.IconStyle = StyleName(seg.SelectedIndex);
                _app.UpdateTrayIcon();
                _app.SaveConfig();
            };
            AddRow("托盘图标样式", "图片样式需在 assets 目录放 0.png ~ 100.png", seg, ref y);

            AddRow("图标颜色跟随连接状态", "已连接绿色，未连接灰色", MakeSwitch(_cfg.FollowConnectionColor,
                delegate(bool v) { _cfg.FollowConnectionColor = v; _app.UpdateTrayIcon(); }), ref y);

            AddRow("低电量时图标变红", "", MakeSwitch(_cfg.LowBatteryRed,
                delegate(bool v) { _cfg.LowBatteryRed = v; _app.UpdateTrayIcon(); }), ref y);

            AddRow("窗口置顶", "面板始终浮在其它窗口上方", MakeSwitch(_cfg.PinTop,
                delegate(bool v) { _cfg.PinTop = v; _app.ApplyPinTop(); }), ref y);

            // ---- 设备与电量 ----
            AddSection("设备与电量", ref y);

            AddRow("显示未连接的设备", "关闭后只看当前在线设备", MakeSwitch(_cfg.ShowDisconnected,
                delegate(bool v) { _cfg.ShowDisconnected = v; _app.RefreshNow(false); }), ref y);

            AddRow("显示外接设备", "USB 键鼠、2.4G 接收器、U 盘（板载设备不显示）",
                MakeSwitch(_cfg.ShowLocal,
                delegate(bool v) { _cfg.ShowLocal = v; _app.RefreshNow(false); }), ref y);

            AddRow("只显示电量最低的设备", "忽略手动选择，自动跟踪最需要充电的设备",
                MakeSwitch(_cfg.LowestBatteryOnly, delegate(bool v)
                {
                    _cfg.LowestBatteryOnly = v;
                    _app.UpdateTrayIcon();
                    _app.RefreshNow(false);
                }), ref y);

            Stepper stRefresh = new Stepper();
            stRefresh.Minimum = 5; stRefresh.Maximum = 120; stRefresh.Step = 5;
            stRefresh.Value = _cfg.RefreshSeconds; stRefresh.Suffix = " 秒";
            stRefresh.ValueChanged += delegate
            {
                _cfg.RefreshSeconds = stRefresh.Value;
                Gatt.PollSeconds = _cfg.ChargePollSeconds;
                Gatt.SetRefresh(_cfg.RefreshSeconds);
                _app.ResetTimer();
                _app.SaveConfig();
            };
            AddRow("自动刷新间隔", "", stRefresh, ref y);

            AddRow("检测充电状态", "读取设备 GATT 电池服务，显示实时电量与「充电中」", MakeSwitch(_cfg.ChargeDetect,
                delegate(bool v)
                {
                    _cfg.ChargeDetect = v;
                    Gatt.Enabled = v;
                    if (v) { Gatt.Start(); Gatt.Kick(); }
                    _app.RefreshNow(false);
                }), ref y);

            ButtonLink btnNotify = new ButtonLink();
            btnNotify.Text = "管理…";
            btnNotify.Width = Ui.S(80); btnNotify.Height = Ui.S(28);
            btnNotify.Click += delegate { OpenNotifyWhitelist(); };
            AddRow("电量推送白名单", "名单内只用推送，也可在设备 ⋯ 菜单里加入", btnNotify, ref y);

            Stepper stLow = new Stepper();
            stLow.Minimum = 5; stLow.Maximum = 60; stLow.Step = 5;
            stLow.Value = _cfg.LowBatteryThreshold; stLow.Suffix = " %";
            stLow.ValueChanged += delegate
            {
                _cfg.LowBatteryThreshold = stLow.Value;
                _app.UpdateTrayIcon();
                _app.SaveConfig();
            };
            AddRow("低电量提醒阈值", "", stLow, ref y);

            Stepper stName = new Stepper();
            stName.Minimum = 8; stName.Maximum = 40; stName.Step = 2;
            stName.Value = _cfg.MaxNameLength; stName.Suffix = " 字";
            stName.ValueChanged += delegate
            {
                _cfg.MaxNameLength = stName.Value;
                _app.SaveConfig();
                _app.RefreshNow(false);
            };
            AddRow("设备名称最大长度", "用于托盘提示，避免文字被截断", stName, ref y);

            // ---- 通知与系统 ----
            AddSection("通知与系统", ref y);

            AddRow("低电量通知", "", MakeSwitch(_cfg.NotifyLowBattery,
                delegate(bool v) { _cfg.NotifyLowBattery = v; }), ref y);

            AddRow("连接状态通知", "重连 / 断开时各弹一条", MakeSwitch(
                _cfg.NotifyReconnect || _cfg.NotifyDisconnect, delegate(bool v)
                {
                    _cfg.NotifyReconnect = v;
                    _cfg.NotifyDisconnect = v;
                }), ref y);

            AddRow("设备增减通知", "插上 / 拔掉 USB 设备时提醒", MakeSwitch(
                _cfg.NotifyAdded || _cfg.NotifyRemoved, delegate(bool v)
                {
                    _cfg.NotifyAdded = v;
                    _cfg.NotifyRemoved = v;
                }), ref y);

            AddRow("开机自动启动", "写入当前用户启动项，无系统权限要求", MakeSwitch(_cfg.AutoStart,
                delegate(bool v)
                {
                    _cfg.AutoStart = v;
                    Startup.Set(v);
                    _app.SaveConfig();
                }), ref y);

            // 底部按钮
            ButtonLink btnCfg = new ButtonLink();
            btnCfg.Text = "打开配置文件";
            btnCfg.Width = Ui.S(108); btnCfg.Height = Ui.S(32);
            btnCfg.Location = new Point(Ui.S(20), Ui.S(H - 44));
            btnCfg.Click += delegate { _app.OpenConfigFile(); };
            Controls.Add(btnCfg);

            ButtonLink btnOk = new ButtonLink();
            btnOk.Text = "完成";
            btnOk.Accent = true;
            btnOk.Width = Ui.S(88); btnOk.Height = Ui.S(32);
            btnOk.Location = new Point(Ui.S(W - 108), Ui.S(H - 44));
            btnOk.Click += delegate { Close(); };
            Controls.Add(btnOk);
        }

        /// <summary>关闭按钮（叉号）的命中区域（逻辑坐标）。</summary>
        private RectangleF CloseRect
        {
            get { return new RectangleF(W - 46, 15, 28, 28); }
        }

        private bool InCloseArea(Point physical)
        {
            return physical.X > Ui.S(W - 50) && physical.X < Ui.S(W - 14)
                && physical.Y > Ui.S(12) && physical.Y < Ui.S(46);
        }

        private void OpenNotifyWhitelist()
        {
            using (NotifyForm f = new NotifyForm(_app))
            {
                f.TopMost = TopMost;
                f.ShowDialog(this);
            }
            _app.RefreshNow(false);
        }

        private void AddSection(string title, ref int y)
        {
            SectionHeader s = new SectionHeader();
            s.Title = title;
            s.Location = new Point(Ui.S(20), Ui.S(y));
            s.Size = new Size(Ui.S(W - 40), Ui.S(SectionH));
            Controls.Add(s);
            y += SectionH;
        }

        private void AddRow(string title, string desc, Control right, ref int y)
        {
            SettingRow row = new SettingRow();
            row.Title = title;
            row.Desc = desc ?? "";
            row.Location = new Point(Ui.S(20), Ui.S(y));
            row.Size = new Size(Ui.S(W - 40), Ui.S(RowH));
            row.Attach(right);
            Controls.Add(row);
            y += RowH;
        }

        private Switch MakeSwitch(bool value, Action<bool> onChange)
        {
            Switch s = new Switch();
            s.Checked = value;
            s.CheckedChanged += delegate
            {
                onChange(s.Checked);
                _app.SaveConfig();
            };
            return s;
        }

        private static int StyleIndex(string style)
        {
            if (style == "number") return 1;
            if (style == "ring") return 2;
            if (style == "battery") return 3;
            if (style == "image") return 4;
            return 0;
        }

        private static string StyleName(int idx)
        {
            switch (idx)
            {
                case 1: return "number";
                case 2: return "ring";
                case 3: return "battery";
                case 4: return "image";
                default: return "bt";
            }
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

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ClientSize = new Size(Ui.S(W), Ui.S(H));
            Ui.ApplyDarkTitle(Handle);
            ClampOnScreen();
        }

        /// <summary>CenterParent 在 Per-Monitor DPI 下同样会算偏，这里把窗口拉回工作区内。</summary>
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

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Ui.ApplyDarkTitle(Handle);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            using (SolidBrush b = new SolidBrush(Ui.Bg)) g.FillRectangle(b, ClientRectangle);
            g.ScaleTransform(Ui.Scale, Ui.Scale);
            Ui.DrawRect(g, Ui.Stroke, new RectangleF(0.5f, 0.5f, W - 1, H - 1), 10, 1);

            using (Font ft = Ui.F(15f / Ui.Scale, FontStyle.Bold))
                Ui.DrawText(g, "设置", ft, Ui.Text, new RectangleF(20, 14, 200, 24));
            using (Font fs = Ui.F(11f / Ui.Scale))
                Ui.DrawText(g, "修改即时生效，同时写入 BlueDevice.toml", fs, Ui.Faint,
                    new RectangleF(20, 38, W - 80, 16));

            // 关闭按钮（叉号）：悬停时高亮底色
            RectangleF rClose = CloseRect;
            if (_closeHover)
            {
                Ui.Fill(g, ColorTranslator.FromHtml("#3A2026"), rClose, 8);
                using (Pen p = new Pen(ColorTranslator.FromHtml("#FF6B6B"), 1.7f))
                {
                    p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                    g.DrawLine(p, rClose.X + 10, rClose.Y + 10, rClose.X + 18, rClose.Y + 18);
                    g.DrawLine(p, rClose.X + 18, rClose.Y + 10, rClose.X + 10, rClose.Y + 18);
                }
            }
            else
            {
                using (Pen p = new Pen(Ui.Dim, 1.7f))
                {
                    p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                    g.DrawLine(p, rClose.X + 10, rClose.Y + 10, rClose.X + 18, rClose.Y + 18);
                    g.DrawLine(p, rClose.X + 18, rClose.Y + 10, rClose.X + 10, rClose.Y + 18);
                }
            }

            using (Pen p = new Pen(Ui.Stroke, 1))
                g.DrawLine(p, 20, H - 58, W - 20, H - 58);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            // 叉号悬停高亮
            bool hov = InCloseArea(e.Location);
            if (hov != _closeHover)
            {
                _closeHover = hov;
                Cursor = hov ? Cursors.Hand : Cursors.Default;
                Invalidate(new Rectangle(
                    Ui.S(W - 50), Ui.S(12), Ui.S(40), Ui.S(38)));
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            // 叉号区域不启动拖拽 —— 否则拖拽循环会吞掉 MouseUp，导致叉号点了没反应
            if (!InCloseArea(e.Location) && e.Y < Ui.S(TopY - 8)) Native.StartDrag(Handle);
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (InCloseArea(e.Location)) Close();
            base.OnMouseUp(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) Close();
            base.OnKeyDown(e);
        }
    }

    /// <summary>设置里的分组小节标题（如「托盘与外观」）。</summary>
    public class SectionHeader : Control
    {
        public string Title = "";

        public SectionHeader()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw |
                     ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            using (Font f = Ui.F(11f, FontStyle.Bold))
                Ui.DrawText(g, Title, f, ColorTranslator.FromHtml("#8FA0BF"),
                    new RectangleF(0, Ui.S(4), Width - Ui.S(30), Ui.S(16)));

            // 标题右侧一条渐弱细线
            float textW = 0;
            using (Font f = Ui.F(11f, FontStyle.Bold))
            {
                SizeF sz = g.MeasureString(Title, f);
                textW = sz.Width;
            }
            float lx = Ui.S(6) + textW + 8;
            float ly = Ui.S(12);
            if (lx < Width - 6)
            {
                using (Pen p = new Pen(ColorTranslator.FromHtml("#2A3140"), 1))
                    g.DrawLine(p, lx, ly, Width - 2, ly);
            }
        }
    }

    /// <summary>底部文字按钮。</summary>
    public class ButtonLink : Control
    {
        public bool Accent;
        private bool _hover;

        public ButtonLink()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Height = 34;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Font = Ui.F(12.5f);
            ForeColor = Ui.Text;
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            RectangleF r = new RectangleF(0, 0, Width, Height);
            Color bg = Accent
                ? (_hover ? ColorTranslator.FromHtml("#5F9BFF") : Ui.Accent)
                : (_hover ? ColorTranslator.FromHtml("#2A3140") : ColorTranslator.FromHtml("#232833"));
            Ui.Fill(g, bg, r, 9);
            Ui.DrawText(g, Text, Ui.F(12.5f), Accent ? Color.White : Ui.Text, r,
                StringAlignment.Center, StringAlignment.Center);
        }
    }

    /// <summary>输入框（设置别名用）。</summary>
    public class PromptForm : Form
    {
        private readonly TextBox _box;

        private PromptForm(string title, string label, string value)
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(Ui.S(380), Ui.S(176));
            BackColor = Ui.Bg;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            ShowInTaskbar = false;
            Text = title;
            KeyPreview = true;

            Label lbl = new Label();
            lbl.Text = title;
            lbl.Font = Ui.F(14f, FontStyle.Bold);
            lbl.ForeColor = Ui.Text;
            lbl.BackColor = Color.Transparent;
            lbl.AutoSize = false;
            lbl.SetBounds(Ui.S(20), Ui.S(18), Ui.S(340), Ui.S(24));
            Controls.Add(lbl);

            Label sub = new Label();
            sub.Text = label;
            sub.Font = Ui.F(11.5f);
            sub.ForeColor = Ui.Faint;
            sub.BackColor = Color.Transparent;
            sub.AutoSize = false;
            sub.SetBounds(Ui.S(20), Ui.S(44), Ui.S(340), Ui.S(20));
            Controls.Add(sub);

            _box = new TextBox();
            _box.Text = value ?? "";
            _box.Font = Ui.F(13f);
            _box.BackColor = ColorTranslator.FromHtml("#232833");
            _box.ForeColor = Ui.Text;
            _box.BorderStyle = BorderStyle.FixedSingle;
            _box.SetBounds(Ui.S(20), Ui.S(74), Ui.S(340), Ui.S(28));
            _box.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) { DialogResult = DialogResult.OK; Close(); }
                if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); }
            };
            Controls.Add(_box);

            ButtonLink ok = new ButtonLink();
            ok.Text = "确定";
            ok.Accent = true;
            ok.Width = 88;
            ok.SetBounds(Ui.S(272), Ui.S(124), Ui.S(88), Ui.S(34));
            ok.Click += delegate { DialogResult = DialogResult.OK; Close(); };
            Controls.Add(ok);

            ButtonLink cancel = new ButtonLink();
            cancel.Text = "取消";
            cancel.Width = 88;
            cancel.SetBounds(Ui.S(174), Ui.S(124), Ui.S(88), Ui.S(34));
            cancel.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
            Controls.Add(cancel);
        }

        public string Value { get { return _box.Text; } }

        public static string Ask(IWin32Window owner, string title, string label, string value)
        {
            using (PromptForm f = new PromptForm(title, label, value))
            {
                f.StartPosition = FormStartPosition.CenterParent;
                return f.ShowDialog(owner) == DialogResult.OK ? f.Value : null;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Ui.ApplyDarkTitle(Handle);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            using (SolidBrush b = new SolidBrush(Ui.Bg)) e.Graphics.FillRectangle(b, ClientRectangle);
            Ui.DrawRect(e.Graphics, Ui.Stroke, new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), 8, 1);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Y < Ui.S(64)) Native.StartDrag(Handle);
            base.OnMouseDown(e);
        }
    }
}
