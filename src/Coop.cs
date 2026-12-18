using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;

namespace CalradiaLink
{
    /// <summary>
    /// 接入 Bannerlord Coop 联机模组（https://github.com/Bannerlord-Coop-Team/BannerlordCoop）。
    /// 本地正式版可在取得分发许可后随包同步。创意工坊和夜间版仍由各人安装。
    /// </summary>
    public static class CoopSupport
    {
        public const string ModuleId = "Coop";
        public const string WorkshopId = "3770450698";
        public const string Repo = "Bannerlord-Coop-Team/BannerlordCoop";
        public const int DirectPort = 4200;
        public static readonly string[] RequiredOfficial = { "Native", "SandBoxCore", "Sandbox", "CustomBattle", "StoryMode" };
        static readonly string[] OptionalOfficial = { "BirthAndDeath", "NavalDLC" };
        static readonly string[] ForbiddenOfficial = { "FastMode" };

        public static string WorkshopSteamUrl => "steam://url/CommunityFilePage/" + WorkshopId;
        public static string WorkshopWebUrl => "https://steamcommunity.com/sharedfiles/filedetails/?id=" + WorkshopId;

        public static bool IsCoop(string id) => ModuleIndex.Eq(id, ModuleId);
        public static bool InOrder(IEnumerable<string> order) => order != null && order.Any(IsCoop);

        public static bool IsSelfInstall(ModuleInfo m) => m.IsWorkshop || ModuleIndex.Eq(m.Id, "CoopNightly");
        public static bool IsHostManaged(string id) => IsCoop(id) || ModuleIndex.Eq(id, "CoopNightly");

        // 仅打包客户端发布结构。存档、日志、本机设置和备份都不应出现在房主的清单里。
        public static bool ClientFile(string path)
        {
            switch (path.ToLowerInvariant())
            {
                case "submodule.xml":
                case "mod-config.default.json":
                case "managed-config-catalog.json":
                case "server instructions.md": return true;
            }
            var parts = path.Split('/');
            if (parts.Length < 2) return false;
            string ext = Path.GetExtension(path).ToLowerInvariant();
            switch (parts[0].ToLowerInvariant())
            {
                case "bin": return ext == ".dll" || ext == ".exe";
                case "gui":
                case "moduledata": return ext == ".xml";
                case "thirdpartynotices": return ext == ".txt" || ext == ".md";
                default: return false;
            }
        }

        public static List<ModuleInfo> Copies(ModuleIndex idx) => idx.FindAll(ModuleId);

        /// <summary>「只开 Coop」：必需的官方模块 + 房主原来勾了的可选官方模块（生育与衰老、战帆 DLC）+ Coop。</summary>
        public static List<string> PresetOrder(ModuleIndex idx, IEnumerable<string> current)
        {
            var cur = current?.ToList() ?? new List<string>();
            var ids = RequiredOfficial.Where(id => idx.Find(id) != null).ToList();
            ids.AddRange(OptionalOfficial.Where(id => idx.Find(id) != null && cur.Any(x => ModuleIndex.Eq(x, id))));
            ids.Add(ModuleId);
            return LoadOrder.Sort(ids, idx, ids, null);
        }

        /// <summary>加载顺序里有 Coop 时要注意的问题。</summary>
        public static List<string> Check(IEnumerable<string> order, ModuleIndex idx)
        {
            var w = new List<string>();
            var list = order?.ToList() ?? new List<string>();
            if (!InOrder(list)) return w;
            bool Has(string id) => list.Any(x => ModuleIndex.Eq(x, id));
            foreach (var id in RequiredOfficial) if (!Has(id)) w.Add($"Coop 需要官方模块 {id}，没勾上");
            foreach (var id in ForbiddenOfficial) if (Has(id)) w.Add($"Coop 不允许开 {id}（快速模式），所有人都要取消勾选");
            if (Has("CoopNightly")) w.Add("Coop 和 CoopNightly 不能同时开");
            var third = list.Where(id => { var m = idx.Find(id); return m != null && !m.Official && !IsCoop(m.Id); }).ToList();
            if (third.Count > 0)
                w.Add($"Coop 官方建议不开其他模组，现在还开着 {third.Count} 个（{string.Join("、", third)}）。改玩法的模组很可能让大家的游戏对不上");
            if (Copies(idx).Count > 1) w.Add("你本机有两份 Coop（本地一份、创意工坊一份），游戏可能加载错：删掉或取消订阅其中一份");
            return w;
        }

        // ---------------- 版本 ----------------
        public static bool SameVersion(string a, string b) => CompareVersion(a, b) == 0;

        /// <summary>比较 "v0.1.9" 这样的版本号；解析不了就按字符串比。</summary>
        public static int CompareVersion(string a, string b)
        {
            var va = ParseVersion(a);
            var vb = ParseVersion(b);
            if (va != null && vb != null) return va.CompareTo(vb);
            return string.Compare((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
        }

        static Version ParseVersion(string s)
        {
            var m = Regex.Match(s ?? "", @"(\d+)(?:\.(\d+))?(?:\.(\d+))?(?:\.(\d+))?");
            if (!m.Success) return null;
            int G(int i) => m.Groups[i].Success ? int.Parse(m.Groups[i].Value) : 0;
            return new Version(G(1), G(2), G(3), G(4));
        }

        // ---------------- 官方发布页 ----------------
        public class Release
        {
            public string Tag, ZipName, Url, MirrorUrl, Sha256;
            public long Bytes;
        }

        /// <summary>查 GitHub 上 Coop 的最新正式版（只读发布信息，不下载安装包）。</summary>
        public static Release QueryLatest()
        {
            var d = Web.GetJson<Dictionary<string, object>>($"https://api.github.com/repos/{Repo}/releases/latest");
            var r = new Release { Tag = d.TryGetValue("tag_name", out var t) ? t as string : null };
            string manifestUrl = null;
            foreach (var o in (ArrayList)d["assets"])
            {
                var a = (Dictionary<string, object>)o;
                string name = a["name"] as string ?? "";
                if (name.StartsWith("BannerlordCoop-v", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                    && name.IndexOf("Server", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    r.ZipName = name;
                    r.Url = a["browser_download_url"] as string;
                    r.Bytes = Convert.ToInt64(a["size"]);
                    if (a.TryGetValue("digest", out var dg) && dg is string ds && ds.StartsWith("sha256:")) r.Sha256 = ds.Substring(7);
                }
                else if (name.Equals("manifest.json", StringComparison.OrdinalIgnoreCase))
                    manifestUrl = a["browser_download_url"] as string;
            }
            // 官方 manifest.json 里还有一份校验值和 Coop 团队自己的下载镜像
            if (manifestUrl != null)
            {
                try
                {
                    var m = Web.GetJson<Dictionary<string, object>>(manifestUrl);
                    if (m.TryGetValue("client", out var c) && c is Dictionary<string, object> cd)
                    {
                        string sha = cd.TryGetValue("sha256", out var s) ? s as string : null;
                        if (r.Sha256 != null && sha != null && !string.Equals(sha, r.Sha256, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("官方发布页上两处校验值对不上，先别装，过会儿再试或改用创意工坊");
                        r.Sha256 = r.Sha256 ?? sha;
                        r.MirrorUrl = cd.TryGetValue("url", out var u) ? u as string : null;
                        if (r.Url == null && r.MirrorUrl != null)
                        {
                            r.Url = r.MirrorUrl;
                            r.MirrorUrl = null;
                            r.ZipName = cd.TryGetValue("name", out var n) ? n as string : "BannerlordCoop.zip";
                            if (cd.TryGetValue("bytes", out var b)) r.Bytes = Convert.ToInt64(b);
                        }
                    }
                }
                catch (WebException ex) { Log.Warn("读不到 Coop 的 manifest.json：" + ex.Message); }
            }
            if (r.Url == null || r.Tag == null) throw new InvalidDataException("官方发布页上没找到 Coop 的安装包");
            return r;
        }

        /// <summary>从官方发布页下载最新版 Coop（校验 SHA256）并装进 Modules。返回结果说明。</summary>
        public static string DownloadAndInstall(GameInfo g, ModuleIndex idx, string mirrorPrefix, Action<string> status, Action<long, long> progress)
        {
            if (GameLauncher.IsRunning(g)) throw new InvalidOperationException("骑砍2或它的官方启动器正在运行，先关掉再装 Coop");
            status?.Invoke("正在查询 Coop 最新版本…");
            var rel = QueryLatest();
            var local = Copies(idx).FirstOrDefault(x => !x.IsWorkshop);
            if (local != null && SameVersion(local.Version, rel.Tag)) return $"你本机的 Coop 已经是最新版 {local.Version}";
            if (rel.Sha256 == null) throw new InvalidDataException("官方发布页没给校验值，为安全起见不自动安装，请改用创意工坊订阅");

            Directory.CreateDirectory(g.StagingRoot);
            string zip = Path.Combine(g.StagingRoot, PathUtil.SafeName(rel.ZipName));
            bool ok = File.Exists(zip) && string.Equals(Hashing.Sha256File(zip), rel.Sha256, StringComparison.OrdinalIgnoreCase);
            if (!ok)
            {
                var urls = new List<string>();
                if (!string.IsNullOrWhiteSpace(mirrorPrefix)) urls.Add(mirrorPrefix.Trim() + rel.Url);
                urls.Add(rel.Url);
                if (rel.MirrorUrl != null) urls.Add(rel.MirrorUrl);
                string lastErr = null;
                foreach (var u in urls)
                {
                    try
                    {
                        status?.Invoke($"正在下载 Coop {rel.Tag}（{Fmt.Size(rel.Bytes)}）…");
                        Log.Info("下载 Coop：" + u);
                        Web.DownloadFile(u, zip, progress);
                        if (string.Equals(Hashing.Sha256File(zip), rel.Sha256, StringComparison.OrdinalIgnoreCase)) { ok = true; break; }
                        lastErr = "下载的文件校验不通过";
                        File.Delete(zip);
                    }
                    catch (Exception ex) when (ex is WebException || ex is IOException)
                    {
                        lastErr = ex.Message;
                        Log.Warn($"从 {u} 下载失败：{ex.Message}");
                    }
                }
                if (!ok) throw new InvalidOperationException($"Coop 下载失败（{lastErr}）。可以过会儿再试，或改用创意工坊订阅。");
            }
            Log.Info($"Coop {rel.Tag} 下载完成，SHA256 {rel.Sha256}（和官方发布页一致）");
            string ver = InstallZip(g, idx, zip, status);
            File.Delete(zip);
            PathUtil.DeleteEmptyDirs(g.StagingRoot);
            string msg = $"Coop {ver} 已装好";
            if (Copies(ModuleScanner.Scan(g)).Any(x => x.IsWorkshop))
                msg += "。你在创意工坊也订阅了 Coop，会有两份：建议在 Steam 里取消订阅，只留一份";
            return msg;
        }

        /// <summary>把官方安装包（里面是 Coop/ 文件夹）装进 Modules；原来的先备份。返回装好的版本。</summary>
        public static string InstallZip(GameInfo g, ModuleIndex idx, string zipPath, Action<string> status)
        {
            if (GameLauncher.IsRunning(g)) throw new InvalidOperationException("骑砍2或它的官方启动器正在运行，先关掉再装 Coop");
            string stage = Path.Combine(g.StagingRoot, "coop-extract");
            PathUtil.TryDeleteDir(stage);
            Directory.CreateDirectory(stage);
            status?.Invoke("正在解压 Coop…");
            using (var z = ZipFile.OpenRead(zipPath))
            {
                var sub = z.Entries.Where(e => e.Name.Equals("SubModule.xml", StringComparison.OrdinalIgnoreCase))
                              .OrderBy(e => e.FullName.Length).FirstOrDefault()
                          ?? throw new InvalidDataException("安装包里没有 SubModule.xml");
                string prefix = sub.FullName.Substring(0, sub.FullName.Length - sub.Name.Length);
                foreach (var e in z.Entries)
                {
                    if (!e.FullName.StartsWith(prefix, StringComparison.Ordinal) || e.Name.Length == 0) continue;
                    string target = PathUtil.SafeCombine(stage, e.FullName.Substring(prefix.Length));
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    e.ExtractToFile(target, true);
                }
            }
            var info = ModuleScanner.TryRead(stage, "local", null);
            if (info == null || !IsCoop(info.Id))
            {
                PathUtil.TryDeleteDir(stage);
                throw new InvalidDataException($"安装包里的模块不是 Coop（Id 是 {info?.Id ?? "空"}），没有安装");
            }
            string dest = Copies(idx).FirstOrDefault(x => !x.IsWorkshop)?.Dir ?? Path.Combine(g.ModulesDir, ModuleId);
            if (Directory.Exists(dest))
            {
                string backup = Path.Combine(g.BackupRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss-fffffff"), Path.GetFileName(dest) + "_原文件夹");
                Directory.CreateDirectory(Path.GetDirectoryName(backup));
                Directory.Move(dest, backup);
                Log.Info("原来的 Coop 已备份到 " + backup);
            }
            PathUtil.MoveDirAnyVolume(stage, dest);
            int n = GameLauncher.UnblockDlls(dest);
            Log.Info($"Coop {info.Version} 已装到 {dest}" + (n > 0 ? $"，解除了 {n} 个 DLL 的锁定" : ""));
            return info.Version;
        }

        /// <summary>Coop 自己的界面是英文（大多写死在它的程序里，许可证也不允许改），这里给一份中英对照。</summary>
        public const string Glossary = "【主菜单 / 开房】\r\n  Host Co-op Sandbox\r\n      → 开房（只能选「沙盒」存档，战役存档不显示）\r\n  Join Co-op Sandbox\r\n      → 加入别人的房间\r\n  Public / Friends Only / None\r\n      → 所有人可见 / 只有 Steam 好友可见 / 不公开（只能 Steam 邀请或直连）\r\n  Server Password / Password\r\n      → 房间密码（区分大小写）\r\n  Host\r\n      → 开房\r\n  Hosting Coop Server\r\n      → 正在开服务器（会多出一个低分辨率的服务器窗口，玩的时候别关）\r\n  Waiting for the server to load the campaign save...\r\n      → 等服务器加载存档\r\n  Stop Waiting\r\n      → 不等了（取消开房）\r\n  A hosted co-op server is still running\r\n      → 之前开的服务器还开着：先关掉那个服务器窗口\r\n  The standalone server remains open until you close it.\r\n      → 服务器窗口要你自己关\r\n  Only the host can pause or change the game speed on this server.\r\n      → 只有房主能暂停、调时间速度\r\n\r\n【加入】\r\n  Steam Lobbies\r\n      → Steam 大厅（房间列表）\r\n  Direct / Direct Connection / Server Address\r\n      → 直连 / 服务器地址（只填地址，不用填端口）\r\n  Compatible / Incompatible (i)\r\n      → 版本一致 / 版本不一致（鼠标放上去能看双方版本）\r\n  This server requires a password.\r\n      → 这个房间要密码\r\n  Connecting to Coop Server / Contacting the server...\r\n      → 正在连接服务器\r\n  Contacting the host through Steam...\r\n      → 正在通过 Steam 联系房主\r\n  Joining Coop Campaign\r\n      → 正在加入联机战役\r\n  Sending your character to the host...\r\n      → 正在把你新建的角色发给房主\r\n  Waiting for host save data... / Loading host save data...\r\n      → 正在接收 / 加载房主的存档\r\n  Catching up to the host...\r\n      → 正在追上房主的进度\r\n  Registering player control...\r\n      → 正在登记你的角色\r\n\r\n【报错】\r\n  The server password is incorrect.\r\n      → 密码错了（密码留空也会报这个）\r\n  Incompatible co-op mod build ... Update the co-op mod on both sides.\r\n      → 双方 Coop 版本不一样：都点「获取 / 更新 Coop…」\r\n  Wrong game version detected\r\n      → 双方游戏版本不一样\r\n  Timed out waiting for the server to validate the connection.\r\n      → 等服务器验证超时，多半是 Coop 版本不一样\r\n  Could not reach the co-op host through Steam...\r\n      → 通过 Steam 连不上房主：确认房主的服务器窗口还开着\r\n  Connection rejected by server\r\n      → 被服务器拒绝（版本、模组或密码不对）\r\n  DLC is not supported. Please disable the following module(s)\r\n      → 把它列出的模块关掉\r\n  ...the module ... is required / Wrong version of module / Server does not support module\r\n      → 双方模组不一致：都在助手里点「Coop 联机」\r\n  You have been Disconnected\r\n      → 你掉线了\r\n  Rejoin the campaign to continue.\r\n      → 重新加入就能接着玩\r\n  Players cannot join this server. Close it, free the port and start it\r\n      → 端口被占用：关掉服务器窗口，重新开房\r\n\r\n【游戏里】\r\n  Offline\r\n      → 离线（这个玩家现在不在线）";

        /// <summary>进游戏后怎么用 Coop 开房、加入。</summary>
        public static string GuideText(string connMode)
        {
            string direct = connMode == Settings.ModeEasyTier
                ? $"找不到就点「Direct」，地址填 {EasyTier.HostIp}（内置组网，不用映射端口）"
                : connMode == Settings.ModeSteam
                    ? "Steam 大厅找不到时，可以让房主在游戏里发 Steam 邀请"
                    : $"找不到就点「Direct」填房主的 IP（房主要在路由器上映射 UDP {DirectPort}）";
            return "Coop 进游戏后：\r\n" +
                   "  房主：主菜单选「沙盒」新建角色（别选「战役」：战役存档不会出现在开房列表里）→ 进大地图后存档 → 回主菜单点「Host Co-op Sandbox」→ 选这个存档 → Steam Lobbies 选「Friends Only」→ 可设密码 → Host。服务器会开一个单独窗口，大家玩完再关。\r\n" +
                   $"  成员：主菜单「Join Co-op Sandbox」→ 在「Steam Lobbies」里找房主；{direct}。\r\n" +
                   "  存档旁边同名的 .json 记录了每个人的角色，备份或拷存档时要和 .sav 一起拷。";
        }
    }

    /// <summary>简单的网页请求：查 JSON、下载文件（用系统代理）。</summary>
    public static class Web
    {
        static Web()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12 | (SecurityProtocolType)12288;
        }

        static HttpWebRequest Make(string url, int timeoutMs)
        {
            var r = (HttpWebRequest)WebRequest.Create(url);
            r.UserAgent = "CalradiaLink/" + AppInfo.Version;
            r.Timeout = timeoutMs;
            r.ReadWriteTimeout = 60000;
            r.AllowAutoRedirect = true;
            return r;
        }

        public static T GetJson<T>(string url)
        {
            var r = Make(url, 20000);
            r.Accept = "application/json";
            using (var resp = r.GetResponse())
            using (var sr = new StreamReader(resp.GetResponseStream()))
                return Json.Deserialize<T>(sr.ReadToEnd());
        }

        public static void DownloadFile(string url, string dest, Action<long, long> progress)
        {
            string part = dest + ".part";
            using (var resp = Make(url, 30000).GetResponse())
            using (var src = resp.GetResponseStream())
            using (var dst = File.Create(part))
            {
                long total = resp.ContentLength, done = 0;
                var buf = new byte[1 << 16];
                int n;
                while ((n = src.Read(buf, 0, buf.Length)) > 0) { dst.Write(buf, 0, n); done += n; progress?.Invoke(done, total); }
            }
            if (File.Exists(dest)) File.Delete(dest);
            File.Move(part, dest);
        }
    }
}
