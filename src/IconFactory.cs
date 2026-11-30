using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;

namespace BlueDevice
{
    /// <summary>托盘图标绘制：数字 / 圆环 / 电池 / 自定义图片。</summary>
    public static class IconFactory
    {
        private const int Size = 32;

        public static Icon Build(Config cfg, BtDevice dev, bool systemLight)
        {
            return Build(cfg, dev, systemLight, -1);
        }

        /// <summary>connCount &gt;= 0 时在右上角画「已连接设备数」角标；-1 = 不画。</summary>
        public static Icon Build(Config cfg, BtDevice dev, bool systemLight, int connCount)
        {
            using (Bitmap bmp = new Bitmap(Size, Size, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.Clear(Color.Transparent);

                    bool has = dev != null && dev.Battery.HasValue;
                    int pct = has ? dev.Battery.Value : 0;
                    bool anyOnline = connCount > 0 || (connCount < 0 && dev != null && dev.Connected);

                    if (cfg.IconStyle == "image" && DrawCustomImage(g, cfg, dev, systemLight, pct)) { }
                    else if (cfg.IconStyle == "bt") DrawBluetooth(g, anyOnline, connCount);
                    else if (cfg.IconStyle == "ring") DrawRing(g, cfg, dev, pct, has);
                    else if (cfg.IconStyle == "battery") DrawBattery(g, cfg, dev, pct, has);
                    else DrawNumber(g, cfg, dev, pct, has, systemLight);

                    // 充电标志：右下角一枚小闪电（蓝牙样式信息更纯粹，不挂闪电）
                    if (cfg.IconStyle != "bt" && dev != null && dev.Connected && dev.Charging)
                    {
                        RectangleF bolt = new RectangleF(19.6f, 19.4f, 10.8f, 10.8f);
                        Color c = ColorTranslator.FromHtml("#FFC24B");
                        Ui.DrawBolt(g, new RectangleF(bolt.X - 1.1f, bolt.Y - 1.1f, bolt.Width + 2.2f, bolt.Height + 2.2f), Ui.Bg);
                        Ui.DrawBolt(g, bolt, c);
                    }

                    // 已连接设备数角标（蓝牙样式的计数芯片在 DrawBluetooth 内部自带）
                    if (connCount >= 0 && cfg.IconStyle != "bt") DrawConnBadge(g, connCount, systemLight);
                }
                return ToIcon(bmp);
            }
        }

        // ---------------------------------------------------------------- 蓝牙样式

        /// <summary>
        /// 蓝牙状态图标：圆角渐变状态牌 + 白色蓝牙符文 + 右上角设备数芯片。
        /// 两种颜色区分：有设备在线 = 绿，全部离线 = 灰。
        /// </summary>
        private static void DrawBluetooth(Graphics g, bool online, int connCount)
        {
            RectangleF plate = new RectangleF(1.4f, 1.4f, 29.2f, 29.2f);

            // 柔和投影让状态牌浮在任务栏上
            using (SolidBrush sh = new SolidBrush(Color.FromArgb(46, 0, 0, 0)))
                g.FillPath(sh, Ui.RoundRect(new RectangleF(plate.X - 0.2f, plate.Y + 1.3f, plate.Width + 0.4f, plate.Height + 0.4f), 9.6f));

            DrawBtPlate(g, plate, online);

            // 蓝牙符文：先暗描边后白色主体，亮暗任务栏上都清晰
            RectangleF rune = new RectangleF(plate.X + plate.Width * 0.235f, plate.Y + plate.Height * 0.155f,
                plate.Width * 0.53f, plate.Height * 0.69f);
            DrawGlyph(g, rune, Color.FromArgb(52, 0, 0, 0), 4.4f);
            DrawGlyph(g, rune, Color.White, 3.0f);

            if (connCount >= 0) DrawCountChip(g, connCount);
        }

        /// <summary>蓝牙状态牌底座：圆角渐变 + 顶部高光。online 绿 / 离线灰。</summary>
        public static void DrawBtPlate(Graphics g, RectangleF r, bool online)
        {
            Color top, bottom;
            if (online)
            {
                top = ColorTranslator.FromHtml("#54E7A2");
                bottom = ColorTranslator.FromHtml("#15A85E");
            }
            else
            {
                top = ColorTranslator.FromHtml("#8A95AB");
                bottom = ColorTranslator.FromHtml("#525B70");
            }

            using (GraphicsPath p = Ui.RoundRect(r, r.Width * 0.32f))
            using (LinearGradientBrush b = new LinearGradientBrush(
                new RectangleF(r.X, r.Y, r.Width, r.Height), top, bottom, 90f))
                g.FillPath(b, p);

            // 顶部一线高光 + 外描边
            using (GraphicsPath p = Ui.RoundRect(new RectangleF(r.X + 2.2f, r.Y + 1.4f, r.Width - 4.4f, r.Height * 0.38f), r.Width * 0.16f))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(36, 255, 255, 255)))
                g.FillPath(b, p);
            using (GraphicsPath p = Ui.RoundRect(r, r.Width * 0.32f))
            using (Pen pen = new Pen(Color.FromArgb(30, 255, 255, 255), 1f))
                g.DrawPath(pen, p);
        }

        /// <summary>右上角设备数芯片：白底圆章 + 深色数字（放在彩色状态牌上可读）。</summary>
        private static void DrawCountChip(Graphics g, int n)
        {
            string t = n > 99 ? "99+" : n.ToString();
            bool wide = t.Length >= 2;
            float d = 13.4f;
            float w = wide ? d + 3.4f : d;
            float x = Size - w - 0.3f;
            float y = 0.3f;
            RectangleF r = new RectangleF(x, y, w, d);

            using (SolidBrush sh = new SolidBrush(Color.FromArgb(56, 0, 0, 0)))
                g.FillEllipse(sh, x - 0.3f, y + 1.1f, w + 0.6f, d + 0.6f);
            using (GraphicsPath p = Ui.RoundRect(r, d / 2f))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(250, 252, 253, 255)))
                g.FillPath(b, p);

            float fs = t.Length >= 3 ? 6.6f : (wide ? 7.9f : 9.0f);
            using (Font f = new Font("Segoe UI", fs, FontStyle.Bold, GraphicsUnit.Pixel))
            using (SolidBrush b = new SolidBrush(ColorTranslator.FromHtml("#17333F")))
            using (StringFormat sf = new StringFormat())
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;
                sf.FormatFlags = StringFormatFlags.NoWrap;
                g.DrawString(t, f, b, r, sf);
            }
        }

        /// <summary>
        /// 右上角「已连接 N 台」通知徽章：柔和投影 + 描边圆环 + 竖向渐变 + 粗体数字，
        /// 形状接近系统角标，缩到 16px 托盘尺寸后依然清晰。
        /// </summary>
        private static void DrawConnBadge(Graphics g, int n, bool light)
        {
            string t = n > 99 ? "99+" : n.ToString();
            bool wide = t.Length >= 2;
            float h = 13.6f;
            float w = wide ? h + 3.2f : h;
            float x = Size - w - 0.2f;
            float y = 0.2f;
            RectangleF r = new RectangleF(x, y, w, h);

            // 1) 柔和投影：两层递进半透明，模拟角标浮在图标之上
            using (SolidBrush sh = new SolidBrush(Color.FromArgb(56, 0, 0, 0)))
                g.FillEllipse(sh, x - 0.4f, y + 1.2f, w + 0.8f, h + 0.8f);
            using (SolidBrush sh2 = new SolidBrush(Color.FromArgb(34, 0, 0, 0)))
                g.FillEllipse(sh2, x - 0.2f, y + 0.6f, w + 0.4f, h + 0.4f);

            Color top, bottom;
            if (n > 0)
            {
                top = ColorTranslator.FromHtml("#5EE89B");
                bottom = ColorTranslator.FromHtml("#1FA85C");
            }
            else
            {
                top = ColorTranslator.FromHtml("#9AA5B8");
                bottom = ColorTranslator.FromHtml("#5E6779");
            }

            // 2) 主体：竖向渐变胶囊
            using (GraphicsPath p = Ui.RoundRect(r, h / 2f))
            using (LinearGradientBrush b = new LinearGradientBrush(
                new RectangleF(r.X, r.Y, r.Width, r.Height), top, bottom, 90f))
                g.FillPath(b, p);

            // 3) 描边圆环：与任务栏底色分离（亮色任务栏用白环，深色用深环）
            Color ring = light ? Color.FromArgb(235, 245, 250) : Color.FromArgb(232, 16, 18, 22);
            using (GraphicsPath p = Ui.RoundRect(r, h / 2f))
            using (Pen pen = new Pen(ring, 1.8f))
                g.DrawPath(pen, p);

            // 4) 顶部高光：让徽章有轻微立体感
            using (GraphicsPath p = Ui.RoundRect(new RectangleF(x + 1.6f, y + 1.2f, w - 3.2f, h * 0.42f), h * 0.21f))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(30, 255, 255, 255)))
                g.FillPath(b, p);

            // 5) 数字：粗体 + 轻微底影保证任何底色可读
            float fs = t.Length >= 3 ? 6.8f : (wide ? 8.0f : 9.2f);
            using (Font f = new Font("Segoe UI", fs, FontStyle.Bold, GraphicsUnit.Pixel))
            using (StringFormat sf = new StringFormat())
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;
                sf.FormatFlags = StringFormatFlags.NoWrap;
                RectangleF tr = new RectangleF(r.X - 0.3f, r.Y + 0.3f, r.Width, r.Height);
                using (SolidBrush sb = new SolidBrush(Color.FromArgb(60, 0, 0, 0)))
                    g.DrawString(t, f, sb, tr, sf);
                using (SolidBrush sb = new SolidBrush(Color.White))
                    g.DrawString(t, f, sb, r, sf);
            }
        }

        /// <summary>程序自身图标（标题栏 / 任务栏）。</summary>
        public static Icon AppIcon()
        {
            using (Bitmap bmp = new Bitmap(64, 64, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);
                    using (GraphicsPath p = Ui.RoundRect(new RectangleF(2, 2, 60, 60), 16))
                    {
                        using (LinearGradientBrush br = new LinearGradientBrush(
                            new RectangleF(2, 2, 60, 60), ColorTranslator.FromHtml("#3E8BFF"),
                            ColorTranslator.FromHtml("#2B62D9"), 45f))
                            g.FillPath(br, p);
                    }
                    DrawGlyph(g, new RectangleF(14, 10, 36, 44), Color.White, 5.2f);
                }
                return ToIcon(bmp);
            }
        }

        private static Icon ToIcon(Bitmap bmp)
        {
            IntPtr h = bmp.GetHicon();
            try
            {
                using (Icon tmp = Icon.FromHandle(h))
                    return (Icon)tmp.Clone();
            }
            finally
            {
                Native.DestroyIcon(h);
            }
        }

        // ---------------------------------------------------------------- 三种样式

        private static void DrawNumber(Graphics g, Config cfg, BtDevice dev, int pct, bool has, bool light)
        {
            string txt = has ? pct.ToString() : (dev == null ? "--" : "··");
            Color c = PrimaryColor(cfg, dev, pct, has, light);
            bool bolt = dev != null && dev.Connected && dev.Charging;

            float fontSize = txt.Length >= 3 ? 12.5f : 17f;
            if (bolt) fontSize *= 0.84f;                  // 给右下角的充电角标腾地方
            float dy = bolt ? -2.2f : 0f;
            using (Font f = new Font("Segoe UI", fontSize, FontStyle.Bold, GraphicsUnit.Pixel))
            using (StringFormat sf = new StringFormat())
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;
                sf.FormatFlags = StringFormatFlags.NoWrap;
                RectangleF r = new RectangleF(0, dy, Size, Size);
                // 先描一圈暗色底影：亮色任务栏上数字不会糊成一团
                Color shadow = light ? Color.FromArgb(46, 0, 0, 0) : Color.FromArgb(40, 0, 0, 0);
                using (SolidBrush sb = new SolidBrush(shadow))
                {
                    g.DrawString(txt, f, sb, new RectangleF(r.X - 0.7f, r.Y + 0.7f, r.Width, r.Height), sf);
                    g.DrawString(txt, f, sb, new RectangleF(r.X + 0.7f, r.Y + 0.7f, r.Width, r.Height), sf);
                }
                using (SolidBrush b = new SolidBrush(c))
                    g.DrawString(txt, f, b, r, sf);
            }
        }

        private static void DrawRing(Graphics g, Config cfg, BtDevice dev, int pct, bool has)
        {
            float thick = 4.2f;
            RectangleF r = new RectangleF(thick / 2f + 1.2f, thick / 2f + 1.2f,
                Size - thick - 2.4f, Size - thick - 2.4f);

            Color bg = cfg.ParseColor(cfg.RingBackground, ColorTranslator.FromHtml("#3A404E"));
            if (string.IsNullOrEmpty(cfg.RingBackground) || cfg.RingBackground == "#DADADA") bg = ColorTranslator.FromHtml("#3A404E");

            // 柔和外圈投影，让圆环在亮/暗任务栏上都「浮」得出来
            RectangleF sr = new RectangleF(r.X - 0.5f, r.Y + 0.7f, r.Width + 1f, r.Height + 1f);
            using (Pen sp = new Pen(Color.FromArgb(34, 0, 0, 0), thick + 1.4f))
            {
                sp.StartCap = LineCap.Round;
                sp.EndCap = LineCap.Round;
                g.DrawEllipse(sp, sr);
            }

            using (Pen p = new Pen(bg, thick))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                g.DrawEllipse(p, r);
            }

            if (!has) return;

            Color fg = RingColor(cfg, dev, pct);
            using (Pen p = new Pen(fg, thick))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                float sweep = 360f * Math.Max(0, Math.Min(100, pct)) / 100f;
                if (sweep >= 359.9f) g.DrawEllipse(p, r);
                else if (sweep > 0.1f) g.DrawArc(p, r, -90f, sweep);
            }
        }

        private static void DrawBattery(Graphics g, Config cfg, BtDevice dev, int pct, bool has)
        {
            Color fg = RingColor(cfg, dev, pct);
            Color bg = ColorTranslator.FromHtml("#4A505F");

            RectangleF body = new RectangleF(3.5f, 8.0f, 21f, 14f);

            // 外圈轻投影，托盘缩放后仍有轮廓
            using (Pen sp = new Pen(Color.FromArgb(30, 0, 0, 0), 1.2f))
                g.DrawPath(sp, Ui.RoundRect(new RectangleF(body.X - 0.3f, body.Y + 0.5f, body.Width + 0.6f, body.Height + 0.6f), 3.4f));

            // 内槽（未填充部分的轨道）
            using (GraphicsPath p = Ui.RoundRect(new RectangleF(body.X + 1.6f, body.Y + 1.6f, body.Width - 3.2f, body.Height - 3.2f), 2.2f))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(46, 255, 255, 255)))
                g.FillPath(b, p);

            using (Pen pen = new Pen(fg, 2.1f))
                g.DrawPath(pen, Ui.RoundRect(body, 3.2f));

            using (GraphicsPath tip = Ui.RoundRect(new RectangleF(25.6f, 12.1f, 3.2f, 5.8f), 1.4f))
            using (Brush b = new SolidBrush(fg))
                g.FillPath(b, tip);

            if (!has) return;

            float innerW = body.Width - 4.6f;
            float w = innerW * Math.Max(0, Math.Min(100, pct)) / 100f;
            if (w < 0.6f) return;
            RectangleF fill = new RectangleF(body.X + 2.3f, body.Y + 2.3f, w, body.Height - 4.6f);
            Color top = Color.FromArgb(255,
                Math.Min(255, fg.R + 28), Math.Min(255, fg.G + 28), Math.Min(255, fg.B + 28));
            using (GraphicsPath p = Ui.RoundRect(fill, 1.6f))
            using (LinearGradientBrush b = new LinearGradientBrush(fill, top, fg, 90f))
                g.FillPath(b, p);
        }

        private static bool DrawCustomImage(Graphics g, Config cfg, BtDevice dev, bool light, int pct)
        {
            if (dev == null || !dev.Battery.HasValue) return false;
            try
            {
                string baseDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "assets");
                string name = pct.ToString() + ".png";
                string[] candidates = light
                    ? new string[] { Path.Combine(baseDir, "light", name), Path.Combine(baseDir, name) }
                    : new string[] { Path.Combine(baseDir, "dark", name), Path.Combine(baseDir, name) };

                string found = null;
                for (int i = 0; i < candidates.Length; i++)
                    if (File.Exists(candidates[i])) { found = candidates[i]; break; }
                if (found == null) return false;

                using (Bitmap src = new Bitmap(found))
                using (Bitmap scaled = new Bitmap(src, new Size(Size, Size)))
                    g.DrawImage(scaled, 0, 0, Size, Size);
                return true;
            }
            catch { return false; }
        }

        // ---------------------------------------------------------------- 配色

        private static Color PrimaryColor(Config cfg, BtDevice dev, int pct, bool has, bool light)
        {
            if (!cfg.FollowConnectionColor && cfg.LowBatteryRed && has && pct <= cfg.LowBatteryThreshold)
                return ColorTranslator.FromHtml("#FF5F5F");

            if (cfg.FollowConnectionColor)
                return dev != null && dev.Connected
                    ? cfg.ParseColor(cfg.ConnectedColor, ColorTranslator.FromHtml("#35D07F"))
                    : cfg.ParseColor(cfg.DisconnectedColor, ColorTranslator.FromHtml("#8A91A5"));

            if (!string.IsNullOrEmpty(cfg.TextColor))
                return cfg.ParseColor(cfg.TextColor, Color.White);

            return light ? Color.FromArgb(32, 34, 40) : Color.White;
        }

        private static Color RingColor(Config cfg, BtDevice dev, int pct)
        {
            if (cfg.LowBatteryRed && pct <= cfg.LowBatteryThreshold) return ColorTranslator.FromHtml("#FF5F5F");
            if (cfg.FollowConnectionColor && dev != null && !dev.Connected)
                return cfg.ParseColor(cfg.DisconnectedColor, ColorTranslator.FromHtml("#8A91A5"));
            if (!cfg.FollowConnectionColor && dev != null && !dev.Connected && cfg.LowBatteryThreshold < 0)
                return ColorTranslator.FromHtml("#FF5F5F");
            return cfg.ParseColor(cfg.RingColor, ColorTranslator.FromHtml("#4CD082"));
        }

        // ---------------------------------------------------------------- 蓝牙符文

        public static void DrawGlyph(Graphics g, RectangleF r, Color color, float width)
        {
            float cx = r.X + r.Width / 2f;
            float y0 = r.Y, y1 = r.Bottom;
            float midy = r.Y + r.Height / 2f;
            float dx = r.Width * 0.30f;

            using (Pen p = new Pen(color, width))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                p.LineJoin = LineJoin.Round;
                g.DrawLine(p, cx, y0, cx, y1);                                     // 中竖
                g.DrawLines(p, new PointF[] { new PointF(cx + dx, r.Y + r.Height * 0.25f),
                                              new PointF(cx - dx, r.Y + r.Height * 0.75f) });
                g.DrawLines(p, new PointF[] { new PointF(cx - dx, r.Y + r.Height * 0.25f),
                                              new PointF(cx + dx, r.Y + r.Height * 0.75f) });
                g.DrawLine(p, cx, y0, cx + dx, r.Y + r.Height * 0.25f);
                g.DrawLine(p, cx, y1, cx + dx, r.Y + r.Height * 0.75f);
            }
        }

        // ---------------------------------------------------------------- 类型图标

        private static PointF P(RectangleF r, float x, float y)
        {
            return new PointF(r.X + r.Width * x / 24f, r.Y + r.Height * y / 24f);
        }

        private static RectangleF B(RectangleF r, float x, float y, float w, float h)
        {
            return new RectangleF(r.X + r.Width * x / 24f, r.Y + r.Height * y / 24f,
                                  r.Width * w / 24f, r.Height * h / 24f);
        }

        private static void Dot(Graphics g, RectangleF r, float x, float y, float d, Color c)
        {
            using (SolidBrush b = new SolidBrush(c))
                g.FillEllipse(b, B(r, x - d / 2f, y - d / 2f, d, d));
        }

        /// <summary>按设备类型画线稿图标（24x24 网格映射到给定矩形）。</summary>
        public static void DrawKindGlyph(Graphics g, RectangleF r, DeviceKind kind, Color color, float width)
        {
            using (Pen p = new Pen(color, width))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                p.LineJoin = LineJoin.Round;

                switch (kind)
                {
                    case DeviceKind.Mouse:
                        g.DrawPath(p, Ui.RoundRect(B(r, 7, 2.5f, 10, 19), 5));
                        g.DrawLine(p, P(r, 12, 3f), P(r, 12, 9.5f));      // 左右键分界
                        g.DrawLine(p, P(r, 10, 6.5f), P(r, 14, 6.5f));    // 滚轮
                        break;

                    case DeviceKind.Keyboard:
                        g.DrawPath(p, Ui.RoundRect(B(r, 2, 7, 20, 10), 2.5f));
                        Dot(g, r, 6, 11.3f, 1.3f, color);
                        Dot(g, r, 9.5f, 11.3f, 1.3f, color);
                        Dot(g, r, 14.5f, 11.3f, 1.3f, color);
                        Dot(g, r, 18, 11.3f, 1.3f, color);
                        g.DrawLine(p, P(r, 8, 14.6f), P(r, 16, 14.6f));   // 空格
                        break;

                    case DeviceKind.Gamepad:
                        g.DrawPath(p, Ui.RoundRect(B(r, 2, 8, 20, 9), 4.5f));
                        g.DrawLine(p, P(r, 5.8f, 12.5f), P(r, 9.4f, 12.5f));   // 十字键
                        g.DrawLine(p, P(r, 7.6f, 10.7f), P(r, 7.6f, 14.3f));
                        Dot(g, r, 16.4f, 11.6f, 1.7f, color);
                        Dot(g, r, 18.4f, 13.5f, 1.7f, color);
                        break;

                    case DeviceKind.Headset:
                        g.DrawArc(p, B(r, 4, 3, 16, 16), 180, 180);            // 头梁
                        g.DrawPath(p, Ui.RoundRect(B(r, 2.4f, 11.5f, 4.6f, 7.5f), 2));
                        g.DrawPath(p, Ui.RoundRect(B(r, 17, 11.5f, 4.6f, 7.5f), 2));
                        break;

                    case DeviceKind.Speaker:
                        g.DrawPath(p, Ui.RoundRect(B(r, 3, 9, 4.5f, 6), 1));
                        g.DrawLines(p, new PointF[] { P(r, 13, 6.5f), P(r, 7.5f, 10.2f),
                                                      P(r, 7.5f, 13.8f), P(r, 13, 17.5f) });
                        g.DrawArc(p, B(r, 13, 8, 7, 8), -55, 110);              // 声波
                        g.DrawArc(p, B(r, 15.5f, 6, 7, 12), -55, 110);
                        break;

                    case DeviceKind.Phone:
                        g.DrawPath(p, Ui.RoundRect(B(r, 7, 2, 10, 20), 2.5f));
                        g.DrawLine(p, P(r, 10.5f, 5.2f), P(r, 13.5f, 5.2f));
                        Dot(g, r, 12, 19, 1.5f, color);
                        break;

                    case DeviceKind.Watch:
                        g.DrawPath(p, Ui.RoundRect(B(r, 6.5f, 7, 11, 10), 3));
                        g.DrawPath(p, Ui.RoundRect(B(r, 9, 2.6f, 6, 3.8f), 1.4f));
                        g.DrawPath(p, Ui.RoundRect(B(r, 9, 17.6f, 6, 3.8f), 1.4f));
                        g.DrawLine(p, P(r, 12, 10.5f), P(r, 12, 14.2f));
                        break;

                    case DeviceKind.Computer:
                        g.DrawPath(p, Ui.RoundRect(B(r, 3, 4, 18, 11), 1.6f));
                        g.DrawLine(p, P(r, 12, 15), P(r, 12, 19));
                        g.DrawLine(p, P(r, 8, 19.4f), P(r, 16, 19.4f));
                        break;

                    case DeviceKind.Microphone:
                        g.DrawPath(p, Ui.RoundRect(B(r, 9, 2.5f, 6, 11), 3));
                        g.DrawArc(p, B(r, 6, 6.5f, 12, 12), 0, 180);
                        g.DrawLine(p, P(r, 12, 17.5f), P(r, 12, 20));
                        g.DrawLine(p, P(r, 9.4f, 20.4f), P(r, 14.6f, 20.4f));
                        break;

                    case DeviceKind.Printer:
                        g.DrawPath(p, Ui.RoundRect(B(r, 7, 3, 10, 5), 1));
                        g.DrawPath(p, Ui.RoundRect(B(r, 3, 8, 18, 8), 1.6f));
                        g.DrawPath(p, Ui.RoundRect(B(r, 8, 14, 8, 6), 1));
                        break;

                    case DeviceKind.Touchpad:
                        g.DrawPath(p, Ui.RoundRect(B(r, 3, 5.5f, 18, 13), 2.4f));
                        Dot(g, r, 12, 16, 1.2f, color);                 // 按钮区小圆点
                        g.DrawLine(p, P(r, 8.5f, 8), P(r, 15.5f, 8));   // 触控区上沿
                        break;

                    case DeviceKind.Camera:
                        g.DrawPath(p, Ui.RoundRect(B(r, 2.5f, 6.5f, 19, 12), 2.4f));
                        g.DrawPath(p, Ui.RoundRect(B(r, 8, 3.6f, 6, 3), 1.2f));   // 取景凸起
                        g.DrawEllipse(p, B(r, 8.6f, 9.6f, 6.2f, 6.2f));            // 镜头
                        break;

                    case DeviceKind.Storage:
                        // U 盘 / 移动硬盘：外壳 + 金属 USB 接口 + 指示灯
                        g.DrawPath(p, Ui.RoundRect(B(r, 5.5f, 8, 13, 13), 2));
                        g.DrawPath(p, Ui.RoundRect(B(r, 8, 2.5f, 8, 6), 1.2f));
                        g.DrawLine(p, P(r, 10.4f, 4.4f), P(r, 13.6f, 4.4f));
                        Dot(g, r, 12, 17.6f, 1.2f, color);
                        break;

                    case DeviceKind.Other:
                        // 外设：方形 + 圆点，避免和蓝牙符文混淆
                        g.DrawPath(p, Ui.RoundRect(B(r, 4, 6, 16, 12), 3));
                        Dot(g, r, 12, 12, 2.2f, color);
                        break;

                    default:
                        DrawGlyph(g, r, color, width);
                        break;
                }
            }
        }
    }
}
