// 命令行入口：help / 参数错误保持纯终端输出；copy / install 复用主界面展示进度（见 MainWpfWindow）
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace GPUDriverAutoInstall
{
    // Command-line entry points embedded in the GUI executable:
    //   GPUDriverAutoInstallGUI.exe copy     - copy matching latest drivers only (progress shown in main window)
    //   GPUDriverAutoInstallGUI.exe install  - install already-copied drivers only (progress shown in main window)
    //   GPUDriverAutoInstallGUI.exe help     - console-only usage text
    internal static class CliCommands
    {
        private const string CliVersion = "1.0.2.20261229";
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

        internal static void AttachParentConsole()
        {
            try { AttachConsole(AttachParentProcess); }
            catch { }
        }

        internal static bool IsWindowMode(Options opt)
        {
            return opt != null && string.IsNullOrEmpty(opt.Error) &&
                   (opt.Mode == "copy" || opt.Mode == "install");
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

        // 仅处理 help 与参数错误：这类调用没有进度可展示，保持在终端输出。
        // copy / install 由 WpfProgram.Main 交给 MainWpfWindow 复用正常界面展示进度。
        public static int Run(Options opt)
        {
            AttachParentConsole();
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
            return 2;
        }

        private static void PrintUsage()
        {
            string exe = Path.GetFileName(Assembly.GetExecutingAssembly().Location);
            Console.WriteLine("GPU 驱动自动安装程序 v" + CliVersion + " - 命令行用法");
            Console.WriteLine();
            Console.WriteLine("  " + exe + "                       启动图形界面");
            Console.WriteLine("  " + exe + " copy [选项]           仅复制：打开主界面展示进度，从共享目录复制匹配的最新兼容驱动到本机 Drivers 文件夹（不安装）");
            Console.WriteLine("  " + exe + " install [选项]        仅安装：打开主界面展示进度，安装本机 Drivers 文件夹中已复制好的匹配驱动（不重新复制）");
            Console.WriteLine("  " + exe + " help                  显示本帮助");
            Console.WriteLine();
            Console.WriteLine("选项:");
            Console.WriteLine("  --share <路径>      临时覆盖配置中的共享目录");
            Console.WriteLine("  --local <目录>      临时覆盖配置中的本机 Drivers 目录");
            Console.WriteLine("  --dry-run           仅显示检测与选型计划，不实际复制或安装");
            Console.WriteLine("  --elevate           install 时若当前不是管理员，自动弹出 UAC 提权，提权后同样在主界面展示安装进度");
            Console.WriteLine("  --no-upload-log     不把运行日志同步到共享目录");
            Console.WriteLine();
            Console.WriteLine("说明: copy / install 会打开程序主界面，进度、实时日志与完成/失败状态与手动操作完全一致；");
            Console.WriteLine("      流程结束后主界面短暂停留后自动关闭，并在终端返回退出码（批处理可等待）。");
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

        /// <summary>
        /// 非管理员执行 install --elevate：请求 UAC 提权并启动同一 install 命令的新进程。
        /// 新进程同样进入主界面流程（展示安装进度），本进程等待其结束并原样返回退出码。
        /// </summary>
        internal static int ElevateWindow(Options opt)
        {
            AttachParentConsole();
            StringBuilder sb = new StringBuilder();
            sb.Append("install");
            if (!string.IsNullOrEmpty(opt.SharePath)) sb.Append(" --share ").Append(QuoteArg(opt.SharePath));
            if (!string.IsNullOrEmpty(opt.LocalDir)) sb.Append(" --local ").Append(QuoteArg(opt.LocalDir));
            if (opt.NoUploadLog) sb.Append(" --no-upload-log");

            Console.WriteLine("当前不是管理员，正在请求 UAC 提权；提权后将在程序主界面中展示安装进度并等待完成...");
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
                        Console.WriteLine("错误: 无法启动提权进程。");
                        return 4;
                    }
                    p.WaitForExit();
                    return p.ExitCode;
                }
            }
            catch (Win32Exception ex)
            {
                Console.WriteLine("错误: 未获得管理员权限（UAC 被取消或提权失败）: " + ex.Message);
                return 4;
            }
            catch (Exception ex)
            {
                Console.WriteLine("错误: 提权失败: " + ex.Message);
                return 4;
            }
        }

        private static string QuoteArg(string value)
        {
            if (value == null) return "\"\"";
            if (value.Length > 0 && value.IndexOfAny(new char[] { ' ', '\t', '"' }) < 0) return value;
            return "\"" + value.Replace("\"", "\\\"") + "\"";
        }
    }
}
