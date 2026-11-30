using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace BlueDevice
{
    /// <summary>
    /// 状态栏通知气泡：无论停在哪个界面（主面板 / 设置 / 侧栏），通知都固定
    /// 从任务栏通知区（屏幕右下、任务栏上方）弹出，多条自动堆叠，约 4 秒自动消失，
    /// 点击单条即关掉该条。不抢焦点（WS_EX_NOACTIVATE），风格与托盘悬停卡一致。
    /// 替代原来画在主面板内部的 Toast（面板收起或停在设置页时根本看不见）。
    /// </summary>
    public class ToastForm : Form
    {
        private const int W = 340;
        private const int PadX = 14;
        private const int Gap = 8;
        private const int IconChip = 36;
        private const int ItemH = 52;          // 纯消息
        private const int ItemH2 = 68;         // 标题 + 消息
        private const int MaxItems = 4;
        private const int LifeMs = 4000;       // 与系统气泡一致

        private sealed class Item
        {
            public string Title;
            public string Msg;
            public DateTime Expire;
        }

        private static readonly object Gate = new object();
        private static ToastForm _inst;

        private readonly List<Item> _items = new List<Item>();
        private readonly Timer _timer;

        private ToastForm()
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

            _timer = new Timer();
            _timer.Interval = 200;
            _timer.Tick += OnTick;
        }

        /// <summary>不抢焦点：通知永远不该把键盘焦点从别的窗口偷走。</summary>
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

        // ------------------------------------------------------------ 对外入口

        /// <summary>弹一条消息通知（线程安全；任何界面下都出现在状态栏上方）。</summary>
        public static void Show(string msg)
        {
            Show(null, msg);
        }

        /// <summary>弹一条带标题的通知。</summary>
        public static void Show(string title, string msg)
        {
            if (string.IsNullOrEmpty(msg) && string.IsNullOrEmpty(title)) return;
            lock (Gate)
            {
                if (_inst == null || _inst.IsDisposed)
                {
                    try { _inst = new ToastForm(); }
                    catch { return; }
                }
                ToastForm f = _inst;
                if (f.IsHandleCreated && f.InvokeRequired)
                {
                    try { f.BeginInvoke(new Action(() => f.Add(title, msg))); }
                    catch { }
                    return;
                }
                f.Add(title, msg);
            }
        }

        /// <summary>自检截图入口：返回当前气泡窗口（没有就先弹两条样例）。</summary>
        public static Form Snapshot()
        {
            Show("设备已连接 · Inphic In9 Mouse");
            Show("正在充电", "LANGTU BT5.0_1 电量 46%");
            lock (Gate) { return _inst; }
        }

        private void Add(string title, string msg)
        {
            // 同一条内容在 2 秒内重复弹（连接流程常见）：只顺延消失时间，不叠新条
            for (int i = _items.Count - 1; i >= 0 && i >= _items.Count - 2; i--)
            {
                Item old = _items[i];
                if (old.Title == title && old.Msg == msg)
                {
                    old.Expire = DateTime.Now.AddMilliseconds(LifeMs);
                    return;
                }
            }

            Item it = new Item();
            it.Title = title ?? "";
            it.Msg = msg ?? "";
            it.Expire = DateTime.Now.AddMilliseconds(LifeMs);
            _items.Add(it);
            while (_items.Count > MaxItems) _items.RemoveAt(0);

            Relayout();
            if (!Visible) Show();
            _timer.Start();
            Invalidate();
        }

        /// <summary>重排：最新一条贴着任务栏（底部），旧的向上堆。</summary>
        private void Relayout()
        {
            int h = 12;
            for (int i = 0; i < _items.Count; i++)
            {
                h += (_items[i].Title.Length > 0 ? ItemH2 : ItemH);
                if (i < _items.Count - 1) h += Gap;
            }
            h += 12;

            Size = new Size(Ui.S(W), Ui.S(h));

            try
            {
                Rectangle wa = Screen.PrimaryScreen.WorkingArea;
                int x = wa.Right - Width - Ui.S(14);
                int y = wa.Bottom - Height - Ui.S(14);
                Location = new Point(x, y);
            }
            catch { }
        }

        private void OnTick(object sender, EventArgs e)
        {
            DateTime now = DateTime.Now;
            bool dropped = false;
            for (int i = _items.Count - 1; i >= 0; i--)
            {
                if (now > _items[i].Expire)
                {
                    _items.RemoveAt(i);
                    dropped = true;
                }
            }
            if (_items.Count == 0)
            {
                _timer.Stop();
                if (Visible) Hide();
                return;
            }
            if (dropped) Relayout();
            Invalidate();
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            // 点哪条关哪条：从上往下对应 _items 顺序
            int y = (int)(e.Y / (Ui.Scale <= 0.01f ? 1f : Ui.Scale));
            int top = 12;
            for (int i = 0; i < _items.Count; i++)
            {
                int hh = _items[i].Title.Length > 0 ? ItemH2 : ItemH;
                if (y >= top && y < top + hh)
                {
                    _items.RemoveAt(i);
                    if (_items.Count == 0)
                    {
                        _timer.Stop();
                        Hide();
                    }
                    else Relayout();
                    Invalidate();
                    break;
                }
                top += hh + Gap;
            }
            base.OnMouseClick(e);
        }

        // ------------------------------------------------------------ 绘制

        private static Font LF(float px)
        {
            return Ui.F(px / (Ui.Scale <= 0.01f ? 1f : Ui.Scale));
        }

        private static Font LF(float px, FontStyle style)
        {
            return Ui.F(px / (Ui.Scale <= 0.01f ? 1f : Ui.Scale), style);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.ScaleTransform(Ui.Scale, Ui.Scale);

            float top = 12;
            for (int i = 0; i < _items.Count; i++)
            {
                Item it = _items[i];
                bool two = it.Title.Length > 0;
                float hh = two ? ItemH2 : ItemH;
                PaintCard(g, it, top, hh, two);
                top += hh + Gap;
            }
        }

        private void PaintCard(Graphics g, Item it, float top, float hh, bool two)
        {
            RectangleF card = new RectangleF(0.5f, top + 0.5f, W - 1, hh - 1);
            using (GraphicsPath p = Ui.RoundRect(card, 12))
            using (LinearGradientBrush b = new LinearGradientBrush(
                new RectangleF(0, top, W, hh),
                ColorTranslator.FromHtml("#171C26"), ColorTranslator.FromHtml("#11151D"), 90f))
                g.FillPath(b, p);
            using (GraphicsPath p = Ui.RoundRect(card, 12))
            using (Pen pen = new Pen(ColorTranslator.FromHtml("#2C3444"), 1))
                g.DrawPath(pen, p);

            // 左侧：与托盘同款蓝牙状态牌
            RectangleF plate = new RectangleF(PadX, top + (hh - IconChip) / 2, IconChip, IconChip);
            IconFactory.DrawBtPlate(g, plate, true);
            RectangleF rune = new RectangleF(plate.X + 8, plate.Y + 5.5f, 19, 25);
            IconFactory.DrawGlyph(g, rune, Color.FromArgb(52, 0, 0, 0), 4.2f);
            IconFactory.DrawGlyph(g, rune, Color.White, 3f);

            float tx = PadX + IconChip + 12;
            float tw = W - tx - PadX - 6;

            if (two)
            {
                using (Font ft = LF(12.5f, FontStyle.Bold))
                    Ui.DrawText(g, Ui.Trim(g, it.Title, ft, tw), ft, Ui.Text,
                        new RectangleF(tx, top + 11, tw, 20));
                using (Font fs = LF(11.5f))
                    Ui.DrawText(g, Ui.Trim(g, it.Msg, fs, tw), fs, Ui.Dim,
                        new RectangleF(tx, top + 34, tw, 20));
            }
            else
            {
                using (Font fs = LF(12f))
                    Ui.DrawText(g, Ui.Trim(g, it.Msg, fs, tw), fs, Ui.Text,
                        new RectangleF(tx, top, tw, hh), StringAlignment.Near, StringAlignment.Center);
            }
        }
    }
}
