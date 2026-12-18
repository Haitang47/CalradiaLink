# 房主本机重连

`LocalRejoin.cs` 编进 CoopChinese v1.3.4。助手只编译 `src/ClientRejoin.cs`，测试程序会同时编译两端。游戏端在现有的 CoopChinese v1.3.0 基础上增加以下调用，保留原有的经验倍率与家族上限逻辑。

在 SubModule 类中保留一个请求字段。

```csharp
private LocalRejoin localRejoin;
```

在 OnSubModuleLoad 调用基类后取出一次请求。

```csharp
try { localRejoin = LocalRejoin.TakeRequest(); }
catch { Zh.Log("未能读取重连请求，保留手动加入。"); }
```

在 OnApplicationTick 现有的每 0.5 秒检查处执行连接。游戏主线程负责主菜单操作，管道读取由后台任务执行。

```csharp
if (localRejoin != null && localRejoin.Tick(Zh.Log)) localRejoin = null;
```

仅助手重开的本地客户端会收到一次性管道名称。助手核对进程和服务器状态后才传入本局密码。客户端向 Coop 菜单发出请求后回执，最终入服结果由游戏显示。普通启动、服务器进程和原生自动连接流程不会取用此连接请求。

在 Windows 上运行 `build.ps1 -Test` 后，可以用 `testbin\Harness.exe <测试目录> <游戏目录> --rejoin-only` 检查两端通信和战场日志解析。测试使用模拟的菜单和两个独立进程，不开启游戏。
