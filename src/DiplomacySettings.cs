using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using static CalradiaLink.UiMetrics;

namespace CalradiaLink
{
    // Diplomacy 1.5.7 uses this MCM settings id, including the spelling of Restictions.
    internal sealed class DiplomacySettings
    {
        internal static readonly string DefaultPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "Mount and Blade II Bannerlord", "Configs", "ModSettings", "Global",
            "Diplomacy", "DiplomacySettings_v1.2.json");

        internal sealed class Field
        {
            public readonly int Tab, Max;
            public readonly string Key, Title, Hint;
            public readonly object Default;
            public Field(int tab, string key, string title, string hint, object initial, int max = 0)
            { Tab = tab; Key = key; Title = title; Hint = hint; Default = initial; Max = max; }

            public bool Valid(object value) => Max == 0 ? value is bool : value is int n && n >= 0 && n <= Max;
        }

        public static readonly Field[] Fields =
        {
            new Field(0,"MessengerTravelTime","信使行程（天）","数值越小，信使越快。设为 0 仍可能需要等待。",3,10),
            new Field(0,"SendMessengerMinimumGoldCost","基础费用（第纳尔）","每次派信使的最低费用。",75,10000),
            new Field(0,"SendMessengerGoldHourlyCost","每小时费用（第纳尔）","按路程增加的费用，设为 0 可取消这部分费用。",1,100),
            new Field(0,"EnableMessengerAccidents","信使可能遇袭","开启后，信使途中可能遇袭，无法送达。",true),
            new Field(0,"EnableMessengerRestictions","只联系认识的人","关闭后也能给未见过的人物派信使。",true),

            new Field(1,"EnableWarExhaustion","启用战争疲劳","影响议和及战争结果。修改前请与房主确认并备份存档。",true),
            new Field(1,"EnableWarExhaustionCampaignMapWidget","在大地图显示战报","需启用战争疲劳。所属王国交战时，在地图顶部查看。",true),
            new Field(1,"IndividualWarExhaustionRates","各国分别计算疲劳增长率","根据王国的实力调整增长速度。",true),
            new Field(1,"EnableDiminishingReturns","同类损失的影响递减","重复发生的部分事件带来的战争疲劳会逐次减少。",true),
            new Field(1,"EnableFiefRepatriation","战败后归还封地","严重战败的王国可能需要归还占领的封地。",true),

            new Field(2,"MinimumWarDurationInDays","最短战争时间（天）","开战后至少经过这些天才能提议和平。",21,500),
            new Field(2,"DeclareWarCooldownInDays","再次宣战间隔（天）","与同一王国议和后，需要等待的天数。",21,500),
            new Field(2,"EnableAlliances","允许结盟","王国之间可以缔结同盟。",true),
            new Field(2,"MinimumAllianceDuration","最短同盟时间（天）","结盟后至少维持的天数。",42,500),
            new Field(2,"NonAggressionPactDuration","互不侵犯条约（天）","互不侵犯条约的有效期。",84,1000),
            new Field(2,"NoWarBetweenFriends","好友之间避免宣战","限制关系为好友的统治者之间的战争。",true),
            new Field(2,"PlayerDiplomacyControl","允许封臣控制宣战与议和","即使玩家只是封臣，也能控制所属王国的战争与和平。",false)
        };

        readonly string path;
        string original;
        Dictionary<string, object> values;

        internal DiplomacySettings(string path)
        {
            this.path = path;
            original = Read();
            try
            {
                values = original == null ? new Dictionary<string, object>() :
                    Json.Deserialize<Dictionary<string, object>>(original);
                if (values == null || (values.Count > 0 && !Fields.Any(f => values.ContainsKey(f.Key))))
                    throw new InvalidDataException();
                foreach (var f in Fields)
                    if (!f.Valid(Get(f))) throw new InvalidDataException(f.Title);
            }
            catch (Exception ex)
            {
                throw new InvalidDataException("外交设置格式或数值不兼容，已保留原文件。请在游戏里检查 Diplomacy 设置。\n" + ex.Message, ex);
            }
        }

        string Read() => File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null;
        internal object Get(Field f) => values.TryGetValue(f.Key, out var v) ? v : f.Default;
        internal bool Exists => original != null;

        internal bool Save(IDictionary<string,object> changes)
        {
            var next = new Dictionary<string,object>(values);
            foreach (var item in changes)
            {
                var f = Fields.FirstOrDefault(x => x.Key == item.Key);
                if (f == null || !f.Valid(item.Value)) throw new InvalidDataException("请检查选项和数值范围。");
                if (!Equals(Get(f), item.Value)) next[item.Key] = item.Value;
            }
            if (next.All(k => values.TryGetValue(k.Key, out var v) && Equals(k.Value, v))) return false;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                string updated = Json.Serialize(next, true);
                File.WriteAllText(temp, updated, new UTF8Encoding(false));
                if (Read() != original)
                    throw new IOException("设置已在其他地方修改。请关闭此窗口，重新打开后再调整。");
                if (original != null) File.Replace(temp, path, path + ".bak");
                else File.Move(temp, path);
                original = updated;
                values = next;
                return true;
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }

    internal sealed class DiplomacyForm : Form
    {
        readonly Dictionary<string,Func<object>> read = new Dictionary<string,Func<object>>();
        readonly Panel body = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Surface };
        readonly List<Panel> rows = new List<Panel>();
        readonly List<UiButton> tabs = new List<UiButton>();
        readonly Label status;
        readonly DiplomacySettings settings;
        readonly Func<bool> running;

        internal DiplomacyForm(DiplomacySettings settings, Func<bool> running)
        {
            this.settings = settings;
            this.running = running;
            Text = "外交设置";
            AutoScaleMode = AutoScaleMode.None;
            Font = Theme.Body;
            BackColor = Theme.Page;
            ForeColor = Theme.Text;
            StartPosition = FormStartPosition.CenterParent;
            Icon = Theme.AppIcon;
            MinimumSize = FitWindow(520, 370);
            Size = FitWindow(670, 604);
            var top = new Panel { Dock = DockStyle.Top, Height = Px(110) };
            var menu = new FlowLayoutPanel { Dock = DockStyle.Top, Height = Px(58), Padding = Gap(18,9,0,0) };
            foreach (string name in new[]{"信使","战报与战争疲劳","王国外交"})
            {
                int i = tabs.Count;
                var b = new UiButton { Text = name };
                b.Click += (s,e) => SelectPage(i);
                tabs.Add(b);
                menu.Controls.Add(b);
            }
            status = new Label { Dock = DockStyle.Fill, ForeColor = Theme.TextMuted, Padding = Gap(20,2,20,0) };
            top.Controls.Add(status);
            top.Controls.Add(menu);
            var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = Px(62),
                FlowDirection = FlowDirection.RightToLeft, Padding = Gap(10,9,10,4), BackColor = Theme.Rail };
            var save = new UiButton(ButtonKind.Primary) { Text = "保存到本机" };
            var cancel = new UiButton { Text = "取消", DialogResult = DialogResult.Cancel };
            save.Click += (s,e) => SaveChanges();
            cancel.Click += (s,e) => Close();
            CancelButton = cancel;
            footer.Controls.Add(save);
            footer.Controls.Add(cancel);
            foreach (var field in DiplomacySettings.Fields) AddRow(field);
            body.Resize += (s,e) => LayoutRows();
            Controls.Add(body);
            Controls.Add(footer);
            Controls.Add(top);
            SelectPage(0);
        }

        int page;
        internal void SelectPage(int index)
        {
            page = index;
            for (int i = 0; i < tabs.Count; i++) tabs[i].Kind = i == index ? ButtonKind.Primary : ButtonKind.Secondary;
            body.AutoScrollPosition = Point.Empty;
            LayoutRows();
            RefreshHint();
        }

        void RefreshHint()
        {
            bool warn = page == 1 && !(bool)read["EnableWarExhaustion"]();
            status.ForeColor = warn ? Theme.Warning : Theme.TextMuted;
            status.Text = warn ? "战争疲劳已关闭，仅打开战报也不会显示。开启战争疲劳会改变玩法。"
                : (settings.Exists ? "只改本机设置。" : "未找到原设置，当前显示默认值。") +
                  "联机时请与房主保持一致，退出游戏和服务器后保存，再重新启动。";
        }

        void LayoutRows()
        {
            body.SuspendLayout();
            int width = Math.Max(Px(420), body.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - Px(4));
            int y = 0;
            foreach (var row in rows)
            {
                bool show = (int)row.Tag == page;
                row.Visible = show;
                if (!show) continue;
                row.SetBounds(0,y,width,Px(76));
                y += row.Height;
            }
            body.AutoScrollMinSize = new Size(0,y);
            body.ResumeLayout();
        }

        void AddRow(DiplomacySettings.Field field)
        {
            var row = new Panel { Tag = field.Tab, Size = ScaledSize(610,76) };
            var title = new Label { Text = field.Title, Font = Theme.Bold, AutoSize = true, Location = ScaledPoint(20,8) };
            var hint = new Label { Text = field.Hint, ForeColor = Theme.TextMuted, Location = ScaledPoint(20,32),
                Size = ScaledSize(568,42), Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right };
            row.Controls.Add(title);
            row.Controls.Add(hint);
            var value = settings.Get(field);
            if (field.Max > 0)
            {
                var n = new NumericUpDown { Minimum = 0, Maximum = field.Max, Value = (int)value, Width = Px(108),
                    TextAlign = HorizontalAlignment.Center, Location = ScaledPoint(488,5), AccessibleName = field.Title,
                    Anchor = AnchorStyles.Right | AnchorStyles.Top };
                read[field.Key] = () => (int)n.Value;
                row.Controls.Add(n);
            }
            else
            {
                var box = new CheckBox { Checked = (bool)value, AutoSize = true, Location = ScaledPoint(534,7),
                    AccessibleName = field.Title, Anchor = AnchorStyles.Right | AnchorStyles.Top };
                read[field.Key] = () => box.Checked;
                box.CheckedChanged += (s,e) => { box.Text = box.Checked ? "开启" : "关闭"; RefreshHint(); };
                box.Text = box.Checked ? "开启" : "关闭";
                title.Cursor = Cursors.Hand;
                title.Click += (s,e) => box.Checked = !box.Checked;
                row.Controls.Add(box);
            }
            row.Controls.Add(new Panel { Dock = DockStyle.Bottom, Height = 1, BackColor = Theme.Border });
            rows.Add(row);
            body.Controls.Add(row);
        }

        void SaveChanges()
        {
            try
            {
                if (running()) { MessageBox.Show(this,"请先退出游戏和服务器，避免退出时覆盖设置。",Text); return; }
                bool changed = settings.Save(read.ToDictionary(k => k.Key, k => k.Value()));
                if (changed) MessageBox.Show(this,"已保存到本机。下次启动游戏时生效，请提醒联机伙伴核对设置。",Text);
                Close();
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }
    }
}
