using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

static class SetupInfo
{
    public const string Version = "1.2.0";
    public const string IssuesUrl = "https://github.com/Katrea03/AsusFanGuard/issues";
}

enum UiButtonKind
{
    Primary,
    Secondary,
    Ghost,
    Danger
}

class UiButton
{
    public RectangleF Rect;
    public string Text;
    public UiButtonKind Kind = UiButtonKind.Primary;
    public bool Enabled = true;
    public bool Visible = true;
    public bool Hover;
    public Action OnClick;
    public float FontPx = 12f;
    public float Radius = 8f;
    public float Height = 34f;
    public bool Bold = false;
    public bool ReserveBold = false;
    public float FixedWidth = 0f;

    public UiButton(string text, UiButtonKind kind, Action onClick)
    {
        Text = text;
        Kind = kind;
        OnClick = onClick;
        Bold = kind == UiButtonKind.Primary || kind == UiButtonKind.Danger;
        ReserveBold = Bold;
    }

    public float MeasureWidth()
    {
        if (FixedWidth > 0f) return FixedWidth;
        float tw = UiDraw.MeasureText(Text, FontPx, ReserveBold);
        return (float)Math.Ceiling(Math.Max(78f, tw + 34f));
    }

    public void Draw(Graphics g)
    {
        if (!Visible) return;
        Color fill = Color.White;
        Color border = Ui.InnerBorder;
        Color textCol = Ui.TextDark;
        bool drawBorder = true;
        bool drawFill = true;
        switch (Kind)
        {
            case UiButtonKind.Primary:
                drawBorder = false;
                if (!Enabled) fill = Color.FromArgb(198, 231, 217);
                else if (Hover) fill = Ui.GreenHover;
                else fill = Ui.Green;
                textCol = Color.White;
                break;
            case UiButtonKind.Danger:
                drawBorder = false;
                if (!Enabled) fill = Color.FromArgb(240, 186, 180);
                else if (Hover) fill = Ui.RedHover;
                else fill = Ui.Red;
                textCol = Color.White;
                break;
            case UiButtonKind.Secondary:
                if (!Enabled) { fill = Color.FromArgb(246, 246, 245); textCol = Ui.TextGray; border = Ui.Divider; }
                else if (Hover) fill = Ui.Hover;
                else fill = Color.White;
                break;
            case UiButtonKind.Ghost:
                drawBorder = false;
                if (!Enabled) { drawFill = false; textCol = Ui.TextGray; }
                else if (Hover) fill = Ui.Hover;
                else drawFill = false;
                break;
        }
        using (GraphicsPath path = UiDraw.RoundedRect(Rect, Radius))
        {
            if (drawFill)
            {
                using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, path);
            }
            if (drawBorder)
            {
                using (Pen p = new Pen(border, 1f)) g.DrawPath(p, path);
            }
        }
        using (Font f = new Font("Microsoft YaHei UI", FontPx, Bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel))
        using (SolidBrush tb = new SolidBrush(textCol))
        using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
        {
            sf.Trimming = StringTrimming.EllipsisCharacter;
            g.DrawString(Text, f, tb, RectangleF.Inflate(Rect, -4f, 0f), sf);
        }
    }
}

static class Ui
{
    public static readonly Color WindowBg = Color.FromArgb(247, 247, 246);
    public static readonly Color Card = Color.White;
    public static readonly Color Border = Color.FromArgb(233, 233, 230);
    public static readonly Color InnerBorder = Color.FromArgb(214, 214, 210);
    public static readonly Color Divider = Color.FromArgb(240, 240, 238);
    public static readonly Color TextDark = Color.FromArgb(28, 28, 28);
    public static readonly Color TextMid = Color.FromArgb(78, 78, 76);
    public static readonly Color TextGray = Color.FromArgb(150, 150, 148);
    public static readonly Color Green = Color.FromArgb(54, 199, 129);
    public static readonly Color GreenHover = Color.FromArgb(45, 183, 116);
    public static readonly Color GreenPressed = Color.FromArgb(38, 161, 100);
    public static readonly Color GreenDark = Color.FromArgb(32, 166, 111);
    public static readonly Color GreenSoft = Color.FromArgb(232, 249, 240);
    public static readonly Color GreenSoftBorder = Color.FromArgb(190, 236, 214);
    public static readonly Color Amber = Color.FromArgb(243, 166, 38);
    public static readonly Color AmberSoft = Color.FromArgb(254, 246, 228);
    public static readonly Color AmberBorder = Color.FromArgb(245, 223, 180);
    public static readonly Color Red = Color.FromArgb(235, 77, 61);
    public static readonly Color RedHover = Color.FromArgb(219, 64, 49);
    public static readonly Color RedPressed = Color.FromArgb(197, 55, 41);
    public static readonly Color RedDark = Color.FromArgb(185, 68, 54);
    public static readonly Color RedSoft = Color.FromArgb(253, 239, 237);
    public static readonly Color RedSoftBorder = Color.FromArgb(245, 204, 198);
    public static readonly Color Hover = Color.FromArgb(243, 243, 241);
    public static readonly Color Pressed = Color.FromArgb(235, 235, 232);
    public static readonly Color SegBg = Color.FromArgb(238, 238, 236);
    public static readonly Color SegBorder = Color.FromArgb(226, 226, 224);
    public static readonly Color Track = Color.FromArgb(232, 232, 233);
    public static readonly Color Icon = Color.FromArgb(58, 58, 58);
    public static readonly Color SwitchOff = Color.FromArgb(206, 206, 204);
    public static readonly Color SwitchOffHover = Color.FromArgb(190, 190, 188);
}

static class UiDraw
{
    public static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        GraphicsPath p = new GraphicsPath();
        float d = radius * 2f;
        if (d > r.Width) d = r.Width;
        if (d > r.Height) d = r.Height;
        if (d <= 0f) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static void FillRound(Graphics g, RectangleF r, float radius, Color color)
    {
        using (GraphicsPath p = RoundedRect(r, radius))
        using (SolidBrush b = new SolidBrush(color))
            g.FillPath(b, p);
    }

    public static void DrawRound(Graphics g, RectangleF r, float radius, Color color, float width)
    {
        using (GraphicsPath p = RoundedRect(r, radius))
        using (Pen pen = new Pen(color, width))
            g.DrawPath(pen, p);
    }

    public static void Card(Graphics g, RectangleF r)
    {
        FillRound(g, r, 14f, Ui.Card);
        DrawRound(g, r, 14f, Ui.Border, 1f);
    }

    public static float MeasureText(string text, float px, bool bold)
    {
        try
        {
            using (Bitmap bmp = new Bitmap(1, 1))
            using (Graphics g = Graphics.FromImage(bmp))
            using (Font f = new Font("Microsoft YaHei UI", px, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel))
            {
                return g.MeasureString(text == null ? "" : text, f).Width;
            }
        }
        catch { return 0f; }
    }

    public static void Text(Graphics g, string text, float px, bool bold, Color color, RectangleF rect, StringAlignment h, StringAlignment v)
    {
        using (Font f = new Font("Microsoft YaHei UI", px, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel))
        using (SolidBrush b = new SolidBrush(color))
        using (StringFormat sf = new StringFormat())
        {
            sf.Alignment = h;
            sf.LineAlignment = v;
            sf.FormatFlags = StringFormatFlags.NoWrap;
            sf.Trimming = StringTrimming.EllipsisCharacter;
            g.DrawString(text == null ? "" : text, f, b, rect, sf);
        }
    }

    public static void TextWrap(Graphics g, string text, float px, bool bold, Color color, RectangleF rect, StringAlignment h, StringAlignment v)
    {
        using (Font f = new Font("Microsoft YaHei UI", px, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel))
        using (SolidBrush b = new SolidBrush(color))
        using (StringFormat sf = new StringFormat())
        {
            sf.Alignment = h;
            sf.LineAlignment = v;
            sf.Trimming = StringTrimming.EllipsisWord;
            g.DrawString(text == null ? "" : text, f, b, rect, sf);
        }
    }

    public static void TextLeft(Graphics g, string text, float x, float y, float w, float px, bool bold, Color color)
    {
        Text(g, text, px, bold, color, new RectangleF(x - 2f, y, w + 4f, px * 1.6f), StringAlignment.Near, StringAlignment.Center);
    }

    public static void GaugeLogo(Graphics g, float cx, float cy, float r, Color color, float stroke)
    {
        using (Pen p = new Pen(color, stroke))
        using (SolidBrush b = new SolidBrush(color))
        {
            p.StartCap = LineCap.Round;
            p.EndCap = LineCap.Round;
            g.DrawArc(p, cx - r, cy - r, r * 2f, r * 2f, 135f, 270f);
            g.DrawLine(p, cx, cy, cx + r * 0.52f, cy - r * 0.55f);
            float dr = Math.Max(1.4f, stroke * 0.82f);
            g.FillEllipse(b, cx - dr, cy - dr, dr * 2f, dr * 2f);
        }
    }

    public static void LogoBadge(Graphics g, RectangleF r)
    {
        FillRound(g, r, r.Width * 0.28f, Ui.GreenSoft);
        DrawRound(g, r, r.Width * 0.28f, Ui.GreenSoftBorder, 1f);
        GaugeLogo(g, r.X + r.Width / 2f, r.Y + r.Height / 2f, r.Width * 0.24f, Ui.GreenDark, 2.2f);
    }

    public static void CheckCircle(Graphics g, float cx, float cy, float r, Color fill)
    {
        using (SolidBrush b = new SolidBrush(fill)) g.FillEllipse(b, cx - r, cy - r, r * 2f, r * 2f);
        using (Pen p = new Pen(Color.White, Math.Max(1.6f, r * 0.22f)))
        {
            p.StartCap = LineCap.Round;
            p.EndCap = LineCap.Round;
            p.LineJoin = LineJoin.Round;
            PointF p1 = new PointF(cx - r * 0.42f, cy + r * 0.02f);
            PointF p2 = new PointF(cx - r * 0.10f, cy + r * 0.34f);
            PointF p3 = new PointF(cx + r * 0.46f, cy - r * 0.34f);
            g.DrawLines(p, new PointF[] { p1, p2, p3 });
        }
    }

    public static void CrossCircle(Graphics g, float cx, float cy, float r, Color fill)
    {
        using (SolidBrush b = new SolidBrush(fill)) g.FillEllipse(b, cx - r, cy - r, r * 2f, r * 2f);
        using (Pen p = new Pen(Color.White, Math.Max(1.6f, r * 0.22f)))
        {
            p.StartCap = LineCap.Round;
            p.EndCap = LineCap.Round;
            float d = r * 0.36f;
            g.DrawLine(p, cx - d, cy - d, cx + d, cy + d);
            g.DrawLine(p, cx + d, cy - d, cx - d, cy + d);
        }
    }

    public static void WarnCircle(Graphics g, float cx, float cy, float r)
    {
        using (SolidBrush b = new SolidBrush(Ui.Amber)) g.FillEllipse(b, cx - r, cy - r, r * 2f, r * 2f);
        using (SolidBrush wb = new SolidBrush(Color.White)) g.FillEllipse(wb, cx - r * 0.13f, cy - r * 0.56f, r * 0.26f, r * 0.66f);
        using (SolidBrush wb = new SolidBrush(Color.White)) g.FillEllipse(wb, cx - r * 0.15f, cy + r * 0.26f, r * 0.30f, r * 0.30f);
    }

    public static void PendingCircle(Graphics g, float cx, float cy, float r)
    {
        using (Pen p = new Pen(Color.FromArgb(206, 206, 204), 1.6f))
            g.DrawEllipse(p, cx - r, cy - r, r * 2f, r * 2f);
    }

    public static void Spinner(Graphics g, float cx, float cy, float r, float angle, Color color)
    {
        using (Pen p = new Pen(color, Math.Max(1.8f, r * 0.24f)))
        {
            p.StartCap = LineCap.Round;
            p.EndCap = LineCap.Round;
            g.DrawArc(p, cx - r, cy - r, r * 2f, r * 2f, angle, 250f);
        }
    }

    public static void StepIcon(Graphics g, float cx, float cy, float r, int state, float angle)
    {
        // state: 0 pending, 1 running, 2 ok, 3 warn, 4 fail
        if (state == 1) Spinner(g, cx, cy, r * 0.86f, angle, Ui.Green);
        else if (state == 2) CheckCircle(g, cx, cy, r, Ui.Green);
        else if (state == 3) WarnCircle(g, cx, cy, r);
        else if (state == 4) CrossCircle(g, cx, cy, r, Ui.Red);
        else PendingCircle(g, cx, cy, r * 0.86f);
    }

    public static void DrawToggle(Graphics g, RectangleF r, bool on, bool hover, bool enabled)
    {
        Color track = on ? (hover && enabled ? Ui.GreenHover : (enabled ? Ui.Green : Color.FromArgb(170, 220, 198)))
                         : (hover && enabled ? Ui.SwitchOffHover : (enabled ? Ui.SwitchOff : Color.FromArgb(226, 226, 224)));
        FillRound(g, r, r.Height / 2f, track);
        float kd = r.Height - 4f;
        float kx = on ? r.Right - kd - 2f : r.X + 2f;
        using (SolidBrush sb = new SolidBrush(Color.White))
            g.FillEllipse(sb, kx, r.Y + 2f, kd, kd);
    }

    public static void DrawCheckBox(Graphics g, RectangleF r, bool chk, bool hover)
    {
        if (chk)
        {
            FillRound(g, r, 5f, hover ? Ui.GreenHover : Ui.Green);
            using (Pen p = new Pen(Color.White, 1.9f))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                p.LineJoin = LineJoin.Round;
                PointF p1 = new PointF(r.X + r.Width * 0.22f, r.Y + r.Height * 0.52f);
                PointF p2 = new PointF(r.X + r.Width * 0.42f, r.Y + r.Height * 0.72f);
                PointF p3 = new PointF(r.X + r.Width * 0.78f, r.Y + r.Height * 0.30f);
                g.DrawLines(p, new PointF[] { p1, p2, p3 });
            }
        }
        else
        {
            FillRound(g, r, 5f, hover ? Ui.Hover : Color.White);
            DrawRound(g, r, 5f, hover ? Color.FromArgb(180, 180, 176) : Ui.InnerBorder, 1.3f);
        }
    }

    public static void DrawSlider(Graphics g, RectangleF r, int value, int min, int max, bool hover, bool dragging)
    {
        float pad = 9f;
        float x0 = r.X + pad;
        float x1 = r.Right - pad;
        float cy = r.Y + r.Height / 2f;
        float frac = (max > min) ? ((float)(value - min) / (float)(max - min)) : 0f;
        if (frac < 0f) frac = 0f;
        if (frac > 1f) frac = 1f;
        float kx = x0 + (x1 - x0) * frac;
        FillRound(g, new RectangleF(x0, cy - 2.5f, x1 - x0, 5f), 2.5f, Ui.Track);
        if (kx > x0)
            FillRound(g, new RectangleF(x0, cy - 2.5f, kx - x0, 5f), 2.5f, Ui.Green);
        float kr = (hover || dragging) ? 9.5f : 8.5f;
        using (SolidBrush sh = new SolidBrush(Color.FromArgb(22, 0, 0, 0)))
            g.FillEllipse(sh, kx - kr, cy - kr + 1f, kr * 2f, kr * 2f);
        using (SolidBrush b = new SolidBrush(Color.White))
            g.FillEllipse(b, kx - kr, cy - kr, kr * 2f, kr * 2f);
        using (Pen p = new Pen(Ui.Green, 2.2f))
            g.DrawEllipse(p, kx - kr + 1f, cy - kr + 1f, kr * 2f - 2f, kr * 2f - 2f);
    }

    public static int SliderValueAt(RectangleF r, float px, int min, int max)
    {
        float pad = 9f;
        float x0 = r.X + pad;
        float x1 = r.Right - pad;
        float frac = (px - x0) / (x1 - x0);
        if (frac < 0f) frac = 0f;
        if (frac > 1f) frac = 1f;
        return (int)Math.Round(min + frac * (max - min));
    }

    public static void DrawSegmented(Graphics g, RectangleF r, string[] labels, int selected, int hoverIdx)
    {
        FillRound(g, r, 9f, Ui.SegBg);
        int n = labels.Length;
        float innerW = r.Width - 4f;
        float each = innerW / n;
        for (int i = 0; i < n; i++)
        {
            RectangleF ir = new RectangleF(r.X + 2f + each * i, r.Y + 2f, each, r.Height - 4f);
            if (i == selected)
            {
                FillRound(g, ir, 7.5f, Color.White);
                DrawRound(g, ir, 7.5f, Ui.SegBorder, 1f);
            }
            Color col = i == selected ? Ui.TextDark : (i == hoverIdx ? Ui.GreenDark : Ui.TextGray);
            Text(g, labels[i], 11f, i == selected, col, ir, StringAlignment.Center, StringAlignment.Center);
        }
    }

    public static void DrawChevron(Graphics g, float cx, float cy, float size, bool up, Color color)
    {
        using (Pen p = new Pen(color, 1.7f))
        {
            p.StartCap = LineCap.Round;
            p.EndCap = LineCap.Round;
            p.LineJoin = LineJoin.Round;
            if (up) g.DrawLines(p, new PointF[] { new PointF(cx - size, cy + size * 0.42f), new PointF(cx, cy - size * 0.42f), new PointF(cx + size, cy + size * 0.42f) });
            else g.DrawLines(p, new PointF[] { new PointF(cx - size, cy - size * 0.42f), new PointF(cx, cy + size * 0.42f), new PointF(cx + size, cy - size * 0.42f) });
        }
    }

    public static void DrawClose(Graphics g, RectangleF r, bool hover)
    {
        if (hover) FillRound(g, r, 8f, Ui.Hover);
        float cx = r.X + r.Width / 2f;
        float cy = r.Y + r.Height / 2f;
        float d = 4.4f;
        using (Pen p = new Pen(Color.FromArgb(80, 80, 80), 1.7f))
        {
            p.StartCap = LineCap.Round;
            p.EndCap = LineCap.Round;
            g.DrawLine(p, cx - d, cy - d, cx + d, cy + d);
            g.DrawLine(p, cx + d, cy - d, cx - d, cy + d);
        }
    }

    public static void DrawFolder(Graphics g, float cx, float cy, Color color)
    {
        using (Pen p = new Pen(color, 1.5f))
        {
            p.LineJoin = LineJoin.Round;
            p.StartCap = LineCap.Round;
            p.EndCap = LineCap.Round;
            using (GraphicsPath path = new GraphicsPath())
            {
                path.AddLines(new PointF[] {
                    new PointF(cx - 7f, cy - 4.5f), new PointF(cx - 2.6f, cy - 4.5f), new PointF(cx - 1.2f, cy - 3f),
                    new PointF(cx + 7f, cy - 3f), new PointF(cx + 7f, cy + 5f), new PointF(cx - 7f, cy + 5f) });
                path.CloseFigure();
                g.DrawPath(p, path);
            }
            g.DrawLine(p, cx - 7f, cy - 1f, cx + 7f, cy - 1f);
        }
    }
}

class InstallState
{
    public bool Installed;
    public bool Legacy;
    public string Dir = "";
    public string LegacyDir = "";
    public string Version = "";
    public bool AnyDetected { get { return Installed || Legacy; } }
}

static class AppPaths
{
    public static string InstallDir
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "AsusFanGuard"); }
    }
    public static string LegacyDefaultDir
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs\\AsusFanGuard"); }
    }
    public static string DataDir
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AsusFanGuard"); }
    }
    public static string UserDataDir
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AsusFanGuard"); }
    }
    public static string TempDir { get { return Path.GetTempPath(); } }
    public static string SetupLog { get { return Path.Combine(TempDir, "AsusFanGuard-install.log"); } }
    public static string CheckLog { get { return Path.Combine(TempDir, "AsusFanGuard-check.log"); } }
    public static string UninstallLog { get { return Path.Combine(TempDir, "AsusFanGuard-uninstall.log"); } }
    public static string AppDir
    {
        get
        {
            string d = AppDomain.CurrentDomain.BaseDirectory;
            if (d.Length > 3) d = d.TrimEnd('\\');
            return d;
        }
    }
    public static string Script(string name)
    {
        string p = Path.Combine(AppDir, name);
        if (File.Exists(p)) return p;
        string p2 = Path.Combine(Path.Combine(AppDir, "scripts"), name);
        if (File.Exists(p2)) return p2;
        return p;
    }
    public static string ToolExe(string name)
    {
        string p = Path.Combine(AppDir, name);
        if (File.Exists(p)) return p;
        string inst = Path.Combine(InstallDir, name);
        if (File.Exists(inst)) return inst;
        return p;
    }
    public static string FormatVersion(string v)
    {
        if (string.IsNullOrEmpty(v)) return "";
        string[] p = v.Split('.');
        if (p.Length == 4 && p[3] == "0") return p[0] + "." + p[1] + "." + p[2];
        return v;
    }
    public static string FileVersion(string path)
    {
        try
        {
            if (!File.Exists(path)) return "";
            return FormatVersion(FileVersionInfo.GetVersionInfo(path).FileVersion);
        }
        catch { return ""; }
    }
    public static bool SamePath(string a, string b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
        try
        {
            string fa = Path.GetFullPath(a).TrimEnd('\\');
            string fb = Path.GetFullPath(b).TrimEnd('\\');
            return string.Equals(fa, fb, StringComparison.OrdinalIgnoreCase);
        }
        catch { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
    }
}

static class ProcUtil
{
    public static string RunCapture(string fileName, string args, int timeoutMs)
    {
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo(fileName, args);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            using (Process p = Process.Start(psi))
            {
                string outp = p.StandardOutput.ReadToEnd();
                if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } return ""; }
                return outp;
            }
        }
        catch { return ""; }
    }

    public static InstallState DetectInstall()
    {
        InstallState st = new InstallState();
        string mainExe = Path.Combine(AppPaths.InstallDir, "FanGuard.exe");
        if (File.Exists(mainExe))
        {
            st.Installed = true;
            st.Dir = AppPaths.InstallDir;
            st.Version = AppPaths.FileVersion(Path.Combine(AppPaths.InstallDir, "TempTray.exe"));
            if (string.IsNullOrEmpty(st.Version)) st.Version = AppPaths.FileVersion(mainExe);
        }
        string legacy = "";
        try
        {
            string xml = RunCapture("schtasks.exe", "/Query /TN AsusFanGuard /XML", 2500);
            if (!string.IsNullOrEmpty(xml))
            {
                System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(xml, "<Command>([^<]+)</Command>");
                if (m.Success)
                {
                    string cmd = m.Groups[1].Value.Trim().Trim('"');
                    string d = "";
                    try { d = Path.GetDirectoryName(cmd); } catch { }
                    if (!string.IsNullOrEmpty(d) && !AppPaths.SamePath(d, AppPaths.InstallDir) && File.Exists(Path.Combine(d, "FanGuard.exe")))
                        legacy = d;
                }
            }
        }
        catch { }
        if (string.IsNullOrEmpty(legacy))
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey("Software\\Microsoft\\Windows\\CurrentVersion\\Run", false))
                {
                    if (k != null)
                    {
                        object v = k.GetValue("TempTray");
                        if (v != null)
                        {
                            string tp = v.ToString().Trim().Trim('"');
                            string d = "";
                            try { d = Path.GetDirectoryName(tp); } catch { }
                            if (!string.IsNullOrEmpty(d) && !AppPaths.SamePath(d, AppPaths.InstallDir) && File.Exists(Path.Combine(d, "FanGuard.exe")))
                                legacy = d;
                        }
                    }
                }
            }
            catch { }
        }
        if (string.IsNullOrEmpty(legacy) && File.Exists(Path.Combine(AppPaths.LegacyDefaultDir, "FanGuard.exe")))
            legacy = AppPaths.LegacyDefaultDir;
        if (!string.IsNullOrEmpty(legacy) && !AppPaths.SamePath(legacy, AppPaths.InstallDir))
        {
            st.Legacy = true;
            st.LegacyDir = legacy;
            if (!st.Installed)
            {
                st.Dir = legacy;
                st.Version = AppPaths.FileVersion(Path.Combine(legacy, "TempTray.exe"));
                if (string.IsNullOrEmpty(st.Version)) st.Version = AppPaths.FileVersion(Path.Combine(legacy, "FanGuard.exe"));
            }
        }
        return st;
    }

    public static bool SignalTrayPanel()
    {
        try
        {
            string exe = AppPaths.ToolExe("TempTray.exe");
            if (!File.Exists(exe)) exe = Path.Combine(AppPaths.InstallDir, "TempTray.exe");
            if (!File.Exists(exe)) return false;
            ProcessStartInfo psi = new ProcessStartInfo(exe, "--show");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.WindowStyle = ProcessWindowStyle.Hidden;
            using (Process p = Process.Start(psi))
            {
                if (!p.WaitForExit(2500)) { try { p.Kill(); } catch { } return false; }
                return p.ExitCode == 0;
            }
        }
        catch { return false; }
    }

    public static void OpenFolder(string path)
    {
        try
        {
            if (Directory.Exists(path)) Process.Start("explorer.exe", "\"" + path + "\"");
        }
        catch { }
    }

    public static void OpenFile(string path)
    {
        try
        {
            if (File.Exists(path)) Process.Start("notepad.exe", "\"" + path + "\"");
        }
        catch { }
    }

    public static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch { }
    }
}

class ScriptRunner
{
    Process proc;
    volatile bool running;
    public event Action<string> Line;
    public event Action<int> Exited;
    public bool IsRunning { get { return running; } }

    public static string QuoteArg(string a)
    {
        if (a == null) return "\"\"";
        if (a.Length == 0) return "\"\"";
        if (a.IndexOfAny(new char[] { ' ', '\t', '\n', '\v', '"' }) < 0) return a;
        StringBuilder sb = new StringBuilder();
        sb.Append('"');
        int bs = 0;
        foreach (char c in a)
        {
            if (c == '\\') bs++;
            else if (c == '"') { sb.Append('\\', bs * 2 + 1); sb.Append('"'); bs = 0; }
            else { if (bs > 0) { sb.Append('\\', bs); bs = 0; } sb.Append(c); }
        }
        if (bs > 0) sb.Append('\\', bs * 2);
        sb.Append('"');
        return sb.ToString();
    }

    public void Start(string scriptPath, string[] args, string logPath)
    {
        if (running) return;
        string ps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe");
        StringBuilder sb = new StringBuilder();
        sb.Append("-NoProfile -ExecutionPolicy Bypass -File ");
        sb.Append(QuoteArg(scriptPath));
        sb.Append(" -Silent -NoElevate -LogPath ");
        sb.Append(QuoteArg(logPath));
        for (int i = 0; i < args.Length; i++) sb.Append(' ').Append(QuoteArg(args[i]));
        ProcessStartInfo psi = new ProcessStartInfo(ps, sb.ToString());
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.StandardOutputEncoding = new UTF8Encoding(false);
        psi.StandardErrorEncoding = new UTF8Encoding(false);
        psi.WorkingDirectory = AppPaths.AppDir;
        proc = new Process();
        proc.StartInfo = psi;
        proc.OutputDataReceived += delegate(object s, DataReceivedEventArgs e)
        {
            if (e.Data != null) RaiseLine(e.Data);
        };
        proc.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
        {
            if (!string.IsNullOrEmpty(e.Data)) RaiseLine(e.Data);
        };
        running = true;
        proc.Start();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        Process p = proc;
        ThreadPool.QueueUserWorkItem(delegate
        {
            int code = -1;
            try
            {
                p.WaitForExit();
                Thread.Sleep(120);
                code = p.ExitCode;
            }
            catch { }
            running = false;
            try { p.Dispose(); } catch { }
            Action<int> h = Exited;
            if (h != null) h(code);
        });
    }

    void RaiseLine(string s)
    {
        Action<string> h = Line;
        if (h != null) h(s);
    }

    public void Kill()
    {
        try
        {
            if (proc != null && !proc.HasExited)
            {
                ProcessStartInfo psi = new ProcessStartInfo("taskkill.exe", "/PID " + proc.Id.ToString(CultureInfo.InvariantCulture) + " /T /F");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                using (Process k = Process.Start(psi)) { try { k.WaitForExit(1500); } catch { } }
            }
        }
        catch { }
    }
}

class CardForm : Form
{
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    [DllImport("user32.dll")]
    protected static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")]
    static extern bool ReleaseCapture();
    [DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    protected float LW = 720f;
    protected float LH = 700f;
    protected float s = 1f;
    protected bool SuppressCenter = false;
    protected PointF mouse = new PointF(-1f, -1f);

    protected CardForm(float lw, float lh)
    {
        LW = lw;
        LH = lh;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = true;
        KeyPreview = true;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Ui.WindowBg;
        Font = new Font("Microsoft YaHei UI", 12f);
        try
        {
            Icon appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            if (appIcon != null) Icon = appIcon;
        }
        catch { }
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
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
        try
        {
            uint dpi = GetDpiForWindow(Handle);
            if (dpi >= 96) s = dpi / 96f;
        }
        catch { s = 1f; }
        ClientSize = new Size((int)Math.Ceiling(LW * s), (int)Math.Ceiling(LH * s));
        OnLayoutReady();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        try
        {
            uint dpi = GetDpiForWindow(Handle);
            if (dpi >= 96) s = dpi / 96f;
        }
        catch { }
        ClientSize = new Size((int)Math.Ceiling(LW * s), (int)Math.Ceiling(LH * s));
        if (!SuppressCenter)
        {
            try
            {
                Rectangle wa = Screen.PrimaryScreen.WorkingArea;
                int x = wa.Left + Math.Max(0, (wa.Width - Width) / 2);
                int y = wa.Top + Math.Max(0, (wa.Height - Height) / 2);
                Location = new Point(x, y);
            }
            catch { }
        }
        OnLayoutReady();
    }

    protected virtual void OnLayoutReady() { }

    protected PointF ToLogical(Point p)
    {
        return new PointF(p.X / s, p.Y / s);
    }

    protected bool InTitleBar(PointF lp)
    {
        return lp.Y >= 0f && lp.Y < 46f;
    }

    protected void BeginDrag()
    {
        try
        {
            ReleaseCapture();
            SendMessage(Handle, 0xA1, new IntPtr(2), IntPtr.Zero);
        }
        catch { }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(Ui.WindowBg);
        g.ScaleTransform(s, s);
        DrawAll(g);
    }

    protected virtual void DrawAll(Graphics g) { }
}
