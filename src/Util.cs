using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace CalradiaLink
{
    public static class AppInfo
    {
        public const string Name = "卡拉迪亚联机助手";
        public const string Version = "0.7.1";
    }

    public static class Log
    {
        public static event Action<string> Line;
        static readonly object Gate = new object();
        public static string FilePath;

        public static void Info(string msg)
        {
            string s = $"[{DateTime.Now:HH:mm:ss}] {msg}";
            lock (Gate)
            {
                try { if (FilePath != null) File.AppendAllText(FilePath, s + Environment.NewLine, Encoding.UTF8); } catch { }
            }
            try { Line?.Invoke(s); } catch { }
        }

        public static void Warn(string msg) => Info("注意：" + msg);

        public static void Error(string msg, Exception ex = null) =>
            Info("错误：" + msg + (ex != null ? "（" + ex.Message + "）" : ""));
    }

    public static class Json
    {
        static JavaScriptSerializer Make() => new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 100 };

        public static string Serialize(object o, bool pretty = false)
        {
            string s = Make().Serialize(o);
            return pretty ? Indent(s) : s;
        }

        public static T Deserialize<T>(string s) => Make().Deserialize<T>(s);

        public static T Load<T>(string path) where T : class
        {
            if (!File.Exists(path)) return null;
            try { return Deserialize<T>(File.ReadAllText(path, Encoding.UTF8)); }
            catch (Exception ex) { Log.Error("读取 " + Path.GetFileName(path) + " 失败", ex); return null; }
        }

        public static void Save(string path, object o)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, Serialize(o, true), new UTF8Encoding(false));
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }

        static string Indent(string json)
        {
            var sb = new StringBuilder(json.Length + json.Length / 4);
            int depth = 0;
            bool inStr = false;
            for (int i = 0; i < json.Length; i++)
            {
                char c = json[i];
                if (inStr)
                {
                    sb.Append(c);
                    if (c == '\\' && i + 1 < json.Length) { sb.Append(json[++i]); continue; }
                    if (c == '"') inStr = false;
                    continue;
                }
                switch (c)
                {
                    case '"': inStr = true; sb.Append(c); break;
                    case '{':
                    case '[':
                        sb.Append(c);
                        if (i + 1 < json.Length && (json[i + 1] == '}' || json[i + 1] == ']')) { sb.Append(json[++i]); break; }
                        depth++; sb.Append('\n').Append(' ', depth * 2); break;
                    case '}':
                    case ']':
                        depth--; sb.Append('\n').Append(' ', depth * 2).Append(c); break;
                    case ',': sb.Append(c).Append('\n').Append(' ', depth * 2); break;
                    case ':': sb.Append(": "); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
        }
    }

    public static class Hashing
    {
        public static string Sha256File(string path)
        {
            using (var sha = SHA256.Create())
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20))
                return Hex(sha.ComputeHash(fs));
        }

        public static string Sha256Text(string s)
        {
            using (var sha = SHA256.Create()) return Hex(sha.ComputeHash(Encoding.UTF8.GetBytes(s)));
        }

        public static string Hex(byte[] b)
        {
            var sb = new StringBuilder(b.Length * 2);
            foreach (byte x in b) sb.Append(x.ToString("x2"));
            return sb.ToString();
        }
    }

    public class HashCacheEntry
    {
        public long S { get; set; }
        public long T { get; set; }
        public string H { get; set; }
    }

    /// <summary>按「大小 + 修改时间」缓存文件哈希，避免每次都重算大文件。</summary>
    public class HashCache
    {
        readonly string path;
        readonly Dictionary<string, HashCacheEntry> map;
        bool dirty;

        public HashCache(string path)
        {
            this.path = path;
            var loaded = Json.Load<Dictionary<string, HashCacheEntry>>(path);
            map = new Dictionary<string, HashCacheEntry>(StringComparer.OrdinalIgnoreCase);
            if (loaded != null) foreach (var kv in loaded) map[kv.Key] = kv.Value;
        }

        public string Get(string file)
        {
            var fi = new FileInfo(file);
            long t = fi.LastWriteTimeUtc.Ticks;
            lock (map)
            {
                if (map.TryGetValue(fi.FullName, out var e) && e.S == fi.Length && e.T == t) return e.H;
            }
            string h = Hashing.Sha256File(fi.FullName);
            lock (map)
            {
                map[fi.FullName] = new HashCacheEntry { S = fi.Length, T = t, H = h };
                dirty = true;
            }
            return h;
        }

        public void Save()
        {
            lock (map)
            {
                if (!dirty) return;
                try { Json.Save(path, map); dirty = false; } catch (Exception ex) { Log.Error("保存哈希缓存失败", ex); }
            }
        }
    }

    public static class Fmt
    {
        public static string Size(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.#") + " KB";
            if (bytes < 1024L * 1024 * 1024) return (bytes / 1024.0 / 1024.0).ToString("0.#") + " MB";
            return (bytes / 1024.0 / 1024.0 / 1024.0).ToString("0.##") + " GB";
        }
    }

    public static class PathUtil
    {
        /// <summary>把相对路径（/ 分隔）安全地拼到目录下，拒绝 .. 和绝对路径。</summary>
        public static string SafeCombine(string baseDir, string rel)
        {
            if (string.IsNullOrEmpty(rel) || rel.IndexOf(':') >= 0 || rel.StartsWith("/") || rel.StartsWith("\\"))
                throw new InvalidDataException("非法路径：" + rel);
            var parts = rel.Split('/', '\\');
            if (parts.Any(p => p.Length == 0 || p == "." || p == ".."))
                throw new InvalidDataException("非法路径：" + rel);
            string full = Path.GetFullPath(Path.Combine(baseDir, string.Join("\\", parts)));
            string b = Path.GetFullPath(baseDir).TrimEnd('\\') + "\\";
            if (!full.StartsWith(b, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("非法路径：" + rel);
            return full;
        }

        public static string Rel(string baseDir, string full)
        {
            string b = Path.GetFullPath(baseDir).TrimEnd('\\') + "\\";
            string f = Path.GetFullPath(full);
            if (!f.StartsWith(b, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("路径不在目录内：" + full);
            return f.Substring(b.Length).Replace('\\', '/');
        }

        public static string SafeName(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "_";
            var bad = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder();
            foreach (char c in s.Trim()) sb.Append(bad.Contains(c) ? '_' : c);
            string r = sb.ToString().Trim('.', ' ');
            return r.Length == 0 ? "_" : r;
        }

        public static void MoveFileReplace(string src, string dst)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dst));
            if (File.Exists(dst)) File.Delete(dst);
            File.Move(src, dst);
        }

        /// <summary>移动文件夹；跨磁盘时改为复制后删除。</summary>
        public static void MoveDirAnyVolume(string src, string dst)
        {
            string a = Path.GetPathRoot(Path.GetFullPath(src)), b = Path.GetPathRoot(Path.GetFullPath(dst));
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(dst)));
            if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) { Directory.Move(src, dst); return; }
            CopyDir(src, dst);
            Directory.Delete(src, true);
        }

        public static void CopyDir(string src, string dst)
        {
            Directory.CreateDirectory(dst);
            foreach (var f in Directory.GetFiles(src)) File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), true);
            foreach (var d in Directory.GetDirectories(src)) CopyDir(d, Path.Combine(dst, Path.GetFileName(d)));
        }

        public static void DeleteEmptyDirs(string dir)
        {
            if (!Directory.Exists(dir)) return;
            foreach (var d in Directory.GetDirectories(dir)) DeleteEmptyDirs(d);
            try { if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); } catch { }
        }

        public static void TryDeleteDir(string dir)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch (Exception ex) { Log.Warn("删除临时目录失败：" + ex.Message); }
        }
    }
}
