using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace CalradiaLink
{
    /// <summary>GitHub 上的一个助手版本。</summary>
    public class AppRelease
    {
        public string Tag { get; set; }
        public string Url { get; set; }
        public string Sha256 { get; set; }
        public long Bytes { get; set; }
        public string Notes { get; set; }
        public string PageUrl { get; set; }
        public string PackUrl, PackSha256;
        public long PackBytes;
    }

    /// <summary>助手自己的更新：查 GitHub 最新版，或者直接从房主那里拿（国内打不开 GitHub 也能更新）。
    /// 换 exe 的办法：正在运行的 exe 可以改名，改名后把新的放到原位置，再启动新的、关掉旧的。</summary>
    public static class Updater
    {
        public const string Repo = "Haitang47/CalradiaLink";
        public static string ReleasesPage => $"https://github.com/{Repo}/releases";
        public const string ExeName = "CalradiaLink.exe";

        static string exeSha;
        /// <summary>本机助手 exe 的 SHA256（给成员核对从房主那里下的文件）。</summary>
        public static string OwnSha256()
        {
            if (exeSha != null) return exeSha;
            try { exeSha = Hashing.Sha256File(Application.ExecutablePath); } catch { exeSha = ""; }
            return exeSha;
        }

        public static bool IsNewer(string version) => !string.IsNullOrEmpty(version) && CoopSupport.CompareVersion(version, AppInfo.Version) > 0;

        public static AppRelease QueryLatest()
        {
            var d = Web.GetJson<Dictionary<string, object>>($"https://api.github.com/repos/{Repo}/releases/latest");
            var r = new AppRelease
            {
                Tag = d.TryGetValue("tag_name", out var t) ? t as string : null,
                Notes = d.TryGetValue("body", out var b) ? b as string : "",
                PageUrl = d.TryGetValue("html_url", out var h) ? h as string : ReleasesPage,
            };
            foreach (var o in (ArrayList)d["assets"])
            {
                var a = (Dictionary<string, object>)o;
                string name = a["name"] as string ?? "";
                if (name.StartsWith("CalradiaLink-Mods-", StringComparison.OrdinalIgnoreCase)
                    && name.EndsWith(".calpack", StringComparison.OrdinalIgnoreCase))
                {
                    r.PackUrl = a["browser_download_url"] as string;
                    r.PackBytes = Convert.ToInt64(a["size"]);
                    if (a.TryGetValue("digest", out var pd) && pd is string hash && hash.StartsWith("sha256:"))
                        r.PackSha256 = hash.Substring(7);
                    continue;
                }
                if (!name.StartsWith("CalradiaLink-v", StringComparison.OrdinalIgnoreCase) || !name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
                r.Url = a["browser_download_url"] as string;
                r.Bytes = Convert.ToInt64(a["size"]);
                if (a.TryGetValue("digest", out var dg) && dg is string ds && ds.StartsWith("sha256:")) r.Sha256 = ds.Substring(7);
            }
            if (r.Sha256 == null && r.Notes != null)
            {
                var m = Regex.Match(r.Notes, @"SHA256[：:]\s*`?([0-9a-fA-F]{64})");
                if (m.Success) r.Sha256 = m.Groups[1].Value;
            }
            if (r.Tag == null || r.Url == null) throw new InvalidDataException("GitHub 上没找到助手的安装包");
            return r;
        }

        /// <summary>更新说明的前几条（发布说明里「这一版新加的」那几行）。</summary>
        public static string Highlights(string notes, int max = 3)
        {
            if (string.IsNullOrEmpty(notes)) return "";
            var lines = notes.Replace("\r", "").Split('\n')
                .Select(l => l.Trim())
                .Where(l => l.StartsWith("- "))
                .Select(l => Regex.Replace(l.Substring(2), @"\*\*|`", ""))
                .Select(l => { int i = l.IndexOf('：'); return i > 0 && i < 20 ? l.Substring(0, i) : (l.Length > 30 ? l.Substring(0, 30) + "…" : l); })
                .Take(max).ToList();
            return string.Join("、", lines);
        }

        // 整合包与助手更新独立存放，只有用户选择下载时才取大文件。
        public static string DownloadPack(AppRelease r, string mirror, Action<string> status, Action<long, long> progress)
        {
            if (string.IsNullOrEmpty(r.PackUrl) || !Regex.IsMatch(r.PackSha256 ?? "", @"\A[0-9a-fA-F]{64}\z"))
                throw new InvalidDataException("发布页缺少完整包或校验值。可从 GitHub Releases 下载 .calpack 后选择「导入整合包」。");
            string path = Path.Combine(Path.GetTempPath(), "CalradiaLink-" + Guid.NewGuid().ToString("N") + ".calpack");
            try
            {
                status?.Invoke($"正在下载完整整合包（{Fmt.Size(r.PackBytes)}）");
                Web.DownloadFile((mirror ?? "").Trim() + r.PackUrl, path, progress);
                status?.Invoke("正在核对整合包 SHA256…");
                if (new FileInfo(path).Length != r.PackBytes ||
                    !string.Equals(Hashing.Sha256File(path), r.PackSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("整合包校验失败，未安装。请重新下载。");
                return path;
            }
            catch
            {
                ClearPackDownload(path);
                throw;
            }
        }

        // 只清理由此次下载创建的临时文件，不碰拖入或手选的整合包。
        public static void ClearPackDownload(string path)
        {
            if (string.IsNullOrEmpty(path) ||
                !string.Equals(Path.GetDirectoryName(path), Path.GetTempPath().TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ||
                !Regex.IsMatch(Path.GetFileName(path), @"\ACalradiaLink-[0-9a-f]{32}\.calpack\z")) return;
            foreach (var file in new[] { path, path + ".part" })
            {
                try { File.Delete(file); }
                catch (Exception ex) { Log.Warn("临时下载文件暂时无法清理：" + ex.Message); }
            }
        }

        static string StagingDir(string tag)
        {
            string d = Path.Combine(AppPaths.DataDir, "update", tag.TrimStart('v', 'V'));
            if (Directory.Exists(d)) Directory.Delete(d, true);
            Directory.CreateDirectory(d);
            return d;
        }

        /// <summary>从 GitHub 下载发布包、核对 SHA256、解出新的 exe。返回暂存目录。</summary>
        public static string StageFromGitHub(AppRelease r, string mirrorPrefix, Action<string> status, Action<long, long> progress)
        {
            if (string.IsNullOrEmpty(r.Sha256)) throw new InvalidDataException("发布页上没有校验值，为了安全不自动更新，请手动下载");
            string dir = StagingDir(r.Tag);
            string zip = Path.Combine(dir, "release.zip");
            string url = string.IsNullOrWhiteSpace(mirrorPrefix) ? r.Url : mirrorPrefix.Trim() + r.Url;
            status?.Invoke($"正在下载新版助手 {r.Tag}（{Fmt.Size(r.Bytes)}）…");
            Web.DownloadFile(url, zip, progress);
            string sha = Hashing.Sha256File(zip);
            if (!string.Equals(sha, r.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("下载的文件校验不对（可能没下完或被改过），没有更新");
            using (var z = ZipFile.OpenRead(zip))
            {
                var exe = z.Entries.FirstOrDefault(e => e.Name.Equals(ExeName, StringComparison.OrdinalIgnoreCase))
                          ?? throw new InvalidDataException("发布包里没有 " + ExeName);
                string prefix = exe.FullName.Substring(0, exe.FullName.Length - exe.Name.Length);
                foreach (var e in z.Entries)
                {
                    if (e.Name.Length == 0 || !e.FullName.StartsWith(prefix)) continue;
                    string rel = e.FullName.Substring(prefix.Length);
                    string dest = PathUtil.SafeCombine(Path.Combine(dir, "files"), rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    e.ExtractToFile(dest, true);
                }
            }
            File.Delete(zip);
            return Path.Combine(dir, "files");
        }

        /// <summary>从房主下载到的 exe：核对房主报的 SHA256，放进暂存目录。</summary>
        public static string StageExe(string downloadedExe, string expectSha, string tag)
        {
            string sha = Hashing.Sha256File(downloadedExe);
            if (string.IsNullOrEmpty(expectSha) || !string.Equals(sha, expectSha, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("从房主那里下载的文件校验不对，没有更新");
            string dir = Path.Combine(StagingDir(tag), "files");
            Directory.CreateDirectory(dir);
            File.Copy(downloadedExe, Path.Combine(dir, ExeName), true);
            return dir;
        }

        /// <summary>把暂存目录里的新文件换上去，启动新版本（它会等这个进程退出）。调用方随后要关掉窗口。</summary>
        public static void ApplyAndRestart(string stagedFiles, IEnumerable<string> extraArgs)
        {
            string exe = Application.ExecutablePath;
            string appDir = Path.GetDirectoryName(exe);
            string newExe = Path.Combine(stagedFiles, ExeName);
            if (!File.Exists(newExe)) throw new FileNotFoundException("暂存目录里没有新的 exe", newExe);
            ReplaceRunningExe(exe, newExe);
            // 其他文件：说明书直接覆盖；组网组件只补缺的（正在用的换不了，也不需要换）
            foreach (var f in Directory.EnumerateFiles(stagedFiles, "*", SearchOption.AllDirectories))
            {
                string rel = PathUtil.Rel(stagedFiles, f);
                if (rel.Equals(ExeName, StringComparison.OrdinalIgnoreCase)) continue;
                string dest = Path.Combine(appDir, rel);
                try
                {
                    if (rel.StartsWith("easytier", StringComparison.OrdinalIgnoreCase) && File.Exists(dest)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    File.Copy(f, dest, true);
                }
                catch (Exception ex) { Log.Warn($"更新 {rel} 失败：{ex.Message}"); }
            }
            var args = new List<string>(extraArgs ?? Enumerable.Empty<string>()) { "--updated" };
            NoInherit.StartProcess(exe, args, appDir);
        }

        /// <summary>
        /// 重启助手用的参数：去掉上次重启留下的标记，加上「等我（waitPid）退出」和「干净启动」。
        /// 其他参数（--data-dir、--game-dir）原样保留。
        /// </summary>
        public static List<string> RestartArgs(IEnumerable<string> startArgs, int waitPid)
        {
            var list = (startArgs ?? Enumerable.Empty<string>()).ToList();
            var result = new List<string>();
            for (int i = 0; i < list.Count; i++)
            {
                string a = list[i];
                if (a == "--autoconnect" || a == "--updated" || a == CleanStartArg) continue;
                if (a == "--wait-pid") { i++; continue; }
                result.Add(a);
            }
            result.Add("--wait-pid");
            result.Add(waitPid.ToString());
            result.Add(CleanStartArg);
            return result;
        }

        /// <summary>这一版起，重启助手都不继承句柄，并带上这个标记。</summary>
        public const string CleanStartArg = "--clean-start";

        /// <summary>
        /// 0.7.0 及更早的版本更新后重启时，会把自己的端口带给新版本，新版本开房就报「端口被占用」。
        /// 被这样启动的（有 --wait-pid、没有 --clean-start）要先干净地再启动一次自己。
        /// </summary>
        public static bool NeedsCleanRestart(string[] args) =>
            args != null && Array.IndexOf(args, "--wait-pid") >= 0 && Array.IndexOf(args, CleanStartArg) < 0;

        /// <summary>运行中的 exe 不能覆盖，但能改名：旧的改成 .old，新的放到原位置。失败就改回去。</summary>
        public static void ReplaceRunningExe(string exe, string newExe)
        {
            string old = exe + ".old";
            if (File.Exists(old))
            {
                try { File.Delete(old); }
                catch { old = exe + "." + DateTime.Now.ToString("yyyyMMddHHmmss") + ".old"; }
            }
            File.Move(exe, old);
            try { File.Copy(newExe, exe); }
            catch
            {
                try { if (File.Exists(exe)) File.Delete(exe); File.Move(old, exe); } catch { }
                throw;
            }
        }

        /// <summary>启动时清掉上次更新留下的旧 exe 和暂存目录。</summary>
        public static void CleanupOld()
        {
            try
            {
                string exe = Application.ExecutablePath;
                foreach (var f in Directory.GetFiles(Path.GetDirectoryName(exe), Path.GetFileName(exe) + "*.old"))
                    try { File.Delete(f); } catch { }
                string up = Path.Combine(AppPaths.DataDir, "update");
                if (Directory.Exists(up)) try { Directory.Delete(up, true); } catch { }
            }
            catch { }
        }
    }
}
