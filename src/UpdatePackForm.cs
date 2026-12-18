using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static CalradiaLink.UiMetrics;

namespace CalradiaLink
{
    /// <summary>导出更新包：选朋友现在是哪一版，勾要放进去的模组（默认勾上新加和改动的）。</summary>
    public class UpdatePackForm : Form
    {
        readonly Modpack full;
        readonly List<PackSnapshot> bases;
        readonly bool anyRecord;
        readonly ComboBox cboBase;
        readonly ListView lv;
        readonly Label note, total;

        /// <param name="full">要导出的完整清单。</param>
        /// <param name="bases">记下的旧版本（最近的在前，和现在一样的已去掉）。</param>
        /// <param name="anyRecord">有没有记下过任何版本（用来说明为什么没得选）。</param>
        public UpdatePackForm(Modpack full, List<PackSnapshot> bases, bool anyRecord)
        {
            this.full = full;
            this.bases = bases ?? new List<PackSnapshot>();
            this.anyRecord = anyRecord;
            Text = "导出更新包";
            AutoScaleMode = AutoScaleMode.None;
            Font = Theme.Body;
            BackColor = Theme.Page;
            Size = FitWindow(720, 540);
            MinimumSize = FitWindow(560, 420);
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            MaximizeBox = false;
            try { Icon = Theme.AppIcon; } catch { }

            var hint = new Label
            {
                AutoSize = true, ForeColor = Theme.TextMuted, UseMnemonic = false, Margin = Gap(0, 0, 0, 8),
                Text = "更新包只放勾选的模组，比完整包小。朋友那里要先装好下面选的那一版。\r\n"
                     + "没勾的模组和你这里不一样时，朋友的助手会拒绝导入，不会改动文件。"
                     + (full.Mods.Any(m => m.SelfInstall) ? "\r\n创意工坊等各自安装的模组不放进去。" : ""),
            };
            cboBase = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = Px(400), Margin = Gap(0, 2, 0, 2) };
            if (this.bases.Count == 0) { cboBase.Items.Add("（没有旧版本的记录）"); cboBase.Enabled = false; }
            else foreach (var b in this.bases) cboBase.Items.Add(b.Label);
            var baseRow = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = Gap(0, 0, 0, 4) };
            baseRow.Controls.Add(new Label { Text = "朋友现在是", AutoSize = true, ForeColor = Theme.TextMuted, Anchor = AnchorStyles.Left, Margin = Gap(0, 6, 10, 0) });
            baseRow.Controls.Add(cboBase);
            note = new Label { AutoSize = true, UseMnemonic = false, Margin = Gap(0, 4, 0, 8), MaximumSize = new Size(Px(660), 0) };

            lv = new ListView { View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false, CheckBoxes = true, Dock = DockStyle.Fill };
            foreach (var (t, w) in new[] { ("模组", 220), ("版本", 100), ("和那一版比", 180), ("大小", 90) }) lv.Columns.Add(t, w);
            Theme.StyleList(lv);
            foreach (var pm in full.Mods.Where(m => !m.SelfInstall))
                lv.Items.Add(new ListViewItem(new[] { pm.Name ?? pm.Id, pm.Version ?? "", "", Fmt.Size(pm.Size) }) { Tag = pm });

            var ok = new UiButton(ButtonKind.Primary) { Text = "导出…", DialogResult = DialogResult.OK };
            var cancel = new UiButton { Text = "取消", DialogResult = DialogResult.Cancel };
            total = new Label { AutoSize = true, ForeColor = Theme.TextMuted, Anchor = AnchorStyles.Left, Margin = Gap(6, 9, 0, 0), UseMnemonic = false };
            var buttons = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Margin = Gap(0, 8, 0, 0) };
            buttons.Controls.AddRange(new Control[] { ok, cancel, total });
            AcceptButton = ok;
            CancelButton = cancel;

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = Gap(16, 12, 16, 10) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            int row = 0;
            foreach (var (c, fill) in new (Control, bool)[] { (hint, false), (baseRow, false), (note, false), (lv, true), (buttons, false) })
            {
                layout.RowStyles.Add(fill ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
                layout.Controls.Add(c, 0, row++);
            }
            Controls.Add(layout);

            lv.ItemChecked += (s, e) => UpdateTotal();
            cboBase.SelectedIndexChanged += (s, e) => ApplyBase();
            cboBase.SelectedIndex = 0;
        }

        PackSnapshot Base => bases.Count == 0 ? null : bases[Math.Max(0, cboBase.SelectedIndex)];
        /// <summary>朋友现在是第几版（0 = 不知道）。</summary>
        public int BaseRevision => Base?.Pack.Revision ?? 0;
        public List<string> SelectedIds => lv.CheckedItems.Cast<ListViewItem>().Select(i => ((PackMod)i.Tag).Id).ToList();
        internal int BaseIndex { get => cboBase.SelectedIndex; set => cboBase.SelectedIndex = value; }
        internal string NoteText => note.Text;

        void ApplyBase()
        {
            var b = Base?.Pack;
            var changed = b == null ? new List<PackMod>() : PackSnapshots.Changed(b, full);
            lv.BeginUpdate();
            foreach (ListViewItem it in lv.Items)
            {
                var pm = (PackMod)it.Tag;
                it.SubItems[2].Text = b == null ? "" : Change(b.FindMod(pm.Id), pm);
                it.Checked = changed.Contains(pm);
            }
            lv.EndUpdate();
            if (b == null)
                note.Text = (anyRecord ? "记录里没有比现在旧的版本。" : "还没有旧版本的记录（从这一版助手起，发布或导出时会自动记下）。")
                            + "请自己勾选朋友缺少或改动过的模组。";
            else
            {
                var diff = PackDiff.Compare(b, full);
                string what = diff.IsEmpty ? "模组没有变化" : diff.Describe();
                note.Text = $"和第 {b.Revision} 版比：{what}。"
                            + (changed.Count > 0 ? "已勾上新加和改动的模组。" : "没有要放文件的模组，更新包里只有新的清单。");
            }
            UpdateTotal();
        }

        static string Change(PackMod old, PackMod now)
        {
            if (old == null) return "新加";
            if (PackSnapshots.Same(old, now)) return "没变";
            if (old.SelfInstall) return "原来各自安装";
            return old.Version != now.Version ? $"更新 {old.Version} → {now.Version}" : "文件有改动";
        }

        void UpdateTotal()
        {
            var mods = lv.CheckedItems.Cast<ListViewItem>().Select(i => (PackMod)i.Tag).ToList();
            total.Text = $"已选 {mods.Count} 个模组，共 {Fmt.Size(mods.Sum(m => m.Size))}";
        }
    }
}
