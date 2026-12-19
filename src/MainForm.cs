using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static CalradiaLink.UiMetrics;

namespace CalradiaLink
{
    public class MainForm : WindowFrame
    {
        // ---------- 状态 ----------
        readonly Settings S;
        readonly string[] startArgs;
        readonly string gameDirOverride;
        GameInfo game;
        ModuleIndex idx = new ModuleIndex(new List<ModuleInfo>());
        HashCache cache;
        Modpack pack;                       // 本机保存的整合包（房主：自己发布的；成员：上次同步到的）
        List<string> hostOrder = new List<string>();
        SyncServer server;
        SyncClient client;
        readonly EasyTier et = new EasyTier();
        SteamP2PTransport steam;
        P2PTunnel tunnel;
        ulong steamHostId;
        string hostFieldMode;
        System.Windows.Forms.Timer presenceTimer;
        bool connected;
        int helloBusy;
        int lastLatency = -1;
        string lastHostPackHash;
        HostInfo lastHost;
        SyncPlan lastPlan;
        Modpack remotePack;
        bool busy;
        bool suppressCheck;
        volatile CoopServerState coopLocal;     // 房主：本机正在跑的 Coop 服务器
        int coopProbeBusy;
        System.Windows.Forms.Timer coopTimer;
        bool lastHostCoopReady;                 // 成员：上次看到房主的服务器是不是开好了
        string coopPasswordShown;
        string modulesSig;                      // Modules 文件夹的样子，变了就重新扫描
        /// <summary>测试时不弹托盘通知。</summary>
        internal static bool QuietNotifications = false;
        /// <summary>测试时不去查真的 Coop 服务器（用模拟的状态）。</summary>
        internal bool CoopProbePaused = false;
        AppRelease latestRelease;               // GitHub 上比自己新的版本
        HostInfo hostNewer;                     // 成员：房主的助手比自己新
        string hostUpdateOffered;
        System.Windows.Forms.Timer updateTimer;
        int updateCheckBusy;
        Dictionary<string, (bool direct, int lat)> etRoutes = new Dictionary<string, (bool, int)>();
        int routeBusy;
        DateTime lastRouteCheck;
        SaveBackup saveBackup;
        SaveBackup Backups => saveBackup ?? (saveBackup = new SaveBackup());
        DateTime coopSessionStartUtc;           // 房主：这次 Coop 服务器什么时候开的（之后改过的存档都要备份）
        DateTime lastSaveScan;
        int backupBusy;

        // ---------- 控件 ----------
        static Font UiFont => Theme.Body;
        static Font BoldFont => Theme.Bold;
        Label lblGame, lblStatus, lblConn, lblPack, lblPlanWarn, lblProgress, lblLaunchInfo, lblLaunchWarn, lblGameAddr, lblCoopGuide;
        Label lblCoopState, lblCoopDetail;
        TextBox txtNick, txtRoom, txtSecret, txtPeers, txtPackName, txtLog;
        ComboBox cboMode, cboHost;
        Label lblHostAddr, lblHostHint;
        Button btnCopySteamId, btnCopyCoopAddr, btnCopyCoopPwd;
        Button btnRoomLaunch, btnGameLaunch, btnRejoin;
        bool rejoining;
        RadioButton rbHost, rbMember;
        CheckBox chkWriteLauncher, chkAutoConnect;
        RadioButton rbPlayOnline, rbPlaySingle;
        Label lblPlayHint;
        bool playUiUpdating;
        Button btnConnect, btnDisconnect, btnEtDownload;
        ListView lvMembers, lvMods, lvPending, lvPlan;
        ListBox lstOrder;
        Panel hostPanel, memberPanel;
        Card pendingCard;
        TableLayoutPanel hostStack;
        ProgressBar progress;
        PageTabs tabs;
        NavBar nav;
        Banner banner;
        NotifyIcon tray;
        Button btnUpdate, btnBackups, btnCoopSettings, btnRelays, btnDetails;
        Label lblRelay, membersEmpty;
        Control relayFrame, hostFrame;
        bool editRelays;
        readonly List<Control> busyDisabled = new List<Control>();

        public MainForm(string[] args, string gameDirOverride)
        {
            startArgs = args;
            this.gameDirOverride = gameDirOverride;
            S = Settings.Load();
            Text = $"{AppInfo.Name} v{AppInfo.Version}" + (Elevation.IsAdmin() ? "（管理员）" : "");
            AutoScaleMode = AutoScaleMode.None;
            Font = UiFont;
            Size = FitWindow(1220, 800);
            MinimumSize = FitWindow(600, 500);
            StartPosition = FormStartPosition.CenterScreen;
            BuildUi();
            Log.Line += s => UI(() =>
            {
                if (txtLog.TextLength > 200000) txtLog.Text = txtLog.Text.Substring(100000);
                txtLog.AppendText(s + "\r\n");
            });
            Load += (s, e) => OnLoaded();
            Activated += (s, e) => OnActivatedCheckMods();
            FormClosing += (s, e) =>
            {
                if (busy && e.CloseReason == CloseReason.UserClosing)
                {
                    SetStatus("正在处理文件，请等操作完成后再关闭。");
                    e.Cancel = true;
                    return;
                }
                SaveFields(); Disconnect(); coopTimer?.Stop(); updateTimer?.Stop(); cache?.Save(); S.Save();
                if (tray != null) { tray.Visible = false; tray.Dispose(); tray = null; }
            };
        }

        // =====================================================================
        // 界面
        // =====================================================================
        void BuildUi()
        {
            BackColor = Theme.Page;
            ForeColor = Theme.Text;
            try { Icon = Theme.AppIcon; } catch { }

            var header = new TableLayoutPanel { Dock = DockStyle.Top, Height = Px(72), ColumnCount = 4, RowCount = 1,
                BackColor = Theme.Surface, Padding = Gap(24, 0, 8, 0), Margin = Padding.Empty };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var title = new Label { AutoSize = true, Font = Theme.Title, Text = NavBar.Titles[0], Anchor = AnchorStyles.Left, Margin = Padding.Empty };
            lblGame = new Label { AutoEllipsis = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.TextMuted,
                Margin = Gap(18,5,8,0), UseMnemonic = false };
            var import = BusyBtn("导入整合包", ImportPack, true);
            import.Anchor = AnchorStyles.Right;
            import.Padding = Gap(18,5,18,5);
            import.Margin = Padding.Empty;
            header.Controls.Add(title, 0, 0);
            header.Controls.Add(lblGame, 1, 0);
            header.Controls.Add(import, 2, 0);
            btnUpdate = Btn("检查更新", OnUpdateButton);
            var folder = BusyBtn("游戏目录", ChangeGameDir, false);
            var download = BusyBtn("下载完整包", DownloadReleasePack, false);

            tabs = new PageTabs { Dock = DockStyle.Fill };
            tabs.TabPages.Add(BuildConnectTab());
            tabs.TabPages.Add(BuildPackTab());
            tabs.TabPages.Add(BuildLaunchTab());
            tabs.TabPages.Add(BuildLogTab());
            tabs.SelectedIndexChanged += (s, e) => { if (tabs.SelectedIndex == 2) RefreshLaunch(); };
            tabs.SelectedIndexChanged += (s, e) => { if (tabs.SelectedIndex >= 0) title.Text = NavBar.Titles[tabs.SelectedIndex]; };
            nav = new NavBar(tabs, download, folder, btnUpdate) { Badge = NavBadge };
            header.Controls.Add(WindowButtons(nav, header, lblGame, title, nav), 3, 0);
            banner = new Banner();

            // ----- 状态栏 -----
            var statusBar = new Panel { Dock = DockStyle.Bottom, Height = Px(34), BackColor = Theme.Surface, Padding = Gap(27, 0, 27, 0) };
            statusBar.Paint += (s, e) => { using (var pen = new Pen(Theme.Border)) e.Graphics.DrawLine(pen, 0, 0, statusBar.Width, 0); };
            lblStatus = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.TextMuted, AutoEllipsis = true, UseMnemonic = false };
            statusBar.Controls.Add(lblStatus);

            var sheet = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface };
            sheet.Controls.Add(tabs);
            sheet.Controls.Add(banner);
            sheet.Controls.Add(header);
            sheet.Controls.Add(statusBar);
            Controls.Add(sheet);
            Controls.Add(nav);
            Wallpaper.Attach(tabs, nav, icon => {
                Icon = icon;
                if (tray != null) tray.Icon = icon;
            });
            if (tabs.Wallpaper != null) tabs.Wallpaper.Switched += FitListBackgrounds;
            void ReflowFrame()
            {
                if (WindowState == FormWindowState.Minimized) return;
                nav.AutoScroll = ClientSize.Height < Px(tabs.Wallpaper == null ? 484 : 490);
                bool small = ClientSize.Width < Px(1020);
                nav.Compact(small, tabs.Wallpaper != null && ClientSize.Height < Px(600));
                bool narrow = ClientSize.Width < Px(780);
                header.Height = Px(narrow ? 56 : 72);
                lblGame.Visible = !narrow;
                title.Font = narrow ? Theme.Big : Theme.Title;
                foreach (TabPage page in tabs.TabPages)
                    page.Padding = narrow ? Gap(10, 4, 10, 4) : Gap(24, 6, 24, 6);
            }
            ClientSizeChanged += (s,e) => ReflowFrame();
            ReflowFrame();
            AllowDrop = true;
            string DropPath(DragEventArgs e) => e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length == 1 &&
                IsPackPath(paths[0]) ? paths[0] : null;
            DragEnter += (s, e) => e.Effect = !busy && DropPath(e) != null ? DragDropEffects.Copy : DragDropEffects.None;
            DragDrop += (s, e) => { var file = DropPath(e); if (file != null) ReviewPack(file); };
        }

        // Keep native table rows legible without painting a white block below the data.
        void FitListBackgrounds()
        {
            if (tabs.Wallpaper == null) return;
            bool enabled = tabs.Wallpaper.Enabled;
            lvMembers.MaximumSize = enabled ? new Size(0, Px(36) + lvMembers.Items.Count *
                (lvMembers.SmallImageList.ImageSize.Height + Px(2))) : Size.Empty;
            lstOrder.MaximumSize = enabled ? new Size(0, Math.Max(1, lstOrder.Items.Count) * lstOrder.ItemHeight) : Size.Empty;
        }

        string NavBadge(int i)
        {
            if (i != 1) return null;
            if (rbHost != null && rbHost.Checked) return lvPending != null && lvPending.Items.Count > 0 ? lvPending.Items.Count.ToString() : null;
            return lastPlan != null && !lastPlan.Ready ? "要同步" : null;
        }

        TabPage BuildConnectTab()
        {
            var page = NewPage("联机");

            var grid = new TableLayoutPanel { AutoSize = true, ColumnCount = 4, RowCount = 8, Dock = DockStyle.Fill, Margin = new Padding(0) };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));

            txtNick = Txt();
            rbHost = new UiToggle { Text = "创建房间" };
            rbMember = new UiToggle { Text = "加入房间" };
            rbHost.CheckedChanged += (s, e) => { UpdateRoleUi(); nav?.Invalidate(); OnRoleChanged(); };
            var roleRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Gap(0, 4, 16, 4) };
            roleRow.Controls.Add(rbHost);
            roleRow.Controls.Add(rbMember);

            txtRoom = Txt();
            txtSecret = Txt();
            txtSecret.UseSystemPasswordChar = true;
            cboMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = Gap(0, 4, 16, 4) };
            cboMode.Items.AddRange(new object[]
            {
                "EasyTier  ·  内置组网（需管理员）",
                "Steam P2P  ·  好友直连",
                "手动地址  ·  VPN 或公网",
            });
            cboMode.SelectedIndexChanged += (s, e) =>
            {
                SwapHostField();
                if (Mode != Settings.ModeSteam && !connected) StopSteam();
                UpdateRoleUi();
            };
            txtPeers = Txt();
            cboHost = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = Gap(0, 4, 16, 4), MaxDropDownItems = 20 };
            cboHost.DropDown += (s, e) => FillSteamFriends();
            lblHostAddr = Lbl("房主地址");
            lblHostHint = new Label { AutoSize = true, ForeColor = Theme.TextMuted, Margin = Gap(0, 4, 3, 4), Anchor = AnchorStyles.Left, UseMnemonic = false };

            lblRelay = Lbl("中继节点");
            relayFrame = Framed(txtPeers);
            hostFrame = new ComboFrame(cboHost);
            var fields = new (Label name, Control field)[]
            {
                (Lbl("昵称"), Framed(txtNick)), (Lbl("身份"), roleRow),
                (Lbl("房间名"), Framed(txtRoom)), (Lbl("房间密码"), Framed(txtSecret)),
                (Lbl("联机方式"), new ComboFrame(cboMode)), (lblHostAddr, hostFrame), (lblRelay, relayFrame)
            };
            bool? single = null;
            void ArrangeFields(bool compact)
            {
                if (single == compact) return;
                single = compact;
                grid.SuspendLayout();
                for (int i = 0; i < fields.Length; i++)
                {
                    var pair = fields[i];
                    int col = compact || i >= 4 ? 0 : i % 2 * 2;
                    int row = compact ? (i < 5 ? i : i+1) : (i < 5 ? i/2 : i-2);
                    void Place(Control c, int x, int span)
                    {
                        if (c.Parent == null) grid.Controls.Add(c, x, row);
                        else grid.SetCellPosition(c, new TableLayoutPanelCellPosition(x, row));
                        grid.SetColumnSpan(c, span);
                    }
                    Place(pair.name, col, 1);
                    Place(pair.field, col+1, compact || i>=5 ? 3 : 1);
                }
                if (lblHostHint.Parent == null) grid.Controls.Add(lblHostHint);
                grid.SetCellPosition(lblHostHint, new TableLayoutPanelCellPosition(compact ? 1 : 2, compact ? 5 : 2));
                grid.SetColumnSpan(lblHostHint, compact ? 3 : 2);
                grid.ResumeLayout(true);
            }
            ArrangeFields(false);

            btnConnect = Btn("连接", () => Connect(), ButtonKind.Primary);
            btnConnect.MinimumSize = ScaledSize(88, 32);
            btnDisconnect = Btn("断开", Disconnect);
            btnEtDownload = Btn("下载组网组件", () => DownloadEasyTier(null));
            lblConn = new Label { AutoSize = true, Font = BoldFont, ForeColor = Theme.TextMuted, Margin = Gap(6, 10, 3, 3), Text = "未连接", UseMnemonic = false };
            btnCopySteamId = Btn("复制我的 Steam ID", CopySteamId);
            chkAutoConnect = new CheckBox { Text = "自动重连上次的房间", AutoSize = true, Margin = Gap(0, 10, 16, 3), ForeColor = Theme.TextMuted };
            btnRelays = Btn("中继设置", () => { editRelays = !editRelays; UpdateRoleUi(); }, ButtonKind.Ghost);
            btnDetails = Btn("连接详情", ShowPeers);
            var actions = Flow(btnConnect, btnDisconnect, btnEtDownload, btnCopySteamId, btnDetails, btnRelays, chkAutoConnect, lblConn);
            actions.Margin = Gap(0, 10, 0, 0);
            var roomCard = new Card("连接设置", VStack((grid, 0), (actions, 0)));

            // ----- Coop 房间：房主开没开服务器、怎么进 -----
            lblCoopState = new Label { AutoSize = true, Font = Theme.Big, Margin = Gap(0, 0, 0, 9), UseMnemonic = false };
            lblCoopDetail = new Label { AutoSize = true, ForeColor = Theme.TextMuted, Margin = Gap(0, 0, 0, 4), UseMnemonic = false };
            lblGameAddr = new Label { AutoSize = true, Margin = Gap(0, 4, 0, 12), UseMnemonic = false };
            btnCopyCoopAddr = Btn("复制直连地址", CopyCoopAddress);
            btnCopyCoopPwd = Btn("复制 Coop 密码", CopyCoopPassword);
            btnBackups = Btn("存档备份", ShowBackups);
            btnCoopSettings = Btn("服务器设置", ShowCoopSettings);
            btnRoomLaunch = Btn("启动骑砍2", () => {
                if (busy || rejoining || CanReopen) return;
                tabs.SelectedIndex = 2;
                Launch();
            });
            btnRejoin = Btn("重开并重连", ReopenClient, ButtonKind.Primary);
            btnRejoin.Name = "RejoinLocalServer";
            var coopTools = Flow(btnCopyCoopAddr, btnCopyCoopPwd, btnRoomLaunch, btnRejoin,
                Btn("联机体检", ShowCheckup), btnBackups, btnCoopSettings);
            Theme.CollapseWhenEmpty(lblCoopDetail);
            var coopCard = new Card("Coop 服务器", VStack((lblCoopState, 0), (lblCoopDetail, 0), (lblGameAddr, 0), (coopTools, 0)));

            lvMembers = MakeList(false, false, ("昵称", 84), ("线路", 78), ("延迟", 65), ("版本", 60), ("整合包", 76), ("身份", 48));
            // 六个基本字段在小窗口里也能读到。列表滚动条占用的宽度已从 ClientSize 中扣除。
            int[] baseWidths = lvMembers.Columns.Cast<ColumnHeader>().Select(c => c.Width).ToArray();
            int[] compactWidths = { Px(76), Px(76), Px(56), Px(51), Px(68), Px(42) };
            bool sizingMembers = false;
            void FitMembers()
            {
                if (sizingMembers || !lvMembers.Visible || lvMembers.ClientSize.Width <= 0) return;
                sizingMembers = true;
                lvMembers.BeginUpdate();
                try
                {
                    int remaining = lvMembers.ClientSize.Width - Px(4);
                    int free = remaining - compactWidths.Sum();
                    double factor = Math.Min(1, Math.Max(0, (double)free / Math.Max(1, baseWidths.Sum()-compactWidths.Sum())));
                    for (int i = 0; i < baseWidths.Length; ++i)
                    {
                        int w = compactWidths[i] + (int)(factor * (baseWidths[i] - compactWidths[i]));
                        if (i == 0) w += Math.Max(0, remaining - baseWidths.Sum()) / 2;
                        if (i == baseWidths.Length - 1) w = Math.Max(w, remaining);
                        remaining -= w;
                        if (lvMembers.Columns[i].Width != w) lvMembers.Columns[i].Width = w;
                    }
                }
                finally { lvMembers.EndUpdate(); sizingMembers = false; }
            }
            lvMembers.ClientSizeChanged += (s,e) => FitMembers();
            lvMembers.VisibleChanged += (s,e) => FitMembers();
            lvMembers.ShowItemToolTips = true;
            membersEmpty = new Label { Text = "连接房间后，成员和同步状态会显示在这里。", Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter, ForeColor = Theme.TextMuted };
            var people = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            people.Controls.Add(membersEmpty);
            people.Controls.Add(lvMembers);
            lvMembers.Visible = false;
            var membersCard = new Card("房间成员", people);

            // 空间充足时左右排列；变窄后按内容高度上下排列，不压缩表头和按钮。
            var lower = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = Padding.Empty };
            lower.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 47));
            lower.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 53));
            lower.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            lower.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
            coopCard.Dock = membersCard.Dock = DockStyle.Fill;
            lower.Controls.Add(coopCard, 0, 0);
            lower.Controls.Add(membersCard, 1, 0);
            bool? stacked = null;
            int RoomHeight(int w)
            {
                ArrangeFields(w < Px(700));
                bool stack = w < Px(915);
                if (stacked != stack)
                {
                    stacked = stack;
                    lower.SuspendLayout();
                    lower.SetCellPosition(membersCard, new TableLayoutPanelCellPosition(stack ? 0 : 1, stack ? 1 : 0));
                    lower.SetColumnSpan(coopCard, stack ? 2 : 1);
                    lower.SetColumnSpan(membersCard, stack ? 2 : 1);
                    lower.RowStyles[0].SizeType = stack ? SizeType.Absolute : SizeType.Percent;
                    lower.RowStyles[1].SizeType = stack ? SizeType.Percent : SizeType.Absolute;
                    lower.RowStyles[1].Height = stack ? 100 : 0;
                    coopCard.Margin = Gap(0,0,stack ? 0 : 12,12);
                    lower.ResumeLayout(true);
                }
                int top = RequiredHeight(roomCard, w);
                int coop = RequiredHeight(coopCard, stack ? w : w*47/100) + Px(4);
                int row = stack ? coop : 100;
                if (lower.RowStyles[0].Height != row) lower.RowStyles[0].Height = row;
                return top + (stack ? coop + Px(206) : Math.Max(coop, Px(205)));
            }
            var room = new PageViewport(VStack((roomCard, 0), (lower, 100)), RoomHeight);
            foreach (Control c in new Control[] { lblCoopDetail, lblCoopState, lblGameAddr, lblHostHint, lblConn, btnCopyCoopAddr })
                c.TextChanged += (s,e) => room.PerformLayout();
            foreach (Control c in new Control[] { relayFrame, hostFrame, btnBackups, btnCoopSettings, btnRejoin, btnCopyCoopAddr, btnCopyCoopPwd, btnCopySteamId, btnConnect, btnDisconnect, btnDetails, btnRelays, btnEtDownload })
                c.VisibleChanged += (s,e) => room.PerformLayout();
            btnRejoin.TextChanged += (s,e) => room.PerformLayout();
            page.Controls.Add(room);
            return page;
        }

        TabPage BuildPackTab()
        {
            var page = NewPage("整合包");
            lblPack = new Label { AutoSize = true, ForeColor = Theme.TextMuted, Font = Theme.Body, Margin = Gap(2, 0, 3, 14), Text = "还没有整合包", UseMnemonic = false };

            // ----- 房主 -----
            txtPackName = Txt();
            var nameBox = Framed(txtPackName, 190);
            nameBox.Margin = Gap(0, 3, 10, 3);
            var hostTools = Flow(Lbl("名称"), nameBox,
                Btn("从启动器导入", UseLauncherSelection),
                Btn("上移", () => MoveSelected(-1)), Btn("下移", () => MoveSelected(1)),
                Btn("自动排序", AutoSort), Btn("Coop 联机模式", CoopPreset), BusyBtn("发布整合包", Publish, true));
            var hostHint = new Label
            {
                AutoSize = true, ForeColor = Theme.TextMuted, Margin = Gap(0, 4, 3, 8),
                Text = "按列表顺序加载。勾选本地 Coop 后，发布和导出会带上客户端文件。请在授权范围内分享。",
            };
            lvMods = MakeList(true, ("模组", 212), ("Id", 195), ("版本", 98), ("来源", 78), ("状态", 136));
            lvMods.ItemChecked += (s, e) =>
            {
                if (suppressCheck) return;
                SyncHostOrderFromList();
                if (e.Item.Tag is ModuleInfo info && e.Item.SubItems.Count == 5)
                    e.Item.SubItems[4].Text = ModItem(info, e.Item.Checked).SubItems[4].Text;
            };

            lvPending = MakeList(false, ("提交人", 110), ("模组", 220), ("版本", 100), ("大小", 90), ("时间", 110));
            var pendingTools = Flow(BusyBtn("接受并发布", AcceptPending, true), BusyBtn("拒绝", RejectPending, false), Btn("刷新", RefreshPending));
            pendingTools.Margin = Gap(0, 8, 0, 0);
            var modsCard = new Card("模组与加载顺序", VStack((hostTools, 0), (hostHint, 0), (lvMods, 100)));
            pendingCard = new Card("待审核的模组", VStack((lvPending, 100), (pendingTools, 0)));

            hostPanel = new Panel { Dock = DockStyle.Fill };
            hostStack = VStack((modsCard, 66), (pendingCard, 34));
            hostPanel.Controls.Add(hostStack);

            // ----- 成员 -----
            var memberTools = Flow(BusyBtn("一键同步", SyncNow, true), BusyBtn("检查更新", () => CheckPlan(true), false),
                BusyBtn("把我的模组提交给房主…", SubmitMine, false), BusyBtn("获取 / 更新 Coop…", () => GetCoop(null), false));
            lblPlanWarn = new Label { AutoSize = true, ForeColor = Theme.Danger, Margin = Gap(0, 4, 3, 6), UseMnemonic = false };
            lvPlan = MakeList(false, ("模组", 180), ("房主版本", 92), ("我的版本", 92), ("状态", 160), ("需下载", 84), ("备注", 180));
            lvPlan.DoubleClick += (s, e) => OpenSelfInstallPage();
            Theme.CollapseWhenEmpty(lblPlanWarn);
            memberPanel = new Panel { Dock = DockStyle.Fill };
            memberPanel.Controls.Add(VStack((new Card("和房主同步", VStack((memberTools, 0), (lblPlanWarn, 0), (lvPlan, 100))), 100)));

            var center = new Panel { Dock = DockStyle.Fill };
            center.Controls.Add(hostPanel);
            center.Controls.Add(memberPanel);

            progress = new ProgressBar { Dock = DockStyle.Fill, Maximum = 1000, Height = Px(16), Margin = Gap(8, 12, 8, 3), Visible = false };   // 忙的时候才显示
            lblProgress = new Label { AutoSize = true, ForeColor = Theme.TextMuted, Margin = Gap(3, 11, 3, 3) };
            var bottom = new TableLayoutPanel { AutoSize = true, ColumnCount = 5, Dock = DockStyle.Fill, Margin = Gap(0, 0, 0, 8) };
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bottom.Controls.Add(BusyBtn("导出整合包文件…", ExportPack, false), 0, 0);
            bottom.Controls.Add(BusyBtn("导出更新包…", ExportUpdatePack, false), 1, 0);
            bottom.Controls.Add(BusyBtn("下载完整包", DownloadReleasePack, false), 2, 0);
            bottom.Controls.Add(progress, 3, 0);
            bottom.Controls.Add(lblProgress, 4, 0);

            int PackHeight(int w)
            {
                int rows = RequiredHeight(lblPack, w) + RequiredHeight(bottom, w) + Px(255);
                int usable = Math.Max(1, w - Px(36));
                if (rbHost.Checked)
                    return rows + RequiredHeight(hostTools, usable) + RequiredHeight(hostHint, usable)
                        + (pendingCard.Visible ? Px(230) : 0);
                return rows + RequiredHeight(memberTools, usable) + RequiredHeight(lblPlanWarn, usable);
            }
            var packs = new PageViewport(VStack((lblPack, 0), (center, 100), (bottom, 0)), PackHeight);
            foreach (Control c in new Control[] { lblPack, lblPlanWarn, pendingCard, hostPanel })
            {
                c.TextChanged += (s,e) => packs.PerformLayout();
                c.VisibleChanged += (s,e) => packs.PerformLayout();
            }
            page.Controls.Add(packs);
            return page;
        }

        TabPage BuildLaunchTab()
        {
            var page = NewPage("启动游戏");
            RadioButton PlayBtn(string text, string mode)
            {
                var r = new UiToggle { Text = text };
                r.CheckedChanged += (s, e) => { if (r.Checked && !playUiUpdating) SwitchPlayMode(mode); };
                busyDisabled.Add(r);
                return r;
            }
            rbPlayOnline = PlayBtn("Coop 联机", Settings.PlayOnline);
            rbPlaySingle = PlayBtn("单机模组", Settings.PlaySingle);
            lblPlayHint = new Label { AutoSize = true, ForeColor = Theme.TextMuted, Margin = Gap(8, 10, 3, 3), UseMnemonic = false };
            var playCard = new Card(null, Flow(rbPlayOnline, rbPlaySingle, lblPlayHint));

            lblLaunchInfo = new Label { AutoSize = true, Font = BoldFont, Margin = Gap(0, 0, 3, 4), UseMnemonic = false };
            lblLaunchWarn = new Label { AutoSize = true, ForeColor = Theme.Danger, Margin = Gap(0, 0, 3, 6), UseMnemonic = false };
            lstOrder = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, BorderStyle = BorderStyle.None, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = Px(30) };
            lstOrder.DrawItem += DrawOrderItem;
            Theme.CollapseWhenEmpty(lblLaunchWarn);
            lblCoopGuide = new Label { AutoSize = true, ForeColor = Theme.Text, Margin = Gap(0, 10, 3, 0), Visible = false, UseMnemonic = false };
            var orderCard = new Card("加载顺序", VStack((lblLaunchInfo, 0), (lblLaunchWarn, 0), (lstOrder, 100), (lblCoopGuide, 0)));

            chkWriteLauncher = new CheckBox
            {
                Text = "同步到官方启动器，接受 Steam 邀请时沿用这套模组",
                AutoSize = true, Margin = Gap(0, 8, 3, 0), ForeColor = Theme.TextMuted,
            };
            var launch = btnGameLaunch = BusyBtn("启动骑砍2", Launch, true);
            launch.Font = Theme.Big;
            launch.Padding = Gap(26, 6, 26, 6);
            launch.MinimumSize = ScaledSize(0, 42);
            launch.Margin = Gap(0, 0, 14, 0);
            var tools = Flow(launch, Btn("解除模组 DLL 锁定", Unblock), Btn("打开模组文件夹", () => OpenFolder(game?.ModulesDir)),
                Btn("打开备份文件夹", () => OpenFolder(game?.BackupRoot)), BusyBtn("获取 / 更新 Coop…", () => GetCoop(null), false),
                Btn("Coop 中英对照", ShowCoopGlossary));
            foreach (Control c in tools.Controls) if (c != launch) c.Margin = Gap(0, 6, 8, 0);
            var launchCard = new Card(null, VStack((tools, 0), (chkWriteLauncher, 0)));

            int PlayHeight(int w) => RequiredHeight(playCard,w) + RequiredHeight(launchCard,w) + Px(232)
                + RequiredHeight(lblLaunchInfo,w-Px(36)) + RequiredHeight(lblLaunchWarn,w-Px(36)) + RequiredHeight(lblCoopGuide,w-Px(36));
            var play = new PageViewport(VStack((playCard, 0), (orderCard, 100), (launchCard, 0)), PlayHeight);
            foreach (Control c in new Control[] { lblPlayHint, lblLaunchWarn, lblLaunchInfo, lblCoopGuide })
                c.TextChanged += (s, e) => play.PerformLayout();
            page.Controls.Add(play);
            return page;
        }

        void DrawOrderItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            bool sel = (e.State & DrawItemState.Selected) != 0;
            if (sel || !Wallpaper.Draw(lstOrder, e.Graphics, e.Bounds))
                using (var bg = new SolidBrush(sel ? Theme.AccentSoft : Theme.Surface)) e.Graphics.FillRectangle(bg, e.Bounds);
            string t = lstOrder.GetItemText(lstOrder.Items[e.Index]);
            int dot = t.IndexOf(". ", StringComparison.Ordinal);
            string num = dot > 0 && dot < 5 ? t.Substring(0, dot).Trim() : "";
            string rest = num.Length > 0 ? t.Substring(dot + 2) : t;
            var r = e.Bounds;
            TextRenderer.DrawText(e.Graphics, num, Theme.Body, new Rectangle(r.X, r.Y, Px(30), r.Height), Theme.TextMuted,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(e.Graphics, rest, Theme.Body, new Rectangle(r.X + Px(42), r.Y, r.Width - Px(46), r.Height), rest.StartsWith("✗") ? Theme.Danger : Theme.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }

        TabPage BuildLogTab()
        {
            var page = NewPage("日志");
            txtLog = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, BackColor = Theme.Surface, BorderStyle = BorderStyle.None, Font = Theme.Mono };
            page.Controls.Add(VStack((new Card(null, txtLog), 100)));
            return page;
        }

        // ---------- 小工具 ----------
        static int RequiredHeight(Control c, int width) => !c.Visible ? 0 :
            c.GetPreferredSize(new Size(Math.Max(1, width-c.Margin.Horizontal),0)).Height + c.Margin.Vertical;

        static TabPage NewPage(string text) => new TabPage(text) { Padding = Gap(24, 6, 24, 6), BackColor = Theme.Page, UseVisualStyleBackColor = false };
        static TextBox Txt() => new TextBox { Dock = DockStyle.Fill, Margin = Gap(0, 4, 16, 4) };
        static Label Lbl(string t) => new Label { Text = t, AutoSize = true, ForeColor = Theme.TextMuted, Margin = Gap(0, 4, 10, 4), Anchor = AnchorStyles.Left };

        static InputBox Framed(TextBox t, int width = 0)
        {
            var f = new InputBox(t);
            if (width > 0) f.Width = Px(width); else f.Anchor = AnchorStyles.Left | AnchorStyles.Right;   // 与下拉框同高，上下居中
            return f;
        }

        static UiButton Btn(string text, Action onClick, ButtonKind kind = ButtonKind.Secondary)
        {
            var b = new UiButton(kind) { Text = text };
            b.Click += (s, e) => onClick();
            return b;
        }

        /// <summary>忙的时候会被禁用的按钮。primary = 主按钮。</summary>
        Button BusyBtn(string text, Action onClick, bool primary)
        {
            var b = Btn(text, onClick, primary ? ButtonKind.Primary : ButtonKind.Secondary);
            busyDisabled.Add(b);
            return b;
        }

        static FlowLayoutPanel Flow(params Control[] cs)
        {
            var f = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Margin = Gap(0, 0, 0, 2) };
            f.Controls.AddRange(cs);
            return f;
        }

        static TableLayoutPanel VStack(params (Control c, float percent)[] items)
        {
            var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = items.Length, Margin = new Padding(0), Padding = new Padding(0) };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            int row = 0;
            foreach (var (c, pct) in items)
            {
                t.RowStyles.Add(pct > 0 ? new RowStyle(SizeType.Percent, pct) : new RowStyle(SizeType.AutoSize));
                c.Dock = DockStyle.Fill;
                if (pct <= 0 && c is Card card) { card.AutoSize = true; card.AutoSizeMode = AutoSizeMode.GrowAndShrink; }   // 高度跟着内容走
                t.Controls.Add(c, 0, row++);   // 固定行号：中间有隐藏的行时，后面的不会挤上来
            }
            return t;
        }

        static ListView MakeList(bool checkboxes, params (string, int)[] cols) => MakeList(checkboxes, true, cols);

        static ListView MakeList(bool checkboxes, bool fillLast, params (string, int)[] cols)
        {
            var lv = new ListView { View = View.Details, FullRowSelect = true, HideSelection = false, CheckBoxes = checkboxes, MultiSelect = false, Dock = DockStyle.Fill };
            foreach (var (t, w) in cols) lv.Columns.Add(t, w);
            Theme.StyleList(lv, fillLast: fillLast);
            return lv;
        }

        void UI(Action a)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { if (InvokeRequired) BeginInvoke(a); else a(); } catch (ObjectDisposedException) { } catch (InvalidOperationException) { }
        }

        void SetStatus(string s) => UI(() => lblStatus.Text = s);

        void SetProgress(long done, long total)
        {
            UI(() =>
            {
                if (total <= 0) { progress.Style = ProgressBarStyle.Marquee; lblProgress.Text = ""; return; }
                progress.Style = ProgressBarStyle.Continuous;
                progress.Value = (int)Math.Max(0, Math.Min(1000, done * 1000 / total));
                lblProgress.Text = $"{Fmt.Size(done)} / {Fmt.Size(total)}";
            });
        }

        /// <summary>后台执行耗时操作，期间禁用相关按钮，出错弹窗。</summary>
        void RunBusy(string what, Action work, Action done = null, Action failed = null)
        {
            if (busy) { MessageBox.Show(this, "还有操作在进行，请稍等。", AppInfo.Name); return; }
            busy = true;
            progress.Visible = true;
            foreach (var c in busyDisabled) c.Enabled = false;
            RefreshLaunchButtons();
            SetStatus(what + "…");
            progress.Style = ProgressBarStyle.Marquee;
            lblProgress.Text = "";
            Task.Run(() =>
            {
                Exception err = null;
                try { work(); } catch (Exception ex) { err = ex; }
                UI(() =>
                {
                    busy = false;
                    progress.Visible = false;
                    foreach (var c in busyDisabled) c.Enabled = true;
                    RefreshLaunchButtons();
                    progress.Style = ProgressBarStyle.Continuous;
                    progress.Value = 0;
                    if (err != null)
                    {
                        failed?.Invoke();
                        Log.Error(what + "失败", err);
                        SetStatus(what + "失败：" + err.Message);
                        MessageBox.Show(this, what + "失败：\r\n\r\n" + err.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                    else
                    {
                        lblProgress.Text = "";
                        done?.Invoke();
                    }
                });
            });
        }

        // =====================================================================
        // 启动 / 设置
        // =====================================================================
        void OnLoaded()
        {
            txtNick.Text = S.Nick;
            txtRoom.Text = S.RoomName;
            txtSecret.Text = S.RoomSecret;
            txtPeers.Text = S.RelayPeers;
            txtPackName.Text = S.PackName;
            cboMode.SelectedIndex = S.ConnMode == Settings.ModeSteam ? 1 : S.ConnMode == Settings.ModeManual ? 2 : 0;
            chkWriteLauncher.Checked = S.WriteLauncherData;
            chkAutoConnect.Checked = S.AutoConnect;
            rbHost.Checked = S.IsHost;
            rbMember.Checked = !S.IsHost;
            Log.Info($"{AppInfo.Name} v{AppInfo.Version} 启动，数据目录：{AppPaths.DataDir}");

            cache = new HashCache(AppPaths.HashCacheFile);
            pack = Json.Load<Modpack>(AppPaths.PackFile);
            LoadGame(gameDirOverride ?? S.GameDir);
            if (game == null)
            {
                MessageBox.Show(this, "没自动找到骑砍2的安装目录，请手动选择（就是有 bin 和 Modules 文件夹的那个目录）。", AppInfo.Name);
                ChangeGameDir();
            }
            hostOrder = pack?.LoadOrder?.ToList() ?? LauncherSelection();
            RefreshHostMods();
            RefreshPending();
            RefreshPackLabel();
            UpdateRoleUi();
            RefreshLaunch();
            modulesSig = game != null ? ModulesSig() : null;
            CheckNewMods();
            StartCoopProbe();
            StartUpdateChecks();
            if (startArgs.Contains("--updated"))
            {
                Log.Info($"助手已更新到 v{AppInfo.Version}");
                banner.ShowBanner(BannerKind.Success, "updated", $"助手已经更新到 v{AppInfo.Version}。",
                    ("看看更新了啥", () => OpenUrl(Updater.ReleasesPage + "/tag/v" + AppInfo.Version, Updater.ReleasesPage)));
            }
            string file = startArgs.FirstOrDefault(a => IsPackPath(a) && File.Exists(a));
            if (file != null) BeginInvoke((Action)(() => ReviewPack(file)));
            else if (startArgs.Contains("--autoconnect")) BeginInvoke((Action)(() => Connect()));
            else if (!startArgs.Contains("--no-connect") && S.AutoConnect && S.ConnectedOnce && game != null) BeginInvoke((Action)TryAutoConnect);
        }

        void LoadGame(string dir)
        {
            game = GameLocator.Locate(dir);
            if (game == null) { lblGame.Text = "没找到骑砍2"; return; }
            idx = ModuleScanner.Scan(game);
            lblGame.Text = $"骑马与砍杀 2   {game.Version}    ·    {idx.All.Count} 个模块";
            Log.Info($"找到游戏：{game.Dir}，版本 {game.Describe()}，{idx.All.Count} 个模块" + (game.WorkshopDir != null ? "（含创意工坊）" : ""));
        }

        void Rescan()
        {
            if (game == null) return;
            idx = ModuleScanner.Scan(game);
            UI(() => lblGame.Text = $"骑马与砍杀 2   {game.Version}    ·    {idx.All.Count} 个模块");
        }

        void ChangeGameDir()
        {
            using (var d = new FolderBrowserDialog { Description = "选择骑砍2安装目录（里面有 bin 和 Modules）" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                if (!Directory.Exists(Path.Combine(d.SelectedPath, "Modules")) || !Directory.Exists(Path.Combine(d.SelectedPath, "bin")))
                {
                    MessageBox.Show(this, "这个目录里没有 bin 和 Modules，不像骑砍2的安装目录。", AppInfo.Name);
                    return;
                }
                S.GameDir = d.SelectedPath;
                S.Save();
                LoadGame(S.GameDir);
                RefreshHostMods();
                RefreshLaunch();
            }
        }

        void SaveFields()
        {
            S.Nick = txtNick.Text.Trim();
            S.RoomName = txtRoom.Text.Trim();
            S.RoomSecret = txtSecret.Text;
            S.RelayPeers = txtPeers.Text.Trim();
            S.PackName = txtPackName.Text.Trim();
            StoreHostField();
            S.ConnMode = Mode;
            S.UseEasyTier = Mode == Settings.ModeEasyTier;
            S.WriteLauncherData = chkWriteLauncher.Checked;
            S.AutoConnect = chkAutoConnect.Checked;
            S.IsHost = rbHost.Checked;
            S.Save();
        }

        void UpdateRoleUi()
        {
            bool host = rbHost.Checked;
            hostPanel.Visible = host;
            memberPanel.Visible = !host;
            string mode = Mode;
            bool etMode = mode == Settings.ModeEasyTier, steamMode = mode == Settings.ModeSteam;
            cboHost.Enabled = !host && !etMode && !connected;
            hostFrame.Visible = lblHostAddr.Visible = !host && !etMode;
            btnRelays.Visible = etMode && !connected;
            btnRelays.Text = editRelays ? "收起中继" : "中继设置";
            relayFrame.Visible = lblRelay.Visible = etMode && editRelays && !connected;
            btnConnect.Visible = !connected;
            btnDisconnect.Visible = btnDetails.Visible = connected;
            if (!connected) { membersEmpty.Visible = true; lvMembers.Visible = false; }
            txtPeers.Enabled = etMode && !connected;
            rbHost.Enabled = rbMember.Enabled = !connected;
            cboMode.Enabled = !connected;
            btnConnect.Enabled = !connected;
            btnDisconnect.Enabled = connected;
            btnEtDownload.Visible = etMode && !connected && !et.Installed;
            btnCopySteamId.Visible = steamMode && host;
            lblHostAddr.Text = steamMode ? "房主 Steam ID" : "房主地址";
            if (etMode) lblHostHint.Text = "同一房间自动发现房主，无需填写地址。";
            else if (steamMode) lblHostHint.Text = host
                ? "把 Steam ID 发给朋友即可，房间名和密码可选。"
                : "点箭头从 Steam 好友里选房主，或粘贴房主的 Steam ID";
            else lblHostHint.Text = host ? "把你的 IP（VPN 里的或公网的）告诉朋友" : "例：10.0.0.5 或 1.2.3.4:47800（自己的 VPN 或公网 IP）";
            RefreshPackLabel();
            UpdateGameAddrHint();
        }

        // =====================================================================
        // 联机
        // =====================================================================
        void Connect()
        {
            SaveFields();
            if (connected) return;
            if (game == null) { MessageBox.Show(this, "先选好游戏目录。", AppInfo.Name); return; }
            if (S.Nick.Length == 0) { MessageBox.Show(this, "填一个昵称。", AppInfo.Name); return; }
            string mode = S.ConnMode;
            if (mode == Settings.ModeEasyTier && (S.RoomName.Length == 0 || S.RoomSecret.Length == 0))
            {
                MessageBox.Show(this, "填房间名和房间密码。大家填一样的就会进同一个房间。", AppInfo.Name);
                return;
            }
            if (!S.IsHost && mode == Settings.ModeManual && S.ManualHost.Length == 0)
            {
                MessageBox.Show(this, "要填房主地址。", AppInfo.Name);
                return;
            }
            ulong hostSteamId = 0;
            if (!S.IsHost && mode == Settings.ModeSteam)
            {
                hostSteamId = SteamP2PTransport.ParseId(S.SteamHost);
                if (hostSteamId == 0)
                {
                    MessageBox.Show(this, "填房主的 Steam ID：点下拉箭头从好友里选，或者让房主点「复制我的 Steam ID」发给你。", AppInfo.Name);
                    return;
                }
            }

            if (mode == Settings.ModeSteam)
            {
                try { steam = SteamP2PTransport.Start(game.BinDir); }
                catch (Exception ex)
                {
                    Log.Error("启动 Steam P2P 失败", ex);
                    MessageBox.Show(this, "启动 Steam P2P 失败：" + ex.Message, AppInfo.Name);
                    return;
                }
                if (!S.IsHost && hostSteamId == steam.MyId)
                {
                    MessageBox.Show(this, "这是你自己的 Steam ID。要填房主的。", AppInfo.Name);
                    StopSteam();
                    return;
                }
            }

            if (mode == Settings.ModeEasyTier)
            {
                if (!et.Installed)
                {
                    var r = MessageBox.Show(this, "还没有组网组件（EasyTier，开源免费，约 30 MB）。现在从 GitHub 官方发布页下载吗？\r\n\r\n下载不了的话，也可以手动把 easytier-core.exe 等文件放到助手目录下的 easytier 文件夹里。",
                        AppInfo.Name, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (r == DialogResult.Yes) DownloadEasyTier(() => Connect());
                    return;
                }
                if (!Elevation.IsAdmin())
                {
                    var r = MessageBox.Show(this, "内置组网要创建一块虚拟网卡，需要管理员权限。\r\n点「确定」后会以管理员身份重新打开助手并自动连接。",
                        AppInfo.Name, MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
                    if (r != DialogResult.OK) return;
                    // 新的（管理员）助手先等这个退出、放开端口，再自动连接
                    var args = Updater.RestartArgs(startArgs, Process.GetCurrentProcess().Id);
                    args.Add("--autoconnect");
                    if (Elevation.RelaunchElevated(NoInherit.ArgLine(args))) { Disconnect(); Close(); }
                    return;
                }
                try
                {
                    Firewall.EnsureProgramRule("卡拉迪亚联机助手-组网", et.CoreExe);
                    EnsureGameFirewall();
                    var peers = S.RelayPeers.Split(new[] { ' ', ',', '，', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    et.Start(S.RoomName, S.RoomSecret, S.IsHost, S.Nick, S.IpOctet, peers);
                }
                catch (Exception ex)
                {
                    Log.Error("启动组网失败", ex);
                    MessageBox.Show(this, "启动组网失败：" + ex.Message, AppInfo.Name);
                    return;
                }
            }

            if (mode == Settings.ModeManual && Elevation.IsAdmin())
            {
                try { EnsureGameFirewall(); } catch (Exception ex) { Log.Error("添加防火墙放行规则失败", ex); }
            }

            if (S.IsHost)
            {
                try
                {
                    server = new SyncServer
                    {
                        RoomKey = S.RoomKey(),
                        PendingDir = AppPaths.PendingDir,
                        GetPack = () => pack,
                        ResolveModDir = id => idx.Find(id)?.Dir,
                        GetHostInfo = MakeHostInfo,
                        GetAppFile = () => Application.ExecutablePath,
                        GetSelf = () => new MemberInfo
                        {
                            Nick = S.Nick, Ip = S.ConnMode == Settings.ModeSteam ? "Steam P2P" : et.MyIp ?? "本机", GameVersion = game.Version, IsHost = true,
                            PackHash = pack?.ContentHash(), PackRevision = pack?.Revision ?? 0, LatencyMs = 0, LastSeen = "—",
                        },
                    };
                    server.Submitted += s => UI(() =>
                    {
                        RefreshPending();
                        SetStatus($"{s.Nick} 提交了模组 {s.Name}，到「整合包」页确认");
                        banner.ShowBanner(BannerKind.Info, "submit", $"{s.Nick} 提交了模组「{s.Name}」{s.Version}，想加进整合包。到「整合包」页看一眼，点「接受并发布」大家就都有了。",
                            ("去看看", () => tabs.SelectedIndex = 1));
                        Notify("成员提交了模组", $"{s.Nick} 提交了「{s.Name}」，等你确认");
                    });
                    server.Start(S.Port, loopbackOnly: mode == Settings.ModeSteam); // Steam 模式只走隧道，不对外开端口
                    if (mode == Settings.ModeSteam)
                    {
                        var st = steam;
                        tunnel = P2PTunnel.StartHost(st, S.Port);
                        tunnel.NewPeer += id => Log.Info($"{st.FriendName(id)}（Steam ID {id}）通过 Steam P2P 连进来了");
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("启动同步服务失败", ex);
                    bool inUse = ex is System.Net.Sockets.SocketException se && se.SocketErrorCode == System.Net.Sockets.SocketError.AddressAlreadyInUse;
                    MessageBox.Show(this, inUse
                        ? $"开不了房：端口 {S.Port} 被别的程序占着。\r\n\r\n多半是还有一个助手没关干净。关掉所有助手窗口再打开助手试试；还不行就重启电脑。"
                        : $"启动同步服务失败（端口 {S.Port}）：{ex.Message}", AppInfo.Name);
                    server?.Stop();
                    server = null;
                    et.Stop();
                    StopSteam();
                    return;
                }
                if (!S.ConnectedOnce) { S.ConnectedOnce = true; S.Save(); }
                if (pack == null) SetStatus("房间已开好。还没发布整合包：到「整合包」页勾选模组后点「发布整合包」");
                else SetStatus("房间已开好，等朋友加入");
            }
            else
            {
                string host;
                if (mode == Settings.ModeSteam)
                {
                    tunnel = P2PTunnel.StartMember(steam, hostSteamId);
                    steamHostId = hostSteamId;
                    host = "127.0.0.1:" + tunnel.LocalPort;
                }
                else host = mode == Settings.ModeEasyTier ? EasyTier.HostIp + ":" + S.Port : S.ManualHost;
                client = new SyncClient(host, S.RoomKey());
                lastHostPackHash = null;
                SetStatus(mode == Settings.ModeSteam
                    ? $"正在通过 Steam 连接房主 {steam.FriendName(hostSteamId)}（{hostSteamId}）…"
                    : "正在连接房主 " + client.BaseUrl + " …");
            }

            connected = true;
            presenceTimer = new System.Windows.Forms.Timer { Interval = 4000 };
            presenceTimer.Tick += (s, e) => PresenceTick();
            presenceTimer.Start();
            PresenceTick();
            UpdateRoleUi();
        }

        HostInfo MakeHostInfo()
        {
            var st = coopLocal;
            bool keyed = !string.IsNullOrEmpty(S.RoomKey());   // 没有房间密钥时谁都能问，就不发 Coop 密码
            return new HostInfo
            {
                App = AppInfo.Name, AppVersion = AppInfo.Version, Nick = S.Nick, GameVersion = game?.Version, GameBuild = game?.BuildId,
                HasPack = pack != null, PackName = pack?.Name, PackRevision = pack?.Revision ?? 0, PackHash = pack?.ContentHash(),
                CoopOpen = st != null, CoopDirectOnly = st?.InProcess == true,
                CoopReady = st?.Ready == true && !(st.InProcess && S.ConnMode == Settings.ModeSteam),
                CoopSave = st?.Save, CoopVisibility = st?.Visibility,
                CoopHasPassword = !string.IsNullOrEmpty(st?.Password), CoopPassword = keyed ? st?.Password : null,
                AppSha256 = Updater.OwnSha256(),
            };
        }

        void Disconnect()
        {
            presenceTimer?.Stop();
            presenceTimer = null;
            server?.Stop();
            server = null;
            client = null;
            tunnel?.Dispose();
            tunnel = null;
            steamHostId = 0;
            StopSteam();
            et.Stop();
            if (connected) Log.Info("已断开");
            connected = false;
            lastHost = null;
            lastHostCoopReady = false;
            if (banner != null && banner.Tag2 == "coop") banner.HideBanner();
            if (!IsDisposed && IsHandleCreated)
            {
                lvMembers.Items.Clear();
                lblConn.Text = "未连接";
                lblConn.ForeColor = Theme.Text;
                UpdateRoleUi();
            }
        }

        void PresenceTick()
        {
            if (!connected) return;
            RefreshRoutes();
            if (S.IsHost)
            {
                if (server == null) return;
                ShowMembers(server.Members(), MakeHostInfo());
                bool etDown = S.ConnMode == Settings.ModeEasyTier && !et.Running;
                lblConn.Text = etDown ? "组网进程退出了，请断开后重连"
                    : S.ConnMode == Settings.ModeSteam ? $"房间已开 · Steam P2P · 我的 Steam ID {steam?.MyId}"
                    : $"房间已开 · 我的地址 {(et.MyIp ?? "本机 IP")}:{S.Port}";
                lblConn.ForeColor = etDown ? Theme.Danger : Theme.Success;
                return;
            }
            var c = client;
            if (c == null || Interlocked.Exchange(ref helloBusy, 1) == 1) return;
            var me = new MemberInfo
            {
                Nick = S.Nick, GameVersion = game?.Version, PackHash = pack?.ContentHash(), PackRevision = pack?.Revision ?? 0,
                AppVersion = AppInfo.Version, LatencyMs = lastLatency,
            };
            Task.Run(() =>
            {
                try
                {
                    var sw = Stopwatch.StartNew();
                    var resp = c.Hello(me);
                    lastLatency = (int)sw.ElapsedMilliseconds;
                    UI(() =>
                    {
                        if (!connected || client != c) return;
                        lastHost = resp.Host;
                        if (!S.ConnectedOnce) { S.ConnectedOnce = true; S.Save(); }
                        bool coopReady = resp.Host.CoopOpen && resp.Host.CoopReady;
                        if (coopReady && !lastHostCoopReady) OnHostCoopReady(resp.Host);
                        else if (!coopReady && lastHostCoopReady && banner.Tag2 == "coop") banner.HideBanner();
                        lastHostCoopReady = coopReady;
                        ShowCoopCard();
                        ShowMembers(resp.Members, resp.Host);
                        string route = RouteText(EasyTier.HostIp);
                        lblConn.Text = $"已连上房主 {resp.Host.Nick} · " + (route ?? $"延迟约 {lastLatency} ms") + SteamSuffix();
                        lblConn.ForeColor = route != null && route.StartsWith("走中继") ? Theme.Warning : Theme.Success;
                        OfferHostUpdate(resp.Host, false);
                        if (resp.Host.HasPack && resp.Host.PackHash != lastHostPackHash && !busy)
                        {
                            bool first = lastHostPackHash == null;
                            lastHostPackHash = resp.Host.PackHash;
                            Log.Info(first ? $"房主的整合包：「{resp.Host.PackName}」第 {resp.Host.PackRevision} 版" : $"房主更新了整合包（第 {resp.Host.PackRevision} 版）");
                            CheckPlan(false);
                        }
                        else if (!resp.Host.HasPack) SetStatus("已连上房主，房主还没发布整合包");
                    });
                }
                catch (Exception ex)
                {
                    UI(() =>
                    {
                        if (!connected || client != c) return;
                        lblConn.Text = "正在连房主…（" + ex.Message + "）" + SteamSuffix();
                        lblConn.ForeColor = Theme.Warning;
                    });
                }
                finally { Interlocked.Exchange(ref helloBusy, 0); }
            });
        }

        /// <summary>这个人和我之间的组网线路（直连 / 走中继）。</summary>
        string RouteKind(MemberInfo m)
        {
            string ip = m.IsHost ? EasyTier.HostIp : m.Ip;
            if (Mode != Settings.ModeEasyTier || ip == null || ip == et.MyIp || !etRoutes.TryGetValue(ip, out var r)) return null;
            return r.direct ? "直连" : "走中继";
        }

        string LatencyText(MemberInfo m)
        {
            string ip = m.IsHost ? EasyTier.HostIp : m.Ip;
            if (Mode == Settings.ModeEasyTier && ip != null && ip != et.MyIp && etRoutes.TryGetValue(ip, out var r) && r.lat >= 0) return r.lat + " ms";
            if (m.IsHost) return "—";
            return m.LatencyMs >= 0 ? m.LatencyMs + " ms" : "?";
        }

        void ShowMembers(List<MemberInfo> members, HostInfo host)
        {
            lvMembers.BeginUpdate();
            lvMembers.Items.Clear();
            foreach (var m in members ?? new List<MemberInfo>())
            {
                string ver = m.GameVersion ?? "?";
                if (host != null && !string.Equals(m.GameVersion, host.GameVersion, StringComparison.OrdinalIgnoreCase)) ver += " ⚠不一致";
                string packText;
                if (m.IsHost) packText = host != null && host.HasPack ? $"第 {host.PackRevision} 版" : "还没发布";
                else if (host == null || !host.HasPack) packText = "—";
                else if (m.PackHash == host.PackHash) packText = "✔ 已同步";
                else packText = m.PackRevision > 0 ? $"⚠ 第{m.PackRevision}版" : "⚠ 未同步";
                var it = new ListViewItem(new[]
                {
                    m.Nick, S.ConnMode == Settings.ModeSteam && (m.Ip == "127.0.0.1" || m.Ip == "::1") ? "Steam P2P" : (RouteKind(m) ?? (m.Ip == et.MyIp ? "本机" : "—")),
                    LatencyText(m), ver, packText, m.IsHost ? "房主" : "成员",
                });
                it.ToolTipText = m.Nick + "    " + m.Ip + "    " + ver + "    " + packText;
                if (ver.Contains("⚠") || packText.Contains("⚠")) it.ForeColor = Theme.Warning;
                lvMembers.Items.Add(it);
            }
            membersEmpty.Visible = lvMembers.Items.Count == 0;
            lvMembers.Visible = lvMembers.Items.Count != 0;
            lvMembers.EndUpdate();
            FitListBackgrounds();
        }

        void ShowPeers()
        {
            if (S.ConnMode == Settings.ModeSteam) { ShowSteamDetails(); return; }
            if (S.ConnMode == Settings.ModeManual) { MessageBox.Show(this, "「自己填地址」模式下，连接由你们自己的 VPN 负责，这里没有详情。", AppInfo.Name); return; }
            if (!et.Running) { MessageBox.Show(this, "内置组网没在运行。先点「连接」。", AppInfo.Name); return; }
            Task.Run(() =>
            {
                string t = et.PeersText() ?? "（没有 easytier-cli.exe，看不了详情）";
                var rows = EasyTier.ParseTable(t);
                var summary = string.Join("\r\n", rows.Select(r =>
                {
                    r.TryGetValue("ipv4", out var ip); r.TryGetValue("hostname", out var hn);
                    r.TryGetValue("cost", out var cost); r.TryGetValue("lat_ms", out var lat); r.TryGetValue("tunnel_proto", out var proto);
                    string how = cost == null ? "" : cost.Equals("Local", StringComparison.OrdinalIgnoreCase) ? "（本机）"
                        : cost.IndexOf("p2p", StringComparison.OrdinalIgnoreCase) >= 0 || cost == "1" ? "直连" : "走中继";
                    if (hn != null && hn.StartsWith("PublicServer", StringComparison.OrdinalIgnoreCase)) hn = "中继服务器 " + hn.Substring(12).TrimStart('_');
                    return $"{hn} {ip}  延迟 {lat} ms  {how} {proto}".Replace("  延迟 - ms", "");
                }));
                Log.Info("组网节点：\r\n" + t);
                UI(() => MessageBox.Show(this, (summary.Length > 0 ? summary : t), "组网详情（完整信息在日志页）"));
            });
        }

        // =====================================================================
        // Steam P2P
        // =====================================================================
        string Mode => cboMode.SelectedIndex == 1 ? Settings.ModeSteam : cboMode.SelectedIndex == 2 ? Settings.ModeManual : Settings.ModeEasyTier;

        void StoreHostField()
        {
            if (hostFieldMode == Settings.ModeSteam) S.SteamHost = cboHost.Text.Trim();
            else if (hostFieldMode == Settings.ModeManual) S.ManualHost = cboHost.Text.Trim();
        }

        /// <summary>「房主地址」一栏在 Steam 模式和手填模式下各存各的。</summary>
        void SwapHostField()
        {
            StoreHostField();
            hostFieldMode = Mode;
            cboHost.Items.Clear();
            cboHost.Text = hostFieldMode == Settings.ModeSteam ? S.SteamHost : hostFieldMode == Settings.ModeManual ? S.ManualHost : "";
        }

        void FillSteamFriends()
        {
            if (Mode != Settings.ModeSteam || game == null || connected) return;
            try
            {
                if (steam == null) steam = SteamP2PTransport.Start(game.BinDir);
            }
            catch (Exception ex)
            {
                SetStatus(ex.Message);
                Log.Warn("读取 Steam 好友失败：" + ex.Message);
                return;
            }
            string text = cboHost.Text;
            var friends = steam.Friends();
            cboHost.BeginUpdate();
            cboHost.Items.Clear();
            foreach (var f in friends) cboHost.Items.Add($"{f.Value} ({f.Key})");
            cboHost.EndUpdate();
            cboHost.Text = text;
            SetStatus($"Steam 好友 {friends.Count} 个（在线的排在前面）");
        }

        void StopSteam()
        {
            if (steam == null) return;
            tunnel?.Dispose();
            tunnel = null;
            SteamP2PTransport.Stop();
            steam = null;
        }

        string SteamSuffix()
        {
            if (steam == null || steamHostId == 0) return "";
            try { return " · " + steam.SessionText(steamHostId); } catch { return ""; }
        }

        void CopySteamId()
        {
            if (game == null) return;
            try
            {
                if (steam == null) steam = SteamP2PTransport.Start(game.BinDir);
                Clipboard.SetText(steam.MyId.ToString());
                SetStatus($"已复制你的 Steam ID {steam.MyId}，发给朋友，让他们填到「房主 Steam ID」里");
            }
            catch (Exception ex) { MessageBox.Show(this, "拿不到 Steam ID：" + ex.Message, AppInfo.Name); }
        }

        void ShowSteamDetails()
        {
            if (steam == null) { MessageBox.Show(this, "Steam P2P 没在运行。先点「连接」。", AppInfo.Name); return; }
            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"我：{steam.MyName}（Steam ID {steam.MyId}）");
            sb.AppendLine("以 Spacewar（AppID 480，Steam 官方的公共测试程序）的身份使用 Steam 网络，所以 Steam 好友会看到你「正在玩 Spacewar」。");
            sb.AppendLine();
            var t = tunnel;
            if (S.IsHost)
            {
                var peers = t?.Peers.Keys.ToList() ?? new List<ulong>();
                if (peers.Count == 0) sb.AppendLine("还没有人通过 Steam 连进来。");
                foreach (var id in peers) sb.AppendLine($"{steam.FriendName(id)}（{id}）：{steam.SessionText(id)}");
            }
            else if (steamHostId != 0)
                sb.AppendLine($"房主 {steam.FriendName(steamHostId)}（{steamHostId}）：{steam.SessionText(steamHostId)}");
            if (t != null) sb.AppendLine().AppendLine($"本次收到 {Fmt.Size(Interlocked.Read(ref t.BytesIn))}，发出 {Fmt.Size(Interlocked.Read(ref t.BytesOut))}");
            Log.Info("Steam P2P 详情：\r\n" + sb);
            MessageBox.Show(this, sb.ToString(), "连接详情");
        }

        // =====================================================================
        // Bannerlord Coop
        // =====================================================================
        // =====================================================================
        // Coop 房间：房主开没开服务器、成员怎么进
        // =====================================================================
        void EnsureGameFirewall()
        {
            Firewall.EnsureProgramRule("卡拉迪亚联机助手", Process.GetCurrentProcess().MainModule.FileName);
            Firewall.EnsureProgramRule("卡拉迪亚联机助手-骑砍2", Path.Combine(game.BinDir, "Bannerlord.exe"));   // Coop 服务器也是它（UDP 4200）
            foreach (var cm in CoopSupport.Copies(idx))
                foreach (var exe in Directory.EnumerateFiles(cm.Dir, "*.exe", SearchOption.AllDirectories))
                    Firewall.EnsureProgramRule("卡拉迪亚联机助手-Coop-" + Path.GetFileNameWithoutExtension(exe), exe);
        }

        void StartCoopProbe()
        {
            coopTimer?.Stop();
            coopTimer = new System.Windows.Forms.Timer { Interval = 3000 };
            coopTimer.Tick += (s, e) => ProbeCoop();
            coopTimer.Start();
            ProbeCoop();
        }

        /// <summary>房主：看看本机的 Coop 服务器开没开（后台线程里查，几秒一次）。</summary>
        void ProbeCoop()
        {
            if (game == null || !rbHost.Checked)
            {
                if (coopLocal != null) { coopLocal = null; ShowCoopCard(); }
                return;
            }
            if (CoopProbePaused || Interlocked.Exchange(ref coopProbeBusy, 1) == 1) return;
            var g = game;
            Task.Run(() =>
            {
                CoopServerState st = null;
                try { st = CoopServerProbe.Find(g); }
                catch { }
                finally { Interlocked.Exchange(ref coopProbeBusy, 0); }
                UI(() => {
                    if (!ReferenceEquals(g, game) || !rbHost.Checked || CoopProbePaused) return;
                    ApplyCoopLocal(st);
                    MaybeScanSaves();
                });
            });
        }

        internal void ApplyCoopLocal(CoopServerState st)
        {
            var old = coopLocal;
            coopLocal = st;
            bool changed = (old == null) != (st == null)
                || old != null && (old.Ready != st.Ready || old.Save != st.Save || old.Password != st.Password || old.Visibility != st.Visibility
                    || old.Pid != st.Pid || old.CanReopen != st.CanReopen || old.HasClientOrLauncher != st.HasClientOrLauncher);
            if (!changed) return;
            if (st != null && st.Ready && (old == null || !old.Ready))
                Log.Info(st.InProcess ? "原游戏窗口正在开服，未启用 Steam 大厅，可单独重开客户端。" :
                    $"你的 Coop 服务器开好了（存档 {st.Save}，UDP {CoopSupport.DirectPort}）" + (connected ? "，房间里的成员会收到提醒" : ""));
            else if (st == null && old != null) Log.Info("你的 Coop 服务器关了");
            if (old == null && st != null) OnCoopServerStarted(st);
            else if (old != null && st == null) OnCoopServerStopped();
            ShowCoopCard();
        }

        void OnHostCoopReady(HostInfo h)
        {
            Log.Info(h.CoopDirectOnly ? "房主正在直连模式开服" : $"房主的 Coop 服务器开好了（存档 {h.CoopSave}）");
            string addr = CoopDirectAddress();
            string how = Mode == Settings.ModeSteam ? "进游戏 →「Join Co-op Sandbox」→「Steam Lobbies」找房主的房间"
                : addr != null ? $"进游戏 →「Join Co-op Sandbox」→「Direct」填 {addr}" : "进游戏 →「Join Co-op Sandbox」";
            if (!banner.Visible || banner.Tag2 != "pack")   // 要先同步模组的提醒更要紧，不盖掉它
                banner.ShowBanner(BannerKind.Success, "coop", $"{h.Nick} 的 Coop 服务器开好了：{how}" + (h.CoopHasPassword ? "，密码在「联机」页可以一键复制。" : "。"),
                    ("启动骑砍2", () => { tabs.SelectedIndex = 2; Launch(); }), ("看怎么进", () => tabs.SelectedIndex = 0));
            Notify("房主开好 Coop 服务器了", how);
        }

        /// <summary>游戏里「Direct」要填的地址；没有就返回 null。</summary>
        string CoopDirectAddress()
        {
            string mode = Mode;
            if (mode == Settings.ModeEasyTier) return EasyTier.HostIp;
            if (mode != Settings.ModeManual || rbHost.Checked) return null;
            string a = (cboHost.Text ?? "").Trim();
            if (a.Length == 0) a = (S.ManualHost ?? "").Trim();
            if (a.Length == 0) return null;
            int c = a.LastIndexOf(':');
            if (c > 0 && a.IndexOf(':') == c) a = a.Substring(0, c);   // 去掉端口（IPv6 不动）
            return a;
        }

        static bool VisibleInLobby(string v) => v != null && (v.Equals("public", StringComparison.OrdinalIgnoreCase) || v.StartsWith("friend", StringComparison.OrdinalIgnoreCase));

        static string CoopDetail(string save, string vis, bool hasPwd) =>
            string.Join(" · ", new[] { string.IsNullOrEmpty(save) ? null : "存档 " + save, CoopServerState.VisibilityName(vis), hasPwd ? "有密码" : "没设密码" }
                .Where(x => !string.IsNullOrEmpty(x)));

        string JoinSteps(string mode, string addr, HostInfo h, string pwd)
        {
            string pw = !string.IsNullOrEmpty(pwd) ? " → 密码点下面「复制 Coop 密码」粘贴进去"
                : h != null && h.CoopHasPassword ? " → 输入房主告诉你的密码" : "";
            if (mode == Settings.ModeSteam)
            {
                if (h != null && h.CoopOpen && !VisibleInLobby(h.CoopVisibility))
                    return "房主的房间设成了不公开，Steam 大厅里看不到：让房主在 Steam 好友列表里邀请你，或者大家改用「内置组网」直连。";
                return $"进游戏 → 主菜单「Join Co-op Sandbox」→「Steam Lobbies」→ 找 {h?.Nick ?? "房主"} 的房间{pw}。第一次进会先建自己的角色。";
            }
            if (addr == null) return $"进游戏 → 主菜单「Join Co-op Sandbox」→「Direct」→ 填房主的 IP{pw}。房主那边要放行 / 映射 UDP {CoopSupport.DirectPort}。";
            return $"主菜单选「Join Co-op Sandbox」→「Direct」，填入 {addr}{pw}。";
        }

        void ShowCoopCard()
        {
            if (lblCoopState == null || cboMode == null || rbHost == null) return;
            string mode = Mode;
            bool host = rbHost.Checked;
            string addr = CoopDirectAddress();
            string state, detail = "", steps, pwd = null;
            Color color;
            if (host)
            {
                var st = coopLocal;
                if (st == null)
                {
                    state = "○  你还没开 Coop 服务器"; color = Theme.TextMuted;
                    steps = "启动游戏后选「Host Co-op Sandbox」，选择沙盒存档，设置密码并开服。"
                        + "只剩服务器窗口时，可点「重开并重连」。";
                }
                else if (st.InProcess)
                {
                    state = "●  原窗口正在开服 · 仅限直连";
                    color = Theme.Warning;
                    detail = "本机 " + ClientRejoin.Endpoint + " · 未启用 Steam 大厅";
                    steps = "保留这个窗口，客户端或启动器已打开。朋友需通过可达的房主地址直连。";
                }
                else
                {
                    state = st.Ready ? "●  你的 Coop 服务器开好了" : "●  服务器正在加载存档…";
                    color = st.Ready ? Theme.Success : Theme.Warning;
                    detail = CoopDetail(st.Save, st.Visibility, !string.IsNullOrEmpty(st.Password)) + $" · UDP {CoopSupport.DirectPort}";
                    pwd = st.Password;
                    if (!connected) steps = "点上面的「连接」把房间开起来，成员的助手才能看到你的服务器。";
                    else if (mode == Settings.ModeSteam) steps = "成员进游戏 →「Join Co-op Sandbox」→「Steam Lobbies」找你的房间。";
                    else steps = $"成员进游戏 →「Join Co-op Sandbox」→「Direct」填 {addr ?? "你的 IP"}。";
                    if (connected)
                        steps += string.IsNullOrEmpty(S.RoomKey()) ? "（没设房间密码，助手不会替你发 Coop 密码，自己告诉他们）" : "房间里的成员能在助手里一键复制密码。";
                    if (mode == Settings.ModeManual) steps += $" 你这边要放行 / 映射 UDP {CoopSupport.DirectPort}。";
                }
            }
            else
            {
                var h = lastHost;
                if (!connected || h == null)
                {
                    state = connected ? "○  正在连房主…" : "○  还没连上房主"; color = Theme.TextMuted;
                    steps = "先在上面点「连接」进房间。连上后这里会显示房主有没有开 Coop 服务器" + (mode == Settings.ModeSteam ? "" : "、直连地址") + "和密码。";
                }
                else if (CoopSupport.CompareVersion(h.AppVersion, "0.4.0") < 0)
                {
                    state = $"○  房主的助手是旧版（v{h.AppVersion}），看不到房主开没开服务器"; color = Theme.TextMuted;
                    steps = JoinSteps(mode, addr, h, null);
                }
                else if (h.CoopDirectOnly)
                {
                    state = "●  房主正在开服 · 仅限直连";
                    color = Theme.Warning;
                    detail = "未启用 Steam 大厅";
                    steps = "请用「加入联机沙盒 → 直接连接」填写" + (addr ?? "可达的房主地址") +
                        "，密码向房主确认。要用 Steam 大厅，请等房主重新开服。";
                }
                else if (!h.CoopOpen)
                {
                    state = "○  房主还没开 Coop 服务器"; color = Theme.TextMuted;
                    steps = "等房主在游戏里「Host Co-op Sandbox」开房，开好后这里会变绿，助手也会提醒你。可以先点「启动骑砍2」进到主菜单等着。";
                }
                else
                {
                    state = h.CoopReady ? "●  房主的 Coop 服务器开好了，可以进了" : "●  房主正在开服务器（加载存档）…";
                    color = h.CoopReady ? Theme.Success : Theme.Warning;
                    detail = CoopDetail(h.CoopSave, h.CoopVisibility, h.CoopHasPassword);
                    pwd = h.CoopPassword;
                    steps = JoinSteps(mode, addr, h, pwd);
                }
            }
            if (game != null && CoopSupport.Copies(idx).Count == 0)
                steps = "点左侧「下载完整包」，或在右上角导入已有的 .calpack 文件。";
            if (host && coopLocal?.Ready == true && (CanReopen || rejoining))
            {
                bool manual = ClientRejoin.Mode(coopLocal, idx) == JoinMode.Manual;
                state = rejoining ? "●  正在重开客户端" : "●  服务器在线，客户端已退出";
                steps = manual
                    ? "当前中文补丁需手动加入。重开后选「加入联机沙盒 → 直接连接」，填 " + ClientRejoin.Endpoint + " 和 Coop 密码。"
                    : "按服务器的模组顺序重开客户端，进入主菜单后自动连回本局。队友无需退出。";
                if (coopLocal.InProcess)
                {
                    state = rejoining ? "●  正在重开客户端" : "●  原窗口正在开服 · 仅限直连";
                    if (!manual) steps = "点「重开并重连」确认本局密码，无密码时留空。朋友需用可达的房主地址直连。";
                }
            }
            RefreshLaunchButtons();
            lblCoopState.Text = state;
            lblCoopState.ForeColor = color;
            lblCoopDetail.Text = detail;
            lblCoopDetail.Visible = detail.Length > 0;
            lblGameAddr.Text = steps;
            btnCopyCoopAddr.Visible = addr != null;
            btnCopyCoopAddr.Text = addr != null ? "复制直连地址 " + addr : "复制直连地址";
            btnCopyCoopPwd.Visible = !string.IsNullOrEmpty(pwd);
            btnBackups.Visible = host;
            btnCoopSettings.Visible = host;
            coopPasswordShown = pwd;
        }

        void CopyCoopAddress()
        {
            string a = CoopDirectAddress();
            if (a == null) return;
            try { Clipboard.SetText(a); SetStatus("已复制直连地址 " + a + "：游戏里「Direct」粘贴进去"); } catch { }
        }

        void CopyCoopPassword()
        {
            if (string.IsNullOrEmpty(coopPasswordShown)) return;
            try { Clipboard.SetText(coopPasswordShown); SetStatus("已复制 Coop 密码"); } catch { }
        }

        // =====================================================================
        // 提醒：成员同步、房主装了新模组、托盘通知
        // =====================================================================
        void OnRoleChanged()
        {
            if (game == null) return;
            if (rbHost.Checked) { CheckNewMods(); ProbeCoop(); }
            else
            {
                if (banner.Tag2 == "newmods" || banner.Tag2 == "submit" || banner.Tag2 == "published") banner.HideBanner();
                ProbeCoop();
            }
        }

        void TryAutoConnect()
        {
            if (connected || game == null) return;
            if (Mode == Settings.ModeEasyTier && (!et.Installed || !Elevation.IsAdmin()))
            {
                SetStatus("点「连接」进上次的房间（内置组网要管理员权限，没法自动连）");
                return;
            }
            Log.Info("自动连接上次的房间（不想自动连，就去掉「联机」页的勾）");
            Connect();
        }

        /// <summary>成员：房主的整合包和自己的不一样时，在顶上说清楚改了啥，给个一键同步。</summary>
        internal void AnnouncePlan(SyncPlan plan, Modpack before, bool notify)
        {
            var diff = PackDiff.Compare(before, plan.Pack);
            string what = before == null ? "" : diff.Describe(6);
            string msg = before == null
                ? $"房主的整合包「{plan.Pack.Name}」第 {plan.Pack.Revision} 版，你这边还没同步"
                : $"房主更新了整合包（第 {plan.Pack.Revision} 版）" + (what.Length > 0 ? "：" + what : "");
            var parts = new List<string>();
            if (plan.NeedCount > 0) parts.Add($"要下载 {plan.NeedCount} 个模组，共 {Fmt.Size(plan.TotalBytes)}");
            if (plan.SelfNeeded.Count > 0) parts.Add($"{plan.SelfNeeded.Count} 个要自己装（{string.Join("、", plan.SelfNeeded.Select(x => x.Mod.Name))}）");
            msg += "。" + (parts.Count > 0 ? string.Join("；", parts) + "。" : "");
            if (game != null && GameLauncher.IsRunning(game)) msg += "先退出游戏再同步。";
            var buttons = new List<(string, Action)>();
            if (plan.NeedCount > 0) buttons.Add(("一键同步", SyncNow));
            buttons.Add(("看看改了啥", () => tabs.SelectedIndex = 1));
            banner.ShowBanner(BannerKind.Info, "pack", msg, buttons.ToArray());
            if (notify) Notify(before == null ? "要和房主同步模组" : "房主加了 / 改了模组", what.Length > 0 ? what + "。点这里打开助手同步。" : msg);
        }

        string ModulesSig()
        {
            try
            {
                var dirs = new List<string>();
                if (Directory.Exists(game.ModulesDir)) dirs.AddRange(Directory.GetDirectories(game.ModulesDir));
                if (game.WorkshopDir != null && Directory.Exists(game.WorkshopDir)) dirs.AddRange(Directory.GetDirectories(game.WorkshopDir));
                return string.Join("|", dirs.Select(d => Path.GetFileName(d) + ":" + Directory.GetLastWriteTimeUtc(d).Ticks).OrderBy(x => x, StringComparer.Ordinal));
            }
            catch { return ""; }
        }

        /// <summary>切回助手窗口时看看模组文件夹变没变（比如刚装了新模组）。</summary>
        void OnActivatedCheckMods()
        {
            if (game == null || busy || modulesSig == null) return;
            string sig = ModulesSig();
            if (sig == modulesSig) return;
            modulesSig = sig;
            Rescan();
            RefreshHostMods();
            RefreshLaunch();
            CheckNewMods();
        }

        /// <summary>房主：发现新装的第三方模组，问要不要加进整合包。</summary>
        internal void CheckNewMods()
        {
            if (game == null || rbHost == null || !rbHost.Checked) return;
            var third = idx.All.Where(m => !m.Official).Select(m => m.Id).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (S.KnownMods == null) { S.KnownMods = third; S.Save(); return; }   // 第一次：已经装着的都不算新的
            var fresh = idx.All.Where(m => !m.Official && !S.KnownMods.Contains(m.Id, StringComparer.OrdinalIgnoreCase) && !hostOrder.Any(x => ModuleIndex.Eq(x, m.Id)))
                .GroupBy(m => m.Id, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
            if (fresh.Count == 0) { if (banner.Tag2 == "newmods") banner.HideBanner(); return; }
            string names = string.Join("、", fresh.Take(3).Select(m => m.Name)) + (fresh.Count > 3 ? $" 等 {fresh.Count} 个" : "");
            banner.ShowBanner(BannerKind.Info, "newmods", $"发现新装的模组：{names}。",
                ("加进整合包并发布", () => AddModsAndPublish(fresh.Select(m => m.Id).ToList())),
                ("这次不加", () => { MarkKnown(fresh.Select(m => m.Id)); banner.HideBanner(); }));
        }

        void MarkKnown(IEnumerable<string> ids)
        {
            if (S.KnownMods == null) S.KnownMods = new List<string>();
            foreach (var id in ids)
                if (!S.KnownMods.Contains(id, StringComparer.OrdinalIgnoreCase)) S.KnownMods.Add(id);
            S.Save();
        }

        void AddModsAndPublish(List<string> ids)
        {
            banner.HideBanner();
            MarkKnown(ids);
            SyncHostOrderFromList();
            foreach (var id in ids) if (!hostOrder.Any(x => ModuleIndex.Eq(x, id))) hostOrder.Add(id);
            hostOrder = LoadOrder.Sort(hostOrder, idx, hostOrder, new List<string>());
            RefreshHostMods();
            tabs.SelectedIndex = 1;
            Publish();
        }

        /// <summary>窗口不在前台时：任务栏闪一下，右下角弹个通知。</summary>
        void Notify(string title, string text)
        {
            if (IsDisposed || QuietNotifications) return;
            if (ContainsFocus && WindowState != FormWindowState.Minimized) return;
            Theme.Flash(this);
            try
            {
                if (tray == null)
                {
                    tray = new NotifyIcon { Icon = Icon ?? Theme.AppIcon, Text = AppInfo.Name, Visible = true };
                    tray.BalloonTipClicked += (s, e) => BringUp();
                    tray.MouseClick += (s, e) => BringUp();
                }
                tray.ShowBalloonTip(10000, title, text.Length > 200 ? text.Substring(0, 200) + "…" : text, ToolTipIcon.Info);
            }
            catch (Exception ex) { Log.Info("弹通知失败：" + ex.Message); }
        }

        void BringUp()
        {
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Show();
            Activate();
        }

        // =====================================================================
        // 助手自己的更新
        // =====================================================================
        void StartUpdateChecks()
        {
            updateTimer = new System.Windows.Forms.Timer { Interval = 8000 };   // 打开 8 秒后查一次，之后每 6 小时
            updateTimer.Tick += (s, e) =>
            {
                updateTimer.Interval = 6 * 3600 * 1000;
                if (S.AutoCheckUpdate) CheckForUpdate(false);
            };
            updateTimer.Start();
        }

        void OnUpdateButton()
        {
            var h = hostNewer;
            if (h != null && client != null && Updater.IsNewer(h.AppVersion)) { OfferHostUpdate(h, true); return; }
            if (latestRelease != null && Updater.IsNewer(latestRelease.Tag)) { ShowUpdateBanner(latestRelease, true); return; }
            CheckForUpdate(true);
        }

        void CheckForUpdate(bool manual)
        {
            if (Interlocked.Exchange(ref updateCheckBusy, 1) == 1) return;
            if (manual) SetStatus("正在检查助手有没有新版本…");
            Task.Run(() =>
            {
                AppRelease r = null;
                Exception err = null;
                try { r = Updater.QueryLatest(); }
                catch (Exception ex) { err = ex; }
                finally { Interlocked.Exchange(ref updateCheckBusy, 0); }
                UI(() =>
                {
                    if (err != null)
                    {
                        Log.Info("检查更新失败：" + err.Message);
                        if (manual)
                        {
                            SetStatus("检查更新失败");
                            MessageBox.Show(this, "连不上 GitHub，查不了新版本：" + err.Message
                                + "\r\n\r\n国内打不开 GitHub 也没关系：房主的助手比你新时，会提示你直接从房主那里更新。", AppInfo.Name);
                        }
                        return;
                    }
                    if (!Updater.IsNewer(r.Tag))
                    {
                        if (manual) { SetStatus($"已经是最新版 v{AppInfo.Version}"); MessageBox.Show(this, $"已经是最新版 v{AppInfo.Version}。", AppInfo.Name); }
                        return;
                    }
                    latestRelease = r;
                    MarkUpdateButton(r.Tag);
                    Log.Info($"助手有新版本 {r.Tag}（你的是 v{AppInfo.Version}）");
                    if (manual || !string.Equals(S.SkipVersion, r.Tag, StringComparison.OrdinalIgnoreCase)) ShowUpdateBanner(r, manual);
                });
            });
        }

        void MarkUpdateButton(string tag)
        {
            btnUpdate.Text = "更新到 " + (tag.StartsWith("v") ? tag : "v" + tag);
            if (btnUpdate is UiButton ub) ub.Glyph = "\uE898";
            btnUpdate.Font = Theme.Bold;
        }

        /// <summary>同步模组、Coop 开服这些提醒更要紧，正显示着就不盖掉（顶上的按钮会一直显示「更新到 vX」）。</summary>
        bool BannerFree(bool force) => force || !banner.Visible || banner.Tag2 == "update" || banner.Tag2 == "synced" || banner.Tag2 == "published" || banner.Tag2 == "updated";

        internal void ShowUpdateBanner(AppRelease r, bool force)
        {
            if (!BannerFree(force)) return;
            string hl = Updater.Highlights(r.Notes);
            banner.ShowBanner(BannerKind.Info, "update", $"助手有新版本 {r.Tag}（你的是 v{AppInfo.Version}）" + (hl.Length > 0 ? "，新加了：" + hl : "")
                + "。只换助手本身，设置、整合包、模组都不动。",
                ("更新并重启", () => UpdateFromGitHub(r)),
                ("看看更新了啥", () => OpenUrl(r.PageUrl ?? Updater.ReleasesPage, Updater.ReleasesPage)),
                ("跳过这个版本", () => { S.SkipVersion = r.Tag; S.Save(); banner.HideBanner(); }));
        }

        /// <summary>成员：房主的助手比自己新，就提示直接从房主那里更新（不用上 GitHub）。</summary>
        internal void OfferHostUpdate(HostInfo h, bool force)
        {
            if (!Updater.IsNewer(h.AppVersion) || string.IsNullOrEmpty(h.AppSha256)) return;
            hostNewer = h;
            MarkUpdateButton(h.AppVersion);
            if (!force && (hostUpdateOffered == h.AppVersion || string.Equals(S.SkipVersion, "v" + h.AppVersion, StringComparison.OrdinalIgnoreCase))) return;
            hostUpdateOffered = h.AppVersion;
            if (!BannerFree(force)) return;
            Log.Info($"房主的助手是 v{h.AppVersion}，比你的 v{AppInfo.Version} 新");
            banner.ShowBanner(BannerKind.Info, "update", $"房主的助手是 v{h.AppVersion}，你的是 v{AppInfo.Version}。可以直接从房主那里更新（不用上 GitHub），设置、整合包都保留。",
                ("从房主那里更新", () => UpdateFromHost(h)),
                ("跳过这个版本", () => { S.SkipVersion = "v" + h.AppVersion; S.Save(); banner.HideBanner(); }));
        }

        bool ConfirmUpdate(string tag)
        {
            if (busy) { MessageBox.Show(this, "还有操作在进行，等它做完再更新。", AppInfo.Name); return false; }
            string msg = $"更新到 {tag}？\r\n\r\n助手会下载新版本并自动重启" + (connected ? "，重启后自动连回房间" : "")
                + "。设置、整合包、模组都不受影响；游戏开着也没关系。";
            return MessageBox.Show(this, msg, AppInfo.Name, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK;
        }

        void UpdateFromGitHub(AppRelease r)
        {
            if (!ConfirmUpdate(r.Tag)) return;
            string staged = null;
            RunBusy("下载新版助手", () => staged = Updater.StageFromGitHub(r, S.GithubMirror, SetStatus, SetProgress), () => FinishUpdate(staged, r.Tag));
        }

        void UpdateFromHost(HostInfo h)
        {
            var c = client;
            if (c == null) { MessageBox.Show(this, "先连上房主。", AppInfo.Name); return; }
            if (!ConfirmUpdate("v" + h.AppVersion)) return;
            string staged = null;
            RunBusy("从房主那里下载新版助手", () =>
            {
                string tmp = Path.Combine(AppPaths.DataDir, "app-from-host.tmp");
                try
                {
                    c.DownloadApp(tmp, SetProgress);
                    staged = Updater.StageExe(tmp, h.AppSha256, h.AppVersion);
                }
                finally { try { File.Delete(tmp); } catch { } }
            }, () => FinishUpdate(staged, "v" + h.AppVersion));
        }

        void FinishUpdate(string staged, string tag)
        {
            if (staged == null) return;
            try
            {
                SaveFields();
                var args = Updater.RestartArgs(startArgs, Process.GetCurrentProcess().Id);
                if (connected) args.Add("--autoconnect");
                Updater.ApplyAndRestart(staged, args);
                Log.Info($"已换成 {tag}，正在重启助手");
                Close();
            }
            catch (Exception ex)
            {
                Log.Error("更新失败", ex);
                MessageBox.Show(this, "更新失败：" + ex.Message + "\r\n\r\n可以到 GitHub 手动下载：" + Updater.ReleasesPage, AppInfo.Name);
            }
        }

        // =====================================================================
        // 组网线路：每个人是直连还是走中继、延迟多少
        // =====================================================================
        void RefreshRoutes()
        {
            if (Mode != Settings.ModeEasyTier || !et.Running) { if (etRoutes.Count > 0) etRoutes = new Dictionary<string, (bool, int)>(); return; }
            if ((DateTime.UtcNow - lastRouteCheck).TotalSeconds < 15 || Interlocked.Exchange(ref routeBusy, 1) == 1) return;
            lastRouteCheck = DateTime.UtcNow;
            Task.Run(() =>
            {
                Dictionary<string, (bool, int)> map = null;
                try { map = ParseRoutes(et.PeersText()); }
                catch { }
                finally { Interlocked.Exchange(ref routeBusy, 0); }
                if (map != null) UI(() => etRoutes = map);
            });
        }

        /// <summary>从 easytier-cli 的节点表里读出：虚拟 IP → (是否直连, 延迟 ms)。</summary>
        internal static Dictionary<string, (bool direct, int lat)> ParseRoutes(string peersText)
        {
            var map = new Dictionary<string, (bool, int)>();
            if (string.IsNullOrEmpty(peersText)) return map;
            foreach (var r in EasyTier.ParseTable(peersText))
            {
                r.TryGetValue("ipv4", out var ip); r.TryGetValue("cost", out var cost); r.TryGetValue("lat_ms", out var lat);
                if (string.IsNullOrEmpty(ip) || string.IsNullOrEmpty(cost) || cost.Equals("Local", StringComparison.OrdinalIgnoreCase)) continue;
                ip = ip.Split('/')[0].Trim();
                bool direct = cost.IndexOf("p2p", StringComparison.OrdinalIgnoreCase) >= 0 || cost == "1";
                int ms = double.TryParse(lat, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? (int)Math.Round(d) : -1;
                map[ip] = (direct, ms);
            }
            return map;
        }

        /// <summary>「直连 · 85 ms」这样的文字；不是内置组网或者还不知道就返回 null。</summary>
        string RouteText(string ip)
        {
            if (ip == null || Mode != Settings.ModeEasyTier || !etRoutes.TryGetValue(ip, out var r)) return null;
            return (r.direct ? "直连" : "走中继") + (r.lat >= 0 ? $" · {r.lat} ms" : "");
        }


        // =====================================================================
        // Coop 存档自动备份（房主）
        // =====================================================================
        void OnCoopServerStarted(CoopServerState st)
        {
            coopSessionStartUtc = DateTime.UtcNow.AddSeconds(-5);
            try { using (var p = Process.GetProcessById(st.Pid)) coopSessionStartUtc = p.StartTime.ToUniversalTime(); } catch { }
            lastSaveScan = DateTime.UtcNow;
            if (!S.AutoBackupSaves || string.IsNullOrEmpty(st.Save)) return;
            string save = st.Save;
            // 助手是在服务器开了一阵之后才打开的：这时的存档已经不是「玩之前的样子」了
            bool fresh = (DateTime.UtcNow - coopSessionStartUtc).TotalMinutes < 3;
            RunBackup(b => { var p = b.Backup(save, fresh ? "start" : "game"); return p == null ? 0 : 1; }, $"已备份存档 {save}");
        }

        void OnCoopServerStopped()
        {
            if (!S.AutoBackupSaves || coopSessionStartUtc == default(DateTime)) return;
            var since = coopSessionStartUtc;
            Task.Delay(6000).ContinueWith(_ => RunBackup(b => b.BackupChangedSince(since, "stop", 3).Count, "关服后备份了 {0} 个存档"));
        }

        /// <summary>服务器开着时，每 30 秒看看有没有新存档（游戏里存档、Coop 自动存档）。</summary>
        void MaybeScanSaves()
        {
            if (coopLocal == null || !S.AutoBackupSaves || coopSessionStartUtc == default(DateTime)) return;
            if ((DateTime.UtcNow - lastSaveScan).TotalSeconds < 30) return;
            lastSaveScan = DateTime.UtcNow;
            var since = coopSessionStartUtc;
            RunBackup(b => b.BackupChangedSince(since, "game").Count, "备份了 {0} 个新存档");
        }

        void RunBackup(Func<SaveBackup, int> work, string doneText)
        {
            if (Interlocked.Exchange(ref backupBusy, 1) == 1) return;
            var b = Backups;
            Task.Run(() =>
            {
                try
                {
                    int n = work(b);
                    if (n > 0) SetStatus(string.Format(doneText, n));
                }
                catch (Exception ex) { Log.Warn("存档备份失败：" + ex.Message); }
                finally { Interlocked.Exchange(ref backupBusy, 0); }
            });
        }

        SaveBackupForm backupForm;
        void ShowBackups()
        {
            if (backupForm != null && !backupForm.IsDisposed) { backupForm.Activate(); return; }
            backupForm = new SaveBackupForm(Backups, S, () => coopLocal != null);
            backupForm.Show(this);
        }

        CoopSettingsForm coopSettingsForm;
        void ShowCoopSettings()
        {
            if (coopSettingsForm != null && !coopSettingsForm.IsDisposed) { coopSettingsForm.Activate(); return; }
            CoopConfigFile cfg = null;
            try { cfg = CoopConfigFile.Load(); }
            catch (Exception ex) { Log.Warn("读 Coop 配置文件失败：" + ex.Message); }
            coopSettingsForm = new CoopSettingsForm(cfg, () => coopLocal != null);
            coopSettingsForm.Show(this);
        }

        // =====================================================================
        // 联机体检
        // =====================================================================
        CheckupForm checkupForm;
        void ShowCheckup()
        {
            if (checkupForm != null && !checkupForm.IsDisposed) { checkupForm.Activate(); return; }
            checkupForm = new CheckupForm(rbHost.Checked ? "房主" : "成员 " + txtNick.Text.Trim(), RunCheckup);
            checkupForm.Show(this);
        }

        /// <summary>在后台线程跑：先到界面线程抄一份现在的状态，再做要联网的检查。</summary>
        internal List<CheckItem> RunCheckup()
        {
            CheckupInput i = null;
            SyncClient c = null;
            SyncServer srv = null;
            string bannerlordExe = null;
            Invoke((Action)(() =>
            {
                var copies = game == null ? new List<ModuleInfo>() : CoopSupport.Copies(idx);
                var p = rbHost.Checked ? pack : (remotePack ?? pack);
                i = new CheckupInput
                {
                    IsHost = rbHost.Checked, Mode = Mode, GameVersion = game?.Version, CoopCopies = copies.Count,
                    CoopVersion = copies.FirstOrDefault()?.Version,
                    PackHasCoop = p != null && CoopSupport.InOrder(p.LoadOrder), PackCoopVersion = p?.FindMod(CoopSupport.ModuleId)?.Version,
                    PlaySingle = game != null && OnlineIsCoop && PlaySingle, Connected = connected,
                    EtInstalled = et.Installed, EtRunning = et.Running, MyIp = et.MyIp, IsAdmin = Elevation.IsAdmin(),
                    Host = lastHost, DirectAddress = CoopDirectAddress(), Plan = lastPlan, LocalServer = coopLocal,
                    AutoBackup = S.AutoBackupSaves,
                };
                c = client; srv = server;
                if (game != null) bannerlordExe = Path.Combine(game.BinDir, "Bannerlord.exe");
            }));

            if (i.Mode == Settings.ModeEasyTier && i.EtRunning)
                try { i.Routes = ParseRoutes(et.PeersText()); } catch { }
            if (i.IsHost)
            {
                try { i.Members = srv?.Members(); } catch { }
                if (bannerlordExe != null && File.Exists(bannerlordExe))
                {
                    var fw = FirewallRules.Inspect(bannerlordExe);
                    if (fw != null) { i.FirewallBlocks = fw.Value.blocks; i.FirewallAllowed = fw.Value.allowed; }
                }
                if (i.LocalServer != null && i.LocalServer.Ready)
                {
                    i.CoopPortTested = true;
                    i.CoopPortMs = CoopPortProbe.Probe("127.0.0.1", CoopSupport.DirectPort, 3000, out i.CoopPortError);
                }
                try { i.LastBackup = Backups.List().FirstOrDefault(); } catch { }
            }
            else if (i.Connected && c != null)
            {
                try
                {
                    var sw = Stopwatch.StartNew();
                    var h = c.Info();
                    i.HelperLatencyMs = (int)sw.ElapsedMilliseconds;
                    if (h != null) i.Host = h;
                }
                catch (Exception ex) { i.HelperError = ex.Message; }
                if (i.Host != null && i.Host.CoopReady && i.Mode != Settings.ModeSteam && !string.IsNullOrEmpty(i.DirectAddress))
                {
                    i.CoopPortTested = true;
                    i.CoopPortMs = CoopPortProbe.Probe(i.DirectAddress, CoopSupport.DirectPort, 4500, out i.CoopPortError);
                }
            }

            var items = Checkup.Evaluate(i);
            if (bannerlordExe != null)
            {
                var battle = BattleCheck.Read(Path.GetDirectoryName(bannerlordExe));
                if (battle != null)
                {
                    if (i.IsHost && battle.Level == CheckLevel.Warn)
                    {
                        battle.ActionText = "服务器设置";
                        battle.Action = ShowCoopSettings;
                    }
                    items.Insert(0, battle);
                }
            }
            foreach (var it in items)
            {
                if (it.Title == "防火墙" && it.Level == CheckLevel.Fail && i.IsAdmin && bannerlordExe != null)
                {
                    string exe = bannerlordExe;
                    it.ActionText = "帮我修";
                    it.Action = () =>
                    {
                        int n = FirewallRules.DisableBlocks(exe);
                        Firewall.EnsureProgramRule("卡拉迪亚联机助手-骑砍2", exe);
                        MessageBox.Show(checkupForm, $"停用了 {n} 条阻止规则，并放行了骑砍2。", AppInfo.Name);
                    };
                }
                else if (it.Title == "模组模式" && it.Level == CheckLevel.Fail)
                {
                    it.ActionText = "切到 Coop 联机";
                    it.Action = () => SwitchPlayMode(Settings.PlayOnline);
                }
                else if (it.Title == "模组" && it.Level == CheckLevel.Fail && !i.IsHost && i.Plan != null && i.Plan.NeedCount > 0)
                {
                    it.ActionText = "一键同步";
                    it.Action = () => { checkupForm?.Close(); SyncNow(); };
                }
            }
            return items;
        }
        void UpdateGameAddrHint() => ShowCoopCard();

        /// <summary>测试用：假装已经连上房主，看界面怎么显示。</summary>
        internal void TestShowHost(HostInfo h, SyncPlan plan, Modpack before, List<MemberInfo> members = null)
        {
            connected = true;
            lastHost = h;
            UpdateRoleUi();
            if (members != null) ShowMembers(members, h);
            string route = RouteText(EasyTier.HostIp);
            lblConn.Text = $"已连上房主 {h.Nick} · " + (route ?? "延迟约 40 ms");
            lblConn.ForeColor = route != null && route.StartsWith("走中继") ? Theme.Warning : Theme.Success;
            bool ready = h.CoopOpen && h.CoopReady;
            if (ready && !lastHostCoopReady) OnHostCoopReady(h);
            lastHostCoopReady = ready;
            ShowCoopCard();
            if (plan != null) { ShowPlan(plan); nav.Invalidate(); AnnouncePlan(plan, before, false); }
        }

        internal string BannerText => banner.Message;
        internal string UpdateButtonText => btnUpdate.Text;
        internal void TestRoutes(string peersText) { etRoutes = ParseRoutes(peersText); }
        internal void TestGameLabel(string text) => lblGame.Text = text;   // 截图给 README 用，不露出本机路径
        internal string CoopCardText => lblCoopState.Text + "\n" + lblCoopDetail.Text + "\n" + lblGameAddr.Text;

        /// <summary>房主：切到「只开 Coop」的整合包。</summary>
        void CoopPreset()
        {
            if (game == null) return;
            if (CoopSupport.Copies(idx).Count == 0)
            {
                GetCoop(CoopPreset);
                return;
            }
            SyncHostOrderFromList();
            var third = hostOrder.Where(id => { var m = idx.Find(id); return m != null && !m.Official && !CoopSupport.IsCoop(m.Id); }).ToList();
            hostOrder = CoopSupport.PresetOrder(idx, hostOrder);
            RefreshHostMods();
            if (string.IsNullOrWhiteSpace(txtPackName.Text) || txtPackName.Text.Trim() == new Settings().PackName) txtPackName.Text = "Coop 联机";
            var coop = CoopSupport.Copies(idx)[0];
            SetStatus($"已切到 Coop 联机：只勾了官方模块和 Coop {coop.Version}。点「发布整合包」让大家对齐");
            MessageBox.Show(this,
                $"已切到 Coop 联机（Coop {coop.Version}，{coop.SourceText}）：只勾了官方模块和 Coop" +
                (third.Count > 0 ? $"，取消了另外 {third.Count} 个模组（它们还在你的 Modules 里，以后可以再勾回来）" : "") + "。\r\n\r\n" +
                "接下来：\r\n1. 点「发布整合包」。\r\n2. 勾选本地 Coop 后，朋友可直接同步或导入。创意工坊版仍需各自订阅。\r\n" +
                "3. 「启动游戏」页有进游戏后怎么开房、加入的步骤。注意新开档要选「沙盒」，别选「战役」（战役存档不能开房）。",
                AppInfo.Name);
        }

        /// <summary>获取 / 更新 Coop：从官方发布页下载，或去创意工坊订阅。</summary>
        void GetCoop(Action then)
        {
            if (game == null) return;
            var copies = CoopSupport.Copies(idx);
            string now = copies.Count == 0 ? "你还没有装 Coop。" : "你现在有：" + string.Join("、", copies.Select(c => $"{c.Version}（{c.SourceText}）")) + "。";
            string want = remotePack?.FindMod(CoopSupport.ModuleId)?.Version;
            if (rbMember.Checked && want != null) now += $"\r\n房主的整合包用的是 {want}。";
            int choice = Choose("获取 / 更新 Bannerlord Coop",
                now + "\r\n\r\n含 Coop 的整合包已包含安装文件。需要单独安装时可选官方渠道：\r\n" +
                "· 从官方发布页下载：助手从 GitHub 下载最新正式版（约 13 MB，校验 SHA256 后装进 Modules\\Coop，旧的先备份）。\r\n" +
                "· 创意工坊订阅：在 Steam 里订阅，Steam 会自动下载和更新。\r\n\r\n大家用同一种来源最省心，版本必须一致。",
                "从官方发布页下载安装", "打开创意工坊页面", "取消");
            if (choice == 1)
            {
                OpenUrl(CoopSupport.WorkshopSteamUrl, CoopSupport.WorkshopWebUrl);
                MessageBox.Show(this, "在 Steam 里点「订阅」，等 Steam 下载完，回助手点「检查更新」（房主点「Coop 联机模式」）。\r\n如果之前用官方下载装过，记得删掉 Modules\\Coop，免得有两份。", AppInfo.Name);
                return;
            }
            if (choice != 0) return;
            string result = null;
            RunBusy("安装 Coop", () =>
            {
                result = CoopSupport.DownloadAndInstall(game, idx, S.GithubMirror, SetStatus, SetProgress);
                Rescan();
            }, () =>
            {
                Log.Info(result);
                SetStatus(result);
                RefreshHostMods();
                RefreshLaunch();
                if (rbMember.Checked && client != null) CheckPlan(true);
                MessageBox.Show(this, result, AppInfo.Name);
                then?.Invoke();
            });
        }

        void PromptSelfInstall(SyncPlan plan)
        {
            var self = plan.SelfNeeded;
            if (self.Count == 0) return;
            if (self.Any(x => CoopSupport.IsCoop(x.Mod.Id)))
            {
                if (MessageBox.Show(this, "这个整合包仅记录了 Coop 版本。现在单独安装吗？", AppInfo.Name, MessageBoxButtons.YesNo) == DialogResult.Yes)
                    GetCoop(null);
            }
            else
                MessageBox.Show(this, "文件都同步好了，还差这些要你自己在创意工坊订阅（双击整合包页的红色行打开页面）：\r\n" +
                    string.Join("\r\n", self.Select(x => x.Mod.Name + " " + x.Mod.Version)), AppInfo.Name);
        }

        void OpenSelfInstallPage()
        {
            if (lvPlan.SelectedItems.Count == 0 || !(lvPlan.SelectedItems[0].Tag is ModPlan mp) || !mp.Mod.SelfInstall) return;
            if (CoopSupport.IsCoop(mp.Mod.Id)) { GetCoop(null); return; }
            if (!string.IsNullOrEmpty(mp.Mod.WorkshopId))
                OpenUrl("steam://url/CommunityFilePage/" + mp.Mod.WorkshopId, "https://steamcommunity.com/sharedfiles/filedetails/?id=" + mp.Mod.WorkshopId);
        }

        void OpenUrl(string primary, string fallback)
        {
            try { Process.Start(new ProcessStartInfo(primary) { UseShellExecute = true }); }
            catch
            {
                try { Process.Start(new ProcessStartInfo(fallback) { UseShellExecute = true }); }
                catch (Exception ex) { MessageBox.Show(this, "打不开链接：" + ex.Message + "\r\n" + fallback, AppInfo.Name); }
            }
        }

        /// <summary>带几个按钮的选择框，返回点了第几个（关掉返回 -1）。</summary>
        Form glossaryForm;

        /// <summary>Coop 界面中英对照：不挡操作的小窗口，可以一直开着。</summary>
        void ShowCoopGlossary()
        {
            if (glossaryForm != null && !glossaryForm.IsDisposed) { glossaryForm.Activate(); return; }
            var box = new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, BackColor = Color.White,
                Text = "Coop 自己的界面是英文（游戏本身的中文不受影响）。进游戏看到看不懂的英文，对照这里：\r\n\r\n" + CoopSupport.Glossary,
            };
            glossaryForm = new Form
            {
                AutoScaleMode = AutoScaleMode.None, Text = "Coop 界面中英对照", Font = UiFont, Size = FitWindow(640, 620), StartPosition = FormStartPosition.CenterParent,
                ShowInTaskbar = true, MinimizeBox = true, MaximizeBox = true, Padding = Gap(6),
            };
            glossaryForm.Controls.Add(box);
            glossaryForm.Shown += (s, e) => box.Select(0, 0);
            glossaryForm.Show(this);
        }

        int Choose(string title, string text, params string[] buttons)
        {
            using (var dlg = new Form
            {
                Text = title, StartPosition = FormStartPosition.CenterParent, Font = UiFont, MinimizeBox = false, MaximizeBox = false,
                AutoScaleMode = AutoScaleMode.None, FormBorderStyle = FormBorderStyle.FixedDialog, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = Gap(10),
            })
            {
                int picked = -1;
                var lbl = new Label { Text = text, AutoSize = true, MaximumSize = ScaledSize(560, 0), Margin = Gap(3, 3, 3, 12) };
                var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Dock = DockStyle.Fill };
                for (int i = 0; i < buttons.Length; i++)
                {
                    int k = i;
                    var b = new Button { Text = buttons[i], AutoSize = true, Padding = Gap(8, 3, 8, 3), UseVisualStyleBackColor = true };
                    if (i == 0) b.Font = BoldFont;
                    b.Click += (s, e) => { picked = k; dlg.Close(); };
                    row.Controls.Add(b);
                }
                var stack = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill };
                stack.Controls.Add(lbl, 0, 0);
                stack.Controls.Add(row, 0, 1);
                dlg.Controls.Add(stack);
                dlg.ShowDialog(this);
                return picked;
            }
        }

        void DownloadEasyTier(Action then)
        {
            RunBusy("下载组网组件", () =>
                EasyTier.Download(S.GithubMirror, SetStatus, SetProgress),
                () =>
                {
                    UpdateRoleUi();
                    SetStatus("组网组件已就绪");
                    then?.Invoke();
                });
        }

        // =====================================================================
        // 整合包（房主）
        // =====================================================================
        List<string> LauncherSelection()
        {
            var sel = LauncherData.Read(LauncherData.DefaultPath()).Where(x => x.Selected && idx.Find(x.Id) != null).Select(x => idx.Find(x.Id).Id).ToList();
            if (sel.Count == 0) sel = new List<string> { "Native", "SandBoxCore", "Sandbox", "StoryMode", "CustomBattle" }.Where(x => idx.Find(x) != null).ToList();
            return sel;
        }

        void UseLauncherSelection()
        {
            hostOrder = LauncherSelection();
            RefreshHostMods();
            SetStatus($"已按官方启动器的勾选载入 {hostOrder.Count} 个模块");
        }

        void RefreshHostMods()
        {
            suppressCheck = true;
            lvMods.BeginUpdate();
            lvMods.Items.Clear();
            var shown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var id in hostOrder)
            {
                var m = idx.Find(id);
                if (m == null || !shown.Add(m.Id)) continue;
                lvMods.Items.Add(ModItem(m, true));
            }
            foreach (var m in idx.All.OrderBy(x => x.Official ? 0 : 1).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                if (!shown.Add(m.Id)) continue;
                lvMods.Items.Add(ModItem(m, false));
            }
            lvMods.EndUpdate();
            suppressCheck = false;
        }

        ListViewItem ModItem(ModuleInfo m, bool check)
        {
            string state = "";
            var pm = pack?.FindMod(m.Id);
            bool inPack = pack != null && pack.LoadOrder.Any(x => ModuleIndex.Eq(x, m.Id));
            if (inPack && check) state = "已在整合包里";
            else if (inPack && !check) state = "将从整合包移除";
            else if (check) state = "新加入（未发布）";
            if (check && CoopSupport.IsSelfInstall(m)) state += (state.Length > 0 ? " · " : "") + "成员各自安装";
            else if (check && CoopSupport.IsCoop(m.Id))
                state = pm != null && !pm.SelfInstall && pm.Version == m.Version ? "已含完整文件" : "发布时自动打包";
            if (idx.FindAll(m.Id).Count > 1) state = "⚠ 本地和创意工坊重复";
            var it = new ListViewItem(new[] { m.Name, m.Id, m.Version, m.SourceText, state }) { Checked = check, Tag = m };
            if (m.Official) it.ForeColor = Theme.TextMuted;
            return it;
        }

        void SyncHostOrderFromList()
        {
            // 列表控件第一次创建时会对每个已勾选项发事件，那时列表里还有没建好的空项，直接忽略（顺序本来就和 hostOrder 一致）
            var items = lvMods.Items.Cast<ListViewItem>().ToList();
            if (items.Any(i => i == null || !(i.Tag is ModuleInfo))) return;
            hostOrder = items.Where(i => i.Checked).Select(i => ((ModuleInfo)i.Tag).Id).ToList();
        }

        void MoveSelected(int dir)
        {
            if (lvMods.SelectedItems.Count == 0) return;
            var it = lvMods.SelectedItems[0];
            int i = it.Index, j = i + dir;
            if (j < 0 || j >= lvMods.Items.Count) return;
            suppressCheck = true;
            lvMods.Items.RemoveAt(i);
            lvMods.Items.Insert(j, it);
            suppressCheck = false;
            it.Selected = true;
            it.EnsureVisible();
            SyncHostOrderFromList();
        }

        void AutoSort()
        {
            SyncHostOrderFromList();
            var warnings = new List<string>();
            hostOrder = LoadOrder.Sort(hostOrder, idx, hostOrder, warnings);
            RefreshHostMods();
            foreach (var w in warnings) Log.Warn(w);
            SetStatus(warnings.Count == 0 ? "已按依赖关系排好顺序" : $"已排序，有 {warnings.Count} 条提醒（见日志）");
            if (warnings.Count > 0) MessageBox.Show(this, string.Join("\r\n", warnings), "排序提醒");
        }

        void Publish()
        {
            if (game == null) return;
            SaveFields();
            SyncHostOrderFromList();
            Rescan();
            if (!hostOrder.Any(x => ModuleIndex.Eq(x, "Native")))
            {
                if (MessageBox.Show(this, "没有勾选官方的 Native 模块，游戏多半进不去。确定要这样发布吗？", AppInfo.Name, MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            }
            var warnings = new List<string>();
            var order = LoadOrder.Sort(hostOrder, idx, hostOrder, warnings);
            warnings.AddRange(CoopSupport.Check(order, idx));
            if (CoopSupport.InOrder(order) && idx.Find("Coop")?.IsWorkshop == false)
                warnings.Add("发布后，成员可同步本地 Coop 文件。请仅在已获许可的范围内分发。");
            if (warnings.Count > 0 &&
                MessageBox.Show(this, "有这些问题：\r\n\r\n" + string.Join("\r\n", warnings) + "\r\n\r\n仍然发布吗？", AppInfo.Name, MessageBoxButtons.YesNo) != DialogResult.Yes)
                return;
            var prev = pack;
            Modpack built = null;
            RunBusy("发布整合包", () =>
            {
                built = PackBuilder.Build(S.PackName, S.Nick, (prev?.Revision ?? 0) + 1, game, idx, order, cache, prev, SetStatus);
                if (prev != null && prev.ContentHash() == built.ContentHash() && prev.Name == built.Name)
                {
                    built = null;
                    return;
                }
                Json.Save(AppPaths.PackFile, built);
                // 记下上一版和这一版：以后导出更新包时，拿来比出新增和改动的模组
                PackSnapshots.Record(AppPaths.SnapshotDir, prev, "publish");
                PackSnapshots.Record(AppPaths.SnapshotDir, built, "publish");
            }, () =>
            {
                if (built == null) { SetStatus("整合包没有变化，不用重新发布"); return; }
                pack = built;
                hostOrder = pack.LoadOrder.ToList();
                RefreshHostMods();
                RefreshPackLabel();
                RefreshLaunch();
                Log.Info("已发布 " + pack.Summary());
                MarkKnown(pack.Mods.Select(m => m.Id));
                SetStatus($"已发布第 {pack.Revision} 版，成员会收到同步提示");
                var diff = PackDiff.Compare(prev, pack);
                banner.ShowBanner(BannerKind.Success, "published", $"已发布第 {pack.Revision} 版" + (prev != null && !diff.IsEmpty ? "（" + diff.Describe() + "）" : "")
                    + "。开着助手的成员会马上收到提醒，点一下就能同步。");
            });
        }

        static string ShortPack(Modpack p)
        {
            var c = p.FindMod("Coop");
            string has = c != null && !c.SelfInstall ? $"    ·    含 Coop {c.Version}" : "";
            return $"{p.Name}    /    第 {p.Revision} 版    ·    {p.Mods.Count} 个模组    ·    {Fmt.Size(p.ModsSize())}" + has;
        }

        void RefreshPackLabel()
        {
            if (rbMember.Checked && remotePack != null)
                lblPack.Text = ShortPack(remotePack);
            else if (pack != null)
                lblPack.Text = ShortPack(pack);
            else
                lblPack.Text = rbHost.Checked ? "还没发布整合包" : "还没同步过整合包";
        }

        List<PendingSubmission> pendingCache = new List<PendingSubmission>();

        void RefreshPending()
        {
            var tmp = new SyncServer { PendingDir = AppPaths.PendingDir };
            pendingCache = tmp.ListPending();
            pendingCard.Visible = pendingCache.Count > 0;
            hostStack.RowStyles[1].Height = pendingCache.Count == 0 ? 0 : 34;
            lvPending.Items.Clear();
            foreach (var p in pendingCache)
                lvPending.Items.Add(new ListViewItem(new[] { p.Nick, p.Name + "（" + p.Id + "）", p.Version, Fmt.Size(p.Size), p.Time }) { Tag = p });
            nav?.Invalidate();
            if (pendingCache.Count == 0 && banner?.Tag2 == "submit") banner.HideBanner();
        }

        void AcceptPending()
        {
            if (lvPending.SelectedItems.Count == 0) { MessageBox.Show(this, "先在列表里选一个提交。", AppInfo.Name); return; }
            var p = (PendingSubmission)lvPending.SelectedItems[0].Tag;
            var existing = idx.FindAll(p.Id).FirstOrDefault(x => !x.IsWorkshop);
            string q = $"把 {p.Nick} 提交的「{p.Name}」{p.Version} 装进你的 Modules 并加入整合包？" +
                       (existing != null ? $"\r\n\r\n你本机已经有 {existing.Name} {existing.Version}，旧的会先备份。" : "");
            if (MessageBox.Show(this, q, AppInfo.Name, MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            RunBusy("安装提交的模组", () =>
            {
                Installer.AcceptSubmission(p, game, idx);
                Rescan();
            }, () =>
            {
                if (!hostOrder.Any(x => ModuleIndex.Eq(x, p.Id))) hostOrder.Add(p.Id);
                hostOrder = LoadOrder.Sort(hostOrder, idx, hostOrder, null);
                RefreshHostMods();
                RefreshPending();
                Publish();
            });
        }

        void RejectPending()
        {
            if (lvPending.SelectedItems.Count == 0) return;
            var p = (PendingSubmission)lvPending.SelectedItems[0].Tag;
            if (MessageBox.Show(this, $"删除 {p.Nick} 提交的「{p.Name}」？", AppInfo.Name, MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            PathUtil.TryDeleteDir(p.Dir);
            RefreshPending();
        }

        // =====================================================================
        // 整合包（成员）
        // =====================================================================
        void CheckPlan(bool userClicked)
        {
            var c = client;
            if (c == null)
            {
                if (userClicked) MessageBox.Show(this, "先在「联机」页连上房主。", AppInfo.Name);
                return;
            }
            if (busy) return;
            SyncPlan plan = null;
            var before = pack;   // 上次同步到的那一版
            RunBusy("检查整合包", () =>
            {
                var remote = c.Manifest();
                plan = Installer.Plan(remote, game, idx, cache);
            }, () =>
            {
                ShowPlan(plan);
                nav.Invalidate();
                if (!plan.Ready) AnnouncePlan(plan, before, !userClicked);
                else if (banner.Tag2 == "pack") banner.HideBanner();
            });
        }

        void ShowPlan(SyncPlan plan)
        {
            lastPlan = plan;
            remotePack = plan.Pack;
            RefreshPackLabel();
            lvPlan.BeginUpdate();
            lvPlan.Items.Clear();
            foreach (var mp in plan.Mods)
            {
                var it = new ListViewItem(new[]
                {
                    mp.Mod.Name, mp.Mod.Version, mp.Local?.Version ?? "（没有）", mp.StateText,
                    mp.Download.Count > 0 ? Fmt.Size(mp.DownloadBytes) : "", mp.Note ?? "",
                });
                if (mp.NeedsWork) it.ForeColor = Theme.Warning;
                if (mp.State == ModState.SelfMissing || mp.State == ModState.SelfOutdated) it.ForeColor = Theme.Danger;
                it.Tag = mp;
                lvPlan.Items.Add(it);
            }
            foreach (var o in plan.Pack.Official)
            {
                var m = idx.Find(o.Id);
                var it = new ListViewItem(new[] { o.Id + "（官方）", o.Version, m?.Version ?? "（没有）", m != null ? "官方模块" : "⚠ 缺少", "", "" }) { ForeColor = Theme.TextMuted };
                lvPlan.Items.Add(it);
            }
            lvPlan.EndUpdate();
            lblPlanWarn.Text = string.Join("\r\n", plan.Warnings);
            var self = plan.SelfNeeded;
            SetStatus(plan.NeedCount > 0
                ? $"有 {plan.NeedCount} 个模组要同步（共 {Fmt.Size(plan.TotalBytes)}），点「一键同步」"
                  + (self.Count > 0 ? $"；另有 {self.Count} 个要自己装（{string.Join("、", self.Select(x => x.Mod.Name))}）" : "")
                : self.Count > 0
                    ? $"还差 {self.Count} 个要自己装的模组：{string.Join("、", self.Select(x => x.Mod.Name))}（见红字说明）"
                    : "整合包和房主一致，可以进游戏了");
            if (plan.Ready && remotePack != null && (pack == null || pack.ContentHash() != remotePack.ContentHash()))
            {
                // 文件已经一致，只是本机还没记录这一版
                pack = remotePack;
                Json.Save(AppPaths.PackFile, pack);
                RefreshLaunch();
            }
        }

        void SyncNow()
        {
            var c = client;
            if (c == null) { MessageBox.Show(this, "先在「联机」页连上房主。", AppInfo.Name); return; }
            if (game != null && GameLauncher.IsRunning(game))
            {
                MessageBox.Show(this, "骑砍2（或官方启动器）还开着。先退出游戏再同步，不然模组文件被游戏占着会同步失败。", AppInfo.Name);
                return;
            }
            SyncPlan plan = null;
            RunBusy("同步模组", () =>
            {
                var remote = c.Manifest();
                plan = Installer.Plan(remote, game, idx, cache);
                if (plan.NeedCount > 0)
                {
                    Installer.Apply(plan, game, new HttpFetcher(c), cache, SetStatus, SetProgress);
                    Rescan();
                    plan = Installer.Plan(remote, game, idx, cache);
                }
                if (plan.Ready)
                {
                    Json.Save(AppPaths.PackFile, remote);
                    pack = remote;
                }
            }, () =>
            {
                ShowPlan(plan);
                if (plan.Ready && !plan.GameVersionMismatch && CoopSupport.InOrder(plan.Pack.LoadOrder)
                    && plan.Pack.LoadOrder.All(id => idx.Find(id) != null))
                {
                    S.PlayMode = Settings.PlayOnline;
                    S.Save();
                }
                RefreshLaunch();
                RefreshHostMods();
                PresenceTick();
                nav.Invalidate();
                if (plan.Ready)
                {
                    Log.Info("同步完成：" + plan.Pack.Summary());
                    banner.ShowBanner(BannerKind.Success, "synced", $"已经和房主一样了（整合包第 {plan.Pack.Revision} 版），可以进游戏了。",
                        ("启动骑砍2", () => { tabs.SelectedIndex = 2; Launch(); }));
                }
                else if (plan.NeedCount == 0) PromptSelfInstall(plan);
            });
        }

        void SubmitMine()
        {
            var c = client;
            if (c == null) { MessageBox.Show(this, "先在「联机」页连上房主。", AppInfo.Name); return; }
            var candidates = idx.All.Where(m => !m.Official && !CoopSupport.IsSelfInstall(m) && !CoopSupport.IsHostManaged(m.Id)).OrderBy(m => m.Name).ToList();
            if (candidates.Count == 0)
            {
                MessageBox.Show(this, "你的 Modules 里没有可以提交的第三方模组。\r\n创意工坊模组和 Coop 不用提交：告诉房主去订阅/安装，房主勾上后发布即可。", AppInfo.Name);
                return;
            }
            using (var dlg = new Form { AutoScaleMode = AutoScaleMode.None, Text = "提交模组给房主", Size = FitWindow(620, 460), StartPosition = FormStartPosition.CenterParent, Font = UiFont, MinimizeBox = false, MaximizeBox = false })
            {
                var lv = MakeList(false, ("模组", 240), ("Id", 200), ("版本", 100));
                foreach (var m in candidates)
                {
                    bool inRemote = remotePack?.FindMod(m.Id) != null;
                    lv.Items.Add(new ListViewItem(new[] { m.Name + (inRemote ? "（整合包里已有）" : ""), m.Id, m.Version }) { Tag = m });
                }
                var ok = new Button { Text = "提交", DialogResult = DialogResult.OK, AutoSize = true, Padding = Gap(10, 3, 10, 3) };
                var hint = new Label { Text = "选一个你本机装好的模组，整个文件夹会发给房主，房主同意后大家都会同步到。\r\n（创意工坊模组由各人订阅，Coop 版本由房主统一管理。）", AutoSize = true, Margin = Gap(3, 6, 3, 6) };
                dlg.Controls.Add(VStack((hint, 0), (lv, 100), (Flow(ok), 0)));
                dlg.AcceptButton = ok;
                if (dlg.ShowDialog(this) != DialogResult.OK || lv.SelectedItems.Count == 0) return;
                var mod = (ModuleInfo)lv.SelectedItems[0].Tag;
                RunBusy("提交模组 " + mod.Name, () => c.Submit(mod, S.Nick, SetProgress),
                    () =>
                    {
                        SetStatus($"已把 {mod.Name} 提交给房主，等房主确认");
                        MessageBox.Show(this, $"已提交「{mod.Name}」。房主在「整合包」页点「接受并发布」后，大家都会收到同步提示。", AppInfo.Name);
                    });
            }
        }

        // =====================================================================
        // 导出 / 导入整合包文件
        // =====================================================================
        void ExportPack()
        {
            if (game == null) return;
            if (pack == null) { MessageBox.Show(this, "还没有整合包（房主先发布，成员先同步）。", AppInfo.Name); return; }
            using (var d = new SaveFileDialog { Filter = "整合包文件 (*.calpack)|*.calpack", FileName = PathUtil.SafeName(pack.Name) + $"-第{pack.Revision}版.calpack" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                string path = d.FileName;
                var p = pack;
                RunBusy("导出整合包", () =>
                {
                    var exported = Installer.Export(p, ModuleScanner.Scan(game), path, cache, SetStatus, SetProgress);
                    PackSnapshots.Record(AppPaths.SnapshotDir, exported, "export");
                }, () =>
                {
                    SetStatus("已导出：" + path);
                    MessageBox.Show(this, $"已导出到：\r\n{path}\r\n\r\n朋友可直接导入此文件。请在模组作者授权的范围内分享。", AppInfo.Name);
                });
            }
        }

        /// <summary>只放新增 / 改动模组的更新包（.calpatch），给已经装好旧版的朋友。</summary>
        void ExportUpdatePack()
        {
            if (game == null) return;
            if (pack == null) { MessageBox.Show(this, "还没有整合包（房主先发布，成员先同步）。", AppInfo.Name); return; }
            var p = pack;
            Modpack full = null;
            List<PackSnapshot> bases = null;
            bool anyRecord = false;
            RunBusy("准备更新包", () =>
            {
                full = PackBuilder.ForExport(p, ModuleScanner.Scan(game), cache);
                cache.Save();
                var all = PackSnapshots.List(AppPaths.SnapshotDir);
                anyRecord = all.Count > 0;
                bases = PackSnapshots.Bases(all, full);
            }, () =>
            {
                int baseRev;
                List<string> ids;
                using (var dlg = new UpdatePackForm(full, bases, anyRecord))
                {
                    if (dlg.ShowDialog(this) != DialogResult.OK) return;
                    baseRev = dlg.BaseRevision;
                    ids = dlg.SelectedIds;
                }
                if (ids.Count == 0 && MessageBox.Show(this, "没有勾选模组，更新包里只有新的清单（适合只改了加载顺序或去掉了模组）。继续导出吗？",
                        AppInfo.Name, MessageBoxButtons.YesNo) != DialogResult.Yes) return;
                string file = PathUtil.SafeName(full.Name) + (baseRev > 0 ? $"-第{baseRev}到{full.Revision}版更新" : $"-第{full.Revision}版更新") + UpdatePack.Extension;
                using (var d = new SaveFileDialog { Filter = "更新包 (*.calpatch)|*.calpatch", FileName = file })
                {
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                    string path = d.FileName;
                    UpdatePack made = null;
                    RunBusy("导出更新包", () =>
                    {
                        made = Installer.ExportUpdate(full, baseRev, ids, ModuleScanner.Scan(game), path, cache, SetStatus, SetProgress);
                        PackSnapshots.Record(AppPaths.SnapshotDir, made.Pack, "update");
                    }, () =>
                    {
                        SetStatus($"已导出更新包（{made.Mods.Count} 个模组，{Fmt.Size(new FileInfo(path).Length)}）：" + path);
                        MessageBox.Show(this, $"已导出到：\r\n{path}\r\n\r\n朋友装好{made.BaseText}后，点「导入整合包」选这个文件即可。请在模组作者授权的范围内分享。", AppInfo.Name);
                    });
                }
            });
        }

        void DownloadReleasePack()
        {
            if (game == null) { ChangeGameDir(); if (game == null) return; }
            tabs.SelectedIndex = 1;
            string path = null;
            RunBusy("下载完整包", () =>
            {
                var release = Updater.QueryLatest();
                path = Updater.DownloadPack(release, S.GithubMirror, SetStatus, SetProgress);
            }, () => ReviewPack(path, true));
        }

        void ImportPack()
        {
            if (game == null) { ChangeGameDir(); if (game == null) return; }
            using (var d = new OpenFileDialog { Filter = "整合包或更新包 (*.calpack;*.calpatch)|*.calpack;*.calpatch|所有文件|*.*" })
                if (d.ShowDialog(this) == DialogResult.OK) ReviewPack(d.FileName);
        }

        static bool IsPackPath(string p) =>
            p.EndsWith(".calpack", StringComparison.OrdinalIgnoreCase) || p.EndsWith(UpdatePack.Extension, StringComparison.OrdinalIgnoreCase);

        void ReviewPack(string path, bool temporary = false)
        {
            void Cleanup() { if (temporary) Updater.ClearPackDownload(path); }
            if (game == null || busy) { Cleanup(); return; }
            tabs.SelectedIndex = 1;
            Modpack m = null;
            UpdatePack update = null;
            SyncPlan plan = null;
            List<ModPlan> lacking = null;
            RunBusy("检查整合包", () =>
            {
                m = ZipFetcher.ReadManifest(path, out update);
                Rescan();
                plan = Installer.Plan(m, game, idx, cache);
                using (var zf = new ZipFetcher(path)) lacking = zf.Lacking(plan);
            }, () =>
            {
                if (lacking.Count > 0)
                {
                    // 更新包缺的模组本机也对不上：什么都不动，直接告诉他怎么办
                    Cleanup();
                    string why = ZipFetcher.LackingText(update, lacking);
                    SetStatus("没有导入：" + why);
                    MessageBox.Show(this, why + "\r\n\r\n没有改动任何文件。", AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                bool online = CoopSupport.InOrder(m.LoadOrder);
                string q = (update != null ? $"这是更新包：给已经装好{update.BaseText}的人用，带了 {update.Mods.Count} 个模组的文件。\r\n" : "")
                    + $"{m.Summary()}\r\n\r\n将安装或更新 {plan.NeedCount} 个模组（{Fmt.Size(plan.TotalBytes)}）。被替换的文件会先备份。"
                    + (online ? "\r\n文件齐全且游戏版本一致时，助手将选中 Coop 联机模式。" : "")
                    + (plan.Warnings.Count > 0 ? "\r\n\r\n" + string.Join("\r\n", plan.Warnings) : "")
                    + "\r\n\r\n请确认来源可信。继续导入吗？";
                if (MessageBox.Show(this, q, AppInfo.Name, MessageBoxButtons.YesNo) != DialogResult.Yes)
                {
                    Cleanup();
                    SetStatus("已取消导入");
                    return;
                }
                RunBusy(update != null ? "导入更新包" : "导入整合包", () =>
                {
                    using (var zf = new ZipFetcher(path)) Installer.Apply(plan, game, zf, cache, SetStatus, SetProgress);
                    Rescan();
                    plan = Installer.Plan(m, game, idx, cache);
                    if (plan.NeedCount > 0) throw new InvalidDataException("文件未全部校验通过。请重新导入。");
                    Json.Save(AppPaths.PackFile, m);
                    pack = m;
                }, () =>
                {
                    Cleanup();
                    hostOrder = m.LoadOrder.ToList();
                    txtPackName.Text = m.Name;
                    MarkKnown(m.Mods.Select(x => x.Id));
                    RefreshHostMods();
                    RefreshPackLabel();
                    bool ready = plan.Ready && !plan.GameVersionMismatch && m.LoadOrder.All(id => idx.Find(id) != null);
                    if (ready && online) { S.PlayMode = Settings.PlayOnline; S.Save(); }
                    RefreshLaunch();
                    SetStatus("导入完成 · " + m.Summary());
                    if (ready && online)
                    {
                        tabs.SelectedIndex = 2;
                        banner.ShowBanner(BannerKind.Success, "imported", $"已装好 {m.Mods.Count} 个模组，已选中 Coop 联机。");
                    }
                    else if (!ready)
                    {
                        string detail = string.Join("  ", plan.Warnings);
                        banner.ShowBanner(BannerKind.Warning, "imported", "仍需检查模组或游戏版本。" + detail);
                        PromptSelfInstall(plan);
                    }
                    PresenceTick();
                }, Cleanup);
            }, Cleanup);
        }

        // =====================================================================
        // 启动游戏
        // =====================================================================
        bool PlaySingle => S.PlayMode == Settings.PlaySingle || (string.IsNullOrEmpty(S.PlayMode) && !LauncherLooksOnline());

        /// <summary>还没在助手里切过时，按官方启动器现在的样子显示：勾着 Coop 或是助手写的就算联机，否则算单机。</summary>
        static bool LauncherLooksOnline()
        {
            string p = LauncherData.DefaultPath();
            return LauncherData.IsHelperState(p) || LauncherData.Selected(p).Any(CoopSupport.IsCoop);
        }
        List<string> CurrentOrder() => PlaySingle ? SingleOrder() : OnlineOrder();

        /// <summary>联机：按整合包；还没有整合包但装了 Coop，就是「官方模块 + Coop」。</summary>
        List<string> OnlineOrder()
        {
            if (pack?.LoadOrder != null) return pack.LoadOrder.ToList();
            if (CoopSupport.Copies(idx).Count > 0) return CoopSupport.PresetOrder(idx, SingleOrder());
            return LauncherSelection();
        }

        /// <summary>单机：玩家自己在官方启动器里的勾选（助手改过的话，取之前记住的那份）。</summary>
        List<string> SingleOrder()
        {
            var sel = LauncherData.SingleData(LauncherData.DefaultPath()).Where(x => x.Selected && idx.Find(x.Id) != null).Select(x => idx.Find(x.Id).Id).ToList();
            if (sel.Count == 0) sel = new List<string> { "Native", "SandBoxCore", "Sandbox", "StoryMode", "CustomBattle" }.Where(x => idx.Find(x) != null).ToList();
            return sel;
        }

        /// <summary>联机按钮叫「Coop 联机」：整合包里有 Coop，或者还没有整合包（这时联机就是官方模块 + Coop）。</summary>
        bool OnlineIsCoop => pack == null || CoopSupport.InOrder(pack.LoadOrder);

        /// <summary>一键切换：改官方启动器的勾选（Steam 里直接点「开始游戏」也生效）。切到联机前会记住单机勾选，切回来时原样恢复。</summary>
        void SwitchPlayMode(string mode)
        {
            if (game == null) { RefreshLaunch(); return; }
            string path = LauncherData.DefaultPath();
            if (GameLauncher.IsRunning(game))
            {
                MessageBox.Show(this, "先关掉骑砍2和它的官方启动器再切换（官方启动器关掉时会把它自己的勾选写回去，会把切换盖掉）。", AppInfo.Name);
                RefreshLaunch();
                return;
            }
            string msg;
            try
            {
                if (mode == Settings.PlayOnline)
                {
                    var order = OnlineOrder();
                    bool needCoop = (pack == null && CoopSupport.Copies(idx).Count == 0) || (CoopSupport.InOrder(order) && CoopSupport.Copies(idx).Count == 0);
                    if (needCoop)
                    {
                        RefreshLaunch();
                        GetCoop(() => { if (CoopSupport.Copies(idx).Count > 0) SwitchPlayMode(Settings.PlayOnline); });
                        return;
                    }
                    var missing = order.Where(id => idx.Find(id) == null).ToList();
                    if (missing.Count > 0)
                    {
                        MessageBox.Show(this, "联机整合包里有这些模组你还没有，先到「整合包」页同步：\r\n" + string.Join("\r\n", missing), AppInfo.Name);
                        RefreshLaunch();
                        return;
                    }
                    int before = SingleOrder().Count(id => { var m = idx.Find(id); return m != null && !m.Official; });
                    if (File.Exists(path)) LauncherData.Write(path, order, idx);
                    string name = CoopSupport.InOrder(order) ? "Coop 联机" : $"联机整合包「{pack?.Name}」";
                    msg = $"已切到{name}：官方启动器里只勾了 {order.Count} 个模块" +
                          (before > 0 ? $"，你自己的 {before} 个模组先关掉（已记住，点「单机模组」原样恢复）" : "");
                }
                else
                {
                    int n = File.Exists(path) ? LauncherData.RestoreSingle(path) : -1;
                    msg = n >= 0 ? $"已切回单机模组：官方启动器恢复成你原来的勾选（{n} 个模块）" : "已切到单机模组：官方启动器里本来就是你自己的勾选，没有改动";
                }
                if (!File.Exists(path)) msg += "（没找到官方启动器的设置文件，只对从助手启动生效）";
                S.PlayMode = mode;
                S.Save();
                Log.Info(msg);
                SetStatus(msg);
            }
            catch (Exception ex)
            {
                Log.Error("切换玩法失败", ex);
                MessageBox.Show(this, "切换失败：" + ex.Message, AppInfo.Name);
            }
            RefreshLaunch();
        }

        void RefreshLaunch()
        {
            if (lstOrder == null) return;
            var order = CurrentOrder();
            playUiUpdating = true;
            rbPlayOnline.Text = OnlineIsCoop ? "Coop 联机" : "联机整合包";
            rbPlayOnline.Checked = !PlaySingle;
            rbPlaySingle.Checked = PlaySingle;
            playUiUpdating = false;
            string ldPath = LauncherData.DefaultPath();
            bool remembered = LauncherData.IsHelperState(ldPath) && File.Exists(LauncherData.SinglePath(ldPath));
            lblPlayHint.Text = PlaySingle
                ? "用你自己在官方启动器里的勾选，不影响联机整合包。"
                : remembered ? "你的单机模组勾选已记住，点「单机模组」原样恢复。" : "切换会改官方启动器的勾选，Steam 里直接点「开始游戏」也生效。";
            lstOrder.BeginUpdate();
            lstOrder.Items.Clear();
            int i = 1;
            var warn = new List<string>();
            foreach (var id in order)
            {
                var m = idx.Find(id);
                lstOrder.Items.Add(m != null ? $"{i++,2}. {m.Name}    {m.Version}   ·   {m.SourceText}" : $"{i++,2}. ✗ 缺少 {id}");
                if (m == null) warn.Add("缺少模组 " + id);
            }
            lstOrder.EndUpdate();
            FitListBackgrounds();
            lblLaunchInfo.Text = PlaySingle
                ? $"单机模组：按你自己的勾选加载 {order.Count} 个模块"
                : pack != null
                    ? $"联机：按整合包「{pack.Name}」第 {pack.Revision} 版加载 {order.Count} 个模块"
                    : CoopSupport.InOrder(order)
                        ? $"联机：还没有整合包，先按「官方模块 + Coop」加载 {order.Count} 个模块"
                        : $"联机：还没有整合包，按官方启动器里的勾选加载 {order.Count} 个模块";
            if (!PlaySingle)
            {
                if (pack != null && game != null && !string.Equals(pack.GameVersion, game.Version, StringComparison.OrdinalIgnoreCase))
                    warn.Add($"游戏版本不一致：整合包是 {pack.GameVersion}，你是 {game.Version}");
                if (rbMember.Checked && lastPlan != null && lastPlan.NeedCount > 0)
                    warn.Add($"还有 {lastPlan.NeedCount} 个模组没和房主同步");
                if (rbMember.Checked && lastPlan != null && lastPlan.SelfNeeded.Count > 0)
                    warn.Add("还要自己装：" + string.Join("、", lastPlan.SelfNeeded.Select(x => x.Mod.Name + " " + x.Mod.Version)));
                warn.AddRange(CoopSupport.Check(order, idx));
            }
            lblLaunchWarn.Text = string.Join("\r\n", warn);
            bool coop = !PlaySingle && CoopSupport.InOrder(order);
            lblCoopGuide.Visible = coop;
            if (coop) lblCoopGuide.Text = rbHost.Checked
                ? "开房    选择 Host Co-op Sandbox，再选沙盒存档。新玩家请先建一个沙盒存档。"
                : "加入    选择 Join Co-op Sandbox，再选 Steam Lobbies 或 Direct。";
            UpdateGameAddrHint();
        }

        bool CanReopen => rbHost.Checked && coopLocal?.CanReopen == true;
        internal string LaunchCaptionForTest => btnRejoin?.Enabled == true ? btnRejoin.Text : btnRoomLaunch?.Text;

        void RefreshLaunchButtons()
        {
            string caption = rejoining ? "正在重开…" : !CanReopen ? "启动骑砍2" :
                ClientRejoin.Mode(coopLocal, idx) == JoinMode.Manual ? "重开客户端" : "重开并重连";
            if (btnRoomLaunch != null) btnRoomLaunch.Enabled = !busy && !rejoining && !CanReopen;
            if (btnRejoin != null)
            {
                btnRejoin.Visible = rbHost.Checked;
                btnRejoin.Enabled = !busy && !rejoining && CanReopen;
                btnRejoin.Text = !CanReopen && !rejoining ? "重开并重连" : caption;
            }
            if (btnGameLaunch != null) btnGameLaunch.Text = PlaySingle ? "启动骑砍2" : caption;
        }

        internal static Form DirectJoinDialog(out TextBox password)
        {
            var dialog = new Form { Text = "重开并重连", Font = Theme.Body, BackColor = Theme.Page,
                AutoScaleMode = AutoScaleMode.None, FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false,
                MaximizeBox = false, ShowInTaskbar = false, StartPosition = FormStartPosition.CenterParent,
                ClientSize = ScaledSize(440, 206) };
            var title = new Label { Text = "本局 Coop 密码", Font = Theme.CardTitle, AutoSize = true, Location = ScaledPoint(20,17) };
            var hint = new Label { Text = "没设密码请留空。密码仅用于这次本机重连，不会保存。", ForeColor = Theme.TextMuted,
                Location = ScaledPoint(20,49), Size = ScaledSize(400,42) };
            password = new TextBox { UseSystemPasswordChar = true, AccessibleName = title.Text, TabIndex = 0 };
            var input = Framed(password, 400);
            input.Location = ScaledPoint(20,94);
            var ok = new UiButton(ButtonKind.Primary) { Text = "重连本机", DialogResult = DialogResult.OK, TabIndex = 1 };
            var cancel = new UiButton { Text = "取消", DialogResult = DialogResult.Cancel, TabIndex = 2 };
            var row = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = Px(60), FlowDirection = FlowDirection.RightToLeft, Padding = Gap(0,5,14,0) };
            row.Controls.AddRange(new Control[] { ok, cancel });
            dialog.Controls.AddRange(new Control[] { input, title, hint, row });
            dialog.AcceptButton = ok;
            dialog.CancelButton = cancel;
            return dialog;
        }

        async void ReopenClient()
        {
            if (busy || rejoining || game == null || !CanReopen) return;
            var currentGame = game;
            int expectedPid = coopLocal.Pid;
            bool needPassword = coopLocal.InProcess && ClientRejoin.Mode(coopLocal, idx) == JoinMode.Companion;
            rejoining = true;
            ShowCoopCard();
            SetStatus("正在核对本机服务器和模组，请保留助手和服务器窗口。");
            try
            {
                string directPassword = null;
                if (needPassword)
                {
                    using (var prompt = DirectJoinDialog(out var box))
                    {
                        if (prompt.ShowDialog(this) != DialogResult.OK) { SetStatus("已取消重连，服务器仍保留。"); return; }
                        directPassword = box.Text;
                        box.Clear();
                    }
                }
                string status = await Task.Run(() => ClientRejoin.Start(currentGame, expectedPid, directPassword));
                if (IsDisposed || Disposing) return;
                Log.Info(status);
                SetStatus(status);
            }
            catch (Exception ex)
            {
                if (IsDisposed || Disposing) return;
                Log.Info("重开客户端未完成：" + ex.GetType().Name);
                SetStatus("请确认客户端是否打开。可从游戏主菜单直接连接 " + ClientRejoin.Endpoint + "。");
            }
            finally
            {
                rejoining = false;
                if (!IsDisposed && !Disposing) { ShowCoopCard(); ProbeCoop(); }
            }
        }

        void Launch()
        {
            if (game == null || busy || rejoining) return;
            if (!PlaySingle && CanReopen) { ReopenClient(); return; }
            SaveFields();
            if (GameLauncher.IsRunning(game)) { MessageBox.Show(this, "骑砍2或官方启动器已打开。如果只剩本机服务器，请保留服务器窗口，回「联机房间」选择「创建房间」，等几秒再点重开按钮。", AppInfo.Name); return; }
            var order = CurrentOrder();
            var missing = order.Where(id => idx.Find(id) == null).ToList();
            if (missing.Count > 0)
            {
                MessageBox.Show(this, "缺少这些模组，先同步：\r\n" + string.Join("\r\n", missing), AppInfo.Name);
                return;
            }
            if (!PlaySingle && pack != null && !string.Equals(pack.GameVersion, game.Version, StringComparison.OrdinalIgnoreCase) &&
                MessageBox.Show(this, $"整合包是在 {pack.GameVersion} 上发布的，你的游戏是 {game.Version}，联机多半会出问题。仍然启动吗？", AppInfo.Name, MessageBoxButtons.YesNo) != DialogResult.Yes)
                return;
            try
            {
                if (chkWriteLauncher.Checked && File.Exists(LauncherData.DefaultPath()))
                {
                    if (PlaySingle) LauncherData.RestoreSingle(LauncherData.DefaultPath());
                    else LauncherData.Write(LauncherData.DefaultPath(), order, idx);
                }
                GameLauncher.Launch(game, order);
                SetStatus("游戏启动中…");
            }
            catch (Exception ex)
            {
                Log.Error("启动游戏失败", ex);
                MessageBox.Show(this, "启动游戏失败：" + ex.Message, AppInfo.Name);
            }
        }

        void Unblock()
        {
            if (game == null) return;
            int n = GameLauncher.UnblockDlls(game.ModulesDir, game.WorkshopDir);
            Log.Info($"解除了 {n} 个 DLL 的锁定");
            MessageBox.Show(this, n > 0 ? $"解除了 {n} 个 DLL 的锁定。" : "没有被锁定的 DLL。", AppInfo.Name);
        }

        void OpenFolder(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return;
            Directory.CreateDirectory(dir);
            Process.Start("explorer.exe", "\"" + dir + "\"");
        }
    }
}
