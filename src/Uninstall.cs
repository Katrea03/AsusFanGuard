using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("AsusFanGuard Uninstall")]
[assembly: System.Reflection.AssemblyProduct("AsusFanGuard")]
[assembly: System.Reflection.AssemblyVersion("1.2.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.2.0.0")]

enum UnPage
{
    Confirm,
    Progress,
    Done,
    Error
}

class UnStageRow
{
    public string Key;
    public string Title;
    public string Detail;
    public int State;
    public UnStageRow(string key, string title) { Key = key; Title = title; Detail = ""; State = 0; }
}

class UninstallForm : CardForm
{
    UnPage page = UnPage.Confirm;
    InstallState installed = new InstallState();
    string installDir = AppPaths.InstallDir;
    bool optRemoveFiles = true;
    bool optRemoveData = true;

    readonly List<UnStageRow> stages = new List<UnStageRow>();
    readonly List<UiButton> buttons = new List<UiButton>();
    readonly List<string> logLines = new List<string>();
    ScriptRunner runner;
    bool running = false;
    double progress = 0;
    string stageText = "";
    bool showLog = false;
    string lastError = "";
    string doneFiles = "";
    string doneData = "";
    string doneTray = "";

    int hoverButton = -1;
    string hoverPart = "";
    RectangleF closeRect = new RectangleF(720f - 42f, 7f, 32f, 32f);
    RectangleF chkFilesRect = new RectangleF(44f, 258f, 632f, 46f);
    RectangleF chkDataRect = new RectangleF(44f, 306f, 632f, 46f);
    RectangleF logToggleRect = new RectangleF(28f, 402f, 664f, 28f);
    RectangleF logCardRect = new RectangleF(28f, 434f, 664f, 108f);
    readonly System.Windows.Forms.Timer animTimer;
    float spinAngle = 0;

    static readonly string[][] StageDefs = new string[][]
    {
        new string[] { "stop", "停止守护任务与托盘程序" },
        new string[] { "auto", "把风扇交回 BIOS 自动控制" },
        new string[] { "tray-clean", "清理开机自启与托盘图标设置" },
        new string[] { "remove-files", "删除程序文件" },
        new string[] { "remove-data", "删除运行数据与配置" },
        new string[] { "result", "完成卸载" }
    };

    public UninstallForm(bool detect)
        : base(720f, 600f)
    {
        Text = "AsusFanGuard 卸载向导";
        if (detect)
        {
            installed = ProcUtil.DetectInstall();
            if (installed.Installed) installDir = AppPaths.InstallDir;
            else if (installed.Legacy) installDir = installed.LegacyDir;
        }
        foreach (string[] def in StageDefs) stages.Add(new UnStageRow(def[0], def[1]));
        animTimer = new System.Windows.Forms.Timer();
        animTimer.Interval = 50;
        animTimer.Tick += delegate
        {
            spinAngle += 24f;
            if (spinAngle > 360f) spinAngle -= 360f;
            if (running) Invalidate();
        };
        LayoutButtons();
    }

    public void SetInstallDir(string dir)
    {
        if (!string.IsNullOrEmpty(dir)) installDir = dir;
    }

    protected override void OnLayoutReady()
    {
        LayoutButtons();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (running && e.CloseReason != CloseReason.WindowsShutDown)
        {
            e.Cancel = true;
            return;
        }
        base.OnFormClosing(e);
    }

    UiButton AddRight(string text, UiButtonKind kind, Action act, ref float right, float y, float h)
    {
        UiButton b = new UiButton(text, kind, act);
        b.Height = h;
        float w = b.MeasureWidth();
        right -= w;
        b.Rect = new RectangleF(right, y, w, h);
        right -= 10f;
        buttons.Add(b);
        return b;
    }

    UiButton AddLeft(string text, UiButtonKind kind, Action act, ref float left, float y, float h)
    {
        UiButton b = new UiButton(text, kind, act);
        b.Height = h;
        float w = b.MeasureWidth();
        b.Rect = new RectangleF(left, y, w, h);
        left += w + 10f;
        buttons.Add(b);
        return b;
    }

    void LayoutButtons()
    {
        buttons.Clear();
        float by = 550f;
        float bh = 34f;
        float right = LW - 28f;
        float left = 28f;
        if (page == UnPage.Confirm)
        {
            AddLeft("取消", UiButtonKind.Secondary, delegate { Close(); }, ref left, by, bh);
            AddRight("卸载", UiButtonKind.Danger, delegate { BeginUninstall(); }, ref right, by, bh);
        }
        else if (page == UnPage.Done)
        {
            AddLeft("打开日志", UiButtonKind.Secondary, delegate { ProcUtil.OpenFile(AppPaths.UninstallLog); }, ref left, by, bh);
            AddRight("完成", UiButtonKind.Primary, delegate { Close(); }, ref right, by, bh);
        }
        else if (page == UnPage.Error)
        {
            AddLeft("退出", UiButtonKind.Secondary, delegate { Close(); }, ref left, by, bh);
            AddLeft("打开日志", UiButtonKind.Secondary, delegate { ProcUtil.OpenFile(AppPaths.UninstallLog); }, ref left, by, bh);
            AddRight("重试", UiButtonKind.Primary, delegate { BeginUninstall(); }, ref right, by, bh);
            AddRight("返回", UiButtonKind.Secondary, delegate { GotoConfirm(); }, ref right, by, bh);
        }
    }

    void GotoConfirm()
    {
        page = UnPage.Confirm;
        hoverButton = -1;
        hoverPart = "";
        LayoutButtons();
        Invalidate();
    }

    void BeginUninstall()
    {
        if (running) return;
        foreach (UnStageRow st in stages) { st.State = 0; st.Detail = ""; }
        logLines.Clear();
        progress = 0;
        stageText = "正在启动卸载程序…";
        lastError = "";
        showLog = false;
        running = true;
        page = UnPage.Progress;
        hoverButton = -1;
        hoverPart = "";
        LayoutButtons();
        if (!animTimer.Enabled) animTimer.Start();
        Invalidate();

        string script = AppPaths.Script("uninstall.ps1");
        if (!File.Exists(script))
        {
            FinishWithError("缺少 uninstall.ps1，无法执行卸载");
            return;
        }
        List<string> a = new List<string>();
        a.Add("-InstallDir"); a.Add(installDir);
        if (optRemoveFiles) a.Add("-RemoveFiles");
        if (optRemoveData) a.Add("-RemoveData");
        runner = new ScriptRunner();
        runner.Line += delegate(string line)
        {
            string copy = line;
            try { if (IsHandleCreated) BeginInvoke(new Action(delegate { HandleLine(copy); })); } catch { }
        };
        runner.Exited += delegate(int code)
        {
            try { if (IsHandleCreated) BeginInvoke(new Action(delegate { HandleExit(code); })); } catch { }
        };
        try
        {
            runner.Start(script, a.ToArray(), AppPaths.UninstallLog);
        }
        catch (Exception ex)
        {
            FinishWithError("无法启动卸载程序：" + ex.Message);
        }
    }

    int FindStage(string key)
    {
        for (int i = 0; i < stages.Count; i++) if (stages[i].Key == key) return i;
        return -1;
    }

    void HandleLine(string raw)
    {
        if (raw == null) return;
        if (raw.StartsWith("[FG] ", StringComparison.Ordinal))
        {
            string marker = raw.Substring(5);
            string[] p = marker.Split(new char[] { '|' });
            if (p.Length == 0) return;
            if (p[0] == "stage" && p.Length >= 4)
            {
                string key = p[1];
                string st = p[2];
                string msg = p[3];
                if (p.Length > 4)
                {
                    StringBuilder sb = new StringBuilder(msg);
                    for (int i = 4; i < p.Length; i++) sb.Append('|').Append(p[i]);
                    msg = sb.ToString();
                }
                int idx = FindStage(key);
                if (idx >= 0)
                {
                    UnStageRow row = stages[idx];
                    row.Detail = msg;
                    if (st == "start") { row.State = 1; stageText = "正在执行：" + row.Title; }
                    else if (st == "ok") { row.State = 2; stageText = row.Title + " 完成"; }
                    else if (st == "warn") { row.State = 3; stageText = row.Title + "：" + msg; }
                    else if (st == "fail") { row.State = 4; stageText = row.Title + " 失败"; if (!string.IsNullOrEmpty(msg)) lastError = msg; }
                }
                if (key == "result" && st == "ok") progress = 1.0;
                UpdateProgress();
            }
            else if (p[0] == "error")
            {
                string msg = p.Length >= 2 ? p[1] : "";
                if (!string.IsNullOrEmpty(msg)) lastError = msg;
            }
            Invalidate();
            return;
        }
        if (raw.Length == 0) return;
        logLines.Add(raw);
        if (logLines.Count > 500) logLines.RemoveAt(0);
        if (showLog) Invalidate();
    }

    void UpdateProgress()
    {
        double done = 0;
        foreach (UnStageRow st in stages)
        {
            if (st.State == 2 || st.State == 3 || st.State == 4) done += 1.0;
            else if (st.State == 1) done += 0.5;
        }
        double p = done / Math.Max(1, stages.Count);
        if (p > 0.99 && progress < 1.0) p = Math.Min(p, 0.99);
        progress = Math.Max(progress, p);
        if (progress > 1.0) progress = 1.0;
    }

    void FinishWithError(string msg)
    {
        running = false;
        lastError = msg;
        if (animTimer.Enabled) animTimer.Stop();
        page = UnPage.Error;
        LayoutButtons();
        Invalidate();
    }

    void HandleExit(int code)
    {
        running = false;
        if (animTimer.Enabled) animTimer.Stop();
        if (code == 0 && string.IsNullOrEmpty(lastError))
        {
            foreach (UnStageRow st in stages) { if (st.State == 0 || st.State == 1) st.State = 2; }
            progress = 1.0;
            doneFiles = optRemoveFiles ? ("已删除（" + installDir + "）") : ("已保留（" + installDir + "）");
            doneData = optRemoveData ? "已删除（ProgramData 与用户配置目录）" : "已保留（ProgramData 与用户配置目录）";
            doneTray = "计划任务、开机自启、托盘图标设置与后台进程已移除；风扇已交回 BIOS 自动控制";
            page = UnPage.Done;
            LayoutButtons();
            Invalidate();
            return;
        }
        if (string.IsNullOrEmpty(lastError))
        {
            foreach (UnStageRow st in stages) { if (st.State == 4 && !string.IsNullOrEmpty(st.Detail)) { lastError = st.Detail; break; } }
        }
        if (string.IsNullOrEmpty(lastError)) lastError = "卸载脚本异常退出（退出代码 " + code + "）";
        page = UnPage.Error;
        LayoutButtons();
        Invalidate();
    }

    // ---------- mouse ----------
    int HitButton(PointF lp)
    {
        for (int i = 0; i < buttons.Count; i++)
        {
            UiButton b = buttons[i];
            if (b.Visible && b.Enabled && b.Rect.Contains(lp)) return i;
        }
        return -1;
    }

    string HitPart(PointF lp)
    {
        if (closeRect.Contains(lp)) return "close";
        if (page == UnPage.Confirm)
        {
            if (chkFilesRect.Contains(lp)) return "chkfiles";
            if (chkDataRect.Contains(lp)) return "chkdata";
        }
        else if (page == UnPage.Progress)
        {
            if (logToggleRect.Contains(lp)) return "log";
        }
        return "";
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        PointF lp = ToLogical(e.Location);
        mouse = lp;
        bool changed = false;
        int nb = HitButton(lp);
        string np = HitPart(lp);
        if (nb != hoverButton) { hoverButton = nb; changed = true; }
        if (np != hoverPart) { hoverPart = np; changed = true; }
        for (int i = 0; i < buttons.Count; i++) buttons[i].Hover = (i == hoverButton);
        bool hand = hoverButton >= 0 || np != "";
        Cursor = hand ? Cursors.Hand : Cursors.Default;
        if (changed) Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        hoverButton = -1;
        hoverPart = "";
        for (int i = 0; i < buttons.Count; i++) buttons[i].Hover = false;
        Cursor = Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        PointF lp = ToLogical(e.Location);
        if (InTitleBar(lp) && !closeRect.Contains(lp))
        {
            if (!(page == UnPage.Progress && running)) BeginDrag();
            return;
        }
        if (closeRect.Contains(lp))
        {
            if (!running) Close();
            return;
        }
        int bi = HitButton(lp);
        if (bi >= 0)
        {
            Action act = buttons[bi].OnClick;
            if (act != null) act();
            return;
        }
        if (page == UnPage.Confirm)
        {
            if (chkFilesRect.Contains(lp)) { optRemoveFiles = !optRemoveFiles; Invalidate(); return; }
            if (chkDataRect.Contains(lp)) { optRemoveData = !optRemoveData; Invalidate(); return; }
        }
        else if (page == UnPage.Progress)
        {
            if (logToggleRect.Contains(lp)) { showLog = !showLog; Invalidate(); return; }
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape && !running) { Close(); return; }
        base.OnKeyDown(e);
    }

    // ---------- paint ----------
    protected override void DrawAll(Graphics g)
    {
        DrawHeader(g);
        if (page == UnPage.Confirm) DrawConfirm(g);
        else if (page == UnPage.Progress) DrawProgress(g);
        else if (page == UnPage.Done) DrawDone(g);
        else if (page == UnPage.Error) DrawError(g);
        foreach (UiButton b in buttons) b.Draw(g);
    }

    void DrawHeader(Graphics g)
    {
        UiDraw.GaugeLogo(g, 34f, 22f, 6.6f, Ui.Icon, 1.6f);
        UiDraw.Text(g, "AsusFanGuard 卸载向导", 13f, true, Ui.TextDark, new RectangleF(48f, 10f, 360f, 24f), StringAlignment.Near, StringAlignment.Center);
        UiDraw.Text(g, "v" + SetupInfo.Version, 11f, false, Ui.TextGray, new RectangleF(LW - 132f, 10f, 78f, 24f), StringAlignment.Far, StringAlignment.Center);
        UiDraw.DrawClose(g, closeRect, hoverPart == "close");
    }

    void DrawPageTitle(Graphics g, string title, string sub)
    {
        UiDraw.Text(g, title, 21f, true, Ui.TextDark, new RectangleF(36f, 56f, 640f, 32f), StringAlignment.Near, StringAlignment.Center);
        UiDraw.Text(g, sub, 11.5f, false, Ui.TextGray, new RectangleF(36f, 88f, 648f, 22f), StringAlignment.Near, StringAlignment.Center);
    }

    void DrawConfirm(Graphics g)
    {
        string sub = installed.AnyDetected
            ? "将移除 AsusFanGuard，并把风扇交回 BIOS 自动控制。"
            : "未检测到已安装的 AsusFanGuard，仍可清理残留的计划任务与设置。";
        DrawPageTitle(g, "卸载 AsusFanGuard", sub);

        UiDraw.Card(g, new RectangleF(28f, 132f, 664f, 286f));
        UiDraw.Text(g, "将执行以下清理", 11.5f, true, Ui.TextMid, new RectangleF(52f, 146f, 300f, 20f), StringAlignment.Near, StringAlignment.Center);
        string[] fixedItems = new string[]
        {
            "停止并删除计划任务 AsusFanGuard（SYSTEM 守护进程）",
            "把风扇交回 BIOS 自动控制（FanGuard.exe --auto）",
            "清理 TempTray 开机自启与托盘图标设置"
        };
        for (int i = 0; i < fixedItems.Length; i++)
        {
            float y = 172f + i * 30f;
            UiDraw.CheckCircle(g, 66f, y + 11f, 8f, Ui.Green);
            UiDraw.Text(g, fixedItems[i], 12f, false, Ui.TextDark, new RectangleF(86f, y, 586f, 22f), StringAlignment.Near, StringAlignment.Center);
        }
        using (Pen p = new Pen(Ui.Divider, 1f)) g.DrawLine(p, 52f, 258f, 668f, 258f);

        // checkbox: delete program files
        bool hoverF = hoverPart == "chkfiles";
        UiDraw.DrawCheckBox(g, new RectangleF(56f, 268f, 18f, 18f), optRemoveFiles, hoverF);
        UiDraw.Text(g, "删除程序文件", 12f, true, Ui.TextDark, new RectangleF(86f, 262f, 400f, 22f), StringAlignment.Near, StringAlignment.Center);
        string dirText = string.IsNullOrEmpty(installed.Dir) ? installDir : installed.Dir;
        UiDraw.Text(g, dirText, 10.5f, false, Ui.TextGray, new RectangleF(86f, 282f, 560f, 18f), StringAlignment.Near, StringAlignment.Center);

        // checkbox: delete data/config
        bool hoverD = hoverPart == "chkdata";
        UiDraw.DrawCheckBox(g, new RectangleF(56f, 316f, 18f, 18f), optRemoveData, hoverD);
        UiDraw.Text(g, "删除运行数据与配置", 12f, true, Ui.TextDark, new RectangleF(86f, 310f, 400f, 22f), StringAlignment.Near, StringAlignment.Center);
        UiDraw.Text(g, AppPaths.DataDir + " · " + AppPaths.UserDataDir, 10.5f, false, Ui.TextGray, new RectangleF(86f, 330f, 560f, 18f), StringAlignment.Near, StringAlignment.Center);

        UiDraw.Text(g, "卸载需要管理员权限；程序文件与运行数据仅在勾选时删除。", 10.5f, false, Ui.TextGray, new RectangleF(52f, 372f, 610f, 30f), StringAlignment.Near, StringAlignment.Center);

        RectangleF info = new RectangleF(28f, 430f, 664f, 46f);
        if (installed.AnyDetected)
        {
            UiDraw.FillRound(g, info, 12f, Ui.GreenSoft);
            UiDraw.DrawRound(g, info, 12f, Ui.GreenSoftBorder, 1f);
            string t;
            if (installed.Installed)
                t = "检测到已安装的 AsusFanGuard" + (string.IsNullOrEmpty(installed.Version) ? "" : " v" + installed.Version) + "：" + installed.Dir;
            else
                t = "检测到旧版本安装位置：" + installed.LegacyDir + "（卸载时会一并清理旧目录残留）";
            UiDraw.Text(g, t, 11f, false, Ui.GreenDark, new RectangleF(46f, 430f, 628f, 46f), StringAlignment.Near, StringAlignment.Center);
        }
        else
        {
            UiDraw.Card(g, info);
            UiDraw.Text(g, "未检测到程序文件；仍会清理 AsusFanGuard 的计划任务、开机自启与托盘设置。", 11f, false, Ui.TextGray, new RectangleF(46f, 430f, 628f, 46f), StringAlignment.Near, StringAlignment.Center);
        }
    }

    void DrawProgress(Graphics g)
    {
        DrawPageTitle(g, "正在卸载", "正在停止服务、交回 BIOS 自动控制并清理文件…");
        UiDraw.Card(g, new RectangleF(28f, 122f, 664f, 226f));
        for (int i = 0; i < stages.Count; i++)
        {
            UnStageRow st = stages[i];
            float y = 138f + i * 30f;
            int state = st.State;
            float angle = spinAngle + i * 40f;
            UiDraw.StepIcon(g, 54f, y + 12f, 8f, state, angle);
            Color tc = state == 0 ? Ui.TextGray : (state == 4 ? Ui.RedDark : (state == 3 ? Ui.RedDark : Ui.TextDark));
            UiDraw.Text(g, st.Title, 12f, state == 1, tc, new RectangleF(76f, y + 2f, 270f, 20f), StringAlignment.Near, StringAlignment.Center);
            string detail = st.Detail;
            if (state == 1) detail = "进行中…";
            if (!string.IsNullOrEmpty(detail))
            {
                Color dc = state == 4 || state == 3 ? Ui.RedDark : Ui.TextGray;
                UiDraw.Text(g, detail, 10.5f, false, dc, new RectangleF(320f, y + 2f, 352f, 20f), StringAlignment.Far, StringAlignment.Center);
            }
        }
        UiDraw.Text(g, stageText, 11.5f, false, Ui.TextDark, new RectangleF(28f, 358f, 520f, 22f), StringAlignment.Near, StringAlignment.Center);
        string pct = ((int)Math.Round(progress * 100.0)).ToString(CultureInfo.InvariantCulture) + "%";
        UiDraw.Text(g, pct, 11.5f, true, Ui.GreenDark, new RectangleF(580f, 358f, 112f, 22f), StringAlignment.Far, StringAlignment.Center);
        RectangleF bar = new RectangleF(28f, 386f, 664f, 8f);
        UiDraw.FillRound(g, bar, 4f, Ui.Track);
        if (progress > 0.005)
        {
            int w = (int)Math.Round(bar.Width * progress);
            if (w < 8) w = 8;
            if (w > bar.Width) w = (int)bar.Width;
            UiDraw.FillRound(g, new RectangleF(bar.X, bar.Y, w, bar.Height), 4f, Ui.Green);
        }
        UiDraw.DrawChevron(g, 40f, 416f, 4f, !showLog, Ui.TextGray);
        UiDraw.Text(g, showLog ? "隐藏卸载日志" : "显示卸载日志", 11f, false, Ui.TextMid, new RectangleF(56f, 403f, 200f, 26f), StringAlignment.Near, StringAlignment.Center);
        UiDraw.Text(g, "日志：" + AppPaths.UninstallLog, 10f, false, Ui.TextGray, new RectangleF(280f, 403f, 412f, 26f), StringAlignment.Far, StringAlignment.Center);

        if (showLog)
        {
            UiDraw.Card(g, logCardRect);
            RectangleF clip = new RectangleF(logCardRect.X + 12f, logCardRect.Y + 8f, logCardRect.Width - 24f, logCardRect.Height - 16f);
            GraphicsState state = g.Save();
            g.SetClip(clip);
            int maxLines = Math.Max(1, (int)(clip.Height / 15f));
            int start = Math.Max(0, logLines.Count - maxLines);
            using (Font f = new Font("Consolas", 10.5f, FontStyle.Regular, GraphicsUnit.Pixel))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(96, 96, 94)))
            using (StringFormat sf = new StringFormat { FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
            {
                for (int i = start; i < logLines.Count; i++)
                {
                    float ly = clip.Y + (i - start) * 15f;
                    g.DrawString(logLines[i], f, b, new RectangleF(clip.X, ly, clip.Width, 15f), sf);
                }
            }
            g.Restore(state);
        }
    }

    void DrawDone(Graphics g)
    {
        DrawPageTitle(g, "卸载完成", "");
        UiDraw.CheckCircle(g, 360f, 116f, 28f, Ui.Green);
        UiDraw.Text(g, "卸载完成", 24f, true, Ui.TextDark, new RectangleF(28f, 152f, 664f, 38f), StringAlignment.Center, StringAlignment.Center);
        UiDraw.Text(g, "风扇已交回 BIOS 自动控制，计划任务与开机自启已移除", 12.5f, false, Ui.TextGray, new RectangleF(28f, 190f, 664f, 22f), StringAlignment.Center, StringAlignment.Center);

        UiDraw.Card(g, new RectangleF(28f, 228f, 664f, 222f));
        string[] labels = new string[] { "已清理", "程序文件", "运行数据", "提示" };
        string[] values = new string[] { doneTray, doneFiles, doneData, "若风扇状态仍异常，重启一次电脑即可完全复位。" };
        for (int i = 0; i < labels.Length; i++)
        {
            float y = 248f + i * 48f;
            if (i > 0) { using (Pen p = new Pen(Ui.Divider, 1f)) g.DrawLine(p, 52f, y - 8f, 668f, y - 8f); }
            UiDraw.Text(g, labels[i], 11.5f, false, Ui.TextGray, new RectangleF(52f, y, 70f, 34f), StringAlignment.Near, StringAlignment.Center);
            UiDraw.TextWrap(g, values[i], 12f, false, Ui.TextDark, new RectangleF(132f, y, 540f, 34f), StringAlignment.Near, StringAlignment.Center);
        }
    }

    void DrawError(Graphics g)
    {
        DrawPageTitle(g, "卸载出现问题", "");
        UiDraw.CrossCircle(g, 360f, 116f, 28f, Ui.Red);
        UiDraw.Text(g, "卸载未完成", 24f, true, Ui.TextDark, new RectangleF(28f, 152f, 664f, 38f), StringAlignment.Center, StringAlignment.Center);
        UiDraw.Text(g, "部分步骤未能完成，可以查看日志后重试", 12.5f, false, Ui.TextGray, new RectangleF(28f, 190f, 664f, 22f), StringAlignment.Center, StringAlignment.Center);

        RectangleF card = new RectangleF(28f, 224f, 664f, 152f);
        UiDraw.FillRound(g, card, 14f, Ui.RedSoft);
        UiDraw.DrawRound(g, card, 14f, Ui.RedSoftBorder, 1f);
        UiDraw.Text(g, "错误信息", 11.5f, true, Ui.RedDark, new RectangleF(52f, 236f, 300f, 22f), StringAlignment.Near, StringAlignment.Center);
        UiDraw.TextWrap(g, lastError, 12f, false, Ui.TextDark, new RectangleF(52f, 260f, 616f, 104f), StringAlignment.Near, StringAlignment.Near);

        UiDraw.Text(g, "日志文件：" + AppPaths.UninstallLog, 11f, false, Ui.TextGray, new RectangleF(52f, 392f, 616f, 22f), StringAlignment.Near, StringAlignment.Center);
        UiDraw.Text(g, "若问题持续，请把日志文件反馈到 GitHub Issues：github.com/Katrea03/AsusFanGuard/issues", 10.5f, false, Ui.TextGray, new RectangleF(52f, 418f, 616f, 22f), StringAlignment.Near, StringAlignment.Center);
    }

    // ---------- render self-test ----------
    public void RenderPreviews(string outDir)
    {
        Directory.CreateDirectory(outDir);
        SuppressCenter = true;
        StartPosition = FormStartPosition.Manual;
        Location = new Point(-3000, -3000);
        ShowInTaskbar = false;
        try { uint dpi = GetDpiForWindow(Handle); if (dpi >= 96) s = dpi / 96f; } catch { s = 1f; }
        ClientSize = new Size((int)Math.Ceiling(LW * s), (int)Math.Ceiling(LH * s));

        installed = new InstallState();
        installed.Installed = true;
        installed.Dir = AppPaths.InstallDir;
        installed.Version = SetupInfo.Version;
        installDir = AppPaths.InstallDir;
        page = UnPage.Confirm;
        LayoutButtons();
        SavePreview(Path.Combine(outDir, "uninstall-confirm.png"));

        page = UnPage.Progress;
        running = true;
        foreach (UnStageRow st in stages) { st.State = 0; st.Detail = ""; }
        string[] doneKeys = new string[] { "stop", "auto", "tray-clean" };
        foreach (string k in doneKeys)
        {
            int idx = FindStage(k);
            if (idx >= 0) { stages[idx].State = 2; stages[idx].Detail = "完成"; }
        }
        int ri = FindStage("remove-files");
        if (ri >= 0) { stages[ri].State = 1; stages[ri].Detail = "进行中…"; }
        progress = 0.58;
        stageText = "正在执行：删除程序文件";
        showLog = true;
        logLines.Clear();
        logLines.Add("[步骤] 停止守护任务与托盘程序");
        logLines.Add("[步骤] 把风扇交回 BIOS 自动控制");
        logLines.Add("        已恢复 BIOS 自动控制（--auto）");
        logLines.Add("[步骤] 清理开机自启与托盘图标设置");
        logLines.Add("[步骤] 删除程序文件");
        LayoutButtons();
        SavePreview(Path.Combine(outDir, "uninstall-progress.png"));
        running = false;
        showLog = false;

        page = UnPage.Done;
        doneTray = "计划任务、开机自启、托盘图标设置与后台进程已移除；风扇已交回 BIOS 自动控制";
        doneFiles = "已删除（" + AppPaths.InstallDir + "）";
        doneData = "已删除（ProgramData 与用户配置目录）";
        LayoutButtons();
        SavePreview(Path.Combine(outDir, "uninstall-done.png"));

        page = UnPage.Error;
        lastError = "删除程序文件失败：目录中的 Uninstall.exe 正在使用，请关闭后重试或重启电脑后再删除。";
        LayoutButtons();
        SavePreview(Path.Combine(outDir, "uninstall-error.png"));
    }

    void SavePreview(string path)
    {
        try
        {
            if (!Visible)
            {
                Show();
                Application.DoEvents();
                Thread.Sleep(60);
                Application.DoEvents();
            }
            using (Bitmap bmp = new Bitmap(Width, Height))
            {
                DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
                bmp.Save(path, ImageFormat.Png);
            }
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(path + ".error.txt", ex.ToString()); } catch { }
        }
    }
}

static class UninstallProgram
{
    [DllImport("user32.dll")]
    static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")]
    static extern bool SetProcessDPIAware();

    [STAThread]
    static int Main(string[] args)
    {
        try { if (!SetProcessDpiAwarenessContext(new IntPtr(-4))) SetProcessDPIAware(); }
        catch { try { SetProcessDPIAware(); } catch { } }

        if (args != null && args.Length >= 2 && args[0] == "--render")
        {
            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                UninstallForm f = new UninstallForm(false);
                f.RenderPreviews(args[1]);
                f.Close();
                return 0;
            }
            catch (Exception ex)
            {
                try { File.WriteAllText(Path.Combine(args[1], "uninstall-render-error.txt"), ex.ToString()); } catch { }
                return 1;
            }
        }

        bool tempCopy = false;
        string argInstallDir = "";
        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--tempcopy", StringComparison.OrdinalIgnoreCase)) tempCopy = true;
            else if (string.Equals(args[i], "-InstallDir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) { argInstallDir = args[i + 1]; i++; }
            else if (args[i].StartsWith("--install-dir=", StringComparison.OrdinalIgnoreCase)) argInstallDir = args[i].Substring("--install-dir=".Length);
        }

        string exePath = Application.ExecutablePath;
        string exeDir = Path.GetDirectoryName(exePath);
        // 只有 exe 确实位于“已登记的安装目录”（默认 Program Files 或计划任务 / 自启指向的旧安装目录）时才复制到临时目录；
        // 不能仅凭旁边有 FanGuard.exe 判断，否则在解压包 / bin 目录里运行 Uninstall.exe 会误删整个发布目录。
        InstallState selfState = ProcUtil.DetectInstall();
        string actualInstallDir = selfState.Installed ? AppPaths.InstallDir : (selfState.Legacy ? selfState.LegacyDir : "");
        bool exeInsideInstall = !string.IsNullOrEmpty(actualInstallDir) && AppPaths.SamePath(exeDir, actualInstallDir);

        if (!tempCopy && exeInsideInstall)
        {
            // 卸载程序自身位于待删除目录：复制到临时目录运行，避免文件占用导致目录删不干净。
            try
            {
                string tempDir = Path.Combine(Path.GetTempPath(), "AsusFanGuard_Uninstall_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempDir);
                string tempExe = Path.Combine(tempDir, "Uninstall.exe");
                File.Copy(exePath, tempExe, true);
                string srcScript = Path.Combine(exeDir, "uninstall.ps1");
                if (!File.Exists(srcScript)) srcScript = AppPaths.Script("uninstall.ps1");
                if (File.Exists(srcScript)) File.Copy(srcScript, Path.Combine(tempDir, "uninstall.ps1"), true);
                StringBuilder a = new StringBuilder();
                a.Append("--tempcopy -InstallDir ");
                a.Append(ScriptRunner.QuoteArg(exeDir));
                ProcessStartInfo psi = new ProcessStartInfo(tempExe, a.ToString());
                psi.UseShellExecute = false;
                psi.WorkingDirectory = tempDir;
                Process.Start(psi);
                return 0;
            }
            catch
            {
                // 复制失败则直接在本进程运行（可能无法删除自身目录，脚本会给出提示）
            }
        }

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        UninstallForm form = new UninstallForm(true);
        if (!string.IsNullOrEmpty(argInstallDir))
        {
            // 通过公开字段以外的入口统一处理：构造后覆盖
            form.SetInstallDir(argInstallDir);
        }
        Application.Run(form);

        if (tempCopy)
        {
            ScheduleTempCleanup(Path.GetDirectoryName(exePath));
        }
        return 0;
    }

    static void ScheduleTempCleanup(string dir)
    {
        try
        {
            if (string.IsNullOrEmpty(dir) || !dir.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase)) return;
            string cmdArgs = "/c ping -n 3 127.0.0.1 >nul & rmdir /s /q \"" + dir + "\"";
            ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", cmdArgs);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.WindowStyle = ProcessWindowStyle.Hidden;
            psi.WorkingDirectory = Path.GetTempPath();
            Process.Start(psi);
        }
        catch { }
    }
}
