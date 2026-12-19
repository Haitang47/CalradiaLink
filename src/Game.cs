using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Win32;

namespace CalradiaLink
{
    public class GameInfo
    {
        public string Dir { get; set; }
        public string Version { get; set; }
        public string BuildId { get; set; }
        public string SteamLibrary { get; set; }
        public string WorkshopDir { get; set; }

        public string ModulesDir => Path.Combine(Dir, "Modules");
        public string BinDir => Path.Combine(Dir, "bin", "Win64_Shipping_Client");
        public string BackupRoot => Path.Combine(Dir, "CalradiaLink_backup");
        public string StagingRoot => Path.Combine(Dir, "CalradiaLink_staging");

        public string Describe() => $"{Version ?? "未知版本"}（build {BuildId ?? "?"}）";
    }

    public static class GameLocator
    {
        public const string AppId = "261550";

        public static GameInfo Locate(string overrideDir)
        {
            if (!string.IsNullOrWhiteSpace(overrideDir))
                return Directory.Exists(overrideDir.Trim()) ? FromDir(overrideDir.Trim(), null) : null;

            foreach (var lib in SteamLibraries())
            {
                string acf = Path.Combine(lib, "steamapps", "appmanifest_" + AppId + ".acf");
                if (!File.Exists(acf)) continue;
                string text = File.ReadAllText(acf);
                string installDir = Match(text, "\"installdir\"\\s+\"([^\"]+)\"") ?? "Mount & Blade II Bannerlord";
                string dir = Path.Combine(lib, "steamapps", "common", installDir);
                if (!Directory.Exists(dir)) continue;
                return FromDir(dir, lib);
            }
            return null;
        }

        static GameInfo FromDir(string dir, string lib)
        {
            var gi = new GameInfo { Dir = Path.GetFullPath(dir).TrimEnd('\\'), SteamLibrary = lib };
            string vx = Path.Combine(gi.BinDir, "Version.xml");
            if (File.Exists(vx)) gi.Version = Match(File.ReadAllText(vx), "<Singleplayer\\s+Value\\s*=\\s*\"([^\"]+)\"");

            if (lib == null)
            {
                var common = Directory.GetParent(gi.Dir);
                var steamapps = common?.Parent;
                if (steamapps != null && steamapps.Name.Equals("steamapps", StringComparison.OrdinalIgnoreCase) && steamapps.Parent != null)
                {
                    lib = steamapps.Parent.FullName;
                    gi.SteamLibrary = lib;
                }
            }
            if (lib != null)
            {
                string acf = Path.Combine(lib, "steamapps", "appmanifest_" + AppId + ".acf");
                if (File.Exists(acf)) gi.BuildId = Match(File.ReadAllText(acf), "\"buildid\"\\s+\"(\\d+)\"");
                string ws = Path.Combine(lib, "steamapps", "workshop", "content", AppId);
                if (Directory.Exists(ws)) gi.WorkshopDir = ws;
            }
            return gi;
        }

        public static List<string> SteamLibraries()
        {
            var res = new List<string>();
            string steam = null;
            try
            {
                steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string
                     ?? Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string;
            }
            catch { }
            if (steam == null) return res;
            steam = steam.Replace('/', '\\');
            res.Add(steam);
            string vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdf))
            {
                foreach (System.Text.RegularExpressions.Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                {
                    string p = m.Groups[1].Value.Replace("\\\\", "\\");
                    if (!res.Any(x => SamePath(x, p))) res.Add(p);
                }
            }
            return res;
        }

        static bool SamePath(string a, string b)
        {
            try { return string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }

        static string Match(string text, string pattern)
        {
            var m = Regex.Match(text, pattern);
            return m.Success ? m.Groups[1].Value : null;
        }
    }

    public class ModuleInfo
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Version { get; set; }
        public string Folder { get; set; }
        public string Dir { get; set; }
        public string Source { get; set; } // local / workshop
        public string WorkshopId { get; set; }
        public string Category { get; set; }
        public bool Official { get; set; }
        /// <summary>需要在本模组之前加载的模组（含可选）。</summary>
        public List<string> LoadBefore { get; } = new List<string>();
        /// <summary>需要在本模组之后加载的模组。</summary>
        public List<string> LoadAfter { get; } = new List<string>();
        /// <summary>必需依赖。</summary>
        public List<string> RequiredDeps { get; } = new List<string>();

        public bool IsWorkshop => Source == "workshop";
        public string SourceText => Official ? "官方" : IsWorkshop ? "创意工坊" : "本地";
        public override string ToString() => $"{Name} ({Id} {Version})";
    }

    public class ModuleIndex
    {
        public List<ModuleInfo> All { get; }

        public ModuleIndex(List<ModuleInfo> all) { All = all; }

        public ModuleInfo Find(string id) =>
            All.FirstOrDefault(m => Eq(m.Id, id) && !m.IsWorkshop) ?? All.FirstOrDefault(m => Eq(m.Id, id));

        public List<ModuleInfo> FindAll(string id) => All.Where(m => Eq(m.Id, id)).ToList();

        public static bool Eq(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    public static class ModuleScanner
    {
        public static ModuleIndex Scan(GameInfo g)
        {
            var list = new List<ModuleInfo>();
            if (Directory.Exists(g.ModulesDir))
                foreach (var d in Directory.GetDirectories(g.ModulesDir))
                {
                    var m = TryRead(d, "local", null);
                    if (m != null) list.Add(m);
                }
            if (g.WorkshopDir != null && Directory.Exists(g.WorkshopDir))
                foreach (var item in Directory.GetDirectories(g.WorkshopDir))
                {
                    string wid = Path.GetFileName(item);
                    var m = TryRead(item, "workshop", wid);
                    if (m == null)
                        foreach (var sub in Directory.GetDirectories(item))
                        {
                            m = TryRead(sub, "workshop", wid);
                            if (m != null) break;
                        }
                    if (m != null) list.Add(m);
                }
            return new ModuleIndex(list);
        }

        public static ModuleInfo TryRead(string dir, string source, string workshopId)
        {
            string f = Path.Combine(dir, "SubModule.xml");
            if (!File.Exists(f)) return null;
            try
            {
                var root = XDocument.Load(f).Root;
                var m = new ModuleInfo { Dir = Path.GetFullPath(dir).TrimEnd('\\'), Folder = Path.GetFileName(dir.TrimEnd('\\')), Source = source, WorkshopId = workshopId };
                m.Id = Val(root, "Id") ?? m.Folder;
                m.Name = Val(root, "Name") ?? m.Id;
                m.Version = Val(root, "Version") ?? "";
                m.Category = Val(root, "ModuleCategory") ?? "";
                string type = Val(root, "ModuleType") ?? "";
                string off = Val(root, "Official") ?? "";
                m.Official = type.StartsWith("Official", StringComparison.OrdinalIgnoreCase) || off.Equals("true", StringComparison.OrdinalIgnoreCase);

                foreach (var e in Children(root, "DependedModules", "DependedModule"))
                {
                    string id = Attr(e, "Id");
                    if (string.IsNullOrEmpty(id)) continue;
                    bool opt = "true".Equals(Attr(e, "Optional"), StringComparison.OrdinalIgnoreCase);
                    AddUnique(m.LoadBefore, id);
                    if (!opt) AddUnique(m.RequiredDeps, id);
                }
                foreach (var e in Children(root, "DependedModuleMetadatas", "DependedModuleMetadata"))
                {
                    string id = Attr(e, "id");
                    if (string.IsNullOrEmpty(id)) continue;
                    string order = Attr(e, "order") ?? "";
                    bool opt = "true".Equals(Attr(e, "optional"), StringComparison.OrdinalIgnoreCase);
                    if (order.Equals("LoadBeforeThis", StringComparison.OrdinalIgnoreCase))
                    {
                        AddUnique(m.LoadBefore, id);
                        if (!opt) AddUnique(m.RequiredDeps, id);
                    }
                    else if (order.Equals("LoadAfterThis", StringComparison.OrdinalIgnoreCase))
                        AddUnique(m.LoadAfter, id);
                }
                foreach (var e in Children(root, "ModulesToLoadAfterThis", "Module"))
                {
                    string id = Attr(e, "Id");
                    if (!string.IsNullOrEmpty(id)) AddUnique(m.LoadAfter, id);
                }
                return m;
            }
            catch (Exception ex)
            {
                Log.Warn($"读取 {f} 失败：{ex.Message}");
                return null;
            }
        }

        static void AddUnique(List<string> list, string id)
        {
            if (!list.Any(x => ModuleIndex.Eq(x, id))) list.Add(id);
        }

        static string Val(XElement root, string name)
        {
            var e = root.Elements().FirstOrDefault(x => x.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase));
            return e == null ? null : Attr(e, "value");
        }

        static string Attr(XElement e, string name)
        {
            var a = e.Attributes().FirstOrDefault(x => x.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase));
            return a?.Value?.Trim();
        }

        static IEnumerable<XElement> Children(XElement root, string container, string child)
        {
            var c = root.Elements().FirstOrDefault(x => x.Name.LocalName.Equals(container, StringComparison.OrdinalIgnoreCase));
            return c == null
                ? Enumerable.Empty<XElement>()
                : c.Elements().Where(x => x.Name.LocalName.Equals(child, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>官方启动器的模组勾选和顺序（Documents\Mount and Blade II Bannerlord\Configs\LauncherData.xml）。</summary>
    public static class LauncherData
    {
        /// <summary>测试时指向副本，避免碰真实设置。</summary>
        public static string PathOverride;

        public static string DefaultPath() => PathOverride ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "Mount and Blade II Bannerlord", "Configs", "LauncherData.xml");

        /// <summary>助手第一次改官方启动器之前，记住玩家自己的单机勾选（整份文件）。</summary>
        public static string SinglePath(string path) => path + ".calradialink-single";
        /// <summary>助手上次写进去的勾选（每行一个 Id），用来判断现在是不是玩家自己改过。</summary>
        public static string WrittenPath(string path) => path + ".calradialink-written";

        public static List<string> Selected(string path) => Read(path).Where(x => x.Selected).Select(x => x.Id).ToList();

        static bool SameIds(IList<string> a, IList<string> b) =>
            a.Count == b.Count && a.Zip(b, (x, y) => ModuleIndex.Eq(x, y)).All(x => x);

        /// <summary>官方启动器里现在的勾选是不是助手上次写的（不是的话就是玩家自己勾的）。</summary>
        public static bool IsHelperState(string path)
        {
            string w = WrittenPath(path);
            if (!File.Exists(path) || !File.Exists(w)) return false;
            var last = File.ReadAllLines(w).Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            return SameIds(Selected(path), last);
        }

        /// <summary>玩家自己的单机勾选：现在是助手写的就取之前记住的那份，否则就是官方启动器里现在的。</summary>
        public static List<(string Id, bool Selected)> SingleData(string path) =>
            IsHelperState(path) && File.Exists(SinglePath(path)) ? Read(SinglePath(path)) : Read(path);

        /// <summary>切回单机：把记住的勾选原样放回（只换模组列表，官方启动器的其他设置不动）。
        /// 返回恢复后勾选的模块数；现在本来就是玩家自己的勾选时返回 -1，什么都不改。</summary>
        public static int RestoreSingle(string path)
        {
            if (!IsHelperState(path)) return -1;
            string snap = SinglePath(path);
            if (!File.Exists(snap)) throw new InvalidOperationException("没找到之前记住的单机模组勾选，请在官方启动器里手动勾回去");
            File.Copy(path, path + ".calradialink-last", true);

            var doc = XDocument.Load(path);
            var snapMods = XDocument.Load(snap).Root?.Element("SingleplayerData")?.Element("ModDatas")
                           ?? throw new InvalidDataException("记住的单机模组勾选文件坏了，请在官方启动器里手动勾回去");
            var mods = ModDatas(doc);
            var keep = snapMods.Elements("UserModData").Select(e => new XElement(e)).ToList();
            string IdOf(XElement e) => e.Element("Id")?.Value?.Trim();
            // 后来新装的模组（比如 Coop）保留在列表里，但不勾
            foreach (var e in mods.Elements("UserModData"))
                if (!keep.Any(k => ModuleIndex.Eq(IdOf(k), IdOf(e))))
                {
                    var c = new XElement(e);
                    SetChild(c, "IsSelected", "false");
                    keep.Add(c);
                }
            mods.RemoveNodes();
            foreach (var e in keep) mods.Add(e);
            SaveLike(doc, path);
            File.Delete(WrittenPath(path));
            return keep.Count(e => "true".Equals(e.Element("IsSelected")?.Value?.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        static XElement ModDatas(XDocument doc)
        {
            var sp = doc.Root.Element("SingleplayerData");
            if (sp == null) { sp = new XElement("SingleplayerData"); doc.Root.Add(sp); }
            var mods = sp.Element("ModDatas");
            if (mods == null) { mods = new XElement("ModDatas"); sp.Add(mods); }
            return mods;
        }

        /// <summary>保存时保持原文件有没有 BOM 的样子。</summary>
        static void SaveLike(XDocument doc, string path)
        {
            var head = new byte[3];
            int n;
            using (var f = File.OpenRead(path)) n = f.Read(head, 0, 3);
            bool bom = n == 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF;
            var settings = new System.Xml.XmlWriterSettings { Encoding = new System.Text.UTF8Encoding(bom), Indent = true };
            string tmp = path + ".calradialink-tmp";
            using (var w = System.Xml.XmlWriter.Create(tmp, settings)) doc.Save(w);
            File.Copy(tmp, path, true);
            File.Delete(tmp);
        }

        public static List<(string Id, bool Selected)> Read(string path)
        {
            var res = new List<(string, bool)>();
            if (!File.Exists(path)) return res;
            try
            {
                var doc = XDocument.Load(path);
                var mods = doc.Root?.Element("SingleplayerData")?.Element("ModDatas");
                if (mods == null) return res;
                foreach (var e in mods.Elements("UserModData"))
                {
                    string id = e.Element("Id")?.Value?.Trim();
                    if (string.IsNullOrEmpty(id)) continue;
                    bool sel = "true".Equals(e.Element("IsSelected")?.Value?.Trim(), StringComparison.OrdinalIgnoreCase);
                    res.Add((id, sel));
                }
            }
            catch (Exception ex) { Log.Warn("读取官方启动器设置失败：" + ex.Message); }
            return res;
        }

        /// <summary>把加载顺序写进官方启动器：整合包里的模组按顺序勾选，其余取消勾选。会先备份。</summary>
        public static void Write(string path, IList<string> loadOrder, ModuleIndex idx)
        {
            if (!File.Exists(path)) { Log.Warn("没找到官方启动器设置文件，跳过写入：" + path); return; }
            string firstBackup = path + ".calradialink-original";
            if (!File.Exists(firstBackup)) File.Copy(path, firstBackup);
            File.Copy(path, path + ".calradialink-last", true);
            // 现在的勾选是玩家自己的（不是助手上次写的）：先记住，切回单机时原样恢复
            if (!IsHelperState(path))
            {
                File.Copy(path, SinglePath(path), true);
                Log.Info("记住了你现在的单机模组勾选（" + Selected(path).Count + " 个模块），切回单机时恢复");
            }

            var doc = XDocument.Load(path);
            var mods = ModDatas(doc);

            var existing = mods.Elements("UserModData").ToList();
            XElement Find(string id) => existing.FirstOrDefault(e => ModuleIndex.Eq(e.Element("Id")?.Value?.Trim(), id));

            var result = new List<XElement>();
            foreach (var id in loadOrder)
            {
                var e = Find(id);
                var m = idx?.Find(id);
                if (e == null)
                {
                    e = new XElement("UserModData",
                        new XElement("Id", m?.Id ?? id),
                        new XElement("LastKnownVersion", m?.Version ?? ""),
                        new XElement("IsSelected", "true"));
                }
                else
                {
                    existing.Remove(e);
                    SetChild(e, "IsSelected", "true");
                }
                result.Add(e);
            }
            foreach (var e in existing)
            {
                SetChild(e, "IsSelected", "false");
                result.Add(e);
            }
            mods.RemoveNodes();
            foreach (var e in result) mods.Add(e);
            SaveLike(doc, path);
            File.WriteAllLines(WrittenPath(path), loadOrder.Select(id => idx?.Find(id)?.Id ?? id));
        }

        static void SetChild(XElement e, string name, string value)
        {
            var c = e.Element(name);
            if (c == null) e.Add(new XElement(name, value)); else c.Value = value;
        }
    }

    public static class LoadOrder
    {
        static readonly string[] OfficialRank = { "Native", "SandBoxCore", "BirthAndDeath", "CustomBattle", "Sandbox", "StoryMode", "NavalDLC", "Multiplayer" };

        /// <summary>按依赖关系排序；没有约束时尽量保持 preferred 里的顺序。</summary>
        public static List<string> Sort(IEnumerable<string> ids, ModuleIndex idx, IList<string> preferred, List<string> warnings)
        {
            var nodes = new List<string>();
            foreach (var id in ids) if (!nodes.Any(n => ModuleIndex.Eq(n, id))) nodes.Add(idx.Find(id)?.Id ?? id);

            string Key(string id) => id.ToLowerInvariant();
            var rank = new Dictionary<string, double>();
            for (int i = 0; i < nodes.Count; i++)
            {
                string id = nodes[i];
                int p = preferred == null ? -1 : IndexOf(preferred, id);
                int o = IndexOf(OfficialRank, id);
                var m = idx.Find(id);
                double r;
                if (p >= 0) r = p;
                else if (o >= 0) r = 1000 + o;
                else if (m != null && m.Official) r = 1500;
                else r = 3000;
                rank[Key(id)] = r + i / 10000.0;
            }

            var succ = nodes.ToDictionary(Key, _ => new HashSet<string>());
            var indeg = nodes.ToDictionary(Key, _ => 0);
            void Edge(string a, string b)
            {
                string ka = Key(a), kb = Key(b);
                if (ka == kb || !succ.ContainsKey(ka) || !succ.ContainsKey(kb)) return;
                if (succ[ka].Add(kb)) indeg[kb]++;
            }
            foreach (var id in nodes)
            {
                var m = idx.Find(id);
                if (m == null) continue;
                foreach (var b in m.LoadBefore) Edge(b, id);
                foreach (var a in m.LoadAfter) Edge(id, a);
            }

            var byKey = nodes.ToDictionary(Key, n => n);
            var result = new List<string>();
            var remaining = new HashSet<string>(nodes.Select(Key));
            while (remaining.Count > 0)
            {
                var ready = remaining.Where(k => indeg[k] == 0).OrderBy(k => rank[k]).FirstOrDefault();
                if (ready == null)
                {
                    var stuck = remaining.OrderBy(k => rank[k]).ToList();
                    warnings?.Add("这些模组的加载顺序有循环依赖，按原顺序放：" + string.Join("、", stuck.Select(k => byKey[k])));
                    result.AddRange(stuck.Select(k => byKey[k]));
                    break;
                }
                remaining.Remove(ready);
                result.Add(byKey[ready]);
                foreach (var s in succ[ready]) indeg[s]--;
            }

            if (warnings != null)
                foreach (var id in result)
                {
                    var m = idx.Find(id);
                    if (m == null) { warnings.Add($"本机找不到模组 {id}"); continue; }
                    foreach (var dep in m.RequiredDeps)
                        if (!result.Any(x => ModuleIndex.Eq(x, dep)))
                            warnings.Add($"{m.Name} 需要 {dep}，但它没在列表里");
                }
            return result;
        }

        static int IndexOf(IList<string> list, string id)
        {
            for (int i = 0; i < list.Count; i++) if (ModuleIndex.Eq(list[i], id)) return i;
            return -1;
        }
    }

    public static class GameLauncher
    {
        public static string ExePath(GameInfo g)
        {
            string blse = Path.Combine(g.BinDir, "Bannerlord.BLSE.Standalone.exe");
            return File.Exists(blse) ? blse : Path.Combine(g.BinDir, "Bannerlord.exe");
        }

        public static string Args(IEnumerable<string> order) => "/singleplayer _MODULES_*" + string.Join("*", order) + "*_MODULES_";

        /// <summary>这个游戏目录下的骑砍2或官方启动器是否在运行（给了 g 就只看这个目录里的进程）。</summary>
        public static bool IsRunning(GameInfo g = null, int exceptServerPid = 0)
        {
            string root = g == null ? null : Path.GetFullPath(g.Dir).TrimEnd('\\') + "\\";
            foreach (var n in new[] { "Bannerlord", "Bannerlord.BLSE.Standalone", "Bannerlord.Native", "TaleWorlds.MountAndBlade.Launcher" })
            {
                bool found = false;
                foreach (var p in Process.GetProcessesByName(n))
                using (p)
                {
                    if (found) continue;
                    if (exceptServerPid > 0 && p.Id == exceptServerPid && n == "Bannerlord") continue;
                    if (root == null) { found = true; continue; }
                    string path = null;
                    try { path = p.MainModule.FileName; } catch { }
                    found = path == null || path.StartsWith(root, StringComparison.OrdinalIgnoreCase); // 读不到路径时按「在运行」处理
                }
                if (found) return true;
            }
            return false;
        }

        // The assistant's Steam P2P transport uses its own App ID. Never pass it to the game.
        internal static ProcessStartInfo Prepare(GameInfo g, string exe, string args)
        {
            var start = new ProcessStartInfo(exe, args) { WorkingDirectory = g.BinDir, UseShellExecute = false };
            start.EnvironmentVariables.Remove(ClientRejoin.RequestId);
            foreach (string name in new[] { "SteamAppId", "SteamGameId", "SteamOverlayGameId" })
                start.EnvironmentVariables.Remove(name);
            if (!string.IsNullOrEmpty(g.SteamLibrary))
            {
                start.EnvironmentVariables["SteamAppId"] = GameLocator.AppId;
                start.EnvironmentVariables["SteamGameId"] = GameLocator.AppId;
            }
            return start;
        }

        public static void Launch(GameInfo g, IEnumerable<string> order)
        {
            string exe = ExePath(g);
            if (!File.Exists(exe)) throw new FileNotFoundException("找不到游戏程序：" + exe);
            string args = Args(order);
            Log.Info("启动游戏：" + Path.GetFileName(exe) + " " + args);
            using (Process.Start(Prepare(g, exe, args))) { }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool DeleteFile(string name);

        /// <summary>去掉从网上下载的 DLL 带的「已锁定」标记（Zone.Identifier），否则游戏可能加载失败。</summary>
        public static int UnblockDlls(params string[] dirs)
        {
            int n = 0;
            foreach (var dir in dirs)
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
                foreach (var f in Directory.EnumerateFiles(dir, "*.dll", SearchOption.AllDirectories))
                    if (DeleteFile(f + ":Zone.Identifier")) n++;
            }
            return n;
        }
    }
}
