using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

[assembly: System.Reflection.AssemblyTitle("AsusFanGuard")]
[assembly: System.Reflection.AssemblyProduct("AsusFanGuard")]
[assembly: System.Reflection.AssemblyVersion("1.2.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.2.0.0")]

static class FanGuard
{
    [DllImport("AsusWinIO64.dll")]
    static extern void InitializeWinIo();
    [DllImport("AsusWinIO64.dll")]
    static extern void ShutdownWinIo();
    [DllImport("AsusWinIO64.dll")]
    static extern int HealthyTable_FanCounts();
    [DllImport("AsusWinIO64.dll")]
    static extern void HealthyTable_SetFanIndex(byte index);
    [DllImport("AsusWinIO64.dll")]
    static extern int HealthyTable_FanRPM();
    [DllImport("AsusWinIO64.dll")]
    static extern void HealthyTable_SetFanTestMode(char mode);
    [DllImport("AsusWinIO64.dll")]
    static extern void HealthyTable_SetFanPwmDuty(short duty);
    [DllImport("AsusWinIO64.dll")]
    static extern ulong Thermal_Read_Cpu_Temperature();

    [DllImport("nvml.dll")]
    static extern int nvmlInit_v2();
    [DllImport("nvml.dll")]
    static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport("nvml.dll")]
    static extern int nvmlDeviceGetTemperature(IntPtr device, uint sensorType, out uint temp);

    static readonly string BaseDir = AppDomain.CurrentDomain.BaseDirectory;
    // 运行数据放在仅管理员/SYSTEM 可写的 ProgramData 目录，避免普通用户篡改守护进程输入。
    static readonly string DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AsusFanGuard");
    static readonly string LogPath = Path.Combine(DataDir, "fangard.log");
    static readonly string ConfigPath = Path.Combine(DataDir, "fanguard.ini");
    static readonly string StatusPath = Path.Combine(DataDir, "status.json");
    static readonly string StatePath = Path.Combine(DataDir, "fangard.state");

    // 重置触发改为全局命名事件：普通用户只有 SetEvent（EVENT_MODIFY_STATE）权限，无法投递任意文件。
    const string ResetEventName = "Global\\AsusFanGuard.Reset";
    const string ResetEventSddl = "D:(A;;0x100002;;;AU)(A;;GA;;;SY)(A;;GA;;;BA)";

    [StructLayout(LayoutKind.Sequential)]
    struct SECURITY_ATTRIBUTES
    {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        public bool bInheritHandle;
    }

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string sddl, uint revision, out IntPtr sd, out uint sdSize);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr CreateEventW(ref SECURITY_ATTRIBUTES attributes, bool manualReset, bool initialState, string name);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern uint WaitForSingleObject(IntPtr handle, uint ms);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool ResetEvent(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr LocalFree(IntPtr mem);

    static IntPtr resetEvent = IntPtr.Zero;

    static void EnsureDataDir()
    {
        try { Directory.CreateDirectory(DataDir); } catch { }
    }

    static void CreateResetEvent()
    {
        IntPtr sd = IntPtr.Zero;
        try
        {
            uint sdSize;
            if (!ConvertStringSecurityDescriptorToSecurityDescriptor(ResetEventSddl, 1, out sd, out sdSize))
            {
                Log("reset event sddl error: " + Marshal.GetLastWin32Error());
                return;
            }
            SECURITY_ATTRIBUTES sa = new SECURITY_ATTRIBUTES();
            sa.nLength = Marshal.SizeOf(typeof(SECURITY_ATTRIBUTES));
            sa.lpSecurityDescriptor = sd;
            sa.bInheritHandle = false;
            IntPtr h = CreateEventW(ref sa, false, false, ResetEventName);
            if (h == IntPtr.Zero)
            {
                Log("reset event create error: " + Marshal.GetLastWin32Error());
                return;
            }
            resetEvent = h;
            ResetEvent(resetEvent);
        }
        catch (Exception ex) { Log("reset event error: " + ex.Message); }
        finally { if (sd != IntPtr.Zero) LocalFree(sd); }
    }

    static int lowPct = 10;
    static int learnedMinPct = 0;
    static int cpuHigh = 80, gpuHigh = 80;
    static int cpuResume = 60, gpuResume = 55;
    static int resumeMargin = 12;          // 相对回差：恢复阈值至少为 上限 - 该值
    static int minAutoDwellSec = 60;       // 进入 BIOS 自动后至少停留的秒数
    static int autoStuckHintSec = 300;     // auto 持续高于恢复线多久后给出诊断提示
    static int hotRelapseWindowSec = 300;  // 恢复后多久内再次超温视为热复发并学习提高安全下限
    static int pollSec = 2, reassertSec = 30, resumePolls = 3;

    static void LoadConfig()
    {
        try
        {
            if (!File.Exists(ConfigPath)) return;
            foreach (string raw in File.ReadAllLines(ConfigPath))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq).Trim();
                string v = line.Substring(eq + 1).Trim();
                int n;
                if (!int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) continue;
                switch (k.ToLowerInvariant())
                {
                    case "lowpercent": lowPct = Clamp(n, 1, 100); break;
                    case "cpuhighc": cpuHigh = Clamp(n, 30, 110); break;
                    case "gpuhighc": gpuHigh = Clamp(n, 30, 110); break;
                    case "cpuresumec": cpuResume = Clamp(n, 20, 105); break;
                    case "gpuresumec": gpuResume = Clamp(n, 20, 105); break;
                    case "pollseconds": pollSec = Clamp(n, 2, 120); break;
                    case "reassertseconds": reassertSec = Clamp(n, 5, 600); break;
                    case "resumepolls": resumePolls = Clamp(n, 1, 60); break;
                    case "resumemarginc": resumeMargin = Clamp(n, 0, 40); break;
                    case "minautodwellsec": minAutoDwellSec = Clamp(n, 0, 3600); break;
                    case "autostuckhintsec": autoStuckHintSec = Clamp(n, 10, 3600); break;
                    case "hotrelapsewindowsec": hotRelapseWindowSec = Clamp(n, 0, 3600); break;
                }
            }
        }
        catch (Exception ex) { Log("config error: " + ex.Message); }
    }

    static int Clamp(int v, int lo, int hi) { return v < lo ? lo : (v > hi ? hi : v); }

    static int FloorPct() { return Math.Max(lowPct, Clamp(learnedMinPct, 0, 40)); }

    static void LoadState()
    {
        try
        {
            if (!File.Exists(StatePath)) return;
            foreach (string raw in File.ReadAllLines(StatePath))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                if (!string.Equals(line.Substring(0, eq).Trim(), "learnedMinPct", StringComparison.OrdinalIgnoreCase)) continue;
                int n;
                if (int.TryParse(line.Substring(eq + 1).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out n))
                    learnedMinPct = Clamp(n, 0, 40);
            }
        }
        catch { }
    }

    static void SaveState()
    {
        try
        {
            EnsureDataDir();
            string tmp = StatePath + ".tmp";
            File.WriteAllText(tmp, "learnedMinPct=" + learnedMinPct.ToString(CultureInfo.InvariantCulture) + "\n", new UTF8Encoding(false));
            if (File.Exists(StatePath)) File.Replace(tmp, StatePath, null); else File.Move(tmp, StatePath);
        }
        catch { }
    }

    static readonly object LogLock = new object();

    static void Log(string msg)
    {
        lock (LogLock)
        {
            try
            {
                EnsureDataDir();
                if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 512 * 1024)
                {
                    string old = LogPath + ".old";
                    if (File.Exists(old)) File.Delete(old);
                    File.Move(LogPath, old);
                }
                File.AppendAllText(LogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + msg + Environment.NewLine);
            }
            catch { }
        }
    }

    static int[] ReadRpm(int count)
    {
        int[] rpm = new int[count];
        for (byte i = 0; i < count; i++)
        {
            HealthyTable_SetFanIndex(i);
            rpm[i] = HealthyTable_FanRPM();
        }
        return rpm;
    }

    static string Join(int[] arr)
    {
        string[] s = new string[arr.Length];
        for (int i = 0; i < arr.Length; i++) s[i] = arr[i].ToString();
        return string.Join("/", s);
    }

    static void ApplyLow(int count, int pct)
    {
        byte duty = (byte)(pct / 100.0f * 255);
        for (byte i = 0; i < count; i++)
        {
            HealthyTable_SetFanIndex(i);
            HealthyTable_SetFanTestMode((char)1);
            HealthyTable_SetFanPwmDuty(duty);
            Thread.Sleep(20);
        }
    }

    static void SetAuto(int count)
    {
        for (byte i = 0; i < count; i++)
        {
            HealthyTable_SetFanIndex(i);
            HealthyTable_SetFanTestMode((char)0);
            HealthyTable_SetFanPwmDuty(0);
            Thread.Sleep(20);
        }
    }

    static bool nvmlInitTried = false;
    static bool nvmlReady = false;
    static IntPtr nvmlHandle = IntPtr.Zero;

    static int ReadGpuTempNvml()
    {
        try
        {
            if (!nvmlInitTried)
            {
                nvmlInitTried = true;
                if (nvmlInit_v2() == 0)
                {
                    IntPtr h;
                    if (nvmlDeviceGetHandleByIndex_v2(0, out h) == 0)
                    {
                        nvmlHandle = h;
                        nvmlReady = true;
                    }
                }
            }
            if (!nvmlReady) return -1;
            uint t;
            if (nvmlDeviceGetTemperature(nvmlHandle, 0, out t) == 0) return (int)t;
        }
        catch { }
        return -1;
    }

    static void WriteStatus(int cpu, int gpu, int[] rpm, bool lowMode, int pct)
    {
        WriteStatus(cpu, gpu, rpm, lowMode, pct, "");
    }

    static string JsonEscape(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", " ").Replace("\n", " ");
    }

    static void WriteStatus(int cpu, int gpu, int[] rpm, bool lowMode, int pct, string hint)
    {
        try
        {
            EnsureDataDir();
            long epochMs = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
            StringBuilder sb = new StringBuilder(256);
            sb.Append('{');
            sb.Append("\"epochMs\":").Append(epochMs.ToString(CultureInfo.InvariantCulture)).Append(',');
            sb.Append("\"time\":\"").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append("\",");
            sb.Append("\"cpu\":").Append(cpu.ToString(CultureInfo.InvariantCulture)).Append(',');
            sb.Append("\"gpu\":").Append(gpu.ToString(CultureInfo.InvariantCulture)).Append(',');
            sb.Append("\"fans\":[");
            for (int i = 0; i < rpm.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(rpm[i].ToString(CultureInfo.InvariantCulture));
            }
            sb.Append("],");
            sb.Append("\"mode\":\"").Append(lowMode ? "low" : "auto").Append("\",");
            sb.Append("\"pct\":").Append((lowMode ? pct : 0).ToString(CultureInfo.InvariantCulture)).Append(',');
            sb.Append("\"lowPct\":").Append(lowPct.ToString(CultureInfo.InvariantCulture)).Append(',');
            sb.Append("\"cpuHigh\":").Append(cpuHigh.ToString(CultureInfo.InvariantCulture)).Append(',');
            sb.Append("\"gpuHigh\":").Append(gpuHigh.ToString(CultureInfo.InvariantCulture)).Append(',');
            sb.Append("\"pollSec\":").Append(pollSec.ToString(CultureInfo.InvariantCulture)).Append(',');
            sb.Append("\"hint\":\"").Append(JsonEscape(hint)).Append('"');
            sb.Append('}');
            string tmp = StatusPath + ".tmp";
            File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
            if (File.Exists(StatusPath)) File.Replace(tmp, StatusPath, null); else File.Move(tmp, StatusPath);
        }
        catch { }
    }

    static int ReadGpuTemp()
    {
        int t = ReadGpuTempNvml();
        if (t >= 0) return t;
        try
        {
            string smi = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");
            if (!File.Exists(smi)) return -1;
            ProcessStartInfo psi = new ProcessStartInfo(smi, "--query-gpu=temperature.gpu --format=csv,noheader,nounits");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            using (Process p = Process.Start(psi))
            {
                string outp = p.StandardOutput.ReadToEnd().Trim();
                if (!p.WaitForExit(3000)) { try { p.Kill(); } catch { } return -1; }
                if (p.ExitCode != 0) return -1;
                string[] lines = outp.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                if (lines.Length == 0) return -1;
                int v;
                if (int.TryParse(lines[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) return v;
            }
        }
        catch { }
        return -1;
    }

    static bool IsSystemUser()
    {
        try
        {
            using (System.Security.Principal.WindowsIdentity id = System.Security.Principal.WindowsIdentity.GetCurrent())
                return id.IsSystem;
        }
        catch { return false; }
    }

    static bool WinIoInit(out string err)
    {
        err = null;
        try
        {
            InitializeWinIo();
            return true;
        }
        catch (DllNotFoundException)
        {
            err = "无法加载 AsusWinIO64.dll：请把 64 位 AsusWinIO64.dll 放到本程序同一目录（来自华硕驱动 / MyASUS / Armoury Crate），或使用同目录的 install.ps1 自动从华硕驱动目录提取并安装。";
        }
        catch (BadImageFormatException)
        {
            err = "AsusWinIO64.dll 架构不匹配（需要 64 位版本）。";
        }
        catch (Exception ex)
        {
            err = "初始化 AsusWinIO64 失败：" + ex.Message;
        }
        return false;
    }

    static int RunProbe(string outFile)
    {
        StringBuilder sb = new StringBuilder();
        sb.AppendLine("AsusFanGuard probe");
        try
        {
            sb.AppendLine("runAs=" + System.Security.Principal.WindowsIdentity.GetCurrent().Name);
            sb.AppendLine("time=" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            try
            {
                using (Microsoft.Win32.RegistryKey bk = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS"))
                {
                    if (bk != null)
                    {
                        sb.AppendLine("model=" + Convert.ToString(bk.GetValue("SystemProductName", ""), CultureInfo.InvariantCulture));
                        sb.AppendLine("bios=" + Convert.ToString(bk.GetValue("BIOSVersion", ""), CultureInfo.InvariantCulture));
                    }
                }
            }
            catch { }
            string initErr;
            if (!WinIoInit(out initErr))
            {
                sb.AppendLine("error=" + initErr);
            }
            else
            {
                int count = HealthyTable_FanCounts();
                sb.AppendLine("fanCount=" + count.ToString(CultureInfo.InvariantCulture));
                if (count <= 0)
                {
                    sb.AppendLine("hint=未读到风扇接口：请确认以 SYSTEM 权限运行（管理员权限通常不够），并检查 ASUS System Control Interface v3 驱动；若仍为 -1 则可能该机型不支持此 EC 接口");
                }
                for (int i = 0; i < Math.Min(Math.Max(count, 0), 4); i++)
                {
                    HealthyTable_SetFanIndex((byte)i);
                    sb.AppendLine("fan" + i + "Rpm=" + HealthyTable_FanRPM().ToString(CultureInfo.InvariantCulture));
                }
                sb.AppendLine("cpuTemp=" + ((int)Thermal_Read_Cpu_Temperature()).ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("gpuTemp=" + ReadGpuTemp().ToString(CultureInfo.InvariantCulture));
                ShutdownWinIo();
            }
        }
        catch (Exception ex)
        {
            sb.AppendLine("error=" + ex.Message);
        }
        try
        {
            string dir = Path.GetDirectoryName(outFile);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(outFile, sb.ToString(), new UTF8Encoding(false));
        }
        catch { }
        return 0;
    }

    static int RunAuto()
    {
        string initErr;
        if (!WinIoInit(out initErr)) return 2;
        try
        {
            int count = HealthyTable_FanCounts();
            if (count <= 0) return 2;
            if (count > 4) count = 4;
            SetAuto(count);
            return 0;
        }
        catch { return 1; }
    }

    static int Main(string[] args)
    {
        bool hasArgs = args != null && args.Length > 0;
        if (hasArgs && args[0] == "--probe")
            return RunProbe(args.Length > 1 ? args[1] : Path.Combine(BaseDir, "probe.txt"));
        if (hasArgs && args[0] == "--auto")
            return RunAuto();

        if (!IsSystemUser())
        {
            Console.WriteLine("AsusFanGuard 守护进程需要由计划任务以 SYSTEM 身份运行，请勿直接双击运行。");
            Console.WriteLine("安装方法：以管理员身份打开 PowerShell，在本程序所在目录执行：");
            Console.WriteLine("  powershell -ExecutionPolicy Bypass -File .\\install.ps1");
            Console.WriteLine("（install.ps1 会自动创建 SYSTEM 计划任务、提取 AsusWinIO64.dll 并启动托盘面板）");
            Console.WriteLine("命令行参数：--probe <输出文件> 只读探测；--auto 交回 BIOS 自动控制");
            return 3;
        }

        EnsureDataDir();
        CreateResetEvent();
        LoadConfig();
        LoadState();
        string initError;
        if (!WinIoInit(out initError))
        {
            Log("ERROR: " + initError);
            Console.WriteLine("ERROR: " + initError);
            return 2;
        }
        int count = HealthyTable_FanCounts();
        if (count <= 0)
        {
            Log("ERROR: AsusWinIO64 init failed, fan count = " + count + " (must run as SYSTEM)");
            Console.WriteLine("ERROR: 未能读取风扇接口（fanCount=" + count + "）。请确认以 SYSTEM 权限运行，并检查 ASUS System Control Interface v3 驱动。");
            return 2;
        }
        if (count > 4) count = 4;

        int floorPct = FloorPct();
        int cpuResumeEff = Math.Max(cpuResume, cpuHigh - resumeMargin);
        int gpuResumeEff = Math.Max(gpuResume, gpuHigh - resumeMargin);
        Log(string.Format(CultureInfo.InvariantCulture,
            "started pid={0} runAs={1} fans={2} low={3}% floor={4}% high={5}/{6}C resume={7}/{8}C eff={9}/{10}C margin={11}C dwell={12}s poll={13}s reassert={14}s",
            Process.GetCurrentProcess().Id,
            System.Security.Principal.WindowsIdentity.GetCurrent().Name,
            count, lowPct, floorPct, cpuHigh, gpuHigh, cpuResume, gpuResume, cpuResumeEff, gpuResumeEff, resumeMargin, minAutoDwellSec, pollSec, reassertSec));

        bool lowMode = true;
        int currentPct = floorPct;
        int coolStreak = 0;
        int hotStreak = 0;
        int stallCount = 0;
        int healthyStreak = 0;
        int statusTick = 0;
        DateTime lastApply = DateTime.UtcNow;
        DateTime stallIgnoreUntil = DateTime.MinValue;
        DateTime lastAutoUtc = DateTime.MinValue;
        DateTime lastResumeUtc = DateTime.MinValue;
        DateTime lastAutoHintUtc = DateTime.MinValue;
        string autoHintText = "";

        ApplyLow(count, currentPct);
        Log("applied manual low " + currentPct + "% to " + count + " fans");
        WriteStatus(-1, -1, ReadRpm(count), true, currentPct);

        while (true)
        {
            DateTime beforeSleep = DateTime.UtcNow;
            Thread.Sleep(pollSec * 1000);
            double elapsedSec = (DateTime.UtcNow - beforeSleep).TotalSeconds;
            bool resumeGap = elapsedSec > pollSec + 2.0;
            try
            {
                bool resetRequested = resetEvent != IntPtr.Zero && WaitForSingleObject(resetEvent, 0) == 0;
                if (resetRequested)
                {
                    ResetEvent(resetEvent);
                    learnedMinPct = 0;
                    SaveState();
                    stallCount = 0;
                    healthyStreak = 0;
                    coolStreak = 0;
                    hotStreak = 0;
                    lastResumeUtc = DateTime.MinValue;
                    lastAutoHintUtc = DateTime.MinValue;
                    autoHintText = "";
                    stallIgnoreUntil = DateTime.UtcNow.AddSeconds(25);
                    if (lowMode)
                    {
                        currentPct = FloorPct();
                        ApplyLow(count, currentPct);
                        lastApply = DateTime.UtcNow;
                    }
                    int rstCpu = (int)Thermal_Read_Cpu_Temperature();
                    int rstGpu = ReadGpuTemp();
                    int[] rstRpm = ReadRpm(count);
                    Log("reset requested -> learned minimum manual duty cleared; " + (lowMode ? ("re-applied " + currentPct + "%") : "currently BIOS auto") + " (fans " + Join(rstRpm) + " rpm)");
                    WriteStatus(rstCpu, rstGpu, rstRpm, lowMode, lowMode ? currentPct : 0);
                    continue;
                }
                if (resumeGap)
                {
                    stallCount = 0;
                    healthyStreak = 0;
                    coolStreak = 0;
                    hotStreak = 0;
                    lastResumeUtc = DateTime.MinValue;
                    lastAutoHintUtc = DateTime.MinValue;
                    autoHintText = "";
                    stallIgnoreUntil = DateTime.UtcNow.AddSeconds(25);
                    if (lowMode)
                    {
                        currentPct = FloorPct();
                        ApplyLow(count, currentPct);
                        lastApply = DateTime.UtcNow;
                    }
                    int gapCpu = (int)Thermal_Read_Cpu_Temperature();
                    int gapGpu = ReadGpuTemp();
                    int[] gapRpm = ReadRpm(count);
                    Log(string.Format(CultureInfo.InvariantCulture,
                        "sleep/resume gap {0:0.0}s -> re-applied {1} (fans {2} rpm)",
                        elapsedSec, lowMode ? ("manual low " + currentPct + "%") : "BIOS auto", Join(gapRpm)));
                    WriteStatus(gapCpu, gapGpu, gapRpm, lowMode, lowMode ? currentPct : 0);
                    continue;
                }

                int cpu = (int)Thermal_Read_Cpu_Temperature();
                int gpu = ReadGpuTemp();
                int[] rpm = ReadRpm(count);
                DateTime nowUtc = DateTime.UtcNow;
                bool hot = cpu >= cpuHigh || (gpu >= 0 && gpu >= gpuHigh);
                bool hotImmediate = cpu >= cpuHigh + 3 || (gpu >= 0 && gpu >= gpuHigh + 3);
                bool cool = cpu <= cpuResumeEff && (gpu < 0 || gpu <= gpuResumeEff);

                if (lowMode)
                {
                    if (hot)
                    {
                        hotStreak++;
                        if (hotStreak >= 2 || hotImmediate)
                        {
                            int confirmed = hotStreak;
                            bool relapse = lastResumeUtc != DateTime.MinValue && (nowUtc - lastResumeUtc).TotalSeconds <= hotRelapseWindowSec;
                            if (relapse)
                            {
                                int floorNow = FloorPct();
                                int target = Math.Min(40, floorNow + 5);
                                if (target > learnedMinPct)
                                {
                                    learnedMinPct = target;
                                    SaveState();
                                    Log("repeated overtemp within " + ((int)(nowUtc - lastResumeUtc).TotalSeconds) + "s -> raised learned minimum manual duty to " + learnedMinPct + "% (saved to fanguard.state)");
                                }
                            }
                            SetAuto(count);
                            lowMode = false;
                            coolStreak = 0;
                            hotStreak = 0;
                            stallCount = 0;
                            healthyStreak = 0;
                            lastAutoUtc = nowUtc;
                            lastAutoHintUtc = DateTime.MinValue;
                            autoHintText = "";
                            Log(string.Format(CultureInfo.InvariantCulture,
                                "HIGH TEMP cpu={0}C gpu={1}C >= limit {2}/{3}C (confirmed {4}/2{5}) -> returned control to BIOS auto (fans {6} rpm)",
                                cpu, gpu, cpuHigh, gpuHigh, confirmed, hotImmediate ? ", urgent >= limit+3C" : "", Join(rpm)));
                            WriteStatus(cpu, gpu, rpm, false, 0, "");
                            continue;
                        }
                        Log(string.Format(CultureInfo.InvariantCulture,
                            "high temp sample {0}/2 cpu={1}C gpu={2}C limit {3}/{4}C -> waiting for next sample to confirm",
                            hotStreak, cpu, gpu, cpuHigh, gpuHigh));
                    }
                    else
                    {
                        hotStreak = 0;
                    }

                    bool stalled = false;
                    bool allSpinning = true;
                    for (int i = 0; i < count; i++)
                    {
                        if (rpm[i] < 100) stalled = true;
                        if (rpm[i] < 150) allSpinning = false;
                    }
                    bool stallAllowed = (DateTime.UtcNow - lastApply).TotalSeconds >= 25.0 && DateTime.UtcNow >= stallIgnoreUntil;
                    if (stalled && stallAllowed)
                    {
                        healthyStreak = 0;
                        stallCount++;
                        if (stallCount >= 3)
                        {
                            if (currentPct + 5 > 40)
                            {
                                if (learnedMinPct < currentPct) { learnedMinPct = currentPct; SaveState(); }
                                SetAuto(count);
                                lowMode = false;
                                stallCount = 0;
                                hotStreak = 0;
                                lastAutoUtc = nowUtc;
                                lastAutoHintUtc = DateTime.MinValue;
                                autoHintText = "";
                                Log("fan still stalled at " + currentPct + "% -> returned control to BIOS auto (fans " + Join(rpm) + " rpm)");
                                WriteStatus(cpu, gpu, rpm, false, 0, "");
                                continue;
                            }
                            currentPct += 5;
                            if (learnedMinPct < currentPct)
                            {
                                learnedMinPct = currentPct;
                                SaveState();
                                Log("learned minimum manual duty = " + learnedMinPct + "% (saved to fanguard.state)");
                            }
                            ApplyLow(count, currentPct);
                            lastApply = DateTime.UtcNow;
                            stallCount = 0;
                            stallIgnoreUntil = DateTime.UtcNow.AddSeconds(20);
                            Log("fan stalled/low rpm " + Join(rpm) + " -> raised manual duty to " + currentPct + "%");
                        }
                    }
                    else
                    {
                        stallCount = 0;
                        int floorNow = FloorPct();
                        if (allSpinning && currentPct > floorNow)
                        {
                            healthyStreak++;
                            if (healthyStreak >= 60)
                            {
                                currentPct -= 5;
                                if (currentPct < floorNow) currentPct = floorNow;
                                ApplyLow(count, currentPct);
                                lastApply = DateTime.UtcNow;
                                healthyStreak = 0;
                                stallCount = 0;
                                stallIgnoreUntil = DateTime.UtcNow.AddSeconds(20);
                                Log("fans healthy at " + Join(rpm) + " rpm -> lowered manual duty to " + currentPct + "%");
                            }
                        }
                        else
                        {
                            healthyStreak = 0;
                        }
                    }

                    if ((DateTime.UtcNow - lastApply).TotalSeconds >= reassertSec)
                    {
                        ApplyLow(count, currentPct);
                        lastApply = DateTime.UtcNow;
                    }
                }
                else
                {
                    bool dwellOk = lastAutoUtc == DateTime.MinValue || (nowUtc - lastAutoUtc).TotalSeconds >= minAutoDwellSec;
                    bool coolConfirmed = cool && dwellOk;
                    if (cool) { autoHintText = ""; lastAutoHintUtc = DateTime.MinValue; }
                    if (coolConfirmed) coolStreak++; else coolStreak = 0;
                    if (coolStreak >= resumePolls)
                    {
                        int floorNow = FloorPct();
                        int resumePct = Math.Min(40, floorNow + 10);
                        if (resumePct < floorNow) resumePct = floorNow;
                        currentPct = resumePct;
                        ApplyLow(count, currentPct);
                        lowMode = true;
                        lastApply = nowUtc;
                        lastResumeUtc = nowUtc;
                        coolStreak = 0;
                        hotStreak = 0;
                        stallCount = 0;
                        healthyStreak = 0;
                        stallIgnoreUntil = nowUtc.AddSeconds(20);
                        lastAutoHintUtc = DateTime.MinValue;
                        autoHintText = "";
                        Log(string.Format(CultureInfo.InvariantCulture,
                            "temps normal cpu={0}C gpu={1}C (resume line {2}/{3}C, auto waited {4:0}s) -> resuming manual low {5}% (floor {6}%, thermal step)",
                            cpu, gpu, cpuResumeEff, gpuResumeEff, lastAutoUtc == DateTime.MinValue ? 0 : (nowUtc - lastAutoUtc).TotalSeconds, currentPct, floorNow));
                    }
                    else if (!cool && lastAutoUtc != DateTime.MinValue && (nowUtc - lastAutoUtc).TotalSeconds >= autoStuckHintSec)
                    {
                        // auto 长时间高于恢复线：给出可操作的诊断提示（日志 + status.json 供面板显示）
                        if (lastAutoHintUtc == DateTime.MinValue || (nowUtc - lastAutoHintUtc).TotalSeconds >= autoStuckHintSec)
                        {
                            lastAutoHintUtc = nowUtc;
                            autoHintText = "auto-wait cpu=" + cpu + "C gpu=" + gpu + "C > resume " + cpuResumeEff + "/" + gpuResumeEff + "C for " + ((int)(nowUtc - lastAutoUtc).TotalSeconds) + "s; adjust CpuResumeC/CpuHighC/LowPercent";
                            Log("BIOS auto waiting " + ((int)(nowUtc - lastAutoUtc).TotalSeconds) + "s with cpu=" + cpu + "C gpu=" + gpu + "C above effective resume " + cpuResumeEff + "/" + gpuResumeEff + "C -> consider raising CpuResumeC or adjusting LowPercent/CpuHighC");
                        }
                    }
                }

                WriteStatus(cpu, gpu, rpm, lowMode, lowMode ? currentPct : 0, lowMode ? "" : autoHintText);

                statusTick++;
                if (statusTick * pollSec >= 60)
                {
                    statusTick = 0;
                    Log(string.Format(CultureInfo.InvariantCulture,
                        "status mode={0} pct={1}% cpu={2}C gpu={3}C fans={4}rpm",
                        lowMode ? "low" : "auto", lowMode ? currentPct : 0, cpu, gpu, Join(rpm)));
                }
            }
            catch (Exception ex)
            {
                Log("loop error: " + ex.Message);
            }
        }
    }
}
