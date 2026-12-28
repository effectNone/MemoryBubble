using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;

namespace MemoryBubble
{
    internal partial class BubbleForm
    {
        private Bitmap frameBmp;
        private int frameBmpSize = 0;
        private FontFamily famBig;
        private FontFamily famSml;
        private int presentFailCount = 0;
        private DateTime lastRenderErrorLog = DateTime.MinValue;

        private static readonly int[] TintRed = new int[] { 255, 108, 118 };
        private static readonly int[] TintOrange = new int[] { 255, 198, 84 };
        private static readonly int[] TintGreen = new int[] { 96, 226, 170 };

        private static int[] Tint(int p)
        {
            if (p >= 85) return TintRed;
            if (p >= 70) return TintOrange;
            return TintGreen;
        }

        private Bitmap GetFrameBitmap(int cw)
        {
            if (frameBmp == null || frameBmpSize != cw)
            {
                if (frameBmp != null) { try { frameBmp.Dispose(); } catch { } frameBmp = null; }
                frameBmp = new Bitmap(cw, cw, PixelFormat.Format32bppPArgb);
                frameBmpSize = cw;
            }
            return frameBmp;
        }

        private void HandlePresentResult(int rc)
        {
            if (rc < 0)
            {
                presentFailCount++;
                if (presentFailCount == 1 || presentFailCount % 60 == 0)
                    log.Write("present ERR rc=" + rc + " count=" + presentFailCount, true);
                if (presentFailCount == 1 || presentFailCount % 30 == 0)
                {
                    bool ok = false;
                    try { ok = HudNative.Skin.MakeLayered(Handle); } catch { }
                    if (!ok) log.Write("makeLayered ERR retry count=" + presentFailCount, true);
                }
            }
            else if (presentFailCount > 0)
            {
                log.Write("present recovered count=" + presentFailCount, true);
                presentFailCount = 0;
            }
        }

        private void DrawOutlined(Graphics gr, string txt, FontFamily fam, float emPx, float cyMid, Color fillColor, float strokeW, int strokeA, FontStyle weight, double c0)
        {
            if (string.IsNullOrEmpty(txt)) return;
            using (GraphicsPath gp = new GraphicsPath())
            {
                gp.AddString(txt, fam, (int)weight, emPx, PointF.Empty, StringFormat.GenericTypographic);
                RectangleF b = gp.GetBounds();
                GraphicsState st2 = gr.Save();
                try
                {
                    gr.TranslateTransform((float)(c0 - b.X - b.Width / 2.0), (float)(cyMid - b.Y - b.Height / 2.0));
                    using (Pen pen = new Pen(Color.FromArgb(strokeA, 6, 12, 20), strokeW))
                    {
                        pen.LineJoin = LineJoin.Round;
                        gr.DrawPath(pen, gp);
                    }
                    using (SolidBrush br = new SolidBrush(fillColor))
                    {
                        gr.FillPath(br, gp);
                    }
                }
                finally { gr.Restore(st2); }
            }
        }

        private void Render()
        {
            if (IsDisposed || !IsHandleCreated) return;
            int S = Px;
            int CW = Canvas;
            double k = (double)S / 78.0;
            double sf = fxScale;
            try
            {
                Bitmap bmp = GetFrameBitmap(CW);
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.CompositingQuality = CompositingQuality.HighQuality;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.TextRenderingHint = TextRenderingHint.AntiAlias;
                    g.Clear(Color.Transparent);

                    int[] t = Tint(pct);
                    int inset = (int)Math.Ceiling(3 * k);
                    int baseD = S - 2 * inset;
                    double c0 = (double)CW / 2.0;
                    int dD = (int)Math.Round((double)baseD * sf);
                    Rectangle rect = new Rectangle(ToInt(c0 - dD / 2.0), ToInt(c0 - dD / 2.0), dD, dD);
                    double cxr = (double)rect.X + (double)rect.Width / 2.0;
                    double cyr = (double)rect.Y + (double)rect.Height / 2.0;
                    double ks = k * sf;

                    // 0. expanding ring during release
                    if (releasing && ringU < 1.0)
                    {
                        double ru = ringU;
                        double re = 1.0 - Math.Pow(1.0 - ru, 2.4);
                        double rR = (double)dD / 2.0 * (1.0 + 0.85 * re);
                        int rA = ToInt(120 * (1.0 - ru));
                        if (rA > 4)
                        {
                            using (Pen pRing = new Pen(Color.FromArgb(rA, t[0], t[1], t[2]), (float)Math.Max(0.6, 2.4 * ks * (1.0 - ru))))
                            {
                                g.DrawEllipse(pRing, (float)(c0 - rR), (float)(c0 - rR), (float)(2 * rR), (float)(2 * rR));
                            }
                        }
                    }

                    // 1. outer soft glow
                    using (Pen pGlow = new Pen(Color.FromArgb(46, t[0], t[1], t[2]), (float)(4.5 * ks)))
                    {
                        g.DrawEllipse(pGlow, rect);
                    }

                    // 2. bubble body: near-transparent center, brighter toward the rim
                    using (GraphicsPath path = new GraphicsPath())
                    {
                        path.AddEllipse(rect);
                        using (PathGradientBrush pg = new PathGradientBrush(path))
                        {
                            pg.CenterPoint = new PointF((float)(rect.X + rect.Width * 0.42), (float)(rect.Y + rect.Height * 0.36));
                            ColorBlend cb = new ColorBlend(3);
                            cb.Colors = new Color[]
                            {
                                Color.FromArgb(18, 190, 215, 240),
                                Color.FromArgb(52, t[0], t[1], t[2]),
                                Color.FromArgb(150, 235, 250, 255)
                            };
                            cb.Positions = new float[] { 0.0f, 0.72f, 1.0f };
                            pg.InterpolationColors = cb;
                            g.FillEllipse(pg, rect);
                        }
                    }

                    // 2b. bubbles drifting outward from the center (drawn above the body)
                    if (releasing && parts != null && parts.Count > 0)
                    {
                        DateTime nowP = DateTime.Now;
                        List<Particle> list = parts;
                        for (int idx = 0; idx < list.Count; idx++)
                        {
                            Particle o = list[idx];
                            double u = (nowP - o.t0).TotalSeconds / o.dur;
                            if (u < 0.0 || u >= 1.0) continue;
                            double fadeP = 1.0 - u;
                            double ee = 1.0 - Math.Pow(1.0 - u, 2.0);
                            double dist = o.v * ee;
                            double pPx = c0 + Math.Cos(o.a) * dist;
                            double pPy = c0 + Math.Sin(o.a) * dist - o.up * ee;
                            double pR = o.r * (1.0 - 0.18 * u);
                            int pAl = ToInt(225 * fadeP * (1.0 - Math.Max(0.0, (u - 0.86) / 0.14)));
                            if (pAl > 255) pAl = 255;
                            if (pAl <= 4 || pR <= 0.5) continue;
                            RectangleF pRect = new RectangleF((float)(pPx - pR), (float)(pPy - pR), (float)(2 * pR), (float)(2 * pR));
                            using (SolidBrush bFill = new SolidBrush(Color.FromArgb(ToInt(pAl * 0.52), 224, 248, 255)))
                            {
                                g.FillEllipse(bFill, pRect);
                            }
                            using (Pen pEdge = new Pen(Color.FromArgb(pAl, t[0], t[1], t[2]), (float)Math.Max(0.9, 1.45 * ks)))
                            {
                                g.DrawEllipse(pEdge, pRect);
                            }
                        }
                    }

                    // 3. iridescent rim
                    using (LinearGradientBrush lg = new LinearGradientBrush(
                        new PointF((float)(c0 - (double)S / 2.0), (float)(c0 - (double)S / 2.0)),
                        new PointF((float)(c0 + (double)S / 2.0), (float)(c0 + (double)S / 2.0)),
                        Color.FromArgb(225, 130, 232, 255),
                        Color.FromArgb(225, 255, 158, 214)))
                    {
                        ColorBlend cbf = new ColorBlend(5);
                        cbf.Colors = new Color[]
                        {
                            Color.FromArgb(235, 150, 240, 255),
                            Color.FromArgb(235, 168, 160, 255),
                            Color.FromArgb(235, 255, 150, 212),
                            Color.FromArgb(235, t[0], t[1], t[2]),
                            Color.FromArgb(235, 150, 240, 255)
                        };
                        cbf.Positions = new float[] { 0.0f, 0.3f, 0.6f, 0.85f, 1.0f };
                        lg.InterpolationColors = cbf;
                        using (Pen pRim = new Pen(lg, (float)((2.1 + 0.9 * fxGlow) * ks)))
                        {
                            g.DrawEllipse(pRim, rect);
                        }
                    }

                    // 4. inner thin highlight
                    int inDx = ToInt(2.4 * ks);
                    int inDw = ToInt(4.8 * ks);
                    Rectangle inner = new Rectangle(rect.X + inDx, rect.Y + inDx, rect.Width - inDw, rect.Height - inDw);
                    using (Pen pIn = new Pen(Color.FromArgb(72, 255, 255, 255), (float)(1.0 * ks)))
                    {
                        g.DrawEllipse(pIn, inner);
                    }

                    // 5. upper-left crescent highlight
                    GraphicsState st = g.Save();
                    try
                    {
                        g.TranslateTransform((float)cxr, (float)cyr);
                        g.RotateTransform(-34f);
                        double hw = rect.Width * 0.52;
                        double hh = rect.Height * 0.30;
                        float hx = (float)(-hw / 2.0 - rect.Width * 0.16);
                        float hy = (float)(-hh / 2.0 - rect.Height * 0.24);
                        float hwf = (float)hw;
                        float hhf = (float)hh;
                        using (GraphicsPath hp = new GraphicsPath())
                        {
                            hp.AddEllipse(hx, hy, hwf, hhf);
                            using (PathGradientBrush hpg = new PathGradientBrush(hp))
                            {
                                ColorBlend hcb = new ColorBlend(3);
                                hcb.Colors = new Color[]
                                {
                                    Color.FromArgb(0, 255, 255, 255),
                                    Color.FromArgb(190, 255, 255, 255),
                                    Color.FromArgb(0, 255, 255, 255)
                                };
                                hcb.Positions = new float[] { 0.0f, 0.5f, 1.0f };
                                hpg.InterpolationColors = hcb;
                                g.FillEllipse(hpg, hx, hy, hwf, hhf);
                            }
                        }
                    }
                    finally { g.Restore(st); }

                    // 6. lower-right reflection arc
                    using (Pen pArc = new Pen(Color.FromArgb(80, 255, 255, 255), (float)(1.4 * ks)))
                    {
                        g.DrawArc(pArc, inner, 12f, 130f);
                    }

                    // 7. text: vector outline + fill
                    string small;
                    if (DateTime.Now < statusUntil && !string.IsNullOrEmpty(statusText)) small = statusText;
                    else if (mode == 0) small = string.Format(CultureInfo.CurrentCulture, "used {0:N1}G", used);
                    else if (mode == 1) small = "GB used";
                    else small = "GB free";

                    int dispP = (int)Math.Round(dispPct, MidpointRounding.ToEven);
                    string main;
                    if (mode == 0) main = dispP + "%";
                    else if (mode == 1) main = used.ToString("N1", CultureInfo.CurrentCulture);
                    else main = free.ToString("N1", CultureInfo.CurrentCulture);

                    double cyMain = c0 + (((double)S * 0.35) - ((double)S / 2.0)) * sf;
                    double cySub = c0 + (((double)S * 0.695) - ((double)S / 2.0)) * sf;

                    if (famBig == null) famBig = new FontFamily("Segoe UI");
                    if (famSml == null) famSml = new FontFamily("Segoe UI Semibold");
                    DrawOutlined(g, main, famBig, (float)(S * 0.275 * sf), (float)cyMain,
                        Color.FromArgb(255, t[0], t[1], t[2]), (float)(2.3 * ks), 185, FontStyle.Bold, c0);
                    DrawOutlined(g, small, famSml, (float)(S * 0.122 * sf), (float)cySub,
                        Color.FromArgb(255, 246, 251, 255), (float)(1.9 * ks), 175, FontStyle.Regular, c0);
                }

                int rc = HudNative.Skin.Present(Handle, Left, Top, bmp, fade);
                HandlePresentResult(rc);
            }
            catch (Exception ex)
            {
                if ((DateTime.Now - lastRenderErrorLog).TotalSeconds > 5)
                {
                    lastRenderErrorLog = DateTime.Now;
                    log.Write("render ERR " + ex.Message, true);
                }
            }
        }
    }
}
