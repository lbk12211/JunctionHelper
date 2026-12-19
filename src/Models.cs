using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace JunctionHelper
{
    public class MappingRule
    {
        public string Name { get; set; }
        public string SourcePrefix { get; set; }
        public string TargetPrefix { get; set; }
        public bool Enabled { get; set; }

        public MappingRule()
        {
            Name = "";
            SourcePrefix = "";
            TargetPrefix = "";
            Enabled = true;
        }
    }

    public class AppConfig
    {
        public string DefaultFallbackDrive { get; set; }
        public int ScanMaxDepth { get; set; }
        public bool AutoDeleteBackupAfterVerify { get; set; }
        public List<MappingRule> MappingRules { get; set; }
        public List<string> ScanRoots { get; set; }

        public AppConfig()
        {
            DefaultFallbackDrive = "D";
            ScanMaxDepth = 4;
            AutoDeleteBackupAfterVerify = true;
            MappingRules = new List<MappingRule>();
            ScanRoots = new List<string>();
        }

        public static AppConfig CreateDefault()
        {
            var cfg = new AppConfig();
            cfg.MappingRules = new List<MappingRule>
            {
                new MappingRule { Name = "Program Files → D盘", SourcePrefix = @"C:\Program Files", TargetPrefix = @"D:\Program Files", Enabled = true },
                new MappingRule { Name = "Program Files (x86) → D盘", SourcePrefix = @"C:\Program Files (x86)", TargetPrefix = @"D:\Program Files (x86)", Enabled = true },
                new MappingRule { Name = "ProgramData → D盘", SourcePrefix = @"C:\ProgramData", TargetPrefix = @"D:\ProgramData", Enabled = true },
                new MappingRule { Name = @"AppData\Local → E:\Local", SourcePrefix = @"%USERPROFILE%\AppData\Local", TargetPrefix = @"E:\Local", Enabled = true },
                new MappingRule { Name = @"AppData\LocalLow → E:\LocalLow", SourcePrefix = @"%USERPROFILE%\AppData\LocalLow", TargetPrefix = @"E:\LocalLow", Enabled = true },
                new MappingRule { Name = @"AppData\Roaming → E:\Roaming", SourcePrefix = @"%USERPROFILE%\AppData\Roaming", TargetPrefix = @"E:\Roaming", Enabled = true },
                new MappingRule { Name = @"用户目录缓存/点目录 → E:\Local", SourcePrefix = @"%USERPROFILE%", TargetPrefix = @"E:\Local", Enabled = true }
            };
            cfg.ScanRoots = new List<string>
            {
                @"C:\Program Files",
                @"C:\Program Files (x86)",
                @"C:\ProgramData",
                @"%USERPROFILE%"
            };
            return cfg;
        }

        public static string GetAppDirectory()
        {
            string loc = typeof(AppConfig).Assembly.Location;
            if (!string.IsNullOrEmpty(loc))
            {
                string dir = Path.GetDirectoryName(loc);
                if (!string.IsNullOrEmpty(dir)) return dir;
            }
            return AppDomain.CurrentDomain.BaseDirectory;
        }

        public static string GetConfigPath()
        {
            return Path.Combine(GetAppDirectory(), "rules.json");
        }

        public static string GetHistoryPath()
        {
            return Path.Combine(GetAppDirectory(), "history.log");
        }

        public static AppConfig Load()
        {
            string path = GetConfigPath();
            if (!File.Exists(path))
            {
                var def = CreateDefault();
                def.Save();
                return def;
            }
            try
            {
                string json = File.ReadAllText(path, Encoding.UTF8);
                var ser = new JavaScriptSerializer();
                var cfg = ser.Deserialize<AppConfig>(json);
                if (cfg == null) return CreateDefault();
                if (cfg.MappingRules == null) cfg.MappingRules = new List<MappingRule>();
                if (cfg.ScanRoots == null || cfg.ScanRoots.Count == 0) cfg.ScanRoots = CreateDefault().ScanRoots;
                if (cfg.ScanMaxDepth < 1 || cfg.ScanMaxDepth > 8) cfg.ScanMaxDepth = 4;
                if (string.IsNullOrWhiteSpace(cfg.DefaultFallbackDrive)) cfg.DefaultFallbackDrive = "D";
                return cfg;
            }
            catch
            {
                return CreateDefault();
            }
        }

        public void Save()
        {
            string path = GetConfigPath();
            var ser = new JavaScriptSerializer();
            string raw = ser.Serialize(this);
            File.WriteAllText(path, FormatJson(raw), new UTF8Encoding(false));
        }

        public TargetSuggestion SuggestTarget(string sourcePath)
        {
            string norm = PathUtils.NormalizePath(sourcePath);
            if (string.IsNullOrEmpty(norm))
                return new TargetSuggestion { TargetPath = "", MatchedRuleName = "未选择路径" };

            // Sort enabled rules by expanded SourcePrefix length descending (most specific wins)
            var candidates = MappingRules
                .Where(r => r != null && r.Enabled && !string.IsNullOrWhiteSpace(r.SourcePrefix) && !string.IsNullOrWhiteSpace(r.TargetPrefix))
                .Select(r => new
                {
                    Rule = r,
                    ExpandedSrc = PathUtils.NormalizePath(Environment.ExpandEnvironmentVariables(r.SourcePrefix)),
                    ExpandedDst = PathUtils.NormalizePath(Environment.ExpandEnvironmentVariables(r.TargetPrefix))
                })
                .OrderByDescending(x => x.ExpandedSrc.Length)
                .ToList();

            foreach (var c in candidates)
            {
                if (PathUtils.IsSubPathOf(norm, c.ExpandedSrc))
                {
                    string rel = norm.Substring(c.ExpandedSrc.Length).TrimStart('\\');
                    string target = string.IsNullOrEmpty(rel) ? c.ExpandedDst : Path.Combine(c.ExpandedDst, rel);
                    return new TargetSuggestion
                    {
                        TargetPath = PathUtils.NormalizePath(target),
                        MatchedRuleName = string.IsNullOrWhiteSpace(c.Rule.Name) ? (c.Rule.SourcePrefix + " → " + c.Rule.TargetPrefix) : c.Rule.Name
                    };
                }
            }

            // Fallback: swap drive letter to DefaultFallbackDrive
            string fallbackDrive = (DefaultFallbackDrive ?? "D").Trim().TrimEnd(':').ToUpperInvariant();
            if (norm.Length >= 3 && norm[1] == ':')
            {
                string srcDrive = norm.Substring(0, 1).ToUpperInvariant();
                if (srcDrive == fallbackDrive)
                    fallbackDrive = srcDrive == "D" ? "E" : "D";
                return new TargetSuggestion
                {
                    TargetPath = fallbackDrive + norm.Substring(1),
                    MatchedRuleName = "默认回退规则 (映射到 " + fallbackDrive + " 盘)"
                };
            }

            return new TargetSuggestion { TargetPath = "", MatchedRuleName = "请手动指定目标路径" };
        }

        public string SwitchTargetDrive(string sourcePath, string currentTarget, string driveLetter)
        {
            string d = (driveLetter ?? "D").Trim().TrimEnd(':').ToUpperInvariant();
            string normSrc = PathUtils.NormalizePath(sourcePath);

            // If switching to E for AppData\Local, preserve user's E:\Local habit
            string userLocal = PathUtils.NormalizePath(Environment.ExpandEnvironmentVariables(@"%USERPROFILE%\AppData\Local"));
            string userLocalLow = PathUtils.NormalizePath(Environment.ExpandEnvironmentVariables(@"%USERPROFILE%\AppData\LocalLow"));
            string userRoaming = PathUtils.NormalizePath(Environment.ExpandEnvironmentVariables(@"%USERPROFILE%\AppData\Roaming"));
            string userProf = PathUtils.NormalizePath(Environment.ExpandEnvironmentVariables(@"%USERPROFILE%"));

            if (!string.IsNullOrEmpty(normSrc))
            {
                if (PathUtils.IsSubPathOf(normSrc, userLocal))
                {
                    string rel = normSrc.Substring(userLocal.Length).TrimStart('\\');
                    return Path.Combine(d + @":\Local", rel);
                }
                if (PathUtils.IsSubPathOf(normSrc, userLocalLow))
                {
                    string rel = normSrc.Substring(userLocalLow.Length).TrimStart('\\');
                    return Path.Combine(d + @":\LocalLow", rel);
                }
                if (PathUtils.IsSubPathOf(normSrc, userRoaming))
                {
                    string rel = normSrc.Substring(userRoaming.Length).TrimStart('\\');
                    return Path.Combine(d + @":\Roaming", rel);
                }
                if (PathUtils.IsSubPathOf(normSrc, userProf) && d == "E")
                {
                    string rel = normSrc.Substring(userProf.Length).TrimStart('\\');
                    return Path.Combine(d + @":\Local", rel);
                }
                if (normSrc.Length >= 3 && normSrc[1] == ':')
                {
                    return d + normSrc.Substring(1);
                }
            }

            string normTgt = PathUtils.NormalizePath(currentTarget);
            if (!string.IsNullOrEmpty(normTgt) && normTgt.Length >= 3 && normTgt[1] == ':')
            {
                return d + normTgt.Substring(1);
            }
            return d + @":\";
        }

        private static string FormatJson(string json)
        {
            var sb = new StringBuilder();
            bool inString = false;
            int indent = 0;
            for (int i = 0; i < json.Length; i++)
            {
                char ch = json[i];
                if (ch == '"' && (i == 0 || json[i - 1] != '\\'))
                {
                    inString = !inString;
                    sb.Append(ch);
                }
                else if (inString)
                {
                    sb.Append(ch);
                }
                else if (ch == '{' || ch == '[')
                {
                    sb.Append(ch);
                    sb.AppendLine();
                    indent++;
                    sb.Append(' ', indent * 2);
                }
                else if (ch == '}' || ch == ']')
                {
                    sb.AppendLine();
                    indent = Math.Max(0, indent - 1);
                    sb.Append(' ', indent * 2);
                    sb.Append(ch);
                }
                else if (ch == ',')
                {
                    sb.Append(ch);
                    sb.AppendLine();
                    sb.Append(' ', indent * 2);
                }
                else if (ch == ':')
                {
                    sb.Append(": ");
                }
                else if (!char.IsWhiteSpace(ch))
                {
                    sb.Append(ch);
                }
            }
            return sb.ToString();
        }
    }

    public class TargetSuggestion
    {
        public string TargetPath { get; set; }
        public string MatchedRuleName { get; set; }
    }

    public enum RiskLevel
    {
        Safe = 0,
        Caution = 1,
        HighRisk = 2,
        Blocked = 3
    }

    public class ServiceHit
    {
        public string ServiceName { get; set; }
        public string DisplayName { get; set; }
        public string Status { get; set; }
        public bool IsRunning { get; set; }
    }

    public class ProcessHit
    {
        public int Pid { get; set; }
        public string ProcessName { get; set; }
        public string ExePath { get; set; }
    }

    public class FolderStats
    {
        public long TotalBytes { get; set; }
        public long FileCount { get; set; }
        public long FolderCount { get; set; }
        public List<string> NestedReparsePoints { get; set; }
        public int AccessDeniedCount { get; set; }

        public FolderStats()
        {
            NestedReparsePoints = new List<string>();
        }
    }

    public class SourceAnalysis
    {
        public string NormalizedSource { get; set; }
        public bool Exists { get; set; }
        public bool IsDirectory { get; set; }
        public bool IsReparsePoint { get; set; }
        public string ReparseType { get; set; }
        public string ReparseTarget { get; set; }
        public string AncestorReparsePath { get; set; }
        public string AncestorReparseTarget { get; set; }
        public bool NeedsElevation { get; set; }
        public RiskLevel Risk { get; set; }
        public List<string> RiskReasons { get; set; }
        public FolderStats Stats { get; set; }
        public List<ServiceHit> RelatedServices { get; set; }
        public List<ProcessHit> RunningProcesses { get; set; }

        public SourceAnalysis()
        {
            RiskReasons = new List<string>();
            Stats = new FolderStats();
            RelatedServices = new List<ServiceHit>();
            RunningProcesses = new List<ProcessHit>();
        }
    }

    public class ExistingJunctionItem
    {
        public string StatusText { get; set; }
        public bool TargetExists { get; set; }
        public string LinkType { get; set; }
        public string SourcePath { get; set; }
        public string TargetPath { get; set; }
        public string SizeText { get; set; }
        public long TargetBytes { get; set; }
    }

    public static class PathUtils
    {
        public static string NormalizePath(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = raw.Trim().Trim('"').Trim();
            if (string.IsNullOrEmpty(s)) return "";
            try
            {
                s = Environment.ExpandEnvironmentVariables(s);
                s = s.Replace('/', '\\');
                s = Path.GetFullPath(s);
                if (s.Length > 3 && s.EndsWith("\\"))
                    s = s.TrimEnd('\\');
                return s;
            }
            catch
            {
                return s.TrimEnd('\\');
            }
        }

        public static bool IsDriveRoot(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string p = NormalizePath(path);
            return p.Length == 3 && p[1] == ':' && p[2] == '\\';
        }

        public static bool PathsEqual(string a, string b)
        {
            return string.Equals(NormalizePath(a), NormalizePath(b), StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsSubPathOf(string child, string parent)
        {
            string c = NormalizePath(child);
            string p = NormalizePath(parent);
            if (string.IsNullOrEmpty(c) || string.IsNullOrEmpty(p)) return false;
            if (!p.EndsWith("\\")) p += "\\";
            return c.StartsWith(p, StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsSameOrSubPathOf(string path, string root)
        {
            return PathsEqual(path, root) || IsSubPathOf(path, root);
        }

        public static string FormatBytes(long bytes)
        {
            if (bytes < 0) return "未知";
            if (bytes < 1024) return bytes + " B";
            double kb = bytes / 1024.0;
            if (kb < 1024) return kb.ToString("0.0") + " KB";
            double mb = kb / 1024.0;
            if (mb < 1024) return mb.ToString("0.0") + " MB";
            double gb = mb / 1024.0;
            return gb.ToString("0.00") + " GB";
        }
    }
}
