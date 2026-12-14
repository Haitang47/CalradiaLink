# 卡拉迪亚联机助手（CalradiaLink）

骑马与砍杀 2（Mount & Blade II: Bannerlord）朋友联机小工具：

- 一键安装 / 更新 [Bannerlord Coop](https://github.com/Bannerlord-Coop-Team/BannerlordCoop) 联机模组（从官方发布页下载并校验 SHA256）
- 「Coop 联机 / 单机模组」一键切换：切到联机前记住你原来的模组勾选，切回来原样恢复
- 房主发布整合包，成员一键同步模组；成员也能把自己的模组提交给房主
- 内置组网（EasyTier）和 Steam P2P，用来同步模组和直连
- Coop 界面中英对照（游戏本身选「简体中文」就是中文，只有 Coop 自己的界面是英文）

## 下载

到右边的 **Releases** 下载 `CalradiaLink-v*.zip`，解压到任意文件夹，运行 `CalradiaLink.exe`。
Windows 弹出「Windows 已保护你的电脑」时，点「更多信息」→「仍要运行」（助手没有数字签名）。

国内打不开 GitHub 的话，让已经下好的朋友用微信 / QQ 直接发这个压缩包（约 13 MB）。

## 朋友第一次用（Coop 联机）

1. 在 Steam 装好骑砍 2，版本要和房主一样（助手顶上会显示版本，目前是 v1.5.7）。
2. 解压助手，打开 `CalradiaLink.exe`，它会自动找到游戏。
3. 点「③ 启动游戏」→ 顶上点「Coop 联机」→ 选「从官方发布页下载安装」。
   国内下不动就选「打开创意工坊页面」，在 Steam 里订阅 Coop。
4. 点「启动骑砍2」→ 主菜单点「Join Co-op Sandbox」→ 在「Steam Lobbies」里找到房主的房间 → 输入房主给的密码 → 加入。
5. 第一次加入会让你建自己的角色，建完就进到房主的世界里。
6. 玩完回助手点「单机模组」，你原来的模组勾选原样恢复。

## 房主开房

1. 助手里点「Coop 联机」，再点「启动骑砍2」。
2. 主菜单选 **「沙盒」**（别选「战役」，战役存档不能开房）→ 建角色 → 进大地图后存档 → 回主菜单。
3. 点「Host Co-op Sandbox」→ 选刚才的存档 → 选谁能看到房间（Friends Only = 只有 Steam 好友）→ 可设密码 → Host。
4. 会多开一个低分辨率的服务器窗口，玩的时候别关；如果弹出「Safe Mode」窗口，点「否」。
5. 结束前按 Esc 存档。所有人的角色都存在房主电脑上：存档旁边同名的 `.json` 按 Steam 账号记录每个人的角色，备份时和 `.sav` 一起拷。

更多说明见压缩包里的 `使用说明.txt`。

## 说明

- 助手**不包含** Bannerlord Coop 的任何文件。Coop 由 Bannerlord Coop 团队开发，它的许可证不允许别人转发或修改，助手只从它的官方渠道下载。
- 发布包里带了 [EasyTier](https://github.com/EasyTier/EasyTier)（LGPL-3.0），许可证见 `easytier/LICENSE-EasyTier.txt`。
- 和 TaleWorlds、Bannerlord Coop 团队都没有关系。

## 自己编译

需要 Visual Studio 2022（用它的 Roslyn 编译器）和 .NET Framework 4.7.1 引用程序集：

```powershell
.\build.ps1          # 输出 dist\CalradiaLink.exe
.\build.ps1 -Test    # 同时编译测试程序 testbin\Harness.exe
```

从源码编译的版本不带 EasyTier，用内置组网时点「下载组网组件」即可。
