using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace CalradiaLink
{
    /// <summary>
    /// .NET Framework 开的端口（socket）默认会被子进程继承。助手启动游戏、组网组件或更新后的新版本时，
    /// 端口会跟着过去：助手关了，端口还被子进程占着，下次开房就报「端口可能被占用」。
    /// 所以助手的 socket 一律设成不继承；重启助手时也用不继承任何句柄的方式启动。
    /// </summary>
    public static class NoInherit
    {
        const uint HANDLE_FLAG_INHERIT = 1;

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetHandleInformation(IntPtr h, uint mask, uint flags);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetHandleInformation(IntPtr h, out uint flags);

        public static Socket Mark(Socket s)
        {
            try
            {
                if (!SetHandleInformation(s.Handle, HANDLE_FLAG_INHERIT, 0))
                    Log.Warn("端口设成不继承失败：" + new Win32Exception(Marshal.GetLastWin32Error()).Message);
            }
            catch (Exception ex) { Log.Warn("端口设成不继承失败：" + ex.Message); }
            return s;
        }

        public static TcpListener Mark(TcpListener l) { Mark(l.Server); return l; }
        public static TcpClient Mark(TcpClient c) { Mark(c.Client); return c; }
        public static UdpClient Mark(UdpClient u) { Mark(u.Client); return u; }

        public static bool IsInheritable(Socket s) => GetHandleInformation(s.Handle, out uint f) && (f & HANDLE_FLAG_INHERIT) != 0;

        /// <summary>命令行参数拼成一行：带空格的加引号。</summary>
        public static string ArgLine(IEnumerable<string> args) =>
            string.Join(" ", (args ?? Enumerable.Empty<string>()).Select(a => a.Contains(" ") ? "\"" + a + "\"" : a));

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct STARTUPINFO
        {
            public int cb;
            public string lpReserved, lpDesktop, lpTitle;
            public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public short wShowWindow, cbReserved2;
            public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PROCESS_INFORMATION
        {
            public IntPtr hProcess, hThread;
            public int dwProcessId, dwThreadId;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CreateProcess(string app, StringBuilder cmdLine, IntPtr procAttr, IntPtr threadAttr, bool inheritHandles,
            uint flags, IntPtr env, string dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);

        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr h);

        /// <summary>启动程序，不让它继承助手的任何句柄（端口、文件）。返回进程 ID。</summary>
        public static int StartProcess(string exe, IEnumerable<string> args, string workDir)
        {
            string line = ArgLine(args);
            var cmd = new StringBuilder("\"" + exe + "\"" + (line.Length > 0 ? " " + line : ""));
            var si = new STARTUPINFO { cb = Marshal.SizeOf(typeof(STARTUPINFO)) };
            if (!CreateProcess(exe, cmd, IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, workDir, ref si, out var pi))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            CloseHandle(pi.hThread);
            CloseHandle(pi.hProcess);
            return pi.dwProcessId;
        }
    }
}
