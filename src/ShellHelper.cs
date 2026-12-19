using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Principal;
using System.Text;

namespace JunctionHelper
{
    public static class ShellHelper
    {
        public static bool IsElevated()
        {
            try
            {
                using (var id = WindowsIdentity.GetCurrent())
                {
                    var principal = new WindowsPrincipal(id);
                    return principal.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch
            {
                return false;
            }
        }

        public static bool RestartAsAdmin(string sourcePath, string targetPath, bool linkOnly)
        {
            try
            {
                string exe = Assembly.GetEntryAssembly().Location;
                var args = new StringBuilder();
                if (!string.IsNullOrWhiteSpace(sourcePath))
                    args.AppendFormat("--source \"{0}\" ", sourcePath.TrimEnd('\\'));
                if (!string.IsNullOrWhiteSpace(targetPath))
                    args.AppendFormat("--target \"{0}\" ", targetPath.TrimEnd('\\'));
                if (linkOnly)
                    args.Append("--linkonly ");

                var psi = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = args.ToString().Trim(),
                    UseShellExecute = true,
                    Verb = "runas"
                };
                Process.Start(psi);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static string GetSendToShortcutPath()
        {
            string sendTo = Environment.GetFolderPath(Environment.SpecialFolder.SendTo);
            return Path.Combine(sendTo, "目录联接助手.lnk");
        }

        public static bool IsSendToInstalled()
        {
            return File.Exists(GetSendToShortcutPath());
        }

        public static void CreateShortcut(string shortcutPath, string targetExe, string description)
        {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null)
                throw new InvalidOperationException("系统缺少 WScript.Shell 组件，无法创建快捷方式。");

            object shell = Activator.CreateInstance(shellType);
            object sc = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { shortcutPath });
            Type scType = sc.GetType();
            scType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { targetExe });
            scType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { Path.GetDirectoryName(targetExe) });
            scType.InvokeMember("Description", BindingFlags.SetProperty, null, sc, new object[] { description });
            scType.InvokeMember("IconLocation", BindingFlags.SetProperty, null, sc, new object[] { targetExe + ",0" });
            scType.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
        }

        public static void InstallSendTo()
        {
            string exe = Assembly.GetEntryAssembly().Location;
            CreateShortcut(GetSendToShortcutPath(), exe, "快速将该文件夹迁移并创建目录联接");
        }

        public static void RemoveSendTo()
        {
            string p = GetSendToShortcutPath();
            if (File.Exists(p))
                File.Delete(p);
        }

        public static void OpenInExplorer(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                if (Directory.Exists(path))
                    Process.Start("explorer.exe", "\"" + path + "\"");
                else if (File.Exists(path))
                    Process.Start("explorer.exe", "/select,\"" + path + "\"");
            }
            catch { }
        }

        public static string GetDriveSpaceSummary()
        {
            var parts = new List<string>();
            try
            {
                foreach (var di in DriveInfo.GetDrives())
                {
                    if (di.DriveType == DriveType.Fixed && di.IsReady)
                    {
                        string name = di.Name.TrimEnd('\\');
                        parts.Add(string.Format("{0} 可用 {1}/{2}",
                            name,
                            PathUtils.FormatBytes(di.AvailableFreeSpace),
                            PathUtils.FormatBytes(di.TotalSize)));
                    }
                }
            }
            catch { }
            return string.Join("   |   ", parts);
        }

        public static List<string> GetFixedDriveLetters()
        {
            var list = new List<string>();
            try
            {
                foreach (var di in DriveInfo.GetDrives())
                {
                    if (di.DriveType == DriveType.Fixed && di.IsReady)
                        list.Add(di.Name.Substring(0, 1).ToUpperInvariant());
                }
            }
            catch { }
            return list;
        }
    }
}
