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

[assembly: System.Reflection.AssemblyTitle("AsusFanGuard Setup")]
[assembly: System.Reflection.AssemblyProduct("AsusFanGuard")]
[assembly: System.Reflection.AssemblyVersion("1.2.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.2.0.0")]

enum SetupPage
{
    Welcome,
    Check,
    Options,
    Progress,
    Done,
    Error
}

class CheckItem
{
    public string Key;
    public string Title;
    public string Detail;
    public int State; // 0 pending 1 running 2 ok 3 warn 4 fail
    public CheckItem(string key, string title) { Key = key; Title = title; Detail = ""; State = 0; }
}

class StageRow
{
    public string Key;
    public string Title;
    public string Detail;
    public int State; // 0 pending 1 running 2 ok 3 warn 4 fail
    public StageRow(string key, string title) { Key = key; Title = title; Detail = ""; State = 0; }
}

class SetupForm : CardForm
{
    SetupPage page = SetupPage.Welcome;
    InstallState installed = new InstallState();
    readonly List<CheckItem> checks = new List<CheckItem>();
    readonly List<StageRow> stages = new List<StageRow>();
    bool checksDone = false;
    bool checksOk = false;
    bool checking = false;
    string checkHint = "";
    ScriptRunner checkRunner;
    readonly Dictionary<string, string> probe = new Dictionary<string, string>();

    // options
    string installDir = "";
    int lowPercent = 10;
    int panelStyle = 0; // 0 ring 1 ticks
    bool optStartup = true;
    bool optLaunch = true;
    bool optRestart = true;
    bool advOpen = false;
    int cpuHigh = 80, gpuHigh = 80, cpuResume = 60, gpuResume = 55;

    // progress / result
    bool running = false;
    double progress = 0;
    string stageText = "";
    bool showLog = false;
    readonly List<string> logLines = new List<string>();
    ScriptRunner installRunner;
    string lastError = "";
    string statusSummary = "";
    string summaryInstall = "", summaryData = "", summaryConfig = "", summaryLog = "", summaryTrayConfig = "";
    readonly Dictionary<string, string> statusFields = new Dictionary<string, string>();
    readonly Dictionary<string, string> pathFields = new Dictionary<string, string>();

    // UI regions
    readonly List<UiButton> buttons = new List<UiButton>();
    int hoverButton = -1;
    string hoverPart = "";
    RectangleF closeRect = new RectangleF(720f - 42f, 7f, 32f, 32f);
    RectangleF sliderRect;
    RectangleF segRect;
    readonly RectangleF[] toggleRects = new RectangleF[3];
    RectangleF advancedHeaderRect;
    RectangleF logToggleRect;
    RectangleF logCardRect;
    bool draggingSlider = false;
    readonly System.Windows.Forms.Timer animTimer;
    float spinAngle = 0;

    static readonly string[][] StageDefs = new string[][]
    {
        new string[] { "env", "环境检测（驱动 / DLL / SYSTEM 探测）" },
        new string[] { "stop-old", "停止旧版本服务并记录旧位置" },
        new string[] { "install-files", "复制程序文件到安全目录" },
        new string[] { "config", "写入配置文件" },
        new string[] { "acl", "收紧目录权限（普通用户只读）" },
        new string[] { "task", "注册 SYSTEM 守护任务" },
        new string[] { "wait-status", "启动守护并等待运行状态" },
        new string[] { "tray", "配置开机自启并启动托盘" },
        new string[] { "tray-promote", "设置任务栏图标常驻" },
        new string[] { "cleanup", "清理旧版本残留" },
        new string[] { "result", "完成安装" }
    };

    public SetupForm(bool detect)
        : base(720f, 700f)
    {
        Text = "AsusFanGuard 安装向导";
        if (detect) installed = ProcUtil.DetectInstall();
        installDir = AppPaths.InstallDir;
        foreach (string[] def in StageDefs) stages.Add(new StageRow(def[0], def[1]));
        checks.Add(new CheckItem("admin", "管理员权限"));
        checks.Add(new CheckItem("arch", "64 位 Windows / .NET"));
        checks.Add(new CheckItem("driver", "ASUS System Control Interface"));
        checks.Add(new CheckItem("dll", "AsusWinIO64.dll"));
        checks.Add(new CheckItem("probe", "SYSTEM 只读探测"));
        animTimer = new System.Windows.Forms.Timer();
        animTimer.Interval = 50;
        animTimer.Tick += delegate
        {
            spinAngle += 24f;
            if (spinAngle > 360f) spinAngle -= 360f;
            if (checking || running) Invalidate();
        };
        LayoutButtons();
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
        try { if (checkRunner != null) checkRunner.Kill(); } catch { }
        base.OnFormClosing(e);
    }

    void GotoPage(SetupPage p)
    {
        page = p;
        hoverButton = -1;
        hoverPart = "";
        LayoutButtons();
        UpdateAnimTimer();
        Invalidate();
    }

    void UpdateAnimTimer()
    {
        if (checking || running) { if (!animTimer.Enabled) animTimer.Start(); }
        else { if (animTimer.Enabled) animTimer.Stop(); }
    }

    // ---------- button layout ----------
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

    UiButton AddSmall(string text, float x, float y, float w, float h, Action act)
    {
        UiButton b = new UiButton(text, UiButtonKind.Secondary, act);
        b.Rect = new RectangleF(x, y, w, h);
        b.FontPx = 11f;
        b.Height = h;
        b.FixedWidth = w;
        b.Radius = 7f;
        buttons.Add(b);
        return b;
    }

    UiButton AddStepper(string text, float x, float y, Action act)
    {
        UiButton b = new UiButton(text, UiButtonKind.Secondary, act);
        b.Rect = new RectangleF(x, y, 24f, 24f);
        b.FontPx = 13f;
        b.Bold = true;
        b.ReserveBold = true;
        b.Height = 24f;
        b.FixedWidth = 24f;
        b.Radius = 6f;
        buttons.Add(b);
        return b;
    }

    void LayoutButtons()
    {
        buttons.Clear();
        sliderRect = new RectangleF(146f, 216f, 484f, 34f);
        segRect = new RectangleF(466f, 297f, 204f, 30f);
        toggleRects[0] = new RectangleF(634f, 351f, 38f, 20f);
        toggleRects[1] = new RectangleF(634f, 385f, 38f, 20f);
        toggleRects[2] = new RectangleF(634f, 419f, 38f, 20f);
        advancedHeaderRect = new RectangleF(28f, 466f, 664f, 38f);
        logToggleRect = new RectangleF(28f, 476f, 664f, 28f);
        logCardRect = new RectangleF(28f, 508f, 664f, 126f);
        float by = 650f;
        float bh = 34f;
        float right = LW - 28f;
        float left = 28f;

        if (page == SetupPage.Welcome)
        {
            AddLeft("退出", UiButtonKind.Secondary, delegate { Close(); }, ref left, by, bh);
            if (installed.AnyDetected)
            {
                AddRight("重新安装 / 修复", UiButtonKind.Primary, delegate { GotoCheck(); }, ref right, by, bh);
                AddRight("卸载", UiButtonKind.Secondary, delegate { LaunchUninstall(); }, ref right, by, bh);
            }
            else
            {
                AddRight("开始安装", UiButtonKind.Primary, delegate { GotoCheck(); }, ref right, by, bh);
            }
        }
        else if (page == SetupPage.Check)
        {
            AddLeft("退出", UiButtonKind.Secondary, delegate { Close(); }, ref left, by, bh);
            UiButton next = AddRight("下一步", UiButtonKind.Primary, delegate { GotoOptions(); }, ref right, by, bh);
            next.Enabled = checksDone && checksOk;
            UiButton retry = AddRight("重新检测", UiButtonKind.Secondary, delegate { BeginChecks(); }, ref right, by, bh);
            retry.Visible = !checking;
            retry.Enabled = !checking;
        }
        else if (page == SetupPage.Options)
        {
            AddLeft("上一步", UiButtonKind.Secondary, delegate { GotoPage(SetupPage.Check); }, ref left, by, bh);
            AddRight("开始安装", UiButtonKind.Primary, delegate { BeginInstall(); }, ref right, by, bh);
            AddSmall("更改…", 604f, 130f, 68f, 28f, delegate { PickInstallDir(); });
            if (advOpen)
            {
                float[] rows = new float[] { 524f, 562f };
                AddStepper("−", 246f, rows[0], delegate { cpuHigh = Math.Max(60, cpuHigh - 1); Invalidate(); });
                AddStepper("+", 320f, rows[0], delegate { cpuHigh = Math.Min(110, cpuHigh + 1); Invalidate(); });
                AddStepper("−", 572f, rows[0], delegate { gpuHigh = Math.Max(60, gpuHigh - 1); Invalidate(); });
                AddStepper("+", 646f, rows[0], delegate { gpuHigh = Math.Min(110, gpuHigh + 1); Invalidate(); });
                AddStepper("−", 246f, rows[1], delegate { cpuResume = Math.Max(40, cpuResume - 1); Invalidate(); });
                AddStepper("+", 320f, rows[1], delegate { cpuResume = Math.Min(105, cpuResume + 1); Invalidate(); });
                AddStepper("−", 572f, rows[1], delegate { gpuResume = Math.Max(40, gpuResume - 1); Invalidate(); });
                AddStepper("+", 646f, rows[1], delegate { gpuResume = Math.Min(105, gpuResume + 1); Invalidate(); });
            }
        }
        else if (page == SetupPage.Progress)
        {
            // no buttons while installing
        }
        else if (page == SetupPage.Done)
        {
            AddLeft("打开安装目录", UiButtonKind.Secondary, delegate { ProcUtil.OpenFolder(string.IsNullOrEmpty(summaryInstall) ? installDir : summaryInstall); }, ref left, by, bh);
            AddLeft("打开温度面板", UiButtonKind.Secondary, delegate { OpenTrayPanel(); }, ref left, by, bh);
            AddRight("完成", UiButtonKind.Primary, delegate { Close(); }, ref right, by, bh);
        }
        else if (page == SetupPage.Error)
        {
            AddLeft("退出", UiButtonKind.Secondary, delegate { Close(); }, ref left, by, bh);
            AddLeft("打开日志", UiButtonKind.Secondary, delegate { ProcUtil.OpenFile(AppPaths.SetupLog); }, ref left, by, bh);
            AddRight("重试", UiButtonKind.Primary, delegate { BeginInstall(); }, ref right, by, bh);
            AddRight("返回选项", UiButtonKind.Secondary, delegate { GotoPage(SetupPage.Options); }, ref right, by, bh);
        }
    }

    void LaunchUninstall()
    {
        string un = "";
        string[] cands = new string[]
        {
            Path.Combine(AppPaths.InstallDir, "Uninstall.exe"),
            Path.Combine(installed.Dir ?? "", "Uninstall.exe"),
            Path.Combine(installed.LegacyDir ?? "", "Uninstall.exe"),
            Path.Combine(AppPaths.AppDir, "Uninstall.exe")
        };
        foreach (string c in cands)
        {
            if (!string.IsNullOrEmpty(c) && File.Exists(c)) { un = c; break; }
        }
        if (!string.IsNullOrEmpty(un))
        {
            try
            {
                Process.Start(new ProcessStartInfo(un) { UseShellExecute = true });
                Close();
                return;
            }
            catch { }
        }
        MessageBox.Show(this, "未找到 Uninstall.exe。\n请使用安装包中的 Uninstall.exe 或 scripts\\uninstall.ps1 卸载。", "AsusFanGuard", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    void PickInstallDir()
    {
        using (FolderBrowserDialog dlg = new FolderBrowserDialog())
        {
            dlg.Description = "选择 AsusFanGuard 程序安装目录";
            dlg.ShowNewFolderButton = true;
            try
            {
                if (Directory.Exists(installDir)) dlg.SelectedPath = installDir;
                else
                {
                    string parent = Path.GetDirectoryName(installDir);
                    if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent)) dlg.SelectedPath = parent;
                }
            }
            catch { }
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                string picked = dlg.SelectedPath;
                if (!AppPaths.SamePath(picked, "AsusFanGuard"))
                {
                    string leaf = Path.GetFileName(picked.TrimEnd('\\'));
                    if (!string.Equals(leaf, "AsusFanGuard", StringComparison.OrdinalIgnoreCase))
                        picked = Path.Combine(picked, "AsusFanGuard");
                }
                installDir = picked;
                pathFields["install"] = installDir;
                Invalidate();
            }
        }
    }

    void OpenTrayPanel()
    {
        if (!ProcUtil.SignalTrayPanel())
        {
            MessageBox.Show(this, "未检测到正在运行的托盘面板。\n请确认任务栏右下角已有温度图标（C48 / G39），或重新登录后再试。", "AsusFanGuard", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    // ---------- environment check ----------
    void GotoCheck()
    {
        page = SetupPage.Check;
        BeginChecks();
    }

    void BeginChecks()
    {
        foreach (CheckItem c in checks) { c.State = 0; c.Detail = ""; c.Title = DefaultCheckTitle(c.Key); }
        checksDone = false;
        checksOk = false;
        checking = true;
        checkHint = "";
        probe.Clear();
        progress = 0;
        page = SetupPage.Check;
        hoveringReset();
        LayoutButtons();
        UpdateAnimTimer();
        Invalidate();

        string script = AppPaths.Script("install.ps1");
        if (!File.Exists(script))
        {
            FinishCheckWithError("缺少 install.ps1，请重新解压完整安装包");
            return;
        }
        checkRunner = new ScriptRunner();
        checkRunner.Line += delegate(string line)
        {
            string copy = line;
            try { if (IsHandleCreated) BeginInvoke(new Action(delegate { HandleCheckLine(copy); })); } catch { }
        };
        checkRunner.Exited += delegate(int code)
        {
            try { if (IsHandleCreated) BeginInvoke(new Action(delegate { HandleCheckExit(code); })); } catch { }
        };
        try
        {
            checkRunner.Start(script, new string[] { "-CheckOnly" }, AppPaths.CheckLog);
        }
        catch (Exception ex)
        {
            FinishCheckWithError("无法启动环境检测：" + ex.Message);
        }
    }

    string DefaultCheckTitle(string key)
    {
        if (key == "admin") return "管理员权限";
        if (key == "arch") return "64 位 Windows / .NET";
        if (key == "driver") return "ASUS System Control Interface";
        if (key == "dll") return "AsusWinIO64.dll";
        if (key == "probe") return "SYSTEM 只读探测";
        return key;
    }

    void FinishCheckWithError(string msg)
    {
        checking = false;
        checksDone = true;
        checksOk = false;
        checkHint = msg;
        CheckItem probeItem = FindCheck("probe");
        if (probeItem != null && probeItem.State != 4) { probeItem.State = 4; probeItem.Detail = msg; }
        UpdateAnimTimer();
        LayoutButtons();
        Invalidate();
    }

    CheckItem FindCheck(string key)
    {
        foreach (CheckItem c in checks) if (c.Key == key) return c;
        return null;
    }

    void HandleCheckLine(string raw)
    {
        if (raw == null) return;
        if (!raw.StartsWith("[FG] ", StringComparison.Ordinal)) return;
        string marker = raw.Substring(5);
        string[] p = marker.Split(new char[] { '|' });
        if (p.Length == 0) return;
        if (p[0] == "check" && p.Length >= 5)
        {
            CheckItem c = FindCheck(p[1]);
            if (c == null) return;
            string st = p[2];
            c.Title = p[3];
            c.Detail = p[4];
            if (st == "ok") c.State = 2;
            else if (st == "warn") c.State = 3;
            else if (st == "fail") c.State = 4;
            if (st == "fail") checkHint = c.Title + "：" + c.Detail;
            Invalidate();
        }
        else if (p[0] == "probe" && p.Length >= 2)
        {
            probe.Clear();
            for (int i = 1; i < p.Length; i++)
            {
                int eq = p[i].IndexOf('=');
                if (eq > 0) probe[p[i].Substring(0, eq)] = p[i].Substring(eq + 1);
            }
            Invalidate();
        }
        else if (p[0] == "error" && p.Length >= 2)
        {
            checkHint = p[1];
        }
    }

    void HandleCheckExit(int code)
    {
        checking = false;
        checksDone = true;
        bool anyFail = false;
        foreach (CheckItem c in checks)
        {
            if (c.State == 0 || c.State == 1) { c.State = 4; if (string.IsNullOrEmpty(c.Detail)) c.Detail = "检测未完成（脚本提前退出）"; }
            if (c.State == 4) anyFail = true;
        }
        if (code != 0 && !anyFail)
        {
            checkHint = string.IsNullOrEmpty(checkHint) ? ("环境检测脚本异常退出（代码 " + code + "）") : checkHint;
            CheckItem probeItem = FindCheck("probe");
            if (probeItem != null) { probeItem.State = 4; probeItem.Detail = checkHint; }
            anyFail = true;
        }
        if (anyFail && string.IsNullOrEmpty(checkHint))
        {
            CheckItem probeItem = FindCheck("probe");
            if (probeItem != null) checkHint = probeItem.Title + "：" + probeItem.Detail;
        }
        checksOk = !anyFail;
        UpdateAnimTimer();
        LayoutButtons();
        Invalidate();
    }

    // ---------- options ----------
    void GotoOptions()
    {
        page = SetupPage.Options;
        advOpen = false;
        hoveringReset();
        LayoutButtons();
        UpdateAnimTimer();
        Invalidate();
    }

    // ---------- install ----------
    void BeginInstall()
    {
        if (running) return;
        if (cpuHigh < 60) cpuHigh = 60;
        if (gpuHigh < 60) gpuHigh = 60;
        if (cpuHigh > 110) cpuHigh = 110;
        if (gpuHigh > 110) gpuHigh = 110;
        if (cpuResume > cpuHigh - 3) cpuResume = cpuHigh - 3;
        if (gpuResume > gpuHigh - 3) gpuResume = gpuHigh - 3;
        if (cpuResume < 30) cpuResume = 30;
        if (gpuResume < 30) gpuResume = 30;

        foreach (StageRow st in stages) { st.State = 0; st.Detail = ""; }
        logLines.Clear();
        statusFields.Clear();
        pathFields.Clear();
        statusFields["install"] = installDir;
        pathFields["install"] = installDir;
        pathFields["data"] = AppPaths.DataDir;
        pathFields["config"] = Path.Combine(AppPaths.DataDir, "fanguard.ini");
        pathFields["log"] = Path.Combine(AppPaths.DataDir, "fangard.log");
        pathFields["trayconfig"] = Path.Combine(AppPaths.UserDataDir, "temptray.ini");
        progress = 0;
        stageText = "正在启动安装程序…";
        lastError = "";
        summaryInstall = summaryData = summaryConfig = summaryLog = summaryTrayConfig = "";
        statusSummary = "";
        showLog = false;
        running = true;
        page = SetupPage.Progress;
        hoveringReset();
        LayoutButtons();
        UpdateAnimTimer();
        Invalidate();

        string script = AppPaths.Script("install.ps1");
        if (!File.Exists(script))
        {
            FinishInstallWithError("缺少 install.ps1，请重新解压完整安装包");
            return;
        }
        List<string> a = new List<string>();
        a.Add("-InstallDir"); a.Add(installDir);
        a.Add("-LowPercent"); a.Add(lowPercent.ToString(CultureInfo.InvariantCulture));
        a.Add("-Style"); a.Add(panelStyle == 1 ? "ticks" : "ring");
        a.Add("-CpuHighC"); a.Add(cpuHigh.ToString(CultureInfo.InvariantCulture));
        a.Add("-GpuHighC"); a.Add(gpuHigh.ToString(CultureInfo.InvariantCulture));
        a.Add("-CpuResumeC"); a.Add(cpuResume.ToString(CultureInfo.InvariantCulture));
        a.Add("-GpuResumeC"); a.Add(gpuResume.ToString(CultureInfo.InvariantCulture));
        a.Add("-ResumePolls"); a.Add("3");
        if (!optStartup) a.Add("-NoStartup");
        if (!optLaunch) a.Add("-NoLaunch");
        if (optRestart && optLaunch) a.Add("-RestartExplorer");

        installRunner = new ScriptRunner();
        installRunner.Line += delegate(string line)
        {
            string copy = line;
            try { if (IsHandleCreated) BeginInvoke(new Action(delegate { HandleInstallLine(copy); })); } catch { }
        };
        installRunner.Exited += delegate(int code)
        {
            try { if (IsHandleCreated) BeginInvoke(new Action(delegate { HandleInstallExit(code); })); } catch { }
        };
        try
        {
            installRunner.Start(script, a.ToArray(), AppPaths.SetupLog);
        }
        catch (Exception ex)
        {
            FinishInstallWithError("无法启动安装程序：" + ex.Message);
        }
    }

    int FindStageIndex(string key)
    {
        for (int i = 0; i < stages.Count; i++) if (stages[i].Key == key) return i;
        return -1;
    }

    void HandleInstallLine(string raw)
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
                int idx = FindStageIndex(key);
                if (idx >= 0)
                {
                    StageRow row = stages[idx];
                    row.Detail = msg;
                    if (st == "start") { row.State = 1; stageText = "正在执行：" + row.Title; }
                    else if (st == "ok") { row.State = 2; stageText = row.Title + " 完成"; }
                    else if (st == "warn") { row.State = 3; stageText = row.Title + "：" + msg; }
                    else if (st == "fail") { row.State = 4; stageText = row.Title + " 失败"; if (!string.IsNullOrEmpty(msg)) lastError = msg; }
                }
                if (key == "result" && st == "ok") progress = 1.0;
                UpdateProgress();
            }
            else if (p[0] == "status" && p.Length >= 2)
            {
                statusFields.Clear();
                for (int i = 1; i < p.Length; i++)
                {
                    int eq = p[i].IndexOf('=');
                    if (eq > 0) statusFields[p[i].Substring(0, eq)] = p[i].Substring(eq + 1);
                }
            }
            else if (p[0] == "paths" && p.Length >= 2)
            {
                pathFields.Clear();
                for (int i = 1; i < p.Length; i++)
                {
                    int eq = p[i].IndexOf('=');
                    if (eq > 0) pathFields[p[i].Substring(0, eq)] = p[i].Substring(eq + 1);
                }
            }
            else if (p[0] == "error")
            {
                string msg = p.Length >= 2 ? p[1] : "";
                if (p.Length > 2)
                {
                    StringBuilder sb = new StringBuilder(msg);
                    for (int i = 2; i < p.Length; i++) sb.Append('|').Append(p[i]);
                    msg = sb.ToString();
                }
                if (!string.IsNullOrEmpty(msg)) lastError = msg;
            }
            Invalidate();
            return;
        }
        if (raw.Length == 0) return;
        logLines.Add(raw);
        if (logLines.Count > 600) logLines.RemoveAt(0);
        if (showLog) Invalidate();
    }

    void UpdateProgress()
    {
        double done = 0;
        foreach (StageRow st in stages)
        {
            if (st.State == 2 || st.State == 3 || st.State == 4) done += 1.0;
            else if (st.State == 1) done += 0.5;
        }
        double p = done / Math.Max(1, stages.Count);
        if (p > 0.99 && progress < 1.0) p = Math.Min(p, 0.99);
        progress = Math.Max(progress, p);
        if (progress > 1.0) progress = 1.0;
    }

    void FinishInstallWithError(string msg)
    {
        running = false;
        lastError = msg;
        UpdateAnimTimer();
        page = SetupPage.Error;
        LayoutButtons();
        Invalidate();
    }

    void HandleInstallExit(int code)
    {
        running = false;
        UpdateAnimTimer();
        if (code == 0 && string.IsNullOrEmpty(lastError))
        {
            foreach (StageRow st in stages) { if (st.State == 0 || st.State == 1) st.State = 2; }
            progress = 1.0;
            BuildSummary();
            page = SetupPage.Done;
            LayoutButtons();
            Invalidate();
            return;
        }
        if (string.IsNullOrEmpty(lastError))
        {
            foreach (StageRow st in stages) { if (st.State == 4 && !string.IsNullOrEmpty(st.Detail)) { lastError = st.Detail; break; } }
        }
        if (string.IsNullOrEmpty(lastError)) lastError = "安装脚本异常退出（退出代码 " + code + "）";
        page = SetupPage.Error;
        LayoutButtons();
        Invalidate();
    }

    void BuildSummary()
    {
        summaryInstall = PathOf("install", installDir);
        summaryData = PathOf("data", AppPaths.DataDir);
        summaryConfig = PathOf("config", Path.Combine(AppPaths.DataDir, "fanguard.ini"));
        summaryLog = PathOf("log", Path.Combine(AppPaths.DataDir, "fangard.log"));
        summaryTrayConfig = PathOf("trayconfig", Path.Combine(AppPaths.UserDataDir, "temptray.ini"));

        string mode = Field("mode", "low");
        string pct = Field("pct", "0");
        string cpu = Field("cpu", "-1");
        string gpu = Field("gpu", "-1");
        string fans = Field("fans", "");
        string lowPct = Field("lowPct", lowPercent.ToString(CultureInfo.InvariantCulture));
        string cpuHighTxt = Field("cpuHigh", cpuHigh.ToString(CultureInfo.InvariantCulture));
        string gpuHighTxt = Field("gpuHigh", gpuHigh.ToString(CultureInfo.InvariantCulture));
        string modeText = mode == "low" ? ("手动 " + (string.IsNullOrEmpty(pct) || pct == "0" ? lowPct : pct) + "%") : "BIOS 自动";
        string gpuText = gpu == "-1" || string.IsNullOrEmpty(gpu) ? "--" : (gpu + "°C");
        string fansText = string.IsNullOrEmpty(fans) ? "--" : fans.Replace(",", "/");
        statusSummary = modeText + " · CPU " + cpu + "°C · GPU " + gpuText + " · 风扇 " + fansText + " RPM";
        if (!string.IsNullOrEmpty(cpuHighTxt)) statusSummary += " · 保护上限 " + cpuHighTxt + "/" + gpuHighTxt + "°C";

        if (optLaunch)
        {
            if (optStartup) summaryTrayConfig = "已启动并设置开机自启（任务栏右下角两行温度图标）";
            else summaryTrayConfig = "已启动（未设置开机自启）";
        }
        else
        {
            if (optStartup) summaryTrayConfig = "未启动（已设置开机自启，下次登录自动显示）";
            else summaryTrayConfig = "未启动（未设置开机自启）";
        }
    }

    string Field(string key, string def)
    {
        string v;
        if (statusFields.TryGetValue(key, out v) && v != null) return v;
        return def;
    }

    string PathOf(string key, string def)
    {
        string v;
        if (pathFields.TryGetValue(key, out v) && !string.IsNullOrEmpty(v)) return v;
        return def;
    }

    // ---------- mouse ----------
    void hoveringReset()
    {
        hoverButton = -1;
        hoverPart = "";
        foreach (UiButton b in buttons) { b.Hover = false; }
    }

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
        if (page == SetupPage.Options)
        {
            if (sliderRect.Contains(lp)) return "slider";
            if (segRect.Contains(lp))
            {
                float mid = segRect.X + segRect.Width / 2f;
                return lp.X < mid ? "seg0" : "seg1";
            }
            for (int i = 0; i < 3; i++)
            {
                if (toggleRects[i].Width > 0f && RectangleF.Inflate(toggleRects[i], 6f, 8f).Contains(lp)) return "toggle" + i;
            }
            if (advancedHeaderRect.Contains(lp)) return "advanced";
        }
        else if (page == SetupPage.Progress)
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
        if (draggingSlider && page == SetupPage.Options)
        {
            lowPercent = ClampInt(UiDraw.SliderValueAt(sliderRect, lp.X, 10, 40), 10, 40);
            Invalidate();
            return;
        }
        bool changed = false;
        int nb = HitButton(lp);
        string np = HitPart(lp);
        if (nb != hoverButton) { hoverButton = nb; changed = true; }
        if (np != hoverPart) { hoverPart = np; changed = true; }
        for (int i = 0; i < buttons.Count; i++) buttons[i].Hover = (i == hoverButton);
        bool hand = hoverButton >= 0 || hoverPart == "close" || hoverPart == "slider" || hoverPart == "seg0" || hoverPart == "seg1" || hoverPart == "advanced" || hoverPart == "log" || hoverPart.StartsWith("toggle");
        Cursor = hand ? Cursors.Hand : Cursors.Default;
        if (changed) Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (draggingSlider) return;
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
        mouse = lp;
        if (InTitleBar(lp) && !closeRect.Contains(lp))
        {
            if (!(page == SetupPage.Progress && running)) BeginDrag();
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
        if (page == SetupPage.Options)
        {
            if (sliderRect.Contains(lp))
            {
                draggingSlider = true;
                lowPercent = ClampInt(UiDraw.SliderValueAt(sliderRect, lp.X, 10, 40), 10, 40);
                Invalidate();
                return;
            }
            if (segRect.Contains(lp))
            {
                float mid = segRect.X + segRect.Width / 2f;
                panelStyle = lp.X < mid ? 0 : 1;
                Invalidate();
                return;
            }
            for (int i = 0; i < 3; i++)
            {
                if (toggleRects[i].Width > 0f && RectangleF.Inflate(toggleRects[i], 6f, 8f).Contains(lp))
                {
                    if (i == 0) optStartup = !optStartup;
                    else if (i == 1) optLaunch = !optLaunch;
                    else if (i == 2 && optLaunch) optRestart = !optRestart;
                    Invalidate();
                    return;
                }
            }
            if (advancedHeaderRect.Contains(lp))
            {
                advOpen = !advOpen;
                LayoutButtons();
                Invalidate();
                return;
            }
        }
        else if (page == SetupPage.Progress)
        {
            if (logToggleRect.Contains(lp))
            {
                showLog = !showLog;
                Invalidate();
                return;
            }
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (draggingSlider)
        {
            draggingSlider = false;
            Invalidate();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape)
        {
            if (!running && page != SetupPage.Check) { Close(); return; }
        }
        base.OnKeyDown(e);
    }

    static int ClampInt(int v, int lo, int hi)
    {
        return v < lo ? lo : (v > hi ? hi : v);
    }

    // ---------- paint ----------
    protected override void DrawAll(Graphics g)
    {
        DrawHeader(g);
        if (page == SetupPage.Welcome) DrawWelcome(g);
        else if (page == SetupPage.Check) DrawCheck(g);
        else if (page == SetupPage.Options) DrawOptions(g);
        else if (page == SetupPage.Progress) DrawProgress(g);
        else if (page == SetupPage.Done) DrawDone(g);
        else if (page == SetupPage.Error) DrawError(g);
        foreach (UiButton b in buttons) b.Draw(g);
    }

    void DrawHeader(Graphics g)
    {
        UiDraw.GaugeLogo(g, 34f, 22f, 6.6f, Ui.Icon, 1.6f);
        UiDraw.Text(g, "AsusFanGuard 安装向导", 13f, true, Ui.TextDark, new RectangleF(48f, 10f, 360f, 24f), StringAlignment.Near, StringAlignment.Center);
        if (page != SetupPage.Welcome)
        {
            UiDraw.Text(g, "v" + SetupInfo.Version, 11f, false, Ui.TextGray, new RectangleF(LW - 132f, 10f, 78f, 24f), StringAlignment.Far, StringAlignment.Center);
            UiDraw.DrawClose(g, closeRect, hoverPart == "close");
        }
        else
        {
            UiDraw.DrawClose(g, closeRect, hoverPart == "close");
        }
    }

    void DrawPageTitle(Graphics g, string title, string sub)
    {
        UiDraw.Text(g, title, 21f, true, Ui.TextDark, new RectangleF(36f, 56f, 640f, 32f), StringAlignment.Near, StringAlignment.Center);
        UiDraw.Text(g, sub, 11.5f, false, Ui.TextGray, new RectangleF(36f, 88f, 648f, 22f), StringAlignment.Near, StringAlignment.Center);
    }

    void DrawWelcome(Graphics g)
    {
        RectangleF card = new RectangleF(28f, 84f, 664f, 456f);
        UiDraw.Card(g, card);
        UiDraw.LogoBadge(g, new RectangleF(64f, 116f, 78f, 78f));
        UiDraw.Text(g, "AsusFanGuard", 34f, true, Ui.TextDark, new RectangleF(162f, 112f, 500f, 46f), StringAlignment.Near, StringAlignment.Center);
        UiDraw.Text(g, "v" + SetupInfo.Version + " · 华硕天选 / TUF 风扇守护 + 任务栏温度面板", 12.5f, false, Ui.TextGray, new RectangleF(164f, 160f, 500f, 24f), StringAlignment.Near, StringAlignment.Center);
        using (Pen p = new Pen(Ui.Divider, 1f)) g.DrawLine(p, 64f, 210f, 656f, 210f);
        UiDraw.TextWrap(g, "以极低的占空比让内置风扇安静运行（适合搭配外置散热器），同时守护温度安全。", 13f, false, Ui.TextMid, new RectangleF(64f, 224f, 592f, 44f), StringAlignment.Near, StringAlignment.Near);

        string[] bullets = new string[]
        {
            "系统级守护：CPU / GPU 温度过高时自动交回 BIOS 自动控制",
            "任务栏温度面板：托盘图标实时显示 CPU / GPU 温度，单击展开详情",
            "安全安装：程序放入受保护的 Program Files 目录，普通用户无法修改",
            "一键卸载：随时停止守护、交回 BIOS 自动控制并清理全部设置"
        };
        float by = 280f;
        for (int i = 0; i < bullets.Length; i++)
        {
            UiDraw.CheckCircle(g, 78f, by + i * 38f + 11f, 9f, Ui.Green);
            UiDraw.Text(g, bullets[i], 12.5f, false, Ui.TextDark, new RectangleF(98f, by + i * 38f, 570f, 22f), StringAlignment.Near, StringAlignment.Center);
        }

        RectangleF box = new RectangleF(64f, 444f, 592f, 72f);
        if (installed.AnyDetected)
        {
            UiDraw.FillRound(g, box, 12f, Ui.GreenSoft);
            UiDraw.DrawRound(g, box, 12f, Ui.GreenSoftBorder, 1f);
            string t1, t2;
            if (installed.Installed)
            {
                t1 = "检测到已安装 AsusFanGuard" + (string.IsNullOrEmpty(installed.Version) ? "" : " v" + installed.Version) + "（" + installed.Dir + "）";
                t2 = "重新安装会保留现有配置并就地更新；若存在旧版本目录会自动清理。";
            }
            else
            {
                t1 = "检测到旧版本安装（" + installed.Dir + "）";
                t2 = "安装新版会自动迁移配置，把程序迁移到受保护的 Program Files 目录并清理旧目录。";
            }
            UiDraw.Text(g, t1, 11.5f, true, Ui.GreenDark, new RectangleF(82f, 452f, 560f, 22f), StringAlignment.Near, StringAlignment.Center);
            UiDraw.TextWrap(g, t2, 10.5f, false, Ui.TextMid, new RectangleF(82f, 472f, 560f, 34f), StringAlignment.Near, StringAlignment.Near);
        }
        else
        {
            UiDraw.FillRound(g, box, 12f, Color.FromArgb(250, 250, 249));
            UiDraw.DrawRound(g, box, 12f, Ui.Border, 1f);
            UiDraw.Text(g, "安装位置：" + installDir, 11.5f, true, Ui.TextDark, new RectangleF(82f, 452f, 560f, 22f), StringAlignment.Near, StringAlignment.Center);
            UiDraw.Text(g, "数据目录：" + AppPaths.DataDir + " · 仅管理员 / SYSTEM 可写，普通用户只读", 10.5f, false, Ui.TextGray, new RectangleF(82f, 472f, 560f, 20f), StringAlignment.Near, StringAlignment.Center);
        }
    }

    void DrawCheck(Graphics g)
    {
        string sub = checking ? "正在检查运行环境（SYSTEM 只读探测约需数秒）…"
            : (checksOk ? "所有项目均已通过，可以继续安装"
                : "存在未通过的项目，请根据提示处理后点击“重新检测”");
        DrawPageTitle(g, "环境检测", sub);

        RectangleF card = new RectangleF(28f, 122f, 664f, 386f);
        UiDraw.Card(g, card);
        float[] ys = new float[] { 136f, 184f, 232f, 284f, 336f };
        float[] hs = new float[] { 48f, 48f, 52f, 52f, 152f };
        for (int i = 0; i < checks.Count && i < ys.Length; i++)
        {
            CheckItem c = checks[i];
            float y = ys[i];
            float h = hs[i];
            if (i > 0)
            {
                using (Pen p = new Pen(Ui.Divider, 1f)) g.DrawLine(p, 50f, y - 3f, 670f, y - 3f);
            }
            int st = c.State;
            float cy = y + 23f;
            if (st == 1) UiDraw.StepIcon(g, 58f, cy, 9f, 1, spinAngle);
            else UiDraw.StepIcon(g, 58f, cy, 9f, st, 0f);
            Color tc = st == 0 ? Ui.TextGray : Ui.TextDark;
            UiDraw.Text(g, c.Title, 12.5f, true, tc, new RectangleF(82f, y + 8f, 570f, 22f), StringAlignment.Near, StringAlignment.Center);
            string detail = c.Detail;
            if (st == 1) detail = "检测中…";
            else if (st == 0) detail = "";
            Color dc = st == 4 ? Ui.RedDark : (st == 3 ? Ui.RedDark : Ui.TextGray);
            if (i == 4)
            {
                UiDraw.TextWrap(g, detail, 11f, false, dc, new RectangleF(82f, y + 30f, 586f, h - 36f), StringAlignment.Near, StringAlignment.Near);
            }
            else
            {
                UiDraw.Text(g, detail, 11f, false, dc, new RectangleF(82f, y + 28f, 586f, 20f), StringAlignment.Near, StringAlignment.Center);
            }
        }

        if (checking)
        {
            UiDraw.Text(g, "正在以 SYSTEM 权限做只读探测，通常需要 2~5 秒…", 11f, false, Ui.TextGray, new RectangleF(36f, 520f, 640f, 24f), StringAlignment.Near, StringAlignment.Center);
        }
        else if (checksDone && checksOk)
        {
            RectangleF banner = new RectangleF(28f, 520f, 664f, 48f);
            UiDraw.FillRound(g, banner, 12f, Ui.GreenSoft);
            UiDraw.DrawRound(g, banner, 12f, Ui.GreenSoftBorder, 1f);
            UiDraw.CheckCircle(g, 54f, 544f, 9f, Ui.Green);
            UiDraw.Text(g, "环境检测全部通过，可以继续安装", 12f, true, Ui.GreenDark, new RectangleF(74f, 532f, 580f, 24f), StringAlignment.Near, StringAlignment.Center);
        }
        else if (checksDone && !checksOk)
        {
            RectangleF banner = new RectangleF(28f, 520f, 664f, 66f);
            UiDraw.FillRound(g, banner, 12f, Ui.RedSoft);
            UiDraw.DrawRound(g, banner, 12f, Ui.RedSoftBorder, 1f);
            UiDraw.CrossCircle(g, 54f, 542f, 9f, Ui.Red);
            UiDraw.Text(g, "环境检测未通过", 12f, true, Ui.RedDark, new RectangleF(74f, 530f, 580f, 22f), StringAlignment.Near, StringAlignment.Center);
            UiDraw.TextWrap(g, checkHint, 10.5f, false, Ui.RedDark, new RectangleF(74f, 550f, 592f, 30f), StringAlignment.Near, StringAlignment.Near);
        }
    }

    void DrawOptions(Graphics g)
    {
        DrawPageTitle(g, "安装选项", "按需调整，默认值适用于大多数机型");

        // install location
        UiDraw.Card(g, new RectangleF(28f, 112f, 664f, 74f));
        UiDraw.Text(g, "安装位置", 11.5f, true, Ui.TextMid, new RectangleF(50f, 118f, 200f, 18f), StringAlignment.Near, StringAlignment.Center);
        UiDraw.Text(g, installDir, 12.5f, true, Ui.TextDark, new RectangleF(50f, 137f, 540f, 22f), StringAlignment.Near, StringAlignment.Center);
        UiDraw.Text(g, "运行数据与日志：" + AppPaths.DataDir + "（仅管理员 / SYSTEM 可写）", 10.5f, false, Ui.TextGray, new RectangleF(50f, 160f, 600f, 20f), StringAlignment.Near, StringAlignment.Center);

        // fan & panel
        UiDraw.Card(g, new RectangleF(28f, 194f, 664f, 138f));
        UiDraw.Text(g, "手动低转速占空比", 11.5f, true, Ui.TextMid, new RectangleF(50f, 200f, 240f, 20f), StringAlignment.Near, StringAlignment.Center);
        UiDraw.Text(g, lowPercent.ToString(CultureInfo.InvariantCulture) + "%", 23f, true, Ui.GreenDark, new RectangleF(50f, 216f, 90f, 36f), StringAlignment.Near, StringAlignment.Center);
        UiDraw.Text(g, "10% 约 540 RPM（FX506HCB 实测）；若过低触发失速保护，守护会自动抬升并记住安全下限。", 10.5f, false, Ui.TextGray, new RectangleF(50f, 252f, 594f, 34f), StringAlignment.Near, StringAlignment.Near);
        using (Pen pen = new Pen(Ui.Divider, 1f)) g.DrawLine(pen, 50f, 292f, 670f, 292f);
        UiDraw.Text(g, "温度面板样式", 11.5f, true, Ui.TextMid, new RectangleF(50f, 300f, 240f, 24f), StringAlignment.Near, StringAlignment.Center);
        UiDraw.DrawSlider(g, sliderRect, lowPercent, 10, 40, hoverPart == "slider", draggingSlider);
        int segHover = hoverPart == "seg0" ? 0 : (hoverPart == "seg1" ? 1 : -1);
        UiDraw.DrawSegmented(g, segRect, new string[] { "圆环", "分段刻度" }, panelStyle, segHover);

        // behavior
        UiDraw.Card(g, new RectangleF(28f, 340f, 664f, 118f));
        string[] rowLabels = new string[] { "开机自动启动（随系统启动托盘面板）", "完成后立即启动托盘面板", "重启资源管理器让图标常驻" };
        for (int i = 0; i < 3; i++)
        {
            float ry = 348f + i * 34f;
            UiDraw.Text(g, rowLabels[i], 11.5f, false, Ui.TextDark, new RectangleF(50f, ry, 430f, 28f), StringAlignment.Near, StringAlignment.Center);
            if (i == 2)
            {
                UiDraw.Text(g, "任务栏会闪一下", 10.5f, false, Ui.TextGray, new RectangleF(520f, ry, 106f, 28f), StringAlignment.Far, StringAlignment.Center);
            }
            bool on = i == 0 ? optStartup : (i == 1 ? optLaunch : (optLaunch && optRestart));
            bool enabled = i != 2 || optLaunch;
            bool hov = hoverPart == ("toggle" + i) && enabled;
            UiDraw.DrawToggle(g, toggleRects[i], on, hov, enabled);
        }

        // advanced header
        UiDraw.Card(g, advancedHeaderRect);
        UiDraw.Text(g, "高级设置：温度保护与恢复阈值", 11.5f, true, Ui.TextDark, new RectangleF(50f, 474f, 300f, 22f), StringAlignment.Near, StringAlignment.Center);
        UiDraw.Text(g, "上限 " + cpuHigh + "/" + gpuHigh + "°C · 恢复 " + cpuResume + "/" + gpuResume + "°C", 10.5f, false, Ui.TextGray, new RectangleF(330f, 474f, 280f, 22f), StringAlignment.Far, StringAlignment.Center);
        UiDraw.DrawChevron(g, 660f, 485f, 4.5f, advOpen, hoverPart == "advanced" ? Ui.GreenDark : Ui.TextGray);

        if (advOpen)
        {
            UiDraw.Card(g, new RectangleF(28f, 510f, 664f, 132f));
            DrawStepper(g, 50f, 524f, "CPU 温度上限", cpuHigh);
            DrawStepper(g, 376f, 524f, "GPU 温度上限", gpuHigh);
            DrawStepper(g, 50f, 562f, "CPU 恢复阈值", cpuResume);
            DrawStepper(g, 376f, 562f, "GPU 恢复阈值", gpuResume);
            UiDraw.Text(g, "温度达到上限时交回 BIOS 自动控制；恢复阈值需连续 3 次采样满足后才恢复手动低转速。", 10.5f, false, Ui.TextGray, new RectangleF(50f, 600f, 610f, 34f), StringAlignment.Near, StringAlignment.Near);
        }
    }

    void DrawStepper(Graphics g, float labelX, float y, string label, int value)
    {
        UiDraw.Text(g, label, 11.5f, false, Ui.TextDark, new RectangleF(labelX, y, 192f, 24f), StringAlignment.Near, StringAlignment.Center);
        float vx = labelX + 196f;
        UiDraw.Text(g, value.ToString(CultureInfo.InvariantCulture) + "°C", 12f, true, Ui.TextDark, new RectangleF(vx + 26f, y, 46f, 24f), StringAlignment.Center, StringAlignment.Center);
    }

    void DrawProgress(Graphics g)
    {
        DrawPageTitle(g, "正在安装", "请稍候，正在执行安装步骤，请勿关闭窗口…");
        UiDraw.Card(g, new RectangleF(28f, 122f, 664f, 300f));
        for (int i = 0; i < stages.Count; i++)
        {
            StageRow st = stages[i];
            float y = 134f + i * 24.5f;
            int state = st.State;
            float angle = spinAngle + i * 37f;
            UiDraw.StepIcon(g, 52f, y + 12f, 7.5f, state, angle);
            Color tc = state == 0 ? Ui.TextGray : (state == 4 ? Ui.RedDark : (state == 3 ? Ui.RedDark : Ui.TextDark));
            if (state == 1) tc = Ui.TextDark;
            UiDraw.Text(g, st.Title, 11.5f, state == 1, tc, new RectangleF(72f, y + 2f, 240f, 20f), StringAlignment.Near, StringAlignment.Center);
            string detail = st.Detail;
            if (state == 1) detail = "进行中…";
            if (!string.IsNullOrEmpty(detail))
            {
                Color dc = state == 4 ? Ui.RedDark : (state == 3 ? Ui.RedDark : Ui.TextGray);
                UiDraw.Text(g, detail, 10.5f, false, dc, new RectangleF(300f, y + 2f, 372f, 20f), StringAlignment.Far, StringAlignment.Center);
            }
        }

        UiDraw.Text(g, stageText, 11.5f, false, Ui.TextDark, new RectangleF(28f, 428f, 520f, 22f), StringAlignment.Near, StringAlignment.Center);
        string pct = ((int)Math.Round(progress * 100.0)).ToString(CultureInfo.InvariantCulture) + "%";
        UiDraw.Text(g, pct, 11.5f, true, Ui.GreenDark, new RectangleF(580f, 428f, 112f, 22f), StringAlignment.Far, StringAlignment.Center);
        RectangleF bar = new RectangleF(28f, 458f, 664f, 8f);
        UiDraw.FillRound(g, bar, 4f, Ui.Track);
        if (progress > 0.005)
        {
            int w = (int)Math.Round(bar.Width * progress);
            if (w < 8) w = 8;
            if (w > bar.Width) w = (int)bar.Width;
            UiDraw.FillRound(g, new RectangleF(bar.X, bar.Y, w, bar.Height), 4f, Ui.Green);
        }

        UiDraw.DrawChevron(g, 40f, 489f, 4f, !showLog, Ui.TextGray);
        UiDraw.Text(g, showLog ? "隐藏安装日志" : "显示安装日志", 11f, false, Ui.TextMid, new RectangleF(56f, 476f, 200f, 26f), StringAlignment.Near, StringAlignment.Center);
        UiDraw.Text(g, "日志：" + AppPaths.SetupLog, 10f, false, Ui.TextGray, new RectangleF(280f, 476f, 412f, 26f), StringAlignment.Far, StringAlignment.Center);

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
        DrawPageTitle(g, "安装完成", "");
        UiDraw.CheckCircle(g, 360f, 122f, 30f, Ui.Green);
        UiDraw.Text(g, "安装完成", 24f, true, Ui.TextDark, new RectangleF(28f, 160f, 664f, 38f), StringAlignment.Center, StringAlignment.Center);
        UiDraw.Text(g, "AsusFanGuard 已安装并正在运行", 12.5f, false, Ui.TextGray, new RectangleF(28f, 198f, 664f, 22f), StringAlignment.Center, StringAlignment.Center);

        UiDraw.Card(g, new RectangleF(28f, 232f, 664f, 306f));
        string[] labels = new string[] { "安装位置", "数据目录", "当前状态", "配置文件", "托盘面板", "日志文件" };
        string[] values = new string[] { summaryInstall, summaryData, statusSummary, summaryConfig, summaryTrayConfig, summaryLog };
        for (int i = 0; i < labels.Length; i++)
        {
            float y = 252f + i * 38f;
            if (i > 0) { using (Pen p = new Pen(Ui.Divider, 1f)) g.DrawLine(p, 52f, y - 6f, 668f, y - 6f); }
            UiDraw.Text(g, labels[i], 11.5f, false, Ui.TextGray, new RectangleF(52f, y, 90f, 24f), StringAlignment.Near, StringAlignment.Center);
            bool strong = i == 2;
            UiDraw.Text(g, values[i], 12f, strong, i == 2 ? Ui.GreenDark : Ui.TextDark, new RectangleF(146f, y, 524f, 24f), StringAlignment.Near, StringAlignment.Center);
        }
        UiDraw.Text(g, "目录权限已收紧（仅管理员 / SYSTEM 可写）；若托盘图标未显示，重新登录或重启资源管理器即可。", 10.5f, false, Ui.TextGray, new RectangleF(52f, 502f, 616f, 24f), StringAlignment.Near, StringAlignment.Center);
    }

    void DrawError(Graphics g)
    {
        DrawPageTitle(g, "安装失败", "");
        UiDraw.CrossCircle(g, 360f, 122f, 30f, Ui.Red);
        UiDraw.Text(g, "安装失败", 24f, true, Ui.TextDark, new RectangleF(28f, 160f, 664f, 38f), StringAlignment.Center, StringAlignment.Center);
        UiDraw.Text(g, "安装未能完成，可以查看日志后重试", 12.5f, false, Ui.TextGray, new RectangleF(28f, 198f, 664f, 22f), StringAlignment.Center, StringAlignment.Center);

        RectangleF card = new RectangleF(28f, 232f, 664f, 172f);
        UiDraw.FillRound(g, card, 14f, Ui.RedSoft);
        UiDraw.DrawRound(g, card, 14f, Ui.RedSoftBorder, 1f);
        UiDraw.Text(g, "错误信息", 11.5f, true, Ui.RedDark, new RectangleF(52f, 244f, 300f, 22f), StringAlignment.Near, StringAlignment.Center);
        UiDraw.TextWrap(g, lastError, 12f, false, Ui.TextDark, new RectangleF(52f, 268f, 616f, 122f), StringAlignment.Near, StringAlignment.Near);

        UiDraw.Text(g, "日志文件：" + AppPaths.SetupLog, 11f, false, Ui.TextGray, new RectangleF(52f, 418f, 616f, 22f), StringAlignment.Near, StringAlignment.Center);
        UiDraw.Text(g, "若问题持续，请把日志文件反馈到 GitHub Issues：github.com/Katrea03/AsusFanGuard/issues", 10.5f, false, Ui.TextGray, new RectangleF(52f, 444f, 616f, 22f), StringAlignment.Near, StringAlignment.Center);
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
        page = SetupPage.Welcome;
        LayoutButtons();
        SavePreview(Path.Combine(outDir, "setup-welcome.png"));

        page = SetupPage.Check;
        checks[0].State = 2; checks[0].Detail = "已以管理员身份运行";
        checks[1].State = 2; checks[1].Detail = "Windows 11 x64 · .NET Framework 4.x";
        checks[2].State = 2; checks[2].Detail = "ASUS System Control Interface，版本 3.1.73.0，状态 OK";
        checks[3].State = 2; checks[3].Detail = "已找到（华硕驱动目录）：C:\\Windows\\System32\\DriverStore\\FileRepository\\asussci2.inf_amd64_...\\AsusWinIO64.dll";
        checks[4].State = 2; checks[4].Detail = "2 个风扇 · CPU 42°C · GPU 31°C · 风扇 500/480 RPM · ASUS TUF Gaming F15 FX506HCB · BIOS FX506HCB.312";
        checking = false; checksDone = true; checksOk = true;
        LayoutButtons();
        SavePreview(Path.Combine(outDir, "setup-check.png"));

        page = SetupPage.Options;
        advOpen = false;
        LayoutButtons();
        SavePreview(Path.Combine(outDir, "setup-options.png"));
        advOpen = true;
        LayoutButtons();
        SavePreview(Path.Combine(outDir, "setup-options-advanced.png"));
        advOpen = false;

        page = SetupPage.Progress;
        running = true;
        foreach (StageRow st in stages) { st.State = 0; st.Detail = ""; }
        string[] doneKeys = new string[] { "env", "stop-old", "install-files", "config", "acl", "task" };
        foreach (string k in doneKeys)
        {
            int idx = FindStageIndex(k);
            if (idx >= 0) { stages[idx].State = 2; stages[idx].Detail = "完成"; }
        }
        int runIdx = FindStageIndex("wait-status");
        if (runIdx >= 0) { stages[runIdx].State = 1; stages[runIdx].Detail = "进行中…"; }
        stages[FindStageIndex("stop-old")].State = 2;
        stages[FindStageIndex("acl")].Detail = "仅管理员 / SYSTEM 可写";
        stages[FindStageIndex("task")].Detail = "已注册";
        progress = 0.59;
        stageText = "正在执行：启动守护并等待运行状态";
        showLog = true;
        logLines.Clear();
        logLines.Add("[步骤] 检查运行环境并做 SYSTEM 只读探测");
        logLines.Add("        SYSTEM 只读探测通过：2 个风扇，CPU 42°C");
        logLines.Add("[步骤] 收紧目录权限（普通用户不可写入）");
        logLines.Add("        程序与数据目录仅管理员/SYSTEM 可写");
        logLines.Add("[步骤] 注册 SYSTEM 守护任务");
        logLines.Add("        任务已注册：C:\\Program Files\\AsusFanGuard\\FanGuard.exe");
        logLines.Add("[步骤] 启动守护进程并等待运行状态");
        LayoutButtons();
        SavePreview(Path.Combine(outDir, "setup-progress.png"));
        running = false;
        showLog = false;
        page = SetupPage.Options;
        LayoutButtons();

        page = SetupPage.Done;
        summaryInstall = AppPaths.InstallDir;
        summaryData = AppPaths.DataDir;
        summaryConfig = Path.Combine(AppPaths.DataDir, "fanguard.ini");
        summaryLog = Path.Combine(AppPaths.DataDir, "fangard.log");
        summaryTrayConfig = "已启动并设置开机自启（任务栏右下角两行温度图标）";
        statusSummary = "手动 10% · CPU 42°C · GPU 31°C · 风扇 500/480 RPM · 保护上限 80/80°C";
        LayoutButtons();
        SavePreview(Path.Combine(outDir, "setup-done.png"));

        page = SetupPage.Error;
        lastError = "守护进程启动失败：日志显示未能读取风扇接口（fanCount = -1）。请确认 ASUS System Control Interface v3 驱动正常后重试。";
        LayoutButtons();
        SavePreview(Path.Combine(outDir, "setup-error.png"));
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

static class SetupProgram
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
                SetupForm f = new SetupForm(false);
                f.RenderPreviews(args[1]);
                f.Close();
                return 0;
            }
            catch (Exception ex)
            {
                try { File.WriteAllText(Path.Combine(args[1], "setup-render-error.txt"), ex.ToString()); } catch { }
                return 1;
            }
        }

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new SetupForm(true));
        return 0;
    }
}
