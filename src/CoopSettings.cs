using System;
using CalradiaProgression;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using static CalradiaLink.UiMetrics;

namespace CalradiaLink
{
    /// <summary>
    /// Coop 的服务器配置文件（文档\Mount and Blade II Bannerlord\CoopData\mod-config.json）。
    /// 它是带注释的 JSON，所以只改值本身，注释、格式、BOM、换行原样保留。
    /// 游戏里的「战役选项」对联机是锁住的，难度只能在这里改，下次开服生效。
    /// </summary>
    public class CoopConfigFile
    {
        public static string PathOverride;
        public static string DefaultPath => PathOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "Mount and Blade II Bannerlord", "CoopData", "mod-config.json");

        public readonly string FilePath;
        string text;
        readonly bool bom;
        readonly string nl;

        CoopConfigFile(string path, byte[] raw)
        {
            FilePath = path;
            bom = raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF;
            text = new UTF8Encoding(false).GetString(raw, bom ? 3 : 0, raw.Length - (bom ? 3 : 0));
            nl = text.Contains("\r\n") ? "\r\n" : "\n";
        }

        /// <summary>文件不存在（还没开过 Coop 服务器）就返回 null。</summary>
        public static CoopConfigFile Load(string path = null)
        {
            path = path ?? DefaultPath;
            return File.Exists(path) ? new CoopConfigFile(path, File.ReadAllBytes(path)) : null;
        }

        public string Text => text;

        static Regex KeyRe(string key) => new Regex(
            "(?m)^([ \\t]*\"" + Regex.Escape(key) + "\"[ \\t]*:[ \\t]*)(\"[^\"\\r\\n]*\"|true|false|-?\\d+(?:\\.\\d+)?)");

        /// <summary>某个设置现在的值（JSON 写法，比如 "\"Easy\""、"true"、"1000"）。没有（或者被注释掉了）返回 null。</summary>
        public string Get(string key)
        {
            var ms = KeyRe(key).Matches(text);
            return ms.Count == 1 ? ms[0].Groups[2].Value : null;
        }

        /// <summary>改一个设置。文件里没有这一项（被注释掉了）就加到 section 的开头。</summary>
        public void Set(string key, string section, string raw)
        {
            var ms = KeyRe(key).Matches(text);
            if (ms.Count > 1) throw new InvalidOperationException($"配置文件里有 {ms.Count} 个「{key}」，不知道改哪个");
            if (ms.Count == 1)
            {
                var g = ms[0].Groups[2];
                text = text.Substring(0, g.Index) + raw + text.Substring(g.Index + g.Length);
                return;
            }
            var sec = new Regex("(?m)^([ \\t]*)\"" + Regex.Escape(section) + "\"[ \\t]*:[ \\t]*\\{[ \\t]*\\r?$").Match(text);
            if (!sec.Success) throw new InvalidOperationException($"配置文件里没找到「{section}」这一段");
            string indent = sec.Groups[1].Value + "  ";
            var firstKey = new Regex("(?m)^([ \\t]*)\"\\w+\"[ \\t]*:").Match(text, sec.Index + sec.Length);
            if (firstKey.Success) indent = firstKey.Groups[1].Value;
            int at = sec.Index + sec.Length;
            if (text.Substring(at).StartsWith("\r\n")) at += 2; else if (at < text.Length && text[at] == '\n') at += 1;
            // Coop 的配置允许结尾多一个逗号，所以新加的一行带逗号总是对的
            text = text.Substring(0, at) + indent + "\"" + key + "\": " + raw + "," + nl + text.Substring(at);
        }

        /// <summary>去掉注释和多余的逗号，按普通 JSON 检查一遍；格式坏了就抛异常。</summary>
        public static void Validate(string jsonc)
        {
            var sb = new StringBuilder(jsonc.Length);
            bool inStr = false;
            for (int i = 0; i < jsonc.Length; i++)
            {
                char c = jsonc[i];
                if (inStr)
                {
                    sb.Append(c);
                    if (c == '\\' && i + 1 < jsonc.Length) sb.Append(jsonc[++i]);
                    else if (c == '"') inStr = false;
                    continue;
                }
                if (c == '"') { inStr = true; sb.Append(c); continue; }
                if (c == '/' && i + 1 < jsonc.Length && jsonc[i + 1] == '/')
                {
                    while (i < jsonc.Length && jsonc[i] != '\n') i++;
                    sb.Append('\n');
                    continue;
                }
                if (c == '/' && i + 1 < jsonc.Length && jsonc[i + 1] == '*')
                {
                    int end = jsonc.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    i = end < 0 ? jsonc.Length : end + 1;
                    continue;
                }
                sb.Append(c);
            }
            string plain = Regex.Replace(sb.ToString(), ",(\\s*[}\\]])", "$1");
            var d = Json.Deserialize<Dictionary<string, object>>(plain);
            if (d == null) throw new FormatException("配置文件是空的");
        }

        /// <summary>检查格式后保存。第一次保存前留一份原来的（.before-calradialink）。</summary>
        public void Save()
        {
            Validate(text);
            string bak = FilePath + ".before-calradialink";
            if (!File.Exists(bak) && File.Exists(FilePath)) File.Copy(FilePath, bak);
            var body = new UTF8Encoding(false).GetBytes(text);
            var data = bom ? new byte[] { 0xEF, 0xBB, 0xBF }.Concat(body).ToArray() : body;
            string tmp = FilePath + ".calradialink-tmp";
            File.WriteAllBytes(tmp, data);
            File.Copy(tmp, FilePath, true);
            File.Delete(tmp);
        }
    }

    /// <summary>一个能在助手里改的 Coop 设置。Values 是写进文件的 JSON 写法，Labels 是给人看的中文。</summary>
    public class CoopSetting
    {
        public string Key, Section, Title, Note, Default;
        public string[] Values, Labels;
        public bool IsNumber;
        public int Min, Max;

        public string LabelOf(string raw)
        {
            if (IsNumber) return raw;
            int i = Array.IndexOf(Values, raw);
            return i >= 0 ? Labels[i] : raw;
        }

        static CoopSetting D(string key, string title, string a, string b, string c, string note = null) => new CoopSetting
        {
            Key = key, Section = "difficulty", Title = title, Note = note, Default = "\"VeryEasy\"",
            Values = new[] { "\"VeryEasy\"", "\"Easy\"", "\"Realistic\"" },
            Labels = new[] { "非常简单：" + a, "简单：" + b, "真实（最难）：" + c },
        };
        static CoopSetting B(string key, string section, string title, string on, string off, bool def, string note = null) => new CoopSetting
        {
            Key = key, Section = section, Title = title, Note = note, Default = def ? "true" : "false",
            Values = new[] { "true", "false" }, Labels = new[] { on, off },
        };
        static CoopSetting N(string key, string title, int min, int max, int def, string note) => new CoopSetting
        {
            Key = key, Section = "modOptions", Title = title, Note = note, Default = def.ToString(CultureInfo.InvariantCulture),
            IsNumber = true, Min = min, Max = max,
        };

        public static readonly CoopSetting[] Difficulty =
        {
            D("playerReceivedDamage", "玩家受到伤害", "-75%", "-50%", "不减"),
            D("playerTroopsReceivedDamage", "部队受到伤害", "-50%", "-25%", "不减"),
            D("combatAIDifficulty", "战斗 AI", "普通", "老兵", "挑战"),
            D("recruitmentDifficulty", "招募", "每个人物多 2 个兵", "多 1 个兵", "不加"),
            D("playerMapMovementSpeed", "地图移动速度", "+10%", "+5%", "不加"),
            D("persuasionSuccessChance", "说服", "成功率 +10%", "+5%", "不加"),
            D("clanMemberDeathChance", "家族成员战死", "不会战死", "几率减半", "正常"),
            D("battleDeath", "英雄战死", "所有英雄都不会战死", "只有玩家不会战死", "所有英雄都会战死（包括玩家）"),
            D("stealthAndDisguiseDifficulty", "潜行与伪装", "普通", "老兵", "挑战"),
            B("birthAndDeath", "difficulty", "生老病死", "开：会变老、生孩子、自然死亡", "关", true),
            B("autoAllocateClanMemberPerks", "difficulty", "家族成员自动加技能", "开", "关", false),
        };

        public static readonly CoopSetting[] Rules =
        {
            N("battleSize", "战斗规模", 200, 1000, 1000, "双方同时上场的人数。点左边的按钮可降至 300 人，保存后下次开服生效。"),
            B("fastForwardEnabled", "modOptions", "允许快进", "允许", "不允许", true),
            B("allowClientTimeControls", "modOptions", "谁能暂停 / 快进", "所有人都能", "只有房主（服务器）", true),
            B("autoPauseEnabled", "modOptions", "大家都在忙时自动暂停", "开", "关", true, "所有人都在打仗、在城里或者在战后界面时暂停"),
            B("speedLimitWhilePlayersInBattle", "modOptions", "有人打仗时锁 1 倍速", "开", "关", true),
            N("playerBattleAiJoinWindowHours", "AI 加入玩家战斗", 0, 48, 6, "战斗开始后多少游戏小时内，附近的 AI 部队还能加入；0 = 不让 AI 加入"),
            B("blockAiWarDeclarationsOnOfflinePlayers", "modOptions", "玩家不在线时 AI 不对他宣战", "开", "关（和原版一样）", false),
            B("goldFoodInfluenceChangeForDisconnectedPlayers", "modOptions", "离线玩家也算收支", "算", "不算", false, "不算：下线期间金币、食物、影响力都不变"),
            B("coopClansEnabled", "modOptions", "能加入别人家族 / 玩家结婚", "允许", "不允许", true),
            N("playerKingdomClanTierRequired", "建国需要的家族等级", 0, 6, 4, "原版是 4 级"),
            B("enableHeroExecutions", "modOptions", "允许处决英雄", "允许", "不允许", false),
            B("clientsCanUseCheats", "modOptions", "成员能用作弊", "能", "不能", false),
            B("voiceEnabled", "modOptions", "语音", "开", "关", true),
            new CoopSetting
            {
                Key = "clansAfterKingdomDestruction", Section = "modOptions", Title = "王国被灭后", Default = "\"Vanilla\"",
                Values = new[] { "\"Vanilla\"", "\"KeepClans\"" }, Labels = new[] { "原版：家族跟着一起没", "保留：家族变成独立家族" },
            },
        };
    }

    /// <summary>「Coop 服务器设置」窗口。</summary>
    public class CoopSettingsForm : Form
    {
        readonly CoopConfigFile file;
        readonly Func<bool> serverRunning;
        readonly Dictionary<string, Control> inputs = new Dictionary<string, Control>();
        readonly Dictionary<string, string> loaded = new Dictionary<string, string>();
        readonly Dictionary<string, CoopSetting> byKey = new Dictionary<string, CoopSetting>();

        readonly string xpPath;
        XpSettings previousXp;
        internal ComboBox PlayerRate, SoldierRate;
        internal CheckBox IncludeClan;

        public CoopSettingsForm(CoopConfigFile file, Func<bool> serverRunning)
        {
            this.file = file;
            xpPath = Path.Combine(Path.GetDirectoryName(file?.FilePath ?? CoopConfigFile.DefaultPath), "CoopChinese.json");
            this.serverRunning = serverRunning;
            Text = "Coop 服务器设置";
            AutoScaleMode = AutoScaleMode.None;
            Font = Theme.Body;
            BackColor = Theme.Page;
            Size = FitWindow(900, 680);
            MinimumSize = FitWindow(900, 420);
            StartPosition = FormStartPosition.CenterParent;
            Icon = Theme.AppIcon;

            var top = new Label
            {
                Dock = DockStyle.Top, Height = Px(58), Padding = Gap(16, 10, 16, 0), ForeColor = Theme.TextMuted, UseMnemonic = false,
                Text = file == null
                    ? "还没找到 Coop 的配置文件。先在游戏里开一次 Coop 服务器（Host Co-op Sandbox），Coop 会自动生成它，然后再来这里改。"
                    : "游戏里的「战役选项」对联机是锁住的（连房主自己也改不了），难度要在这里改。\r\n"
                      + "这些设置只在房主电脑上有用，保存后下次开服生效；朋友进来自动跟着你的设置。",
            };
            if (file != null && serverRunning())
            {
                top.Text += "\r\nCoop 服务器正开着：改完要先在服务器窗口里存档（Esc → 保存）、关掉服务器窗口，再重新 Host 才生效。";
                top.ForeColor = Theme.Warning;
                top.Height = Px(76);
            }

            var body = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Surface };
            int y = Px(8);
            if (file != null)
            {
                y = XpGroup(body, y);
                y = Group(body, y, "难度（游戏里「战役选项」那几项）", CoopSetting.Difficulty);
                y = Group(body, y + Px(10), "联机规则", CoopSetting.Rules);
            }
            body.Controls.Add(new Label { Location = new Point(0, y), Size = ScaledSize(10, 12) });

            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = Gap(16, 10, 16, 8), BackColor = Theme.Page };
            var save = Btn("保存", () => SaveClicked(), ButtonKind.Primary);
            save.Enabled = file != null;
            bottom.Controls.Add(save);
            bottom.Controls.Add(Btn("全部改成最难", () => SetAllDifficulty("\"Realistic\"")));
            bottom.Controls.Add(Btn("用记事本打开", () =>
            {
                if (file == null) return;
                try { System.Diagnostics.Process.Start("notepad.exe", "\"" + file.FilePath + "\""); } catch { }
            }));
            bottom.Controls.Add(Btn("关闭", Close));
            Controls.Add(body);
            Controls.Add(bottom);
            Controls.Add(top);
        }

        static UiButton Btn(string text, Action a, ButtonKind k = ButtonKind.Secondary)
        {
            var b = new UiButton(k) { Text = text };
            b.Click += (s, e) => a();
            return b;
        }

        int XpGroup(Panel body, int y)
        {
            try { previousXp = XpSettings.Load(xpPath); }
            catch (Exception)
            {
                body.Controls.Add(new Label { Text = "CoopChinese.json 无法读取，已停用经验设置。请检查配置后再打开。", AutoSize=true,
                    ForeColor = Theme.Warning, Location = new Point(Px(16),y) });
                return y + Px(36);
            }
            void Title(string text, int x, int top, Font font)
            {
                body.Controls.Add(new Label { Text=text, AutoSize=true, Font=font, Location=new Point(Px(x),top) });
            }
            ComboBox Rate(int x, int initial)
            {
                var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width=Px(105), Location=new Point(Px(x),y) };
                foreach (var value in XpSettings.Rates) c.Items.Add(value + " 倍");
                c.SelectedIndex = Array.IndexOf(XpSettings.Rates,initial);
                body.Controls.Add(c);
                return c;
            }
            Title("经验倍率",16,y+Px(6),Theme.CardTitle);
            y+=Px(40);
            Title("玩家技能",16,y+Px(4),Theme.Bold);
            PlayerRate=Rate(105,previousXp.PlayerXpRate);
            Title("士兵",240,y+Px(4),Theme.Bold);
            SoldierRate=Rate(300,previousXp.TroopXpRate);
            var both=Btn("士兵跟随玩家倍率",()=>SoldierRate.SelectedIndex=PlayerRate.SelectedIndex);
            both.Location=new Point(Px(435),y-Px(4));
            body.Controls.Add(both);
            y+=Px(43);
            IncludeClan=new CheckBox { Text="同伴和家人也使用玩家倍率", AutoSize=true, Checked=previousXp.IncludeClanHeroes, Location=new Point(Px(16),y) };
            body.Controls.Add(IncludeClan);
            y+=Px(30);
            body.Controls.Add(new Label { Text="需要 CoopChinese v1.3.0 或更高版本。保存后下次开服生效。也可在服务器控制台输入 coopchinese.xp_rate 3 3。",
                AutoSize=false, Size=ScaledSize(800,45), ForeColor=Theme.TextMuted, Location=new Point(Px(16),y) });
            return y + Px(49);
        }

        XpSettings EditedRates()
        {
            if (previousXp == null) return null;
            var v = new XpSettings { PlayerXpRate=XpSettings.Rates[PlayerRate.SelectedIndex],
                TroopXpRate=XpSettings.Rates[SoldierRate.SelectedIndex], IncludeClanHeroes=IncludeClan.Checked };
            if (v.PlayerXpRate==previousXp.PlayerXpRate && v.TroopXpRate==previousXp.TroopXpRate && v.IncludeClanHeroes==previousXp.IncludeClanHeroes) return null;
            var disk=XpSettings.Load(xpPath);
            if (disk.PlayerXpRate!=previousXp.PlayerXpRate || disk.TroopXpRate!=previousXp.TroopXpRate || disk.IncludeClanHeroes!=previousXp.IncludeClanHeroes)
                throw new IOException("倍率已在其他窗口修改，请重新打开服务器设置。");
            return v;
        }

        int Group(Panel body, int y, string title, IEnumerable<CoopSetting> items)
        {
            body.Controls.Add(new Label { Text = title, Font = Theme.CardTitle, AutoSize = true, Location = new Point(Px(16), y + Px(6)), UseMnemonic = false });
            y += Px(36);
            foreach (var s in items)
            {
                byKey[s.Key] = s;
                string cur = file.Get(s.Key);
                loaded[s.Key] = cur;
                string shown = cur ?? s.Default;
                body.Controls.Add(new Label { Text = s.Title, Font = Theme.Bold, AutoSize = false, Size = ScaledSize(190, 22), Location = new Point(Px(16), y + Px(4)), UseMnemonic = false });
                Control input;
                if (s.IsNumber)
                {
                    var n = new NumericUpDown { Minimum = s.Min, Maximum = s.Max, Width = Px(120), Location = new Point(Px(210), y) };
                    n.Value = decimal.TryParse(shown, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? Math.Max(s.Min, Math.Min(s.Max, v)) : decimal.Parse(s.Default, CultureInfo.InvariantCulture);
                    input = n;
                    if (s.Key == "battleSize")
                    {
                        var reduce = Btn("降至 300 人", () => n.Value = Math.Min(n.Value, 300m));
                        reduce.Name = "ReduceBattleSize";
                        reduce.Location = new Point(Px(346), y);
                        reduce.Enabled = n.Value > 300;
                        n.ValueChanged += (sender, args) => reduce.Enabled = n.Value > 300;
                        body.Controls.Add(reduce);
                    }
                }
                else
                {
                    var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = Px(320), Location = new Point(Px(210), y) };
                    foreach (var l in s.Labels) c.Items.Add(l);
                    int i = Array.IndexOf(s.Values, shown);
                    if (i < 0) { c.Items.Add("文件里是 " + shown); i = c.Items.Count - 1; }
                    c.SelectedIndex = i;
                    input = c;
                }
                inputs[s.Key] = input;
                body.Controls.Add(input);
                string note = s.Note ?? "";
                if (cur == null) note = (note.Length > 0 ? note + "。" : "") + "文件里没写，用的是 Coop 默认";
                int h = Px(30);
                if (note.Length > 0)
                {
                    var nl = new Label { Text = note, ForeColor = Theme.TextMuted, Font = Theme.Small, AutoSize = false, Location = new Point(Px(544), y + Px(4)), UseMnemonic = false };
                    nl.Size = new Size(Px(310), TextRenderer.MeasureText(note, nl.Font, ScaledSize(310, 0), TextFormatFlags.WordBreak).Height + Px(2));
                    body.Controls.Add(nl);
                    h = Math.Max(h, nl.Height + Px(8));
                }
                y += h + Px(4);
            }
            return y;
        }

        string RawOf(CoopSetting s)
        {
            var input = inputs[s.Key];
            if (input is NumericUpDown n) return ((int)n.Value).ToString(CultureInfo.InvariantCulture);
            var c = (ComboBox)input;
            return c.SelectedIndex < s.Values.Length ? s.Values[c.SelectedIndex] : (loaded[s.Key] ?? s.Default);
        }

        /// <summary>测试用：直接改某一项。</summary>
        internal void SetValue(string key, string raw)
        {
            var s = byKey[key];
            if (inputs[key] is NumericUpDown n) n.Value = decimal.Parse(raw, CultureInfo.InvariantCulture);
            else ((ComboBox)inputs[key]).SelectedIndex = Array.IndexOf(s.Values, raw);
        }

        void SetAllDifficulty(string raw)
        {
            foreach (var s in CoopSetting.Difficulty)
                if (inputs.TryGetValue(s.Key, out var c) && c is ComboBox cb && Array.IndexOf(s.Values, raw) is int i && i >= 0) cb.SelectedIndex = i;
        }

        /// <summary>把改过的项写回文件。返回改了什么（给人看的）。</summary>
        internal List<string> SaveChanges()
        {
            var changes = new List<string>();
            foreach (var s in byKey.Values)
            {
                string now = RawOf(s), before = loaded[s.Key];
                if (now == (before ?? s.Default)) continue;
                file.Set(s.Key, s.Section, now);
                changes.Add($"{s.Title}：{s.LabelOf(before ?? s.Default)} → {s.LabelOf(now)}");
            }
            var rates = EditedRates();
            if (changes.Count == 0 && rates == null) return changes;
            if (changes.Count != 0) file.Save();
            if (rates != null)
            {
                rates.Save(xpPath);
                previousXp = rates;
                changes.Add(rates.ToString());
            }
            foreach (var s in byKey.Values) loaded[s.Key] = file.Get(s.Key);
            Log.Info("已修改 Coop 服务器设置：" + string.Join("；", changes));
            return changes;
        }

        void SaveClicked()
        {
            try
            {
                var ch = SaveChanges();
                if (ch.Count == 0) { MessageBox.Show(this, "没有改动。", AppInfo.Name); return; }
                MessageBox.Show(this, "已保存：\r\n" + string.Join("\r\n", ch) + "\r\n\r\n"
                    + (serverRunning() ? "服务器正开着：先在服务器窗口里存档（Esc → 保存），关掉服务器窗口，再重新 Host 才生效。" : "下次开服（Host Co-op Sandbox）生效。"), AppInfo.Name);
            }
            catch (Exception ex) { MessageBox.Show(this, "保存失败，请重新打开核对设置。" + ex.Message, AppInfo.Name); }
        }
    }
}
