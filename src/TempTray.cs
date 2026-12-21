using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

class StatusData
{
    public bool Ok;
    public bool Stale;
    public string Error = "";
    public int Cpu = -1;
    public int Gpu = -1;
    public int[] Fans = new int[0];
    public string Mode = "";
    public int Pct;
    public int LowPct = 10;
    public int CpuHigh = 80;
    public int GpuHigh = 80;
    public int PollSec = 2;
    public long EpochMs;
    public string TimeStr = "";
    public int AgeSec = -1;
}

enum GaugeStyle
{
    Ring = 0,
    Ticks = 1
}

class IconBuilder
{
    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr handle);

    public static Icon Build(StatusData d, int size)
    {
        bool noData = !d.Ok || d.Cpu < 0;
        bool gray = noData || d.Stale;
        Color dark = Color.FromArgb(243, 22, 22, 26);
        Color cCpu = gray ? Color.FromArgb(160, 160, 160) : TempColor(d.Cpu);
        Color cGpu = gray ? Color.FromArgb(160, 160, 160) : TempColor(d.Gpu);

        bool labels = size >= 19;
        string tCpu, tGpu;
        if (noData) { tCpu = labels ? "-" : "--"; tGpu = tCpu; }
        else
        {
            if (labels)
            {
                tCpu = d.Cpu >= 100 ? d.Cpu.ToString(CultureInfo.InvariantCulture) : "C" + d.Cpu.ToString(CultureInfo.InvariantCulture);
                tGpu = d.Gpu < 0 ? "--" : (d.Gpu >= 100 ? d.Gpu.ToString(CultureInfo.InvariantCulture) : "G" + d.Gpu.ToString(CultureInfo.InvariantCulture));
            }
            else
            {
                tCpu = d.Cpu.ToString(CultureInfo.InvariantCulture);
                tGpu = d.Gpu < 0 ? "--" : d.Gpu.ToString(CultureInfo.InvariantCulture);
            }
        }

        string family = labels ? "Bahnschrift" : "Arial";
        float fontPx = labels ? (size >= 24 ? 9.5f : 8f) : 7f;

        Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        try
        {
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);
                float r = Math.Max(3f, size * 0.20f);
                using (GraphicsPath path = new GraphicsPath())
                {
                    path.AddArc(0, 0, r * 2, r * 2, 180, 90);
                    path.AddArc(size - r * 2, 0, r * 2, r * 2, 270, 90);
                    path.AddArc(size - r * 2, size - r * 2, r * 2, r * 2, 0, 90);
                    path.AddArc(0, size - r * 2, r * 2, r * 2, 90, 90);
                    path.CloseFigure();
                    using (SolidBrush bg = new SolidBrush(dark)) g.FillPath(bg, path);
                }
                using (Font font = new Font(family, fontPx, FontStyle.Bold, GraphicsUnit.Pixel))
                {
                    TextFormatFlags flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                        TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
                    int half = size / 2;
                    Rectangle rTop = new Rectangle(0, 0, size, half);
                    Rectangle rBot = new Rectangle(0, half, size, size - half);
                    TextRenderer.DrawText(g, tCpu, font, rTop, cCpu, flags);
                    TextRenderer.DrawText(g, tGpu, font, rBot, cGpu, flags);
                }
            }
            IntPtr h = bmp.GetHicon();
            try
            {
                using (Icon tmp = Icon.FromHandle(h))
                {
                    return (Icon)tmp.Clone();
                }
            }
            finally
            {
                DestroyIcon(h);
            }
        }
        finally
        {
            bmp.Dispose();
        }
    }

    static Color TempColor(int t)
    {
        if (t >= 80) return Color.FromArgb(255, 89, 79);
        if (t >= 65) return Color.FromArgb(255, 196, 61);
        return Color.FromArgb(110, 235, 110);
    }
}

class TrayPopup : Form
{
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    [DllImport("user32.dll")]
    static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    const float LW = 424f;
    const float LH = 268f;

    static readonly Color ColBg = Color.White;
    static readonly Color ColCardBorder = Color.FromArgb(233, 233, 230);
    static readonly Color ColTextDark = Color.FromArgb(28, 28, 28);
    static readonly Color ColTextGray = Color.FromArgb(150, 150, 148);
    static readonly Color ColInactive = Color.FromArgb(232, 232, 229);
    static readonly Color ColGreen = Color.FromArgb(54, 199, 129);
    static readonly Color ColRingGreen = Color.FromArgb(52, 222, 137);
    static readonly Color ColRingTrack = Color.FromArgb(232, 232, 233);
    static readonly Color ColAmber = Color.FromArgb(243, 166, 38);
    static readonly Color ColRed = Color.FromArgb(235, 77, 61);
    static readonly Color ColIconStroke = Color.FromArgb(48, 48, 48);

    public GaugeStyle Style = GaugeStyle.Ring;
    StatusData data = new StatusData();
    float s = 1f;
    const double RefreshAnimMs = 900.0;
    DateTime refreshAnimStart = DateTime.MinValue;
    readonly System.Windows.Forms.Timer animTimer;
    readonly System.Windows.Forms.Timer hoverTimer;
    bool hoveringRefresh;
    bool showRefreshTip;

    readonly RectangleF refreshRect = new RectangleF(LW - 70, 8, 30, 30);
    readonly RectangleF closeRect = new RectangleF(LW - 38, 8, 30, 30);

    public DateTime LastDeactivatedUtc = DateTime.MinValue;
    public event EventHandler RefreshRequested;

    public TrayPopup()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        KeyPreview = true;
        Text = "温度监控";
        BackColor = ColBg;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        animTimer = new System.Windows.Forms.Timer();
        animTimer.Interval = 16;
        animTimer.Tick += delegate
        {
            if (refreshAnimStart == DateTime.MinValue) { animTimer.Stop(); return; }
            if ((DateTime.UtcNow - refreshAnimStart).TotalMilliseconds >= RefreshAnimMs)
            {
                refreshAnimStart = DateTime.MinValue;
                animTimer.Stop();
            }
            if (Visible) Invalidate();
        };
        hoverTimer = new System.Windows.Forms.Timer();
        hoverTimer.Interval = 420;
        hoverTimer.Tick += delegate
        {
            hoverTimer.Stop();
            if (hoveringRefresh && Visible)
            {
                showRefreshTip = true;
                Invalidate();
            }
        };
    }

    void HideHoverTip()
    {
        hoverTimer.Stop();
        if (showRefreshTip)
        {
            showRefreshTip = false;
            if (Visible) Invalidate();
        }
    }

    void DrawRefreshTip(Graphics g)
    {
        using (Font f = new Font("Microsoft YaHei UI", 11f, FontStyle.Regular, GraphicsUnit.Pixel))
        {
            string text = "立即更新温度";
            SizeF sz = g.MeasureString(text, f);
            float w = (float)Math.Ceiling(sz.Width) + 18f;
            float h = 26f;
            float cx = refreshRect.X + refreshRect.Width / 2f;
            float x = cx - w / 2f;
            if (x + w > LW - 10f) x = LW - 10f - w;
            if (x < 10f) x = 10f;
            float y = refreshRect.Bottom + 4f;
            RectangleF r = new RectangleF(x, y, w, h);
            for (int i = 3; i >= 1; i--)
            {
                RectangleF sr = RectangleF.Inflate(r, i * 0.9f, i * 0.9f);
                sr.Offset(0, i * 0.7f);
                using (GraphicsPath sp = RoundedRect(sr, 7f + i * 0.9f))
                using (SolidBrush sb = new SolidBrush(Color.FromArgb(14 + (3 - i) * 8, 0, 0, 0)))
                    g.FillPath(sb, sp);
            }
            using (GraphicsPath path = RoundedRect(r, 7f))
            {
                using (SolidBrush bg = new SolidBrush(Color.FromArgb(252, 252, 252)))
                    g.FillPath(bg, path);
                using (Pen border = new Pen(Color.FromArgb(226, 226, 224), 1f))
                    g.DrawPath(border, path);
            }
            using (SolidBrush tb = new SolidBrush(Color.FromArgb(58, 58, 58)))
            using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                g.DrawString(text, f, tb, r, sf);
        }
    }

    public void StartRefreshAnimation()
    {
        refreshAnimStart = DateTime.UtcNow;
        if (!animTimer.Enabled) animTimer.Start();
        if (Visible) Invalidate();
    }

    public void SetStyle(GaugeStyle style)
    {
        Style = style;
        if (Visible) Invalidate();
    }

    public void SimulateRefreshButtonClick()
    {
        int x = (int)((refreshRect.X + refreshRect.Width / 2f) * s);
        int y = (int)((refreshRect.Y + refreshRect.Height / 2f) * s);
        IntPtr lParam = (IntPtr)((y << 16) | (x & 0xFFFF));
        SendMessage(Handle, 0x0201, (IntPtr)1, lParam);
        SendMessage(Handle, 0x0202, IntPtr.Zero, lParam);
    }

    public void SimulateRefreshHover()
    {
        hoveringRefresh = true;
        showRefreshTip = false;
        hoverTimer.Stop();
        hoverTimer.Start();
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        PointF lp = new PointF(e.X / s, e.Y / s);
        bool overRefresh = refreshRect.Contains(lp);
        bool overButton = overRefresh || closeRect.Contains(lp);
        Cursor = overButton ? Cursors.Hand : Cursors.Default;
        if (overRefresh != hoveringRefresh)
        {
            hoveringRefresh = overRefresh;
            if (overRefresh)
            {
                showRefreshTip = false;
                hoverTimer.Stop();
                hoverTimer.Start();
                Invalidate();
            }
            else
            {
                HideHoverTip();
            }
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        hoveringRefresh = false;
        HideHoverTip();
        Cursor = Cursors.Default;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            try { animTimer.Stop(); animTimer.Dispose(); } catch { }
            try { hoverTimer.Stop(); hoverTimer.Dispose(); } catch { }
        }
        base.Dispose(disposing);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.ClassStyle |= 0x20000; // CS_DROPSHADOW
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try
        {
            int pref = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(Handle, 33, ref pref, sizeof(int));
        }
        catch { }
    }

    public void SetData(StatusData d)
    {
        data = d ?? new StatusData();
        if (Visible) Invalidate();
    }

    public void ShowNearCursor(StatusData d)
    {
        data = d ?? new StatusData();
        try
        {
            uint dpi = GetDpiForWindow(Handle);
            if (dpi >= 96) s = dpi / 96f;
        }
        catch { s = 1f; }
        ClientSize = new Size((int)Math.Ceiling(LW * s), (int)Math.Ceiling(LH * s));
        Point c = Cursor.Position;
        Rectangle wa = Screen.FromPoint(c).WorkingArea;
        int x = c.X - Width + (int)(36 * s);
        int maxX = wa.Right - Width - (int)(8 * s);
        int minX = wa.Left + (int)(8 * s);
        if (x > maxX) x = maxX;
        if (x < minX) x = minX;
        int y = wa.Bottom - Height - (int)(6 * s);
        Location = new Point(x, y);
        Show();
        Activate();
        Invalidate();
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        LastDeactivatedUtc = DateTime.UtcNow;
        hoveringRefresh = false;
        HideHoverTip();
        Hide();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape)
        {
            e.Handled = true;
            LastDeactivatedUtc = DateTime.UtcNow;
            hoveringRefresh = false;
            HideHoverTip();
            Hide();
            return;
        }
        base.OnKeyDown(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        PointF lp = new PointF(e.X / s, e.Y / s);
        if (refreshRect.Contains(lp))
        {
            HideHoverTip();
            EventHandler h = RefreshRequested;
            if (h != null) h(this, EventArgs.Empty);
            StartRefreshAnimation();
            return;
        }
        if (closeRect.Contains(lp))
        {
            LastDeactivatedUtc = DateTime.UtcNow;
            HideHoverTip();
            Hide();
            return;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(ColBg);
        g.ScaleTransform(s, s);
        DrawAll(g);
    }

    void DrawAll(Graphics g)
    {
        StatusData d = data;
        bool fresh = d.Ok && !d.Stale;

        using (Font fTitle = new Font("Microsoft YaHei UI", 15f, FontStyle.Bold, GraphicsUnit.Pixel))
        using (Font fSub = new Font("Microsoft YaHei UI", 11f, FontStyle.Regular, GraphicsUnit.Pixel))
        using (SolidBrush bDark = new SolidBrush(ColTextDark))
        using (SolidBrush bGray = new SolidBrush(ColTextGray))
        {
            float titleX = 17f;
            float titleY = 12f;
            g.DrawString("温度监控", fTitle, bDark, titleX, titleY);
            float tw = g.MeasureString("温度监控", fTitle).Width;
            string subText = !d.Ok ? " · 等待数据" : (d.Stale ? " · 数据过期" : " · " + (d.Fans.Length > 0 ? d.Fans.Length : 2) + " 个风扇");
            g.DrawString(subText, fSub, bGray, titleX + tw - 2f, titleY + 4.5f);
        }

        float refreshCx = refreshRect.X + refreshRect.Width / 2f;
        float refreshCy = refreshRect.Y + refreshRect.Height / 2f;
        if (hoveringRefresh || showRefreshTip)
        {
            using (SolidBrush hb = new SolidBrush(Color.FromArgb(236, 236, 236)))
                g.FillEllipse(hb, refreshCx - 13.5f, refreshCy - 13.5f, 27f, 27f);
        }
        if (refreshAnimStart != DateTime.MinValue)
        {
            double p = (DateTime.UtcNow - refreshAnimStart).TotalMilliseconds / RefreshAnimMs;
            if (p < 0) p = 0;
            if (p > 1) p = 1;
            DrawRefreshSpinner(g, refreshCx, refreshCy, (float)(-90.0 + 360.0 * p));
        }
        else
        {
            DrawRefreshIcon(g, refreshCx, refreshCy, Color.FromArgb(70, 70, 70));
        }
        DrawCloseIcon(g, closeRect.X + closeRect.Width / 2f, closeRect.Y + closeRect.Height / 2f);

        float gap = 12f;
        float padX = 16f;
        float cardW = (LW - padX * 2f - gap) / 2f;
        float cardY = 46f;
        float cardH = 166f;

        DrawTempCard(g, new RectangleF(padX, cardY, cardW, cardH), "CPU", d.Cpu,
            FanText(d, 0), fresh, true);
        DrawTempCard(g, new RectangleF(padX + cardW + gap, cardY, cardW, cardH), "GPU", d.Gpu,
            FanText(d, 1), fresh, false);

        // footer pill
        float pillY = cardY + cardH + 10f;
        float pillH = 30f;
        RectangleF pill = new RectangleF(padX, pillY, LW - padX * 2f, pillH);
        bool alert = !d.Ok || d.Stale;
        using (GraphicsPath path = RoundedRect(pill, pillH / 2f))
        {
            using (SolidBrush fill = new SolidBrush(alert ? Color.FromArgb(253, 239, 237) : Color.White))
                g.FillPath(fill, path);
            using (Pen border = new Pen(alert ? Color.FromArgb(245, 204, 198) : ColCardBorder, 1f))
                g.DrawPath(border, path);
        }
        using (Font fFooter = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Regular, GraphicsUnit.Pixel))
        using (SolidBrush bFooter = new SolidBrush(alert ? Color.FromArgb(185, 68, 54) : Color.FromArgb(70, 70, 70)))
        using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
        {
            g.DrawString(FooterText(d), fFooter, bFooter, pill, sf);
        }
        if (showRefreshTip) DrawRefreshTip(g);
    }

    static string FanText(StatusData d, int idx)
    {
        if (!d.Ok || d.Stale) return "--";
        if (d.Fans != null && idx < d.Fans.Length) return "风扇 " + d.Fans[idx].ToString(CultureInfo.InvariantCulture) + " RPM";
        return "--";
    }

    static string FooterText(StatusData d)
    {
        if (!d.Ok) return "正在等待守护进程数据...";
        if (d.Stale) return "数据已过期 " + d.AgeSec + " 秒 · 请检查 AsusFanGuard 任务";
        string mode = d.Mode == "low" ? ("手动 " + d.Pct + "%") : "BIOS 自动";
        return mode + " · 保护上限 " + d.CpuHigh + "°C · " + d.AgeSec + " 秒前更新";
    }

    Color GaugeColor(int temp)
    {
        if (temp >= 80) return ColRed;
        if (temp >= 65) return ColAmber;
        return ColGreen;
    }

    void DrawTempCard(Graphics g, RectangleF card, string label, int temp, string fanText, bool fresh, bool isCpu)
    {
        using (GraphicsPath path = RoundedRect(card, 14f))
        using (SolidBrush fill = new SolidBrush(Color.White))
        using (Pen border = new Pen(ColCardBorder, 1f))
        {
            g.FillPath(fill, path);
            g.DrawPath(border, path);
        }

        float cx = card.X + card.Width / 2f;
        float cy = card.Y + 53f;
        if (Style == GaugeStyle.Ring) DrawRingGauge(g, cx, cy, temp, fresh);
        else DrawTicksGauge(g, cx, cy, temp, fresh);

        if (isCpu) DrawCpuIcon(g, cx, cy);
        else DrawGpuIcon(g, cx, cy);

        string valueText = temp < 0 ? "--" : temp.ToString(CultureInfo.InvariantCulture) + "°C";
        Color valueColor = fresh ? ColTextDark : Color.FromArgb(170, 170, 168);
        using (Font fValue = new Font("Microsoft YaHei UI", 22f, FontStyle.Bold, GraphicsUnit.Pixel))
        using (Font fLabel = new Font("Microsoft YaHei UI", 12.5f, FontStyle.Bold, GraphicsUnit.Pixel))
        using (Font fSub = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Regular, GraphicsUnit.Pixel))
        using (SolidBrush bValue = new SolidBrush(valueColor))
        using (SolidBrush bLabel = new SolidBrush(fresh ? ColTextDark : ColTextGray))
        using (SolidBrush bSub = new SolidBrush(ColTextGray))
        using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
        {
            RectangleF rValue = new RectangleF(card.X, card.Y + 99f, card.Width, 28f);
            RectangleF rLabel = new RectangleF(card.X, card.Y + 127f, card.Width, 18f);
            RectangleF rSub = new RectangleF(card.X, card.Y + 145f, card.Width, 15f);
            g.DrawString(valueText, fValue, bValue, rValue, sf);
            g.DrawString(label, fLabel, bLabel, rLabel, sf);
            g.DrawString(fanText, fSub, bSub, rSub, sf);
        }
    }

    void DrawRingGauge(Graphics g, float cx, float cy, int temp, bool fresh)
    {
        float r = 31.5f;
        float thick = 7f;
        RectangleF rect = new RectangleF(cx - r, cy - r, r * 2f, r * 2f);
        using (Pen track = new Pen(ColRingTrack, thick))
        {
            track.StartCap = LineCap.Round;
            track.EndCap = LineCap.Round;
            g.DrawEllipse(track, rect);
        }
        if (fresh && temp >= 0)
        {
            float frac = (temp - 20f) / 80f;
            if (frac < 0f) frac = 0f;
            if (frac > 1f) frac = 1f;
            float sweep = 360f * frac;
            if (sweep < 4f) sweep = 4f;
            Color c = temp >= 80 ? ColRed : (temp >= 65 ? ColAmber : ColRingGreen);
            using (Pen prog = new Pen(c, thick))
            {
                prog.StartCap = LineCap.Round;
                prog.EndCap = LineCap.Round;
                g.DrawArc(prog, rect, -90f, sweep);
            }
        }
    }

    void DrawTicksGauge(Graphics g, float cx, float cy, int temp, bool fresh)
    {
        int ticks = 15;
        float sweep = 270f;
        float start = 135f;
        float rIn = 33f, rOut = 42f;
        int active = 0;
        if (fresh && temp >= 0)
        {
            float frac = (temp - 20f) / 80f;
            if (frac < 0f) frac = 0f;
            if (frac > 1f) frac = 1f;
            active = (int)Math.Round(frac * ticks);
        }
        Color activeColor = fresh ? GaugeColor(temp) : Color.FromArgb(170, 170, 168);
        for (int i = 0; i < ticks; i++)
        {
            double a = (start + (i + 0.5f) * sweep / ticks) * Math.PI / 180.0;
            float cos = (float)Math.Cos(a);
            float sin = (float)Math.Sin(a);
            PointF p1 = new PointF(cx + rIn * cos, cy + rIn * sin);
            PointF p2 = new PointF(cx + rOut * cos, cy + rOut * sin);
            Color c = (i < active) ? activeColor : ColInactive;
            using (Pen pen = new Pen(c, 4.2f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                g.DrawLine(pen, p1, p2);
            }
        }
    }

    void DrawCpuIcon(Graphics g, float cx, float cy)
    {
        using (Pen p = new Pen(ColIconStroke, 1.7f))
        {
            p.StartCap = LineCap.Round;
            p.EndCap = LineCap.Round;
            p.LineJoin = LineJoin.Round;
            float half = 8.5f;
            for (int i = -1; i <= 1; i++)
            {
                float off = i * 5f;
                g.DrawLine(p, cx + off, cy - half - 4f, cx + off, cy - half + 0.5f);
                g.DrawLine(p, cx + off, cy + half - 0.5f, cx + off, cy + half + 4f);
                g.DrawLine(p, cx - half - 4f, cy + off, cx - half + 0.5f, cy + off);
                g.DrawLine(p, cx + half - 0.5f, cy + off, cx + half + 4f, cy + off);
            }
            using (GraphicsPath box = RoundedRect(new RectangleF(cx - half, cy - half, half * 2f, half * 2f), 3.5f))
                g.DrawPath(p, box);
            using (GraphicsPath inner = RoundedRect(new RectangleF(cx - 4.5f, cy - 4.5f, 9f, 9f), 2f))
                g.DrawPath(p, inner);
        }
    }

    void DrawGpuIcon(Graphics g, float cx, float cy)
    {
        using (Pen p = new Pen(ColIconStroke, 1.7f))
        {
            p.StartCap = LineCap.Round;
            p.EndCap = LineCap.Round;
            p.LineJoin = LineJoin.Round;
            using (GraphicsPath body = RoundedRect(new RectangleF(cx - 14f, cy - 8f, 28f, 16f), 3.5f))
                g.DrawPath(p, body);
            g.DrawEllipse(p, cx - 4.6f, cy - 4.6f, 9.2f, 9.2f);
            using (SolidBrush b = new SolidBrush(ColIconStroke))
                g.FillEllipse(b, cx - 1.4f, cy - 1.4f, 2.8f, 2.8f);
            g.DrawLine(p, cx - 18f, cy - 6f, cx - 18f, cy + 6f);
        }
    }

    void DrawRefreshSpinner(Graphics g, float cx, float cy, float startAngle)
    {
        using (Pen p = new Pen(Color.FromArgb(70, 70, 70), 1.9f))
        {
            p.StartCap = LineCap.Round;
            p.EndCap = LineCap.Round;
            float r = 6.4f;
            g.DrawArc(p, cx - r, cy - r, r * 2f, r * 2f, startAngle, 250f);
        }
    }

    void DrawRefreshIcon(Graphics g, float cx, float cy, Color color)
    {
        using (Pen p = new Pen(color, 1.8f))
        {
            p.StartCap = LineCap.Round;
            p.EndCap = LineCap.Round;
            float r = 6.3f;
            float startAngle = 35f;
            float sweep = 285f;
            float endAngle = startAngle + sweep;
            g.DrawArc(p, cx - r, cy - r, r * 2f, r * 2f, startAngle, sweep);
            double a = endAngle * Math.PI / 180.0;
            float cos = (float)Math.Cos(a);
            float sin = (float)Math.Sin(a);
            PointF end = new PointF(cx + r * cos, cy + r * sin);
            PointF tan = new PointF(-sin, cos);
            PointF nrm = new PointF(cos, sin);
            PointF[] arrow = new PointF[3];
            arrow[0] = new PointF(end.X + tan.X * 3.4f, end.Y + tan.Y * 3.4f);
            arrow[1] = new PointF(end.X - tan.X * 0.4f + nrm.X * 2.6f, end.Y - tan.Y * 0.4f + nrm.Y * 2.6f);
            arrow[2] = new PointF(end.X - tan.X * 0.4f - nrm.X * 2.6f, end.Y - tan.Y * 0.4f - nrm.Y * 2.6f);
            using (SolidBrush b = new SolidBrush(color)) g.FillPolygon(b, arrow);
        }
    }

    void DrawCloseIcon(Graphics g, float cx, float cy)
    {
        using (Pen p = new Pen(Color.FromArgb(70, 70, 70), 1.7f))
        {
            p.StartCap = LineCap.Round;
            p.EndCap = LineCap.Round;
            float d = 4.3f;
            g.DrawLine(p, cx - d, cy - d, cx + d, cy + d);
            g.DrawLine(p, cx + d, cy - d, cx - d, cy + d);
        }
    }

    static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        GraphicsPath p = new GraphicsPath();
        float d = radius * 2f;
        if (d > r.Width) d = r.Width;
        if (d > r.Height) d = r.Height;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}

class TrayContext : ApplicationContext
{
    readonly string baseDir;
    readonly string statusPath;
    readonly string logPath;
    readonly string configPath;
    readonly string trayIniPath;
    readonly string exePath;
    readonly int iconSize;

    readonly NotifyIcon ni;
    readonly System.Windows.Forms.Timer timer;
    readonly ContextMenuStrip menu;
    readonly ToolStripMenuItem miStartup;
    readonly ToolStripMenuItem miRing;
    readonly ToolStripMenuItem miTicks;
    readonly TrayPopup popup;
    GaugeStyle gaugeStyle;

    Icon currentIcon;
    string lastIconKey = "";
    string lastTip = "";
    StatusData lastData = new StatusData();

    public TrayContext()
    {
        baseDir = AppDomain.CurrentDomain.BaseDirectory;
        statusPath = Path.Combine(baseDir, "status.json");
        logPath = Path.Combine(baseDir, "fangard.log");
        configPath = Path.Combine(baseDir, "fanguard.ini");
        trayIniPath = Path.Combine(baseDir, "temptray.ini");
        exePath = Application.ExecutablePath;

        Size si = SystemInformation.SmallIconSize;
        int dpi = 96;
        try { dpi = GetDpiForSystem(); } catch { }
        int fromDpi = (int)Math.Round(16.0 * dpi / 96.0);
        iconSize = Math.Max(16, Math.Max(si.Width, fromDpi));

        gaugeStyle = LoadStyle();
        popup = new TrayPopup();
        popup.Style = gaugeStyle;
        if (!File.Exists(trayIniPath)) SaveStyle(gaugeStyle);
        popup.RefreshRequested += delegate
        {
            Refresh();
            popup.SetData(lastData);
        };

        menu = new ContextMenuStrip();
        ToolStripMenuItem miPanel = new ToolStripMenuItem("打开温度面板(&O)");
        miPanel.Font = new Font(miPanel.Font, FontStyle.Bold);
        miPanel.Click += delegate { OpenPopup(); };
        ToolStripMenuItem miRefresh = new ToolStripMenuItem("立即刷新(&R)");
        miRefresh.Click += delegate { Refresh(); };
        ToolStripMenuItem miStyle = new ToolStripMenuItem("面板样式(&G)");
        miRing = new ToolStripMenuItem("圆环");
        miTicks = new ToolStripMenuItem("分段刻度");
        miRing.Checked = gaugeStyle == GaugeStyle.Ring;
        miTicks.Checked = gaugeStyle == GaugeStyle.Ticks;
        miRing.Click += delegate { SetGaugeStyle(GaugeStyle.Ring); };
        miTicks.Click += delegate { SetGaugeStyle(GaugeStyle.Ticks); };
        miStyle.DropDownItems.Add(miRing);
        miStyle.DropDownItems.Add(miTicks);
        ToolStripMenuItem miLog = new ToolStripMenuItem("打开守护日志(&L)");
        miLog.Click += delegate { OpenFile(logPath); };
        ToolStripMenuItem miCfg = new ToolStripMenuItem("打开风扇配置(&C)");
        miCfg.Click += delegate { OpenFile(configPath); };
        miStartup = new ToolStripMenuItem("开机自动启动(&S)");
        miStartup.CheckOnClick = false;
        miStartup.Click += delegate { ToggleStartup(); };
        ToolStripMenuItem miExit = new ToolStripMenuItem("退出(&X)");
        miExit.Click += delegate { ExitApp(); };
        menu.Items.Add(miPanel);
        menu.Items.Add(miRefresh);
        menu.Items.Add(miStyle);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(miLog);
        menu.Items.Add(miCfg);
        menu.Items.Add(miStartup);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(miExit);

        miStartup.Checked = IsStartupEnabled();

        ni = new NotifyIcon();
        ni.ContextMenuStrip = menu;
        ni.Text = "CPU / GPU 温度";
        ni.Visible = true;
        ni.MouseClick += OnTrayMouseClick;
        ni.DoubleClick += delegate
        {
            if (!popup.Visible && (DateTime.UtcNow - popup.LastDeactivatedUtc).TotalMilliseconds > 250)
                OpenPopup();
        };

        timer = new System.Windows.Forms.Timer();
        timer.Interval = 1000;
        timer.Tick += delegate { Refresh(); };
        timer.Start();

        Refresh();
    }

    [DllImport("user32.dll")]
    static extern int GetDpiForSystem();

    void OnTrayMouseClick(object sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        if (popup.Visible)
        {
            popup.LastDeactivatedUtc = DateTime.UtcNow;
            popup.Hide();
            return;
        }
        if ((DateTime.UtcNow - popup.LastDeactivatedUtc).TotalMilliseconds < 300) return;
        OpenPopup();
    }

    void OpenPopup()
    {
        Refresh();
        popup.ShowNearCursor(lastData);
        popup.StartRefreshAnimation();
    }

    void SetGaugeStyle(GaugeStyle style)
    {
        gaugeStyle = style;
        miRing.Checked = style == GaugeStyle.Ring;
        miTicks.Checked = style == GaugeStyle.Ticks;
        popup.SetStyle(style);
        SaveStyle(style);
    }

    GaugeStyle LoadStyle()
    {
        try
        {
            if (!File.Exists(trayIniPath)) return GaugeStyle.Ring;
            foreach (string raw in File.ReadAllLines(trayIniPath))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                if (!string.Equals(line.Substring(0, eq).Trim(), "Style", StringComparison.OrdinalIgnoreCase)) continue;
                string v = line.Substring(eq + 1).Trim();
                if (string.Equals(v, "ticks", StringComparison.OrdinalIgnoreCase)) return GaugeStyle.Ticks;
                return GaugeStyle.Ring;
            }
        }
        catch { }
        return GaugeStyle.Ring;
    }

    void SaveStyle(GaugeStyle style)
    {
        try
        {
            string text = "# TempTray 配置（改完后重启 TempTray，或直接右键托盘图标 -> 面板样式 切换）\n" +
                          "# Style: ring = 圆环；ticks = 分段刻度\n" +
                          "Style=" + (style == GaugeStyle.Ticks ? "ticks" : "ring") + "\n";
            File.WriteAllText(trayIniPath, text, new UTF8Encoding(false));
        }
        catch { }
    }

    void ExitApp()
    {
        try { timer.Stop(); } catch { }
        try { popup.Dispose(); } catch { }
        try { ni.Visible = false; ni.Dispose(); } catch { }
        try { if (currentIcon != null) currentIcon.Dispose(); } catch { }
        ExitThread();
    }

    void OpenFile(string path)
    {
        try
        {
            if (File.Exists(path)) Process.Start(new ProcessStartInfo("notepad.exe", "\"" + path + "\"") { UseShellExecute = true });
        }
        catch { }
    }

    const string RunKey = "Software\\Microsoft\\Windows\\CurrentVersion\\Run";
    const string RunName = "TempTray";

    bool IsStartupEnabled()
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, false))
            {
                if (k == null) return false;
                object v = k.GetValue(RunName);
                return v != null && string.Equals(v.ToString(), "\"" + exePath + "\"", StringComparison.OrdinalIgnoreCase);
            }
        }
        catch { return false; }
    }

    void ToggleStartup()
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (k == null) return;
                if (IsStartupEnabled()) k.DeleteValue(RunName, false);
                else k.SetValue(RunName, "\"" + exePath + "\"", RegistryValueKind.String);
            }
        }
        catch { }
        miStartup.Checked = IsStartupEnabled();
    }

    StatusData LoadStatus()
    {
        StatusData d = new StatusData();
        try
        {
            if (!File.Exists(statusPath))
            {
                d.Error = "status.json 不存在";
                return d;
            }
            string json = null;
            for (int attempt = 0; attempt < 3 && json == null; attempt++)
            {
                try
                {
                    using (FileStream fs = new FileStream(statusPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (StreamReader sr = new StreamReader(fs, Encoding.UTF8))
                    {
                        json = sr.ReadToEnd();
                    }
                }
                catch (IOException) { Thread.Sleep(30); }
            }
            if (string.IsNullOrEmpty(json)) { d.Error = "status.json 读取失败"; return d; }

            d.EpochMs = MatchLong(json, "epochMs");
            d.Cpu = (int)MatchLong(json, "cpu");
            d.Gpu = (int)MatchLong(json, "gpu");
            d.Pct = (int)MatchLong(json, "pct");
            d.LowPct = (int)MatchLong(json, "lowPct");
            d.CpuHigh = (int)MatchLong(json, "cpuHigh");
            d.GpuHigh = (int)MatchLong(json, "gpuHigh");
            d.PollSec = (int)MatchLong(json, "pollSec");
            if (d.PollSec <= 0) d.PollSec = 2;
            d.Fans = MatchIntArray(json, "fans");
            Match mMode = Regex.Match(json, "\"mode\"\\s*:\\s*\"([^\"]*)\"");
            if (mMode.Success) d.Mode = mMode.Groups[1].Value;
            Match mTime = Regex.Match(json, "\"time\"\\s*:\\s*\"([^\"]*)\"");
            if (mTime.Success) d.TimeStr = mTime.Groups[1].Value;

            long nowMs = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
            long ageMs = nowMs - d.EpochMs;
            d.AgeSec = (int)Math.Max(0, ageMs / 1000);
            long staleMs = Math.Max(8000, d.PollSec * 3500);
            d.Stale = d.EpochMs <= 0 || ageMs > staleMs;
            d.Ok = d.EpochMs > 0 && d.Cpu >= 0;
            if (!d.Ok) d.Error = "等待守护进程数据";
        }
        catch (Exception ex)
        {
            d.Error = ex.Message;
        }
        return d;
    }

    static long MatchLong(string json, string key)
    {
        Match m = Regex.Match(json, "\"" + key + "\"\\s*:\\s*(-?\\d+)");
        long v;
        if (m.Success && long.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) return v;
        return -1;
    }

    static int[] MatchIntArray(string json, string key)
    {
        Match m = Regex.Match(json, "\"" + key + "\"\\s*:\\s*\\[([^\\]]*)\\]");
        if (!m.Success) return new int[0];
        string[] parts = m.Groups[1].Value.Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
        int[] arr = new int[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            int v;
            if (!int.TryParse(parts[i].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) v = 0;
            arr[i] = v;
        }
        return arr;
    }

    static string Truncate(string s, int max)
    {
        if (s.Length <= max) return s;
        return s.Substring(0, max);
    }

    static string FansText(int[] fans)
    {
        if (fans == null || fans.Length == 0) return "--";
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < fans.Length; i++)
        {
            if (i > 0) sb.Append('/');
            sb.Append(fans[i].ToString(CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    string BuildTooltip(StatusData d)
    {
        if (!d.Ok) return Truncate("CPU/GPU 温度: 无数据 (" + d.Error + ")", 63);
        if (d.Stale) return Truncate("温度数据已过期 " + d.AgeSec + "s | 检查 AsusFanGuard 任务 | 单击打开面板", 63);
        string cpu = d.Cpu >= 0 ? d.Cpu + "°C" : "--";
        string gpu = d.Gpu >= 0 ? d.Gpu + "°C" : "--";
        string mode = d.Mode == "low" ? ("手动 " + d.Pct + "%") : "BIOS 自动";
        return Truncate("CPU " + cpu + "  GPU " + gpu + " | 风扇 " + FansText(d.Fans) + " RPM | " + mode, 63);
    }

    void Refresh()
    {
        StatusData d = LoadStatus();
        lastData = d;

        string key = string.Format(CultureInfo.InvariantCulture, "{0}|{1}|{2}|{3}", d.Cpu, d.Gpu, d.Stale ? 1 : 0, d.Ok ? 1 : 0);
        if (key != lastIconKey || currentIcon == null)
        {
            try
            {
                Icon newIcon = IconBuilder.Build(d, iconSize);
                Icon old = currentIcon;
                ni.Icon = newIcon;
                currentIcon = newIcon;
                lastIconKey = key;
                if (old != null) { try { old.Dispose(); } catch { } }
            }
            catch { }
        }

        string tip = BuildTooltip(d);
        if (tip != lastTip)
        {
            try { ni.Text = tip; lastTip = tip; } catch { }
        }

        if (popup.Visible) popup.SetData(d);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            try { timer.Dispose(); } catch { }
            try { popup.Dispose(); } catch { }
            try { ni.Visible = false; ni.Dispose(); } catch { }
            try { menu.Dispose(); } catch { }
            try { if (currentIcon != null) currentIcon.Dispose(); } catch { }
        }
        base.Dispose(disposing);
    }
}

static class Program
{
    [DllImport("user32.dll")]
    static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")]
    static extern bool SetProcessDPIAware();

    static void RunSelfTest(string outDir, string styleArg)
    {
        Directory.CreateDirectory(outDir);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        TrayPopup p = new TrayPopup();
        p.Style = (styleArg == "ticks") ? GaugeStyle.Ticks : GaugeStyle.Ring;
        int requests = 0;
        p.RefreshRequested += delegate { requests++; };
        StatusData d = new StatusData();
        d.Ok = true;
        d.Stale = false;
        d.Cpu = 42;
        d.Gpu = 31;
        d.Fans = new int[] { 492, 479 };
        d.Mode = "low";
        d.Pct = 10;
        d.LowPct = 10;
        d.CpuHigh = 80;
        d.GpuHigh = 80;
        d.PollSec = 2;
        d.EpochMs = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
        d.AgeSec = 1;
        d.TimeStr = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        p.ShowNearCursor(d);
        Pump(350);
        Rectangle b = p.Bounds;
        SaveForm(p, Path.Combine(outDir, "initial.png"));
        p.SimulateRefreshHover();
        Pump(200);
        SaveForm(p, Path.Combine(outDir, "hover_before_delay.png"));
        Pump(550);
        SaveForm(p, Path.Combine(outDir, "hover_tip.png"));
        p.SimulateRefreshButtonClick();
        Pump(150);
        SaveForm(p, Path.Combine(outDir, "refresh_t150.png"));
        Pump(300);
        SaveForm(p, Path.Combine(outDir, "refresh_t450.png"));
        File.WriteAllText(Path.Combine(outDir, "result.txt"),
            "refreshRequests=" + requests + " bounds=" + b.X + "," + b.Y + "," + b.Width + "," + b.Height,
            new UTF8Encoding(false));
        Pump(900);
        SaveForm(p, Path.Combine(outDir, "refresh_done.png"));
        p.Hide();
    }

    static void SaveForm(Form f, string path)
    {
        using (Bitmap bmp = new Bitmap(f.Width, f.Height))
        {
            f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
            bmp.Save(path, ImageFormat.Png);
        }
    }

    static void Pump(int ms)
    {
        DateTime end = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < end)
        {
            Application.DoEvents();
            Thread.Sleep(15);
        }
    }

    [STAThread]
    static void Main(string[] args)
    {
        try { if (!SetProcessDpiAwarenessContext(new IntPtr(-4))) SetProcessDPIAware(); }
        catch { try { SetProcessDPIAware(); } catch { } }

        if (args != null && args.Length >= 2 && args[0] == "--testui")
        {
            try { RunSelfTest(args[1], args.Length >= 3 ? args[2] : "ring"); } catch (Exception ex) { try { File.WriteAllText(Path.Combine(args[1], "error.txt"), ex.ToString()); } catch { } }
            return;
        }

        bool createdNew;
        using (Mutex m = new Mutex(true, "Local\\TempTray_SingleInstance", out createdNew))
        {
            if (!createdNew) return;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new TrayContext());
            GC.KeepAlive(m);
        }
    }
}
