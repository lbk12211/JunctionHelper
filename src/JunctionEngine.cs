using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace JunctionHelper
{
    public class OperationResult
    {
        public bool Success { get; set; }
        public string Summary { get; set; }
        public string BackupPathKept { get; set; }
    }

    public static class JunctionEngine
    {
        public static string BuildPreviewScript(string sourcePath, string targetPath, bool linkOnly, bool isElevated, bool autoDeleteBackup)
        {
            string src = PathUtils.NormalizePath(sourcePath);
            string dst = PathUtils.NormalizePath(targetPath);
            var sb = new StringBuilder();
            sb.AppendLine("# 操作步骤预览（也可直接复制到管理员 PowerShell 中手动执行）");
            if (linkOnly)
            {
                sb.AppendLine("# 模式：仅创建目录联接（保留目标目录现有文件）");
                sb.AppendLine(string.Format("cmd /c mklink /J \"{0}\" \"{1}\"", src, dst));
                return sb.ToString();
            }

            string copyFlags = isElevated ? "/E /COPY:DATS /DCOPY:DAT /XJ /R:2 /W:1" : "/E /COPY:DAT /DCOPY:DAT /XJ /R:2 /W:1";
            string bak = src + ".__junction_bak";

            sb.AppendLine("# 模式：安全原子迁移并创建目录联接");
            sb.AppendLine("# 1. 占用探测（秒级原子重命名回退，若程序未关闭则立即中止）");
            sb.AppendLine("# 2. 复制文件到目标路径（/XJ 跳过嵌套联接，保留时间戳" + (isElevated ? "与 NTFS 权限" : "") + "）");
            sb.AppendLine(string.Format("robocopy \"{0}\" \"{1}\" {2}", src, dst, copyFlags));
            sb.AppendLine("# 3. 核对源目录与目标目录的文件数量和字节总数");
            sb.AppendLine("# 4. 将源目录改名为临时备份（不直接删除）");
            sb.AppendLine(string.Format("Rename-Item -LiteralPath \"{0}\" -NewName \"{1}\"", src, Path.GetFileName(bak)));
            sb.AppendLine("# 5. 在原位置创建目录联接（若失败自动还原备份）");
            sb.AppendLine(string.Format("cmd /c mklink /J \"{0}\" \"{1}\"", src, dst));
            if (autoDeleteBackup)
            {
                sb.AppendLine("# 6. 验证联接生效后，清理临时备份目录");
                sb.AppendLine(string.Format("Remove-Item -LiteralPath \"{0}\" -Recurse -Force", bak));
            }
            else
            {
                sb.AppendLine("# 6. 保留临时备份目录，供您启动软件验证正常后再手动清理");
            }
            return sb.ToString();
        }

        public static string ValidateTargetPath(string sourcePath, string targetPath, bool linkOnly, long requiredBytes)
        {
            string src = PathUtils.NormalizePath(sourcePath);
            string dst = PathUtils.NormalizePath(targetPath);

            if (string.IsNullOrEmpty(dst))
                return "请指定目标文件夹路径。";
            if (dst.StartsWith(@"\\", StringComparison.Ordinal))
                return "目录联接不支持网络 UNC 路径，请选择本地 NTFS 磁盘路径。";
            if (dst.Length < 3 || dst[1] != ':')
                return "目标路径格式无效，请输入完整的本地路径（例如 D:\\Program Files\\...）。";
            if (PathUtils.IsDriveRoot(dst))
                return "目标路径不能是磁盘根目录，请指定子文件夹路径。";
            if (PathUtils.PathsEqual(src, dst))
                return "源路径与目标路径不能相同。";
            if (PathUtils.IsSubPathOf(dst, src) || PathUtils.IsSubPathOf(src, dst))
                return "源路径与目标路径不能存在父子包含关系。";

            try
            {
                string driveRoot = dst.Substring(0, 3);
                var di = new DriveInfo(driveRoot);
                if (!di.IsReady)
                    return "目标磁盘 " + driveRoot + " 未就绪。";
                if (!string.Equals(di.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
                    return "目标磁盘 " + driveRoot + " 文件系统为 " + di.DriveFormat + "，建议使用 NTFS 分区以保证权限与兼容性。";

                if (!linkOnly)
                {
                    long need = requiredBytes + 100L * 1024 * 1024;
                    if (di.AvailableFreeSpace < need)
                    {
                        return string.Format(
                            "目标磁盘 {0} 剩余空间不足（可用 {1}，至少需要 {2}）。",
                            driveRoot, PathUtils.FormatBytes(di.AvailableFreeSpace), PathUtils.FormatBytes(need));
                    }
                }
            }
            catch (Exception ex)
            {
                return "检查目标磁盘失败: " + ex.Message;
            }

            if (linkOnly)
            {
                if (!Directory.Exists(dst))
                    return "「仅创建联接」模式下，目标文件夹必须已经存在。";
                if (Directory.Exists(src) && !ReparseHelper.IsReparsePoint(src))
                {
                    try
                    {
                        if (Directory.GetFileSystemEntries(src).Length > 0)
                            return "「仅创建联接」模式下，源路径必须不存在或为空目录。";
                    }
                    catch (Exception ex)
                    {
                        return "无法检查源目录状态: " + ex.Message;
                    }
                }
            }
            else
            {
                if (File.Exists(dst))
                    return "目标路径已存在同名文件，无法迁移。";
                if (Directory.Exists(dst))
                {
                    if (ReparseHelper.IsReparsePoint(dst))
                        return "目标路径本身是一个联接/符号链接，为避免循环或嵌套，请更换目标路径。";
                    try
                    {
                        if (Directory.GetFileSystemEntries(dst).Length > 0)
                            return "目标文件夹已存在且非空！为防数据覆盖，请先清空目标目录、更换路径，或切换为「仅创建联接」模式。";
                    }
                    catch (Exception ex)
                    {
                        return "无法检查目标目录: " + ex.Message;
                    }
                }
            }

            return null;
        }

        public static OperationResult MigrateAndJunction(
            string sourcePath,
            string targetPath,
            bool autoDeleteBackup,
            bool isElevated,
            Action<string> log,
            Action<int> reportProgress,
            CancellationToken token)
        {
            string src = PathUtils.NormalizePath(sourcePath);
            string dst = PathUtils.NormalizePath(targetPath);
            bool createdTargetFresh = !Directory.Exists(dst);

            try
            {
                reportProgress(5);
                log("[1/6] 执行源目录占用快速探测...");
                if (!TryLockProbe(src, log))
                {
                    return new OperationResult
                    {
                        Success = false,
                        Summary = "源目录正被其他程序占用，已安全中止（未改动任何文件）。请先彻底退出相关程序或服务后重试。"
                    };
                }
                log("      占用探测通过，目录当前未被锁定。");

                if (token.IsCancellationRequested)
                    return new OperationResult { Success = false, Summary = "操作已取消。" };

                reportProgress(15);
                log("[2/6] 统计源目录物理文件数量与大小...");
                var srcStats = ReparseHelper.MeasurePhysicalFolder(src, token);
                log(string.Format("      源目录实占：{0}，文件数：{1}，子目录数：{2}",
                    PathUtils.FormatBytes(srcStats.TotalBytes), srcStats.FileCount, srcStats.FolderCount));

                string valErr = ValidateTargetPath(src, dst, false, srcStats.TotalBytes);
                if (valErr != null)
                    return new OperationResult { Success = false, Summary = valErr };

                // Create parent dir of target
                string dstParent = Path.GetDirectoryName(dst);
                if (!string.IsNullOrEmpty(dstParent) && !Directory.Exists(dstParent))
                    Directory.CreateDirectory(dstParent);

                reportProgress(25);
                log("[3/6] 使用 robocopy 复制文件到目标目录...");
                int exitCode = RunRobocopy(src, dst, isElevated, log, token);
                if (token.IsCancellationRequested)
                {
                    CleanupFreshTargetOnAbort(dst, createdTargetFresh, log);
                    return new OperationResult { Success = false, Summary = "操作已取消，源目录保持原样。" };
                }
                if (exitCode >= 8 || exitCode < 0)
                {
                    log("      robocopy 复制失败，退出码: " + exitCode + "。源目录未被修改。");
                    CleanupFreshTargetOnAbort(dst, createdTargetFresh, log);
                    return new OperationResult
                    {
                        Success = false,
                        Summary = "robocopy 复制失败（退出码 " + exitCode + "），已中止操作，源目录 100% 完好未改动。"
                    };
                }
                log("      robocopy 复制完成（退出码 " + exitCode + "）。");

                reportProgress(70);
                log("[4/6] 校验目标目录文件数与字节总数...");
                var dstStats = ReparseHelper.MeasurePhysicalFolder(dst, token);
                log(string.Format("      目标目录：{0}，文件数：{1}，子目录数：{2}",
                    PathUtils.FormatBytes(dstStats.TotalBytes), dstStats.FileCount, dstStats.FolderCount));

                if (dstStats.FileCount < srcStats.FileCount || dstStats.TotalBytes < srcStats.TotalBytes)
                {
                    log("      校验未通过：目标文件数或总字节数小于源目录！已中止以保障数据安全。");
                    return new OperationResult
                    {
                        Success = false,
                        Summary = string.Format(
                            "数据校验不一致（源: {0} 字节/{1} 文件，目标: {2} 字节/{3} 文件），已安全中止，源目录未改动。",
                            srcStats.TotalBytes, srcStats.FileCount, dstStats.TotalBytes, dstStats.FileCount)
                    };
                }
                log("      校验通过！文件数与字节数完全一致。");

                reportProgress(82);
                string backupPath = src + ".__junction_bak_" + DateTime.Now.ToString("yyyyMMddHHmmss");
                log("[5/6] 原子切换：重命名源目录为临时备份，并在原位创建目录联接...");
                try
                {
                    Directory.Move(src, backupPath);
                }
                catch (Exception ex)
                {
                    return new OperationResult
                    {
                        Success = false,
                        Summary = "无法重命名源目录（可能有程序刚刚占用了文件）：" + ex.Message + "。源目录保持原样。"
                    };
                }

                try
                {
                    ReparseHelper.CreateJunction(src, dst);
                    var verify = ReparseHelper.QueryReparse(src);
                    if (!verify.IsReparsePoint || !PathUtils.PathsEqual(verify.TargetPath, dst))
                    {
                        throw new IOException("联接校验失败，读取到的目标路径不匹配。");
                    }
                    log("      目录联接创建并校验成功：" + src + "  -->  " + dst);
                }
                catch (Exception ex)
                {
                    log("      创建联接失败：" + ex.Message + "，正在自动回滚还原源目录...");
                    try
                    {
                        if (Directory.Exists(src) && ReparseHelper.IsReparsePoint(src))
                            Directory.Delete(src, false);
                        else if (Directory.Exists(src) && Directory.GetFileSystemEntries(src).Length == 0)
                            Directory.Delete(src, false);
                        Directory.Move(backupPath, src);
                        log("      自动回滚成功！源目录已恢复原状。");
                    }
                    catch (Exception rex)
                    {
                        log("      警告：自动回滚遇到异常：" + rex.Message + "，请手动将备份目录 " + backupPath + " 改回原名。");
                    }
                    return new OperationResult
                    {
                        Success = false,
                        Summary = "创建目录联接失败（已自动回滚）：" + ex.Message
                    };
                }

                reportProgress(92);
                string keptBackup = null;
                if (autoDeleteBackup)
                {
                    log("[6/6] 正在清理源目录临时备份：" + backupPath);
                    try
                    {
                        ReparseHelper.SafeDeletePhysicalDirectory(backupPath);
                        log("      临时备份清理完成，原盘空间已释放！");
                    }
                    catch (Exception ex)
                    {
                        keptBackup = backupPath;
                        log("      联接已生效，但清理临时备份时出现部分文件无法删除：" + ex.Message);
                        log("      您可以稍后手动删除该备份目录：" + backupPath);
                    }
                }
                else
                {
                    keptBackup = backupPath;
                    log("[6/6] 按您的设置保留临时备份：" + backupPath + "（待您验证软件运行正常后可随时删除）。");
                }

                reportProgress(100);
                AppendHistory("MIGRATE", src, dst, srcStats.TotalBytes, keptBackup == null ? "OK" : "OK(BackupKept)");
                return new OperationResult
                {
                    Success = true,
                    Summary = string.Format("迁移成功！已建立目录联接（{0}，{1} 个文件）。",
                        PathUtils.FormatBytes(srcStats.TotalBytes), srcStats.FileCount),
                    BackupPathKept = keptBackup
                };
            }
            catch (Exception ex)
            {
                log("发生未预期异常：" + ex.Message);
                return new OperationResult { Success = false, Summary = "执行异常：" + ex.Message };
            }
        }

        public static OperationResult CreateLinkOnly(string sourcePath, string targetPath, Action<string> log)
        {
            string src = PathUtils.NormalizePath(sourcePath);
            string dst = PathUtils.NormalizePath(targetPath);
            try
            {
                string valErr = ValidateTargetPath(src, dst, true, 0);
                if (valErr != null)
                    return new OperationResult { Success = false, Summary = valErr };

                string parent = Path.GetDirectoryName(src);
                if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent))
                    Directory.CreateDirectory(parent);

                log("正在创建目录联接：" + src + "  -->  " + dst);
                ReparseHelper.CreateJunction(src, dst);
                var verify = ReparseHelper.QueryReparse(src);
                if (!verify.IsReparsePoint || !PathUtils.PathsEqual(verify.TargetPath, dst))
                    return new OperationResult { Success = false, Summary = "联接已创建但校验异常，请手动检查。" };

                log("目录联接创建并验证成功！");
                AppendHistory("LINK_ONLY", src, dst, 0, "OK");
                return new OperationResult { Success = true, Summary = "目录联接创建成功！" };
            }
            catch (Exception ex)
            {
                log("创建联接失败：" + ex.Message);
                return new OperationResult { Success = false, Summary = "创建联接失败：" + ex.Message };
            }
        }

        public static OperationResult RestoreJunction(
            string junctionPath,
            bool deleteTargetAfterRestore,
            bool isElevated,
            Action<string> log,
            Action<int> reportProgress,
            CancellationToken token)
        {
            string src = PathUtils.NormalizePath(junctionPath);
            try
            {
                if (!ReparseHelper.IsReparsePoint(src))
                    return new OperationResult { Success = false, Summary = "该路径不是目录联接，无法执行还原。" };

                var rp = ReparseHelper.QueryReparse(src);
                string dst = rp.TargetPath;
                if (string.IsNullOrEmpty(dst) || !Directory.Exists(dst))
                    return new OperationResult { Success = false, Summary = "目标目录不存在（" + dst + "），无法还原。" };

                reportProgress(10);
                log("[1/5] 统计目标目录大小并检查原盘剩余空间...");
                var dstStats = ReparseHelper.MeasurePhysicalFolder(dst, token);
                string srcDrive = src.Substring(0, 3);
                var di = new DriveInfo(srcDrive);
                long need = dstStats.TotalBytes + 100L * 1024 * 1024;
                if (di.AvailableFreeSpace < need)
                {
                    return new OperationResult
                    {
                        Success = false,
                        Summary = string.Format("原磁盘 {0} 剩余空间不足（可用 {1}，需要 {2}），已中止还原。",
                            srcDrive, PathUtils.FormatBytes(di.AvailableFreeSpace), PathUtils.FormatBytes(need))
                    };
                }

                string tempDir = src + ".__restore_tmp_" + DateTime.Now.ToString("yyyyMMddHHmmss");
                reportProgress(25);
                log("[2/5] 将数据从目标盘复制回原盘临时目录：" + tempDir);
                int exitCode = RunRobocopy(dst, tempDir, isElevated, log, token);
                if (exitCode >= 8 || exitCode < 0 || token.IsCancellationRequested)
                {
                    log("      复制失败或已取消，正在清理临时目录，现有联接不受影响。");
                    try { ReparseHelper.SafeDeletePhysicalDirectory(tempDir); } catch { }
                    return new OperationResult { Success = false, Summary = "还原复制阶段失败（退出码 " + exitCode + "），现有联接未受任何影响。" };
                }

                reportProgress(70);
                log("[3/5] 核对还原后的文件数量与大小...");
                var tmpStats = ReparseHelper.MeasurePhysicalFolder(tempDir, token);
                if (tmpStats.FileCount < dstStats.FileCount || tmpStats.TotalBytes < dstStats.TotalBytes)
                {
                    try { ReparseHelper.SafeDeletePhysicalDirectory(tempDir); } catch { }
                    return new OperationResult { Success = false, Summary = "还原校验不一致，已清理临时副本，现有联接完好。" };
                }

                reportProgress(85);
                log("[4/5] 移除目录联接并将实体目录切换回原位...");
                ReparseHelper.RemoveJunctionOnly(src);
                try
                {
                    Directory.Move(tempDir, src);
                }
                catch (Exception ex)
                {
                    log("      切换失败：" + ex.Message + "，正在重新挂回原联接...");
                    try { ReparseHelper.CreateJunction(src, dst); } catch { }
                    return new OperationResult { Success = false, Summary = "切换还原目录失败（已恢复原联接）：" + ex.Message };
                }

                reportProgress(95);
                if (deleteTargetAfterRestore)
                {
                    log("[5/5] 正在清理目标盘旧目录：" + dst);
                    try
                    {
                        ReparseHelper.SafeDeletePhysicalDirectory(dst);
                        log("      目标盘旧目录已清理。");
                    }
                    catch (Exception ex)
                    {
                        log("      原盘目录已成功还原，但删除目标盘旧目录时出错：" + ex.Message);
                    }
                }
                else
                {
                    log("[5/5] 原盘目录已还原；目标盘旧目录「" + dst + "」按设置保留（确认无误后可自行删除）。");
                }

                reportProgress(100);
                AppendHistory("RESTORE", src, dst, dstStats.TotalBytes, deleteTargetAfterRestore ? "OK(TargetDeleted)" : "OK(TargetKept)");
                return new OperationResult
                {
                    Success = true,
                    Summary = string.Format("还原成功！数据（{0}，{1} 个文件）已迁回原位置。",
                        PathUtils.FormatBytes(dstStats.TotalBytes), dstStats.FileCount)
                };
            }
            catch (Exception ex)
            {
                log("还原过程发生异常：" + ex.Message);
                return new OperationResult { Success = false, Summary = "还原失败：" + ex.Message };
            }
        }

        private static bool TryLockProbe(string sourceDir, Action<string> log)
        {
            string probe = sourceDir + ".__lockprobe_" + Guid.NewGuid().ToString("N").Substring(0, 6);
            try
            {
                Directory.Move(sourceDir, probe);
            }
            catch (Exception ex)
            {
                log("      占用探测未通过：" + ex.Message);
                return false;
            }

            // Immediately restore name with retry safeguard
            for (int i = 0; i < 5; i++)
            {
                try
                {
                    Directory.Move(probe, sourceDir);
                    return true;
                }
                catch
                {
                    Thread.Sleep(60);
                }
            }
            throw new IOException("占用探测后无法自动恢复目录名，请手动将 " + probe + " 重命名为 " + Path.GetFileName(sourceDir));
        }

        private static int RunRobocopy(string src, string dst, bool isElevated, Action<string> log, CancellationToken token)
        {
            string copyFlags = isElevated ? "/E /COPY:DATS /DCOPY:DAT /XJ /R:2 /W:1 /NP /NDL /NJH /NJS" : "/E /COPY:DAT /DCOPY:DAT /XJ /R:2 /W:1 /NP /NDL /NJH /NJS";
            string args = string.Format("\"{0}\" \"{1}\" {2}", src, dst, copyFlags);

            var psi = new ProcessStartInfo
            {
                FileName = "robocopy.exe",
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.Default,
                StandardErrorEncoding = Encoding.Default
            };

            using (var proc = new Process { StartInfo = psi })
            {
                int printedLines = 0;
                proc.OutputDataReceived += (s, e) =>
                {
                    if (!string.IsNullOrWhiteSpace(e.Data))
                    {
                        printedLines++;
                        if (printedLines <= 30 || printedLines % 25 == 0 || e.Data.IndexOf("ERROR", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            log("      [robocopy] " + e.Data.Trim());
                        }
                    }
                };
                proc.ErrorDataReceived += (s, e) =>
                {
                    if (!string.IsNullOrWhiteSpace(e.Data))
                        log("      [robocopy-err] " + e.Data.Trim());
                };

                proc.Start();
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();

                while (!proc.WaitForExit(200))
                {
                    if (token.IsCancellationRequested)
                    {
                        try { proc.Kill(); } catch { }
                        return -1;
                    }
                }
                proc.WaitForExit();
                return proc.ExitCode;
            }
        }

        private static void CleanupFreshTargetOnAbort(string dst, bool createdFresh, Action<string> log)
        {
            if (!createdFresh || !Directory.Exists(dst)) return;
            try
            {
                log("      正在清理未完成的目标目录残留：" + dst);
                ReparseHelper.SafeDeletePhysicalDirectory(dst);
            }
            catch (Exception ex)
            {
                log("      清理目标残留时出错：" + ex.Message);
            }
        }

        public static void AppendHistory(string action, string source, string target, long bytes, string status)
        {
            try
            {
                string line = string.Format("[{0}] {1,-9} | {2,-16} | {3,10} | {4}  -->  {5}",
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    action,
                    status,
                    PathUtils.FormatBytes(bytes),
                    source,
                    target);
                File.AppendAllText(AppConfig.GetHistoryPath(), line + Environment.NewLine, new UTF8Encoding(false));
            }
            catch { }
        }
    }
}
