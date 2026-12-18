using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;

namespace CalradiaLink
{
    public static class AppPaths
    {
        public static string AppDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
        public static string DataDir = Path.Combine(AppDir, "data");
        public static string SettingsFile => Path.Combine(DataDir, "settings.json");
        public static string PackFile => Path.Combine(DataDir, "modpack.json");
        public static string HashCacheFile => Path.Combine(DataDir, "hashcache.json");
        public static string PendingDir => Path.Combine(DataDir, "pending");
        /// <summary>发布、导出过的清单，做更新包时用来比对。</summary>
        public static string SnapshotDir => Path.Combine(DataDir, "snapshots");
        public static string LogFile => Path.Combine(DataDir, "log.txt");
        public static string EasyTierDir => Path.Combine(AppDir, "easytier");
    }

    public class Settings
    {
        public string Nick { get; set; } = Environment.UserName;
        public bool IsHost { get; set; } = true;
        public string RoomName { get; set; } = "";
        public string RoomSecret { get; set; } = "";
        public bool UseEasyTier { get; set; } = true;   // 旧版设置，只用来迁移
        /// <summary>联机方式：easytier / steam / manual</summary>
        public string ConnMode { get; set; } = "";
        public string SteamHost { get; set; } = "";
        public string RelayPeers { get; set; } = DefaultRelays;
        public int IpOctet { get; set; }
        public string ManualHost { get; set; } = "";
        public string GameDir { get; set; } = "";
        public int Port { get; set; } = SyncClient.DefaultPort;
        public bool WriteLauncherData { get; set; } = true;
        /// <summary>「启动游戏」页的玩法：online（联机整合包 / Coop）或 single（自己的单机模组）；空 = 还没切过，按官方启动器现在的勾选判断</summary>
        public string PlayMode { get; set; } = "";
        public string PackName { get; set; } = "我们的整合包";
        public string GithubMirror { get; set; } = "";
        /// <summary>打开助手时自动连上次的房间（连成功过一次才会自动连）。</summary>
        public bool AutoConnect { get; set; } = true;
        public bool ConnectedOnce { get; set; }
        /// <summary>房主：已经提醒过的第三方模组（null = 还没初始化，第一次打开时把已装的都算进来）。</summary>
        public List<string> KnownMods { get; set; }
        /// <summary>自动检查助手有没有新版本（GitHub，或者房主的助手比你新）。</summary>
        public bool AutoCheckUpdate { get; set; } = true;
        /// <summary>点过「跳过这个版本」的版本号。</summary>
        public string SkipVersion { get; set; } = "";
        /// <summary>房主开 Coop 服务器时自动备份存档。</summary>
        public bool AutoBackupSaves { get; set; } = true;

        // 2026-12 实测：public.easytier.cn / .top 已经解析不到了；这两个社区节点能连（一个在国内，一个在美国）
        public const string DefaultRelays = "tcp://dreamlife.indevs.in:11010 tcp://easytier-us.slarker.me:11010";
        const string OldDefaultRelays = "tcp://public.easytier.cn:11010 tcp://public.easytier.top:11010";

        public const string ModeEasyTier = "easytier", ModeSteam = "steam", ModeManual = "manual";
        public const string PlayOnline = "online", PlaySingle = "single";

        public static Settings Load()
        {
            var s = Json.Load<Settings>(AppPaths.SettingsFile) ?? new Settings();
            if (s.ConnMode != ModeEasyTier && s.ConnMode != ModeSteam && s.ConnMode != ModeManual)
                s.ConnMode = s.UseEasyTier ? ModeEasyTier : ModeManual;
            if (string.IsNullOrWhiteSpace(s.RelayPeers) || s.RelayPeers.Trim() == OldDefaultRelays) s.RelayPeers = DefaultRelays;
            return s;
        }
        public void Save() { try { Json.Save(AppPaths.SettingsFile, this); } catch (Exception ex) { Log.Error("保存设置失败", ex); } }

        public string RoomKey() =>
            string.IsNullOrEmpty(RoomName) && string.IsNullOrEmpty(RoomSecret) ? "" : Hashing.Sha256Text("calradia|" + RoomName.Trim() + "|" + RoomSecret);
    }

    public static class Elevation
    {
        public static bool IsAdmin()
        {
            using (var id = WindowsIdentity.GetCurrent()) return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }

        public static bool RelaunchElevated(string args)
        {
            try
            {
                Process.Start(new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName, args) { UseShellExecute = true, Verb = "runas" });
                return true;
            }
            catch (Win32Exception) { return false; } // 用户在 UAC 里点了「否」
        }
    }

    public static class Firewall
    {
        /// <summary>给程序加入站放行规则（需要管理员）。已存在就跳过。</summary>
        public static void EnsureProgramRule(string ruleName, string program)
        {
            if (!Elevation.IsAdmin() || !File.Exists(program)) return;
            if (Run("advfirewall firewall show rule name=\"" + ruleName + "\"") == 0) return;
            int code = Run($"advfirewall firewall add rule name=\"{ruleName}\" dir=in action=allow program=\"{program}\" enable=yes profile=any");
            if (code == 0) Log.Info("已添加防火墙放行规则：" + ruleName);
            else Log.Warn("添加防火墙规则失败：" + ruleName);
        }

        static int Run(string args)
        {
            try
            {
                using (var p = Process.Start(new ProcessStartInfo("netsh.exe", args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true }))
                {
                    p.StandardOutput.ReadToEnd();
                    p.WaitForExit(10000);
                    return p.ExitCode;
                }
            }
            catch { return -1; }
        }
    }

    /// <summary>
    /// 内置组网：调用 EasyTier（开源 P2P 组网工具，LGPL-3.0）把房间里的人拉进同一个虚拟局域网。
    /// 房主固定用 10.126.126.1，成员按昵称算一个 10.126.126.x。
    /// </summary>
    public class EasyTier
    {
        public const string Subnet = "10.126.126.";
        public const string HostIp = Subnet + "1";
        public const int RpcPort = 15889;
        public const string FallbackZipUrl = "https://github.com/EasyTier/EasyTier/releases/download/v2.6.4/easytier-windows-x86_64-v2.6.4.zip";
        public const string FallbackZipSha256 = "27af91e270e554709b048bd32327fefd2dfce5062ae1e8701af7550c6f525f84";

        Process proc;
        public string CoreExe => Path.Combine(AppPaths.EasyTierDir, "easytier-core.exe");
        public string CliExe => Path.Combine(AppPaths.EasyTierDir, "easytier-cli.exe");
        public bool Installed => File.Exists(CoreExe);
        public bool Running { get { try { return proc != null && !proc.HasExited; } catch { return false; } } }
        public string MyIp { get; private set; }

        public static int OctetFor(string nick)
        {
            uint h = 2166136261;
            foreach (char c in (nick ?? "").Trim().ToLowerInvariant()) { h ^= c; h *= 16777619; }
            return 10 + (int)(h % 240);
        }

        public void Start(string room, string secret, bool isHost, string nick, int octet, IEnumerable<string> peers)
        {
            if (!Installed) throw new FileNotFoundException("没找到组网组件 easytier-core.exe");
            if (!Elevation.IsAdmin()) throw new InvalidOperationException("内置组网要创建虚拟网卡，需要用管理员身份运行助手");
            KillStray();
            MyIp = isHost ? HostIp : Subnet + (octet >= 2 && octet <= 254 ? octet : OctetFor(nick));
            var args = new List<string>
            {
                "--network-name", Q("calradia-" + room.Trim()),
                "--network-secret", Q(secret),
                "-i", MyIp,
                "--hostname", Q(SafeHostname(nick)),
                "--rpc-portal", "127.0.0.1:" + RpcPort,
                "--latency-first",
                "--multi-thread",
                "--console-log-level", "warn",
            };
            foreach (var p in peers) { args.Add("-p"); args.Add(Q(p)); }
            var psi = new ProcessStartInfo(CoreExe, string.Join(" ", args))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = AppPaths.EasyTierDir,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            proc.OutputDataReceived += (s, e) => LogCoreLine(e.Data, secret);
            proc.ErrorDataReceived += (s, e) => LogCoreLine(e.Data, secret);
            proc.Exited += (s, e) => Log.Info("组网进程已退出");
            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            Log.Info($"组网已启动：房间 {room}，我的虚拟 IP {MyIp}，中继节点 {string.Join("、", peers)}");
        }

        public void Stop()
        {
            try { if (Running) { proc.Kill(); proc.WaitForExit(3000); } } catch { }
            proc = null;
            MyIp = null;
        }

        /// <summary>组网进程的输出写进日志；房间密码打码（日志可能会发给别人看）。</summary>
        static void LogCoreLine(string line, string secret)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            line = StripAnsi(line);
            if (line.IndexOf("secret", StringComparison.OrdinalIgnoreCase) >= 0 && line.Contains("="))
                line = line.Substring(0, line.IndexOf('=') + 1) + " \"***\"";
            if (!string.IsNullOrEmpty(secret)) line = line.Replace(secret, "***");
            Log.Info("[组网] " + line);
        }

        void KillStray()
        {
            foreach (var p in Process.GetProcessesByName("easytier-core"))
            {
                try
                {
                    if (string.Equals(p.MainModule.FileName, CoreExe, StringComparison.OrdinalIgnoreCase))
                    {
                        p.Kill();
                        p.WaitForExit(3000);
                        Log.Info("关掉了上次残留的组网进程");
                    }
                }
                catch { }
            }
        }

        /// <summary>调用 easytier-cli 查看节点（JSON）。</summary>
        public string PeersText()
        {
            if (!File.Exists(CliExe) || !Running) return null;
            try
            {
                using (var p = Process.Start(new ProcessStartInfo(CliExe, "-p 127.0.0.1:" + RpcPort + " -o json peer")
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                }))
                {
                    string o = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(5000);
                    return StripAnsi(o);
                }
            }
            catch (Exception ex) { return "查询失败：" + ex.Message; }
        }

        /// <summary>把 easytier-cli 的输出（JSON 或表格）解析成「字段 → 值」。</summary>
        public static List<Dictionary<string, string>> ParseTable(string text)
        {
            var rows = new List<Dictionary<string, string>>();
            if (string.IsNullOrEmpty(text)) return rows;
            string t = text.Trim();
            if (t.StartsWith("["))
            {
                try
                {
                    foreach (var o in Json.Deserialize<ArrayList>(t))
                    {
                        if (!(o is Dictionary<string, object> d)) continue;
                        var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var kv in d) row[kv.Key] = kv.Value?.ToString() ?? "";
                        rows.Add(row);
                    }
                    return rows;
                }
                catch { rows.Clear(); }
            }
            List<string> header = null;
            foreach (var raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (!line.StartsWith("|")) continue;
                var cells = line.Trim('|').Split('|').Select(c => c.Trim()).ToList();
                if (header == null) { header = cells.Select(c => c.ToLowerInvariant()).ToList(); continue; }
                if (cells.All(c => c.Trim('-', ' ', '+', '=').Length == 0)) continue;
                var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < header.Count && i < cells.Count; i++) row[header[i]] = cells[i];
                rows.Add(row);
            }
            return rows;
        }

        /// <summary>从 GitHub 下载 EasyTier（官方发布页），解压到助手目录下的 easytier 文件夹。</summary>
        public static void Download(string mirrorPrefix, Action<string> status, Action<long, long> progress)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12 | (SecurityProtocolType)12288;
            string url = null, sha = null;
            try
            {
                status?.Invoke("正在查询 EasyTier 最新版本…");
                var r = (HttpWebRequest)WebRequest.Create("https://api.github.com/repos/EasyTier/EasyTier/releases/latest");
                r.UserAgent = "CalradiaLink";
                r.Timeout = 15000;
                using (var resp = r.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream()))
                {
                    var d = Json.Deserialize<Dictionary<string, object>>(sr.ReadToEnd());
                    foreach (var a in (ArrayList)d["assets"])
                    {
                        var asset = (Dictionary<string, object>)a;
                        string name = asset["name"].ToString();
                        if (name.StartsWith("easytier-windows-x86_64", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                        {
                            url = asset["browser_download_url"].ToString();
                            if (asset.TryGetValue("digest", out var dg) && dg is string ds && ds.StartsWith("sha256:")) sha = ds.Substring(7);
                            break;
                        }
                    }
                }
            }
            catch (Exception ex) { Log.Warn("查询最新版本失败，改用内置的 v2.6.4 下载地址：" + ex.Message); }
            if (url == null) { url = FallbackZipUrl; sha = FallbackZipSha256; }
            if (!string.IsNullOrWhiteSpace(mirrorPrefix)) url = mirrorPrefix.Trim() + url;

            string tmp = Path.Combine(Path.GetTempPath(), "calradialink-easytier.zip");
            status?.Invoke("正在下载 " + url);
            Log.Info("下载 EasyTier：" + url);
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "CalradiaLink";
            req.Timeout = 30000;
            req.ReadWriteTimeout = 60000;
            using (var resp = req.GetResponse())
            using (var src = resp.GetResponseStream())
            using (var dst = File.Create(tmp))
            {
                long total = resp.ContentLength, done = 0;
                var buf = new byte[1 << 16];
                int n;
                while ((n = src.Read(buf, 0, buf.Length)) > 0) { dst.Write(buf, 0, n); done += n; progress?.Invoke(done, total); }
            }

            string got = Hashing.Sha256File(tmp);
            if (sha != null && !string.Equals(got, sha, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(tmp);
                throw new InvalidDataException("下载的文件校验不通过（可能被篡改或没下完），已删除");
            }
            Log.Info("下载完成，SHA256 " + got + (sha != null ? "（和官方发布页一致）" : "（官方没提供校验值）"));
            status?.Invoke("正在解压…");
            using (var zip = ZipFile.OpenRead(tmp))
            {
                var core = zip.Entries.FirstOrDefault(e => e.Name.Equals("easytier-core.exe", StringComparison.OrdinalIgnoreCase))
                           ?? throw new InvalidDataException("下载的压缩包里没有 easytier-core.exe");
                string prefix = core.FullName.Substring(0, core.FullName.Length - core.Name.Length);
                Directory.CreateDirectory(AppPaths.EasyTierDir);
                foreach (var e in zip.Entries)
                {
                    if (!e.FullName.StartsWith(prefix) || e.Name.Length == 0) continue;
                    string rel = e.FullName.Substring(prefix.Length);
                    string target = PathUtil.SafeCombine(AppPaths.EasyTierDir, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    e.ExtractToFile(target, true);
                }
            }
            File.Delete(tmp);
            Log.Info("EasyTier 已安装到 " + AppPaths.EasyTierDir);
        }

        static string Q(string s) => "\"" + (s ?? "").Replace("\"", "") + "\"";

        public static string SafeHostnameForTest(string nick) => SafeHostname(nick);
        static string SafeHostname(string nick)
        {
            string s = Regex.Replace(nick ?? "player", "[\"\\s]+", "-").Trim('-');
            return s.Length == 0 ? "player" : s;
        }

        static string StripAnsi(string s) => Regex.Replace(s ?? "", "\u001b\\[[0-9;]*[A-Za-z]", "");
    }
}
