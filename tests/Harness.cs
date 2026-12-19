using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using System.Xml.Linq;

namespace CalradiaLink
{
    /// <summary>
    /// 本机自测：用假的游戏目录模拟「房主」和「成员」，跑一遍发布 → 同步 → 提交 → 导出/导入。
    /// 只读真实游戏目录，不会改动它。
    /// 用法：Harness.exe 测试根目录 真实游戏目录
    /// </summary>
    static class Harness
    {
        static int failures;
        static void Check(bool ok, string what)
        {
            Console.WriteLine((ok ? "  [通过] " : "  [失败] ") + what);
            if (!ok) failures++;
        }

        [STAThread]
        static int Main(string[] args)
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            if (args.Length > 0 && args[0] == "--rejoin-test-child") return RejoinTestChild();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (args.Length > 3 && args[2] == "--ui-only") UiMetrics.SetTestDpi(int.Parse(args[3]));
            Console.WriteLine($"DPI: {UiMetrics.DesktopDpi} / UI: {UiMetrics.Dpi}");
            MainForm.QuietNotifications = true;
            if (args.Length > 1 && args[0] == "--write-icon") { Theme.WriteIco(args[1]); Console.WriteLine("图标：" + args[1]); return 0; }
            startPrint = RealLauncherFingerprint();
            string root = args[0];
            // 存档备份一律指向测试目录，绝不碰真实的存档和备份
            SaveBackup.SavesDirOverride = Path.Combine(root, "saves");
            SaveBackup.BackupRootOverride = Path.Combine(root, "savebackups");
            string realBackupRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Mount and Blade II Bannerlord", "CalradiaLink_SaveBackups");
            realBackupExisted = Directory.Exists(realBackupRoot);
            // Coop 配置文件也一律指向测试目录
            string realCoopCfg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Mount and Blade II Bannerlord", "CoopData", "mod-config.json");
            realCoopCfgPrint = File.Exists(realCoopCfg) ? Sha256File(realCoopCfg) : "";
            CoopConfigFile.PathOverride = Path.Combine(root, "coopdata", "mod-config.json");
            string realGame = args[1];
            if (args.Length > 2 && args[2] == "--rejoin-only") { RejoinTests(realGame, root); return failures; }
            Log.Line += s => Console.WriteLine("    " + s);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => { failures++; Console.WriteLine("  [失败] 界面异常：" + e.Exception); };
            if (args.Length > 2 && args[2] == "--ui-only") return UiShots(root);
            if (args.Length > 2 && args[2] == "--steam") return SteamCheck(root, realGame);
            if (args.Length > 2 && args[2] == "--easytier-live") return EasyTierLive(root);
            if (args.Length > 2 && args[2] == "--install-coop") return InstallCoopReal(realGame);
            if (args.Length > 2 && args[2] == "--switch-coop") return SwitchCoopReal(realGame);
            if (args.Length > 2 && args[2] == "--probe-coop")
            {
                // 只读：看看真游戏目录下有没有 Coop 服务器在跑（密码只显示有没有）
                var t = Stopwatch.StartNew();
                var st = CoopServerProbe.Find(GameLocator.Locate(realGame));
                Console.WriteLine(st == null ? "没有在跑的 Coop 服务器" :
                    $"Coop 服务器 PID {st.Pid}：存档 {st.Save}，可见 {st.Visibility}（{st.VisibilityText}），密码{(st.Password.Length > 0 ? "有" : "无")}，UDP {CoopSupport.DirectPort} {(st.Ready ? "已在监听" : "还没监听")}");
                Console.WriteLine($"查一次 {t.ElapsedMilliseconds} ms");
                return 0;
            }
            if (args.Length > 2 && args[2] == "--download-easytier")
            {
                AppPaths.AppDir = root;
                EasyTier.Download("", s => Console.WriteLine("  " + s), null);
                foreach (var f in Directory.GetFiles(Path.Combine(root, "easytier"), "*", SearchOption.AllDirectories))
                    Console.WriteLine($"  {f.Substring(root.Length)}  {new FileInfo(f).Length}");
                return 0;
            }
            if (Directory.Exists(root)) Directory.Delete(root, true);
            Directory.CreateDirectory(root);

            // ---------------------------------------------------------------
            Console.WriteLine("== 1. 识别真实游戏（只读）");
            var auto = GameLocator.Locate(null);
            Check(auto != null, "自动找到游戏：" + auto?.Dir + " " + auto?.Describe());
            var real = GameLocator.Locate(realGame);
            var realIdx = ModuleScanner.Scan(real);
            Console.WriteLine($"  共 {realIdx.All.Count} 个模块：" + string.Join("、", realIdx.All.Select(m => m.Id + (m.Official ? "(官方)" : ""))));
            var launcher = LauncherData.SingleData(LauncherData.DefaultPath());
            var sel = launcher.Where(x => x.Selected).Select(x => x.Id).ToList();
            Console.WriteLine("  官方启动器勾选：" + string.Join(" > ", sel));
            var warns = new List<string>();
            var sorted = LoadOrder.Sort(sel, realIdx, sel, warns);
            Console.WriteLine("  排序结果：" + string.Join(" > ", sorted));
            foreach (var w in warns) Console.WriteLine("  提醒：" + w);
            int I(string id) => sorted.FindIndex(x => ModuleIndex.Eq(x, id));
            Check(I("Bannerlord.Harmony") == 0, "Harmony 排第一");
            Check(I("Native") < I("SandBoxCore") && I("SandBoxCore") < I("Sandbox"), "官方模块顺序 Native < SandBoxCore < Sandbox");
            if (I("Bannerlord.Diplomacy") >= 0)
                Check(I("Bannerlord.Diplomacy") > I("Bannerlord.ButterLib") && I("Bannerlord.Diplomacy") > I("StoryMode"), "Diplomacy 在它的依赖之后");
            // 打乱顺序再排，结果应满足依赖
            var shuffled = sel.AsEnumerable().Reverse().ToList();
            var sorted2 = LoadOrder.Sort(shuffled, realIdx, null, null);
            Check(sorted2.FindIndex(x => ModuleIndex.Eq(x, "Native")) < sorted2.FindIndex(x => ModuleIndex.Eq(x, "Sandbox")), "倒序输入也能排出 Native 在 Sandbox 前");

            // ---------------------------------------------------------------
            Console.WriteLine("== 2. 准备假的房主 / 成员游戏目录");
            string[] officials = { "Native", "SandBoxCore", "Sandbox", "StoryMode", "CustomBattle" };
            string[] mods = { "Bannerlord.Harmony", "Bannerlord.ButterLib", "Bannerlord.UIExtenderEx", "Bannerlord.MBOptionScreen", "Bannerlord.Diplomacy", "FeastMod", "UnlimitedRecruitCN" };
            string hostDir = Path.Combine(root, "host"), memberDir = Path.Combine(root, "member"), thirdDir = Path.Combine(root, "third");
            foreach (var d in new[] { hostDir, memberDir, thirdDir }) MakeFakeGame(d, real, officials);
            foreach (var m in mods)
            {
                var mi = realIdx.Find(m);
                if (mi == null) { Console.WriteLine("  （本机没有 " + m + "，跳过）"); continue; }
                PathUtil.CopyDir(mi.Dir, Path.Combine(hostDir, "Modules", Path.GetFileName(mi.Dir)));
            }
            // 成员：Harmony 有一个文件被改了 + 多一个文件；FeastMod 文件夹里是别的模组
            var hm = realIdx.Find("Bannerlord.Harmony");
            string memberHarmony = Path.Combine(memberDir, "Modules", Path.GetFileName(hm.Dir));
            PathUtil.CopyDir(hm.Dir, memberHarmony);
            string firstDll = Directory.GetFiles(memberHarmony, "*.dll", SearchOption.AllDirectories).First();
            File.AppendAllText(firstDll, "tampered");
            File.WriteAllText(Path.Combine(memberHarmony, "extra-file.txt"), "should be removed");
            Directory.CreateDirectory(Path.Combine(memberDir, "Modules", "FeastMod"));
            File.WriteAllText(Path.Combine(memberDir, "Modules", "FeastMod", "SubModule.xml"),
                "<Module><Name value=\"Other\"/><Id value=\"SomethingElse\"/><Version value=\"v0\"/></Module>");

            var host = GameLocator.Locate(hostDir);
            var hostIdx = ModuleScanner.Scan(host);
            Check(host.Version == real.Version, "假房主目录版本 = " + host.Version);
            var hostCache = new HashCache(Path.Combine(root, "host-hash.json"));

            // ---------------------------------------------------------------
            Console.WriteLine("== 3. 房主发布整合包");
            var want = new List<string>(mods) { "Native", "SandBoxCore", "Sandbox", "StoryMode", "CustomBattle" };
            want = want.Where(x => hostIdx.Find(x) != null).ToList();
            var order = LoadOrder.Sort(want, hostIdx, sel, null);
            var pack = PackBuilder.Build("测试整合包", "房主小明", 1, host, hostIdx, order, hostCache, null, null);
            Console.WriteLine("  " + pack.Summary());
            Console.WriteLine("  加载顺序：" + string.Join(" > ", pack.LoadOrder));
            Check(pack.Mods.Count == mods.Count(m => hostIdx.Find(m) != null), "整合包里第三方模组数量对");
            Check(pack.Official.Count == 5, "整合包记录了 5 个官方模块");
            string packJson = Json.Serialize(pack, true);
            var pack2 = Json.Deserialize<Modpack>(packJson);
            Check(pack2.ContentHash() == pack.ContentHash(), "清单 JSON 序列化往返一致");
            // 再发布一次（没变化）哈希应相同
            var packAgain = PackBuilder.Build("测试整合包", "房主小明", 2, host, hostIdx, order, hostCache, pack, null);
            Check(packAgain.ContentHash() == pack.ContentHash(), "内容没变时哈希不变（用于判断「不用重新发布」）");

            // ---------------------------------------------------------------
            Console.WriteLine("== 4. 同步服务 + 成员同步");
            string pending = Path.Combine(root, "pending");
            var server = new SyncServer
            {
                RoomKey = "k1", PendingDir = pending, GetPack = () => pack,
                ResolveModDir = id => hostIdx.Find(id)?.Dir,
                GetHostInfo = () => new HostInfo { Nick = "房主小明", GameVersion = host.Version, HasPack = true, PackRevision = pack.Revision, PackHash = pack.ContentHash(),
                    CoopOpen = true, CoopReady = true, CoopSave = "save004", CoopVisibility = "public", CoopHasPassword = true, CoopPassword = "pw 1",
                    AppVersion = "9.9.9", AppSha256 = Updater.OwnSha256() },
                GetAppFile = () => Application.ExecutablePath,
                GetSelf = () => new MemberInfo { Nick = "房主小明", IsHost = true },
            };
            server.Start(47811);
            try
            {
                var bad = new SyncClient("127.0.0.1:47811", "wrong");
                string err = null;
                try { bad.Manifest(); } catch (Exception ex) { err = ex.Message; }
                Check(err != null && err.Contains("密码"), "密码不对会被拒绝：" + err);

                var client = new SyncClient("127.0.0.1:47811", "k1");
                var hello = client.Hello(new MemberInfo { Nick = "新加坡阿杰", GameVersion = host.Version, LatencyMs = 42 });
                Check(hello.Members.Count == 2 && hello.Members.Any(m => m.Nick == "新加坡阿杰"), "成员签到后能看到 2 个人");
                Check(hello.Host.CoopOpen && hello.Host.CoopReady && hello.Host.CoopSave == "save004" && hello.Host.CoopPassword == "pw 1",
                    "成员签到时能拿到房主 Coop 服务器的状态（开好了、存档、密码）");
                {
                    string tmpApp = Path.Combine(root, "app-from-host.tmp");
                    client.DownloadApp(tmpApp, null);
                    Check(Hashing.Sha256File(tmpApp) == hello.Host.AppSha256, "成员能从房主那里下载助手，校验值和房主报的一致");
                    string bad2 = null;
                    try { Updater.StageExe(tmpApp, "0000", "9.9.9"); } catch (Exception ex) { bad2 = ex.Message; }
                    Check(bad2 != null && bad2.Contains("校验"), "校验值不对时不会更新：" + bad2);
                    File.Delete(tmpApp);
                    string badErr = null;
                    try { bad.DownloadApp(Path.Combine(root, "x.tmp"), null); } catch (Exception ex) { badErr = ex.Message; }
                    Check(badErr != null && badErr.Contains("密码"), "房间密码不对的人拿不到助手程序");
                }

                var member = GameLocator.Locate(memberDir);
                var memberIdx = ModuleScanner.Scan(member);
                var memberCache = new HashCache(Path.Combine(root, "member-hash.json"));
                var remote = client.Manifest();
                Check(remote.ContentHash() == pack.ContentHash(), "成员拿到的清单和房主一致");
                var plan = Installer.Plan(remote, member, memberIdx, memberCache);
                foreach (var mp in plan.Mods) Console.WriteLine($"    {mp.Mod.Id}: {mp.StateText} {(mp.Note ?? "")}");
                Check(plan.Mods.First(m => m.Mod.Id == "Bannerlord.Harmony").State == ModState.Changed, "Harmony 被识别为「需要更新」");
                Check(plan.Mods.First(m => m.Mod.Id == "Bannerlord.Harmony").Delete.Contains("extra-file.txt"), "多出来的文件会被移走");
                var feast = plan.Mods.FirstOrDefault(m => m.Mod.Id == "FeastMod");
                if (feast != null) Check(feast.ReplaceFolder, "同名文件夹里是别的模组时会整体备份");
                Console.WriteLine($"  需要同步 {plan.NeedCount} 个模组，{Fmt.Size(plan.TotalBytes)}");

                long lastDone = 0, lastTotal = 0;
                Installer.Apply(plan, member, new HttpFetcher(client), memberCache, s => Console.WriteLine("    " + s), (d, t) => { lastDone = d; lastTotal = t; });
                Check(lastDone == lastTotal && lastTotal > 0, $"进度走到 100%（{Fmt.Size(lastDone)}）");
                memberIdx = ModuleScanner.Scan(member);
                var after = Installer.Plan(remote, member, memberIdx, memberCache);
                Check(after.NeedCount == 0, "同步后再检查：全部一致");
                var backups = Directory.GetDirectories(member.BackupRoot);
                Check(backups.Length == 1, "生成了一份备份：" + backups.FirstOrDefault());
                var bfiles = Directory.GetFiles(backups[0], "*", SearchOption.AllDirectories).Select(f => f.Substring(backups[0].Length)).ToList();
                Console.WriteLine("    备份里有：" + string.Join("、", bfiles));
                Check(bfiles.Any(f => f.EndsWith("extra-file.txt")), "多余文件进了备份");
                Check(bfiles.Any(f => f.EndsWith(Path.GetFileName(firstDll))), "被改过的 DLL 进了备份");
                Check(!Directory.Exists(member.StagingRoot) || !Directory.EnumerateFileSystemEntries(member.StagingRoot).Any(), "临时下载目录清理干净");
                var hostFiles = Directory.GetFiles(hm.Dir, "*", SearchOption.AllDirectories).Length;
                var memFiles = Directory.GetFiles(memberHarmony, "*", SearchOption.AllDirectories).Length;
                Check(hostFiles == memFiles, $"Harmony 文件数一致（{hostFiles}）");

                // -----------------------------------------------------------
                Console.WriteLine("== 4b. 走 P2P 隧道同步（Steam P2P 的同一套代码，用内存通道代替 Steam）");
                {
                    string tunDir = Path.Combine(root, "tunnelmember");
                    MakeFakeGame(tunDir, real, officials);
                    LoopbackTransport.Pair(76561190000000001UL, 76561190000000002UL, out var tHost, out var tMember);
                    using (var hostTun = P2PTunnel.StartHost(tHost, 47811))
                    using (var memTun = P2PTunnel.StartMember(tMember, tHost.MyId))
                    {
                        ulong seen = 0;
                        hostTun.NewPeer += id => seen = id;
                        var tc = new SyncClient("127.0.0.1:" + memTun.LocalPort, "k1");
                        var h2 = tc.Hello(new MemberInfo { Nick = "隧道成员", GameVersion = host.Version });
                        Check(h2.Host.Nick == "房主小明" && h2.Members.Any(m => m.Nick == "隧道成员"), "隧道里签到成功");
                        Check(seen == tMember.MyId, "房主看到了对方的 Steam ID");
                        var badT = new SyncClient("127.0.0.1:" + memTun.LocalPort, "wrong");
                        string e2 = null;
                        try { badT.Info(); } catch (Exception ex) { e2 = ex.Message; }
                        Check(e2 != null && e2.Contains("密码"), "隧道里密码不对也会被拒绝");
                        var tm = GameLocator.Locate(tunDir);
                        var tIdx = ModuleScanner.Scan(tm);
                        var tCache = new HashCache(Path.Combine(root, "tunnel-hash.json"));
                        var tRemote = tc.Manifest();
                        var tPlan = Installer.Plan(tRemote, tm, tIdx, tCache);
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        Installer.Apply(tPlan, tm, new HttpFetcher(tc), tCache, null, null);
                        double secs = Math.Max(0.001, sw.Elapsed.TotalSeconds);
                        Check(Installer.Plan(tRemote, tm, ModuleScanner.Scan(tm), tCache).NeedCount == 0,
                            $"隧道里下载 {Fmt.Size(tPlan.TotalBytes)} 后全部一致（{secs:0.0} 秒，约 {Fmt.Size((long)(tPlan.TotalBytes / secs))}/s）");
                        // 并发：同时开 6 个请求
                        var tasks = Enumerable.Range(0, 6).Select(i => System.Threading.Tasks.Task.Run(() => tc.Info().Nick)).ToArray();
                        System.Threading.Tasks.Task.WaitAll(tasks);
                        Check(tasks.All(x => x.Result == "房主小明"), "隧道里 6 个并发请求都正常");
                        Console.WriteLine($"  隧道统计：房主收 {Fmt.Size(hostTun.BytesIn)} 发 {Fmt.Size(hostTun.BytesOut)}");
                    }
                }

                // -----------------------------------------------------------
                CoopSteps(root, real, officials);
                CoopChannelSteps(root);
                UpdaterSteps(root);
                NoInheritSteps(root);
                CheckupAndBackupSteps(root, realGame);
                CoopSettingsSteps(root);

                // -----------------------------------------------------------
                Console.WriteLine("== 5. 成员提交新模组给房主");
                string testMod = Path.Combine(memberDir, "Modules", "MyTestMod");
                Directory.CreateDirectory(Path.Combine(testMod, "bin", "Win64_Shipping_Client"));
                File.WriteAllText(Path.Combine(testMod, "SubModule.xml"),
                    "<Module><Name value=\"测试模组\"/><Id value=\"MyTestMod\"/><Version value=\"v1.0\"/><DependedModules><DependedModule Id=\"Native\"/></DependedModules></Module>");
                File.WriteAllBytes(Path.Combine(testMod, "bin", "Win64_Shipping_Client", "MyTestMod.dll"), new byte[200000]);
                memberIdx = ModuleScanner.Scan(member);
                PendingSubmission got = null;
                server.Submitted += s => got = s;
                client.Submit(memberIdx.Find("MyTestMod"), "新加坡阿杰", null);
                Check(got != null && got.Id == "MyTestMod" && got.FileCount == 2, "房主收到提交（2 个文件）");
                var list = server.ListPending();
                Check(list.Count == 1, "待确认列表里有 1 个");
                string installed = Installer.AcceptSubmission(list[0], host, hostIdx);
                hostIdx = ModuleScanner.Scan(host);
                Check(hostIdx.Find("MyTestMod") != null, "房主接受后模组装进了 Modules：" + installed);
                Check(server.ListPending().Count == 0, "待确认列表清空");

                // 坏提交：Id 对不上
                string fake = Path.Combine(root, "fakesub");
                Directory.CreateDirectory(fake);
                File.WriteAllText(Path.Combine(fake, "SubModule.xml"), "<Module><Id value=\"RealId\"/></Module>");
                err = null;
                try { client.Submit(new ModuleInfo { Id = "LieId", Name = "x", Dir = fake }, "坏人", null); } catch (Exception ex) { err = ex.Message; }
                Check(err != null && server.ListPending().Count == 0, "Id 对不上的提交被拒绝：" + err);

                // 房主再发布，带上新模组
                order = LoadOrder.Sort(order.Concat(new[] { "MyTestMod" }), hostIdx, order, null);
                pack = PackBuilder.Build("测试整合包", "房主小明", 2, host, hostIdx, order, hostCache, pack, null);
                remote = client.Manifest();
                plan = Installer.Plan(remote, member, memberIdx, memberCache);
                Check(remote.Revision == 2 && plan.NeedCount == 0, "新模组在成员本机已存在，第 2 版无需下载");
                Check(remote.FindMod("MyTestMod")?.AddedBy == "房主小明", "记录了添加者");
            }
            finally { server.Stop(); }

            // ---------------------------------------------------------------
            Console.WriteLine("== 6. 导出 / 导入整合包文件");
            string calpack = Path.Combine(root, "test.calpack");
            Installer.Export(pack, hostIdx, calpack, hostCache, null, null);
            Check(File.Exists(calpack), $"导出文件 {Fmt.Size(new FileInfo(calpack).Length)}");
            var third = GameLocator.Locate(thirdDir);
            var thirdIdx = ModuleScanner.Scan(third);
            var thirdCache = new HashCache(Path.Combine(root, "third-hash.json"));
            var imported = ZipFetcher.ReadManifest(calpack);
            var iplan = Installer.Plan(imported, third, thirdIdx, thirdCache);
            Check(iplan.NeedCount == pack.Mods.Count, $"新机器需要装 {iplan.NeedCount} 个模组");
            using (var zf = new ZipFetcher(calpack)) Installer.Apply(iplan, third, zf, thirdCache, null, null);
            thirdIdx = ModuleScanner.Scan(third);
            Check(Installer.Plan(imported, third, thirdIdx, thirdCache).NeedCount == 0, "导入后全部一致");
            UpdatePackSteps(root, real, officials);

            // ---------------------------------------------------------------
            Console.WriteLine("== 7. 写官方启动器设置（在副本上测）");
            string ld = Path.Combine(root, "LauncherData.xml");
            CopyOwnLauncher(ld);
            LauncherData.Write(ld, pack.LoadOrder, hostIdx);
            var back = LauncherData.Read(ld);
            var selBack = back.Where(x => x.Selected).Select(x => x.Id).ToList();
            Check(selBack.SequenceEqual(pack.LoadOrder, StringComparer.OrdinalIgnoreCase), "勾选顺序 = 整合包加载顺序");
            Check(back.Any(x => !x.Selected), "其他模组被取消勾选（保留在列表里）");
            Check(File.Exists(ld + ".calradialink-original"), "写之前做了备份");
            Console.WriteLine("  启动参数：" + GameLauncher.Args(pack.LoadOrder));
            SwitchSteps(root);

            // ---------------------------------------------------------------
            AppPaths.DataDir = Path.Combine(root, "uidata");
            Directory.CreateDirectory(AppPaths.DataDir);
            Json.Save(AppPaths.PackFile, pack);
            return UiShots(root);
        }

        /// <summary>真 Steam：初始化、读 ID 和好友、给自己发一个包、断开再连一次。</summary>
        static int SteamCheck(string root, string realGame)
        {
            AppPaths.AppDir = root;
            var g = GameLocator.Locate(realGame);
            for (int round = 1; round <= 2; round++)
            {
                Console.WriteLine($"== Steam 第 {round} 次初始化");
                var st = SteamP2PTransport.Start(g.BinDir);
                Check(st.MyId > 76561197960265728UL, $"拿到 Steam ID：{st.MyId}，名字：{st.MyName}");
                var fr = st.Friends();
                Console.WriteLine($"  好友 {fr.Count} 个，在线 {fr.Count(f => !f.Value.EndsWith("（离线）"))} 个");
                st.Pump();
                bool sent = st.Send(st.MyId, new byte[] { 1, 2, 3 }, 3);
                byte[] got = null;
                for (int i = 0; i < 40 && got == null; i++)
                {
                    st.Pump();
                    if (st.TryReceive(out var from, out var data)) got = data;
                    else System.Threading.Thread.Sleep(50);
                }
                Console.WriteLine($"  给自己发包：发送 {(sent ? "成功" : "失败")}，{(got != null ? "收到了 " + got.Length + " 字节" : "没收到（Steam 不支持自己连自己，正常）")}");
                Console.WriteLine("  和自己的会话：" + st.SessionText(st.MyId));
                if (round == 1 && got != null) SteamTunnelTest(st);
                SteamP2PTransport.Stop();
                Check(!SteamP2PTransport.IsRunning, "已断开");
            }
            Console.WriteLine(failures == 0 ? "全部通过" : $"有 {failures} 项失败");
            return failures == 0 ? 0 : 1;
        }

        /// <summary>真 Steam 上跑隧道：成员上传 4 MB，房主回传 SHA256 和 40 MB 数据，两边校验。</summary>
        static void SteamTunnelTest(SteamP2PTransport st)
        {
            Console.WriteLine("  -- 隧道走真实 Steam（自己连自己，通道 8/9）");
            var srv = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            srv.Start();
            int port = ((System.Net.IPEndPoint)srv.LocalEndpoint).Port;
            const int Down = 40 * 1024 * 1024, Up = 4 * 1024 * 1024;
            var rnd = new Random(1234);
            var downData = new byte[Down]; rnd.NextBytes(downData);
            var upData = new byte[Up]; rnd.NextBytes(upData);
            var serverThread = new System.Threading.Thread(() =>
            {
                using (var c = srv.AcceptTcpClient())
                using (var s = c.GetStream())
                {
                    var lenBuf = ReadExact(s, 4);
                    var body = ReadExact(s, BitConverter.ToInt32(lenBuf, 0));
                    using (var sha = System.Security.Cryptography.SHA256.Create())
                    {
                        var hsh = sha.ComputeHash(body);
                        s.Write(hsh, 0, hsh.Length);
                    }
                    s.Write(downData, 0, downData.Length);
                }
            }) { IsBackground = true };
            serverThread.Start();
            using (var hostTun = P2PTunnel.StartHost(st.SelfTestView(9, 8), port))
            using (var memTun = P2PTunnel.StartMember(st.SelfTestView(8, 9), st.MyId))
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                using (var c = new System.Net.Sockets.TcpClient("127.0.0.1", memTun.LocalPort))
                using (var s = c.GetStream())
                {
                    s.Write(BitConverter.GetBytes(Up), 0, 4);
                    s.Write(upData, 0, Up);
                    var hsh = ReadExact(s, 32);
                    var down = ReadExact(s, Down);
                    using (var sha = System.Security.Cryptography.SHA256.Create())
                        Check(hsh.SequenceEqual(sha.ComputeHash(upData)), $"上传 {Fmt.Size(Up)} 经 Steam 到达房主，校验一致");
                    double secs = Math.Max(0.001, sw.Elapsed.TotalSeconds);
                    Check(down.SequenceEqual(downData), $"下载 {Fmt.Size(Down)} 经 Steam 到达成员，逐字节一致（{secs:0.0} 秒，约 {Fmt.Size((long)((Up + Down) / secs))}/s）");
                }
            }
            srv.Stop();
        }

        static byte[] ReadExact(System.IO.Stream s, int n)
        {
            var b = new byte[n];
            int off = 0;
            while (off < n)
            {
                int r = s.Read(b, off, n - off);
                if (r <= 0) throw new System.IO.EndOfStreamException($"只读到 {off}/{n} 字节");
                off += r;
            }
            return b;
        }

        /// <summary>用助手自己的代码开房主组网（带虚拟网卡），再起一个不建网卡的成员节点，看能不能互相找到。</summary>
        static int EasyTierLive(string root)
        {
            Console.WriteLine("== 内置组网实测（经公共中继）");
            AppPaths.AppDir = root;
            AppPaths.DataDir = Path.Combine(root, "data");
            var et = new EasyTier();
            Check(et.Installed, "找到组网组件：" + et.CoreExe);
            string room = "cltest-" + new Random().Next(100000, 999999), secret = Guid.NewGuid().ToString("N");
            var peers = Settings.DefaultRelays.Split(' ');
            var logLines = new List<string>();
            Log.Line += s => { lock (logLines) logLines.Add(s); };
            et.Start(room, secret, true, "房主小明", 0, peers);
            var member = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(et.CoreExe,
                $"--network-name calradia-{room} --network-secret {secret} -i 10.126.126.77 --no-tun --no-listener --hostname member-test --rpc-portal 127.0.0.1:15890 --console-log-level warn " +
                string.Join(" ", peers.Select(p => "-p " + p)))
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true });
            member.OutputDataReceived += (s, e) => { };
            member.ErrorDataReceived += (s, e) => { };
            member.BeginOutputReadLine();
            member.BeginErrorReadLine();
            try
            {
                List<Dictionary<string, string>> rows = null;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (sw.Elapsed.TotalSeconds < 60)
                {
                    System.Threading.Thread.Sleep(3000);
                    rows = EasyTier.ParseTable(et.PeersText());
                    if (rows.Any(r => r.TryGetValue("hostname", out var hn) && hn == "member-test")) break;
                }
                foreach (var r in rows ?? new List<Dictionary<string, string>>())
                {
                    r.TryGetValue("hostname", out var hn); r.TryGetValue("ipv4", out var ip); r.TryGetValue("cost", out var cost); r.TryGetValue("lat_ms", out var lat);
                    Console.WriteLine($"    {hn,-28} {ip,-15} {cost,-9} {lat} ms");
                }
                var self = rows?.FirstOrDefault(r => r.TryGetValue("cost", out var c) && c == "Local");
                Check(self != null && self["ipv4"] == EasyTier.HostIp && self["hostname"] == EasyTier.SafeHostnameForTest("房主小明"), "房主拿到虚拟 IP " + EasyTier.HostIp);
                Check(rows != null && rows.Any(r => r["hostname"] == "member-test" && r["ipv4"] == "10.126.126.77"), $"{sw.Elapsed.TotalSeconds:0} 秒内找到了成员 10.126.126.77");
                Check(et.Running, "组网进程一直在运行");
                string all;
                lock (logLines) all = string.Join("\n", logLines);
                Check(!all.Contains(secret), "日志里没有出现房间密码");
            }
            finally
            {
                et.Stop();
                try { member.Kill(); } catch { }
            }
            System.Threading.Thread.Sleep(1500);
            Check(!et.Running, "断开后组网进程已退出");
            Console.WriteLine(failures == 0 ? "全部通过" : $"有 {failures} 项失败");
            return failures == 0 ? 0 : 1;
        }

        static T FindCtl<T>(Control c, Func<T, bool> pred) where T : Control
        {
            if (c is T t && pred(t)) return t;
            foreach (Control x in c.Controls) { var r = FindCtl(x, pred); if (r != null) return r; }
            return null;
        }

        static void Shot(Form f, string png)
        {
            for (int k = 0; k < 5; k++) Application.DoEvents();
            using (var bmp = new Bitmap(f.Width, f.Height))
            {
                f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                bmp.Save(png, ImageFormat.Png);
                Console.WriteLine("  截图：" + png);
            }
        }

        /// <summary>拷一份「你自己的单机勾选」做测试：真实启动器现在是助手切过的（Coop）就拷记住的那份。返回拷的源文件。</summary>
        static string CopyOwnLauncher(string dest)
        {
            string real = LauncherData.DefaultPath();
            string src = LauncherData.IsHelperState(real) && File.Exists(LauncherData.SinglePath(real)) ? LauncherData.SinglePath(real) : real;
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            File.Copy(src, dest, true);
            return src;
        }

        /// <summary>真实启动器设置及助手的附属文件：路径 → 修改时间 + 长度，用来确认测试没碰它们。</summary>
        static string startPrint;
        static string RealLauncherFingerprint()
        {
            string real = LauncherData.DefaultPath();
            return string.Join("|", Directory.GetFiles(Path.GetDirectoryName(real), Path.GetFileName(real) + "*").OrderBy(f => f)
                .Select(f => $"{Path.GetFileName(f)}:{File.GetLastWriteTimeUtc(f).Ticks}:{new FileInfo(f).Length}"));
        }

        /// <summary>单机 / Coop 一键切换：在你真实启动器设置的副本上测（真文件只读）。</summary>
        static void SwitchSteps(string root)
        {
            Console.WriteLine("== 7b. 单机模组 / Coop 联机 一键切换（在你的启动器设置副本上测）");
            string realLd = LauncherData.DefaultPath();
            string dir = Path.Combine(root, "ld-switch");
            Directory.CreateDirectory(dir);
            string ld = Path.Combine(dir, "LauncherData.xml");
            string ownSrc = CopyOwnLauncher(ld);
            byte[] origBytes = File.ReadAllBytes(ld);
            var orig = LauncherData.Read(ld);
            var origSel = orig.Where(x => x.Selected).Select(x => x.Id).ToList();
            var cg = GameLocator.Locate(Path.Combine(root, "coophost"));
            var cIdx = ModuleScanner.Scan(cg);
            var coopOrder = CoopSupport.PresetOrder(cIdx, origSel);
            bool Same(List<(string Id, bool Selected)> a, List<(string Id, bool Selected)> b) =>
                a.Count == b.Count && a.Zip(b, (x, y) => ModuleIndex.Eq(x.Id, y.Id) && x.Selected == y.Selected).All(x => x);
            string Others(string path)
            {
                var d = XDocument.Load(path);
                d.Root.Element("SingleplayerData")?.Element("ModDatas")?.Remove();
                return d.ToString();
            }

            Check(!LauncherData.IsHelperState(ld), $"一开始是你自己的勾选（{origSel.Count} 个模块）");
            Check(LauncherData.RestoreSingle(ld) == -1 && File.ReadAllBytes(ld).SequenceEqual(origBytes), "本来就是单机勾选时「切回单机」什么都不改");

            LauncherData.Write(ld, coopOrder, cIdx);
            Check(LauncherData.Selected(ld).SequenceEqual(coopOrder, StringComparer.OrdinalIgnoreCase), "切到 Coop：只勾 " + string.Join(" > ", coopOrder));
            Check(File.Exists(LauncherData.SinglePath(ld)) && Same(LauncherData.Read(LauncherData.SinglePath(ld)), orig), "切之前记住了你原来的勾选");
            Check(LauncherData.IsHelperState(ld) && Same(LauncherData.SingleData(ld), orig), "切到 Coop 后，单机列表仍是你原来的勾选");
            Check(Others(ld) == Others(ownSrc), "官方启动器的其他设置没动");

            LauncherData.Write(ld, coopOrder, cIdx);
            Check(Same(LauncherData.Read(LauncherData.SinglePath(ld)), orig), "再启动一次 Coop 不会把记住的单机勾选盖掉");

            int n = LauncherData.RestoreSingle(ld);
            var back = LauncherData.Read(ld);
            Check(n == origSel.Count && Same(back.Take(orig.Count).ToList(), orig), $"切回单机：{n} 个模块原样恢复，顺序和开关都一样");
            Check(back.Skip(orig.Count).All(x => !x.Selected), "后来新加的模块（Coop）留在列表里但不勾：" + string.Join("、", back.Skip(orig.Count).Select(x => x.Id)));
            Check(Others(ld) == Others(ownSrc), "切回后官方启动器的其他设置也没动");
            var head = File.ReadAllBytes(ld).Take(3).ToArray();
            Check(head.SequenceEqual(origBytes.Take(3)), "文件编码（BOM）保持原样");
            Check(!LauncherData.IsHelperState(ld) && !File.Exists(LauncherData.WrittenPath(ld)), "切回后识别为你自己的勾选");

            // 切到 Coop 后，你又在官方启动器里手动改了勾选：以你改的为准
            LauncherData.Write(ld, coopOrder, cIdx);
            var doc = XDocument.Load(ld);
            var native = doc.Descendants("UserModData").First(e => ModuleIndex.Eq(e.Element("Id")?.Value, "Coop"));
            native.Element("IsSelected").Value = "false";
            doc.Save(ld);
            var manual = LauncherData.Read(ld);
            Check(!LauncherData.IsHelperState(ld) && Same(LauncherData.SingleData(ld), manual), "你在官方启动器里手动改过，就按你改的算");
            Check(LauncherData.RestoreSingle(ld) == -1, "手动改过的勾选不会被「切回单机」覆盖");
            LauncherData.Write(ld, coopOrder, cIdx);
            Check(Same(LauncherData.Read(LauncherData.SinglePath(ld)), manual), "下次切 Coop 时记住的是你手动改后的勾选");
        }

        /// <summary>从 Coop 官方发布页下载并装进真游戏（用户同意后才跑）。</summary>
        static int InstallCoopReal(string realGame)
        {
            var g = GameLocator.Locate(realGame);
            string ld = LauncherData.DefaultPath();
            var ldTime = File.GetLastWriteTimeUtc(ld);
            Console.WriteLine($"游戏：{g.Dir} {g.Version}；骑砍2/启动器在运行：{GameLauncher.IsRunning(g)}");
            var idx = ModuleScanner.Scan(g);
            Console.WriteLine("装之前的 Coop：" + (CoopSupport.Copies(idx).Count == 0 ? "没有" : string.Join("、", CoopSupport.Copies(idx).Select(c => c.Version + " " + c.Dir))));
            string r = CoopSupport.DownloadAndInstall(g, idx, "", s => Console.WriteLine("  " + s), null);
            Console.WriteLine("结果：" + r);
            var after = ModuleScanner.Scan(g);
            foreach (var c in CoopSupport.Copies(after))
            {
                var files = Directory.GetFiles(c.Dir, "*", SearchOption.AllDirectories);
                Console.WriteLine($"  {c.Id} {c.Version} [{c.SourceText}] {c.Dir}  {files.Length} 个文件 {files.Sum(f => new FileInfo(f).Length) / 1048576.0:F1} MB");
                Console.WriteLine("  依赖：" + string.Join("、", c.RequiredDeps.Select(d => d + (after.Find(d) != null ? "✓" : "✗缺"))));
                Console.WriteLine("  DLL 仍有下载锁定：" + files.Count(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && File.Exists(f + ":Zone.Identifier")));
            }
            Console.WriteLine("暂存目录已清理：" + !Directory.Exists(g.StagingRoot));
            Console.WriteLine("官方启动器设置没动：" + (File.GetLastWriteTimeUtc(ld) == ldTime && !File.Exists(LauncherData.WrittenPath(ld))));
            return 0;
        }

        /// <summary>把真实的官方启动器切到 Coop 联机（和界面上点「Coop 联机」走同一套代码；用户同意后才跑）。</summary>
        static int SwitchCoopReal(string realGame)
        {
            var g = GameLocator.Locate(realGame);
            if (GameLauncher.IsRunning(g)) { Console.WriteLine("骑砍2或官方启动器开着，没切换"); return 1; }
            var idx = ModuleScanner.Scan(g);
            string ld = LauncherData.DefaultPath();
            var own = LauncherData.SingleData(ld).Where(x => x.Selected && idx.Find(x.Id) != null).Select(x => idx.Find(x.Id).Id).ToList();
            var order = CoopSupport.PresetOrder(idx, own);
            Console.WriteLine($"切换前勾选（{own.Count}）：" + string.Join(" > ", own));
            LauncherData.Write(ld, order, idx);
            Console.WriteLine("切换后勾选：" + string.Join(" > ", LauncherData.Selected(ld)));
            Console.WriteLine("记住的单机勾选：" + LauncherData.Read(LauncherData.SinglePath(ld)).Count(x => x.Selected) + " 个模块，文件 " + LauncherData.SinglePath(ld));
            Console.WriteLine("Coop 检查：" + (CoopSupport.Check(order, idx).Count == 0 ? "没有问题" : string.Join("；", CoopSupport.Check(order, idx))));
            Console.WriteLine("启动参数：" + GameLauncher.Args(order));
            return 0;
        }

        static void LayoutTests(MainForm f, TabControl tabs, string root, bool host)
        {
            Check(Math.Abs(Theme.Body.Size - 13f * UiMetrics.Dpi / 96) < .1f, "字体与界面使用相同缩放");
            var start = f.Size;
            var oldTab = tabs.SelectedIndex;
            tabs.SelectedIndex = 0;
            var mode = FindCtl<ComboBox>(tabs.SelectedTab, c => c.Items.Count == 3);
            var nav = FindCtl<NavBar>(f, n => true);
            var status = FindCtl<Label>(tabs.SelectedTab, l => l.Text == "未连接");
            if (host)
            {
                mode.SelectedIndex = 1;
                status.Text = "房间已开 · Steam P2P · 我的 Steam ID 00000000000000000";
            }
            void Sample(string name)
            {
                Application.DoEvents();
                using (var full = new Bitmap(f.Width, f.Height))
                {
                    f.DrawToBitmap(full, f.ClientRectangle);
                    using (var preview = new Bitmap(full, f.Width * 96 / UiMetrics.Dpi, f.Height * 96 / UiMetrics.Dpi))
                        preview.Save(Path.Combine(root, "layout-" + (host ? "host-" : "member-") + name + ".png"), ImageFormat.Png);
                }
            }
            foreach (int width in new[] { 604, 820, 980, 1220 })
            {
                f.Size = UiMetrics.ScaledSize(width, width == 1220 ? 800 : 521);
                Application.DoEvents();
                var room = FindCtl<PageViewport>(tabs.SelectedTab, c => true);
                var members = FindCtl<ListView>(room, c => true);
                var notice = FindCtl<Banner>(f, c => true);
                var actions = FindCtl<FlowLayoutPanel>(notice, c => true);
                Console.WriteLine($" layout {width}: {f.Size} view={room.ClientSize} content={room.Controls[0].Size} scroll={room.VerticalScroll.Visible} table={members.ClientSize} banner={notice.Size} actions={actions.Bounds}");
                Check(nav.Controls.OfType<Button>().All(b => b.Right <= nav.Width && b.Bottom <= nav.Height &&
                    TextRenderer.MeasureText(b.Text, Theme.Small).Width < b.Width), "侧栏宽度和高度可容纳文字 " + width);
                if (nav.AppearancePanel != null)
                    Check(!nav.HorizontalScroll.Visible && !nav.VerticalScroll.Visible &&
                        nav.AppearancePanel.Bottom <= nav.ClientSize.Height && nav.AppearancePanel.Right <= nav.ClientSize.Width &&
                        nav.Controls.OfType<Button>().All(b => b.Bottom <= nav.AppearancePanel.Top),
                        "侧栏背景开关和透明度完整 " + width);
                Check(!notice.Visible || actions.Controls.Cast<Control>().All(c => c.Bottom <= actions.Height && c.Right <= actions.Width && actions.Bottom <= notice.Height), "提示条按钮完整 " + width);
                if (!host)
                    Check(members.ClientSize.Height == members.Height &&
                        members.Columns.Cast<ColumnHeader>().Sum(c => c.Width) <= members.ClientSize.Width &&
                        members.Columns.Cast<ColumnHeader>().All(c => c.Width >= TextRenderer.MeasureText(c.Text,Theme.Bold).Width + UiMetrics.Px(8)),
                        "房间成员六列表头完整 " + width);
                Check(!room.HorizontalScroll.Visible && mode.Width > UiMetrics.Px(173) && mode.Height >= mode.Font.Height, "联机表单与下拉框尺寸 " + width);
                if (width == 604)
                {
                    Check(room.VerticalScroll.Visible, "小窗口可滚动到成员列表");
                    Sample("top");
                    room.AutoScrollPosition = new Point(0, room.VerticalScroll.Maximum);
                    Application.DoEvents();
                    Sample("bottom");
                    var tableBottom = room.PointToClient(members.Parent.PointToScreen(new Point(0, members.Parent.Height))).Y;
                    Check(tableBottom <= room.ClientSize.Height && tableBottom > 0, "可滚动至成员列表底部");
                    room.AutoScrollPosition = Point.Empty;
                    for (int i = 1; i <= 2; i++)
                    {
                        tabs.SelectedIndex = i;
                        Application.DoEvents();
                        var view = FindCtl<PageViewport>(tabs.SelectedTab, c => true);
                        Check(!view.HorizontalScroll.Visible && view.VerticalScroll.Visible, "窄窗口页面布局 " + i);
                        Sample("page" + i);
                        view.AutoScrollPosition = new Point(0, view.VerticalScroll.Maximum);
                        Sample("page" + i + "-bottom");
                        view.AutoScrollPosition = Point.Empty;
                    }
                    tabs.SelectedIndex = 0;
                    Application.DoEvents();
                }
                else Sample(width.ToString());
                if (width == 1220)
                    Check(!room.VerticalScroll.Visible && members.Parent.PointToScreen(Point.Empty).X >
                        FindCtl<Card>(room,c => c.Title == "Coop 服务器").PointToScreen(Point.Empty).X + UiMetrics.Px(250),
                        "拉宽后恢复双栏，无多余滚动条");
            }
            if (host)
            {
                mode.SelectedIndex = 0;
                status.Text = "未连接";
            }
            f.Size = start;
            tabs.SelectedIndex = oldTab;
            Application.DoEvents();
        }

        static int UiShots(string root)
        {
            Console.WriteLine("== 8. 界面截图");
            string hostDir = Path.Combine(root, "host");
            AppPaths.DataDir = Path.Combine(root, "uidata");
            string realPrint = startPrint ?? RealLauncherFingerprint();
            string uiLd = Path.Combine(root, "ui-launcher", "LauncherData.xml");
            CopyOwnLauncher(uiLd);
            LauncherData.PathOverride = uiLd;
            if (!Directory.Exists(Path.Combine(hostDir, "Modules", "Coop")))
                MakeFakeModule(Path.Combine(hostDir, "Modules", "Coop"), "Coop", "v0.1.9");
            {
                var hg = GameLocator.Locate(hostDir);
                var hIdx = ModuleScanner.Scan(hg);
                var cp = PackBuilder.Build("Coop 联机", "房主小明", 1, hg, hIdx, CoopSupport.PresetOrder(hIdx, null),
                    new HashCache(Path.Combine(root, "ui-hash.json")), null, null);
                Directory.CreateDirectory(AppPaths.DataDir);
                Json.Save(AppPaths.PackFile, cp);
            }
            foreach (bool asHost in new[] { true, false })
            {
                var st = new Settings { Nick = asHost ? "房主小明" : "新加坡阿杰", IsHost = asHost, RoomName = "卡拉迪亚开黑", RoomSecret = "123456",
                    ConnMode = Settings.ModeEasyTier, KnownMods = new List<string>() };
                st.Save();
                using (var f = new MainForm(new string[0], hostDir))
                {
                    f.StartPosition = FormStartPosition.Manual;
                    f.Location = new Point(-3000, -3000);
                    f.ShowInTaskbar = false;
                    f.Show();
                    Application.DoEvents();
                    Check(FindCtl<Button>(f, b => b.AccessibleName == "最大化") != null &&
                        FindCtl<Button>(f, b => b.AccessibleName == "关闭") != null &&
                        FindCtl<Button>(f, b => b.Text == "下载完整包") != null &&
                        FindCtl<Button>(f, b => b.Text == "导入整合包") != null,
                        "窗口按钮、下载和导入入口可用");
                    Check(FindCtl<Button>(f, b => b.Text == "导出整合包文件…") != null && FindCtl<Button>(f, b => b.Text == "导出更新包…") != null,
                        "整合包页有「导出整合包文件…」和「导出更新包…」");
                    f.TestGameLabel("骑马与砍杀 2   v1.5.7    ·    23 个模块");
                    var tabs = FindTabs(f);
                    var toggle = FindCtl<CheckBox>(f, c => c.Name == "WallpaperEnabled");
                    if (File.Exists(Path.Combine(AppPaths.DataDir,"appearance","background.jpg")))
                    {
                        var opacity = FindCtl<Wallpaper.TransparencySlider>(f, c => c.Name == "WallpaperTransparency");
                        Check(toggle != null && opacity != null, "识别本机背景图片");
                        if (asHost)
                            Check(toggle.Checked && opacity.Value == 82 && opacity.Enabled, "首次启动默认开启，透明度 82%");
                        else
                        {
                            Check(!toggle.Checked && !opacity.Enabled && opacity.Value == 91 && f.Icon == Theme.AppIcon,
                                "重开后仍然关闭背景，保留透明度和盾牌图标");
                            toggle.Checked = true;
                            opacity.Value = 82;
                        }
                        Check(f.Icon != null && f.Icon != Theme.AppIcon, "使用照片任务栏图标");
                        using (var icon = f.Icon.ToBitmap())
                        {
                            bool solid = true;
                            for (int y = 0; y < icon.Height; y++)
                                for (int x = 0; x < icon.Width; x++) solid &= icon.GetPixel(x,y).A == 255;
                            Check(solid, "任务栏照片所有像素均完全不透明");
                        }
                    }
                    else Check(toggle == null, "无背景图保留默认布局");
                    if (asHost)
                    {
                        Check(f.BannerText.Contains("发现新装的模组"), "房主装了新模组（整合包里没有的）：顶上提醒「加进整合包并发布」");
                        f.CoopProbePaused = true;
                        string saves = SaveBackup.SavesDirOverride;
                        Directory.CreateDirectory(saves);
                        File.WriteAllText(Path.Combine(saves, "save004.sav"), new string('s', 300000));
                        File.WriteAllText(Path.Combine(saves, "save004.json"), "{\"players\":[]}");
                        File.SetLastWriteTimeUtc(Path.Combine(saves, "save004.sav"), DateTime.UtcNow.AddMinutes(-30));
                        f.ApplyCoopLocal(new CoopServerState { Save = "save004", Visibility = "public", Password = "123", Ready = true });
                        for (int k = 0; k < 50 && new SaveBackup().List().Count == 0; k++) { System.Threading.Thread.Sleep(100); Application.DoEvents(); }
                        var startPts = new SaveBackup().List();
                        Check(startPts.Count == 1 && startPts[0].Reason == "start" && startPts[0].HasJson, "房主开了 Coop 服务器：自动备份了开服前的存档（连同角色归属 .json）");
                        Check(f.CoopCardText.Contains("你的 Coop 服务器开好了") && f.CoopCardText.Contains("save004"), "房主开了 Coop 服务器：联机页显示「开好了」和存档名");
                        f.ApplyCoopLocal(new CoopServerState { Pid=12345, Save="save004", Ready=true, Modules=new[]{"Native","Coop"} });
                        Check(f.CoopCardText.Contains("客户端已退出") && f.LaunchCaptionForTest=="重开并重连", "只剩服务器时出现重连入口");
                        var rejoin = FindCtl<Button>(f, b=>b.Name=="RejoinLocalServer");
                        var normal = FindCtl<Button>(tabs.TabPages[0], b=>b.Text=="启动骑砍2");
                        Check(rejoin.Visible && rejoin.Enabled && normal.Visible && !normal.Enabled, "房主有独立重连按键");
                        f.ApplyCoopLocal(new CoopServerState { Pid=12345, Ready=true, InProcess=true, Modules=new[]{"Native","Coop","CoopChinese"} });
                        Check(rejoin.Enabled && f.CoopCardText.Contains("仅限直连") && !f.CoopCardText.Contains("没设密码"), "单窗服务器允许补开客户端，未知密码不当成空密码");
                        Shot(f,Path.Combine(root,"ui-direct-host.png"));
                        using (var prompt = MainForm.DirectJoinDialog(out var input))
                        {
                            prompt.StartPosition = FormStartPosition.Manual;
                            prompt.Location = new Point(-4000,-4000);
                            prompt.Show(f);
                            Check(input.UseSystemPasswordChar && input.Text.Length == 0 && prompt.CancelButton != null, "本机重连密码默认空白、遮挡、可取消");
                            Shot(prompt,Path.Combine(root,"ui-direct-prompt.png"));
                            prompt.Close();
                        }
                        f.ApplyCoopLocal(new CoopServerState { Pid=12345, Save="save004", Ready=true, HasClientOrLauncher=true, Modules=new[]{"Native","Coop"} });
                        Check(!rejoin.Enabled && normal.Enabled, "已有客户端时禁止重复重开");
                        Check(!f.CoopCardText.Contains("客户端已退出") && f.LaunchCaptionForTest=="启动骑砍2", "客户端已启动时重连入口复原");
                    }
                    else
                    {
                        var before = Json.Load<Modpack>(AppPaths.PackFile);
                        var after = Json.Deserialize<Modpack>(Json.Serialize(before));
                        after.Revision = before.Revision + 1;
                        var add1 = new PackMod { Id = "Bannerlord.Diplomacy", Name = "Diplomacy", Version = "v1.2.6", Hash = "d", Size = 4200000 };
                        var add2 = new PackMod { Id = "BetterTroops", Name = "Better Troops", Version = "v1.0.3", Hash = "b", Size = 900000 };
                        after.Mods.Add(add1); after.Mods.Add(add2);
                        after.LoadOrder.Add(add1.Id); after.LoadOrder.Add(add2.Id);
                        var plan = new SyncPlan { Pack = after };
                        foreach (var m in new[] { add1, add2 })
                        {
                            var mp = new ModPlan { Mod = m, State = ModState.Missing };
                            mp.Download.Add(new PackFile { P = "SubModule.xml", S = m.Size, H = m.Hash });
                            plan.Mods.Add(mp);
                        }
                        var hostInfo = new HostInfo { Nick = "房主小明", AppVersion = AppInfo.Version, GameVersion = "v1.5.7", HasPack = true, PackRevision = after.Revision,
                            CoopOpen = true, CoopReady = true, CoopSave = "save004", CoopVisibility = "public", CoopHasPassword = true, CoopPassword = "123" };
                        f.TestRoutes("[{\"ipv4\":\"10.126.126.1/24\",\"cost\":\"p2p\",\"lat_ms\":\"72.4\"},{\"ipv4\":\"10.126.126.37/24\",\"cost\":\"relay(2)\",\"lat_ms\":\"181\"}]");
                        var members = new List<MemberInfo>
                        {
                            new MemberInfo { Nick = "房主小明", Ip = "10.126.126.1", GameVersion = "v1.5.7", IsHost = true },
                            new MemberInfo { Nick = "新加坡阿杰", Ip = "10.126.126.20", GameVersion = "v1.5.7", LatencyMs = 40 },
                            new MemberInfo { Nick = "上海老王", Ip = "10.126.126.37", GameVersion = "v1.5.7", LatencyMs = 190 },
                        };
                        f.TestShowHost(hostInfo, plan, before, members);
                        Application.DoEvents();
                        Check(f.BannerText.Contains("新加了 Diplomacy、Better Troops") && f.BannerText.Contains("要下载 2 个模组"),
                            "房主加了模组：成员顶上提醒新加了啥、要下多少，有「一键同步」");
                        Check(f.CoopCardText.Contains("房主的 Coop 服务器开好了") && f.CoopCardText.Contains("Direct") && f.CoopCardText.Contains(EasyTier.HostIp),
                            "房主开了服务器：成员联机页显示怎么进（Direct 填 " + EasyTier.HostIp + "）");
                    }
                    Check(FindCtl<Button>(f, x => x.Text == "联机体检" && x.Visible) != null, (asHost ? "房主" : "成员") + "的「Coop 房间」卡片里有「联机体检」");
                    Check((FindCtl<Button>(f, x => x.Text == "存档备份" && x.Visible) != null) == asHost, asHost ? "房主有「存档备份」按钮" : "成员没有「存档备份」按钮");
                    Check((FindCtl<Button>(f, x => x.Text == "服务器设置" && x.Visible) != null) == asHost, asHost ? "房主有「服务器设置」按钮" : "成员没有「服务器设置」按钮");
                    {
                        // 在真实窗口里把体检跑一遍（测试环境：没开组网，所以会有红叉，但不能出错）
                        var task = System.Threading.Tasks.Task.Run(() => f.RunCheckup());
                        for (int k = 0; k < 300 && !task.IsCompleted; k++) { System.Threading.Thread.Sleep(30); Application.DoEvents(); }
                        Check(task.IsCompleted && !task.IsFaulted && task.Result.Count >= 3,
                            "在窗口里跑联机体检不出错：" + (task.IsFaulted ? task.Exception.InnerException.Message : Checkup.Summary(task.Result)));
                    }
                    for (int t = 0; t < tabs.TabCount; t++)
                    {
                        if (!asHost && t > 1) continue;
                        tabs.SelectedIndex = t;
                        for (int k = 0; k < 5; k++) Application.DoEvents();
                        using (var bmp = new Bitmap(f.Width, f.Height))
                        {
                            f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                            string png = Path.Combine(root, $"ui-{(asHost ? "host" : "member")}-tab{t + 1}.png");
                            bmp.Save(png, ImageFormat.Png);
                            Console.WriteLine("  截图：" + png);
                        }
                    }
                    LayoutTests(f, tabs, root, asHost);
                    if (asHost && toggle != null)
                    {
                        var opacity = FindCtl<Wallpaper.TransparencySlider>(f, c => c.Name == "WallpaperTransparency");
                        opacity.Value = 65;
                        var icon = f.Icon;
                        var panel = toggle.Parent;
                        void CheckPanel(string state)
                        {
                            Application.DoEvents();
                            using (var frame = new Bitmap(panel.Width, panel.Height))
                            {
                                using (var g = Graphics.FromImage(frame)) g.Clear(Color.Black);
                                panel.DrawToBitmap(frame, panel.ClientRectangle);
                                frame.Save(Path.Combine(root, "appearance-" + state + ".png"), ImageFormat.Png);
                                Check(frame.GetPixel(toggle.Left+toggle.Width/2,toggle.Top+UiMetrics.Px(4)).ToArgb() == Theme.Rail.ToArgb() &&
                                    frame.GetPixel(opacity.Left+opacity.Width/2,opacity.Top+UiMetrics.Px(4)).ToArgb() == Theme.Rail.ToArgb(),
                                    "开关和滑条使用侧栏底色 " + state);
                            }
                        }
                        toggle.Focus();
                        CheckPanel("on");
                        opacity.Focus();
                        opacity.Value = 95;
                        CheckPanel("max");
                        opacity.Value = 91;
                        toggle.Checked = false;
                        CheckPanel("off");
                        Check(!opacity.Enabled && f.Icon == Theme.AppIcon, "关闭照片恢复原图标");
                        tabs.SelectedIndex = 0;
                        Shot(f, Path.Combine(root, "ui-background-off.png"));
                        toggle.Checked = true;
                        Check(opacity.Enabled && opacity.Value == 91 && f.Icon == icon, "重开背景保留透明度和原彩图标");
                        toggle.Checked = false;
                    }
                    if (!asHost)
                    {
                        f.OfferHostUpdate(new HostInfo { Nick = "房主小明", AppVersion = "9.9.9", AppSha256 = "abc" }, true);
                        Application.DoEvents();
                        Check(f.BannerText.Contains("房主的助手是 v9.9.9") && f.UpdateButtonText == "更新到 v9.9.9",
                            "房主的助手比你新：提示「从房主那里更新」，顶上按钮变成「更新到 v9.9.9」");
                        tabs.SelectedIndex = 0;
                        Shot(f, Path.Combine(root, "ui-member-update.png"));

                        var ci = DemoMemberCheckup();
                        using (var cf = new CheckupForm("成员 上海老王", () => Checkup.Evaluate(ci)) { StartPosition = FormStartPosition.Manual, Location = new Point(-3000, -3000), ShowInTaskbar = false })
                        {
                            bool done = false;
                            cf.Finished += () => done = true;
                            cf.Show();
                            for (int k = 0; k < 200 && !done; k++) { System.Threading.Thread.Sleep(20); Application.DoEvents(); }
                            Check(done && cf.SummaryText.StartsWith("发现 2 个问题"), "体检窗口：" + cf.SummaryText);
                            Shot(cf, Path.Combine(root, "ui-checkup.png"));
                        }
                    }
                    if (asHost)
                    {
                        // 界面上点一次「单机模组」再点回「Coop 联机」（写的是副本）
                        tabs.SelectedIndex = 2;
                        var rbSingle = FindCtl<RadioButton>(f, r => r.Text == "单机模组");
                        var rbOnline = FindCtl<RadioButton>(f, r => r.Text == "Coop 联机");
                        Check(rbSingle != null && rbOnline != null, "启动游戏页有「Coop 联机 / 单机模组」切换");
                        var ownSel = LauncherData.Selected(uiLd);
                        Check(rbSingle.Checked && !rbOnline.Checked, "第一次打开：启动器里是你自己的勾选，所以显示「单机模组」");
                        rbOnline.Checked = false; rbOnline.Checked = true;   // 默认就是联机：再点一次，确保写进去
                        Application.DoEvents();
                        Check(LauncherData.Selected(uiLd).Any(CoopSupport.IsCoop) && LauncherData.IsHelperState(uiLd), "界面点「Coop 联机」：启动器副本只勾官方模块和 Coop");
                        Shot(f, Path.Combine(root, "ui-host-tab3-coop.png"));
                        rbSingle.PerformClick();
                        Application.DoEvents();
                        Check(LauncherData.Selected(uiLd).SequenceEqual(ownSel, StringComparer.OrdinalIgnoreCase), $"界面点「单机模组」：恢复成原来的 {ownSel.Count} 个模块");
                        Shot(f, Path.Combine(root, "ui-host-tab3-single.png"));
                        FindCtl<Button>(f, x => x.Text == "Coop 中英对照" && x.Visible)?.PerformClick();
                        Application.DoEvents();
                        var gf = Application.OpenForms.Cast<Form>().FirstOrDefault(x => x.Text == "Coop 界面中英对照");
                        Check(gf != null && FindCtl<TextBox>(gf, x => x.Text.Contains("Host Co-op Sandbox") && x.Text.Contains("开房")) != null, "「Coop 中英对照」能打开，里面有开房、加入、报错的对照");
                        if (gf != null) { Shot(gf, Path.Combine(root, "ui-coop-glossary.png")); gf.Close(); }

                        // 存档备份窗口：再造两份「游戏里存档」的备份
                        var bk = new SaveBackup();
                        foreach (var (name, ago) in new[] { ("saveauto2", 20), ("saveauto3", 10) })
                        {
                            string sp = Path.Combine(SaveBackup.SavesDirOverride, name + ".sav");
                            File.WriteAllText(sp, new string('a', 280000 + ago));
                            File.WriteAllText(Path.ChangeExtension(sp, ".json"), "{}");
                            File.SetLastWriteTimeUtc(sp, DateTime.UtcNow.AddMinutes(-ago));
                            bk.Backup(name, "game");
                        }
                        tabs.SelectedIndex = 0;
                        for (int k = 0; k < 5; k++) Application.DoEvents();
                        FindCtl<Button>(f, x => x.Text == "存档备份" && x.Visible)?.PerformClick();
                        for (int k = 0; k < 5; k++) Application.DoEvents();
                        var bf = Application.OpenForms.OfType<SaveBackupForm>().FirstOrDefault();
                        Check(bf != null && bf.Count == 3, "「存档备份」窗口列出了 3 份备份");
                        if (bf != null) { Shot(bf, Path.Combine(root, "ui-backups.png")); bf.Close(); }
                    }
                    f.Close();
                }
            }
            LauncherData.PathOverride = null;
            Check(RealLauncherFingerprint() == realPrint, "测试全程没碰你真实的官方启动器设置（和它的备份文件）");
            Check(realBackupExisted || !Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Mount and Blade II Bannerlord", "CalradiaLink_SaveBackups")),
                "测试全程没往你真实的文档里写存档备份");
            {
                string rc = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Mount and Blade II Bannerlord", "CoopData", "mod-config.json");
                Check((File.Exists(rc) ? Sha256File(rc) : "") == realCoopCfgPrint, "测试全程没碰你真实的 Coop 配置文件");
            }

            Console.WriteLine(failures == 0 ? "\n全部通过" : $"\n有 {failures} 项失败");
            return failures == 0 ? 0 : 1;
        }

        // Use a separate test process and a simulated menu. Never start Bannerlord or join a live server.
        const string DummyPassword = "本机 a b / 42";
        sealed class TestMenu : IDisposable
        {
            public TestMenu() {}
            public string Ip { get; set; }
            public string Password { get; set; }
            public void ActionConnect()
            {
                if (Ip != "127.0.0.1:4200" || Password != DummyPassword) throw new InvalidOperationException();
            }
            public void Dispose() {}
        }

        static int RejoinTestChild()
        {
            string id = Environment.GetEnvironmentVariable(ClientRejoin.RequestId);
            if (CoopChinese.LocalRejoin.TakeRequest() == null || CoopChinese.LocalRejoin.TakeRequest() != null) return 2;
            using (var invitation = CoopChinese.LocalRejoin.Receive(id))
            {
                if (invitation == null) return 3;
                CoopChinese.LocalRejoin.Connect(typeof(TestMenu), invitation.Value);
                invitation.Acknowledge();
            }
            return 0;
        }

        static void RejoinTests(string realGame, string root)
        {
            string row = " INF Source] [MovementRate] profile=\"Battle\" controllers=2 agents=537 receiverCapHz=60 peerCapHz=10 peerCapSource=PRIVATE_VALUE fps=74.9 receiverQueueMs=18.5 ";
            var report = BattleCheck.Analyze(new[] {"[(1) 23:59:59" + row, "[(1) 00:00:00" + row, "[(1) 00:00:01" + row.Replace("controllers=2","controllers=1")});
            Check(report != null && report.Level == CheckLevel.Warn && report.Detail.Contains("10 Hz") && !report.ToString().Contains("PRIVATE_VALUE") && report.Detail.Contains("2 次采样"), "跨午夜的多人低频采样，排除单人和对端标识");
            var next = BattleCheck.Analyze(new[] {"[(1) 05:01:14" + row, "[(1) 05:01:15" + row, "[(1) 05:25:00" + row.Replace("peerCapHz=10","peerCapHz=null")});
            Check(next != null && next.Level == CheckLevel.Info && next.Detail.Contains("1 次采样") && BattleCheck.Analyze(new[] { row, "" }) == null, "不同场次不混合，缺少对端采样不误报");
            var localGame = GameLocator.Locate(realGame);
            if (localGame != null) Console.WriteLine(BattleCheck.Read(localGame.BinDir)?.ToString());
            const string order = "_MODULES_*Bannerlord.Harmony*Native*Sandbox*Coop*CoopChinese*_MODULES_";
            var s = CoopServerState.Parse("game /singleplayer /server " + order + " /coopsave \"test game\" /coopowner 11 /cooppassword \"" + DummyPassword + "\"");
            var g = new GameInfo { Dir = Path.GetFullPath(".") };
            var patch = new ModuleInfo { Id="CoopChinese", Version="v1.3.0" };
            var idx = new ModuleIndex(new List<ModuleInfo> { patch });
            Directory.CreateDirectory(root);
            const int directPid = 45556;
            string marker = Path.Combine(root, "host-marker.log");
            string evidence = File.Exists(marker) ? File.ReadAllText(marker) :
                "[(45556) 20:50:41 INF Coop.Core.Server.CoopServer] Server listening on UDP port 4200";
            string dir = Path.Combine(root, "host-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string command = "game /singleplayer " + order;
            Check(CoopServerProbe.Detect(command, directPid, true, dir)==null, "客户端只占用端口不当作服务器");
            File.WriteAllText(Path.Combine(dir,"Coop_client.log"), evidence);
            Check(CoopServerProbe.Detect(command, directPid, false, dir)==null &&
                CoopServerProbe.Detect(command, 12, true, dir)==null &&
                CoopServerProbe.Detect("game /singleplayer _MODULES_*Native*_MODULES_", directPid, true, dir)==null,
                "端口释放、其他进程或缺少 Coop 时不误判");
            var direct = CoopServerProbe.Detect(command, directPid, true, dir);
            Check(direct != null && direct.InProcess && direct.CanReopen && direct.Password==null &&
                ClientRejoin.Mode(direct,idx)==JoinMode.Manual, "单窗开服时识别当前进程与端口，旧补丁手动连接");
            var steam = new GameInfo { Dir=g.Dir, SteamLibrary=g.Dir };
            string oldApp=Environment.GetEnvironmentVariable("SteamAppId"), oldGame=Environment.GetEnvironmentVariable("SteamGameId");
            try
            {
                Environment.SetEnvironmentVariable("SteamAppId","480");
                Environment.SetEnvironmentVariable("SteamGameId","480");
                var launch=GameLauncher.Prepare(steam, "Bannerlord.exe", command);
                var reopen=ClientRejoin.Prepare(steam,direct,JoinMode.Companion);
                Check(new[]{launch,reopen}.All(i=>i.EnvironmentVariables["SteamAppId"]=="261550" && i.EnvironmentVariables["SteamGameId"]=="261550") &&
                    Environment.GetEnvironmentVariable("SteamAppId")=="480" &&
                    GameLauncher.Prepare(g,"Bannerlord.exe",command).EnvironmentVariables["SteamAppId"]==null,
                    "启动和重连都隔离助手的 Steam 480，保留助手自身身份");
            }
            finally
            {
                Environment.SetEnvironmentVariable("SteamAppId",oldApp);
                Environment.SetEnvironmentVariable("SteamGameId",oldGame);
            }
            s.Pid = 10;
            Check(!s.CanReopen && s.Modules.Length==5 && s.Password==DummyPassword, "加载中不重开，参数解析正确");
            s.Ready = true;
            Check(s.CanReopen && ClientRejoin.Mode(s, idx)==JoinMode.Manual, "旧版有密码时明确提示手动加入");
            s.HasClientOrLauncher = true;
            Check(!s.CanReopen, "客户端或官方启动器存在时不重复启动");
            s.HasClientOrLauncher = false;
            patch.Version = "v1.3.4";
            Check(ClientRejoin.Mode(direct,idx)==JoinMode.Companion && ClientRejoin.Prepare(steam,direct,JoinMode.Companion).Arguments=="/singleplayer "+order,
                "单窗口新版中文补丁走本机连接，客户端参数只含当前房间模组");
            Check(ClientRejoin.Mode(s, idx)==JoinMode.Companion && ClientRejoin.Prepare(g,s,JoinMode.Companion).Arguments=="/singleplayer "+order,
                "带密码时只传模组顺序，无密码、存档、开服参数");
            s.Password = "";
            patch.Version = "v1.3.0";
            Check(ClientRejoin.Mode(s, idx)==JoinMode.Native && ClientRejoin.Prepare(g,s,JoinMode.Native).Arguments.EndsWith(" /autoconnect 127.0.0.1:4200"),
                "无密码旧版使用 COOP 自带自动加入");
            Check(ClientRejoin.ParseModules(order.Replace("Coop*","Coop*Coop*")).Length==0 &&
                  ClientRejoin.ParseModules(order.Replace("Native","foo")).Length==0 &&
                  ClientRejoin.ParseModules(order.Replace("Sandbox","a /server")).Length==0 &&
                  ClientRejoin.ParseModules("").Length==0, "缺失、重复或非法模组参数不能启动");
            var child = new ProcessStartInfo(Application.ExecutablePath, "--rejoin-test-child") { UseShellExecute=false, CreateNoWindow=true };
            bool result = ClientRejoin.StartWithBridge(child, () => DummyPassword, TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
            Check(result && !child.Arguments.Contains(DummyPassword) && !child.EnvironmentVariables.Values.Cast<string>().Contains(DummyPassword),
                "独立进程仅接收一次本机连接请求，正确传入直连菜单，命令行及环境变量不含密码");
            Check(!ClientRejoin.StartWithBridge(child, () => null, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult(),
                "服务器已经变化时不交付连接信息");
            var real = GameLocator.Locate(realGame);
            var current = real == null ? null : CoopServerProbe.Find(real);
            if (current != null)
                Console.WriteLine($"只读检测：服务器 {current.Pid}，就绪 {current.Ready}，模组 {current.Modules.Length}，检测到其他窗口 {current.HasClientOrLauncher}，允许重开 {current.CanReopen}");
        }

        /// <summary>Coop 通道：认出 Coop 服务器进程、看端口、整合包改动说明。</summary>
        static void CoopChannelSteps(string root)
        {
            Console.WriteLine("== 4d. Coop 通道和加模组提醒");
            string exe = "\"C:\\Program Files (x86)\\Steam\\steamapps\\common\\Mount & Blade II Bannerlord\\bin\\Win64_Shipping_Client\\Bannerlord.exe\"";
            var st = CoopServerState.Parse(exe + " /singleplayer /server _MODULES_*Native*Coop*_MODULES_ /coopsave save004 /coopowner 67384 /coopvisibility public /cooppassword \"a b\"");
            Check(st != null && st.Save == "save004" && st.Visibility == "public" && st.Password == "a b", "从命令行认出 Coop 服务器：存档、可见范围、带空格的密码");
            Check(CoopServerState.Parse(exe + " /singleplayer _MODULES_*Native*Coop*_MODULES_") == null, "普通的游戏进程不会被当成服务器");
            var st2 = CoopServerState.Parse(exe + " /singleplayer /server /coopsave save007 /coopvisibility none");
            Check(st2 != null && st2.Password == "" && st2.VisibilityText.Contains("不公开"), "没密码、不公开的服务器也能认出来");

            using (var u = new System.Net.Sockets.UdpClient(0))
            {
                int port = ((System.Net.IPEndPoint)u.Client.LocalEndPoint).Port;
                var ports = CoopServerProbe.UdpPorts(Process.GetCurrentProcess().Id);
                Check(ports.Contains(port), $"能看到进程在监听的 UDP 端口（测试端口 {port}，用来判断服务器开好没）");
            }
            var t0 = Stopwatch.StartNew();
            var none = CoopServerProbe.Find(GameLocator.Locate(Path.Combine(root, "host")));
            Check(none == null, $"假游戏目录下没有 Coop 服务器（查一次 {t0.ElapsedMilliseconds} ms）");

            var a = new Modpack { Revision = 1, LoadOrder = { "Native", "Harmony", "Old" } };
            a.Mods.Add(new PackMod { Id = "Harmony", Name = "Harmony", Version = "v2.2", Hash = "h1" });
            a.Mods.Add(new PackMod { Id = "Old", Name = "旧模组", Version = "v1", Hash = "o1" });
            var b = new Modpack { Revision = 2, LoadOrder = { "Native", "Harmony", "Diplomacy" } };
            b.Mods.Add(new PackMod { Id = "Harmony", Name = "Harmony", Version = "v2.3", Hash = "h2" });
            b.Mods.Add(new PackMod { Id = "Diplomacy", Name = "外交", Version = "v1.2", Hash = "d1" });
            var d = PackDiff.Compare(a, b);
            string text = d.Describe();
            Check(d.Added.Count == 1 && d.Removed.Count == 1 && d.Updated.Count == 1, "整合包改动：新加 1、更新 1、去掉 1");
            Check(text.Contains("新加了 外交") && text.Contains("Harmony（v2.2 → v2.3）") && text.Contains("去掉了 旧模组"), "改动说明：" + text);
            var same = PackDiff.Compare(a, a);
            Check(same.IsEmpty, "同一版没有改动");
            var order = new Modpack { Revision = 2, LoadOrder = { "Native", "Old", "Harmony" }, Mods = a.Mods };
            Check(PackDiff.Compare(a, order).Describe() == "调整了加载顺序", "只改顺序时说「调整了加载顺序」");
        }

        static bool realBackupExisted;
        static string realCoopCfgPrint;

        static string Sha256File(string path)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            using (var fs = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(fs));
        }

        /// <summary>测试用的 Coop 配置：带 BOM、CRLF、注释、一项被注释掉、字符串里有 //。</summary>
        static void WriteFakeCoopConfig(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string t = string.Join("\r\n", new[]
            {
                "{",
                "  // 测试用配置，注释里有网址 https://example.com//x",
                "  \"difficulty\": {",
                "    // 玩家受到的伤害",
                "    \"playerReceivedDamage\": \"VeryEasy\",",
                "    \"combatAIDifficulty\": \"VeryEasy\",",
                "    // \"clanMemberDeathChance\": \"VeryEasy\",",
                "    \"battleDeath\": \"VeryEasy\",",
                "    \"birthAndDeath\": true,",
                "  },",
                "  \"modOptions\": {",
                "    \"note\": \"a//b\",",
                "    \"battleSize\": 1000,",
                "    \"smithingStaminaRecoveryMultiplier\": 0.6,",
                "    \"preferredBattleHosts\": [],",
                "  }",
                "}",
                "",
            });
            File.WriteAllBytes(path, new byte[] { 0xEF, 0xBB, 0xBF }.Concat(new System.Text.UTF8Encoding(false).GetBytes(t)).ToArray());
        }

        /// <summary>Coop 服务器设置：读、只改值、注释格式不动、加回被注释掉的项、坏文件不写。</summary>
        static void CoopSettingsSteps(string root)
        {
            Console.WriteLine("== 4h. Coop 服务器设置");
            string path = Path.Combine(root, "cfgtest", "mod-config.json");
            WriteFakeCoopConfig(path);
            var orig = File.ReadAllBytes(path);
            var cf = CoopConfigFile.Load(path);
            Check(cf.Get("combatAIDifficulty") == "\"VeryEasy\"" && cf.Get("battleSize") == "1000" && cf.Get("birthAndDeath") == "true" && cf.Get("clanMemberDeathChance") == null,
                "读 Coop 配置：认得出字符串、数字、开关；被 // 注释掉的项算没写");
            cf.Set("battleDeath", "difficulty", "\"Easy\"");
            cf.Set("clanMemberDeathChance", "difficulty", "\"Realistic\"");
            cf.Set("battleSize", "modOptions", "600");
            cf.Save();
            var raw = File.ReadAllBytes(path);
            string txt = new System.Text.UTF8Encoding(false).GetString(raw, 3, raw.Length - 3);
            var re = CoopConfigFile.Load(path);
            Check(re.Get("battleDeath") == "\"Easy\"" && re.Get("clanMemberDeathChance") == "\"Realistic\"" && re.Get("battleSize") == "600" && re.Get("combatAIDifficulty") == "\"VeryEasy\"",
                "改了三项（其中一项原来被注释掉，加回 difficulty 里），别的没动");
            int iDiff = txt.IndexOf("\"difficulty\""), iMod = txt.IndexOf("\"modOptions\""), iNew = txt.IndexOf("\"clanMemberDeathChance\": \"Realistic\"");
            Check(raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF && !txt.Replace("\r\n", "").Contains("\n") && txt.Contains("// \"clanMemberDeathChance\": \"VeryEasy\",")
                  && txt.Contains("https://example.com//x") && txt.Contains("\"note\": \"a//b\"") && iNew > iDiff && iNew < iMod,
                "保存后 BOM、CRLF 换行、注释、字符串里的 // 都原样保留");
            Check(File.Exists(path + ".before-calradialink") && File.ReadAllBytes(path + ".before-calradialink").SequenceEqual(orig), "第一次保存前留了一份原来的文件（.before-calradialink）");

            // 坏文件：不写
            string bad = Path.Combine(root, "cfgtest", "bad.json");
            File.WriteAllText(bad, "{ \"difficulty\": {\r\n    \"battleDeath\": \"VeryEasy\",\r\n  ");
            var badBytes = File.ReadAllBytes(bad);
            var bc = CoopConfigFile.Load(bad);
            bc.Set("battleDeath", "difficulty", "\"Easy\"");
            bool threw = false;
            try { bc.Save(); } catch { threw = true; }
            Check(threw && File.ReadAllBytes(bad).SequenceEqual(badBytes), "配置文件本来就坏了：拒绝保存，文件不动");
            string dup = Path.Combine(root, "cfgtest", "dup.json");
            File.WriteAllText(dup, "{ \"a\": {\n  \"battleSize\": 1,\n  \"battleSize\": 2\n} }");
            threw = false;
            try { CoopConfigFile.Load(dup).Set("battleSize", "a", "3"); } catch { threw = true; }
            Check(threw, "同一个设置出现两次：不乱改");
            Check(CoopConfigFile.Load(Path.Combine(root, "cfgtest", "没有.json")) == null, "还没有配置文件（没开过 Coop 服务器）：返回空，不出错");

            // 窗口
            string uiPath = CoopConfigFile.PathOverride;
            WriteFakeCoopConfig(uiPath);
            using (var form = new CoopSettingsForm(CoopConfigFile.Load(), () => true) { StartPosition = FormStartPosition.Manual, Location = new Point(-3000, -3000), ShowInTaskbar = false })
            {
                form.Show();
                for (int k = 0; k < 5; k++) Application.DoEvents();
                form.SetValue("combatAIDifficulty", "\"Realistic\"");
                form.SetValue("battleDeath", "\"Easy\"");
                var ch = form.SaveChanges();
                var after = CoopConfigFile.Load();
                Check(ch.Count == 2 && ch.Contains("英雄战死：非常简单：所有英雄都不会战死 → 简单：只有玩家不会战死")
                      && after.Get("combatAIDifficulty") == "\"Realistic\"" && after.Get("battleDeath") == "\"Easy\"" && after.Get("clanMemberDeathChance") == null,
                    "设置窗口：只写改过的项（" + string.Join("；", ch) + "）");
                Check(form.SaveChanges().Count == 0, "设置窗口：没改动就不写文件");
                var reduce = (Button)form.Controls.Find("ReduceBattleSize", true).Single();
                var previous = Sha256File(uiPath);
                reduce.PerformClick();
                Check(!reduce.Enabled && previous == Sha256File(uiPath) && form.SaveChanges().Count == 1 && CoopConfigFile.Load().Get("battleSize") == "300", "战斗规模快捷调整只在点保存时生效");
                form.SetValue("battleSize", "200");
                Check(!reduce.Enabled, "小规模时不自动增加人数");
                form.SetValue("battleSize", "300");
                var configHash=Sha256File(uiPath);
                form.PlayerRate.SelectedIndex=2;
                form.SoldierRate.SelectedIndex=3;
                form.IncludeClan.Checked=true;
                Check(form.SaveChanges().Count==1 && Sha256File(uiPath)==configHash,"倍率单独保存，原始服务器配置不变");
                string xpFile=Path.Combine(Path.GetDirectoryName(uiPath),"CoopChinese.json");
                var r=CalradiaProgression.XpSettings.Load(xpFile);
                Check(r.PlayerXpRate==3 && r.TroopXpRate==5 && r.IncludeClanHeroes,"经验倍率和家族选项正确");
                Shot(form, Path.Combine(root, "ui-coop-settings.png"));
                r.PlayerXpRate=2;
                r.Save(xpFile);
                form.PlayerRate.SelectedIndex=4;
                bool conflict=false;
                try { form.SaveChanges(); } catch(IOException) { conflict=true; }
                Check(conflict && CalradiaProgression.XpSettings.Load(xpFile).PlayerXpRate==2,"保留在控制台刚改过的倍率");
            }
            using (var form = new CoopSettingsForm(null, () => false) { StartPosition = FormStartPosition.Manual, Location = new Point(-3000, -3000), ShowInTaskbar = false })
            {
                form.Show();
                Application.DoEvents();
                Check(FindCtl<Button>(form, x => x.Text == "保存") is Button b && !b.Enabled, "还没有配置文件时：窗口能打开，提示先开一次服务器，「保存」是灰的");
            }
        }

        /// <summary>界面截图用的成员体检：大部分正常，走中继、模式和端口有问题。</summary>
        static CheckupInput DemoMemberCheckup() => new CheckupInput
        {
            IsHost = false, Mode = Settings.ModeEasyTier, GameVersion = "v1.5.7", CoopCopies = 1, CoopVersion = "v0.1.9", PackHasCoop = true, PackCoopVersion = "v0.1.9",
            PlaySingle = true, Connected = true, EtInstalled = true, EtRunning = true, IsAdmin = true, MyIp = "10.126.126.37",
            Routes = new Dictionary<string, (bool, int)> { [EasyTier.HostIp] = (false, 186) },
            HelperLatencyMs = 191, DirectAddress = EasyTier.HostIp, CoopPortTested = true, CoopPortMs = -1, CoopPortError = "没有回应（被防火墙挡了，或者网络不通）",
            Host = new HostInfo { Nick = "房主小明", GameVersion = "v1.5.7", AppVersion = AppInfo.Version, CoopOpen = true, CoopReady = true, CoopSave = "save004" },
            Plan = new SyncPlan(),
        };

        /// <summary>联机体检（规则、UDP 探测、防火墙读取）和存档备份（备份、去重、保留 10 份、恢复、打包）。</summary>
        static void CheckupAndBackupSteps(string root, string realGame)
        {
            Console.WriteLine("== 4f. 联机体检");
            // Coop 端口探测：假的 LiteNetLib 服务器（收到连接请求就回「协议不对」）
            using (var fake = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0)))
            {
                int port = ((System.Net.IPEndPoint)fake.Client.LocalEndPoint).Port;
                var th = new System.Threading.Thread(() =>
                {
                    try
                    {
                        var ep = new System.Net.IPEndPoint(System.Net.IPAddress.Any, 0);
                        var d = fake.Receive(ref ep);
                        if (d.Length > 0 && d[0] == 5) fake.Send(new byte[] { 15 }, 1, ep);
                    }
                    catch { }
                }) { IsBackground = true };
                th.Start();
                int ms = CoopPortProbe.Probe("127.0.0.1", port, 2000, out var err);
                Check(ms >= 0, $"Coop 端口探测：服务器回了「协议不对」就算通（{ms} ms）");
            }
            using (var silent = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0)))
            {
                int port = ((System.Net.IPEndPoint)silent.Client.LocalEndPoint).Port;
                var sw = Stopwatch.StartNew();
                int ms = CoopPortProbe.Probe("127.0.0.1", port, 1500, out var err);
                Check(ms < 0 && err.Contains("没有回应"), $"端口开着但不回应：判断为被挡（{err}，{sw.ElapsedMilliseconds} ms）");
            }
            {
                int closedPort;
                using (var tmp = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0))) closedPort = ((System.Net.IPEndPoint)tmp.Client.LocalEndPoint).Port;
                var sw = Stopwatch.StartNew();
                int ms = CoopPortProbe.Probe("127.0.0.1", closedPort, 3000, out var err);
                Check(ms < 0 && err.Contains("没有程序在听") && sw.ElapsedMilliseconds < 1500, $"端口没开：马上知道（{err}，{sw.ElapsedMilliseconds} ms）");
            }
            // 用 Coop 自带的 LiteNetLib（只读加载）起一个真的服务器试试
            string lnl = Path.Combine(realGame ?? "", "Modules", "Coop", "bin", "Win64_Shipping_Client", "LiteNetLib.dll");
            if (File.Exists(lnl))
            {
                try
                {
                    var asm = System.Reflection.Assembly.LoadFrom(lnl);
                    var listener = Activator.CreateInstance(asm.GetType("LiteNetLib.EventBasedNetListener"));
                    var mt = asm.GetType("LiteNetLib.NetManager");
                    var ctor = mt.GetConstructors().First();
                    var cargs = new object[ctor.GetParameters().Length];
                    cargs[0] = listener;
                    var mgr = ctor.Invoke(cargs);
                    int port = 0;
                    using (var tmp = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0))) port = ((System.Net.IPEndPoint)tmp.Client.LocalEndPoint).Port;
                    bool started = (bool)mt.GetMethod("Start", new[] { typeof(int) }).Invoke(mgr, new object[] { port });
                    int ms = CoopPortProbe.Probe("127.0.0.1", port, 3000, out var err);
                    mt.GetMethod("Stop", Type.EmptyTypes).Invoke(mgr, null);
                    Check(started && ms >= 0, $"用 Coop 自带的 LiteNetLib {asm.GetName().Version} 起服务器：探测能连上（{ms} ms）" + (ms < 0 ? "：" + err : ""));
                }
                catch (Exception ex) { Check(false, "LiteNetLib 探测出错：" + ex.Message); }
            }
            else Console.WriteLine("    （没找到 Coop 的 LiteNetLib.dll，跳过真服务器探测）");

            var fw = FirewallRules.Inspect(Path.Combine(root, "不存在的程序.exe"));
            Check(fw != null && fw.Value.blocks.Count == 0 && !fw.Value.allowed, "能读 Windows 防火墙规则（不需要管理员），不存在的程序没有规则");

            // 体检规则
            var good = DemoMemberCheckup();
            good.PlaySingle = false; good.CoopPortMs = 35; good.CoopPortError = null; good.Routes[EasyTier.HostIp] = (true, 72);
            var gr = Checkup.Evaluate(good);
            Check(gr.All(x => x.Level != CheckLevel.Fail && x.Level != CheckLevel.Warn) && Checkup.Summary(gr) == "一切正常", "体检：一切正常时没有红叉 → " + Checkup.Summary(gr));
            var bad = DemoMemberCheckup();
            bad.CoopVersion = "v0.1.8";
            var br = Checkup.Evaluate(bad);
            var fails = br.Where(x => x.Level == CheckLevel.Fail).Select(x => x.Title).ToList();
            Check(fails.Contains("Coop") && fails.Contains("模组模式") && fails.Contains("Coop 端口") && br.Any(x => x.Title == "到房主的线路" && x.Detail.StartsWith("走中继")),
                "体检：认出 Coop 版本不同、还在单机模式、端口不通、走中继 → " + string.Join("、", fails));
            var hostIn = new CheckupInput { IsHost = true, Mode = Settings.ModeEasyTier, GameVersion = "v1.5.7", CoopCopies = 1, CoopVersion = "v0.1.9", Connected = true,
                EtInstalled = true, EtRunning = true, IsAdmin = true, MyIp = EasyTier.HostIp, FirewallBlocks = new List<string> { "bannerlord.exe" },
                LocalServer = new CoopServerState { Save = "save004", Ready = true }, CoopPortTested = true, CoopPortMs = 1,
                Members = new List<MemberInfo> { new MemberInfo { Nick = "上海老王", Ip = "10.126.126.37" } }, Routes = new Dictionary<string, (bool, int)> { ["10.126.126.37"] = (false, 260) } };
            var hr = Checkup.Evaluate(hostIn);
            Check(hr.Any(x => x.Title == "防火墙" && x.Level == CheckLevel.Fail) && hr.Any(x => x.Title == "到 上海老王" && x.Level == CheckLevel.Warn),
                "体检（房主）：认出防火墙阻止规则、哪个成员线路差");
            var noGame = Checkup.Evaluate(new CheckupInput());
            Check(noGame.Count == 1 && noGame[0].Level == CheckLevel.Fail, "体检：没找到游戏时只报这一条");

            Console.WriteLine("== 4g. 存档自动备份");
            string saves = Path.Combine(root, "bk-saves"), bkRoot = Path.Combine(root, "bk-root");
            Directory.CreateDirectory(saves);
            var sb = new SaveBackup(saves, bkRoot);
            string sav = Path.Combine(saves, "save004.sav");
            File.WriteAllText(sav, "v1");
            File.WriteAllText(Path.Combine(saves, "save004.json"), "{\"players\":1}");
            File.SetLastWriteTimeUtc(sav, DateTime.UtcNow.AddMinutes(-60));
            var p1 = sb.Backup("save004", "start");
            Check(p1 != null && File.Exists(p1.SavPath) && File.Exists(p1.JsonPath), "开服时备份：.sav 和 .json 一起备份");
            Check(sb.Backup("save004", "game") == null, "存档没变就不重复备份");
            var since = DateTime.UtcNow.AddMinutes(-5);
            File.WriteAllText(Path.Combine(saves, "saveauto1.sav"), "auto");
            File.SetLastWriteTimeUtc(Path.Combine(saves, "saveauto1.sav"), DateTime.UtcNow.AddMinutes(-1));
            File.WriteAllText(Path.Combine(saves, "saveauto2.sav"), "writing");   // 刚写，还没写完
            File.WriteAllText(Path.Combine(saves, "old.sav"), "old");
            File.SetLastWriteTimeUtc(Path.Combine(saves, "old.sav"), DateTime.UtcNow.AddDays(-3));
            var changed = sb.BackupChangedSince(since, "game");
            Check(changed.Count == 1 && changed[0].Save == "saveauto1", "开服后改过的存档（Coop 自动存档）会备份；刚在写的等下次；开服前的旧存档不动");
            for (int n = 0; n < 12; n++)
            {
                File.WriteAllText(sav, "v" + (n + 2));
                File.SetLastWriteTimeUtc(sav, DateTime.UtcNow.AddMinutes(-50 + n));
                sb.Backup("save004", "game");
                System.Threading.Thread.Sleep(30);   // 备份时间要分得出先后
            }
            var list = sb.List("save004");
            Check(list.Count == SaveBackup.Keep && File.ReadAllText(list[0].SavPath) == "v13", $"每个存档只留最近 {SaveBackup.Keep} 份，最新的在最前面");
            string restored = sb.Restore(list[3]);
            Check(restored.StartsWith("save004_r") && File.ReadAllText(Path.Combine(saves, restored + ".sav")) == "v10" && File.Exists(Path.Combine(saves, restored + ".json"))
                  && File.ReadAllText(sav) == "v13", $"恢复成新存档 {restored}，原来的 save004 不动");
            string zip = Path.Combine(root, "export.zip");
            SaveBackup.Export(list[0], zip);
            using (var z = System.IO.Compression.ZipFile.OpenRead(zip))
                Check(z.Entries.Select(e => e.FullName).OrderBy(x => x).SequenceEqual(new[] { "save004.json", "save004.sav" }), "打包发给朋友：zip 里是 save004.sav 和 save004.json");
            var manual = sb.BackupCoopSaves("manual");
            Check(manual.Count == 1 && manual[0].Save == restored && sb.BackupCoopSaves("manual").Count == 0,
                "手动备份：只备份 Coop 存档（有 .json 的；这里是刚恢复出来的那个），已经是最新的就不重复");
        }

        /// <summary>助手自己的更新：查 GitHub、下载并校验、替换正在运行的 exe、组网线路解析。</summary>
        static void UpdaterSteps(string root)
        {
            Console.WriteLine("== 4e. 自动检查更新");
            Check(Updater.IsNewer("v9.0.0") && !Updater.IsNewer("v0.1.0") && !Updater.IsNewer("v" + AppInfo.Version), "版本比较：更高的才算新版本");
            string notes = "**这一版新加的：**\n- **Coop 房间状态**：房主开好…\n- **加模组提醒**：房主装了…\n- **打开就连**：记住…\n- **新界面**：白色主题\n";
            Check(Updater.Highlights(notes) == "Coop 房间状态、加模组提醒、打开就连", "更新说明摘要：" + Updater.Highlights(notes));

            string savedData = AppPaths.DataDir;
            AppPaths.DataDir = Path.Combine(root, "updata");
            Directory.CreateDirectory(AppPaths.DataDir);
            try
            {
                var rel = Updater.QueryLatest();
                Check(rel.Tag != null && rel.Url != null && rel.Sha256?.Length == 64, $"查到 GitHub 上最新版 {rel.Tag}（{Fmt.Size(rel.Bytes)}，有 SHA256）");
                var t = Stopwatch.StartNew();
                string staged = Updater.StageFromGitHub(rel, "", null, null);
                string ex = Path.Combine(staged, Updater.ExeName);
                Check(File.Exists(ex) && File.Exists(Path.Combine(staged, "使用说明.txt")), $"下载并校验发布包，解出新的 exe 和说明书（{t.ElapsedMilliseconds / 1000.0:F1} 秒）");
                var bad = new AppRelease { Tag = rel.Tag, Url = rel.Url, Bytes = rel.Bytes, Sha256 = new string('0', 64) };
                string err = null;
                try { Updater.StageFromGitHub(bad, "", null, null); } catch (Exception e) { err = e.Message; }
                Check(err != null && err.Contains("校验"), "校验值对不上就不更新：" + err);
            }
            catch (Exception e) { Check(false, "连 GitHub 检查更新失败：" + e.Message); }
            AppPaths.DataDir = savedData;

            // 正在运行的 exe：改名后换上新的
            string appDir = Path.Combine(root, "selfupdate");
            Directory.CreateDirectory(appDir);
            string running = Path.Combine(appDir, "CalradiaLink.exe");
            File.Copy(Path.Combine(Environment.SystemDirectory, "PING.EXE"), running, true);
            string newer = Path.Combine(appDir, "new.bin");
            File.WriteAllText(newer, "新版本");
            using (var p = Process.Start(new ProcessStartInfo(running, "-n 30 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true }))
            {
                System.Threading.Thread.Sleep(300);
                string lockErr = null;
                try { File.Copy(newer, running, true); } catch (Exception e) { lockErr = e.GetType().Name; }
                Check(lockErr != null, "正在运行的 exe 直接覆盖会失败（" + lockErr + "），所以要先改名");
                Updater.ReplaceRunningExe(running, newer);
                Check(File.ReadAllText(running) == "新版本" && File.Exists(running + ".old"), "正在运行的 exe 换成了新版本，旧的改名成 .old");
                try { p.Kill(); p.WaitForExit(5000); } catch { }
            }

            string json = "[{\"ipv4\":\"10.126.126.1/24\",\"hostname\":\"host\",\"cost\":\"p2p\",\"lat_ms\":\"72.4\"},"
                + "{\"ipv4\":\"10.126.126.37/24\",\"hostname\":\"a\",\"cost\":\"relay(2)\",\"lat_ms\":\"181.0\"},"
                + "{\"ipv4\":\"10.126.126.5/24\",\"hostname\":\"me\",\"cost\":\"Local\",\"lat_ms\":\"-\"}]";
            var routes = MainForm.ParseRoutes(json);
            Check(routes.Count == 2 && routes["10.126.126.1"].direct && routes["10.126.126.1"].lat == 72
                  && !routes["10.126.126.37"].direct && routes["10.126.126.37"].lat == 181, "组网线路：认出谁是直连、谁走中继、延迟多少");
        }

        /// <summary>助手开的端口不能被它启动的程序（游戏、组网组件、新版本助手）带走。</summary>
        static void NoInheritSteps(string root)
        {
            Console.WriteLine("== 4e2. 端口不被子程序带走");
            string waitfor = Path.Combine(Environment.SystemDirectory, "waitfor.exe");
            Process Child() => Process.Start(new ProcessStartInfo(waitfor, "/t 30 CalradiaLinkTest" + Guid.NewGuid().ToString("N").Substring(0, 8))
                { UseShellExecute = false, CreateNoWindow = true });   // 和启动游戏的方式一样
            void Kill(int pid) { try { using (var p = Process.GetProcessById(pid)) { p.Kill(); p.WaitForExit(5000); } } catch { } }

            // 对照：.NET 默认开的端口会被子程序带走（就是这次的报错）
            int p0 = FreePort();
            var raw = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, p0);
            raw.Start();
            Check(NoInherit.IsInheritable(raw.Server), "（对照）.NET 默认开的端口能被子程序继承");
            using (var c = Child())
            {
                raw.Stop();
                Check(!CanBind(p0), "（对照）关了端口，子程序还占着，再开就报「端口被占用」");
                Kill(c.Id);
            }
            Check(CanBind(p0), "（对照）子程序退出后端口才放开");

            // 同步服务：开着的时候启动了游戏，关掉后端口要马上能再开
            int p1 = FreePort();
            var server = new SyncServer { PendingDir = Path.Combine(root, "noinherit-pending") };
            server.Start(p1, loopbackOnly: true);
            using (var c = Child())
            {
                server.Stop();
                Check(CanBind(p1), "同步服务的端口不会被启动的游戏带走，关了马上能再开");
                Kill(c.Id);
            }

            // 重启助手的启动方式：就算有没设好的端口，新进程也拿不到
            int p2 = FreePort();
            var raw2 = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, p2);
            raw2.Start();
            int pid = NoInherit.StartProcess(waitfor, new[] { "/t", "30", "CalradiaLinkTest" + Guid.NewGuid().ToString("N").Substring(0, 8) }, root);
            raw2.Stop();
            Check(pid > 0 && CanBind(p2), "重启助手时不把任何端口带给新进程");
            Kill(pid);

            var a = Updater.RestartArgs(new[] { "--data-dir", @"D:\a b", "--wait-pid", "123", "--updated", "--clean-start", "--autoconnect" }, 456);
            Check(string.Join("|", a) == @"--data-dir|D:\a b|--wait-pid|456|--clean-start", "重启参数：去掉上次的标记，保留数据目录，等当前进程退出：" + string.Join(" ", a));
            Check(NoInherit.ArgLine(a) == "--data-dir \"D:\\a b\" --wait-pid 456 --clean-start", "拼成命令行时带空格的参数加引号");
            Check(Updater.NeedsCleanRestart(new[] { "--wait-pid", "1", "--updated" }), "旧版本更新后启动的（没有 --clean-start）要再干净启动一次");
            Check(!Updater.NeedsCleanRestart(new[] { "--wait-pid", "1", "--updated", "--clean-start" }) && !Updater.NeedsCleanRestart(new[] { "--autoconnect" }),
                "新版本重启的、正常打开的，都不用");
        }

        static int FreePort()
        {
            var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            l.Start();
            int p = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return p;
        }

        static bool CanBind(int port)
        {
            try
            {
                var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, port);
                l.Start();
                l.Stop();
                return true;
            }
            catch (System.Net.Sockets.SocketException) { return false; }
        }

        static TabControl FindTabs(Control c)
        {
            if (c is TabControl t) return t;
            foreach (Control x in c.Controls) { var r = FindTabs(x); if (r != null) return r; }
            return null;
        }

        /// <summary>Coop 接入：用假的 Coop 模块测，不碰真游戏，也不下载真的 Coop 安装包。</summary>
        static void CoopSteps(string root, GameInfo real, string[] officials)
        {
            Console.WriteLine("== 4c. Bannerlord Coop 接入（假的 Coop 模块）");
            string ch = Path.Combine(root, "coophost"), cm = Path.Combine(root, "coopmember");
            MakeFakeGame(ch, real, officials);
            MakeFakeGame(cm, real, officials);
            MakeFakeModule(Path.Combine(ch, "Modules", "Coop"), "Coop", "v0.1.9");
            MakeFakeModule(Path.Combine(ch, "Modules", "SomeMod"), "SomeMod", "v1.0");
            var cg = GameLocator.Locate(ch);
            var cIdx = ModuleScanner.Scan(cg);
            bool realRunning = GameLauncher.IsRunning(real);
            Check(!GameLauncher.IsRunning(cg), $"「游戏在运行」只看对应目录（真游戏目录现在{(realRunning ? "开着" : "没开")}，测试目录不受影响）");

            var preset = CoopSupport.PresetOrder(cIdx, new[] { "Native", "SomeMod", "Sandbox" });
            Console.WriteLine("  Coop 模式加载顺序：" + string.Join(" > ", preset));
            int ci = preset.FindIndex(CoopSupport.IsCoop);
            Check(ci >= 0 && CoopSupport.RequiredOfficial.Where(id => cIdx.Find(id) != null).All(id => preset.FindIndex(x => ModuleIndex.Eq(x, id)) < ci),
                "Coop 排在它依赖的官方模块之后");
            Check(!preset.Any(x => x == "SomeMod"), "Coop 模式下第三方模组被取消勾选");
            Check(CoopSupport.Check(preset, cIdx).Count == 0, "只开 Coop 时没有提醒");
            var w = CoopSupport.Check(preset.Concat(new[] { "SomeMod" }), cIdx);
            Check(w.Any(x => x.Contains("SomeMod")), "多开第三方模组会提醒：" + w.FirstOrDefault());

            var cHash = new HashCache(Path.Combine(root, "coop-hash.json"));
            File.WriteAllText(Path.Combine(ch, "Modules", "Coop", "mod-config.json"), "local");
            var cpack = PackBuilder.Build("Coop 联机", "房主小明", 1, cg, cIdx, preset, cHash, null, null);
            var cpm = cpack.FindMod("Coop");
            Check(cpm != null && !cpm.SelfInstall && cpm.Files.Count == 2 && cpm.Files.Any(x => x.P.EndsWith("Coop.dll")),
                "本地 Coop 自动打包，排除个人配置");

            var cServer = new SyncServer
            {
                RoomKey = "", PendingDir = Path.Combine(root, "coop-pending"), GetPack = () => cpack,
                ResolveModDir = id => cIdx.Find(id)?.Dir,
                GetHostInfo = () => new HostInfo { Nick = "房主小明", GameVersion = cg.Version, HasPack = true, PackRevision = 1, PackHash = cpack.ContentHash() },
                GetSelf = () => new MemberInfo { Nick = "房主小明", IsHost = true },
            };
            cServer.Start(47812, loopbackOnly: true);
            try
            {
                var cc = new SyncClient("127.0.0.1:47812", "");
                var mg = GameLocator.Locate(cm);
                var mHash = new HashCache(Path.Combine(root, "coopmember-hash.json"));
                ModPlan CoopPlan(SyncPlan sp) => sp.Mods.First(x => CoopSupport.IsCoop(x.Mod.Id));

                var p1 = Installer.Plan(cc.Manifest(), mg, ModuleScanner.Scan(mg), mHash);
                Check(p1.NeedCount == 1 && p1.SelfNeeded.Count == 0 && !p1.Ready, "缺少 Coop 走普通同步");
                Installer.Apply(p1, mg, new HttpFetcher(cc), mHash, null, null);
                Check(Installer.Plan(cc.Manifest(), mg, ModuleScanner.Scan(mg), mHash).Ready, "从房主同步 Coop 后就绪");
                var legacy = Json.Deserialize<Modpack>(Json.Serialize(cpack));
                var external = legacy.FindMod("Coop");
                external.SelfInstall = true;
                external.Files.Clear();
                external.Size = 0;
                Check(!PackBuilder.ForExport(legacy, cIdx, cHash).FindMod("Coop").SelfInstall && external.SelfInstall,
                    "导出旧版清单自动补齐 Coop，不修改原清单");
                Check(CoopSupport.IsSelfInstall(new ModuleInfo { Id="Coop", Source="workshop" }) &&
                    CoopSupport.IsSelfInstall(new ModuleInfo { Id="CoopNightly", Source="local" }), "工坊和 Nightly 各自安装");
                string err = null;
                CoopSupport.InstallZip(mg, ModuleScanner.Scan(mg), MakeCoopZip(root, "Coop", "v0.1.8"), null);
                var p2 = Installer.Plan(legacy, mg, ModuleScanner.Scan(mg), mHash);
                Check(CoopPlan(p2).State == ModState.SelfOutdated && CoopPlan(p2).Note.Contains("v0.1.8"), "装了旧版会提示版本不同：" + CoopPlan(p2).Note);

                CoopSupport.InstallZip(mg, ModuleScanner.Scan(mg), MakeCoopZip(root, "Coop", "v0.1.9"), null);
                var p3 = Installer.Plan(cc.Manifest(), mg, ModuleScanner.Scan(mg), mHash);
                Check(p3.Ready && CoopPlan(p3).State == ModState.UpToDate, "装上同版本后就绪");
                Check(Directory.GetDirectories(mg.BackupRoot).Any(d => Directory.Exists(Path.Combine(d, "Coop_原文件夹"))), "旧版 Coop 先备份了");
                Check(!Directory.Exists(Path.Combine(mg.StagingRoot, "coop-extract")), "解压用的临时目录清理干净");

                err = null;
                try { CoopSupport.InstallZip(mg, ModuleScanner.Scan(mg), MakeCoopZip(root, "NotCoop", "v9.9"), null); }
                catch (Exception ex) { err = ex.Message; }
                Check(err != null && err.Contains("不是 Coop") && ModuleScanner.Scan(mg).Find("Coop")?.Version == "v0.1.9",
                    "装错的包被拒绝，已装好的 Coop 没被覆盖");

                err = null;
                try { cc.Submit(ModuleScanner.Scan(mg).Find("Coop"), "新加坡阿杰", null); }
                catch (Exception ex) { err = ex.Message; }
                Check(err != null && err.Contains("房主管理"), "成员不能把 Coop 提交给房主：" + err);

                string cal = Path.Combine(root, "coop.calpack");
                Installer.Export(cpack, cIdx, cal, cHash, null, null);
                using (var z = System.IO.Compression.ZipFile.OpenRead(cal))
                    Check(z.GetEntry("mods/Coop/SubModule.xml") != null && z.GetEntry("mods/Coop/bin/Win64_Shipping_Client/Coop.dll") != null &&
                          z.GetEntry("mods/Coop/mod-config.json") == null, "导出的整合包包含 Coop 客户端");
                var offline = new GameInfo { Dir = Path.Combine(root, "offline-coop"), Version = mg.Version };
                Directory.CreateDirectory(offline.ModulesDir);
                var first = Installer.Plan(ZipFetcher.ReadManifest(cal), offline, ModuleScanner.Scan(offline), mHash);
                using (var source = new ZipFetcher(cal)) Installer.Apply(first, offline, source, mHash, null, null);
                Check(Installer.Plan(cpack, offline, ModuleScanner.Scan(offline), mHash).Ready, "离线导入后再次导入无差异");
                Updater.ClearPackDownload(cal);
                Check(File.Exists(cal), "不会清除手动选择的整合包");
                string temp = Path.Combine(Path.GetTempPath(), "CalradiaLink-" + Guid.NewGuid().ToString("N") + ".calpack");
                File.Copy(cal, temp);
                File.WriteAllText(temp + ".part", "incomplete");
                Updater.ClearPackDownload(temp);
                Check(!File.Exists(temp) && !File.Exists(temp + ".part"), "不保留自动下载的临时包或残留的部分下载");
                string legacyFile = Path.Combine(root, "legacy-export.calpack");
                Installer.Export(legacy, cIdx, legacyFile, cHash, null, null);
                var migrated = ZipFetcher.ReadManifest(legacyFile).FindMod("Coop");
                Check(!migrated.SelfInstall && migrated.Hash == cpm.Hash && migrated.Files.Count == 2 && external.SelfInstall,
                    "导出旧清单自动纳入本地 Coop，原始清单未改变");
                var mismatched = Json.Deserialize<Modpack>(Json.Serialize(legacy));
                mismatched.FindMod("Coop").Version = "v0.1.8";
                bool rejected = false;
                try { PackBuilder.ForExport(mismatched, cIdx, cHash); } catch (InvalidOperationException) { rejected = true; }
                Check(rejected, "旧清单版本不同会提示房主重新发布");

                Check(CoopSupport.CompareVersion("v0.1.10", "v0.1.9") > 0 && CoopSupport.SameVersion("v0.1.9", "0.1.9"), "版本号比较正确（v0.1.10 > v0.1.9）");
            }
            finally { cServer.Stop(); }

            try
            {
                var rel = CoopSupport.QueryLatest();
                Check(rel.Tag.StartsWith("v") && rel.Sha256?.Length == 64 && rel.Url.EndsWith(".zip"),
                    $"查到官方最新版 {rel.Tag}：{rel.ZipName} {Fmt.Size(rel.Bytes)}，有 SHA256" + (rel.MirrorUrl != null ? "，有备用下载地址" : "") + "（只读发布信息，没下载安装包）");
            }
            catch (Exception ex) { Console.WriteLine("  [跳过] 查不到官方发布信息：" + ex.Message); }
        }

        /// <summary>更新包：只放新增 / 改动的模组；版本记录；朋友本机对不上时动手前就拒绝，不改任何文件。</summary>
        static void UpdatePackSteps(string root, GameInfo real, string[] officials)
        {
            Console.WriteLine("== 6b. 更新包（只含新增 / 改动的模组）");
            string hd = Path.Combine(root, "uphost"), snaps = Path.Combine(root, "upsnap");
            MakeFakeGame(hd, real, officials);
            foreach (var id in new[] { "ModA", "ModB", "ModC" }) MakeFakeModule(Path.Combine(hd, "Modules", id), id, "v1.0");
            Directory.CreateDirectory(Path.Combine(hd, "Modules", "ModA", "ModuleData"));
            File.WriteAllText(Path.Combine(hd, "Modules", "ModA", "ModuleData", "a.xml"), "<a/>");
            MakeFakeModule(Path.Combine(hd, "Modules", "Coop"), "Coop", "v0.1.9");
            File.WriteAllText(Path.Combine(hd, "Modules", "Coop", "mod-config.json"), "房主自己的配置");
            var hg = GameLocator.Locate(hd);
            var hIdx = ModuleScanner.Scan(hg);
            var hCache = new HashCache(Path.Combine(root, "uphost-hash.json"));
            List<string> Order(params string[] mods)
            {
                var ids = officials.Where(o => hIdx.Find(o) != null).Concat(mods).ToList();
                return LoadOrder.Sort(ids, hIdx, ids, null);
            }
            var rev1 = PackBuilder.Build("更新包测试", "房主小明", 1, hg, hIdx, Order("Coop", "ModA", "ModB", "ModC"), hCache, null, null);
            string full1 = Path.Combine(root, "up-v1.calpack");
            PackSnapshots.Record(snaps, Installer.Export(rev1, hIdx, full1, hCache, null, null), "export");
            PackSnapshots.Record(snaps, rev1, "publish");
            Check(PackSnapshots.List(snaps).Count == 1, "导出完整包时记下第 1 版；同一版再记不会重复");

            // 两个朋友都导入第 1 版完整包
            (GameInfo g, HashCache c) Friend(string name)
            {
                string d = Path.Combine(root, name);
                MakeFakeGame(d, real, officials);
                var g = GameLocator.Locate(d);
                var c = new HashCache(Path.Combine(root, name + "-hash.json"));
                using (var zf = new ZipFetcher(full1)) Installer.Apply(Installer.Plan(ZipFetcher.ReadManifest(full1), g, ModuleScanner.Scan(g), c), g, zf, c, null, null);
                return (g, c);
            }
            var (okG, okCache) = Friend("upfriend");
            var (badG, badCache) = Friend("upfriend2");

            // 房主：更新 ModB 和 Coop、新加 ModD、去掉 ModC、ModA 不动，再加一个各自安装的模组，发布第 2 版
            MakeFakeModule(Path.Combine(hd, "Modules", "ModB"), "ModB", "v1.1");
            File.WriteAllBytes(Path.Combine(hd, "Modules", "ModB", "bin", "Win64_Shipping_Client", "ModB.dll"), Enumerable.Repeat((byte)7, 60000).ToArray());
            MakeFakeModule(Path.Combine(hd, "Modules", "ModD"), "ModD", "v1.0");
            MakeFakeModule(Path.Combine(hd, "Modules", "Coop"), "Coop", "v0.1.10");
            File.WriteAllBytes(Path.Combine(hd, "Modules", "Coop", "bin", "Win64_Shipping_Client", "Coop.dll"), Enumerable.Repeat((byte)9, 70000).ToArray());
            File.WriteAllText(Path.Combine(hd, "Modules", "Coop", "mod-config.json"), "房主改过的配置");
            hIdx = ModuleScanner.Scan(hg);
            var rev2 = PackBuilder.Build("更新包测试", "房主小明", 2, hg, hIdx, Order("Coop", "ModA", "ModB", "ModD"), hCache, rev1, null);
            var ws = new PackMod { Id = "WsMod", Name = "工坊模组", Version = "v3", WorkshopId = "123456", SelfInstall = true, Hash = Hashing.Sha256Text("self|WsMod|v3") };
            rev2.Mods.Add(ws);
            rev2.LoadOrder.Add(ws.Id);
            PackSnapshots.Record(snaps, rev1, "publish");   // 发布时先补记上一版（已经有了就跳过），再记这一版
            PackSnapshots.Record(snaps, rev2, "publish");
            var all = PackSnapshots.List(snaps);
            var bases = PackSnapshots.Bases(all, rev2);
            Check(all.Count == 2 && all[0].Pack.Revision == 2 && bases.Count == 1 && bases[0].Pack.Revision == 1,
                "发布第 2 版后有两条记录；做更新包时默认基于第 1 版（和现在一样的那条不算）");
            var changed = PackSnapshots.Changed(bases[0].Pack, rev2).Select(m => m.Id).OrderBy(x => x, StringComparer.Ordinal).ToList();
            Check(changed.SequenceEqual(new[] { "Coop", "ModB", "ModD" }), "和第 1 版比：改动的 ModB、Coop 和新加的 ModD（" + string.Join("、", changed) + "）");

            using (var form = new UpdatePackForm(rev2, bases, true) { StartPosition = FormStartPosition.Manual, Location = new Point(-3000, -3000), ShowInTaskbar = false })
            {
                form.Show();
                for (int k = 0; k < 5; k++) Application.DoEvents();
                Check(form.BaseRevision == 1 && form.SelectedIds.OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(changed) && form.NoteText.Contains("新加了 ModD"),
                    "「导出更新包」窗口：默认基于第 1 版，勾好了改动和新加的模组 → " + form.NoteText);
                Shot(form, Path.Combine(root, "ui-update-pack.png"));
            }
            using (var form = new UpdatePackForm(rev2, new List<PackSnapshot>(), false) { StartPosition = FormStartPosition.Manual, Location = new Point(-3000, -3000), ShowInTaskbar = false })
            {
                form.Show();
                for (int k = 0; k < 5; k++) Application.DoEvents();
                Check(form.BaseRevision == 0 && form.SelectedIds.Count == 0 && form.NoteText.Contains("还没有旧版本的记录"), "没有旧版本记录时一个都不勾，并说明为什么");
            }

            string patch = Path.Combine(root, "up-1to2" + UpdatePack.Extension);
            var made = Installer.ExportUpdate(rev2, bases[0].Pack.Revision, changed.Concat(new[] { "WsMod" }), hIdx, patch, hCache, null, null);
            Check(made.Mods.OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(changed), "各自安装的模组就算勾了也不放进更新包");
            using (var z = System.IO.Compression.ZipFile.OpenRead(patch))
            {
                var names = z.Entries.Select(e => e.FullName).ToList();
                Check(z.GetEntry("modpack.json") == null && z.GetEntry(UpdatePack.Entry) != null, "更新包里是 update.json、没有 modpack.json：旧版助手会直接说不是整合包，不会装到一半");
                Check(names.Any(n => n.StartsWith("mods/ModB/")) && names.Any(n => n.StartsWith("mods/ModD/")) && z.GetEntry("mods/Coop/bin/Win64_Shipping_Client/Coop.dll") != null
                      && z.GetEntry("mods/Coop/mod-config.json") == null
                      && !names.Any(n => n.StartsWith("mods/ModA/") || n.StartsWith("mods/ModC/") || n.StartsWith("mods/WsMod/")),
                    "更新包只放 ModB、ModD 和 Coop 客户端文件；没变的 ModA、去掉的 ModC、各自安装的不放（共 " + names.Count + " 个条目）");
            }
            var m2 = ZipFetcher.ReadManifest(patch, out var upd);
            Check(upd != null && upd.BaseRevision == 1 && m2.Revision == 2 && m2.ContentHash() == rev2.ContentHash() && m2.Mods.Count == rev2.Mods.Count,
                "更新包带着完整的第 2 版清单（模组、顺序、版本号都在），记着基于第 1 版");
            Check(ZipFetcher.ReadManifest(full1, out var notUpdate) != null && notUpdate == null, "完整包照旧读出来，不会被当成更新包");

            // 装好第 1 版的朋友：只装包里的，没变的不动，去掉的不删
            ModState St(SyncPlan sp, string id) => sp.Mods.First(x => x.Mod.Id == id).State;
            var okPlan = Installer.Plan(m2, okG, ModuleScanner.Scan(okG), okCache);
            Check(St(okPlan, "ModA") == ModState.UpToDate && St(okPlan, "ModB") == ModState.Changed && St(okPlan, "Coop") == ModState.Changed && St(okPlan, "ModD") == ModState.Missing,
                "装好第 1 版的朋友：ModA 已一致，ModB、Coop 要更新，ModD 要装");
            string aPrint = TreePrint(Path.Combine(okG.ModulesDir, "ModA"));
            using (var zf = new ZipFetcher(patch))
            {
                Check(zf.Update != null && zf.Lacking(okPlan).Count == 0, "要装的文件都在更新包里");
                Installer.Apply(okPlan, okG, zf, okCache, null, null);
            }
            var okAfter = Installer.Plan(m2, okG, ModuleScanner.Scan(okG), okCache);
            Check(okAfter.NeedCount == 0 && St(okAfter, "ModD") == ModState.UpToDate, "导入更新包后和第 2 版完全一致");
            Check(TreePrint(Path.Combine(okG.ModulesDir, "ModA")) == aPrint && Directory.Exists(Path.Combine(okG.ModulesDir, "ModC")) &&
                  !File.Exists(Path.Combine(okG.ModulesDir, "Coop", "mod-config.json")),
                "没变的 ModA 一个文件都没动；清单里去掉的 ModC 留在原处；房主的 Coop 配置没带过来");

            // 本机 ModA 和第 1 版不一样的朋友：动手前就拒绝
            File.AppendAllText(Path.Combine(badG.ModulesDir, "ModA", "bin", "Win64_Shipping_Client", "ModA.dll"), "自己改过");
            string before = TreePrint(badG.Dir);
            var badPlan = Installer.Plan(m2, badG, ModuleScanner.Scan(badG), badCache);
            List<ModPlan> lack;
            string msg;
            using (var zf = new ZipFetcher(patch)) { lack = zf.Lacking(badPlan); msg = zf.LackingText(lack); }
            Check(lack.Count == 1 && lack[0].Mod.Id == "ModA" && msg.Contains("基于第 1 版") && msg.Contains("ModA") && msg.Contains("完整包"),
                "本机 ModA 对不上：导入前就发现 → " + msg);
            string err = null;
            try { using (var zf = new ZipFetcher(patch)) Installer.Apply(badPlan, badG, zf, badCache, null, null); }
            catch (InvalidDataException ex) { err = ex.Message; }
            Check(err == msg && TreePrint(badG.Dir) == before, "硬要装也在动手前拒绝：游戏目录里没有任何改动（ModB 没被换，没有备份和临时文件）");

            // 完整包缺文件时也是先检查再动手
            string broken = Path.Combine(root, "up-broken.calpack");
            File.Copy(full1, broken);
            using (var z = System.IO.Compression.ZipFile.Open(broken, System.IO.Compression.ZipArchiveMode.Update))
                z.GetEntry("mods/ModA/SubModule.xml").Delete();
            string fd = Path.Combine(root, "upfriend3");
            MakeFakeGame(fd, real, officials);
            var fg = GameLocator.Locate(fd);
            var fCache = new HashCache(Path.Combine(root, "upfriend3-hash.json"));
            var fPlan = Installer.Plan(ZipFetcher.ReadManifest(broken), fg, ModuleScanner.Scan(fg), fCache);
            using (var zf = new ZipFetcher(broken))
            {
                var fl = zf.Lacking(fPlan);
                Check(fl.Count == 1 && zf.LackingText(fl).Contains("不完整"), "完整包缺文件：导入前就提示「整合包文件不完整」→ " + zf.LackingText(fl));
            }

            // 记录只留最近 Keep 条，连着记也分得出先后
            string many = Path.Combine(root, "upsnap-many");
            for (int i = 1; i <= PackSnapshots.Keep + 3; i++) PackSnapshots.Record(many, new Modpack { Name = "x", Revision = i }, "publish");
            var kept = PackSnapshots.List(many);
            Check(kept.Count == PackSnapshots.Keep && kept[0].Pack.Revision == PackSnapshots.Keep + 3 && kept.Last().Pack.Revision == 4,
                $"版本记录只留最近 {PackSnapshots.Keep} 条，最近的在前");
        }

        /// <summary>目录里所有文件（大小、修改时间、哈希）和子目录，用来确认一点没动。</summary>
        static string TreePrint(string dir) => string.Join("|",
            Directory.GetFileSystemEntries(dir, "*", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .Select(p => p.Substring(dir.Length) + (File.Exists(p) ? $":{new FileInfo(p).Length}:{File.GetLastWriteTimeUtc(p).Ticks}:{Sha256File(p)}" : "/")));

        static void MakeFakeModule(string dir, string id, string version)
        {
            Directory.CreateDirectory(Path.Combine(dir, "bin", "Win64_Shipping_Client"));
            File.WriteAllText(Path.Combine(dir, "SubModule.xml"),
                $"<Module><Name value=\"{id} 测试\"/><Id value=\"{id}\"/><Version value=\"{version}\"/><DependedModules>" +
                "<DependedModule Id=\"Native\"/><DependedModule Id=\"SandBoxCore\"/><DependedModule Id=\"Sandbox\"/></DependedModules></Module>");
            File.WriteAllBytes(Path.Combine(dir, "bin", "Win64_Shipping_Client", id + ".dll"), new byte[50000]);
        }

        /// <summary>做一个和官方发布包结构一样的 zip：里面是 Coop/ 文件夹。</summary>
        static string MakeCoopZip(string root, string id, string version)
        {
            string src = Path.Combine(root, "coopzip-src-" + id + version);
            if (Directory.Exists(src)) Directory.Delete(src, true);
            MakeFakeModule(Path.Combine(src, "Coop"), id, version);
            string zip = Path.Combine(root, $"BannerlordCoop-{id}-{version}.zip");
            if (File.Exists(zip)) File.Delete(zip);
            System.IO.Compression.ZipFile.CreateFromDirectory(src, zip);
            return zip;
        }

        static void MakeFakeGame(string dir, GameInfo real, string[] officials)
        {
            string bin = Path.Combine(dir, "bin", "Win64_Shipping_Client");
            Directory.CreateDirectory(bin);
            File.Copy(Path.Combine(real.BinDir, "Version.xml"), Path.Combine(bin, "Version.xml"));
            foreach (var o in officials)
            {
                var src = Directory.GetDirectories(real.ModulesDir).FirstOrDefault(d => ModuleIndex.Eq(ModuleScanner.TryRead(d, "local", null)?.Id, o));
                if (src == null) continue;
                string dst = Path.Combine(dir, "Modules", Path.GetFileName(src));
                Directory.CreateDirectory(dst);
                File.Copy(Path.Combine(src, "SubModule.xml"), Path.Combine(dst, "SubModule.xml"));
            }
        }
    }
}
