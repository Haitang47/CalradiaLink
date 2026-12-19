using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Windows.Forms;
using static CalradiaLink.UiMetrics;

namespace CalradiaLink
{
    public enum CheckLevel { Ok, Info, Warn, Fail }

    public class CheckItem
    {
        public CheckLevel Level;
        public string Title;
        public string Detail;
        public string Fix;
        /// <summary>界面上「帮我修」按钮（没有就是 null）。</summary>
        public string ActionText;
        public Action Action;

        public CheckItem(CheckLevel level, string title, string detail, string fix = null)
        {
            Level = level; Title = title; Detail = detail; Fix = fix;
        }

        public string Mark => Level == CheckLevel.Ok ? "✓" : Level == CheckLevel.Fail ? "✗" : Level == CheckLevel.Warn ? "!" : "i";
        public override string ToString() => $"[{Mark}] {Title}：{Detail}" + (string.IsNullOrEmpty(Fix) ? "" : $"（{Fix}）");
    }

    /// <summary>体检时收集到的情况（界面线程和后台各填一部分），Evaluate 只看这些，方便测试。</summary>
    public class CheckupInput
    {
        public bool IsHost;
        public string Mode;
        public string GameVersion;
        public int CoopCopies;
        public string CoopVersion;
        public string PackCoopVersion;        // 整合包（房主发布的）里的 Coop 版本
        public bool PackHasCoop;
        public bool PlaySingle;
        public bool Connected;
        public bool EtInstalled, EtRunning, IsAdmin;
        public string MyIp;
        public Dictionary<string, (bool direct, int lat)> Routes;   // null = 没查到
        // 成员
        public HostInfo Host;
        public int HelperLatencyMs = -1;
        public string HelperError;
        public string DirectAddress;
        public int CoopPortMs = -1;
        public string CoopPortError;
        public bool CoopPortTested;
        public SyncPlan Plan;
        // 房主
        public CoopServerState LocalServer;
        public List<MemberInfo> Members;
        public List<string> FirewallBlocks;   // 阻止骑砍2的入站规则名（null = 没查）
        public bool FirewallAllowed;
        public string AppVersion = AppInfo.Version;
        public SaveBackupPoint LastBackup;
        public bool AutoBackup = true;
    }

    public static class Checkup
    {
        public static List<CheckItem> Evaluate(CheckupInput i)
        {
            var r = new List<CheckItem>();

            // ---- 游戏和 Coop ----
            if (i.GameVersion == null)
            {
                r.Add(new CheckItem(CheckLevel.Fail, "游戏", "没找到骑砍2", "点右上角「更改游戏目录…」选骑砍2的安装文件夹"));
                return r;
            }
            r.Add(new CheckItem(CheckLevel.Ok, "游戏", "骑砍2 " + i.GameVersion));

            if (i.CoopCopies == 0)
                r.Add(new CheckItem(CheckLevel.Fail, "Coop", "还没装 Coop", "「启动游戏」页点「Coop 联机」，或「整合包」页点「获取 / 更新 Coop…」"));
            else if (i.CoopCopies > 1)
                r.Add(new CheckItem(CheckLevel.Warn, "Coop", $"装了 {i.CoopCopies} 份 Coop（本地 + 创意工坊？）", "只留一份：取消创意工坊订阅，或删掉 Modules 里的那份"));
            else if (!i.IsHost && i.PackHasCoop && !string.IsNullOrEmpty(i.PackCoopVersion) && !CoopSupport.SameVersion(i.CoopVersion, i.PackCoopVersion))
                r.Add(new CheckItem(CheckLevel.Fail, "Coop", $"版本和房主不一样：你是 {i.CoopVersion}，房主是 {i.PackCoopVersion}", "「整合包」页点「获取 / 更新 Coop…」；游戏里会报 Incompatible"));
            else
                r.Add(new CheckItem(CheckLevel.Ok, "Coop", "已安装 " + (i.CoopVersion ?? "") + (i.IsHost || !i.PackHasCoop ? "" : "，和房主一样")));

            if (i.CoopCopies > 0)
                r.Add(i.PlaySingle
                    ? new CheckItem(CheckLevel.Fail, "模组模式", "现在是「单机模组」，这样进不了 Coop", "「启动游戏」页切到「Coop 联机」")
                    : new CheckItem(CheckLevel.Ok, "模组模式", "Coop 联机"));

            // ---- 房间和组网 ----
            if (!i.Connected)
            {
                r.Add(new CheckItem(CheckLevel.Fail, "房间", "还没连接", "「联机」页填好房间名、密码，点「连接」"));
            }
            else if (i.IsHost)
            {
                int n = i.Members?.Count(m => !m.IsHost) ?? 0;
                r.Add(new CheckItem(n > 0 ? CheckLevel.Ok : CheckLevel.Info, "房间", n > 0 ? $"房间开着，{n} 个成员在线" : "房间开着，还没有成员连上来"));
            }

            if (i.Mode == Settings.ModeEasyTier) EvaluateEasyTier(i, r);
            else if (i.Mode == Settings.ModeSteam)
                r.Add(new CheckItem(CheckLevel.Info, "联机方式", "Steam P2P：助手之间走 Steam 网络。游戏里用「Steam Lobbies」找房间"));
            else
                r.Add(new CheckItem(CheckLevel.Info, "联机方式", "自己填地址：网络由你们自己的 VPN / 公网 IP 负责"));

            if (i.IsHost) EvaluateHost(i, r);
            else EvaluateMember(i, r);
            return r;
        }

        static void EvaluateEasyTier(CheckupInput i, List<CheckItem> r)
        {
            if (!i.EtInstalled) { r.Add(new CheckItem(CheckLevel.Fail, "内置组网", "组网组件没下载", "「联机」页点「下载组网组件」")); return; }
            if (!i.IsAdmin) { r.Add(new CheckItem(CheckLevel.Fail, "内置组网", "助手没用管理员权限打开，组网开不起来", "关掉助手，右键 CalradiaLink.exe →「以管理员身份运行」")); return; }
            if (!i.EtRunning) { if (i.Connected) r.Add(new CheckItem(CheckLevel.Fail, "内置组网", "组网没在运行", "点「断开」再点「连接」")); return; }
            r.Add(new CheckItem(CheckLevel.Ok, "内置组网", "在运行，你的虚拟地址 " + (i.MyIp ?? "?")));
            if (i.IsHost && i.MyIp != EasyTier.HostIp)
                r.Add(new CheckItem(CheckLevel.Fail, "房主地址", $"房主应该是 {EasyTier.HostIp}，现在是 {i.MyIp}", "点「断开」再点「连接」"));
            if (i.IsHost || i.Routes == null) return;
            if (!i.Routes.TryGetValue(EasyTier.HostIp, out var h))
            {
                r.Add(new CheckItem(CheckLevel.Fail, "到房主的线路", "组网里找不到房主", "房主开着助手并点了「连接」吗？房间名、密码要和房主一字不差"));
                return;
            }
            string lat = h.lat >= 0 ? $"，延迟 {h.lat} ms" : "";
            if (h.direct)
                r.Add(new CheckItem(h.lat > 200 ? CheckLevel.Warn : CheckLevel.Ok, "到房主的线路", "直连" + lat, h.lat > 200 ? "延迟偏高，打仗可能会卡" : null));
            else
                r.Add(new CheckItem(h.lat > 200 || h.lat < 0 ? CheckLevel.Warn : CheckLevel.Info, "到房主的线路", "走中继（打洞没成功）" + lat,
                    "能玩；卡的话两边都点一次「断开」→「连接」重新打洞，或者游戏里改用「Steam Lobbies」进"));
        }

        static void EvaluateMember(CheckupInput i, List<CheckItem> r)
        {
            if (!i.Connected) return;
            if (i.HelperError != null)
                r.Add(new CheckItem(CheckLevel.Fail, "连房主的助手", i.HelperError, "房主的助手开着吗？房间密码对吗？"));
            else if (i.HelperLatencyMs >= 0)
                r.Add(new CheckItem(CheckLevel.Ok, "连房主的助手", $"通了，来回 {i.HelperLatencyMs} ms"));

            var h = i.Host;
            if (h == null) return;
            if (!string.IsNullOrEmpty(h.GameVersion) && !string.Equals(h.GameVersion, i.GameVersion, StringComparison.OrdinalIgnoreCase))
                r.Add(new CheckItem(CheckLevel.Fail, "游戏版本", $"你是 {i.GameVersion}，房主是 {h.GameVersion}", "Steam 里右键骑砍2 → 属性 → 测试版，切到和房主一样的版本"));
            if (!string.IsNullOrEmpty(h.AppVersion) && h.AppVersion != i.AppVersion)
                r.Add(new CheckItem(CheckLevel.Info, "助手版本", $"你是 v{i.AppVersion}，房主是 v{h.AppVersion}", Updater.IsNewer(h.AppVersion) ? "顶上会提示「从房主那里更新」" : null));

            var p = i.Plan;
            if (p == null)
                r.Add(new CheckItem(CheckLevel.Warn, "模组", "还没拿到房主的整合包", "等一下，或者去「整合包」页看看"));
            else if (p.Ready)
                r.Add(new CheckItem(CheckLevel.Ok, "模组", "和房主的整合包一致"));
            else
            {
                var parts = new List<string>();
                if (p.NeedCount > 0) parts.Add($"{p.NeedCount} 个要同步（{Fmt.Size(p.TotalBytes)}）");
                if (p.SelfNeeded.Count > 0) parts.Add($"{p.SelfNeeded.Count} 个要自己装（{string.Join("、", p.SelfNeeded.Take(3).Select(m => m.Mod.Name))}）");
                r.Add(new CheckItem(CheckLevel.Fail, "模组", "和房主不一致：" + string.Join("，", parts), "顶上点「一键同步」，或者去「整合包」页"));
            }

            if (h.CoopDirectOnly)
            {
                r.Add(new CheckItem(CheckLevel.Warn, "房主的 Coop 服务器", "仅限直连，Steam 大厅不可用", "用可达的房主地址直接连接，或等房主重新开服。"));
                return;
            }
            if (!h.CoopOpen)
            {
                r.Add(new CheckItem(CheckLevel.Info, "房主的 Coop 服务器", "还没开", "等房主在游戏里点「Host Co-op Sandbox」开服"));
                return;
            }
            if (!h.CoopReady)
            {
                r.Add(new CheckItem(CheckLevel.Info, "房主的 Coop 服务器", "正在加载存档（" + h.CoopSave + "）", "等它变成「开好了」"));
                return;
            }
            r.Add(new CheckItem(CheckLevel.Ok, "房主的 Coop 服务器", "开好了（存档 " + h.CoopSave + "）"));

            if (i.Mode == Settings.ModeSteam)
                r.Add(new CheckItem(CheckLevel.Info, "Coop 端口", "用 Steam 大厅进，不用直连，这项不用查"));
            else if (!i.CoopPortTested)
                r.Add(new CheckItem(CheckLevel.Info, "Coop 端口", "没有直连地址，跳过"));
            else if (i.CoopPortMs >= 0)
                r.Add(new CheckItem(CheckLevel.Ok, "Coop 端口", $"能连上 {i.DirectAddress}:{CoopSupport.DirectPort}（{i.CoopPortMs} ms），游戏里「Direct」填 {i.DirectAddress} 就能进"));
            else
                r.Add(new CheckItem(CheckLevel.Fail, "Coop 端口", $"连不上 {i.DirectAddress}:{CoopSupport.DirectPort}：{i.CoopPortError}",
                    "多半是房主电脑的防火墙挡了。让房主在助手里也做一次「联机体检」；暂时可以改用「Steam Lobbies」进"));
        }

        static void EvaluateHost(CheckupInput i, List<CheckItem> r)
        {
            if (i.FirewallBlocks != null && i.FirewallBlocks.Count > 0)
            {
                var item = new CheckItem(CheckLevel.Fail, "防火墙", $"有 {i.FirewallBlocks.Count} 条规则在「阻止」骑砍2 接收连接（多半是第一次开服时 Windows 弹窗点了取消）",
                    i.IsAdmin ? "点右边「帮我修」，把这几条阻止规则停用" : "用管理员身份打开助手，再来这里点「帮我修」");
                r.Add(item);
            }
            else if (i.FirewallBlocks != null)
                r.Add(new CheckItem(i.FirewallAllowed || !i.IsAdmin ? CheckLevel.Ok : CheckLevel.Info, "防火墙",
                    i.FirewallAllowed ? "已放行骑砍2，没有阻止规则" : "没有阻止骑砍2的规则",
                    i.FirewallAllowed ? null : "点「连接」时助手会自动放行"));

            var s = i.LocalServer;
            if (s == null)
                r.Add(new CheckItem(CheckLevel.Info, "Coop 服务器", "还没开", "进游戏 → 主菜单「Host Co-op Sandbox」→ 选存档"));
            else if (s.InProcess)
                r.Add(new CheckItem(CheckLevel.Warn, "Coop 服务器", "原窗口正在开服，Steam 大厅不可用", "保留服务器窗口，回联机房间重开客户端。朋友需要用可达的房主地址直连。"));
            else if (!s.Ready)
                r.Add(new CheckItem(CheckLevel.Info, "Coop 服务器", $"正在加载存档 {s.Save}", "服务器窗口加载完就好"));
            else if (i.CoopPortTested && i.CoopPortMs < 0)
                r.Add(new CheckItem(CheckLevel.Fail, "Coop 服务器", $"开着（存档 {s.Save}），但本机连自己的 UDP {CoopSupport.DirectPort} 都没回应：{i.CoopPortError}", "关掉服务器窗口重新 Host 一次"));
            else
                r.Add(new CheckItem(CheckLevel.Ok, "Coop 服务器", $"开好了（存档 {s.Save}，UDP {CoopSupport.DirectPort} 有回应）"));

            if (i.Mode == Settings.ModeEasyTier && i.Members != null && i.Routes != null)
            {
                foreach (var m in i.Members.Where(m => !m.IsHost))
                {
                    if (m.Ip == null || !i.Routes.TryGetValue(m.Ip, out var rt)) continue;
                    string lat = rt.lat >= 0 ? $"，延迟 {rt.lat} ms" : "";
                    bool bad = !rt.direct && (rt.lat > 200 || rt.lat < 0) || rt.lat > 250;
                    r.Add(new CheckItem(bad ? CheckLevel.Warn : CheckLevel.Ok, "到 " + m.Nick, (rt.direct ? "直连" : "走中继") + lat,
                        bad ? "让他在助手里做一次「联机体检」；卡的话可以改用「Steam Lobbies」进" : null));
                }
            }

            if (!i.AutoBackup)
                r.Add(new CheckItem(CheckLevel.Warn, "存档备份", "自动备份关着", "「Coop 房间」卡片里点「存档备份」打开"));
            else if (i.LastBackup != null)
                r.Add(new CheckItem(CheckLevel.Ok, "存档备份", $"自动备份开着，最近一份：{i.LastBackup.Save}（{i.LastBackup.Time:MM-dd HH:mm}）"));
            else
                r.Add(new CheckItem(CheckLevel.Info, "存档备份", "自动备份开着，开 Coop 服务器时会自动备份"));
        }

        public static string Summary(List<CheckItem> items)
        {
            int fail = items.Count(x => x.Level == CheckLevel.Fail), warn = items.Count(x => x.Level == CheckLevel.Warn);
            if (fail > 0) return $"发现 {fail} 个问题" + (warn > 0 ? $"，{warn} 个要注意" : "") + "，照着「怎么办」处理";
            if (warn > 0) return $"能玩，有 {warn} 个要注意的地方";
            return "一切正常";
        }

        public static string Report(List<CheckItem> items, string who) =>
            $"卡拉迪亚联机助手 v{AppInfo.Version} 联机体检（{who}，{DateTime.Now:yyyy-MM-dd HH:mm}）\r\n" + Summary(items) + "\r\n"
            + string.Join("\r\n", items.Select(x => x.ToString()));
    }

    /// <summary>
    /// 看 Coop 服务器的 UDP 端口能不能连上。Coop 用 LiteNetLib 1.x：发一个协议号不对的连接请求，
    /// 服务器会立刻回一个「协议不对」（InvalidProtocol），不会真的建立连接，也不影响正在玩的人。
    /// </summary>
    public static class CoopPortProbe
    {
        const byte ConnectRequest = 5, InvalidProtocol = 15;

        /// <summary>返回往返毫秒数；连不上返回 -1，原因放在 error。</summary>
        public static int Probe(string host, int port, int timeoutMs, out string error)
        {
            error = null;
            IPAddress ip;
            try
            {
                if (!IPAddress.TryParse(host, out ip))
                    ip = Dns.GetHostAddresses(host).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                         ?? throw new SocketException((int)SocketError.HostNotFound);
            }
            catch (Exception ex) { error = "地址解析不了（" + ex.Message + "）"; return -1; }

            for (int attempt = 0; attempt < 3; attempt++)
            {
                using (var u = NoInherit.Mark(new UdpClient(ip.AddressFamily)))
                {
                    try
                    {
                        u.Client.ReceiveTimeout = timeoutMs / 3;
                        u.Connect(ip, port);
                        var pkt = new byte[64];
                        pkt[0] = ConnectRequest;           // 后面的协议号是 0，LiteNetLib 的是 13
                        var sw = Stopwatch.StartNew();
                        u.Send(pkt, pkt.Length);
                        while (sw.ElapsedMilliseconds < timeoutMs / 3)
                        {
                            var ep = new IPEndPoint(IPAddress.Any, 0);
                            var resp = u.Receive(ref ep);
                            if (resp.Length >= 1 && (resp[0] & 0x1F) == InvalidProtocol) return (int)sw.ElapsedMilliseconds;
                        }
                        error = "有回应但不像 Coop 服务器";
                    }
                    catch (SocketException se) when (se.SocketErrorCode == SocketError.ConnectionReset)
                    {
                        error = "这个端口没有程序在听（服务器没开，或者开在别的端口）";
                        return -1;
                    }
                    catch (SocketException se) when (se.SocketErrorCode == SocketError.TimedOut)
                    {
                        error = "没有回应（被防火墙挡了，或者网络不通）";
                    }
                    catch (Exception ex) { error = ex.Message; }
                }
            }
            return -1;
        }
    }

    /// <summary>读 Windows 防火墙里和骑砍2 有关的入站规则（读不需要管理员，停用需要）。</summary>
    public static class FirewallRules
    {
        const int DirIn = 1, ActionBlock = 0, ActionAllow = 1;

        static IEnumerable<object> Rules()
        {
            var t = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
            if (t == null) yield break;
            object policy = Activator.CreateInstance(t);
            object rules = t.InvokeMember("Rules", BindingFlags.GetProperty, null, policy, null);
            foreach (object r in (IEnumerable)rules) yield return r;
        }

        static object Get(object o, string name) => o.GetType().InvokeMember(name, BindingFlags.GetProperty, null, o, null);

        static bool Matches(object rule, string program)
        {
            try
            {
                if (Convert.ToInt32(Get(rule, "Direction")) != DirIn || !Convert.ToBoolean(Get(rule, "Enabled"))) return false;
                string app = Get(rule, "ApplicationName") as string;
                return !string.IsNullOrEmpty(app) && string.Equals(Path.GetFullPath(Environment.ExpandEnvironmentVariables(app)), Path.GetFullPath(program), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>(阻止规则的名字, 有没有放行规则)。读不了返回 null。</summary>
        public static (List<string> blocks, bool allowed)? Inspect(string program)
        {
            try
            {
                var blocks = new List<string>();
                bool allowed = false;
                foreach (var r in Rules())
                {
                    if (!Matches(r, program)) continue;
                    int action = Convert.ToInt32(Get(r, "Action"));
                    if (action == ActionBlock) blocks.Add(Get(r, "Name") as string ?? "?");
                    else if (action == ActionAllow) allowed = true;
                }
                return (blocks, allowed);
            }
            catch (Exception ex) { Log.Warn("读不了防火墙规则：" + ex.Message); return null; }
        }

        /// <summary>停用阻止这个程序的入站规则（需要管理员）。返回停用了几条。</summary>
        public static int DisableBlocks(string program)
        {
            int n = 0;
            foreach (var r in Rules().ToList())
            {
                if (!Matches(r, program) || Convert.ToInt32(Get(r, "Action")) != ActionBlock) continue;
                r.GetType().InvokeMember("Enabled", BindingFlags.SetProperty, null, r, new object[] { false });
                Log.Info("已停用防火墙阻止规则：" + Get(r, "Name"));
                n++;
            }
            return n;
        }
    }

    /// <summary>体检结果窗口：每项一行，红叉的写清楚怎么办。</summary>
    public class CheckupForm : Form
    {
        readonly Func<List<CheckItem>> run;
        readonly string who;
        readonly Panel list;
        readonly Label summary;
        readonly UiButton btnAgain, btnCopy;
        List<CheckItem> items = new List<CheckItem>();

        public CheckupForm(string who, Func<List<CheckItem>> run)
        {
            this.run = run;
            this.who = who;
            Text = "联机体检";
            AutoScaleMode = AutoScaleMode.None;
            Font = Theme.Body;
            BackColor = Theme.Page;
            Size = FitWindow(760, 640);
            MinimumSize = FitWindow(600, 420);
            StartPosition = FormStartPosition.CenterParent;
            Icon = Theme.AppIcon;

            summary = new Label { Dock = DockStyle.Top, Height = Px(44), Font = Theme.Title, Padding = Gap(16, 12, 16, 0), Text = "正在检查…", UseMnemonic = false };
            list = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = Gap(16, 4, 16, 8) };
            btnAgain = new UiButton { Text = "重新检查", Kind = ButtonKind.Primary, AutoSize = true, Margin = Gap(0, 0, 8, 0) };
            btnCopy = new UiButton { Text = "复制结果（发给朋友看）", AutoSize = true, Margin = Gap(0, 0, 8, 0) };
            var close = new UiButton { Text = "关闭", AutoSize = true };
            btnAgain.Click += (s, e) => Start();
            btnCopy.Click += (s, e) => { try { Clipboard.SetText(Checkup.Report(items, who)); btnCopy.Text = "已复制"; } catch { } };
            close.Click += (s, e) => Close();
            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = Gap(16, 10, 16, 8), BackColor = Theme.Surface };
            bottom.Controls.AddRange(new Control[] { btnAgain, btnCopy, close });
            Controls.Add(list);
            Controls.Add(bottom);
            Controls.Add(summary);
            list.Resize += (s, e) => LayoutRows();
            Shown += (s, e) => Start();
        }

        internal List<CheckItem> Items => items;
        internal string SummaryText => summary.Text;
        internal event Action Finished;

        void Start()
        {
            btnAgain.Enabled = false;
            btnCopy.Text = "复制结果（发给朋友看）";
            summary.Text = "正在检查…（要几秒钟）";
            summary.ForeColor = Theme.TextMuted;
            System.Threading.Tasks.Task.Run(() =>
            {
                List<CheckItem> res;
                try { res = run(); }
                catch (Exception ex) { res = new List<CheckItem> { new CheckItem(CheckLevel.Fail, "体检", "出错了：" + ex.Message) }; }
                try { BeginInvoke((Action)(() => Show(res))); } catch { }
            });
        }

        internal void Show(List<CheckItem> res)
        {
            items = res;
            summary.Text = Checkup.Summary(res);
            summary.ForeColor = res.Any(x => x.Level == CheckLevel.Fail) ? Theme.Danger : res.Any(x => x.Level == CheckLevel.Warn) ? Theme.Warning : Theme.Success;
            list.SuspendLayout();
            foreach (Control c in list.Controls.Cast<Control>().ToList()) c.Dispose();
            list.Controls.Clear();
            foreach (var it in res) list.Controls.Add(Row(it));
            list.ResumeLayout();
            LayoutRows();
            btnAgain.Enabled = true;
            Log.Info("联机体检：" + summary.Text + "\r\n" + string.Join("\r\n", res.Select(x => "    " + x)));
            Finished?.Invoke();
        }

        Control Row(CheckItem it)
        {
            Color c = it.Level == CheckLevel.Ok ? Theme.Success : it.Level == CheckLevel.Fail ? Theme.Danger : it.Level == CheckLevel.Warn ? Theme.Warning : Theme.Accent;
            var row = new Panel { BackColor = Theme.Surface, Margin = new Padding(0), Tag = it };
            var mark = new Label { Text = it.Mark, ForeColor = Color.White, BackColor = c, TextAlign = ContentAlignment.MiddleCenter, Font = Theme.Bold, Size = ScaledSize(22, 22), Location = ScaledPoint(12, 12) };
            var title = new Label { Text = it.Title, Font = Theme.Bold, AutoSize = true, Location = ScaledPoint(46, 13), UseMnemonic = false };
            var detail = new Label { Text = it.Detail, AutoSize = true, Location = ScaledPoint(170, 13), UseMnemonic = false };
            var fix = new Label { Text = string.IsNullOrEmpty(it.Fix) ? "" : "怎么办：" + it.Fix, AutoSize = true, ForeColor = Theme.TextMuted, Location = ScaledPoint(170, 36), UseMnemonic = false, Visible = !string.IsNullOrEmpty(it.Fix) };
            row.Controls.AddRange(new Control[] { mark, title, detail, fix });
            if (it.Action != null)
            {
                var b = new UiButton { Text = it.ActionText ?? "帮我修", Kind = ButtonKind.Primary, AutoSize = true };
                b.Click += (s, e) => { try { it.Action(); } catch (Exception ex) { MessageBox.Show(this, "没修成：" + ex.Message, AppInfo.Name); } Start(); };
                row.Controls.Add(b);
            }
            return row;
        }

        void LayoutRows()
        {
            int w = Math.Max(Px(300), list.ClientSize.Width - list.Padding.Horizontal);
            int y = list.Padding.Top - list.VerticalScroll.Value;
            foreach (Control row in list.Controls)
            {
                var labels = row.Controls.OfType<Label>().ToList();
                var btn = row.Controls.OfType<UiButton>().FirstOrDefault();
                int right = btn != null ? btn.PreferredSize.Width + Px(24) : Px(12);
                int textW = Math.Max(Px(120), w - Px(170) - right);
                labels[2].MaximumSize = new Size(textW, 0);
                labels[3].MaximumSize = new Size(textW, 0);
                int h = labels[2].PreferredHeight + Px(13);
                labels[2].Height = labels[2].GetPreferredSize(new Size(textW, 0)).Height;
                if (labels[3].Visible)
                {
                    labels[3].Top = labels[2].Bottom + Px(4);
                    labels[3].Height = labels[3].GetPreferredSize(new Size(textW, 0)).Height;
                    h = labels[3].Bottom;
                }
                else h = labels[2].Bottom;
                row.SetBounds(list.Padding.Left, y, w, Math.Max(Px(46), h + Px(12)));
                if (btn != null) btn.Location = new Point(w - btn.PreferredSize.Width - Px(12), (row.Height - btn.PreferredSize.Height) / 2);
                y += row.Height + Px(6);
            }
        }
    }
}
