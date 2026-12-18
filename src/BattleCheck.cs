using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace CalradiaLink
{
    // Read a bounded snapshot even if the game is appending. Do not include raw lines or peer IDs in reports.
    internal static class BattleCheck
    {
        internal static CheckItem Read(string bin)
        {
            try
            {
                string file = Path.Combine(bin, "Coop_client.log");
                if (!File.Exists(file)) return null;
                using (var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    int size = (int)Math.Min(f.Length, 4 * 1024 * 1024);
                    f.Seek(-size, SeekOrigin.End);
                    using (var r = new BinaryReader(f, Encoding.UTF8))
                        return Analyze(Encoding.UTF8.GetString(r.ReadBytes(size)).Split('\n'));
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        static double Field(string line, string key, double fallback = -1)
        {
            int start = line.IndexOf(" " + key + "=", StringComparison.Ordinal);
            if (start < 0) return fallback;
            start += key.Length + 2;
            int end = line.IndexOf(' ', start);
            string s = end == -1 ? line.Substring(start) : line.Substring(start, end - start);
            if (s.Length <= 12 && double.TryParse(s, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n)
                && n >= 0 && n < 100000) return n;
            return fallback;
        }

        internal static CheckItem Analyze(string[] lines)
        {
            int local = 0, peer = 0, total = 0, peak = 0, minPeer = int.MaxValue, minLocal = int.MaxValue;
            double fps = double.MaxValue, queue = 0;
            TimeSpan start = default, last = default;
            for (int i = lines.Length - 1; i >= 0 && total < 900; i--)
            {
                string s = lines[i];
                if (!s.Contains("[MovementRate]")) continue;
                if (!s.Contains("profile=\"Battle\"") || Field(s, "controllers") < 2)
                {
                    if (total > 0) break;
                    continue;
                }
                int t = s.IndexOf(' ') + 1;
                if (t < 2 || t + 8 > s.Length || !TimeSpan.TryParseExact(s.Substring(t, 8), @"hh\:mm\:ss", CultureInfo.InvariantCulture, out var time)) continue;
                if (total > 0 && ((start - time).TotalSeconds + 86400) % 86400 > 10) break;
                int me = (int)Field(s, "receiverCapHz"), other = (int)Field(s, "peerCapHz");
                if (me <= 0) continue;
                if (total == 0) last = time;
                start = time;
                total++;
                if (me <= 20) local++;
                if (other > 0 && other <= 20) peer++;
                if (other > 0) minPeer = Math.Min(minPeer, other);
                minLocal = Math.Min(minLocal, me);
                peak = Math.Max(peak, (int)Field(s, "agents"));
                fps = Math.Min(fps, Field(s, "fps", double.MaxValue));
                queue = Math.Max(queue, Field(s, "receiverQueueMs", 0));
            }
            if (total == 0) return null;
            var parts = new List<string> { $"最近多人战场日志 {start:hh\\:mm\\:ss}–{last:hh\\:mm\\:ss}，{total} 次采样" };
            if (peak > 0) parts.Add($"最多 {peak} 个单位");
            parts.Add($"本机接收上限最低 {minLocal} Hz");
            if (minPeer != int.MaxValue) parts.Add($"对端最低 {minPeer} Hz");
            if (fps < double.MaxValue) parts.Add($"本机最低 {fps:0.#} FPS");
            parts.Add($"本机排队最长 {queue:0.#} ms");
            bool low = local >= 2 || peer >= 2;
            string tip = low ? (local >= 2 && peer >= 2 ? "双方" : local >= 2 ? "本机" : "对端") + "多次降至 20 Hz 或更低。建议双方一起进场，房主先试 300 人规模，接收端调低画质。"
                : "这是位置同步采样，不能单独判断命中延迟。卡顿时请双方分别做体检。";
            return new CheckItem(low ? CheckLevel.Warn : CheckLevel.Info, "战场同步", string.Join("，", parts), tip);
        }
    }
}
