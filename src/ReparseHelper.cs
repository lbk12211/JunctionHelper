using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace JunctionHelper
{
    public class ReparseInfo
    {
        public bool IsReparsePoint { get; set; }
        public string LinkType { get; set; }
        public string TargetPath { get; set; }
    }

    public static class ReparseHelper
    {
        private const uint AccessWrite = 0x40000000;
        private const uint ShareAll = 0x00000007;
        private const uint OpenExisting = 3;
        private const uint FlagsReparseDir = 0x02200000; // BACKUP_SEMANTICS | OPEN_REPARSE_POINT

        private const uint CtlSetReparse = 0x000900A4;
        private const uint CtlGetReparse = 0x000900A8;
        private const uint TagMountPoint = 0xA0000003;
        private const uint TagSymlink = 0xA000000C;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(
            string fileName,
            uint desiredAccess,
            uint shareMode,
            IntPtr securityAttrs,
            uint creationDisposition,
            uint flagsAndAttributes,
            IntPtr templateHandle);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(
            SafeFileHandle deviceHandle,
            uint ioControlCode,
            byte[] inBuffer,
            int inBufferSize,
            byte[] outBuffer,
            int outBufferSize,
            out int bytesReturned,
            IntPtr overlapped);

        public static bool IsReparsePoint(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            try
            {
                if (!Directory.Exists(path) && !File.Exists(path)) return false;
                var attr = File.GetAttributes(path);
                return (attr & FileAttributes.ReparsePoint) != 0;
            }
            catch
            {
                return false;
            }
        }

        public static ReparseInfo QueryReparse(string path)
        {
            var info = new ReparseInfo { IsReparsePoint = false, LinkType = "", TargetPath = "" };
            if (!IsReparsePoint(path)) return info;
            info.IsReparsePoint = true;
            info.LinkType = "ReparsePoint";

            using (var handle = CreateFileW(path, 0, ShareAll, IntPtr.Zero, OpenExisting, FlagsReparseDir, IntPtr.Zero))
            {
                if (handle.IsInvalid) return info;

                byte[] buffer = new byte[16384];
                int returned;
                if (!DeviceIoControl(handle, CtlGetReparse, null, 0, buffer, buffer.Length, out returned, IntPtr.Zero))
                    return info;

                if (returned < 16) return info;

                uint tag = BitConverter.ToUInt32(buffer, 0);
                ushort subOffset = BitConverter.ToUInt16(buffer, 8);
                ushort subLen = BitConverter.ToUInt16(buffer, 10);
                ushort printOffset = BitConverter.ToUInt16(buffer, 12);
                ushort printLen = BitConverter.ToUInt16(buffer, 14);

                int pathBase;
                if (tag == TagMountPoint)
                {
                    info.LinkType = "Junction";
                    pathBase = 16;
                }
                else if (tag == TagSymlink)
                {
                    info.LinkType = "Symlink";
                    pathBase = 20;
                }
                else
                {
                    info.LinkType = "Other(0x" + tag.ToString("X8") + ")";
                    return info;
                }

                string target = "";
                if (printLen > 0 && pathBase + printOffset + printLen <= returned)
                {
                    target = Encoding.Unicode.GetString(buffer, pathBase + printOffset, printLen);
                }
                if (string.IsNullOrEmpty(target) && subLen > 0 && pathBase + subOffset + subLen <= returned)
                {
                    target = Encoding.Unicode.GetString(buffer, pathBase + subOffset, subLen);
                }

                if (target.StartsWith(@"\??\", StringComparison.Ordinal))
                    target = target.Substring(4);
                else if (target.StartsWith(@"\\?\", StringComparison.Ordinal))
                    target = target.Substring(4);

                info.TargetPath = PathUtils.NormalizePath(target);
                return info;
            }
        }

        public static void CreateJunction(string junctionPath, string targetPath)
        {
            string normJunction = PathUtils.NormalizePath(junctionPath);
            string normTarget = PathUtils.NormalizePath(targetPath);

            if (!Directory.Exists(normTarget))
                throw new DirectoryNotFoundException("目标目录不存在: " + normTarget);

            bool createdEmpty = false;
            if (!Directory.Exists(normJunction))
            {
                Directory.CreateDirectory(normJunction);
                createdEmpty = true;
            }
            else if (IsReparsePoint(normJunction))
            {
                throw new IOException("源路径已经是一个联接或符号链接: " + normJunction);
            }
            else if (Directory.GetFileSystemEntries(normJunction).Length > 0)
            {
                throw new IOException("源目录非空，无法直接创建联接: " + normJunction);
            }

            try
            {
                string subName = @"\??\" + normTarget;
                string printName = normTarget;
                byte[] subBytes = Encoding.Unicode.GetBytes(subName);
                byte[] printBytes = Encoding.Unicode.GetBytes(printName);

                int dataLen = 8 + subBytes.Length + 2 + printBytes.Length + 2;
                byte[] packet = new byte[8 + dataLen];

                Buffer.BlockCopy(BitConverter.GetBytes(TagMountPoint), 0, packet, 0, 4);
                Buffer.BlockCopy(BitConverter.GetBytes((ushort)dataLen), 0, packet, 4, 2);
                Buffer.BlockCopy(BitConverter.GetBytes((ushort)0), 0, packet, 6, 2);
                Buffer.BlockCopy(BitConverter.GetBytes((ushort)0), 0, packet, 8, 2);
                Buffer.BlockCopy(BitConverter.GetBytes((ushort)subBytes.Length), 0, packet, 10, 2);
                Buffer.BlockCopy(BitConverter.GetBytes((ushort)(subBytes.Length + 2)), 0, packet, 12, 2);
                Buffer.BlockCopy(BitConverter.GetBytes((ushort)printBytes.Length), 0, packet, 14, 2);

                Buffer.BlockCopy(subBytes, 0, packet, 16, subBytes.Length);
                Buffer.BlockCopy(printBytes, 0, packet, 16 + subBytes.Length + 2, printBytes.Length);

                using (var handle = CreateFileW(normJunction, AccessWrite, ShareAll, IntPtr.Zero, OpenExisting, FlagsReparseDir, IntPtr.Zero))
                {
                    if (handle.IsInvalid)
                    {
                        int err = Marshal.GetLastWin32Error();
                        throw new Win32Exception(err, "打开目录句柄失败 (错误码 " + err + ")，可能需要管理员权限。");
                    }

                    int returned;
                    bool ok = DeviceIoControl(handle, CtlSetReparse, packet, packet.Length, null, 0, out returned, IntPtr.Zero);
                    if (!ok)
                    {
                        int err = Marshal.GetLastWin32Error();
                        throw new Win32Exception(err, "写入目录联接重解析点失败 (错误码 " + err + ")。");
                    }
                }
            }
            catch
            {
                if (createdEmpty)
                {
                    try { Directory.Delete(normJunction, false); } catch { }
                }
                throw;
            }
        }

        public static void RemoveJunctionOnly(string junctionPath)
        {
            string norm = PathUtils.NormalizePath(junctionPath);
            if (!IsReparsePoint(norm))
                throw new InvalidOperationException("该路径不是目录联接，已拒绝删除以防误删实体数据: " + norm);

            // Directory.Delete(path, false) removes ONLY the reparse point itself
            Directory.Delete(norm, false);
        }

        public static Tuple<string, string> FindAncestorReparse(string path)
        {
            string norm = PathUtils.NormalizePath(path);
            if (string.IsNullOrEmpty(norm)) return null;

            string cur = Path.GetDirectoryName(norm);
            while (!string.IsNullOrEmpty(cur) && !PathUtils.IsDriveRoot(cur))
            {
                if (IsReparsePoint(cur))
                {
                    var q = QueryReparse(cur);
                    return Tuple.Create(cur, q.TargetPath);
                }
                cur = Path.GetDirectoryName(cur);
            }
            return null;
        }

        public static FolderStats MeasurePhysicalFolder(string rootPath, CancellationToken token)
        {
            var stats = new FolderStats();
            if (string.IsNullOrEmpty(rootPath) || !Directory.Exists(rootPath))
                return stats;

            var stack = new Stack<string>();
            stack.Push(rootPath);

            while (stack.Count > 0)
            {
                if (token.IsCancellationRequested) break;
                string dir = stack.Pop();

                string[] files;
                try { files = Directory.GetFiles(dir); }
                catch { stats.AccessDeniedCount++; continue; }

                foreach (var f in files)
                {
                    if (token.IsCancellationRequested) break;
                    try
                    {
                        var fi = new FileInfo(f);
                        stats.FileCount++;
                        stats.TotalBytes += fi.Length;
                    }
                    catch { stats.AccessDeniedCount++; }
                }

                string[] subs;
                try { subs = Directory.GetDirectories(dir); }
                catch { stats.AccessDeniedCount++; continue; }

                foreach (var sub in subs)
                {
                    if (token.IsCancellationRequested) break;
                    try
                    {
                        var attr = File.GetAttributes(sub);
                        if ((attr & FileAttributes.ReparsePoint) != 0)
                        {
                            stats.NestedReparsePoints.Add(sub);
                        }
                        else
                        {
                            stats.FolderCount++;
                            stack.Push(sub);
                        }
                    }
                    catch { stats.AccessDeniedCount++; }
                }
            }

            return stats;
        }

        public static void SafeDeletePhysicalDirectory(string dirPath)
        {
            if (string.IsNullOrEmpty(dirPath) || !Directory.Exists(dirPath)) return;

            // Never descend into a reparse point at top level
            if (IsReparsePoint(dirPath))
            {
                Directory.Delete(dirPath, false);
                return;
            }

            foreach (var f in Directory.GetFiles(dirPath))
            {
                try
                {
                    File.SetAttributes(f, FileAttributes.Normal);
                }
                catch { }
                File.Delete(f);
            }

            foreach (var sub in Directory.GetDirectories(dirPath))
            {
                if (IsReparsePoint(sub))
                {
                    Directory.Delete(sub, false);
                }
                else
                {
                    SafeDeletePhysicalDirectory(sub);
                }
            }

            try
            {
                File.SetAttributes(dirPath, FileAttributes.Normal);
            }
            catch { }
            Directory.Delete(dirPath, false);
        }

        public static List<ExistingJunctionItem> ScanOffDriveJunctions(IEnumerable<string> roots, int maxDepth, CancellationToken token)
        {
            var results = new List<ExistingJunctionItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var rawRoot in roots)
            {
                if (token.IsCancellationRequested) break;
                string root = PathUtils.NormalizePath(Environment.ExpandEnvironmentVariables(rawRoot ?? ""));
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;

                WalkJunctions(root, 0, maxDepth, results, seen, token);
            }

            results.Sort((a, b) => string.Compare(a.SourcePath, b.SourcePath, StringComparison.OrdinalIgnoreCase));
            return results;
        }

        private static void WalkJunctions(string dir, int depth, int maxDepth, List<ExistingJunctionItem> results, HashSet<string> seen, CancellationToken token)
        {
            if (depth > maxDepth || token.IsCancellationRequested) return;
            string[] subs;
            try { subs = Directory.GetDirectories(dir); }
            catch { return; }

            foreach (var s in subs)
            {
                if (token.IsCancellationRequested) return;
                try
                {
                    var attr = File.GetAttributes(s);
                    if ((attr & FileAttributes.ReparsePoint) != 0)
                    {
                        var info = QueryReparse(s);
                        if (!string.IsNullOrEmpty(info.TargetPath) &&
                            info.TargetPath.Length >= 2 &&
                            info.TargetPath[1] == ':' &&
                            !string.Equals(s.Substring(0, 1), info.TargetPath.Substring(0, 1), StringComparison.OrdinalIgnoreCase))
                        {
                            if (seen.Add(s))
                            {
                                bool exists = Directory.Exists(info.TargetPath);
                                results.Add(new ExistingJunctionItem
                                {
                                    SourcePath = s,
                                    TargetPath = info.TargetPath,
                                    LinkType = info.LinkType,
                                    TargetExists = exists,
                                    StatusText = exists ? "正常" : "目标丢失",
                                    SizeText = exists ? "计算中..." : "--",
                                    TargetBytes = -1
                                });
                            }
                        }
                    }
                    else if (depth < maxDepth)
                    {
                        WalkJunctions(s, depth + 1, maxDepth, results, seen, token);
                    }
                }
                catch { }
            }
        }
    }
}
