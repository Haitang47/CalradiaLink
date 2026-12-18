using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Windows.Forms;
using static CalradiaLink.UiMetrics;

namespace CalradiaLink
{
    /// <summary>一份备份：某个存档在某个时间的 .sav（和 Coop 记录角色归属的同名 .json）。</summary>
    public class SaveBackupPoint
    {
        public string Save;
        public DateTime Time;          // 备份的时间
        public DateTime SourceTime;    // 当时 .sav 的修改时间
        public string Reason;          // start / game / stop / manual / restore
        public long Size;
        public bool HasJson;
        public string Dir;

        public string ReasonText =>
            Reason == "start" ? "开服时（玩之前的样子）" :
            Reason == "game" ? "游戏里存档 / 自动存档" :
            Reason == "stop" ? "关服后" :
            Reason == "restore" ? "恢复前的样子" : "手动备份";
        public string SavPath => Path.Combine(Dir, Save + ".sav");
        public string JsonPath => Path.Combine(Dir, Save + ".json");
    }

    /// <summary>
    /// Coop 存档自动备份。整个世界和每个人的角色都在房主的存档里，坏了就全没了，所以：
    /// 开服时备份一份（玩之前的样子），玩的时候每次存档（包括 Coop 的自动存档 saveautoN）备份一份，关服后再查一遍。
    /// 每个存档保留最近 10 份。恢复时存成一个新名字，不覆盖任何现有存档。
    /// </summary>
    public class SaveBackup
    {
        public const int Keep = 10;
        public static string SavesDirOverride, BackupRootOverride;

        static string Docs => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Mount and Blade II Bannerlord");
        public static string DefaultSavesDir => SavesDirOverride ?? Path.Combine(Docs, "Game Saves");
        public static string DefaultBackupRoot => BackupRootOverride ?? Path.Combine(Docs, "CalradiaLink_SaveBackups");

        public readonly string SavesDir, Root;
        readonly object gate = new object();

        public SaveBackup(string savesDir = null, string root = null)
        {
            SavesDir = savesDir ?? DefaultSavesDir;
            Root = root ?? DefaultBackupRoot;
        }

        static bool ValidName(string save) =>
            !string.IsNullOrWhiteSpace(save) && save.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && save != "." && save != "..";

        /// <summary>备份一个存档。和最近一份一样（.sav 没变）就跳过，返回 null。</summary>
        public SaveBackupPoint Backup(string save, string reason)
        {
            if (!ValidName(save)) return null;
            string sav = Path.Combine(SavesDir, save + ".sav");
            if (!File.Exists(sav)) return null;
            lock (gate)
            {
                var src = new FileInfo(sav);
                var last = List(save).FirstOrDefault();
                if (last != null && last.SourceTime == TrimMs(src.LastWriteTimeUtc) && last.Size == src.Length) return null;

                var now = DateTime.Now;
                string dir = Path.Combine(Root, save, now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + reason);
                for (int n = 2; Directory.Exists(dir); n++) dir = Path.Combine(Root, save, now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + reason + "-" + n);
                Directory.CreateDirectory(dir);
                try
                {
                    CopyShared(sav, Path.Combine(dir, save + ".sav"));
                    string json = Path.Combine(SavesDir, save + ".json");
                    bool hasJson = File.Exists(json);
                    if (hasJson) CopyShared(json, Path.Combine(dir, save + ".json"));
                    // 复制的时候游戏又写了一次：这份可能不完整，丢掉等下次
                    var after = new FileInfo(sav);
                    if (TrimMs(after.LastWriteTimeUtc) != TrimMs(src.LastWriteTimeUtc) || after.Length != src.Length)
                    {
                        Directory.Delete(dir, true);
                        return null;
                    }
                    var p = new SaveBackupPoint { Save = save, Time = now, SourceTime = TrimMs(src.LastWriteTimeUtc), Reason = reason, Size = src.Length, HasJson = hasJson, Dir = dir };
                    File.WriteAllText(Path.Combine(dir, "info.json"), Json.Serialize(new Dictionary<string, object>
                    {
                        ["save"] = save, ["time"] = now.ToString("o"), ["sourceTime"] = p.SourceTime.ToString("o"),
                        ["reason"] = reason, ["size"] = p.Size, ["hasJson"] = hasJson,
                    }));
                    Prune(save);
                    Log.Info($"已备份存档 {save}（{p.ReasonText}，{Fmt.Size(p.Size)}）");
                    return p;
                }
                catch
                {
                    try { Directory.Delete(dir, true); } catch { }
                    throw;
                }
            }
        }

        /// <summary>备份某个时间之后改过、而且已经写完（stableSeconds 秒没再变）的所有存档。</summary>
        public List<SaveBackupPoint> BackupChangedSince(DateTime sinceUtc, string reason, int stableSeconds = 8)
        {
            var done = new List<SaveBackupPoint>();
            if (!Directory.Exists(SavesDir)) return done;
            var cutoff = DateTime.UtcNow.AddSeconds(-stableSeconds);
            foreach (var f in new DirectoryInfo(SavesDir).GetFiles("*.sav"))
            {
                if (f.LastWriteTimeUtc <= sinceUtc || f.LastWriteTimeUtc > cutoff) continue;
                try { var p = Backup(Path.GetFileNameWithoutExtension(f.Name), reason); if (p != null) done.Add(p); }
                catch (Exception ex) { Log.Warn($"备份存档 {f.Name} 失败：{ex.Message}"); }
            }
            return done;
        }

        /// <summary>所有 Coop 存档（旁边有同名 .json 的）都备份一份。</summary>
        public List<SaveBackupPoint> BackupCoopSaves(string reason)
        {
            var done = new List<SaveBackupPoint>();
            if (!Directory.Exists(SavesDir)) return done;
            foreach (var f in new DirectoryInfo(SavesDir).GetFiles("*.sav"))
            {
                string name = Path.GetFileNameWithoutExtension(f.Name);
                if (!File.Exists(Path.Combine(SavesDir, name + ".json"))) continue;
                try { var p = Backup(name, reason); if (p != null) done.Add(p); }
                catch (Exception ex) { Log.Warn($"备份存档 {f.Name} 失败：{ex.Message}"); }
            }
            return done;
        }

        /// <summary>备份列表，新的在前。save 为空就列出全部。</summary>
        public List<SaveBackupPoint> List(string save = null)
        {
            var res = new List<SaveBackupPoint>();
            if (!Directory.Exists(Root)) return res;
            IEnumerable<string> saveDirs = save != null ? new[] { Path.Combine(Root, save) } : Directory.GetDirectories(Root);
            foreach (var sd in saveDirs.Where(Directory.Exists))
            {
                foreach (var d in Directory.GetDirectories(sd))
                {
                    var p = Read(d);
                    if (p != null) res.Add(p);
                }
            }
            return res.OrderByDescending(p => p.Time).ToList();
        }

        static SaveBackupPoint Read(string dir)
        {
            try
            {
                string info = Path.Combine(dir, "info.json");
                if (!File.Exists(info)) return null;
                var d = Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(info));
                var p = new SaveBackupPoint
                {
                    Save = d["save"] as string,
                    Time = DateTime.Parse((string)d["time"], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                    SourceTime = DateTime.Parse((string)d["sourceTime"], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUniversalTime(),
                    Reason = d["reason"] as string,
                    Size = Convert.ToInt64(d["size"]),
                    HasJson = d.TryGetValue("hasJson", out var hj) && hj is bool b && b,
                    Dir = dir,
                };
                return File.Exists(p.SavPath) ? p : null;
            }
            catch { return null; }
        }

        void Prune(string save)
        {
            foreach (var old in List(save).Skip(Keep))
                try { Directory.Delete(old.Dir, true); } catch { }
        }

        /// <summary>把一份备份恢复成一个新存档（不覆盖任何现有存档），返回新存档名。</summary>
        public string Restore(SaveBackupPoint p)
        {
            Directory.CreateDirectory(SavesDir);
            string baseName = p.Save + "_r" + p.Time.ToString("MMdd_HHmm", CultureInfo.InvariantCulture);
            string name = baseName;
            for (int n = 2; File.Exists(Path.Combine(SavesDir, name + ".sav")) || File.Exists(Path.Combine(SavesDir, name + ".json")); n++) name = baseName + "_" + n;
            File.Copy(p.SavPath, Path.Combine(SavesDir, name + ".sav"));
            if (p.HasJson && File.Exists(p.JsonPath)) File.Copy(p.JsonPath, Path.Combine(SavesDir, name + ".json"));
            Log.Info($"已把 {p.Save}（{p.Time:MM-dd HH:mm} 的备份）恢复成新存档 {name}");
            return name;
        }

        /// <summary>把一份备份打成 zip（发给朋友，或者自己换电脑）。</summary>
        public static void Export(SaveBackupPoint p, string zipPath)
        {
            if (File.Exists(zipPath)) File.Delete(zipPath);
            using (var z = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                z.CreateEntryFromFile(p.SavPath, p.Save + ".sav");
                if (p.HasJson && File.Exists(p.JsonPath)) z.CreateEntryFromFile(p.JsonPath, p.Save + ".json");
            }
        }

        static DateTime TrimMs(DateTime t) => new DateTime(t.Ticks - t.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);

        static void CopyShared(string from, string to)
        {
            using (var src = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var dst = File.Create(to))
                src.CopyTo(dst, 1 << 16);
        }
    }

    /// <summary>存档备份窗口：看备份、恢复成新存档、打包、打开文件夹。</summary>
    public class SaveBackupForm : Form
    {
        readonly SaveBackup sb;
        readonly Func<bool> serverRunning;
        readonly Settings settings;
        readonly ListView lv;
        readonly Label hint;

        public SaveBackupForm(SaveBackup sb, Settings settings, Func<bool> serverRunning)
        {
            this.sb = sb;
            this.settings = settings;
            this.serverRunning = serverRunning;
            Text = "Coop 存档备份";
            AutoScaleMode = AutoScaleMode.None;
            Font = Theme.Body;
            BackColor = Theme.Page;
            Size = FitWindow(820, 560);
            MinimumSize = FitWindow(640, 400);
            StartPosition = FormStartPosition.CenterParent;
            Icon = Theme.AppIcon;

            var top = new Panel { Dock = DockStyle.Top, Height = Px(92), Padding = Gap(16, 12, 16, 4) };
            var chk = new CheckBox { Text = "自动备份（开 Coop 服务器时自动备份，每个存档留最近 10 份）", AutoSize = true, Checked = settings.AutoBackupSaves, Location = ScaledPoint(16, 12) };
            chk.CheckedChanged += (s, e) => { settings.AutoBackupSaves = chk.Checked; settings.Save(); };
            hint = new Label
            {
                AutoSize = false, Location = ScaledPoint(16, 38), Size = ScaledSize(760, 48), ForeColor = Theme.TextMuted, UseMnemonic = false,
                Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top,
                Text = "开服时备份一份（玩之前的样子），玩的时候每次存档（包括 Coop 的自动存档 saveauto）备份一份，关服后再查一遍。\r\n"
                     + "恢复会存成一个新名字（比如 save004_r1214_2130），不覆盖任何存档；之后在「Host Co-op Sandbox」里选它开服。",
            };
            top.Controls.Add(chk);
            top.Controls.Add(hint);

            lv = new ListView { View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false, Dock = DockStyle.Fill };
            foreach (var (t, w) in new[] { ("存档", 150), ("备份时间", 130), ("什么时候备份的", 190), ("大小", 80), ("角色归属", 120) }) lv.Columns.Add(t, w);
            Theme.StyleList(lv);
            var listWrap = new Panel { Dock = DockStyle.Fill, Padding = Gap(16, 4, 16, 4) };
            listWrap.Controls.Add(lv);

            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = Gap(16, 10, 16, 8), BackColor = Theme.Surface };
            bottom.Controls.Add(Btn("恢复成新存档", RestoreSelected, ButtonKind.Primary));
            bottom.Controls.Add(Btn("打包发给朋友…", ExportSelected));
            bottom.Controls.Add(Btn("现在备份一次", BackupNow));
            bottom.Controls.Add(Btn("打开备份文件夹", () =>
            {
                Directory.CreateDirectory(sb.Root);
                try { System.Diagnostics.Process.Start("explorer.exe", "\"" + sb.Root + "\""); } catch { }
            }));
            Controls.Add(listWrap);
            Controls.Add(bottom);
            Controls.Add(top);
            Shown += (s, e) => Reload();
        }

        static UiButton Btn(string text, Action a, ButtonKind k = ButtonKind.Secondary)
        {
            var b = new UiButton(k) { Text = text };
            b.Click += (s, e) => a();
            return b;
        }

        internal int Count => lv.Items.Count;

        internal void Reload()
        {
            lv.BeginUpdate();
            lv.Items.Clear();
            foreach (var p in sb.List())
            {
                var it = new ListViewItem(new[] { p.Save, p.Time.ToString("MM-dd HH:mm:ss"), p.ReasonText, Fmt.Size(p.Size), p.HasJson ? "有（Coop 存档）" : "没有" }) { Tag = p };
                lv.Items.Add(it);
            }
            if (lv.Items.Count == 0) lv.Items.Add(new ListViewItem(new[] { "还没有备份", "", "开 Coop 服务器后会自动备份", "", "" }));
            lv.EndUpdate();
        }

        SaveBackupPoint Selected() => lv.SelectedItems.Count > 0 ? lv.SelectedItems[0].Tag as SaveBackupPoint : null;

        void RestoreSelected()
        {
            var p = Selected();
            if (p == null) { MessageBox.Show(this, "先在列表里选一份备份。", AppInfo.Name); return; }
            if (serverRunning()) { MessageBox.Show(this, "Coop 服务器还开着。先在游戏里存档、关掉服务器窗口，再恢复。", AppInfo.Name); return; }
            if (MessageBox.Show(this, $"把 {p.Save}（{p.Time:MM-dd HH:mm}，{p.ReasonText}）恢复成一个新存档？\r\n\r\n不会覆盖任何现有存档。",
                    AppInfo.Name, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            try
            {
                string name = sb.Restore(p);
                MessageBox.Show(this, $"恢复好了，新存档叫「{name}」。\r\n\r\n进游戏 → 主菜单「Host Co-op Sandbox」→ 选 {name} 开服。"
                    + (p.HasJson ? "朋友进来还是他们原来的角色。" : "\r\n注意：这份备份没有角色归属文件（.json），朋友进来可能要重新建角色。"), AppInfo.Name);
            }
            catch (Exception ex) { MessageBox.Show(this, "恢复失败：" + ex.Message, AppInfo.Name); }
        }

        void ExportSelected()
        {
            var p = Selected();
            if (p == null) { MessageBox.Show(this, "先在列表里选一份备份。", AppInfo.Name); return; }
            using (var dlg = new SaveFileDialog { Filter = "压缩包|*.zip", FileName = $"{p.Save}-{p.Time:MMdd-HHmm}.zip", InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Desktop) })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    SaveBackup.Export(p, dlg.FileName);
                    MessageBox.Show(this, $"打包好了：{dlg.FileName}\r\n\r\n里面是 {p.Save}.sav" + (p.HasJson ? $" 和 {p.Save}.json" : "")
                        + "。对方解压到「文档\\Mount and Blade II Bannerlord\\Game Saves」里就能用（.sav 和 .json 要放在一起）。", AppInfo.Name);
                }
                catch (Exception ex) { MessageBox.Show(this, "打包失败：" + ex.Message, AppInfo.Name); }
            }
        }

        void BackupNow()
        {
            try
            {
                var done = sb.BackupCoopSaves("manual");
                Reload();
                MessageBox.Show(this, done.Count > 0 ? $"备份了 {done.Count} 个 Coop 存档：{string.Join("、", done.Select(x => x.Save))}" : "Coop 存档都已经有最新的备份了（只备份旁边有 .json 的 Coop 存档）。", AppInfo.Name);
            }
            catch (Exception ex) { MessageBox.Show(this, "备份失败：" + ex.Message, AppInfo.Name); }
        }
    }
}
