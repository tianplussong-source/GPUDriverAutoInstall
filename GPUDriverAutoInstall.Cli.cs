// Shared CLI commands for the WPF executable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace GPUDriverAutoInstall
{
    // Command-line entry points embedded in the GUI executable:
    //   GPUDriverAutoInstallGUI.exe copy     - copy matching latest drivers only
    //   GPUDriverAutoInstallGUI.exe install  - install already-copied drivers only
    internal static class CliCommands
    {
        private const string CliVersion = "1.0.1.20261226";
        private const int AttachParentProcess = -1;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AttachConsole(int dwProcessId);

        internal sealed class Options
        {
            public string Mode;
            public string SharePath;
            public string LocalDir;
            public bool DryRun;
            public bool NoUploadLog;
            public bool Elevate;
            public string OutFile;
            public string Error;
        }

        private sealed class ConsoleLog
        {
            private readonly string _logFile;
            private readonly string _outFile;

            public ConsoleLog(string logFile, string outFile)
            {
                _logFile = logFile;
                _outFile = outFile;
            }

            public void Write(string message, bool warning)
            {
                string line = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + (warning ? "! " : "  ") + message;
                Console.WriteLine(line);
                if (!string.IsNullOrEmpty(_logFile))
                {
                    try { File.AppendAllText(_logFile, line + Environment.NewLine, new UTF8Encoding(true)); }
                    catch { }
                }
                if (!string.IsNullOrEmpty(_outFile))
                {
                    try { File.AppendAllText(_outFile, line + "\r\n", new UTF8Encoding(false)); }
                    catch { }
                }
            }
        }

        private static string NormalizeCommand(string token)
        {
            if (token == null) return "";
            return token.Trim().TrimStart('-', '/').Trim().ToLowerInvariant();
        }

        public static bool TryParse(string[] args, out Options opt)
        {
            opt = null;
            if (args == null || args.Length == 0) return false;
            string cmd = NormalizeCommand(args[0]);
            string mode = null;
            if (cmd == "copy" || cmd == "copyonly" || cmd == "copy-only") mode = "copy";
            else if (cmd == "install" || cmd == "installonly" || cmd == "install-only") mode = "install";
            else if (cmd == "help" || cmd == "h" || cmd == "?") mode = "help";
            else return false;

            opt = new Options();
            opt.Mode = mode;

            for (int i = 1; i < args.Length; i++)
            {
                string a = args[i] ?? "";
                string key = a;
                string val = null;
                int eq = a.IndexOf('=');
                if (a.StartsWith("--", StringComparison.Ordinal) && eq > 2)
                {
                    key = a.Substring(0, eq);
                    val = a.Substring(eq + 1);
                }
                key = key.Trim().ToLowerInvariant();
                if (key == "--share" || key == "--local" || key == "--out-file")
                {
                    if (val == null)
                    {
                        if (i + 1 >= args.Length)
                        {
                            opt.Error = "参数 " + key + " 缺少路径值";
                            return true;
                        }
                        val = args[++i];
                    }
                    if (val.Length == 0)
                    {
                        opt.Error = "参数 " + key + " 的路径值不能为空";
                        return true;
                    }
                    if (key == "--share") opt.SharePath = val;
                    else if (key == "--local") opt.LocalDir = val;
                    else opt.OutFile = val;
                }
                else if (key == "--dry-run" || key == "-n" || key == "/dry-run")
                {
                    opt.DryRun = true;
                }
                else if (key == "--no-upload-log")
                {
                    opt.NoUploadLog = true;
                }
                else if (key == "--elevate")
                {
                    opt.Elevate = true;
                }
                else if (key == "--help" || key == "-h" || key == "/?" || key == "-?" || key == "?")
                {
                    opt.Mode = "help";
                }
                else
                {
                    opt.Error = "未知参数: " + a;
                    return true;
                }
            }
            return true;
        }

        public static int Run(Options opt)
        {
            try { AttachConsole(AttachParentProcess); }
            catch { }

            if (!string.IsNullOrEmpty(opt.Error))
            {
                Console.WriteLine("参数错误: " + opt.Error);
                Console.WriteLine();
                PrintUsage();
                return 2;
            }
            if (opt.Mode == "help")
            {
                PrintUsage();
                return 0;
            }
            try
            {
                return Execute(opt);
            }
            catch (Exception ex)
            {
                Console.WriteLine("运行异常: " + ex.Message);
                return 7;
            }
        }

        private static void PrintUsage()
        {
            string exe = Path.GetFileName(Assembly.GetExecutingAssembly().Location);
            Console.WriteLine("GPU 驱动自动安装程序 v" + CliVersion + " - 命令行用法");
            Console.WriteLine();
            Console.WriteLine("  " + exe + "                       启动图形界面");
            Console.WriteLine("  " + exe + " copy [选项]           仅复制：检测显卡，从共享目录复制匹配的最新兼容驱动到本机 Drivers 文件夹（不安装）");
            Console.WriteLine("  " + exe + " install [选项]        仅安装：安装本机 Drivers 文件夹中已复制好的匹配驱动（不重新复制）");
            Console.WriteLine("  " + exe + " help                  显示本帮助");
            Console.WriteLine();
            Console.WriteLine("选项:");
            Console.WriteLine("  --share <路径>      临时覆盖配置中的共享目录");
            Console.WriteLine("  --local <目录>      临时覆盖配置中的本机 Drivers 目录");
            Console.WriteLine("  --dry-run           仅显示检测与选型计划，不实际复制或安装");
            Console.WriteLine("  --elevate           install 时若当前不是管理员，自动弹出 UAC 提权并等待完成");
            Console.WriteLine("  --no-upload-log     不把运行日志同步到共享目录");
            Console.WriteLine();
            Console.WriteLine("退出码: 0 成功 | 1 部分或全部失败 | 2 参数错误 | 3 未检测到受支持的显卡 | 4 需要管理员权限或提权被取消");
            Console.WriteLine("        5 共享目录不可访问 | 6 无可用驱动方案或本机缺少驱动包 | 7 运行异常");
            Console.WriteLine();
            Console.WriteLine("示例:");
            Console.WriteLine("  " + exe + " copy");
            Console.WriteLine("  " + exe + " copy --dry-run");
            Console.WriteLine("  " + exe + " copy --share \"\\\\gjs\\技术共享文件夹\\_Drivers\\GPU\" --local \"D:\\Drivers\"");
            Console.WriteLine("  " + exe + " install --elevate");
        }

        private static int Execute(Options opt)
        {
            string configPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "GPUDriverAutoInstall.ini");
            AppConfig cfg = AppConfig.Load(configPath);
            if (!string.IsNullOrEmpty(opt.SharePath)) cfg.SharePath = opt.SharePath;
            if (!string.IsNullOrEmpty(opt.LocalDir)) cfg.LocalDir = opt.LocalDir;
            if (opt.NoUploadLog) cfg.UploadLog = false;

            string share = Environment.ExpandEnvironmentVariables(cfg.SharePath);
            string localDir = Environment.ExpandEnvironmentVariables(cfg.LocalDir);
            string logFile = opt.DryRun ? null : InstallerCore.GetLocalLogPath(cfg);
            ConsoleLog log = new ConsoleLog(logFile, opt.OutFile);
            bool isCopy = opt.Mode == "copy";

            log.Write("GPU 驱动自动安装程序 v" + CliVersion + " (命令行)", false);
            log.Write("命令: " + (isCopy ? "copy（仅复制驱动）" : "install（仅安装驱动）") + (opt.DryRun ? " [dry-run]" : ""), false);
            log.Write("时间: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " | 管理员: " + (InstallerCore.IsElevated() ? "是" : "否"), false);
            log.Write("共享目录: " + share, false);
            log.Write("本机目录: " + localDir, false);

            if (!Directory.Exists(share))
            {
                log.Write("错误: 无法访问共享目录: " + share + "。请检查网络连接与共享权限。", true);
                return 5;
            }

            List<DriverCandidate> candidates = InstallerCore.ScanShare(cfg);
            List<DetectedGpu> gpus = InstallerCore.DetectGpus(cfg);
            log.Write("共享目录扫描完成，识别到 " + candidates.Count + " 个有效驱动包", false);
            log.Write("检测到 " + gpus.Count + " 块 PCI 显卡", false);
            foreach (DetectedGpu g in gpus)
                log.Write("  " + g.Name + " | VEN_" + g.VendorId + " DEV_" + g.DeviceId + " | 当前驱动 " + g.DriverVersion + " | " + g.TierLabel, false);

            if (gpus.Count == 0)
            {
                log.Write("错误: 未检测到受支持的 PCI 显卡。", true);
                return 3;
            }

            List<DriverCandidate> selected = InstallerCore.SelectDrivers(cfg, candidates, gpus, msg => log.Write(msg, false));
            if (selected.Count == 0)
            {
                log.Write("错误: 没有与当前显卡匹配的兼容驱动方案。", true);
                return 6;
            }

            int code = isCopy ? RunCopy(opt, cfg, log, selected, localDir) : RunInstall(opt, cfg, log, selected, localDir, logFile);
            return code;
        }

        private static void SyncRemoteLog(AppConfig cfg, string logFile, ConsoleLog log)
        {
            if (string.IsNullOrEmpty(logFile) || !cfg.UploadLog) return;
            try
            {
                InstallerCore.AppendRemoteLog(cfg, logFile, msg => log.Write(msg, false));
            }
            catch (Exception ex)
            {
                log.Write("! 日志同步至共享目录失败（不影响结果）: " + ex.Message, true);
            }
        }

        private static int RunCopy(Options opt, AppConfig cfg, ConsoleLog log, List<DriverCandidate> selected, string localDir)
        {
            log.Write("计划复制以下驱动到本机 Drivers 文件夹（不执行安装）:", false);
            foreach (DriverCandidate c in selected)
                log.Write("  " + c.Label + " v" + c.VersionText + " -> " + c.FileName + "  (来源: " + c.FullPath + ")", false);

            if (opt.DryRun)
            {
                log.Write("dry-run: 仅显示计划，未执行复制。", false);
                return 0;
            }

            Directory.CreateDirectory(localDir);
            int failures = 0;
            foreach (DriverCandidate c in selected)
            {
                string localPath = Path.Combine(localDir, c.FileName);
                log.Write(">>> 开始复制 " + c.FileName, false);
                try
                {
                    InstallerCore.CopyDriver(c.FullPath, localPath, cfg.CopyRetries, null, msg => log.Write(msg, false));
                    log.Write("驱动复制完成: " + localPath, false);
                }
                catch (Exception ex)
                {
                    log.Write("复制失败: " + ex.Message, true);
                    failures++;
                }
            }

            log.Write(failures == 0
                ? "全部复制完成，驱动包已保存在本机 Drivers 文件夹。"
                : "复制结束，但有 " + failures + " 项失败。", failures != 0);
            SyncRemoteLog(cfg, InstallerCore.GetLocalLogPath(cfg), log);
            return failures == 0 ? 0 : 1;
        }

        private static int RunInstall(Options opt, AppConfig cfg, ConsoleLog log, List<DriverCandidate> selected, string localDir, string logFile)
        {
            List<DriverCandidate> items = new List<DriverCandidate>();
            List<string> missing = new List<string>();
            log.Write("计划安装本机 Drivers 文件夹中的以下驱动:", false);
            foreach (DriverCandidate c in selected)
            {
                string localPath = Path.Combine(localDir, c.FileName);
                if (File.Exists(localPath))
                {
                    DriverCandidate copy = c.Clone();
                    copy.FullPath = localPath;
                    copy.Args = c.Args ?? "";
                    items.Add(copy);
                    log.Write("  " + c.Label + " v" + c.VersionText + " -> " + localPath, false);
                }
                else
                {
                    missing.Add(c.FileName);
                    log.Write("  本机缺少驱动包: " + localPath, true);
                }
            }

            if (missing.Count > 0)
            {
                log.Write("错误: 本机缺少 " + missing.Count + " 个驱动包，请先执行 copy 命令复制驱动。", true);
                return 6;
            }

            if (opt.DryRun)
            {
                if (!InstallerCore.IsElevated())
                    log.Write("提示: 当前不是管理员，实际执行 install 需要管理员权限（可用 --elevate 自动提权）。", true);
                log.Write("dry-run: 仅显示计划，未执行安装。", false);
                return 0;
            }

            if (!InstallerCore.IsElevated())
            {
                if (opt.Elevate)
                    return Elevate(opt, log);
                log.Write("错误: 安装驱动需要管理员权限。请以管理员身份运行命令行，或附加 --elevate 参数自动提权。", true);
                return 4;
            }

            int failures = 0;
            foreach (DriverCandidate c in items)
            {
                log.Write(">>> 开始安装 " + c.FileName, false);
                try
                {
                    int code = InstallerCore.RunInstaller(c.FullPath, c.Args, cfg.InstallTimeoutMinutes, msg => log.Write(msg, false));
                    if (code == 0)
                        log.Write("安装程序正常结束 (退出码 0): " + c.FileName, false);
                    else if (code == 3018436 || code == 1648 || code == 3010)
                        log.Write("安装程序返回需要重启 (退出码 " + code + ")，请择机重启计算机。", true);
                    else
                    {
                        log.Write("安装程序异常结束 (退出码 " + code + "): " + c.FileName, true);
                        failures++;
                    }
                }
                catch (Exception ex)
                {
                    log.Write("启动安装程序失败: " + ex.Message, true);
                    failures++;
                }
            }

            log.Write("安装后显卡状态:", false);
            try
            {
                foreach (DetectedGpu g in InstallerCore.DetectGpus(cfg))
                    log.Write("  " + g.Name + " | " + g.DriverVersion + " | " + g.Status, false);
            }
            catch (Exception ex)
            {
                log.Write("读取安装后显卡状态失败: " + ex.Message, true);
            }

            log.Write(failures == 0
                ? "安装流程已全部完成。若驱动提示需要重启，请重启计算机以生效。"
                : "安装结束，但有 " + failures + " 项失败。", failures != 0);
            SyncRemoteLog(cfg, logFile, log);
            return failures == 0 ? 0 : 1;
        }

        private static string QuoteArg(string value)
        {
            if (value == null) return "\"\"";
            if (value.Length > 0 && value.IndexOfAny(new char[] { ' ', '\t', '"' }) < 0) return value;
            return "\"" + value.Replace("\"", "\\\"") + "\"";
        }

        private static int Elevate(Options opt, ConsoleLog log)
        {
            string outFile = Path.Combine(Path.GetTempPath(), "GPUDriverAutoInstall_cli_" + Guid.NewGuid().ToString("N") + ".txt");
            StringBuilder sb = new StringBuilder();
            sb.Append("install");
            if (!string.IsNullOrEmpty(opt.SharePath)) sb.Append(" --share ").Append(QuoteArg(opt.SharePath));
            if (!string.IsNullOrEmpty(opt.LocalDir)) sb.Append(" --local ").Append(QuoteArg(opt.LocalDir));
            if (opt.NoUploadLog) sb.Append(" --no-upload-log");
            sb.Append(" --out-file ").Append(QuoteArg(outFile));

            log.Write("当前不是管理员，正在请求 UAC 提权并等待安装完成...", false);
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, sb.ToString());
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                psi.WorkingDirectory = Environment.CurrentDirectory;
                using (Process p = Process.Start(psi))
                {
                    if (p == null)
                    {
                        log.Write("错误: 无法启动提权进程。", true);
                        return 4;
                    }
                    p.WaitForExit();
                    if (File.Exists(outFile))
                    {
                        try
                        {
                            string text = File.ReadAllText(outFile, Encoding.UTF8);
                            if (text.Length > 0) Console.Write(text);
                            File.Delete(outFile);
                        }
                        catch { }
                    }
                    return p.ExitCode;
                }
            }
            catch (Win32Exception ex)
            {
                log.Write("错误: 未获得管理员权限（UAC 被取消或提权失败）: " + ex.Message, true);
                return 4;
            }
            catch (Exception ex)
            {
                log.Write("错误: 提权失败: " + ex.Message, true);
                return 4;
            }
        }
    }
}
