using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace CalradiaLink
{
    /// <summary>可靠、有序的点对点消息通道（Steam P2P，或测试用的内存通道）。所有方法只在隧道的泵线程里调用。</summary>
    public interface IP2PTransport
    {
        ulong MyId { get; }
        void Pump();
        bool Send(ulong peer, byte[] data, int length);
        bool TryReceive(out ulong peer, out byte[] data);
        long QueuedBytes(ulong peer);
    }

    /// <summary>
    /// 把 TCP 连接搬到点对点消息通道上：
    /// 成员端在本机开一个端口，助手的同步请求连到这里，被转发给房主；
    /// 房主端收到后连到自己的同步服务（127.0.0.1:端口），再把回应送回去。
    /// 帧格式：[类型 1 字节][连接号 4 字节][数据]，类型 1=打开 2=数据 3=关闭。
    /// </summary>
    public sealed class P2PTunnel : IDisposable
    {
        const byte Open = 1, Data = 2, Close = 3;
        const int ChunkSize = 32 * 1024;
        const long MaxQueued = 2 * 1024 * 1024;

        readonly IP2PTransport transport;
        readonly bool isHost;
        readonly int targetPort;
        readonly ulong hostPeer;
        readonly BlockingCollection<KeyValuePair<ulong, byte[]>> outbox = new BlockingCollection<KeyValuePair<ulong, byte[]>>(256);
        readonly ConcurrentDictionary<string, Conn> conns = new ConcurrentDictionary<string, Conn>();
        TcpListener listener;
        Thread pumpThread;
        volatile bool running;
        int nextId;
        KeyValuePair<ulong, byte[]>? pending;

        public int LocalPort { get; private set; }
        public long BytesIn, BytesOut;
        public readonly ConcurrentDictionary<ulong, DateTime> Peers = new ConcurrentDictionary<ulong, DateTime>();
        public event Action<ulong> NewPeer;

        class Conn
        {
            public ulong Peer;
            public uint Id;
            public TcpClient Tcp;
            public readonly BlockingCollection<byte[]> ToTcp = new BlockingCollection<byte[]>();
            public int Closed;
            public int PipesDone;
        }

        P2PTunnel(IP2PTransport t, bool isHost, int targetPort, ulong hostPeer)
        {
            transport = t;
            this.isHost = isHost;
            this.targetPort = targetPort;
            this.hostPeer = hostPeer;
        }

        /// <summary>房主：把收到的连接转给本机 targetPort。</summary>
        public static P2PTunnel StartHost(IP2PTransport t, int targetPort)
        {
            var tun = new P2PTunnel(t, true, targetPort, 0);
            tun.StartPump();
            return tun;
        }

        /// <summary>成员：在本机随机端口监听，转发到房主。</summary>
        public static P2PTunnel StartMember(IP2PTransport t, ulong hostPeer)
        {
            var tun = new P2PTunnel(t, false, 0, hostPeer);
            tun.listener = NoInherit.Mark(new TcpListener(IPAddress.Loopback, 0));
            tun.listener.Start();
            tun.LocalPort = ((IPEndPoint)tun.listener.LocalEndpoint).Port;
            tun.StartPump();
            new Thread(tun.AcceptLoop) { IsBackground = true, Name = "TunnelAccept" }.Start();
            return tun;
        }

        void StartPump()
        {
            running = true;
            pumpThread = new Thread(PumpLoop) { IsBackground = true, Name = "TunnelPump" };
            pumpThread.Start();
        }

        public void Dispose()
        {
            running = false;
            try { listener?.Stop(); } catch { }
            foreach (var c in conns.Values) CloseLocal(c);
            pumpThread?.Join(2000);
        }

        static string Key(ulong peer, uint id) => peer + ":" + id;

        // ---------------- 泵线程：收发 P2P 消息 ----------------
        void PumpLoop()
        {
            while (running)
            {
                bool busy = false;
                try
                {
                    transport.Pump();
                    for (int n = 0; n < 512 && transport.TryReceive(out var peer, out var msg); n++)
                    {
                        busy = true;
                        Handle(peer, msg);
                    }
                    for (int n = 0; n < 512; n++)
                    {
                        if (pending == null)
                        {
                            if (!outbox.TryTake(out var item)) break;
                            pending = item;
                        }
                        var p = pending.Value;
                        if (transport.QueuedBytes(p.Key) > MaxQueued) break;
                        if (!transport.Send(p.Key, p.Value, p.Value.Length)) break;
                        Interlocked.Add(ref BytesOut, p.Value.Length);
                        pending = null;
                        busy = true;
                    }
                }
                catch (Exception ex) { Log.Error("隧道出错", ex); Thread.Sleep(200); }
                if (!busy) Thread.Sleep(1);
            }
        }

        void Handle(ulong peer, byte[] msg)
        {
            if (msg.Length < 5) return;
            Interlocked.Add(ref BytesIn, msg.Length);
            byte type = msg[0];
            uint id = BitConverter.ToUInt32(msg, 1);
            string key = Key(peer, id);
            if (isHost)
            {
                bool isNew = !Peers.ContainsKey(peer);
                Peers[peer] = DateTime.UtcNow;
                if (isNew) NewPeer?.Invoke(peer);
            }
            switch (type)
            {
                case Open:
                    if (!isHost || conns.ContainsKey(key)) return;
                    var c = new Conn { Peer = peer, Id = id };
                    conns[key] = c;
                    // 连本机同步服务可能要一点时间，放到线程池里做；期间到达的数据先排在 ToTcp 里
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        try
                        {
                            var tcp = NoInherit.Mark(new TcpClient { NoDelay = true });
                            tcp.Connect(IPAddress.Loopback, targetPort);
                            c.Tcp = tcp;
                            StartPipes(c);
                        }
                        catch (Exception ex)
                        {
                            Log.Warn("隧道连不上本机同步服务：" + ex.Message);
                            SendFrame(c.Peer, Close, c.Id, null, 0, 0);
                            conns.TryRemove(key, out Conn _);
                        }
                    });
                    break;
                case Data:
                    if (conns.TryGetValue(key, out var cd) && !cd.ToTcp.IsAddingCompleted)
                    {
                        var payload = new byte[msg.Length - 5];
                        Buffer.BlockCopy(msg, 5, payload, 0, payload.Length);
                        cd.ToTcp.Add(payload);
                    }
                    break;
                case Close:
                    if (conns.TryGetValue(key, out var cc)) cc.ToTcp.CompleteAdding();
                    break;
            }
        }

        // ---------------- 成员端：本机监听 ----------------
        void AcceptLoop()
        {
            while (running)
            {
                TcpClient tcp;
                try { tcp = NoInherit.Mark(listener.AcceptTcpClient()); }
                catch { if (!running) return; continue; }
                tcp.NoDelay = true;
                var c = new Conn { Peer = hostPeer, Id = (uint)Interlocked.Increment(ref nextId), Tcp = tcp };
                conns[Key(c.Peer, c.Id)] = c;
                SendFrame(c.Peer, Open, c.Id, null, 0, 0);
                StartPipes(c);
            }
        }

        // ---------------- TCP ↔ 隧道 ----------------
        void StartPipes(Conn c)
        {
            new Thread(() => ReadTcp(c)) { IsBackground = true, Name = "TunnelRead" }.Start();
            new Thread(() => WriteTcp(c)) { IsBackground = true, Name = "TunnelWrite" }.Start();
        }

        void ReadTcp(Conn c)
        {
            var buf = new byte[ChunkSize];
            try
            {
                var s = c.Tcp.GetStream();
                int r;
                while (running && (r = s.Read(buf, 0, buf.Length)) > 0)
                    SendFrame(c.Peer, Data, c.Id, buf, 0, r);
            }
            catch { }
            SendFrame(c.Peer, Close, c.Id, null, 0, 0);
            PipeDone(c);
        }

        void WriteTcp(Conn c)
        {
            try
            {
                var s = c.Tcp.GetStream();
                foreach (var chunk in c.ToTcp.GetConsumingEnumerable())
                    s.Write(chunk, 0, chunk.Length);
                s.Flush();
                c.Tcp.Client.Shutdown(SocketShutdown.Send); // 告诉本地这边：对方说完了
            }
            catch { }
            PipeDone(c);
        }

        /// <summary>读、写两个方向都结束后才真正关闭本地连接。</summary>
        void PipeDone(Conn c)
        {
            if (Interlocked.Increment(ref c.PipesDone) == 2) CloseLocal(c);
        }

        void CloseLocal(Conn c)
        {
            if (Interlocked.Exchange(ref c.Closed, 1) == 1) return;
            try { c.ToTcp.CompleteAdding(); } catch { }
            try { c.Tcp?.Close(); } catch { }
            conns.TryRemove(Key(c.Peer, c.Id), out Conn _);
        }

        void SendFrame(ulong peer, byte type, uint id, byte[] data, int off, int len)
        {
            var f = new byte[5 + len];
            f[0] = type;
            Buffer.BlockCopy(BitConverter.GetBytes(id), 0, f, 1, 4);
            if (len > 0) Buffer.BlockCopy(data, off, f, 5, len);
            try { outbox.Add(new KeyValuePair<ulong, byte[]>(peer, f)); } catch (InvalidOperationException) { }
        }
    }

    /// <summary>测试用：两个对象之间直接传消息。</summary>
    public sealed class LoopbackTransport : IP2PTransport
    {
        readonly ConcurrentQueue<KeyValuePair<ulong, byte[]>> inbox = new ConcurrentQueue<KeyValuePair<ulong, byte[]>>();
        LoopbackTransport other;
        public ulong MyId { get; }
        LoopbackTransport(ulong id) { MyId = id; }

        public static void Pair(ulong a, ulong b, out LoopbackTransport ta, out LoopbackTransport tb)
        {
            ta = new LoopbackTransport(a);
            tb = new LoopbackTransport(b);
            ta.other = tb;
            tb.other = ta;
        }

        public void Pump() { }
        public bool Send(ulong peer, byte[] data, int length)
        {
            if (peer != other.MyId) return true; // 对方不存在：丢掉
            var copy = new byte[length];
            Buffer.BlockCopy(data, 0, copy, 0, length);
            other.inbox.Enqueue(new KeyValuePair<ulong, byte[]>(MyId, copy));
            return true;
        }
        public bool TryReceive(out ulong peer, out byte[] data)
        {
            if (inbox.TryDequeue(out var kv)) { peer = kv.Key; data = kv.Value; return true; }
            peer = 0; data = null; return false;
        }
        public long QueuedBytes(ulong peer) => 0;
    }
}
