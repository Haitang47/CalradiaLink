using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace CalradiaLink
{
    public class MemberInfo
    {
        public string Nick { get; set; }
        public string Ip { get; set; }
        public string GameVersion { get; set; }
        public string PackHash { get; set; }
        public int PackRevision { get; set; }
        public string AppVersion { get; set; }
        public int LatencyMs { get; set; }
        public bool IsHost { get; set; }
        public string LastSeen { get; set; }
        [ScriptIgnore] public DateTime LastSeenUtc { get; set; }
    }

    public class HostInfo
    {
        public string App { get; set; }
        public string AppVersion { get; set; }
        public string Nick { get; set; }
        public string GameVersion { get; set; }
        public string GameBuild { get; set; }
        public bool HasPack { get; set; }
        public string PackName { get; set; }
        public int PackRevision { get; set; }
        public string PackHash { get; set; }
        // Coop 服务器（v0.4.0 起）
        public bool CoopOpen { get; set; }
        public bool CoopReady { get; set; }
        public bool CoopDirectOnly { get; set; }
        public string CoopSave { get; set; }
        public string CoopVisibility { get; set; }
        public bool CoopHasPassword { get; set; }
        /// <summary>只有设了房间名和房间密码（请求要带房间密钥）时才会发。</summary>
        public string CoopPassword { get; set; }
        /// <summary>房主助手 exe 的 SHA256：成员从房主那里更新助手时核对用（v0.5.0 起）。</summary>
        public string AppSha256 { get; set; }
    }

    public class HelloResponse
    {
        public HostInfo Host { get; set; }
        public List<MemberInfo> Members { get; set; }
    }

    public class BundleRequest
    {
        public string Mod { get; set; }
        public List<string> Paths { get; set; }
    }

    public class PendingSubmission
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Version { get; set; }
        public string Nick { get; set; }
        public string Time { get; set; }
        public long Size { get; set; }
        public int FileCount { get; set; }
        [ScriptIgnore] public string Dir { get; set; }
        [ScriptIgnore] public string FilesDir => Path.Combine(Dir, "files");
    }

    class HttpReq
    {
        public string Method, Path, RemoteIp;
        public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public long ContentLength;
        public Stream Body;

        public string ReadBodyText()
        {
            if (ContentLength > 4 * 1024 * 1024) throw new InvalidDataException("请求太大");
            using (var ms = new MemoryStream())
            {
                Body.CopyTo(ms);
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }
    }

    class LimitedStream : Stream
    {
        readonly Stream inner;
        long left;
        public LimitedStream(Stream inner, long length) { this.inner = inner; left = length; }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (left <= 0) return 0;
            int r = inner.Read(buffer, offset, (int)Math.Min(count, left));
            if (r > 0) left -= r;
            return r;
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    class HttpError : Exception
    {
        public int Code;
        public HttpError(int code, string msg) : base(msg) { Code = code; }
    }

    /// <summary>房主这边的同步服务：给成员发整合包清单和模组文件、接收成员提交的模组、记录在线成员。</summary>
    public class SyncServer
    {
        public const long MaxSubmitBytes = 8L * 1024 * 1024 * 1024;

        TcpListener listener;
        volatile bool running;
        public int Port { get; private set; }
        public string RoomKey { get; set; }
        public Func<Modpack> GetPack { get; set; }
        public Func<string, string> ResolveModDir { get; set; }
        public Func<HostInfo> GetHostInfo { get; set; }
        /// <summary>房主自己的助手 exe：成员可以直接从房主这里更新助手。</summary>
        public Func<string> GetAppFile { get; set; }
        public Func<MemberInfo> GetSelf { get; set; }
        public string PendingDir { get; set; }
        public event Action<PendingSubmission> Submitted;
        public event Action MembersChanged;

        readonly Dictionary<string, MemberInfo> members = new Dictionary<string, MemberInfo>(StringComparer.OrdinalIgnoreCase);

        public bool Running => running;

        public void Start(int port, bool loopbackOnly = false)
        {
            listener = NoInherit.Mark(new TcpListener(loopbackOnly ? IPAddress.Loopback : IPAddress.Any, port));
            listener.Start();
            Port = port;
            running = true;
            new Thread(AcceptLoop) { IsBackground = true, Name = "SyncServer" }.Start();
            Log.Info($"同步服务已启动，端口 {port}");
        }

        public void Stop()
        {
            if (!running) return;
            running = false;
            try { listener.Stop(); } catch { }
            lock (members) members.Clear();
            Log.Info("同步服务已停止");
        }

        public List<MemberInfo> Members()
        {
            var list = new List<MemberInfo>();
            var self = GetSelf?.Invoke();
            if (self != null) list.Add(self);
            lock (members)
            {
                foreach (var m in members.Values.Where(m => (DateTime.UtcNow - m.LastSeenUtc).TotalSeconds < 20).OrderBy(m => m.Nick))
                {
                    m.LastSeen = $"{(int)(DateTime.UtcNow - m.LastSeenUtc).TotalSeconds} 秒前";
                    list.Add(m);
                }
            }
            return list;
        }

        void AcceptLoop()
        {
            while (running)
            {
                TcpClient c;
                try { c = NoInherit.Mark(listener.AcceptTcpClient()); }
                catch { if (!running) return; Thread.Sleep(100); continue; }
                ThreadPool.QueueUserWorkItem(_ => Handle(c));
            }
        }

        void Handle(TcpClient c)
        {
            using (c)
            {
                NetworkStream ns = null;
                try
                {
                    c.NoDelay = true;
                    c.ReceiveTimeout = 120000;
                    c.SendTimeout = 120000;
                    ns = c.GetStream();
                    var req = ReadRequest(ns);
                    req.RemoteIp = ((IPEndPoint)c.Client.RemoteEndPoint).Address.ToString();
                    Route(req, ns);
                }
                catch (HttpError he)
                {
                    try { SendJson(ns, he.Code, new { error = he.Message }); } catch { }
                }
                catch (Exception ex)
                {
                    Log.Error("处理同步请求时出错", ex);
                    try { SendJson(ns, 500, new { error = ex.Message }); } catch { }
                }
            }
        }

        void Route(HttpReq req, NetworkStream ns)
        {
            if (!string.IsNullOrEmpty(RoomKey))
            {
                req.Headers.TryGetValue("X-Room-Key", out var key);
                if (key != RoomKey) throw new HttpError(403, "房间名或密码不对");
            }
            switch (req.Method + " " + req.Path)
            {
                case "GET /api/info":
                    SendJson(ns, 200, GetHostInfo());
                    return;
                case "POST /api/hello":
                    {
                        var m = Json.Deserialize<MemberInfo>(req.ReadBodyText());
                        if (m == null || string.IsNullOrWhiteSpace(m.Nick)) throw new HttpError(400, "缺少昵称");
                        m.Ip = req.RemoteIp;
                        m.LastSeenUtc = DateTime.UtcNow;
                        m.IsHost = false;
                        bool isNew;
                        lock (members) { isNew = !members.ContainsKey(m.Nick); members[m.Nick] = m; }
                        if (isNew) Log.Info($"成员 {m.Nick}（{m.Ip}）连上了");
                        MembersChanged?.Invoke();
                        SendJson(ns, 200, new HelloResponse { Host = GetHostInfo(), Members = Members() });
                        return;
                    }
                case "GET /api/manifest":
                    {
                        var p = GetPack();
                        if (p == null) throw new HttpError(404, "房主还没发布整合包");
                        SendJson(ns, 200, p);
                        return;
                    }
                case "POST /api/bundle":
                    SendBundle(req, ns);
                    return;
                case "GET /api/app":
                    {
                        string f = GetAppFile?.Invoke();
                        if (f == null || !File.Exists(f)) throw new HttpError(404, "房主这边拿不到助手程序");
                        using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                        {
                            string head = $"HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Length: {fs.Length}\r\nConnection: close\r\n\r\n";
                            var hb = Encoding.ASCII.GetBytes(head);
                            ns.Write(hb, 0, hb.Length);
                            Log.Info($"把助手 v{AppInfo.Version} 发给 {req.RemoteIp}（{Fmt.Size(fs.Length)}）");
                            fs.CopyTo(ns, 1 << 16);
                        }
                        return;
                    }
                case "POST /api/submit":
                    ReceiveSubmission(req, ns);
                    return;
                case "GET /api/submit-check":
                    {
                        req.Query.TryGetValue("mod", out var cid);
                        req.Query.TryGetValue("nick", out var cnick);
                        req.Query.TryGetValue("size", out var csize);
                        long.TryParse(csize, out var clen);
                        ValidateSubmit(cid, cnick, clen);
                        SendJson(ns, 200, new { ok = true });
                    }
                    return;
                default:
                    throw new HttpError(404, "没有这个接口：" + req.Path);
            }
        }

        void SendBundle(HttpReq req, NetworkStream ns)
        {
            var br = Json.Deserialize<BundleRequest>(req.ReadBodyText());
            var pack = GetPack() ?? throw new HttpError(404, "房主还没发布整合包");
            var mod = pack.FindMod(br?.Mod) ?? throw new HttpError(404, "整合包里没有模组 " + br?.Mod);
            if (mod.SelfInstall) throw new HttpError(403, $"{mod.Name} 要各自安装（创意工坊订阅或官方下载），房主不转发");
            var allowed = new HashSet<string>(mod.Files.Select(f => f.P), StringComparer.Ordinal);
            var paths = (br.Paths ?? new List<string>()).Where(p => allowed.Contains(p)).Distinct().ToList();
            if (paths.Count != (br.Paths?.Count ?? 0)) throw new HttpError(400, "请求了清单以外的文件");
            string dir = ResolveModDir(mod.Id) ?? throw new HttpError(404, "房主电脑上找不到模组 " + mod.Name);
            foreach (var p in paths)
                if (!File.Exists(PathUtil.SafeCombine(dir, p)))
                    throw new HttpError(409, $"房主电脑上 {mod.Name} 的文件 {p} 不见了，请房主重新发布整合包");
            long len = Bundle.ComputeLength(dir, paths);
            string head = $"HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Length: {len}\r\nConnection: close\r\n\r\n";
            var hb = Encoding.ASCII.GetBytes(head);
            ns.Write(hb, 0, hb.Length);
            Log.Info($"正在发送 {mod.Name}：{paths.Count} 个文件，{Fmt.Size(len)} → {req.RemoteIp}");
            using (var bs = new BufferedStream(ns, 1 << 16))
                Bundle.Write(bs, dir, paths, null);
        }

        /// <summary>提交前的检查。成员上传前会先单独问一次（预检），这样被拒绝时能看到原因，而不是上传到一半断线。</summary>
        static void ValidateSubmit(string id, string nick, long length)
        {
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(nick)) throw new HttpError(400, "缺少模组 Id 或昵称");
            if (CoopSupport.IsHostManaged(id)) throw new HttpError(400, $"{id} 版本由房主管理，不能由成员提交");
            if (length > MaxSubmitBytes) throw new HttpError(413, $"模组太大了（上限 {Fmt.Size(MaxSubmitBytes)}）");
        }

        void ReceiveSubmission(HttpReq req, NetworkStream ns)
        {
            req.Query.TryGetValue("mod", out var id);
            req.Query.TryGetValue("nick", out var nick);
            req.Query.TryGetValue("name", out var name);
            req.Query.TryGetValue("version", out var version);
            ValidateSubmit(id, nick, req.ContentLength);
            string dir = Path.Combine(PendingDir, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + PathUtil.SafeName(nick) + "-" + PathUtil.SafeName(id));
            var sub = new PendingSubmission { Id = id, Name = name ?? id, Version = version ?? "", Nick = nick, Time = DateTime.Now.ToString("MM-dd HH:mm"), Dir = dir };
            try
            {
                Bundle.Read(req.Body, (rel, size) =>
                {
                    sub.Size += size;
                    sub.FileCount++;
                    if (sub.Size > MaxSubmitBytes) throw new HttpError(413, "模组太大了");
                    return PathUtil.SafeCombine(sub.FilesDir, rel);
                }, null, null);
                var info = ModuleScanner.TryRead(sub.FilesDir, "local", null);
                if (info == null) throw new HttpError(400, "提交的文件夹里没有 SubModule.xml，不像骑砍2模组");
                if (!ModuleIndex.Eq(info.Id, id)) throw new HttpError(400, $"SubModule.xml 里的 Id 是 {info.Id}，和提交的 {id} 不一致");
                Json.Save(Path.Combine(dir, "meta.json"), sub);
            }
            catch
            {
                PathUtil.TryDeleteDir(dir);
                throw;
            }
            Log.Info($"收到 {nick} 提交的模组 {sub.Name}（{sub.FileCount} 个文件，{Fmt.Size(sub.Size)}），等你确认");
            SendJson(ns, 200, new { ok = true });
            Submitted?.Invoke(sub);
        }

        public List<PendingSubmission> ListPending()
        {
            var res = new List<PendingSubmission>();
            if (string.IsNullOrEmpty(PendingDir) || !Directory.Exists(PendingDir)) return res;
            foreach (var d in Directory.GetDirectories(PendingDir).OrderBy(x => x))
            {
                var s = Json.Load<PendingSubmission>(Path.Combine(d, "meta.json"));
                if (s == null) continue;
                s.Dir = d;
                res.Add(s);
            }
            return res;
        }

        static HttpReq ReadRequest(NetworkStream ns)
        {
            var bytes = new List<byte>(1024);
            while (true)
            {
                int b = ns.ReadByte();
                if (b < 0) throw new EndOfStreamException("连接提前关闭");
                bytes.Add((byte)b);
                int n = bytes.Count;
                if (n >= 4 && bytes[n - 4] == '\r' && bytes[n - 3] == '\n' && bytes[n - 2] == '\r' && bytes[n - 1] == '\n') break;
                if (n > 32 * 1024) throw new HttpError(431, "请求头太大");
            }
            string text = Encoding.UTF8.GetString(bytes.ToArray());
            var lines = text.Split(new[] { "\r\n" }, StringSplitOptions.None);
            var first = lines[0].Split(' ');
            if (first.Length < 2) throw new HttpError(400, "请求格式不对");
            var req = new HttpReq { Method = first[0].ToUpperInvariant() };
            string target = first[1];
            int q = target.IndexOf('?');
            req.Path = q >= 0 ? target.Substring(0, q) : target;
            if (q >= 0)
                foreach (var kv in target.Substring(q + 1).Split('&'))
                {
                    if (kv.Length == 0) continue;
                    int eq = kv.IndexOf('=');
                    string k = Uri.UnescapeDataString((eq >= 0 ? kv.Substring(0, eq) : kv).Replace('+', ' '));
                    string v = eq >= 0 ? Uri.UnescapeDataString(kv.Substring(eq + 1).Replace('+', ' ')) : "";
                    req.Query[k] = v;
                }
            for (int i = 1; i < lines.Length; i++)
            {
                int c = lines[i].IndexOf(':');
                if (c <= 0) continue;
                req.Headers[lines[i].Substring(0, c).Trim()] = lines[i].Substring(c + 1).Trim();
            }
            if (req.Headers.TryGetValue("Content-Length", out var cl)) long.TryParse(cl, out req.ContentLength);
            req.Body = new LimitedStream(ns, req.ContentLength);
            return req;
        }

        static void SendJson(Stream ns, int code, object o)
        {
            if (ns == null) return;
            var body = Encoding.UTF8.GetBytes(Json.Serialize(o));
            string head = $"HTTP/1.1 {code} {(code == 200 ? "OK" : "Error")}\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";
            var hb = Encoding.ASCII.GetBytes(head);
            ns.Write(hb, 0, hb.Length);
            ns.Write(body, 0, body.Length);
            ns.Flush();
        }
    }

    /// <summary>成员这边：连房主的同步服务。</summary>
    public class SyncClient
    {
        public const int DefaultPort = 47800;
        readonly string baseUrl;
        readonly string roomKey;

        static SyncClient()
        {
            ServicePointManager.Expect100Continue = false;
            ServicePointManager.DefaultConnectionLimit = 16;
        }

        public SyncClient(string hostPort, string roomKey)
        {
            hostPort = hostPort.Trim();
            if (hostPort.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) hostPort = hostPort.Substring(7);
            hostPort = hostPort.TrimEnd('/');
            if (hostPort.IndexOf(':') < 0) hostPort += ":" + DefaultPort;
            baseUrl = "http://" + hostPort;
            this.roomKey = roomKey;
        }

        public string BaseUrl => baseUrl;

        HttpWebRequest Req(string method, string pathAndQuery, int timeoutMs)
        {
            var r = (HttpWebRequest)WebRequest.Create(baseUrl + pathAndQuery);
            r.Method = method;
            r.KeepAlive = false;
            r.Timeout = timeoutMs;
            r.ReadWriteTimeout = 120000;
            r.Proxy = null; // 不走系统代理（很多人开着加速器/代理）
            r.UserAgent = "CalradiaLink/" + AppInfo.Version;
            if (!string.IsNullOrEmpty(roomKey)) r.Headers["X-Room-Key"] = roomKey;
            return r;
        }

        static HttpWebResponse Send(HttpWebRequest r)
        {
            try { return (HttpWebResponse)r.GetResponse(); }
            catch (WebException we) when (we.Response is HttpWebResponse hr)
            {
                string msg;
                try
                {
                    using (var sr = new StreamReader(hr.GetResponseStream(), Encoding.UTF8))
                    {
                        var d = Json.Deserialize<Dictionary<string, object>>(sr.ReadToEnd());
                        msg = d != null && d.TryGetValue("error", out var e) ? e?.ToString() : hr.StatusDescription;
                    }
                }
                catch { msg = hr.StatusDescription; }
                hr.Dispose();
                throw new Exception(msg);
            }
            catch (WebException we)
            {
                throw new Exception("连不上房主（" + we.Status + "）", we);
            }
        }

        T GetJson<T>(string path, int timeout)
        {
            var r = Req("GET", path, timeout);
            using (var resp = Send(r))
            using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                return Json.Deserialize<T>(sr.ReadToEnd());
        }

        T PostJson<T>(string path, object body, int timeout)
        {
            var r = Req("POST", path, timeout);
            var b = Encoding.UTF8.GetBytes(Json.Serialize(body));
            r.ContentType = "application/json; charset=utf-8";
            r.ContentLength = b.Length;
            using (var s = r.GetRequestStream()) s.Write(b, 0, b.Length);
            using (var resp = Send(r))
            using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                return Json.Deserialize<T>(sr.ReadToEnd());
        }

        public HostInfo Info() => GetJson<HostInfo>("/api/info", 5000);
        public HelloResponse Hello(MemberInfo me) => PostJson<HelloResponse>("/api/hello", me, 8000);
        public Modpack Manifest() => GetJson<Modpack>("/api/manifest", 30000);

        /// <summary>下载房主的助手 exe（更新自己用）。</summary>
        public void DownloadApp(string dest, Action<long, long> progress)
        {
            var r = Req("GET", "/api/app", 30000);
            using (var resp = Send(r))
            using (var src = resp.GetResponseStream())
            using (var dst = File.Create(dest))
            {
                long total = resp.ContentLength, done = 0;
                var buf = new byte[1 << 16];
                int n;
                while ((n = src.Read(buf, 0, buf.Length)) > 0) { dst.Write(buf, 0, n); done += n; progress?.Invoke(done, total); }
                if (total > 0 && done != total) throw new IOException($"只收到 {done}/{total} 字节");
            }
        }

        /// <summary>从房主下载一个模组的若干文件到 stagingDir，并逐个校验哈希。</summary>
        public void Download(PackMod mod, List<PackFile> files, string stagingDir, Action<long> progress)
        {
            if (files.Count == 0) return;
            var r = Req("POST", "/api/bundle", 30000);
            var b = Encoding.UTF8.GetBytes(Json.Serialize(new BundleRequest { Mod = mod.Id, Paths = files.Select(f => f.P).ToList() }));
            r.ContentType = "application/json; charset=utf-8";
            r.ContentLength = b.Length;
            using (var s = r.GetRequestStream()) s.Write(b, 0, b.Length);
            var expect = files.ToDictionary(f => f.P, StringComparer.Ordinal);
            int got = 0;
            using (var resp = Send(r))
            using (var s = new BufferedStream(resp.GetResponseStream(), 1 << 16))
            {
                Bundle.Read(s, (rel, size) =>
                {
                    if (!expect.TryGetValue(rel, out var f) || f.S != size)
                        throw new InvalidDataException($"房主发来的 {rel} 和清单对不上（房主可能改了模组但没重新发布）");
                    return PathUtil.SafeCombine(stagingDir, rel);
                }, (rel, size, h) =>
                {
                    if (!string.Equals(h, expect[rel].H, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"{rel} 校验失败（房主可能改了模组但没重新发布）");
                    got++;
                }, progress);
            }
            if (got != files.Count) throw new InvalidDataException($"{mod.Name} 只收到 {got}/{files.Count} 个文件");
        }

        /// <summary>把本机的一个模组整个提交给房主。</summary>
        public void Submit(ModuleInfo m, string nick, Action<long, long> progress)
        {
            var rels = Directory.EnumerateFiles(m.Dir, "*", SearchOption.AllDirectories).Select(f => PathUtil.Rel(m.Dir, f)).ToList();
            long len = Bundle.ComputeLength(m.Dir, rels);
            string q = "?mod=" + Uri.EscapeDataString(m.Id) + "&nick=" + Uri.EscapeDataString(nick)
                     + "&name=" + Uri.EscapeDataString(m.Name ?? m.Id) + "&version=" + Uri.EscapeDataString(m.Version ?? "");
            GetJson<Dictionary<string, object>>("/api/submit-check" + q + "&size=" + len, 15000); // 先问房主收不收，被拒会直接抛出原因
            var r = Req("POST", "/api/submit" + q, 30000);
            r.ContentType = "application/octet-stream";
            r.ContentLength = len;
            r.AllowWriteStreamBuffering = false;
            r.SendChunked = false;
            using (var s = r.GetRequestStream())
            using (var bs = new BufferedStream(s, 1 << 16))
                Bundle.Write(bs, m.Dir, rels, done => progress?.Invoke(done, len));
            using (Send(r)) { }
        }
    }
}
