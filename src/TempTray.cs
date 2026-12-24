using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("AsusFanGuard TempTray")]
[assembly: System.Reflection.AssemblyProduct("AsusFanGuard")]
[assembly: System.Reflection.AssemblyVersion("1.2.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.2.0.0")]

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
    public string Hint = "";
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

static class AppInfo
{
    public const string Version = "1.2.0";
    public const string ReleasesUrl = "https://github.com/Katrea03/AsusFanGuard/releases";
    public const string LatestApiUrl = "https://api.github.com/repos/Katrea03/AsusFanGuard/releases/latest";
}

static class UpdateChecker
{
    static int busy = 0;

    public static void CheckAsync(string currentVersion, Action<string, string> onResult)
    {
        if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) return;
        ThreadPool.QueueUserWorkItem(delegate
        {
            try
            {
                try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(AppInfo.LatestApiUrl);
                req.UserAgent = "AsusFanGuard/" + currentVersion;
                req.Accept = "application/vnd.github+json";
                req.Timeout = 7000;
                req.ReadWriteTimeout = 7000;
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    string json = sr.ReadToEnd();
                    Match mt = Regex.Match(json, "\"tag_name\"\\s*:\\s*\"([^\"]+)\"");
                    if (mt.Success)
                    {
                        string latest = mt.Groups[1].Value.Trim();
                        string url = AppInfo.ReleasesUrl + "/tag/" + Uri.EscapeDataString(latest);
                        if (IsNewer(latest, currentVersion) && onResult != null) onResult(latest, url);
                    }
                }
            }
            catch { }
            finally { Interlocked.Exchange(ref busy, 0); }
        });
    }

    static bool IsNewer(string latest, string current)
    {
        int[] a = ParseVer(latest);
        int[] b = ParseVer(current);
        for (int i = 0; i < 3; i++)
        {
            if (a[i] > b[i]) return true;
            if (a[i] < b[i]) return false;
        }
        return false;
    }

    static int[] ParseVer(string v)
    {
        int[] r = new int[3];
        if (string.IsNullOrEmpty(v)) return r;
        v = v.Trim();
        if (v.StartsWith("v", StringComparison.OrdinalIgnoreCase)) v = v.Substring(1);
        int cut = v.IndexOfAny(new char[] { '-', '+', ' ' });
        if (cut >= 0) v = v.Substring(0, cut);
        string[] parts = v.Split('.');
        for (int i = 0; i < 3 && i < parts.Length; i++)
        {
            int n;
            int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out n);
            r[i] = n;
        }
        return r;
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
    string updateVersion = null;
    string updateUrl = null;
    RectangleF updateBadgeRect = RectangleF.Empty;
    RectangleF footerRect = RectangleF.Empty;
    string noticeText = null;
    bool noticeAlert = false;
    DateTime noticeUntil = DateTime.MinValue;
    readonly System.Windows.Forms.Timer noticeTimer;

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
        noticeTimer = new System.Windows.Forms.Timer();
        noticeTimer.Tick += delegate
        {
            noticeTimer.Stop();
            if (Visible) Invalidate();
        };
    }

    public void ShowNotice(string text, int ms, bool isAlert)
    {
        noticeText = text;
        noticeAlert = isAlert;
        noticeUntil = DateTime.UtcNow.AddMilliseconds(ms);
        noticeTimer.Stop();
        noticeTimer.Interval = Math.Max(500, ms + 60);
        noticeTimer.Start();
        if (Visible) Invalidate();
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
        bool overClose = closeRect.Contains(lp);
        bool overUpdate = !string.IsNullOrEmpty(updateVersion) && (footerRect.Contains(lp) || updateBadgeRect.Contains(lp));
        Cursor = (overRefresh || overClose || overUpdate) ? Cursors.Hand : Cursors.Default;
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
            try { noticeTimer.Stop(); noticeTimer.Dispose(); } catch { }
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

    public void SetUpdateInfo(string version, string url)
    {
        bool changed = updateVersion != version || updateUrl != url;
        updateVersion = version;
        updateUrl = url;
        if (changed && Visible) Invalidate();
    }

    void OpenUpdatePage()
    {
        try
        {
            string url = string.IsNullOrEmpty(updateUrl) ? AppInfo.ReleasesUrl : updateUrl;
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { }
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
        if (!string.IsNullOrEmpty(updateVersion) && (footerRect.Contains(lp) || updateBadgeRect.Contains(lp)))
        {
            HideHoverTip();
            OpenUpdatePage();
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
        if (!string.IsNullOrEmpty(updateVersion))
        {
            using (Font fBadge = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold, GraphicsUnit.Pixel))
            {
                string badgeText = "↑新版";
                SizeF bsz = g.MeasureString(badgeText, fBadge);
                float bw = Math.Max(50f, (float)Math.Ceiling(bsz.Width) + 16f);
                float bh = 21f;
                updateBadgeRect = new RectangleF(refreshCx - 15f - 6f - bw, refreshCy - bh / 2f, bw, bh);
                using (GraphicsPath bp = RoundedRect(updateBadgeRect, bh / 2f))
                {
                    using (SolidBrush fill = new SolidBrush(Color.FromArgb(232, 249, 240)))
                        g.FillPath(fill, bp);
                    using (Pen border = new Pen(Color.FromArgb(52, 200, 134), 1.2f))
                        g.DrawPath(border, bp);
                }
                using (SolidBrush tb = new SolidBrush(Color.FromArgb(32, 166, 111)))
                using (StringFormat bsf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString(badgeText, fBadge, tb, updateBadgeRect, bsf);
            }
        }
        else
        {
            updateBadgeRect = RectangleF.Empty;
        }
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
        bool notice = !string.IsNullOrEmpty(noticeText) && DateTime.UtcNow < noticeUntil;
        bool alert = !d.Ok || d.Stale;
        bool alertLook = alert || (notice && noticeAlert);
        using (GraphicsPath path = RoundedRect(pill, pillH / 2f))
        {
            using (SolidBrush fill = new SolidBrush(alertLook ? Color.FromArgb(253, 239, 237) : Color.White))
                g.FillPath(fill, path);
            using (Pen border = new Pen(alertLook ? Color.FromArgb(245, 204, 198) : ColCardBorder, 1f))
                g.DrawPath(border, path);
        }
        footerRect = pill;
        string footerText = FooterText(d);
        Color footerColor = alert ? Color.FromArgb(185, 68, 54) : Color.FromArgb(70, 70, 70);
        if (notice)
        {
            footerText = noticeText;
            footerColor = noticeAlert ? Color.FromArgb(185, 68, 54) : Color.FromArgb(36, 168, 112);
        }
        else if (!alert && !string.IsNullOrEmpty(updateVersion))
        {
            footerText = "发现新版本 v" + updateVersion.TrimStart('v', 'V') + " · 点击查看并更新";
            footerColor = Color.FromArgb(36, 168, 112);
        }
        using (Font fFooter = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Regular, GraphicsUnit.Pixel))
        using (SolidBrush bFooter = new SolidBrush(footerColor))
        using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
        {
            g.DrawString(footerText, fFooter, bFooter, pill, sf);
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
        if (d.Mode != "low" && !string.IsNullOrEmpty(d.Hint)) return "BIOS 自动等待降温 · 可调 CpuResumeC / LowPercent";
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

class QuickMenu : Form
{
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    [DllImport("user32.dll")]
    static extern uint GetDpiForWindow(IntPtr hwnd);

    const float MW = 286f;
    const float RowH = 30f;
    const float PadX = 12f;

    static readonly Color ColWhite = Color.White;
    static readonly Color ColDivider = Color.FromArgb(236, 236, 234);
    static readonly Color ColHover = Color.FromArgb(243, 243, 241);
    static readonly Color ColAccent = Color.FromArgb(54, 199, 129);
    static readonly Color ColAccentDark = Color.FromArgb(32, 166, 111);
    static readonly Color ColSegBg = Color.FromArgb(238, 238, 236);
    static readonly Color ColSegBorder = Color.FromArgb(226, 226, 224);
    static readonly Color ColIcon = Color.FromArgb(58, 58, 58);
    static readonly Color ColSwitchOff = Color.FromArgb(206, 206, 204);

    float s = 1f;
    float layoutHeight = 344f;

    public DateTime LastDeactivatedUtc = DateTime.MinValue;
    public GaugeStyle Style = GaugeStyle.Ring;
    public bool StartupEnabled = false;
    public string VersionText = AppInfo.Version;
    string updateVersion = null;
    string updateUrl = null;

    RectangleF segRect, segRingRect, segTicksRect, divider1, divider2;
    RectangleF rowPanelRect, rowRefreshRect, rowLogRect, rowCfgRect, rowResetRect, rowStartupRect, rowAboutRect, rowExitRect;
    int hoverRow = -1;
    int hoverSeg = -1;

    public event EventHandler OpenPanelRequested;
    public event EventHandler RefreshRequested;
    public event EventHandler OpenLogRequested;
    public event EventHandler OpenConfigRequested;
    public event EventHandler ResetLearningRequested;
    public event EventHandler ToggleStartupRequested;
    public event EventHandler AboutRequested;
    public event EventHandler ExitRequested;
    public event EventHandler PanelStyleChanged;

    public QuickMenu()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        KeyPreview = true;
        Text = "AsusFanGuard";
        BackColor = ColWhite;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        ComputeLayout();
    }

    protected override CreateParams CreateParams
    {
        get { CreateParams cp = base.CreateParams; cp.ClassStyle |= 0x20000; return cp; }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try { int pref = 2; DwmSetWindowAttribute(Handle, 33, ref pref, sizeof(int)); } catch { }
    }

    public void SetUpdateInfo(string version, string url)
    {
        updateVersion = version;
        updateUrl = url;
        if (Visible) Invalidate();
    }

    void ComputeLayout()
    {
        float y = 10f;
        y += 28f;
        y += 18f;
        segRect = new RectangleF(PadX, y, MW - PadX * 2f, 30f);
        float innerW = segRect.Width - 4f;
        float half = innerW / 2f;
        segRingRect = new RectangleF(segRect.X + 2f, segRect.Y + 2f, half, 26f);
        segTicksRect = new RectangleF(segRect.X + 2f + half, segRect.Y + 2f, half, 26f);
        y += 30f + 10f;
        divider1 = new RectangleF(PadX, y, MW - PadX * 2f, 1f);
        y += 8f;
        rowPanelRect = new RectangleF(6f, y, MW - 12f, RowH); y += RowH;
        rowRefreshRect = new RectangleF(6f, y, MW - 12f, RowH); y += RowH;
        rowLogRect = new RectangleF(6f, y, MW - 12f, RowH); y += RowH;
        rowCfgRect = new RectangleF(6f, y, MW - 12f, RowH); y += RowH;
        rowResetRect = new RectangleF(6f, y, MW - 12f, RowH); y += RowH;
        rowStartupRect = new RectangleF(6f, y, MW - 12f, RowH); y += RowH;
        y += 6f;
        divider2 = new RectangleF(PadX, y, MW - PadX * 2f, 1f);
        y += 8f;
        rowAboutRect = new RectangleF(6f, y, MW - 12f, RowH); y += RowH;
        rowExitRect = new RectangleF(6f, y, MW - 12f, RowH); y += RowH;
        y += 8f;
        layoutHeight = y;
    }

    public void ShowNearCursor()
    {
        ComputeLayout();
        try { uint dpi = GetDpiForWindow(Handle); if (dpi >= 96) s = dpi / 96f; } catch { s = 1f; }
        ClientSize = new Size((int)Math.Ceiling(MW * s), (int)Math.Ceiling(layoutHeight * s));
        Point c = Cursor.Position;
        Rectangle wa = Screen.FromPoint(c).WorkingArea;
        int x = c.X - Width + (int)(46 * s);
        int maxX = wa.Right - Width - (int)(8 * s);
        int minX = wa.Left + (int)(8 * s);
        if (x > maxX) x = maxX;
        if (x < minX) x = minX;
        int y = wa.Bottom - Height - (int)(8 * s);
        Location = new Point(x, y);
        hoverRow = -1;
        hoverSeg = -1;
        Show();
        Activate();
        Invalidate();
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        LastDeactivatedUtc = DateTime.UtcNow;
        hoverRow = -1;
        hoverSeg = -1;
        Hide();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape) { e.Handled = true; LastDeactivatedUtc = DateTime.UtcNow; Hide(); return; }
        base.OnKeyDown(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        hoverRow = -1;
        hoverSeg = -1;
        Cursor = Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        PointF lp = new PointF(e.X / s, e.Y / s);
        int row = -1;
        if (rowPanelRect.Contains(lp)) row = 0;
        else if (rowRefreshRect.Contains(lp)) row = 1;
        else if (rowLogRect.Contains(lp)) row = 2;
        else if (rowCfgRect.Contains(lp)) row = 3;
        else if (rowResetRect.Contains(lp)) row = 4;
        else if (rowStartupRect.Contains(lp)) row = 5;
        else if (rowAboutRect.Contains(lp)) row = 6;
        else if (rowExitRect.Contains(lp)) row = 7;
        int seg = -1;
        if (segRingRect.Contains(lp)) seg = 0;
        else if (segTicksRect.Contains(lp)) seg = 1;
        if (row != hoverRow || seg != hoverSeg)
        {
            hoverRow = row;
            hoverSeg = seg;
            Invalidate();
        }
        Cursor = (row >= 0 || seg >= 0) ? Cursors.Hand : Cursors.Default;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        PointF lp = new PointF(e.X / s, e.Y / s);
        if (segRingRect.Contains(lp)) { SelectStyle(GaugeStyle.Ring); return; }
        if (segTicksRect.Contains(lp)) { SelectStyle(GaugeStyle.Ticks); return; }
        if (rowPanelRect.Contains(lp)) { HandleRowClick(0); return; }
        if (rowRefreshRect.Contains(lp)) { HandleRowClick(1); return; }
        if (rowLogRect.Contains(lp)) { HandleRowClick(2); return; }
        if (rowCfgRect.Contains(lp)) { HandleRowClick(3); return; }
        if (rowResetRect.Contains(lp)) { HandleRowClick(4); return; }
        if (rowStartupRect.Contains(lp)) { HandleRowClick(5); return; }
        if (rowAboutRect.Contains(lp)) { HandleRowClick(6); return; }
        if (rowExitRect.Contains(lp)) { HandleRowClick(7); return; }
    }

    void SelectStyle(GaugeStyle style)
    {
        if (Style == style) return;
        Style = style;
        Invalidate();
        EventHandler h = PanelStyleChanged;
        if (h != null) h(this, EventArgs.Empty);
    }

    void HideThenRaise(EventHandler h)
    {
        LastDeactivatedUtc = DateTime.UtcNow;
        Hide();
        if (h != null) h(this, EventArgs.Empty);
    }

    void HandleRowClick(int row)
    {
        switch (row)
        {
            case 0: HideThenRaise(OpenPanelRequested); break;
            case 1: HideThenRaise(RefreshRequested); break;
            case 2: HideThenRaise(OpenLogRequested); break;
            case 3: HideThenRaise(OpenConfigRequested); break;
            case 4: HideThenRaise(ResetLearningRequested); break;
            case 5:
                {
                    EventHandler h = ToggleStartupRequested;
                    if (h != null) h(this, EventArgs.Empty);
                    Invalidate();
                    break;
                }
            case 6: HideThenRaise(AboutRequested); break;
            case 7: HideThenRaise(ExitRequested); break;
        }
    }

    public void SimulateHoverRowForTest(int row) { hoverRow = row; hoverSeg = -1; Invalidate(); }
    public void SimulateSegmentForTest(int index) { SelectStyle(index == 1 ? GaugeStyle.Ticks : GaugeStyle.Ring); }
    public void SimulateRowForTest(int row) { HandleRowClick(row); }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(ColWhite);
        g.ScaleTransform(s, s);
        DrawAll(g);
    }

    void DrawAll(Graphics g)
    {
        using (Font fTitle = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold, GraphicsUnit.Pixel))
        using (Font fSmall = new Font("Microsoft YaHei UI", 10f, FontStyle.Regular, GraphicsUnit.Pixel))
        using (Font fLabel = new Font("Microsoft YaHei UI", 10f, FontStyle.Regular, GraphicsUnit.Pixel))
        using (Font fRow = new Font("Microsoft YaHei UI", 11.5f, FontStyle.Regular, GraphicsUnit.Pixel))
        using (Font fSeg = new Font("Microsoft YaHei UI", 11f, FontStyle.Regular, GraphicsUnit.Pixel))
        using (Font fSegSel = new Font("Microsoft YaHei UI", 11f, FontStyle.Bold, GraphicsUnit.Pixel))
        using (SolidBrush bDark = new SolidBrush(ColTextDarkName))
        using (SolidBrush bGray = new SolidBrush(ColTextGrayName))
        using (SolidBrush bAccent = new SolidBrush(ColAccentDark))
        {
            float hy = 24f;
            DrawGaugeIcon(g, PadX + 8f, hy, 1.0f);
            g.DrawString("AsusFanGuard", fTitle, bDark, PadX + 22f, 14f);
            string ver = "v" + VersionText;
            SizeF vsz = g.MeasureString(ver, fSmall);
            g.DrawString(ver, fSmall, bGray, MW - PadX - vsz.Width, 18f);

            g.DrawString("面板样式（全局）", fLabel, bGray, PadX + 2f, segRect.Y - 17f);

            using (GraphicsPath bgp = RoundedRect(segRect, 9f))
            using (SolidBrush bg = new SolidBrush(ColSegBg))
                g.FillPath(bg, bgp);
            DrawSegment(g, segRingRect, "圆环", Style == GaugeStyle.Ring, hoverSeg == 0, fSeg, fSegSel, bDark, bGray, bAccent);
            DrawSegment(g, segTicksRect, "分段刻度", Style == GaugeStyle.Ticks, hoverSeg == 1, fSeg, fSegSel, bDark, bGray, bAccent);

            using (SolidBrush db = new SolidBrush(ColDivider))
            {
                g.FillRectangle(db, divider1);
                g.FillRectangle(db, divider2);
            }

            DrawRow(g, rowPanelRect, 0, "打开温度面板", fRow, bDark, null);
            DrawRow(g, rowRefreshRect, 1, "立即刷新", fRow, bDark, null);
            DrawRow(g, rowLogRect, 2, "打开守护日志", fRow, bDark, null);
            DrawRow(g, rowCfgRect, 3, "打开风扇配置", fRow, bDark, null);
            DrawRow(g, rowResetRect, 4, "重置最低转速学习", fRow, bDark, null);
            DrawRow(g, rowStartupRect, 5, "开机自动启动", fRow, bDark, "toggle");
            DrawRow(g, rowAboutRect, 6, "关于 AsusFanGuard", fRow, bDark, "about");
            DrawRow(g, rowExitRect, 7, "退出", fRow, bDark, null);
        }
    }

    static readonly Color ColTextDarkName = Color.FromArgb(28, 28, 28);
    static readonly Color ColTextGrayName = Color.FromArgb(150, 150, 148);

    void DrawSegment(Graphics g, RectangleF r, string text, bool selected, bool hover, Font fSeg, Font fSegSel, SolidBrush bDark, SolidBrush bGray, SolidBrush bAccent)
    {
        if (selected)
        {
            using (GraphicsPath p = RoundedRect(r, 8f))
            {
                using (SolidBrush fill = new SolidBrush(Color.White)) g.FillPath(fill, p);
                using (Pen border = new Pen(ColSegBorder, 1f)) g.DrawPath(border, p);
            }
        }
        using (SolidBrush b = selected ? bDark : (hover ? bAccent : bGray))
        using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            g.DrawString(text, selected ? fSegSel : fSeg, b, r, sf);
    }

    void DrawRow(Graphics g, RectangleF row, int index, string text, Font fRow, SolidBrush bDark, string right)
    {
        bool hover = hoverRow == index;
        if (hover)
        {
            using (GraphicsPath p = RoundedRect(row, 7f))
            using (SolidBrush hb = new SolidBrush(ColHover))
                g.FillPath(hb, p);
        }
        float cy = row.Y + row.Height / 2f;
        DrawRowIcon(g, index, row.X + 16f, cy);
        RectangleF tr = new RectangleF(row.X + 32f, row.Y, row.Width - 32f - 64f, row.Height);
        using (SolidBrush tb = new SolidBrush(ColTextDarkName))
        using (StringFormat sf = new StringFormat { LineAlignment = StringAlignment.Center, Alignment = StringAlignment.Near, FormatFlags = StringFormatFlags.NoWrap })
            g.DrawString(text, fRow, tb, tr, sf);
        float pad = 12f;
        if (right == "toggle")
        {
            float tw = 34f, th = 18f;
            RectangleF toggle = new RectangleF(row.Right - pad - tw, cy - th / 2f, tw, th);
            using (GraphicsPath tp = RoundedRect(toggle, th / 2f))
            using (SolidBrush tf = new SolidBrush(StartupEnabled ? ColAccent : ColSwitchOff))
                g.FillPath(tf, tp);
            float kd = 14f;
            float kx = StartupEnabled ? (toggle.Right - kd - 2f) : (toggle.X + 2f);
            using (SolidBrush kb = new SolidBrush(Color.White))
                g.FillEllipse(kb, kx, cy - kd / 2f, kd, kd);
        }
        else if (right == "about")
        {
            using (Font fSmall = new Font("Microsoft YaHei UI", 10f, FontStyle.Regular, GraphicsUnit.Pixel))
            using (SolidBrush gb = new SolidBrush(ColTextGrayName))
            using (SolidBrush ab = new SolidBrush(ColAccentDark))
            using (StringFormat rf = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center })
            {
                string vt = "v" + VersionText;
                if (!string.IsNullOrEmpty(updateVersion))
                {
                    SizeF us = g.MeasureString("有新版", fSmall);
                    RectangleF ur = new RectangleF(row.Right - pad - us.Width - 2f, row.Y, us.Width + 2f, row.Height);
                    g.DrawString("有新版", fSmall, ab, ur, rf);
                    SizeF vs = g.MeasureString(vt + "  ", fSmall);
                    RectangleF vr = new RectangleF(ur.X - vs.Width, row.Y, vs.Width, row.Height);
                    g.DrawString(vt, fSmall, gb, vr, rf);
                }
                else
                {
                    SizeF vs = g.MeasureString(vt, fSmall);
                    RectangleF vr = new RectangleF(row.Right - pad - vs.Width - 2f, row.Y, vs.Width + 2f, row.Height);
                    g.DrawString(vt, fSmall, gb, vr, rf);
                }
            }
        }
    }

    void DrawGaugeIcon(Graphics g, float cx, float cy, float scale)
    {
        using (Pen p = new Pen(ColIcon, 1.6f))
        using (SolidBrush b = new SolidBrush(ColIcon))
        {
            p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
            float r = 6.2f * scale;
            g.DrawArc(p, cx - r, cy - r, r * 2f, r * 2f, 135f, 270f);
            g.DrawLine(p, cx, cy, cx + 3.2f * scale, cy - 3.4f * scale);
            g.FillEllipse(b, cx - 1.3f * scale, cy - 1.3f * scale, 2.6f * scale, 2.6f * scale);
        }
    }

    void DrawArcArrow(Graphics g, float cx, float cy, float r, float startAngle, float sweep, Pen p, SolidBrush b, bool clockwise)
    {
        g.DrawArc(p, cx - r, cy - r, r * 2f, r * 2f, startAngle, sweep);
        float endAngle = startAngle + sweep;
        double a = endAngle * Math.PI / 180.0;
        float cos = (float)Math.Cos(a), sin = (float)Math.Sin(a);
        PointF end = new PointF(cx + r * cos, cy + r * sin);
        PointF tan = clockwise ? new PointF(-sin, cos) : new PointF(sin, -cos);
        PointF nrm = new PointF(cos, sin);
        PointF[] arrow = new PointF[3];
        arrow[0] = new PointF(end.X + tan.X * 2.8f, end.Y + tan.Y * 2.8f);
        arrow[1] = new PointF(end.X - tan.X * 0.3f + nrm.X * 2.2f, end.Y - tan.Y * 0.3f + nrm.Y * 2.2f);
        arrow[2] = new PointF(end.X - tan.X * 0.3f - nrm.X * 2.2f, end.Y - tan.Y * 0.3f - nrm.Y * 2.2f);
        g.FillPolygon(b, arrow);
    }

    void DrawRowIcon(Graphics g, int row, float cx, float cy)
    {
        using (Pen p = new Pen(ColIcon, 1.6f))
        using (SolidBrush b = new SolidBrush(ColIcon))
        {
            p.StartCap = LineCap.Round; p.EndCap = LineCap.Round; p.LineJoin = LineJoin.Round;
            switch (row)
            {
                case 0:
                    {
                        float r = 5.9f;
                        g.DrawArc(p, cx - r, cy - r, r * 2f, r * 2f, 135f, 270f);
                        g.DrawLine(p, cx, cy, cx + 3.0f, cy - 3.2f);
                        g.FillEllipse(b, cx - 1.2f, cy - 1.2f, 2.4f, 2.4f);
                        break;
                    }
                case 1:
                    DrawArcArrow(g, cx, cy, 5.6f, 35f, 285f, p, b, true);
                    break;
                case 2:
                    using (GraphicsPath doc = RoundedRect(new RectangleF(cx - 5.2f, cy - 6.6f, 10.4f, 13.2f), 1.8f)) g.DrawPath(p, doc);
                    g.DrawLine(p, cx - 2.6f, cy - 2.4f, cx + 2.6f, cy - 2.4f);
                    g.DrawLine(p, cx - 2.6f, cy + 0.2f, cx + 2.6f, cy + 0.2f);
                    g.DrawLine(p, cx - 2.6f, cy + 2.8f, cx + 0.8f, cy + 2.8f);
                    break;
                case 3:
                    g.DrawLine(p, cx - 6f, cy - 3.6f, cx + 6f, cy - 3.6f);
                    g.DrawLine(p, cx - 6f, cy, cx + 6f, cy);
                    g.DrawLine(p, cx - 6f, cy + 3.6f, cx + 6f, cy + 3.6f);
                    g.FillEllipse(b, cx + 1.6f - 1.8f, cy - 3.6f - 1.8f, 3.6f, 3.6f);
                    g.FillEllipse(b, cx - 2.4f - 1.8f, cy - 1.8f, 3.6f, 3.6f);
                    g.FillEllipse(b, cx + 2.8f - 1.8f, cy + 3.6f - 1.8f, 3.6f, 3.6f);
                    break;
                case 4:
                    DrawArcArrow(g, cx, cy, 5.6f, -35f, -285f, p, b, false);
                    break;
                case 5:
                    g.DrawArc(p, cx - 5.8f, cy - 5.4f, 11.6f, 11.6f, -50f, 280f);
                    g.DrawLine(p, cx, cy - 6.8f, cx, cy - 0.6f);
                    break;
                case 6:
                    g.DrawEllipse(p, cx - 6.4f, cy - 6.4f, 12.8f, 12.8f);
                    g.FillEllipse(b, cx - 1.1f, cy - 4.1f, 2.2f, 2.2f);
                    g.DrawLine(p, cx, cy - 0.8f, cx, cy + 3.4f);
                    break;
                case 7:
                    g.DrawLines(p, new PointF[] { new PointF(cx - 0.8f, cy - 6f), new PointF(cx - 5.4f, cy - 6f), new PointF(cx - 5.4f, cy + 6f), new PointF(cx - 0.8f, cy + 6f) });
                    g.DrawLine(p, cx - 2.2f, cy, cx + 5.6f, cy);
                    g.DrawLines(p, new PointF[] { new PointF(cx + 2.4f, cy - 3.0f), new PointF(cx + 5.7f, cy), new PointF(cx + 2.4f, cy + 3.0f) });
                    break;
            }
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

static class NamedEvents
{
    public const string ResetName = "Global\\AsusFanGuard.Reset";
    public const string ShowPanelName = "Local\\TempTray_ShowPanel";
    public const string ShowPanelSddl = "D:(A;;GA;;;AU)(A;;GA;;;SY)(A;;GA;;;BA)";
    public const uint EventModifyState = 0x0002;

    [StructLayout(LayoutKind.Sequential)]
    struct SECURITY_ATTRIBUTES
    {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        public bool bInheritHandle;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr CreateEventW(ref SECURITY_ATTRIBUTES attributes, bool manualReset, bool initialState, string name);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr OpenEventW(uint access, bool inherit, string name);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string sddl, uint revision, out IntPtr sd, out uint sdSize);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern uint WaitForSingleObject(IntPtr handle, uint ms);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool ResetEvent(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetEvent(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr LocalFree(IntPtr mem);

    public static IntPtr Create(string name, string sddl)
    {
        IntPtr sd = IntPtr.Zero;
        try
        {
            uint sdSize;
            if (!ConvertStringSecurityDescriptorToSecurityDescriptor(sddl, 1, out sd, out sdSize)) return IntPtr.Zero;
            SECURITY_ATTRIBUTES sa = new SECURITY_ATTRIBUTES();
            sa.nLength = Marshal.SizeOf(typeof(SECURITY_ATTRIBUTES));
            sa.lpSecurityDescriptor = sd;
            return CreateEventW(ref sa, false, false, name);
        }
        catch { return IntPtr.Zero; }
        finally { if (sd != IntPtr.Zero) LocalFree(sd); }
    }

    public static IntPtr Open(string name, uint access)
    {
        try { return OpenEventW(access, false, name); } catch { return IntPtr.Zero; }
    }

    public static bool IsSignaled(IntPtr handle)
    {
        return handle != IntPtr.Zero && WaitForSingleObject(handle, 0) == 0;
    }

    public static void Reset(IntPtr handle) { if (handle != IntPtr.Zero) ResetEvent(handle); }
    public static bool Signal(IntPtr handle) { return handle != IntPtr.Zero && SetEvent(handle); }
    public static void Close(IntPtr handle) { if (handle != IntPtr.Zero) CloseHandle(handle); }
}

class TrayContext : ApplicationContext
{
    readonly string baseDir;
    readonly string userDataDir;
    readonly string statusPath;
    readonly string logPath;
    readonly string configPath;
    readonly string trayIniPath;
    readonly string exePath;
    readonly int iconSize;

    readonly NotifyIcon ni;
    readonly System.Windows.Forms.Timer timer;
    readonly System.Windows.Forms.Timer showTimer;
    readonly IntPtr showEvent = IntPtr.Zero;
    readonly QuickMenu quickMenu;
    readonly TrayPopup popup;
    GaugeStyle gaugeStyle;

    Icon currentIcon;
    string lastIconKey = "";
    string lastTip = "";
    StatusData lastData = new StatusData();

    readonly object updateLock = new object();
    string pendingUpdateVersion;
    string pendingUpdateUrl;
    string updateVersion;
    string updateUrl;
    DateTime lastUpdateCheckUtc = DateTime.MinValue;

    public TrayContext()
    {
        baseDir = AppDomain.CurrentDomain.BaseDirectory;
        string dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AsusFanGuard");
        userDataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AsusFanGuard");
        statusPath = Path.Combine(dataDir, "status.json");
        logPath = Path.Combine(dataDir, "fangard.log");
        configPath = Path.Combine(dataDir, "fanguard.ini");
        trayIniPath = Path.Combine(userDataDir, "temptray.ini");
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

        quickMenu = new QuickMenu();
        quickMenu.Style = gaugeStyle;
        quickMenu.OpenPanelRequested += delegate { OpenPopup(); };
        quickMenu.RefreshRequested += delegate { Refresh(); };
        quickMenu.OpenLogRequested += delegate { OpenFile(logPath); };
        quickMenu.OpenConfigRequested += delegate { OpenFile(configPath); };
        quickMenu.ResetLearningRequested += delegate { DoResetLearning(); };
        quickMenu.PanelStyleChanged += delegate { SetGaugeStyle(quickMenu.Style); };
        quickMenu.ToggleStartupRequested += delegate
        {
            ToggleStartup();
            quickMenu.StartupEnabled = IsStartupEnabled();
            quickMenu.Invalidate();
        };
        quickMenu.AboutRequested += delegate { OpenReleasesPage(); };
        quickMenu.ExitRequested += delegate { ExitApp(); };

        ni = new NotifyIcon();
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

        showEvent = NamedEvents.Create(NamedEvents.ShowPanelName, NamedEvents.ShowPanelSddl);
        if (showEvent != IntPtr.Zero)
        {
            NamedEvents.Reset(showEvent);
            showTimer = new System.Windows.Forms.Timer();
            showTimer.Interval = 250;
            showTimer.Tick += delegate
            {
                if (NamedEvents.IsSignaled(showEvent))
                {
                    NamedEvents.Reset(showEvent);
                    OpenPopup();
                }
            };
            showTimer.Start();
        }

        Refresh();
        CheckForUpdates();
    }

    [DllImport("user32.dll")]
    static extern int GetDpiForSystem();

    void OnTrayMouseClick(object sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            if (popup.Visible)
            {
                popup.LastDeactivatedUtc = DateTime.UtcNow;
                popup.Hide();
                return;
            }
            if ((DateTime.UtcNow - popup.LastDeactivatedUtc).TotalMilliseconds < 300) return;
            OpenPopup();
            return;
        }
        if (e.Button == MouseButtons.Right)
        {
            if (quickMenu.Visible)
            {
                quickMenu.LastDeactivatedUtc = DateTime.UtcNow;
                quickMenu.Hide();
                return;
            }
            if ((DateTime.UtcNow - quickMenu.LastDeactivatedUtc).TotalMilliseconds < 300) return;
            OpenQuickMenu();
        }
    }

    void OpenPopup()
    {
        Refresh();
        popup.ShowNearCursor(lastData);
        popup.StartRefreshAnimation();
    }

    void OpenQuickMenu()
    {
        Refresh();
        quickMenu.Style = gaugeStyle;
        quickMenu.StartupEnabled = IsStartupEnabled();
        quickMenu.VersionText = AppInfo.Version;
        quickMenu.SetUpdateInfo(updateVersion, updateUrl);
        quickMenu.ShowNearCursor();
    }

    void DoResetLearning()
    {
        IntPtr h = IntPtr.Zero;
        try
        {
            h = NamedEvents.Open(NamedEvents.ResetName, NamedEvents.EventModifyState);
            if (h == IntPtr.Zero)
            {
                OpenPopup();
                popup.ShowNotice("重置失败：守护进程未运行或尚未就绪", 5000, true);
                return;
            }
            if (NamedEvents.Signal(h))
            {
                OpenPopup();
                popup.ShowNotice("已重置最低转速学习，正在恢复手动转速…", 4000, false);
            }
            else
            {
                OpenPopup();
                popup.ShowNotice("重置失败：无法通知守护进程", 5000, true);
            }
        }
        catch (Exception ex)
        {
            OpenPopup();
            popup.ShowNotice("重置失败：" + ex.Message, 5000, true);
        }
        finally
        {
            NamedEvents.Close(h);
        }
    }

    void OpenReleasesPage()
    {
        try
        {
            string url = string.IsNullOrEmpty(updateUrl) ? AppInfo.ReleasesUrl : updateUrl;
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { }
    }

    void CheckForUpdates()
    {
        lastUpdateCheckUtc = DateTime.UtcNow;
        UpdateChecker.CheckAsync(AppInfo.Version, delegate(string ver, string url)
        {
            lock (updateLock) { pendingUpdateVersion = ver; pendingUpdateUrl = url; }
        });
    }

    void ApplyPendingUpdate()
    {
        string pv = null, pu = null;
        lock (updateLock)
        {
            pv = pendingUpdateVersion;
            pu = pendingUpdateUrl;
            pendingUpdateVersion = null;
            pendingUpdateUrl = null;
        }
        if (!string.IsNullOrEmpty(pv))
        {
            updateVersion = pv;
            updateUrl = pu;
            popup.SetUpdateInfo(updateVersion, updateUrl);
            quickMenu.SetUpdateInfo(updateVersion, updateUrl);
        }
        if ((DateTime.UtcNow - lastUpdateCheckUtc).TotalHours >= 6.0) CheckForUpdates();
    }

    void SetGaugeStyle(GaugeStyle style)
    {
        gaugeStyle = style;
        quickMenu.Style = style;
        popup.SetStyle(style);
        SaveStyle(style);
    }

    GaugeStyle LoadStyle()
    {
        GaugeStyle st = LoadStyleFrom(trayIniPath);
        if (st != GaugeStyle.Ring || File.Exists(trayIniPath)) return st;
        // 兼容旧版：配置曾在程序目录
        string legacy = Path.Combine(baseDir, "temptray.ini");
        if (File.Exists(legacy)) return LoadStyleFrom(legacy);
        return GaugeStyle.Ring;
    }

    static GaugeStyle LoadStyleFrom(string path)
    {
        try
        {
            if (!File.Exists(path)) return GaugeStyle.Ring;
            foreach (string raw in File.ReadAllLines(path))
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
            Directory.CreateDirectory(userDataDir);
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
        try { if (showTimer != null) { showTimer.Stop(); showTimer.Dispose(); } } catch { }
        try { NamedEvents.Close(showEvent); } catch { }
        try { popup.Dispose(); } catch { }
        try { quickMenu.Dispose(); } catch { }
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
        quickMenu.StartupEnabled = IsStartupEnabled();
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
            Match mHint = Regex.Match(json, "\"hint\"\\s*:\\s*\"([^\"]*)\"");
            if (mHint.Success) d.Hint = mHint.Groups[1].Value;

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
        string mode = d.Mode == "low" ? ("手动 " + d.Pct + "%") : (string.IsNullOrEmpty(d.Hint) ? "BIOS 自动" : "BIOS 自动(等待降温·可调CpuResumeC/LowPercent)");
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
        ApplyPendingUpdate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            try { timer.Dispose(); } catch { }
            try { if (showTimer != null) { showTimer.Stop(); showTimer.Dispose(); } } catch { }
            try { NamedEvents.Close(showEvent); } catch { }
            try { popup.Dispose(); } catch { }
            try { quickMenu.Dispose(); } catch { }
            try { ni.Visible = false; ni.Dispose(); } catch { }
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

    static void RunSelfTest(string outDir, string styleArg, bool withUpdate, bool withNotice)
    {
        Directory.CreateDirectory(outDir);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        TrayPopup p = new TrayPopup();
        p.Style = (styleArg == "ticks") ? GaugeStyle.Ticks : GaugeStyle.Ring;
        if (withUpdate) p.SetUpdateInfo("2.1.27", AppInfo.ReleasesUrl);
        if (withNotice) p.ShowNotice("已重置最低转速学习，正在恢复手动转速…", 4000, false);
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

    static void RunMenuSelfTest(string outDir, bool withUpdate)
    {
        Directory.CreateDirectory(outDir);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        QuickMenu m = new QuickMenu();
        m.Style = GaugeStyle.Ring;
        m.StartupEnabled = true;
        m.VersionText = AppInfo.Version;
        if (withUpdate) m.SetUpdateInfo("2.1.27", AppInfo.ReleasesUrl);
        int styleHits = 0, startupHits = 0, refreshHits = 0, exitHits = 0, resetHits = 0;
        m.PanelStyleChanged += delegate { styleHits++; };
        m.ToggleStartupRequested += delegate { startupHits++; m.StartupEnabled = !m.StartupEnabled; };
        m.ResetLearningRequested += delegate { resetHits++; };
        m.RefreshRequested += delegate { refreshHits++; };
        m.ExitRequested += delegate { exitHits++; };
        m.ShowNearCursor();
        Pump(250);
        SaveForm(m, Path.Combine(outDir, "menu.png"));
        m.SimulateHoverRowForTest(1);
        Pump(120);
        SaveForm(m, Path.Combine(outDir, "menu_hover.png"));
        m.SimulateSegmentForTest(1);
        Pump(100);
        SaveForm(m, Path.Combine(outDir, "menu_ticks.png"));
        m.SimulateRowForTest(4);
        m.SimulateRowForTest(5);
        m.SimulateRowForTest(1);
        m.SimulateRowForTest(7);
        File.WriteAllText(Path.Combine(outDir, "menu_result.txt"),
            "style=" + m.Style + " styleHits=" + styleHits + " resetHits=" + resetHits + " startupHits=" + startupHits + " refreshHits=" + refreshHits + " exitHits=" + exitHits + " startupEnabled=" + m.StartupEnabled,
            new UTF8Encoding(false));
        m.Hide();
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
    static int Main(string[] args)
    {
        try { if (!SetProcessDpiAwarenessContext(new IntPtr(-4))) SetProcessDPIAware(); }
        catch { try { SetProcessDPIAware(); } catch { } }

        if (args != null && args.Length >= 1 && args[0] == "--show")
        {
            IntPtr h = NamedEvents.Open(NamedEvents.ShowPanelName, NamedEvents.EventModifyState);
            if (h == IntPtr.Zero) return 1;
            try
            {
                return NamedEvents.Signal(h) ? 0 : 1;
            }
            finally { NamedEvents.Close(h); }
        }

        if (args != null && args.Length >= 2 && args[0] == "--testui")
        {
            bool withUpdate = Array.IndexOf(args, "update") >= 0;
            bool withNotice = Array.IndexOf(args, "notice") >= 0;
            string styleArg = Array.IndexOf(args, "ticks") >= 0 ? "ticks" : "ring";
            try { RunSelfTest(args[1], styleArg, withUpdate, withNotice); } catch (Exception ex) { try { File.WriteAllText(Path.Combine(args[1], "error.txt"), ex.ToString()); } catch { } }
            return 0;
        }
        if (args != null && args.Length >= 2 && args[0] == "--testmenu")
        {
            bool withUpdate = args.Length >= 3 && args[2] == "update";
            try { RunMenuSelfTest(args[1], withUpdate); } catch (Exception ex) { try { File.WriteAllText(Path.Combine(args[1], "error.txt"), ex.ToString()); } catch { } }
            return 0;
        }

        bool createdNew;
        using (Mutex m = new Mutex(true, "Local\\TempTray_SingleInstance", out createdNew))
        {
            if (!createdNew) return 0;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new TrayContext());
            GC.KeepAlive(m);
        }
        return 0;
    }
}
