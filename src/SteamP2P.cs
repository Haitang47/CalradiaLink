using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace CalradiaLink
{
    /// <summary>
    /// 用游戏自带的 steam_api64.dll 走 Steam P2P（Valve 的中继网络，自动穿透 NAT，不用管理员、不用组网）。
    /// 以 Steam 的公共测试程序 Spacewar（AppID 480）的身份连接，这样不会和正在运行的骑砍2抢 Steam 网络。
    /// </summary>
    public sealed class SteamP2PTransport : IP2PTransport
    {
        public const int AppId = 480;
        const int DefaultChannel = 7;
        readonly int sendChannel = DefaultChannel, recvChannel = DefaultChannel;
        const int SendReliable = 2;
        const int CbP2PSessionRequest = 1202;
        const int CbP2PSessionConnectFail = 1203;
        const int FriendFlagImmediate = 4;

        static bool loaded, initialized;
        static SteamP2PTransport instance;
        readonly IntPtr net, friends;
        readonly int pipe;
        readonly object gate;

        public ulong MyId { get; }
        public string MyName { get; }
        public Func<ulong, bool> AcceptPeer { get; set; } = _ => true;

        SteamP2PTransport(IntPtr net, IntPtr user, IntPtr friends, int pipe)
        {
            this.net = net;
            this.friends = friends;
            this.pipe = pipe;
            gate = new object();
            MyId = N.SteamAPI_ISteamUser_GetSteamID(user);
            MyName = Utf8(N.SteamAPI_ISteamFriends_GetPersonaName(friends));
        }

        SteamP2PTransport(SteamP2PTransport o, int sendCh, int recvCh)
        {
            net = o.net; friends = o.friends; pipe = o.pipe; gate = o.gate;
            MyId = o.MyId; MyName = o.MyName;
            sendChannel = sendCh; recvChannel = recvCh;
        }

        /// <summary>测试用：同一个 Steam 账号自己连自己，用两个通道区分房主和成员。</summary>
        public SteamP2PTransport SelfTestView(int sendCh, int recvCh) => new SteamP2PTransport(this, sendCh, recvCh);

        public static bool IsRunning => initialized;

        /// <summary>初始化 Steam（只做一次）。gameBinDir 是骑砍2的 bin\Win64_Shipping_Client。</summary>
        public static SteamP2PTransport Start(string gameBinDir)
        {
            if (instance != null) return instance;
            if (!Environment.Is64BitProcess) throw new InvalidOperationException("需要 64 位系统");
            if (!loaded)
            {
                string dll = Path.Combine(gameBinDir, "steam_api64.dll");
                if (!File.Exists(dll)) throw new FileNotFoundException("游戏目录里没有 steam_api64.dll：" + dll);
                if (LoadLibrary(dll) == IntPtr.Zero) throw new InvalidOperationException("加载 steam_api64.dll 失败（错误 " + Marshal.GetLastWin32Error() + "）");
                loaded = true;
            }
            Environment.SetEnvironmentVariable("SteamAppId", AppId.ToString());
            Environment.SetEnvironmentVariable("SteamGameId", AppId.ToString());
            string oldCwd = Environment.CurrentDirectory;
            bool ok;
            try
            {
                // SteamAPI_Init 会读当前目录下的 steam_appid.txt
                try
                {
                    Directory.CreateDirectory(AppPaths.DataDir);
                    File.WriteAllText(Path.Combine(AppPaths.DataDir, "steam_appid.txt"), AppId.ToString());
                    Environment.CurrentDirectory = AppPaths.DataDir;
                }
                catch { }
                ok = N.SteamAPI_Init();
            }
            finally { try { Environment.CurrentDirectory = oldCwd; } catch { } }
            if (!ok) throw new InvalidOperationException("连不上 Steam：请先打开 Steam 并登录（不能是离线模式）");
            initialized = true;
            N.SteamAPI_ManualDispatch_Init();
            int pipe = N.SteamAPI_GetHSteamPipe();
            var net = N.SteamAPI_SteamNetworking_v006();
            var user = N.SteamAPI_SteamUser_v021();
            var fr = N.SteamAPI_SteamFriends_v017();
            if (net == IntPtr.Zero || user == IntPtr.Zero || fr == IntPtr.Zero)
            {
                N.SteamAPI_Shutdown();
                initialized = false;
                throw new InvalidOperationException("这个版本的 steam_api64.dll 不支持需要的接口");
            }
            instance = new SteamP2PTransport(net, user, fr, pipe);
            Log.Info($"Steam 已连接：{instance.MyName}（Steam ID {instance.MyId}），以 Spacewar(480) 身份使用 Steam P2P");
            return instance;
        }

        public static void Stop()
        {
            if (!initialized) return;
            try { N.SteamAPI_Shutdown(); } catch { }
            initialized = false;
            instance = null;
            Log.Info("已断开 Steam P2P");
        }

        public void Pump()
        {
            lock (gate)
            {
                N.SteamAPI_ManualDispatch_RunFrame(pipe);
                while (N.SteamAPI_ManualDispatch_GetNextCallback(pipe, out var msg))
                {
                    try
                    {
                        if (msg.iCallback == CbP2PSessionRequest && msg.pubParam != IntPtr.Zero)
                        {
                            ulong id = (ulong)Marshal.ReadInt64(msg.pubParam);
                            if (AcceptPeer(id))
                            {
                                N.SteamAPI_ISteamNetworking_AcceptP2PSessionWithUser(net, id);
                                Log.Info($"接受了来自 Steam 用户 {FriendName(id)}（{id}）的 P2P 连接");
                            }
                        }
                        else if (msg.iCallback == CbP2PSessionConnectFail && msg.pubParam != IntPtr.Zero)
                        {
                            ulong id = (ulong)Marshal.ReadInt64(msg.pubParam);
                            int err = Marshal.ReadByte(msg.pubParam, 8);
                            Log.Warn($"Steam P2P 连接 {FriendName(id)} 失败（错误码 {err}：{ErrText(err)}）");
                        }
                    }
                    finally { N.SteamAPI_ManualDispatch_FreeLastCallback(pipe); }
                }
            }
        }

        public bool Send(ulong peer, byte[] data, int length)
        {
            lock (gate) return N.SteamAPI_ISteamNetworking_SendP2PPacket(net, peer, data, (uint)length, SendReliable, sendChannel);
        }

        public bool TryReceive(out ulong peer, out byte[] data)
        {
            lock (gate)
            {
                peer = 0;
                data = null;
                if (!N.SteamAPI_ISteamNetworking_IsP2PPacketAvailable(net, out uint size, recvChannel)) return false;
                var buf = new byte[size];
                if (!N.SteamAPI_ISteamNetworking_ReadP2PPacket(net, buf, size, out uint got, out peer, recvChannel)) return false;
                if (got != size) Array.Resize(ref buf, (int)got);
                data = buf;
                return true;
            }
        }

        public long QueuedBytes(ulong peer)
        {
            lock (gate) return N.SteamAPI_ISteamNetworking_GetP2PSessionState(net, peer, out var st) ? st.BytesQueuedForSend : 0;
        }

        /// <summary>和某人的 P2P 状态，例如「已连接 · 走 Steam 中继」。</summary>
        public string SessionText(ulong peer)
        {
            lock (gate)
            {
                if (!N.SteamAPI_ISteamNetworking_GetP2PSessionState(net, peer, out var st)) return "未建立";
                if (st.ConnectionActive != 0) return st.UsingRelay != 0 ? "已连接 · 走 Steam 中继" : "已连接 · 直连";
                if (st.Connecting != 0) return "正在连接…";
                return st.P2PSessionError != 0 ? "失败：" + ErrText(st.P2PSessionError) : "未建立";
            }
        }

        public List<KeyValuePair<ulong, string>> Friends()
        {
            var res = new List<KeyValuePair<ulong, string>>();
            lock (gate)
            {
                int n = N.SteamAPI_ISteamFriends_GetFriendCount(friends, FriendFlagImmediate);
                for (int i = 0; i < n; i++)
                {
                    ulong id = N.SteamAPI_ISteamFriends_GetFriendByIndex(friends, i, FriendFlagImmediate);
                    int state = N.SteamAPI_ISteamFriends_GetFriendPersonaState(friends, id);
                    string name = Utf8(N.SteamAPI_ISteamFriends_GetFriendPersonaName(friends, id));
                    res.Add(new KeyValuePair<ulong, string>(id, name + (state == 0 ? "（离线）" : "")));
                }
            }
            res.Sort((a, b) => (a.Value.EndsWith("（离线）") ? 1 : 0).CompareTo(b.Value.EndsWith("（离线）") ? 1 : 0) * 1000
                               + string.Compare(a.Value, b.Value, StringComparison.CurrentCultureIgnoreCase));
            return res;
        }

        public string FriendName(ulong id)
        {
            try { return Utf8(N.SteamAPI_ISteamFriends_GetFriendPersonaName(friends, id)); } catch { return id.ToString(); }
        }

        /// <summary>从「名字 (7656119…)」或纯数字里取出 Steam ID。</summary>
        public static ulong ParseId(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return 0;
            var m = System.Text.RegularExpressions.Regex.Match(text, @"7656\d{13}");
            return m.Success ? ulong.Parse(m.Value) : 0;
        }

        static string ErrText(int e)
        {
            switch (e)
            {
                case 1: return "对方没在运行助手的 Steam P2P";
                case 2: return "对方没有这个程序的权限";
                case 3: return "对方没登录 Steam";
                case 4: return "超时（网络不通或对方没开房）";
                default: return "未知";
            }
        }

        static string Utf8(IntPtr p)
        {
            if (p == IntPtr.Zero) return "";
            int len = 0;
            while (Marshal.ReadByte(p, len) != 0) len++;
            var b = new byte[len];
            Marshal.Copy(p, b, 0, len);
            return Encoding.UTF8.GetString(b);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr LoadLibrary(string path);

        [StructLayout(LayoutKind.Sequential)]
        struct CallbackMsg
        {
            public int hSteamUser;
            public int iCallback;
            public IntPtr pubParam;
            public int cubParam;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct P2PSessionState
        {
            public byte ConnectionActive;
            public byte Connecting;
            public byte P2PSessionError;
            public byte UsingRelay;
            public int BytesQueuedForSend;
            public int PacketsQueuedForSend;
            public uint RemoteIP;
            public ushort RemotePort;
        }

        static class N
        {
            const string Dll = "steam_api64.dll";
            const CallingConvention C = CallingConvention.Cdecl;

            [DllImport(Dll, CallingConvention = C)] [return: MarshalAs(UnmanagedType.I1)] public static extern bool SteamAPI_Init();
            [DllImport(Dll, CallingConvention = C)] public static extern void SteamAPI_Shutdown();
            [DllImport(Dll, CallingConvention = C)] public static extern int SteamAPI_GetHSteamPipe();
            [DllImport(Dll, CallingConvention = C)] public static extern void SteamAPI_ManualDispatch_Init();
            [DllImport(Dll, CallingConvention = C)] public static extern void SteamAPI_ManualDispatch_RunFrame(int pipe);
            [DllImport(Dll, CallingConvention = C)] [return: MarshalAs(UnmanagedType.I1)] public static extern bool SteamAPI_ManualDispatch_GetNextCallback(int pipe, out CallbackMsg msg);
            [DllImport(Dll, CallingConvention = C)] public static extern void SteamAPI_ManualDispatch_FreeLastCallback(int pipe);

            [DllImport(Dll, CallingConvention = C)] public static extern IntPtr SteamAPI_SteamNetworking_v006();
            [DllImport(Dll, CallingConvention = C)] public static extern IntPtr SteamAPI_SteamUser_v021();
            [DllImport(Dll, CallingConvention = C)] public static extern IntPtr SteamAPI_SteamFriends_v017();

            [DllImport(Dll, CallingConvention = C)] [return: MarshalAs(UnmanagedType.I1)]
            public static extern bool SteamAPI_ISteamNetworking_SendP2PPacket(IntPtr self, ulong remote, byte[] data, uint cub, int sendType, int channel);
            [DllImport(Dll, CallingConvention = C)] [return: MarshalAs(UnmanagedType.I1)]
            public static extern bool SteamAPI_ISteamNetworking_IsP2PPacketAvailable(IntPtr self, out uint size, int channel);
            [DllImport(Dll, CallingConvention = C)] [return: MarshalAs(UnmanagedType.I1)]
            public static extern bool SteamAPI_ISteamNetworking_ReadP2PPacket(IntPtr self, byte[] dest, uint cub, out uint size, out ulong remote, int channel);
            [DllImport(Dll, CallingConvention = C)] [return: MarshalAs(UnmanagedType.I1)]
            public static extern bool SteamAPI_ISteamNetworking_AcceptP2PSessionWithUser(IntPtr self, ulong remote);
            [DllImport(Dll, CallingConvention = C)] [return: MarshalAs(UnmanagedType.I1)]
            public static extern bool SteamAPI_ISteamNetworking_GetP2PSessionState(IntPtr self, ulong remote, out P2PSessionState state);

            [DllImport(Dll, CallingConvention = C)] public static extern ulong SteamAPI_ISteamUser_GetSteamID(IntPtr self);
            [DllImport(Dll, CallingConvention = C)] public static extern IntPtr SteamAPI_ISteamFriends_GetPersonaName(IntPtr self);
            [DllImport(Dll, CallingConvention = C)] public static extern int SteamAPI_ISteamFriends_GetFriendCount(IntPtr self, int flags);
            [DllImport(Dll, CallingConvention = C)] public static extern ulong SteamAPI_ISteamFriends_GetFriendByIndex(IntPtr self, int index, int flags);
            [DllImport(Dll, CallingConvention = C)] public static extern IntPtr SteamAPI_ISteamFriends_GetFriendPersonaName(IntPtr self, ulong id);
            [DllImport(Dll, CallingConvention = C)] public static extern int SteamAPI_ISteamFriends_GetFriendPersonaState(IntPtr self, ulong id);
        }
    }
}
