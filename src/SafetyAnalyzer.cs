using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace JunctionHelper
{
    public static class SafetyAnalyzer
    {
        private const uint QueryLimitedInfo = 0x1000;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inheritHandle, int processId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, int flags, StringBuilder exeName, ref int size);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        public static SourceAnalysis Analyze(string rawSourcePath, bool linkOnlyMode, CancellationToken token)
        {
            var result = new SourceAnalysis();
            string norm = PathUtils.NormalizePath(rawSourcePath);
            result.NormalizedSource = norm;

            if (string.IsNullOrEmpty(norm))
            {
                result.Risk = RiskLevel.Blocked;
                result.RiskReasons.Add("请先选择或拖入一个源文件夹。");
                return result;
            }

            if (PathUtils.IsDriveRoot(norm))
            {
                result.Risk = RiskLevel.Blocked;
                result.RiskReasons.Add("不能对磁盘根目录创建目录联接。");
                return result;
            }

            result.NeedsElevation = RequiresAdminPath(norm);

            // Check ancestor reparse points first
            var ancestor = ReparseHelper.FindAncestorReparse(norm);
            if (ancestor != null)
            {
                result.AncestorReparsePath = ancestor.Item1;
                result.AncestorReparseTarget = ancestor.Item2;
                result.Risk = RiskLevel.Blocked;
                result.RiskReasons.Add(string.Format(
                    "该目录已位于现有目录联接「{0}」内部（实际存储在「{1}」），无需也不要再次迁移。",
                    ancestor.Item1, ancestor.Item2));
            }

            result.Exists = Directory.Exists(norm);
            result.IsDirectory = result.Exists;

            if (File.Exists(norm) && !result.Exists)
            {
                result.Risk = RiskLevel.Blocked;
                result.RiskReasons.Add("所选路径是单个文件而非文件夹，目录联接仅支持文件夹。");
                return result;
            }

            if (result.Exists)
            {
                if (ReparseHelper.IsReparsePoint(norm))
                {
                    var rp = ReparseHelper.QueryReparse(norm);
                    result.IsReparsePoint = true;
                    result.ReparseType = rp.LinkType;
                    result.ReparseTarget = rp.TargetPath;
                    result.Risk = RiskLevel.Blocked;
                    result.RiskReasons.Add(string.Format(
                        "该文件夹本身已经是 {0}，当前指向「{1}」。如需还原或解除联接，请前往「已建联接管理」标签页操作。",
                        rp.LinkType, rp.TargetPath));
                    return result;
                }
            }
            else if (!linkOnlyMode)
            {
                result.Risk = RiskLevel.Blocked;
                result.RiskReasons.Add("源文件夹不存在。如果目标盘已有数据且只想建立联接，请切换为「仅创建联接」模式。");
                return result;
            }

            // Evaluate built-in Windows & user-specific safety rules
            EvaluatePathRules(norm, result);

            if (token.IsCancellationRequested) return result;

            // Measure physical folder size if it exists and isn't already inside an ancestor reparse
            if (result.Exists && string.IsNullOrEmpty(result.AncestorReparsePath))
            {
                result.Stats = ReparseHelper.MeasurePhysicalFolder(norm, token);
                if (result.Stats.NestedReparsePoints.Count > 0)
                {
                    ElevateRisk(result, RiskLevel.HighRisk);
                    result.RiskReasons.Add(string.Format(
                        "目录内部包含 {0} 个嵌套联接/符号链接（例如：{1}）。robocopy /XJ 不会复制内部联接，容易破坏软件结构，强烈建议仅迁移不含内部联接的子目录。",
                        result.Stats.NestedReparsePoints.Count,
                        result.Stats.NestedReparsePoints[0]));
                }
            }

            if (token.IsCancellationRequested) return result;

            // Detect Windows services & running processes rooted under source
            if (result.Exists)
            {
                result.RelatedServices = FindServicesInFolder(norm);
                if (result.RelatedServices.Count > 0)
                {
                    int running = result.RelatedServices.Count(s => s.IsRunning);
                    if (running > 0)
                    {
                        ElevateRisk(result, RiskLevel.HighRisk);
                        string names = string.Join("、", result.RelatedServices.Where(s => s.IsRunning).Take(4).Select(s => s.ServiceName));
                        result.RiskReasons.Add(string.Format(
                            "检测到 {0} 个正在运行的 Windows 系统服务位于此目录（{1}）。直接迁移容易导致服务占用或异常，建议先停止相关服务，或考虑卸载后重新安装到目标盘。",
                            running, names));
                    }
                    else
                    {
                        ElevateRisk(result, RiskLevel.Caution);
                        string names = string.Join("、", result.RelatedServices.Take(4).Select(s => s.ServiceName));
                        result.RiskReasons.Add(string.Format(
                            "检测到 {0} 个已注册但当前未运行的 Windows 服务（{1}），迁移前请确认相关软件已彻底关闭。",
                            result.RelatedServices.Count, names));
                    }
                }

                result.RunningProcesses = FindRunningProcessesInFolder(norm);
                if (result.RunningProcesses.Count > 0)
                {
                    ElevateRisk(result, RiskLevel.HighRisk);
                    string pnames = string.Join("、", result.RunningProcesses.Take(4).Select(p => p.ProcessName + "(PID:" + p.Pid + ")"));
                    result.RiskReasons.Add("检测到目录内有正在运行的进程：" + pnames + "。请先完全退出相关程序后再执行迁移。");
                }
            }

            if (result.NeedsElevation && result.Risk < RiskLevel.Caution)
            {
                ElevateRisk(result, RiskLevel.Caution);
                result.RiskReasons.Add("该路径属于系统程序目录，需要管理员权限才能完成权限保留复制与联接创建。");
            }

            if (result.Risk == RiskLevel.Safe && result.RiskReasons.Count == 0)
            {
                result.RiskReasons.Add("未发现红线规则、内部嵌套联接或关联运行服务，适合安全迁移。");
            }

            return result;
        }

        public static bool RequiresAdminPath(string normPath)
        {
            if (string.IsNullOrEmpty(normPath)) return false;
            string[] adminRoots =
            {
                @"C:\Program Files",
                @"C:\Program Files (x86)",
                @"C:\ProgramData",
                @"C:\Windows"
            };
            foreach (var root in adminRoots)
            {
                if (PathUtils.IsSameOrSubPathOf(normPath, root))
                    return true;
            }
            return false;
        }

        private static void EvaluatePathRules(string norm, SourceAnalysis result)
        {
            string userProf = PathUtils.NormalizePath(Environment.ExpandEnvironmentVariables("%USERPROFILE%"));
            string userRoaming = Path.Combine(userProf, @"AppData\Roaming");
            string userRoamingMs = Path.Combine(userRoaming, "Microsoft");
            string userLocal = Path.Combine(userProf, @"AppData\Local");

            // 1. Hard Blocked Red-lines
            if (PathUtils.IsSameOrSubPathOf(norm, @"C:\Windows"))
            {
                ElevateRisk(result, RiskLevel.Blocked);
                result.RiskReasons.Add("红线禁止：C:\\Windows（含 Installer、WinSxS、DriverStore、servicing\\LCU）严禁建立目录联接，否则会破坏系统更新与卸载机制。");
                return;
            }
            if (PathUtils.IsSameOrSubPathOf(norm, @"C:\System Volume Information") ||
                PathUtils.IsSameOrSubPathOf(norm, @"C:\Recovery") ||
                PathUtils.IsSameOrSubPathOf(norm, @"C:\$Recycle.Bin") ||
                PathUtils.IsSameOrSubPathOf(norm, @"C:\Program Files\WindowsApps"))
            {
                ElevateRisk(result, RiskLevel.Blocked);
                result.RiskReasons.Add("红线禁止：受保护的系统核心/UWP 应用容器目录，禁止迁移。");
                return;
            }
            if (PathUtils.PathsEqual(norm, @"C:\Program Files") ||
                PathUtils.PathsEqual(norm, @"C:\Program Files (x86)") ||
                PathUtils.PathsEqual(norm, @"C:\ProgramData") ||
                PathUtils.PathsEqual(norm, @"C:\Users") ||
                PathUtils.PathsEqual(norm, userProf) ||
                PathUtils.PathsEqual(norm, Path.Combine(userProf, "AppData")) ||
                PathUtils.PathsEqual(norm, userLocal) ||
                PathUtils.PathsEqual(norm, userRoaming))
            {
                ElevateRisk(result, RiskLevel.Blocked);
                result.RiskReasons.Add("红线禁止：不能直接整体联接顶层系统目录或整个 AppData\\Local / Roaming 根目录，请精确到具体软件子目录。");
                return;
            }
            if (PathUtils.IsSameOrSubPathOf(norm, userRoamingMs))
            {
                ElevateRisk(result, RiskLevel.Blocked);
                result.RiskReasons.Add("红线禁止：AppData\\Roaming\\Microsoft 包含 DPAPI 密钥（Protect）、凭据与证书，严禁联接或移动。");
                return;
            }

            // 2. High Risk System / Known Fragile Folders
            if (PathUtils.IsSameOrSubPathOf(norm, @"C:\Program Files\Microsoft Office") ||
                PathUtils.IsSameOrSubPathOf(norm, @"C:\Program Files (x86)\Microsoft Office") ||
                PathUtils.IsSameOrSubPathOf(norm, @"C:\ProgramData\Microsoft\ClickToRun"))
            {
                ElevateRisk(result, RiskLevel.HighRisk);
                result.RiskReasons.Add("高风险：Microsoft Office Click-to-Run 强依赖 C 盘原路径，联接后会导致更新失败或组件损坏。");
            }
            if (PathUtils.IsSameOrSubPathOf(norm, @"C:\Program Files (x86)\Microsoft\Edge") ||
                PathUtils.IsSameOrSubPathOf(norm, @"C:\Program Files (x86)\Microsoft\EdgeCore") ||
                PathUtils.IsSameOrSubPathOf(norm, @"C:\Program Files (x86)\Microsoft\EdgeWebView"))
            {
                ElevateRisk(result, RiskLevel.HighRisk);
                result.RiskReasons.Add("高风险：Edge / EdgeCore / EdgeWebView 之间依赖同卷 NTFS 硬链接共享文件，跨盘迁移会破坏硬链接并导致占用翻倍。");
            }
            if (PathUtils.IsSameOrSubPathOf(norm, @"C:\Program Files\NVIDIA Corporation") ||
                PathUtils.IsSameOrSubPathOf(norm, @"C:\Program Files (x86)\NVIDIA Corporation") ||
                PathUtils.IsSameOrSubPathOf(norm, @"C:\ProgramData\NVIDIA Corporation") ||
                PathUtils.IsSameOrSubPathOf(norm, @"C:\ProgramData\NVIDIA"))
            {
                ElevateRisk(result, RiskLevel.HighRisk);
                result.RiskReasons.Add("高风险：NVIDIA 程序与 ProgramData 目录包含大量内部符号链接与系统服务，迁移极易导致驱动控制面板或覆盖层异常。");
            }
            if (PathUtils.IsSameOrSubPathOf(norm, @"C:\Program Files\Google\Chrome") ||
                PathUtils.IsSameOrSubPathOf(norm, @"C:\Program Files (x86)\Google\Chrome"))
            {
                ElevateRisk(result, RiskLevel.HighRisk);
                result.RiskReasons.Add("高风险：Chrome 安装程序目录与自动更新器/沙箱绑定较紧（用户数据目录 AppData\\Local\\Google\\Chrome 则可安全迁移）。");
            }
            if (PathUtils.IsSameOrSubPathOf(norm, @"C:\ProgramData\Package Cache") ||
                PathUtils.IsSameOrSubPathOf(norm, @"C:\Program Files\dotnet") ||
                PathUtils.IsSameOrSubPathOf(norm, @"C:\Program Files\AntiCheatExpert"))
            {
                ElevateRisk(result, RiskLevel.HighRisk);
                result.RiskReasons.Add("高风险：该目录属于安装包缓存、运行时或内核级反作弊驱动目录，不建议通过目录联接迁移。");
            }

            // 3. Caution: AppData\Roaming subfolder note (HiBit split-path lesson!)
            if (PathUtils.IsSubPathOf(norm, userRoaming))
            {
                string envAppData = PathUtils.NormalizePath(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
                if (!PathUtils.PathsEqual(envAppData, userRoaming))
                {
                    ElevateRisk(result, RiskLevel.Caution);
                    result.RiskReasons.Add(string.Format(
                        "特别提示：您的系统 %APPDATA% 已重定向到「{0}」。仍写入 C 盘 Roaming 的软件通常是硬编码路径的便携版程序，联接后请勿点击软件自带的「清理并退出」类功能，以免路径冲突删毁联接目标。",
                        envAppData));
                }
            }
        }

        private static void ElevateRisk(SourceAnalysis analysis, RiskLevel level)
        {
            if (level > analysis.Risk)
                analysis.Risk = level;
        }

        private static List<ServiceHit> FindServicesInFolder(string folderPath)
        {
            var hits = new List<ServiceHit>();
            try
            {
                var statusMap = new Dictionary<string, ServiceControllerStatus>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    foreach (var sc in ServiceController.GetServices())
                    {
                        statusMap[sc.ServiceName] = sc.Status;
                        sc.Dispose();
                    }
                }
                catch { }

                using (var rootKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services"))
                {
                    if (rootKey == null) return hits;
                    foreach (var svcName in rootKey.GetSubKeyNames())
                    {
                        try
                        {
                            using (var sk = rootKey.OpenSubKey(svcName))
                            {
                                if (sk == null) continue;
                                var rawImg = sk.GetValue("ImagePath") as string;
                                if (string.IsNullOrWhiteSpace(rawImg)) continue;

                                string exePath = ExtractExePath(rawImg);
                                if (!string.IsNullOrEmpty(exePath) && PathUtils.IsSameOrSubPathOf(exePath, folderPath))
                                {
                                    ServiceControllerStatus st;
                                    bool hasSt = statusMap.TryGetValue(svcName, out st);
                                    bool running = hasSt && (st == ServiceControllerStatus.Running || st == ServiceControllerStatus.StartPending);
                                    hits.Add(new ServiceHit
                                    {
                                        ServiceName = svcName,
                                        DisplayName = (sk.GetValue("DisplayName") as string) ?? svcName,
                                        Status = hasSt ? st.ToString() : "Unknown",
                                        IsRunning = running
                                    });
                                }
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
            return hits;
        }

        private static string ExtractExePath(string rawCommand)
        {
            string s = Environment.ExpandEnvironmentVariables(rawCommand.Trim());
            if (s.StartsWith(@"\??\", StringComparison.Ordinal)) s = s.Substring(4);
            if (s.StartsWith("\""))
            {
                int end = s.IndexOf('"', 1);
                if (end > 1) return PathUtils.NormalizePath(s.Substring(1, end - 1));
            }
            int exeIdx = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exeIdx > 0)
            {
                return PathUtils.NormalizePath(s.Substring(0, exeIdx + 4));
            }
            int sp = s.IndexOf(' ');
            return PathUtils.NormalizePath(sp > 0 ? s.Substring(0, sp) : s);
        }

        private static List<ProcessHit> FindRunningProcessesInFolder(string folderPath)
        {
            var hits = new List<ProcessHit>();
            Process[] procs;
            try { procs = Process.GetProcesses(); }
            catch { return hits; }

            foreach (var p in procs)
            {
                try
                {
                    IntPtr h = OpenProcess(QueryLimitedInfo, false, p.Id);
                    if (h != IntPtr.Zero)
                    {
                        try
                        {
                            var sb = new StringBuilder(1024);
                            int len = sb.Capacity;
                            if (QueryFullProcessImageNameW(h, 0, sb, ref len))
                            {
                                string exe = PathUtils.NormalizePath(sb.ToString());
                                if (PathUtils.IsSameOrSubPathOf(exe, folderPath))
                                {
                                    hits.Add(new ProcessHit
                                    {
                                        Pid = p.Id,
                                        ProcessName = p.ProcessName,
                                        ExePath = exe
                                    });
                                }
                            }
                        }
                        finally
                        {
                            CloseHandle(h);
                        }
                    }
                }
                catch { }
                finally
                {
                    try { p.Dispose(); } catch { }
                }
            }
            return hits;
        }
    }
}
