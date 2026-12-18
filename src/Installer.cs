using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace CalradiaLink
{
    public enum ModState { UpToDate, Missing, Changed, SelfMissing, SelfOutdated }

    public class ModPlan
    {
        public PackMod Mod;
        public ModuleInfo Local;
        public string TargetDir;
        public ModState State;
        public bool ReplaceFolder; // 目标文件夹里是另一个模组，需要整个先备份
        public List<PackFile> Download = new List<PackFile>();
        public List<string> Delete = new List<string>();
        public string Note;

        public long DownloadBytes => Download.Sum(f => f.S);
        public bool NeedsWork => Download.Count > 0 || Delete.Count > 0 || ReplaceFolder;

        public string StateText
        {
            get
            {
                switch (State)
                {
                    case ModState.UpToDate: return "已一致";
                    case ModState.Missing: return "需要下载";
                    case ModState.SelfMissing: return "⚠ 要自己安装";
                    case ModState.SelfOutdated: return "⚠ 版本不同，要自己更新";
                    default: return $"需要更新（{Download.Count} 个文件变了" + (Delete.Count > 0 ? $"，删 {Delete.Count} 个" : "") + "）";
                }
            }
        }
    }

    public class SyncPlan
    {
        public Modpack Pack;
        public List<ModPlan> Mods = new List<ModPlan>();
        public List<string> Warnings = new List<string>();
        public bool GameVersionMismatch;
        public long TotalBytes => Mods.Sum(m => m.DownloadBytes);
        public int NeedCount => Mods.Count(m => m.NeedsWork);
        /// <summary>要成员自己安装/更新的模组（不经房主转发）。</summary>
        public List<ModPlan> SelfNeeded => Mods.Where(m => m.State == ModState.SelfMissing || m.State == ModState.SelfOutdated).ToList();
        /// <summary>文件同步好了，自己装的也齐了。</summary>
        public bool Ready => NeedCount == 0 && SelfNeeded.Count == 0;
    }

    public interface IFileFetcher
    {
        void Fetch(PackMod mod, List<PackFile> files, string stagingDir, Action<long> progress);
    }

    public class HttpFetcher : IFileFetcher
    {
        readonly SyncClient client;
        public HttpFetcher(SyncClient c) { client = c; }
        public void Fetch(PackMod mod, List<PackFile> files, string stagingDir, Action<long> progress) =>
            client.Download(mod, files, stagingDir, progress);
    }

    /// <summary>从导出的整合包文件（.calpack）或更新包（.calpatch）里取文件。两种都是 zip。</summary>
    public class ZipFetcher : IFileFetcher, IDisposable
    {
        readonly ZipArchive zip;
        /// <summary>更新包的说明；完整包是 null。</summary>
        public UpdatePack Update { get; }

        public ZipFetcher(string path)
        {
            zip = ZipFile.OpenRead(path);
            try { Update = ReadUpdate(zip); }
            catch { zip.Dispose(); throw; }
        }

        public static Modpack ReadManifest(string path) => ReadManifest(path, out _);

        /// <summary>读清单。是更新包时 update 不为 null，返回的是它带的完整新清单。</summary>
        public static Modpack ReadManifest(string path, out UpdatePack update)
        {
            using (var z = ZipFile.OpenRead(path))
            {
                update = ReadUpdate(z);
                if (update != null) return update.Pack;
                var e = z.GetEntry("modpack.json") ?? throw new InvalidDataException("这不是整合包文件（里面没有 modpack.json）");
                return Json.Deserialize<Modpack>(ReadText(e));
            }
        }

        static UpdatePack ReadUpdate(ZipArchive z)
        {
            var e = z.GetEntry(UpdatePack.Entry);
            if (e == null) return null;
            var u = Json.Deserialize<UpdatePack>(ReadText(e));
            if (u?.Pack == null) throw new InvalidDataException("更新包损坏（里面没有清单）");
            if (z.GetEntry("modpack.json") != null || u.Mods == null || u.Pack.Mods == null ||
                u.Format < 1 || u.Mods.Distinct(StringComparer.OrdinalIgnoreCase).Count() != u.Mods.Count ||
                u.Mods.Any(id => string.IsNullOrWhiteSpace(id) || u.Pack.FindMod(id)?.SelfInstall != false))
                throw new InvalidDataException("更新包清单无效，请让房主重新导出。");
            if (u.Format > UpdatePack.CurrentFormat) throw new InvalidDataException("这个更新包是新版助手做的，请先更新助手。");
            return u;
        }

        static string ReadText(ZipArchiveEntry e)
        {
            using (var sr = new StreamReader(e.Open(), Encoding.UTF8)) return sr.ReadToEnd();
        }

        internal static string EntryName(PackMod mod, PackFile f) => "mods/" + PathUtil.SafeName(mod.Id) + "/" + f.P;

        /// <summary>要装的文件不在包里的模组。更新包只带部分模组，不在里面的必须本来就一致。</summary>
        public List<ModPlan> Lacking(SyncPlan plan)
        {
            if (Update != null && plan.GameVersionMismatch)
                throw new InvalidDataException("游戏版本不匹配，请先切换到 " + plan.Pack.GameVersion + "。");
            if (Update != null && plan.Mods.Any(m => Update.Has(m.Mod.Id) && (m.ReplaceFolder || m.Local?.Official == true)))
                throw new InvalidDataException("更新包目录与已有模组冲突，请先核对目录。");
            // 即使某个未勾选的模组只多出一个文件，也不能用更新包把它删掉。
            return plan.Mods.Where(m => (Update != null && !Update.Has(m.Mod.Id) && m.NeedsWork) ||
                m.Download.Any(f => zip.GetEntry(EntryName(m.Mod, f)) == null)).ToList();
        }

        public string LackingText(List<ModPlan> lacking) => LackingText(Update, lacking);

        public static string LackingText(UpdatePack update, List<ModPlan> lacking)
        {
            var names = lacking.Select(m => m.Mod.Name ?? m.Mod.Id).ToList();
            string list = string.Join("、", names.Take(8)) + (names.Count > 8 ? $" 等 {names.Count} 个模组" : "");
            if (update == null) return $"整合包文件不完整，缺少 {list} 的文件。请重新下载或导出。";
            return (update.BaseRevision > 0 ? $"这个更新包是基于第 {update.BaseRevision} 版做的" : "这个更新包只带了部分模组的文件")
                   + $"，你这里的 {list} 和它不一致。请先导入完整包或在线同步。";
        }

        public void Fetch(PackMod mod, List<PackFile> files, string stagingDir, Action<long> progress)
        {
            long done = 0;
            var buf = new byte[1 << 20];
            foreach (var f in files)
            {
                var e = zip.GetEntry(EntryName(mod, f))
                        ?? throw new InvalidDataException($"整合包文件里缺少 {mod.Name}/{f.P}");
                string target = PathUtil.SafeCombine(stagingDir, f.P);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                using (var src = e.Open())
                using (var dst = new FileStream(target, FileMode.Create, FileAccess.Write))
                {
                    int r;
                    while ((r = src.Read(buf, 0, buf.Length)) > 0) { dst.Write(buf, 0, r); done += r; progress?.Invoke(done); }
                }
                if (!string.Equals(Hashing.Sha256File(target), f.H, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"{mod.Name}/{f.P} 校验失败，整合包文件可能损坏");
            }
        }

        public void Dispose() => zip.Dispose();
    }

    public static class Installer
    {
        public static SyncPlan Plan(Modpack pack, GameInfo g, ModuleIndex idx, HashCache cache)
        {
            var plan = new SyncPlan { Pack = pack };
            if (!string.IsNullOrEmpty(pack.GameVersion) && !string.Equals(pack.GameVersion, g.Version, StringComparison.OrdinalIgnoreCase))
            {
                plan.GameVersionMismatch = true;
                plan.Warnings.Add($"游戏版本不一样：整合包是 {pack.GameVersion}，你是 {g.Version}。请在 Steam 里把游戏切到同一版本（游戏属性 → 测试版）。");
            }
            foreach (var o in pack.Official)
            {
                var m = idx.Find(o.Id);
                if (m == null) plan.Warnings.Add($"你没有官方模块 {o.Id}（如果是 DLC，需要购买/安装）");
            }

            foreach (var pm in pack.Mods)
            {
                if (pm.SelfInstall) { plan.Mods.Add(PlanSelf(pm, idx, plan)); continue; }
                var mp = new ModPlan { Mod = pm };
                var locals = idx.FindAll(pm.Id);
                var local = locals.FirstOrDefault(x => !x.IsWorkshop);
                var ws = locals.FirstOrDefault(x => x.IsWorkshop);
                if (CoopSupport.IsCoop(pm.Id) && locals.Count > 1)
                    throw new InvalidOperationException("检测到多份 Coop。请只保留一份，避免加载错误。");

                if (local == null && ws != null)
                {
                    var wsDiff = Diff(pm, ws.Dir, cache);
                    if (wsDiff.Item1.Count == 0 && wsDiff.Item2.Count == 0)
                    {
                        mp.Local = ws;
                        mp.TargetDir = ws.Dir;
                        mp.State = ModState.UpToDate;
                        mp.Note = "用的是创意工坊里的版本";
                        plan.Mods.Add(mp);
                        continue;
                    }
                    if (CoopSupport.IsCoop(pm.Id))
                        throw new InvalidOperationException("创意工坊里的 Coop 与整合包不同。请等 Steam 更新，或取消订阅后再导入。助手没有改动创意工坊。");
                    mp.Note = $"你在创意工坊订阅了不同版本的 {pm.Name}，会和整合包冲突：同步后请在 Steam 里取消订阅它";
                    plan.Warnings.Add(mp.Note);
                }

                if (local != null)
                {
                    mp.Local = local;
                    mp.TargetDir = local.Dir;
                }
                else
                {
                    mp.TargetDir = Path.Combine(g.ModulesDir, PathUtil.SafeName(pm.Folder ?? pm.Id));
                    if (Directory.Exists(mp.TargetDir))
                    {
                        var other = ModuleScanner.TryRead(mp.TargetDir, "local", null);
                        if (other == null || !ModuleIndex.Eq(other.Id, pm.Id))
                        {
                            mp.ReplaceFolder = true;
                            mp.Note = $"Modules\\{Path.GetFileName(mp.TargetDir)} 里原来是别的东西，会先整个备份";
                        }
                    }
                }

                if (Directory.Exists(mp.TargetDir) && !mp.ReplaceFolder)
                {
                    var d = Diff(pm, mp.TargetDir, cache);
                    mp.Download = d.Item1;
                    mp.Delete = d.Item2;
                    mp.State = mp.NeedsWork ? ModState.Changed : ModState.UpToDate;
                }
                else
                {
                    mp.Download = pm.Files.ToList();
                    mp.State = ModState.Missing;
                }
                plan.Mods.Add(mp);
            }
            cache.Save();
            return plan;
        }

        /// <summary>各自安装的模组：只看本机有没有、版本对不对。</summary>
        static ModPlan PlanSelf(PackMod pm, ModuleIndex idx, SyncPlan plan)
        {
            var mp = new ModPlan { Mod = pm };
            var locals = idx.FindAll(pm.Id);
            string how = CoopSupport.IsCoop(pm.Id)
                ? "在「整合包」或「启动游戏」页点「获取 / 更新 Coop…」"
                : !string.IsNullOrEmpty(pm.WorkshopId) ? "在 Steam 创意工坊订阅它（双击这一行打开页面）" : "问房主从哪里装";
            var match = locals.FirstOrDefault(x => CoopSupport.SameVersion(x.Version, pm.Version));
            if (match != null)
            {
                mp.Local = match;
                mp.TargetDir = match.Dir;
                mp.State = ModState.UpToDate;
                mp.Note = (match.IsWorkshop ? "创意工坊版" : "自己安装的") + "，版本一致";
                if (locals.Count > 1)
                {
                    mp.Note += "；⚠ 你有两份，删掉或取消订阅另一份，免得游戏加载错";
                    plan.Warnings.Add($"{pm.Name}：你本机有两份（本地和创意工坊），删掉或取消订阅其中一份");
                }
            }
            else if (locals.Count > 0)
            {
                mp.Local = locals[0];
                mp.TargetDir = locals[0].Dir;
                mp.State = ModState.SelfOutdated;
                bool mineNewer = CoopSupport.CompareVersion(locals[0].Version, pm.Version) > 0;
                mp.Note = mineNewer
                    ? $"你的 {locals[0].Version} 比房主的 {pm.Version} 新：让房主更新后重新发布整合包"
                    : $"你的是 {locals[0].Version}，房主是 {pm.Version}：{how}";
                plan.Warnings.Add($"{pm.Name} 版本不同：" + mp.Note);
            }
            else
            {
                mp.State = ModState.SelfMissing;
                mp.Note = "不经房主转发，要自己装：" + how;
                plan.Warnings.Add($"缺少 {pm.Name} {pm.Version}（要自己装）：{how}");
            }
            return mp;
        }

        static Tuple<List<PackFile>, List<string>> Diff(PackMod pm, string dir, HashCache cache)
        {
            var download = new List<PackFile>();
            var delete = new List<string>();
            var local = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (Directory.Exists(dir))
                foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                    local[PathUtil.Rel(dir, f)] = f;
            var remote = new HashSet<string>(pm.Files.Select(f => f.P), StringComparer.OrdinalIgnoreCase);
            foreach (var f in pm.Files)
            {
                if (!local.TryGetValue(f.P, out var full)) { download.Add(f); continue; }
                if (new FileInfo(full).Length != f.S || !string.Equals(cache.Get(full), f.H, StringComparison.OrdinalIgnoreCase))
                    download.Add(f);
            }
            foreach (var rel in local.Keys)
            {
                if (CoopSupport.IsCoop(pm.Id) && !CoopSupport.ClientFile(rel)) continue;
                string name = Path.GetFileName(rel).ToLowerInvariant();
                if (name == "desktop.ini" || name == "thumbs.db") continue;
                if (!remote.Contains(rel)) delete.Add(rel);
            }
            return Tuple.Create(download, delete);
        }

        /// <summary>按计划下载并装好模组。被替换/删除的文件挪到 游戏目录\CalradiaLink_backup\时间\ 下。</summary>
        public static void Apply(SyncPlan plan, GameInfo g, IFileFetcher fetcher, HashCache cache, Action<string> status, Action<long, long> progress)
        {
            if (GameLauncher.IsRunning(g)) throw new InvalidOperationException("骑砍2或它的官方启动器正在运行，先关掉再同步");
            if (fetcher is ZipFetcher zf)
            {
                // 先确认要装的文件都在包里，免得装到一半才发现缺（更新包只带部分模组）
                var lacking = zf.Lacking(plan);
                if (lacking.Count > 0) throw new InvalidDataException(zf.LackingText(lacking));
            }
            long total = Math.Max(1, plan.TotalBytes), done = 0;
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fffffff");
            foreach (var mp in plan.Mods.Where(m => m.NeedsWork))
            {
                if (mp.Local != null && mp.Local.IsWorkshop) continue; // 不动创意工坊目录
                string staging = Path.Combine(g.StagingRoot, PathUtil.SafeName(mp.Mod.Id));
                string backup = Path.Combine(g.BackupRoot, stamp, PathUtil.SafeName(Path.GetFileName(mp.TargetDir)));

                // 断点续传：staging 里已经下好且校验通过的文件不再下载
                var need = new List<PackFile>();
                long already = 0;
                foreach (var f in mp.Download)
                {
                    string sp = PathUtil.SafeCombine(staging, f.P);
                    if (File.Exists(sp) && new FileInfo(sp).Length == f.S && string.Equals(Hashing.Sha256File(sp), f.H, StringComparison.OrdinalIgnoreCase))
                        already += f.S;
                    else need.Add(f);
                }
                done += already;
                if (need.Count > 0)
                {
                    string action = fetcher is ZipFetcher ? "正在解压" : "正在下载";
                    status?.Invoke($"{action} {mp.Mod.Name}（{need.Count} 个文件，{Fmt.Size(need.Sum(f => f.S))}）");
                    long baseDone = done;
                    fetcher.Fetch(mp.Mod, need, staging, n => progress?.Invoke(baseDone + n, total));
                    done += need.Sum(f => f.S);
                }
                progress?.Invoke(done, total);

                status?.Invoke($"正在安装 {mp.Mod.Name}");
                if (mp.ReplaceFolder && Directory.Exists(mp.TargetDir))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(backup));
                    Directory.Move(mp.TargetDir, backup + "_原文件夹");
                    Log.Info($"Modules\\{Path.GetFileName(mp.TargetDir)} 原来的内容已备份到 {backup}_原文件夹");
                }
                Directory.CreateDirectory(mp.TargetDir);
                foreach (var rel in mp.Delete)
                    PathUtil.MoveFileReplace(PathUtil.SafeCombine(mp.TargetDir, rel), PathUtil.SafeCombine(backup, rel));
                foreach (var f in mp.Download)
                {
                    string dst = PathUtil.SafeCombine(mp.TargetDir, f.P);
                    if (File.Exists(dst)) PathUtil.MoveFileReplace(dst, PathUtil.SafeCombine(backup, f.P));
                    PathUtil.MoveFileReplace(PathUtil.SafeCombine(staging, f.P), dst);
                    cache.Get(dst);
                }
                PathUtil.DeleteEmptyDirs(mp.TargetDir);
                PathUtil.TryDeleteDir(staging);
                Log.Info($"{mp.Mod.Name} 已装好" + (mp.Delete.Count > 0 || mp.Download.Any() ? $"（旧文件备份在 {backup}）" : ""));
            }
            if (Directory.Exists(g.StagingRoot)) PathUtil.DeleteEmptyDirs(g.StagingRoot);
            cache.Save();
        }

        /// <summary>导出整合包文件（zip）：modpack.json + 每个模组的文件。可以发网盘、GitHub Release，别人导入即可。返回实际导出的清单。</summary>
        public static Modpack Export(Modpack pack, ModuleIndex idx, string path, HashCache cache, Action<string> status, Action<long, long> progress)
        {
            pack = PackBuilder.ForExport(pack, idx, cache);
            WriteZip(pack, null, idx, path, cache, status, progress);
            return pack;
        }

        /// <summary>
        /// 导出更新包（.calpatch）：完整的新清单，但只放 modIds 这些模组的文件（各自安装的照样不放）。
        /// 给已经装好第 baseRevision 版的朋友用；baseRevision = 0 表示不知道基于哪一版。
        /// </summary>
        public static UpdatePack ExportUpdate(Modpack pack, int baseRevision, IEnumerable<string> modIds, ModuleIndex idx, string path, HashCache cache,
            Action<string> status, Action<long, long> progress)
        {
            pack = PackBuilder.ForExport(pack, idx, cache);
            var ids = modIds?.ToList() ?? new List<string>();
            var update = new UpdatePack { BaseRevision = Math.Max(0, baseRevision), CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm"), Pack = pack };
            foreach (var pm in pack.Mods)
                if (!pm.SelfInstall && ids.Any(x => ModuleIndex.Eq(x, pm.Id))) update.Mods.Add(pm.Id);
            WriteZip(pack, update, idx, path, cache, status, progress);
            return update;
        }

        static void WriteZip(Modpack pack, UpdatePack update, ModuleIndex idx, string path, HashCache cache, Action<string> status, Action<long, long> progress)
        {
            // 各自安装的模组不打进文件；更新包只放选中的模组
            var mods = pack.Mods.Where(pm => !pm.SelfInstall && (update == null || update.Has(pm.Id))).ToList();
            long total = Math.Max(1, mods.Sum(pm => pm.Size)), done = 0;
            string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var fs = new FileStream(tmp, FileMode.Create))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
                {
                    var me = zip.CreateEntry(update == null ? "modpack.json" : UpdatePack.Entry);
                    using (var sw = new StreamWriter(me.Open(), new UTF8Encoding(false))) sw.Write(update == null ? Json.Serialize(pack, true) : Json.Serialize(update, true));
                    var buf = new byte[1 << 20];
                    foreach (var pm in mods)
                    {
                        var m = idx.Find(pm.Id) ?? throw new InvalidOperationException("本机找不到模组 " + pm.Name);
                        status?.Invoke("正在打包 " + pm.Name);
                        foreach (var f in pm.Files)
                        {
                            string src = PathUtil.SafeCombine(m.Dir, f.P);
                            if (!File.Exists(src) || !string.Equals(cache.Get(src), f.H, StringComparison.OrdinalIgnoreCase))
                                throw new InvalidOperationException($"{pm.Name}/{f.P} 和整合包清单不一致，请先同步或重新发布");
                            var e = zip.CreateEntry(ZipFetcher.EntryName(pm, f), CompressionLevel.Optimal);
                            using (var es = e.Open())
                            using (var rs = File.OpenRead(src))
                            {
                                int r;
                                while ((r = rs.Read(buf, 0, buf.Length)) > 0) { es.Write(buf, 0, r); done += r; progress?.Invoke(done, total); }
                            }
                        }
                    }
                }
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
            cache.Save();
        }

        /// <summary>房主接受成员提交的模组：装进 Modules（原有同名文件夹先备份）。</summary>
        public static string AcceptSubmission(PendingSubmission s, GameInfo g, ModuleIndex idx)
        {
            if (GameLauncher.IsRunning(g)) throw new InvalidOperationException("骑砍2或它的官方启动器正在运行，先关掉再装模组");
            var existing = idx.FindAll(s.Id).FirstOrDefault(x => !x.IsWorkshop);
            string target = existing?.Dir ?? Path.Combine(g.ModulesDir, PathUtil.SafeName(s.Id));
            if (Directory.Exists(target))
            {
                string backup = Path.Combine(g.BackupRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss"), Path.GetFileName(target) + "_原文件夹");
                Directory.CreateDirectory(Path.GetDirectoryName(backup));
                Directory.Move(target, backup);
                Log.Info($"原来的 {Path.GetFileName(target)} 已备份到 {backup}");
            }
            PathUtil.MoveDirAnyVolume(s.FilesDir, target);
            PathUtil.TryDeleteDir(s.Dir);
            Log.Info($"已接受 {s.Nick} 提交的 {s.Name}，装到 Modules\\{Path.GetFileName(target)}");
            return target;
        }
    }
}
