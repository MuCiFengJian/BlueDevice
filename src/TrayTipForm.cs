using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace BlueDevice
{
    /// <summary>
    /// 托盘悬停信息卡：鼠标停在托盘图标上时弹出，
    /// 逐台显示设备名 / 电量 / 充电状态，光标离开托盘区域后自动消失。
    /// 不抢焦点（WS_EX_NOACTIVATE），圆角 + 投影，风格与主面板一致。
    /// 系统自带的托盘提示已在 App 侧禁用（_tray.Text 置空），只留本卡片。
    /// </summary>
    public class TrayTipForm : Form
    {
        private const int W = 320;
        private const int HeadH = 68;
        private const int RowH = 56;
        private const int FootH = 36;
        private const int PadX = 15;
        private const int MaxRows = 12;

        /// <summary>点击信息卡（打开主面板用）。</summary>
        public Action Clicked;

        private sealed class Row
        {
            public string Name;
            public DeviceKind Kind;
            public LinkKind Link;
            public int? Battery;
            public bool Charging;
            public bool ChargeFull;
            public bool ChargeEstimate;
            public bool Connected;
        }

        private readonly List<Row> _rows = new List<Row>();
        private int _connCount;
        private int _totalCount;
        private int _chargeCount;
        private int _hiddenCount;
        private int _contentSig = int.MinValue;
        private int _hoverRow = -1;

        public TrayTipForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = Ui.Bg;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            Text = "BlueDevice";

            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

            Size = new Size(Ui.S(W), Ui.S(HeadH + FootH));
        }

        /// <summary>不抢焦点：悬停信息卡永远不该把键盘焦点从别的窗口偷走。</summary>
        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x08000000 | 0x00000080;   // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
                cp.ClassStyle |= 0x20000;                 // CS_DROPSHADOW
                return cp;
            }
        }

        /// <summary>
        /// 逻辑坐标下的字体：缩放由 Graphics 变换负责（ScaleTransform），
        /// 字体本体必须按未缩放尺寸创建，否则会被二次放大——发虚、比例失调。
        /// 与 MainForm.LF 同一约定。
        /// </summary>
        private static Font LF(float px)
        {
            return Ui.F(px / (Ui.Scale <= 0.01f ? 1f : Ui.Scale));
        }

        private static Font LF(float px, FontStyle style)
        {
            return Ui.F(px / (Ui.Scale <= 0.01f ? 1f : Ui.Scale), style);
        }

        // ------------------------------------------------------------ 数据

        /// <summary>按当前设备列表刷新内容；内容没变就跳过重排（悬停期间定时调用）。</summary>
        public void UpdateData(List<BtDevice> devices, Config cfg)
        {
            int sig = 17;
            int conn = 0, charging = 0;
            for (int i = 0; i < devices.Count; i++)
            {
                BtDevice d = devices[i];
                if (d.Connected) conn++;
                if (d.Connected && (d.Charging || d.ChargeFull)) charging++;
                unchecked
                {
                    sig = sig * 31 + (d.Key == null ? 0 : d.Key.GetHashCode());
                    sig = sig * 31 + (d.DisplayName == null ? 0 : d.DisplayName.GetHashCode());
                    sig = sig * 31 + (d.Battery.HasValue ? d.Battery.Value : -1);
                    sig = sig * 31 + ((d.Charging ? 1 : 0) | (d.ChargeFull ? 2 : 0)
                        | (d.Connected ? 4 : 0) | (d.ChargeEstimate ? 8 : 0));
                }
            }
            if (sig == _contentSig && _rows.Count > 0) return;
            _contentSig = sig;

            _rows.Clear();
            _connCount = conn;
            _totalCount = devices.Count;
            _chargeCount = charging;

            // 已连接的排前面，离线的垫底（灰显）；超过上限只展示前 12 台
            List<BtDevice> ordered = new List<BtDevice>(devices);
            ordered.Sort(delegate(BtDevice a, BtDevice b)
            {
                if (a.Connected != b.Connected) return a.Connected ? -1 : 1;
                return a.GroupRank.CompareTo(b.GroupRank);
            });

            int show = Math.Min(ordered.Count, MaxRows);
            for (int i = 0; i < ordered.Count; i++)
            {
                if (i >= show) break;
                BtDevice d = ordered[i];
                Row r = new Row();
                r.Name = d.DisplayName;
                r.Kind = d.Kind;
                r.Link = d.Link;
                r.Battery = d.Battery;
                r.Charging = d.Charging;
                r.ChargeFull = d.ChargeFull;
                r.ChargeEstimate = d.ChargeEstimate;
                r.Connected = d.Connected;
                _rows.Add(r);
            }
            _hiddenCount = ordered.Count - show;

            ClientSize = new Size(Ui.S(W), Ui.S(HeadH + _rows.Count * RowH + FootH));
            Invalidate();
        }

        /// <summary>光标是否落在信息卡上（含边缘余量，避免 1px 缝隙闪断）。</summary>
        public bool ContainsCursor()
        {
            Point p = Native.CursorPos();
            Rectangle b = Bounds;
            b.Inflate(10, 10);
            return b.Contains(p);
        }

        /// <summary>出现在托盘图标旁：托盘在下方时向上弹，托盘在上方时向下弹，始终留在工作区内。</summary>
        public void ShowNear(Point screenPos)
        {
            try
            {
                Rectangle wa = Screen.FromPoint(screenPos).WorkingArea;
                int x = screenPos.X - Width + Ui.S(56);
                int y;
                if (screenPos.Y > wa.Y + wa.Height / 2) y = screenPos.Y - Height - Ui.S(12);  // 托盘在下 → 卡片在上
                else y = screenPos.Y + Ui.S(28);

                if (x + Width > wa.Right - Ui.S(8)) x = wa.Right - Width - Ui.S(8);
                if (x < wa.X + Ui.S(8)) x = wa.X + Ui.S(8);
                if (y + Height > wa.Bottom - Ui.S(8)) y = wa.Bottom - Height - Ui.S(8);
                if (y < wa.Y + Ui.S(8)) y = wa.Y + Ui.S(8);

                Location = new Point(x, y);
                if (!Visible) Show();
                else Invalidate();
            }
            catch { }
        }

        // ------------------------------------------------------------ 绘制

        private int TotalH { get { return HeadH + _rows.Count * RowH + FootH; } }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.ScaleTransform(Ui.Scale, Ui.Scale);

            // 卡片底：轻微纵向渐变 + 描边，比纯色块更「浮」
            RectangleF card = new RectangleF(0.5f, 0.5f, W - 1, TotalH - 1);
            using (GraphicsPath p = Ui.RoundRect(card, 12))
            using (LinearGradientBrush b = new LinearGradientBrush(
                new RectangleF(0, 0, W, TotalH),
                ColorTranslator.FromHtml("#171C26"), ColorTranslator.FromHtml("#11151D"), 90f))
                g.FillPath(b, p);
            using (GraphicsPath p = Ui.RoundRect(card, 12))
            using (Pen pen = new Pen(ColorTranslator.FromHtml("#2C3444"), 1))
                g.DrawPath(pen, p);
            // 顶部一线高光
            using (GraphicsPath p = Ui.RoundRect(new RectangleF(15, 1, W - 30, 1.2f), 0.6f))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(22, 255, 255, 255)))
                g.FillPath(b, p);

            PaintHeader(g);

            using (Pen p = new Pen(ColorTranslator.FromHtml("#232A38"), 1))
                g.DrawLine(p, PadX, HeadH - 10, W - PadX, HeadH - 10);

            for (int i = 0; i < _rows.Count; i++) PaintRow(g, _rows[i], HeadH + i * RowH, i == _hoverRow);

            // ---- 底部提示 ----
            float fy = HeadH + _rows.Count * RowH;
            using (Pen p = new Pen(ColorTranslator.FromHtml("#20262F"), 1))
                g.DrawLine(p, PadX, fy + 2, W - PadX, fy + 2);
            string foot = _hiddenCount > 0
                ? "还有 " + _hiddenCount + " 台未显示 · 左键打开面板"
                : "左键打开面板 · 右键菜单";
            using (Font ff = LF(10.5f))
                Ui.DrawText(g, foot, ff, Ui.Faint,
                    new RectangleF(PadX, fy + 11, W - PadX * 2, 16), StringAlignment.Center);
        }

        private void PaintHeader(Graphics g)
        {
            // 与托盘同款蓝牙状态牌：有设备在线绿 / 全离线灰（两种颜色区分）
            RectangleF plate = new RectangleF(PadX, 18, 32, 32);
            IconFactory.DrawBtPlate(g, plate, _connCount > 0);
            RectangleF rune = new RectangleF(plate.X + 7.5f, plate.Y + 5f, 17, 22);
            IconFactory.DrawGlyph(g, rune, Color.FromArgb(52, 0, 0, 0), 3.8f);
            IconFactory.DrawGlyph(g, rune, Color.White, 2.6f);

            using (Font ft = LF(14.5f, FontStyle.Bold))
                Ui.DrawText(g, "BlueDevice", ft, Ui.Text, new RectangleF(56, 18, 170, 22));

            string summary = "已连接 " + _connCount + " / " + _totalCount + " 台";
            if (_chargeCount > 0) summary += " · " + _chargeCount + " 台充电中";
            using (Font fs = LF(11f))
                Ui.DrawText(g, summary, fs, _connCount > 0 ? Ui.Good : Ui.Dim,
                    new RectangleF(56, 41, W - 56 - PadX, 17));
        }

        private void PaintRow(Graphics g, Row r, float top, bool hover)
        {
            // 悬停底色（卡片可点，给一点反馈）
            if (hover)
                Ui.Fill(g, ColorTranslator.FromHtml("#1D2430"),
                    new RectangleF(8, top + 3, W - 16, RowH - 6), 10);

            // 类型图标底座
            RectangleF chip = new RectangleF(PadX, top + 9, 38, 38);
            using (GraphicsPath p = Ui.RoundRect(chip, 11))
            using (LinearGradientBrush b = new LinearGradientBrush(chip,
                ColorTranslator.FromHtml("#273040"), ColorTranslator.FromHtml("#1F2733"), 90f))
                g.FillPath(b, p);
            IconFactory.DrawKindGlyph(g, new RectangleF(chip.X + 6, chip.Y + 6, 26, 26),
                r.Kind, Ui.LinkColor(r.Link), 1.8f);

            float tx = PadX + 48;
            float rightX = W - PadX;
            float nameW = rightX - 84 - tx;

            // 第一行：设备名 + 电量百分比
            using (Font fn = LF(13f))
                Ui.DrawText(g, Ui.Trim(g, r.Name ?? "", fn, nameW), fn,
                    r.Connected ? Ui.Text : Ui.Dim, new RectangleF(tx, top + 8, nameW, 20));

            string pctText = r.Battery.HasValue
                ? (r.ChargeEstimate ? "≈" + r.Battery.Value + "%" : r.Battery.Value + "%")
                : "—";
            Color pctColor = r.Connected
                ? (r.Battery.HasValue ? Ui.BatteryColor(r.Battery.Value, 20) : Ui.Faint)
                : Ui.Faint;
            using (Font fp = LF(15.5f, FontStyle.Bold))
                Ui.DrawText(g, pctText, fp, pctColor,
                    new RectangleF(rightX - 78, top + 6, 78, 23), StringAlignment.Far);

            // 第二行：状态胶囊（充电中 / 已充满）或 状态点 + 文案
            float sy = top + 32;
            if (r.Connected && r.Charging && !r.ChargeFull)
            {
                RectangleF pill = new RectangleF(tx, sy, 68, 19);
                Ui.Fill(g, Color.FromArgb(36, 255, 197, 61), pill, 9.5f);
                Ui.DrawBolt(g, new RectangleF(tx + 9, sy + 4, 7, 11), Ui.Charge);
                using (Font fs = LF(10.5f, FontStyle.Bold))
                    Ui.DrawText(g, "充电中", fs, Ui.Charge, new RectangleF(tx + 19, sy, 48, 19));
            }
            else if (r.Connected && r.ChargeFull)
            {
                RectangleF pill = new RectangleF(tx, sy, 68, 19);
                Ui.Fill(g, Color.FromArgb(32, 53, 208, 127), pill, 9.5f);
                using (Font fs = LF(10.5f, FontStyle.Bold))
                    Ui.DrawText(g, "已充满", fs, Ui.Good, new RectangleF(tx, sy, 68, 19),
                        StringAlignment.Center);
            }
            else
            {
                Color dot = r.Connected ? Ui.Good : Ui.Faint;
                using (SolidBrush b = new SolidBrush(dot))
                    g.FillEllipse(b, tx + 1.5f, sy + 7, 5.5f, 5.5f);
                using (Font fs = LF(11f))
                    Ui.DrawText(g, r.Connected ? "已连接" : "未连接", fs,
                        r.Connected ? Ui.Dim : Ui.Faint, new RectangleF(tx + 12, sy, 72, 19));
            }

            // 迷你电量条（右下，圆头轨道 + 渐变填充）；无法获取电量时画虚线空心条
            float barW = 58, barH = 5.5f;
            RectangleF bar = new RectangleF(rightX - barW, top + 36, barW, barH);
            if (r.Battery.HasValue)
            {
                Ui.Fill(g, ColorTranslator.FromHtml("#252C3A"), bar, barH / 2f);
                float w = barW * Math.Max(0, Math.Min(100, r.Battery.Value)) / 100f;
                if (w > 1.2f)
                {
                    Color barColor = r.Connected
                        ? (r.Charging || r.ChargeFull ? Ui.Charge : Ui.BatteryColor(r.Battery.Value, 20))
                        : Ui.OffBar;
                    Color topC = Color.FromArgb(255,
                        Math.Min(255, barColor.R + 36), Math.Min(255, barColor.G + 36), Math.Min(255, barColor.B + 36));
                    RectangleF fill = new RectangleF(bar.X, bar.Y, w, barH);
                    using (GraphicsPath p = Ui.RoundRect(fill, barH / 2f))
                    using (LinearGradientBrush b = new LinearGradientBrush(fill, topC, barColor, 90f))
                        g.FillPath(b, p);
                }
            }
            else
            {
                Ui.DrawNoBatteryTrack(g, bar, barH / 2f);
            }

            // 行间细分隔线
            if (top + RowH < HeadH + _rows.Count * RowH - 0.5f)
            {
                using (Pen p = new Pen(ColorTranslator.FromHtml("#1E242F"), 1))
                    g.DrawLine(p, tx, top + RowH - 1, rightX, top + RowH - 1);
            }
        }

        // ------------------------------------------------------------ 交互

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int row = (int)((e.Y / Ui.Scale - HeadH) / RowH);
            if (e.Y / Ui.Scale < HeadH || row < 0 || row >= _rows.Count) row = -1;
            if (row != _hoverRow)
            {
                _hoverRow = row;
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (_hoverRow != -1)
            {
                _hoverRow = -1;
                Invalidate();
            }
            base.OnMouseLeave(e);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (Clicked != null) Clicked();
            base.OnMouseClick(e);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            try { Ui.ApplyDarkTitle(Handle); }
            catch { }
        }
    }
}
