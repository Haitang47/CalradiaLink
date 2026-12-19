using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;

namespace CalradiaLink
{
    /// <summary>房主电脑上正在跑的 Coop 服务器。
    /// Coop 开房时会再启动一个带 /server 参数的 Bannerlord.exe（就是那个低分辨率窗口），
    /// 参数里有存档名、可见范围和密码；服务器准备好后会在 UDP 4200 上监听。</summary>
    public class CoopServerState
    {
        public int Pid { get; set; }
        public string Save { get; set; }
        public string Visibility { get; set; }
        public string Password { get; set; }
        public bool Ready { get; set; }
        // With no Steam lobby the original game window hosts directly. Its command line has no save or password.
        public bool InProcess { get; set; }
        public string[] Modules { get; set; } = Array.Empty<string>();
        public bool HasClientOrLauncher { get; set; }
        public bool CanReopen => Ready && Pid > 0 && !HasClientOrLauncher && Modules.Length > 0;

        public string VisibilityText => VisibilityName(Visibility);

        public static string VisibilityName(string v)
        {
            switch ((v ?? "").ToLowerInvariant())
            {
                case "public": return "公开（Steam 大厅里所有人都能看到）";
                case "friends": case "friendsonly": case "friends_only": return "只有房主的 Steam 好友能看到";
                case "": return "";
                default: return "不公开（大厅里看不到，用直连或 Steam 邀请）";
            }
        }

        /// <summary>从命令行解析；不是 Coop 服务器就返回 null。</summary>
        public static CoopServerState Parse(string commandLine) => Parse(commandLine, false);

        internal static CoopServerState Parse(string commandLine, bool directHostConfirmed)
        {
            if (string.IsNullOrEmpty(commandLine)) return null;
            var args = CommandLine.Split(commandLine);
            bool server = false, singlePlayer = false;
            string save = null, visibility = null, password = "", order = null;
            for (int i = 0; i < args.Count; i++)
            {
                var arg = args[i];
                switch (arg.ToLowerInvariant())
                {
                    case "/server": server = true; break;
                    case "/singleplayer": singlePlayer = true; break;
                    case "/coopsave": if (++i < args.Count) save = args[i]; break;
                    case "/coopvisibility": if (++i < args.Count) visibility = args[i]; break;
                    case "/coopowner": i++; break;
                    case "/cooppassword": if (++i < args.Count) password = args[i]; break;
                    default:
                        if (arg.StartsWith("_MODULES_*", StringComparison.OrdinalIgnoreCase))
                            order = order == null ? arg : "";
                        break;
                }
            }
            var modules = ClientRejoin.ParseModules(order);
            if (server) return new CoopServerState { Save = save, Visibility = visibility, Password = password, Modules = modules };
            if (!directHostConfirmed || !singlePlayer || modules.Length == 0) return null;
            return new CoopServerState { InProcess = true, Modules = modules };
        }
    }

    public static class CoopServerProbe
    {
        internal static bool HasHostMarker(string dir, int pid)
        {
            string prefix = "[(" + pid + ") ";
            string marker = " INF Coop.Core.Server.CoopServer] Server listening on UDP port " + CoopSupport.DirectPort;
            foreach (var file in new[] { "Coop_client.log", "Coop_client_" + pid + ".log" })
            {
                try
                {
                    using (var stream = new FileStream(Path.Combine(dir,file), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var reader = new StreamReader(stream))
                    {
                        string line;
                        while ((line = reader.ReadLine()) != null)
                        {
                            if (line.StartsWith(prefix, StringComparison.Ordinal) && line.TrimEnd().EndsWith(marker, StringComparison.Ordinal))
                                return true;
                            if (stream.Position > 1024*1024) break;
                        }
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return false;
        }

        internal static CoopServerState Detect(string command, int pid, bool listening, string dir)
        {
            var state = CoopServerState.Parse(command);
            if (state == null && listening && !string.IsNullOrEmpty(dir) && HasHostMarker(dir, pid))
                state = CoopServerState.Parse(command, true);
            if (state == null) return null;
            state.Pid = pid;
            state.Ready = listening;
            return state;
        }

        /// <summary>找本机正在运行的 Coop 服务器（只看这个游戏目录下的 Bannerlord.exe）。没有就返回 null。</summary>
        public static CoopServerState Find(GameInfo g)
        {
            var procs = Process.GetProcessesByName("Bannerlord");
            if (procs.Length == 0) return null;
            foreach (var p in procs) p.Dispose();
            string expected = g == null ? null : Path.GetFullPath(Path.Combine(g.BinDir, "Bannerlord.exe"));
            try
            {
                using (var s = new ManagementObjectSearcher("SELECT ProcessId, CommandLine, ExecutablePath FROM Win32_Process WHERE Name='Bannerlord.exe'"))
                using (var results = s.Get())
                {
                    foreach (ManagementObject o in results)
                    {
                        using (o)
                        {
                            string exe = o["ExecutablePath"] as string;
                            if (expected != null && !string.Equals(exe, expected, StringComparison.OrdinalIgnoreCase)) continue;
                            int pid = Convert.ToInt32(o["ProcessId"]);
                            var st = Detect(o["CommandLine"] as string, pid,
                                UdpPorts(pid).Contains(CoopSupport.DirectPort), g?.BinDir);
                            if (st == null) continue;
                            st.HasClientOrLauncher = GameLauncher.IsRunning(g, st.Pid);
                            return st;
                        }
                    }
                }
            }
            catch (Exception ex) { Log.Info("读不到 Coop 服务器的状态：" + ex.Message); }
            return null;
        }

        [DllImport("iphlpapi.dll", SetLastError = true)]
        static extern uint GetExtendedUdpTable(IntPtr table, ref int size, bool sort, int ipVersion, int tableClass, uint reserved);

        /// <summary>某个进程在监听的 UDP 端口（IPv4）。</summary>
        public static HashSet<int> UdpPorts(int pid)
        {
            var set = new HashSet<int>();
            int size = 0;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                GetExtendedUdpTable(IntPtr.Zero, ref size, false, 2, 1, 0); // AF_INET, UDP_TABLE_OWNER_PID
                if (size <= 0) return set;
                size += 1024;
                IntPtr buf = Marshal.AllocHGlobal(size);
                try
                {
                    uint r = GetExtendedUdpTable(buf, ref size, false, 2, 1, 0);
                    if (r == 122) continue; // 表又变大了，再来
                    if (r != 0) return set;
                    int n = Marshal.ReadInt32(buf);
                    for (int i = 0; i < n; i++)
                    {
                        IntPtr row = buf + 4 + i * 12;   // dwLocalAddr, dwLocalPort, dwOwningPid
                        int port = (Marshal.ReadByte(row, 4) << 8) | Marshal.ReadByte(row, 5);
                        if (Marshal.ReadInt32(row, 8) == pid) set.Add(port);
                    }
                    return set;
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            return set;
        }
    }

    public static class CommandLine
    {
        [DllImport("shell32.dll", SetLastError = true)]
        static extern IntPtr CommandLineToArgvW([MarshalAs(UnmanagedType.LPWStr)] string cmdLine, out int numArgs);

        public static List<string> Split(string cmd)
        {
            var list = new List<string>();
            IntPtr argv = CommandLineToArgvW(cmd, out int n);
            if (argv == IntPtr.Zero) return list;
            try
            {
                for (int i = 0; i < n; i++) list.Add(Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size)));
            }
            finally { Marshal.FreeHGlobal(argv); } // LocalFree 和 FreeHGlobal 是同一个
            return list;
        }
    }
}
