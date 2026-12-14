# 卡拉迪亚联机助手（CalradiaLink）

骑马与砍杀 2（Mount & Blade II: Bannerlord）朋友联机小工具。和 [Bannerlord Coop](https://github.com/Bannerlord-Coop-Team/BannerlordCoop) 配合，几个朋友在同一个沙盒世界里各玩各的角色。

![成员看到的界面：房主开好了服务器、加了新模组](docs/screenshot-member.png)

## 它能做什么

- **一键装 Coop**：从 Coop 官方发布页下载并校验 SHA256，装好前置检查。
- **Coop 房间状态**：房主开好服务器，成员的助手马上变绿、弹通知，显示直连地址，Coop 密码一键复制。
- **连通道**：内置组网（EasyTier）把大家放进同一个虚拟局域网，游戏里「Direct」填 `10.126.126.1` 就能进；也支持 Steam P2P。助手自动放行防火墙。
- **一起加模组**：房主装了新模组，助手会提醒「加进整合包并发布」；成员那边马上弹通知，写清楚新加了什么、要下多少，一键同步。成员也能把自己的模组提交给房主。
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

## 下载

到 **[Releases](https://github.com/Haitang47/CalradiaLink/releases)** 下载 `CalradiaLink-v*.zip`，解压到任意文件夹，运行 `CalradiaLink.exe`。
Windows 弹出「Windows 已保护你的电脑」时，点「更多信息」→「仍要运行」（助手没有数字签名）。

国内打不开 GitHub 的话，让已经下好的朋友用微信 / QQ 直接发这个压缩包（约 13 MB）。

## 三分钟上手

**房主**
1. 「联机」页：身份选「我开房」，定一个房间名和房间密码发给朋友，点「连接」。
2. 「启动游戏」页：点「Coop 联机」（没装 Coop 会一键安装），再到「整合包」页点「发布整合包」。
3. 启动游戏 → 主菜单选 **「沙盒」**（别选「战役」）建角色 → 进大地图存档 → 回主菜单「Host Co-op Sandbox」→ Host。

**成员**
1. 「联机」页：身份选「我加入」，房间名、密码、联机方式和房主一样，点「连接」。
2. 顶上提示要同步就点「一键同步」；点「获取 / 更新 Coop…」装 Coop。
3. 「Coop 房间」变绿后启动游戏 →「Join Co-op Sandbox」→「Direct」填 `10.126.126.1`（或在「Steam Lobbies」找房主）→ 粘贴密码。

![房主的整合包页：发现新装的模组](docs/screenshot-host.png)

## 说明

- 助手**不包含** Bannerlord Coop 的任何文件。Coop 由 Bannerlord Coop 团队开发，它的许可证不允许别人转发或修改，助手只从它的官方渠道下载，也只读取 Coop 服务器进程的启动参数来显示房间状态。
- 发布包里带了 [EasyTier](https://github.com/EasyTier/EasyTier)（LGPL-3.0），许可证见 `easytier/LICENSE-EasyTier.txt`。
- 和 TaleWorlds、Bannerlord Coop 团队都没有关系。

## 自己编译

需要 Visual Studio 2022（用它的 Roslyn 编译器）和 .NET Framework 4.7.1 引用程序集：

```powershell
.\build.ps1          # 输出 dist\CalradiaLink.exe
.\build.ps1 -Test    # 同时编译测试程序 testbin\Harness.exe
```

从源码编译的版本不带 EasyTier，用内置组网时点「下载组网组件」即可。
