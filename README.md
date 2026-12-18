# 卡拉迪亚联机助手（CalradiaLink）

骑马与砍杀 2（Mount & Blade II: Bannerlord）朋友联机小工具。和 [Bannerlord Coop](https://github.com/Bannerlord-Coop-Team/BannerlordCoop) 配合，几个朋友在同一个沙盒世界里各玩各的角色。

## 下载与安装

| 文件 | 用途 |
| --- | --- |
| [联机助手 ZIP](https://github.com/Haitang47/CalradiaLink/releases/download/v0.9.1-r10/CalradiaLink-v0.9.1.zip) | 解压到独立文件夹，运行 CalradiaLink.exe |
| [第 10 版完整整合包](https://github.com/Haitang47/CalradiaLink/releases/download/v0.9.1-r10/CalradiaLink-Mods-v10-Coop-v0.1.9.calpack) | 初次安装，含 Coop、中文补丁、外交和其他模组 |
| [第 10 版更新包](https://github.com/Haitang47/CalradiaLink/releases/download/v0.9.1-r10/CalradiaLink-R10-CoopChinese-v1.3.2-Diplomacy.calpatch) | 同系列第 5 至 9 版可直接升级，约 27 MB |

**第 10 版修复启动报错**  解决第 9 版在扫描 CoopChinese 时找不到 Common.dll 的问题。已用整套模组正常启动到主菜单。助手 v0.9.1 可以继续使用，房主和成员都要导入第 10 版。

### 怎么更新

1. 房主先备份存档，所有人退出游戏、服务器和官方启动器。用助手检查更新，或下载 [助手 v0.9.1](https://github.com/Haitang47/CalradiaLink/releases/download/v0.9.1-r10/CalradiaLink-v0.9.1.zip) 解压运行。
2. 已用同系列第 5 至 9 版的玩家，在「导入整合包」选 [第 10 版更新包](https://github.com/Haitang47/CalradiaLink/releases/download/v0.9.1-r10/CalradiaLink-R10-CoopChinese-v1.3.2-Diplomacy.calpatch)，约 27 MB。新玩家或提示基础文件不一致时，选「下载完整包」安装 [第 10 版完整包](https://github.com/Haitang47/CalradiaLink/releases/download/v0.9.1-r10/CalradiaLink-Mods-v10-Coop-v0.1.9.calpack)。两个包选一个即可，不用解压。

### 这次改了什么

- **联机助手** 在「联机房间 → 外交设置」调整信使时间、费用、遇袭和人物限制，也可改战报、战争疲劳、结盟及宣战规则。设置保存在本机，改动前自动备份原文件。开启战争疲劳会改变议和与战争结果，先与房主商量好。所属王国交战期间，开启战争疲劳和地图战报才能看见对应面板。
- **CoopChinese v1.3.2** 针对信使抵达后进入城镇或城堡场景失败的问题，改走原有野外对话流程。对话时由服务器暂停全房间的大地图时间，最后一人结束后按原速度恢复。保留手动暂停，掉线会解除对话占用。只更新助手不会装上补丁。
- **整合包** 面向骑砍 2 v1.5.7 和 Coop v0.1.9。保留独立经验倍率、同伴和家族部队支数调整。更新包带原版 Diplomacy v1.5.7 和 UIExtenderEx v3.0.3，兼容不同版本的界面缓存。房主、服务端和所有成员都要用同一套模组，重新开服。只用旧档副本试玩。
- **验证范围** 已离线验证信使分支、COOP 消息和时间广播、并发对话、断线和重复导入。尚未双人实机验证，仍需核对对话归属、金币同步和读档。

进游戏后，房主选择 Host Co-op Sandbox，成员选择 Join Co-op Sandbox。游戏本体需另行安装。直接从助手下载时会核对 GitHub 附件的 SHA256，导入后清理临时包。

![联机房间](docs/screenshot-member.png)

## 经验和信使

默认经验为 1 倍。房主在「服务器设置」选择 1、2、3、5 或 10 倍，保存后重新开服。也可在服务器控制台输入 `coopchinese.xp_rate 3` 同时调到 3 倍，输入 `coopchinese.xp_rate 2 5` 将玩家与士兵分别调到 2 倍、5 倍，省略参数可查看当前值。只有房主需要改设置，调整后不必重发更新包。玩家技能仍受学习上限影响。个人设置保存在文档下的 Mount and Blade II Bannerlord/CoopData/CoopChinese.json。

按 N 进入百科，找到一名已知的领主或贵族，点「派遣信使」，回到陆地大地图等待抵达。可在模组选项的 Diplomacy 信使栏目调整时间和费用。若打算移除外交模组，请恢复到启用之前的存档副本。

[Diplomacy v1.5.7](https://github.com/DiplomacyTeam/Bannerlord.Diplomacy/releases/tag/v1.5.7) 由 DiplomacyTeam 及贡献者开发，源自 Katarn2000x 的 DiplomacyFixes。整合包内的 Diplomacy 保持原版文件，兼容修复由 CoopChinese 单独提供，遵循 [CC BY-NC-SA 4.0](https://creativecommons.org/licenses/by-nc-sa/4.0/)，限非商业用途。其他模组归各原作者所有。分享前请确认对应授权，尤其是 [Bannerlord Coop 许可](https://github.com/Bannerlord-Coop-Team/BannerlordCoop/blob/v0.1.9/LICENSE)。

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
