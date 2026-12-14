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

        static void ShowCrash(Exception ex)
        {
            Log.Error("程序出错", ex);
            try { MessageBox.Show("程序出错了：\r\n" + ex + "\r\n\r\n日志在 " + AppPaths.LogFile, AppInfo.Name); } catch { }
        }
    }
}
