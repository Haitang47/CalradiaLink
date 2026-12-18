# 卡拉迪亚联机助手（CalradiaLink）

骑马与砍杀 2（Mount & Blade II: Bannerlord）朋友联机小工具。和 [Bannerlord Coop](https://github.com/Bannerlord-Coop-Team/BannerlordCoop) 配合，几个朋友在同一个沙盒世界里各玩各的角色。

## 下载与安装

| 文件 | 用途 |
| --- | --- |
| [联机助手 ZIP](https://github.com/Haitang47/CalradiaLink/releases/download/v0.9.0/CalradiaLink-v0.9.0.zip) | Windows 版，含 EasyTier 组件 |
| [第 5 版完整整合包](https://github.com/Haitang47/CalradiaLink/releases/download/v0.9.0/CalradiaLink-Mods-v5-Coop-v0.1.9.calpack) | 游戏 v1.5.7，含 Coop v0.1.9、中文补丁和其他模组，共 11 个，约 884 MiB |

1. 解压助手 ZIP，运行程序。点左侧「下载完整包」，核对提示后确认导入。已有文件时，点右上角「导入整合包」选择原始 .calpack 文件即可。房主发来的 .calpatch 更新包也用「导入整合包」。
2. 安装完成后点「启动骑砍2」。进游戏后，房主选择 Host Co-op Sandbox，成员选择 Join Co-op Sandbox。房间和网络设置见下方指南。

导入前先退出游戏及其官方启动器。游戏本体需要另行安装。直接从助手下载时，无需另外保存大文件。助手会核对 GitHub 附件的 SHA256，导入后清理临时包。自行下载的文件会保留。

![成员看到的界面：房主开好了服务器、加了新模组](docs/screenshot-member.png)

## 已装第 5 或第 6 版的朋友

1. 房主先另存游戏并备份，所有人退出游戏、服务器和官方启动器。更新到 [联机助手 v0.9.0](https://github.com/Haitang47/CalradiaLink/releases/download/v0.9.0/CalradiaLink-v0.9.0.zip)。助手更新只更新程序。
2. 大家各自点「导入整合包」，按顺序选下表的文件。原样的第 5 版和第 6 版模组相同，均可从 01 开始。用过其他版本的房主应重新发布清单，再导出适合自己房间的更新包。导入时助手会核对未打包的模组。若提示不一致，先和房主同步。

| 依次导入 | 内容 |
| --- | --- |
| [01 · CoopChinese v1.3.0](https://github.com/Haitang47/CalradiaLink/releases/download/v0.9.0/01-CoopChinese-v1.3.0-R6-R7.calpatch) | 升级已有中文补丁至第 7 版整合包。玩家当族长的家族至少可带 999 名同伴、派 99 支部队。单支部队人数不变。 |
| [02 · Diplomacy v1.5.7](https://github.com/Haitang47/CalradiaLink/releases/download/v0.9.0/02-Diplomacy-v1.5.7-R7-R8.calpatch) | 在第 7 版上添加外交模组，生成第 8 版。需要信使时全房间都装，否则都停在 01。 |

## 新玩家

下载助手 ZIP，解压到独立目录并运行 CalradiaLink.exe。点「下载完整包」导入 [第 5 版基础包](https://github.com/Haitang47/CalradiaLink/releases/download/v0.9.0/CalradiaLink-Mods-v5-Coop-v0.1.9.calpack)，再和房主一样导入需要的更新包。支持骑马与砍杀 2 v1.5.7 和 Bannerlord Coop v0.1.9，游戏本体需另行安装。

## 经验和信使

默认经验为 1 倍。房主在「服务器设置」选择 1、2、3、5 或 10 倍，保存后重新开服。也可在服务器控制台输入 `coopchinese.xp_rate 3` 同时调到 3 倍，输入 `coopchinese.xp_rate 2 5` 将玩家与士兵分别调到 2 倍、5 倍，省略参数可查看当前值。只有房主需要改设置，调整后不必重发更新包。玩家技能仍受学习上限影响。个人设置保存在文档下的 Mount and Blade II Bannerlord/CoopData/CoopChinese.json。

按 N 进入百科，找到一名已知的领主或贵族，点「派遣信使」，回到陆地大地图等待抵达。可在模组选项的 Diplomacy 信使栏目调整时间和费用。若打算移除外交模组，请恢复到启用之前的存档副本。

**验证范围**  已通过增量导入、重复导入、游戏接口和离线控制台测试。尚未做双人实机测试，尤其要验证远程对话归属、交易同步和读档。请保留旧存档。

[Diplomacy v1.5.7](https://github.com/DiplomacyTeam/Bannerlord.Diplomacy/releases/tag/v1.5.7) 由 DiplomacyTeam 及贡献者开发，源自 Katarn2000x 的 DiplomacyFixes。02 仅重新封装原始文件，遵循 [CC BY-NC-SA 4.0](https://creativecommons.org/licenses/by-nc-sa/4.0/)，限非商业用途。其他模组归各原作者所有。分享前请确认对应授权，尤其是 [Bannerlord Coop 许可](https://github.com/Bannerlord-Coop-Team/BannerlordCoop/blob/v0.1.9/LICENSE)。

## 只发新增的模组（更新包）

房主加了或更新了模组后，不用再发整个完整包。「整合包」页点「导出更新包…」，助手会和上次发布或导出的那一版比，勾上新加和改动的模组，只把它们打进一个 .calpatch 文件。勾选可以自己增减。

朋友点「导入整合包」（或把文件拖进助手）选这个文件，整合包列表、加载顺序会和房主一样。没放进包的模组，朋友那里要和房主一致。对不上时助手会列出是哪些模组并停下，不改动任何文件，这时先导入完整包或在线同步。旧版助手打不开更新包，请先更新助手。

## 窗口和显示缩放

启动时，助手会按 Windows 的显示缩放和屏幕可用空间设置窗口大小。缩窄窗口后，侧栏保留文字，连接设置改成单列，Coop 服务器和房间成员上下排列。向下滚动即可查看成员或操作底部按钮。拉宽窗口后，页面会自动恢复双栏。

房间有人在线时，可以等这局结束再重启助手。

## 它能做什么

- **一键装 Coop**：从 Coop 官方发布页下载并校验 SHA256，装好前置检查。
- **Coop 房间状态**：房主开好服务器，成员的助手马上变绿、弹通知，显示直连地址，Coop 密码一键复制。
- **连通道**：内置组网（EasyTier）把大家放进同一个虚拟局域网，游戏里「Direct」填 `10.126.126.1` 就能进；也支持 Steam P2P。助手自动放行防火墙。
- **一起加模组**：房主装了新模组，助手会提醒「加进整合包并发布」；成员那边马上弹通知，写清楚新加了什么、要下多少，一键同步。成员也能把自己的模组提交给房主。
- **离线更新包**：不在线的朋友不用重下完整包。房主导出只含新增和改动模组的更新包，朋友导入前助手先核对，对不上就不动文件。
- **单机 / 联机一键切换**：切到 Coop 前记住你原来的模组勾选，切回来原样恢复。
- **打开就连**：记住上次的房间，打开助手自动连上。
- **自动检查更新**：打开助手就查有没有新版本，一键更新并重启，设置和整合包都保留。国内打不开 GitHub 也行：房主的助手比你新时，直接从房主那里更新（核对 SHA256）。
- **看得见线路**：成员列表里写着每个人和你是「直连」还是「走中继」、延迟多少。
- **联机体检**：一键检查游戏、Coop 版本、模组模式、组网、线路、防火墙，还会真的去敲一下房主的 Coop 端口（UDP 4200）看通不通。每一项写清楚「怎么办」，能自动修的有「帮我修」，结果能一键复制发给朋友。
- **Coop 服务器设置**：游戏里的「战役选项」对联机是锁住的（房主也改不了）。助手里用中文下拉框改难度和联机规则，只改值、注释原样保留，下次开服生效。
- **存档自动备份**：房主开 Coop 服务器时自动备份存档（连同记录角色归属的 `.json`），玩的时候每次存档、自动存档都备份，每个存档留最近 10 份。恢复成新存档，不覆盖原来的。
- **Coop 中英对照**：游戏选「简体中文」就是中文，只有 Coop 自己的界面是英文，助手里有对照表。

![联机体检：每一项写清楚哪里不对、怎么办](docs/screenshot-checkup.png)

## 指南

| 你是 | 看这篇 |
|---|---|
| 开房的人 | **[房主指南](docs/host-guide.md)** |
| 加入的人 | **[成员指南](docs/member-guide.md)** |
| 想知道怎么一起玩（家族、交易、打仗） | **[玩法指南](docs/gameplay.md)** |
| 想加模组 | **[一起加模组](docs/mods.md)** |

压缩包里的 `使用说明.txt` 是离线版的完整说明。

[查看所有版本和校验值](https://github.com/Haitang47/CalradiaLink/releases)

## 三分钟上手

**房主**
1. 「联机房间」页：身份选「创建房间」，定一个房间名和房间密码发给朋友，点「连接」。
2. 在「整合包」页保留所需模组并勾选本地 Coop，点「发布整合包」。只想玩原版 Coop 时才用「Coop 联机模式」，它会取消其他模组的勾选。
3. 启动游戏 → 主菜单选 **「沙盒」**（别选「战役」）建角色 → 进大地图存档 → 回主菜单「Host Co-op Sandbox」→ Host。

**成员**
1. 「联机房间」页：身份选「加入房间」，房间名、密码、联机方式和房主一样，点「连接」。
2. 提示更新时点「一键同步」。本地正式版 Coop 可随房主清单安装。创意工坊、夜间版和旧版外部依赖仍需各自安装。
3. 「Coop 服务器」变绿后启动游戏 →「Join Co-op Sandbox」→「Direct」填 `10.126.126.1`（或在「Steam Lobbies」找房主）→ 粘贴密码。

![房主的整合包页：发现新装的模组](docs/screenshot-host.png)

## 说明

- 助手 ZIP 与整合包分别发布。房主选中本地 Coop 后，发布与导出会包含该客户端。旧版清单导出时自动补齐本地同版本文件。若版本不同，请先重新发布。
- [Bannerlord Coop](https://github.com/Bannerlord-Coop-Team/BannerlordCoop) 版权归原项目贡献者。[项目许可](https://github.com/Bannerlord-Coop-Team/BannerlordCoop/blob/development/LICENSE) 要求分发前取得书面许可。请仅在获得授权的范围内分享各模组，下载本包不代表取得再分发权。
- 本整合包包含第三方模组。版本匹配无法保证所有组合都能稳定联机，开始新一轮游戏前请备份存档。
- 发布包里带了 [EasyTier](https://github.com/EasyTier/EasyTier)（LGPL-3.0），许可证见 `easytier/LICENSE-EasyTier.txt`。
- 和 TaleWorlds、Bannerlord Coop 团队都没有关系。

## 自己编译

需要 Visual Studio 2022（用它的 Roslyn 编译器）和 .NET Framework 4.7.1 引用程序集：

```powershell
.\build.ps1          # 输出 dist\CalradiaLink.exe
.\build.ps1 -Test    # 同时编译测试程序 testbin\Harness.exe
```

从源码编译的版本不带 EasyTier，用内置组网时点「下载组网组件」即可。
