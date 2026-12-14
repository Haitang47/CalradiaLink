using System;
using System.IO;
using System.Net;
using System.Threading;
using System.Windows.Forms;

namespace CalradiaLink
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            string gameDir = null;
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "--data-dir") AppPaths.DataDir = Path.GetFullPath(args[i + 1]);
                if (args[i] == "--game-dir") gameDir = args[i + 1];
                if (args[i] == "--wait-pid" && int.TryParse(args[i + 1], out int pid))
                {
                    // 刚更新完：等旧版本退出（它要先断开房间、放开端口）
                    try { using (var p = System.Diagnostics.Process.GetProcessById(pid)) p.WaitForExit(20000); } catch { }
                }
            }
            Updater.CleanupOld();
            Directory.CreateDirectory(AppPaths.DataDir);
            Log.FilePath = AppPaths.LogFile;
            if (Updater.NeedsCleanRestart(args) && CleanRestart(args)) return;
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12 | (SecurityProtocolType)12288;

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => ShowCrash(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => ShowCrash(e.ExceptionObject as Exception);

            using (var mutex = new Mutex(false, "CalradiaLink-" + AppPaths.DataDir.ToLowerInvariant().GetHashCode()))
            {
                bool got;
                try { got = mutex.WaitOne(Array.Exists(args, a => a == "--updated") ? 5000 : 0); }
                catch (AbandonedMutexException) { got = true; }   // 上一个助手没正常退出
                if (!got && !Array.Exists(args, a => a == "--autoconnect"))
                {
                    MessageBox.Show("助手已经打开了。", AppInfo.Name);
                    return;
                }
                Application.Run(new MainForm(args, gameDir));
            }
        }

        /// <summary>
        /// 0.7.0 及更早的版本更新后启动我们时，把它开着的端口也交给了我们，我们自己开房会撞上。
        /// 不继承任何句柄地再启动一次自己（新的那个等我们退出），端口就随我们一起放开了。
        /// </summary>
        static bool CleanRestart(string[] args)
        {
            try
            {
                var next = Updater.RestartArgs(args, System.Diagnostics.Process.GetCurrentProcess().Id);
                if (Array.IndexOf(args, "--updated") >= 0) next.Add("--updated");
                if (Array.IndexOf(args, "--autoconnect") >= 0) next.Add("--autoconnect");
                NoInherit.StartProcess(Application.ExecutablePath, next, Path.GetDirectoryName(Application.ExecutablePath));
                Log.Info("旧版本重启时把端口带了过来，已重新干净地启动一次助手");
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("重新干净启动失败，照常打开", ex);
                return false;
            }
        }

        static void ShowCrash(Exception ex)
        {
            Log.Error("程序出错", ex);
            try { MessageBox.Show("程序出错了：\r\n" + ex + "\r\n\r\n日志在 " + AppPaths.LogFile, AppInfo.Name); } catch { }
        }
    }
}
