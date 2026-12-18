using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace CalradiaLink
{
    public class PackFile
    {
        public string P { get; set; }  // 相对路径，/ 分隔
        public long S { get; set; }    // 大小
        public string H { get; set; }  // sha256
    }

    public class PackMod
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Version { get; set; }
        public string Folder { get; set; }
        public string Source { get; set; }
        public string WorkshopId { get; set; }
        public string AddedBy { get; set; }
        /// <summary>创意工坊、CoopNightly 和旧版的外部依赖只比对版本。</summary>
        public bool SelfInstall { get; set; }
        public long Size { get; set; }
        public string Hash { get; set; }
        public List<PackFile> Files { get; set; } = new List<PackFile>();
    }

    public class PackOfficial
    {
        public string Id { get; set; }
        public string Version { get; set; }
    }

    /// <summary>整合包清单：游戏版本 + 加载顺序 + 每个模组的文件列表和哈希。</summary>
    public class Modpack
    {
        public int Format { get; set; } = 1;
        public string Name { get; set; }
        public int Revision { get; set; }
        public string GameVersion { get; set; }
        public string GameBuild { get; set; }
        public string PublishedBy { get; set; }
        public string PublishedAt { get; set; }
        public List<string> LoadOrder { get; set; } = new List<string>();
        public List<PackOfficial> Official { get; set; } = new List<PackOfficial>();
        public List<PackMod> Mods { get; set; } = new List<PackMod>();

        public PackMod FindMod(string id) => Mods.FirstOrDefault(m => ModuleIndex.Eq(m.Id, id));
        public long ModsSize() => Mods.Sum(m => m.Size);
        public string ContentHash() => Hashing.Sha256Text(
            (GameVersion ?? "") + "|" + string.Join("*", LoadOrder) + "|" + string.Join(",", Mods.Select(m => m.Id + ":" + m.Hash)));
        public string Summary()
        {
            int self = Mods.Count(m => m.SelfInstall);
            var coop = FindMod(CoopSupport.ModuleId);
            return $"「{Name}」第 {Revision} 版 · {Mods.Count} 个模组" + (self > 0 ? $"（{self} 个各自安装）" : "")
                   + (coop != null && !coop.SelfInstall ? $" · 含 Coop {coop.Version}" : "")
                   + (ModsSize() > 0 ? $" · {Fmt.Size(ModsSize())}" : "") + $" · 游戏 {GameVersion} · {PublishedBy} 发布于 {PublishedAt}";
        }
    }

    public static class PackBuilder
    {
        static readonly string[] SkipNames = { "desktop.ini", "thumbs.db", ".ds_store" };

        public static Modpack Build(string name, string publisher, int revision, GameInfo g, ModuleIndex idx,
            IList<string> loadOrder, HashCache cache, Modpack previous, Action<string> status)
        {
            var p = new Modpack
            {
                Name = string.IsNullOrWhiteSpace(name) ? "我们的整合包" : name.Trim(),
                Revision = revision,
                GameVersion = g.Version,
                GameBuild = g.BuildId,
                PublishedBy = publisher,
                PublishedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
            };
            foreach (var id in loadOrder)
            {
                var m = idx.Find(id);
                if (m == null) throw new InvalidOperationException("本机找不到模组 " + id + "，没法发布");
                p.LoadOrder.Add(m.Id);
                if (m.Official) { p.Official.Add(new PackOfficial { Id = m.Id, Version = m.Version }); continue; }
                status?.Invoke("正在计算 " + m.Name + " 的文件哈希…");
                var pm = BuildMod(m, cache);
                pm.AddedBy = previous?.FindMod(m.Id)?.AddedBy ?? publisher;
                p.Mods.Add(pm);
            }
            cache.Save();
            return p;
        }

        public static PackMod BuildMod(ModuleInfo m, HashCache cache)
        {
            if (CoopSupport.IsSelfInstall(m))
                return new PackMod
                {
                    Id = m.Id, Name = m.Name, Version = m.Version, Folder = m.IsWorkshop ? PathUtil.SafeName(m.Id) : m.Folder,
                    Source = m.Source, WorkshopId = m.WorkshopId, SelfInstall = true,
                    Hash = Hashing.Sha256Text("self|" + m.Id + "|" + m.Version),
                };
            var files = new List<PackFile>();
            foreach (var f in Directory.EnumerateFiles(m.Dir, "*", SearchOption.AllDirectories))
            {
                string rel = PathUtil.Rel(m.Dir, f);
                if (CoopSupport.IsCoop(m.Id) && !CoopSupport.ClientFile(rel)) continue;
                if (SkipNames.Contains(Path.GetFileName(rel).ToLowerInvariant())) continue;
                files.Add(new PackFile { P = rel, S = new FileInfo(f).Length, H = cache.Get(f) });
            }
            if (CoopSupport.IsCoop(m.Id) &&
                (!files.Any(x => ModuleIndex.Eq(x.P, "SubModule.xml")) ||
                 !files.Any(x => ModuleIndex.Eq(x.P, "bin/Win64_Shipping_Client/Coop.dll"))))
                throw new InvalidDataException("本地 Coop 缺少 SubModule.xml 或 Coop.dll。请先安装完整的客户端。");
            files.Sort((a, b) => string.CompareOrdinal(a.P, b.P));
            return new PackMod
            {
                Id = m.Id,
                Name = m.Name,
                Version = m.Version,
                // 创意工坊模组的文件夹名是数字 ID，装到别人的 Modules 里时改用模组 Id 当文件夹名
                Folder = m.IsWorkshop ? PathUtil.SafeName(m.Id) : m.Folder,
                Source = m.Source,
                WorkshopId = m.WorkshopId,
                Files = files,
                Size = files.Sum(x => x.S),
                Hash = ModHash(files),
            };
        }

        // 旧清单只记录 Coop 版本。导出时升级副本，不更改正在提供给房间的清单和版本号。
        public static Modpack ForExport(Modpack published, ModuleIndex idx, HashCache cache)
        {
            var old = published.FindMod(CoopSupport.ModuleId);
            if (old == null || !old.SelfInstall || old.Source == "workshop") return published;
            var local = idx.Find(CoopSupport.ModuleId);
            if (local == null || local.IsWorkshop || !CoopSupport.SameVersion(local.Version, old.Version))
                throw new InvalidOperationException($"本机没有对应的本地 Coop {old.Version}。请先安装该版本，或按现有版本重新发布。");
            var copy = Json.Deserialize<Modpack>(Json.Serialize(published));
            var full = BuildMod(local, cache);
            full.AddedBy = old.AddedBy;
            copy.Mods[copy.Mods.IndexOf(copy.FindMod(old.Id))] = full;
            return copy;
        }

        public static string ModHash(IEnumerable<PackFile> files) =>
            Hashing.Sha256Text(string.Join("\n", files.Select(f => f.P + "|" + f.S + "|" + f.H)));
    }

    /// <summary>
    /// 更新包（.calpatch，其实是 zip）：update.json 里是完整的新清单，文件只放 Mods 列出的模组。
    /// 故意不叫 modpack.json，旧版助手打开时会直接说「不是整合包文件」，不会装到一半。
    /// </summary>
    public class UpdatePack
    {
        public const string Entry = "update.json";
        public const string Extension = ".calpatch";
        public const int CurrentFormat = 1;

        public int Format { get; set; } = CurrentFormat;
        /// <summary>基于第几版做的（0 = 没有旧版本记录，房主自己勾的）。</summary>
        public int BaseRevision { get; set; }
        public string CreatedAt { get; set; }
        /// <summary>包里带了文件的模组 Id。</summary>
        public List<string> Mods { get; set; } = new List<string>();
        public Modpack Pack { get; set; }

        public bool Has(string id) => Mods.Any(x => ModuleIndex.Eq(x, id));
        public string BaseText => BaseRevision > 0 ? $"第 {BaseRevision} 版" : "旧版本";
    }

    /// <summary>发布、导出时记下的清单。导出更新包时拿它和现在比，找出新增和改动的模组。</summary>
    public class PackSnapshot
    {
        public string Kind { get; set; }      // publish / export / update
        public string SavedAt { get; set; }
        public Modpack Pack { get; set; }

        public string KindText => Kind == "publish" ? "发布" : Kind == "update" ? "导出更新包" : "导出完整包";
        public string Label => $"第 {Pack.Revision} 版（{KindText}，{SavedAt}）";
    }

    public static class PackSnapshots
    {
        public const int Keep = 20;
        static long lastTicks;

        /// <summary>记下一版清单。和最近一条一样就不重复记；只留最近 Keep 条。出错只写日志。</summary>
        public static void Record(string dir, Modpack pack, string kind)
        {
            if (pack == null) return;
            try
            {
                var last = List(dir, 1).FirstOrDefault();
                if (last != null && last.Pack.Revision == pack.Revision && last.Pack.Name == pack.Name && last.Pack.ContentHash() == pack.ContentHash()) return;
                var now = DateTime.Now;
                var snap = new PackSnapshot { Kind = kind, SavedAt = kind == "publish" ? pack.PublishedAt ?? now.ToString("yyyy-MM-dd HH:mm") : now.ToString("yyyy-MM-dd HH:mm"), Pack = pack };
                // 文件名按时间排序；同一毫秒里记两条（发布时先补记上一版）也要分得出先后
                long t = lastTicks = Math.Max(now.Ticks, lastTicks + 1);
                Json.Save(Path.Combine(dir, $"{new DateTime(t):yyyyMMdd-HHmmss-fffffff}-r{pack.Revision}-{kind}.json"), snap);
                foreach (var old in Files(dir).Skip(Keep)) File.Delete(old);
            }
            catch (Exception ex) { Log.Warn("记录整合包版本失败：" + ex.Message); }
        }

        /// <summary>最近的在前面。</summary>
        public static List<PackSnapshot> List(string dir, int max = Keep) =>
            Files(dir).Take(max).Select(f => Json.Load<PackSnapshot>(f)).Where(s => s?.Pack != null).ToList();

        static IEnumerable<string> Files(string dir) =>
            Directory.Exists(dir) ? Directory.GetFiles(dir, "*.json").OrderByDescending(f => Path.GetFileName(f), StringComparer.Ordinal) : Enumerable.Empty<string>();

        /// <summary>可以当「朋友现在的版本」的记录：和 current 不一样的，最近的在前（默认用第一条）。</summary>
        public static List<PackSnapshot> Bases(IEnumerable<PackSnapshot> all, Modpack current)
        {
            string now = current.ContentHash();
            return all.Where(s => s.Pack.ContentHash() != now).ToList();
        }

        /// <summary>和 basePack 比，新加或文件有变化、要放进更新包的模组（各自安装的不算）。</summary>
        public static List<PackMod> Changed(Modpack basePack, Modpack current) =>
            current.Mods.Where(m => !m.SelfInstall && !Same(basePack?.FindMod(m.Id), m)).ToList();

        public static bool Same(PackMod old, PackMod now) =>
            old != null && !old.SelfInstall && string.Equals(old.Hash, now.Hash, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 一次传多个文件的简单流格式：
    /// "CLB1" + 重复 [int32 路径字节数][路径 UTF-8][int64 大小][数据] + int32 0
    /// </summary>
    public static class Bundle
    {
        static readonly byte[] Magic = Encoding.ASCII.GetBytes("CLB1");

        public static long ComputeLength(string baseDir, IEnumerable<string> rels)
        {
            long n = 4 + 4;
            foreach (var rel in rels)
                n += 4 + Encoding.UTF8.GetByteCount(rel) + 8 + new FileInfo(PathUtil.SafeCombine(baseDir, rel)).Length;
            return n;
        }

        public static void Write(Stream output, string baseDir, IEnumerable<string> rels, Action<long> progress)
        {
            var buf = new byte[1 << 20];
            long done = 0;
            output.Write(Magic, 0, 4);
            foreach (var rel in rels)
            {
                string full = PathUtil.SafeCombine(baseDir, rel);
                byte[] pb = Encoding.UTF8.GetBytes(rel);
                using (var fs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16))
                {
                    long len = fs.Length;
                    WriteInt32(output, pb.Length);
                    output.Write(pb, 0, pb.Length);
                    WriteInt64(output, len);
                    long left = len;
                    while (left > 0)
                    {
                        int r = fs.Read(buf, 0, (int)Math.Min(buf.Length, left));
                        if (r <= 0) throw new IOException("文件在发送过程中变小了：" + rel);
                        output.Write(buf, 0, r);
                        left -= r;
                        done += r;
                        progress?.Invoke(done);
                    }
                }
            }
            WriteInt32(output, 0);
            output.Flush();
        }

        /// <summary>读取文件流。targetFor 返回要写到的完整路径（null 表示丢弃）；每个文件写完调用 onFile(相对路径, 大小, sha256)。</summary>
        public static void Read(Stream input, Func<string, long, string> targetFor, Action<string, long, string> onFile, Action<long> progress)
        {
            var buf = new byte[1 << 20];
            var magic = ReadExact(input, 4);
            if (!magic.SequenceEqual(Magic)) throw new InvalidDataException("数据格式不对（不是联机助手的文件包）");
            long done = 0;
            while (true)
            {
                int pl = ReadInt32(input);
                if (pl == 0) break;
                if (pl < 0 || pl > 8192) throw new InvalidDataException("文件包损坏");
                string rel = Encoding.UTF8.GetString(ReadExact(input, pl));
                long size = ReadInt64(input);
                if (size < 0) throw new InvalidDataException("文件包损坏");
                string target = targetFor(rel, size);
                FileStream fs = null;
                if (target != null)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    fs = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
                }
                using (var sha = SHA256.Create())
                {
                    try
                    {
                        long left = size;
                        while (left > 0)
                        {
                            int r = input.Read(buf, 0, (int)Math.Min(buf.Length, left));
                            if (r <= 0) throw new EndOfStreamException("连接中断，文件没传完：" + rel);
                            sha.TransformBlock(buf, 0, r, null, 0);
                            fs?.Write(buf, 0, r);
                            left -= r;
                            done += r;
                            progress?.Invoke(done);
                        }
                        sha.TransformFinalBlock(buf, 0, 0);
                    }
                    finally { fs?.Dispose(); }
                    onFile?.Invoke(rel, size, Hashing.Hex(sha.Hash));
                }
            }
        }

        static void WriteInt32(Stream s, int v) => s.Write(BitConverter.GetBytes(v), 0, 4);
        static void WriteInt64(Stream s, long v) => s.Write(BitConverter.GetBytes(v), 0, 8);
        static int ReadInt32(Stream s) => BitConverter.ToInt32(ReadExact(s, 4), 0);
        static long ReadInt64(Stream s) => BitConverter.ToInt64(ReadExact(s, 8), 0);

        static byte[] ReadExact(Stream s, int n)
        {
            var b = new byte[n];
            int off = 0;
            while (off < n)
            {
                int r = s.Read(b, off, n - off);
                if (r <= 0) throw new EndOfStreamException("连接中断");
                off += r;
            }
            return b;
        }
    }

    /// <summary>两版整合包差在哪：新加 / 更新 / 去掉了哪些模组。</summary>
    public class PackDiff
    {
        public List<PackMod> Added = new List<PackMod>();
        public List<PackMod> Removed = new List<PackMod>();
        public List<(PackMod Old, PackMod New)> Updated = new List<(PackMod Old, PackMod New)>();
        public bool OrderChanged;
        public bool IsEmpty => Added.Count == 0 && Removed.Count == 0 && Updated.Count == 0 && !OrderChanged;

        public static PackDiff Compare(Modpack oldPack, Modpack newPack)
        {
            var d = new PackDiff();
            if (newPack == null) return d;
            var oldMods = oldPack?.Mods ?? new List<PackMod>();
            foreach (var m in newPack.Mods)
            {
                var o = oldMods.FirstOrDefault(x => ModuleIndex.Eq(x.Id, m.Id));
                if (o == null) d.Added.Add(m);
                else if (o.Hash != m.Hash || o.Version != m.Version) d.Updated.Add((o, m));
            }
            foreach (var o in oldMods) if (newPack.FindMod(o.Id) == null) d.Removed.Add(o);
            if (oldPack != null) d.OrderChanged = !oldPack.LoadOrder.SequenceEqual(newPack.LoadOrder, StringComparer.OrdinalIgnoreCase);
            return d;
        }

        public string Describe(int max = 6)
        {
            string Names(IEnumerable<string> xs)
            {
                var l = xs.ToList();
                return string.Join("、", l.Take(max)) + (l.Count > max ? $" 等 {l.Count} 个" : "");
            }
            var parts = new List<string>();
            if (Added.Count > 0) parts.Add("新加了 " + Names(Added.Select(m => m.Name ?? m.Id)));
            if (Updated.Count > 0) parts.Add("更新了 " + Names(Updated.Select(u => u.Old.Version != u.New.Version
                ? $"{u.New.Name ?? u.New.Id}（{u.Old.Version} → {u.New.Version}）" : (u.New.Name ?? u.New.Id))));
            if (Removed.Count > 0) parts.Add("去掉了 " + Names(Removed.Select(m => m.Name ?? m.Id)));
            if (parts.Count == 0 && OrderChanged) parts.Add("调整了加载顺序");
            return string.Join("；", parts);
        }
    }
}
