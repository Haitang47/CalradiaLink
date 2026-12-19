using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace CalradiaLink
{
    internal enum JoinMode { Native, Companion, Manual }

    // Only a new local client is started. Do not edit LauncherData or reuse any host options.
    internal static class ClientRejoin
    {
        internal const string RequestId = "CALRADIALINK_LOCAL_JOIN_V1";
        internal const string PipePrefix = "CalradiaLink.LocalJoin.";
        internal const string Endpoint = "127.0.0.1:4200";
        internal static string[] ParseModules(string token)
        {
            const string prefix = "_MODULES_*", suffix = "*_MODULES_";
            if (token == null || token.Length <= prefix.Length + suffix.Length ||
                !token.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                !token.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return Array.Empty<string>();
            var order = token.Substring(prefix.Length, token.Length - prefix.Length - suffix.Length).Split('*');
            if (!order.Contains("Coop", StringComparer.OrdinalIgnoreCase) ||
                !order.Contains("Native", StringComparer.OrdinalIgnoreCase) ||
                order.Distinct(StringComparer.OrdinalIgnoreCase).Count() != order.Length ||
                order.Any(id => id.Length == 0 || id == "." || id == ".." ||
                    id.Any(c => !char.IsLetterOrDigit(c) && c != '.' && c != '_' && c != '-')))
                return Array.Empty<string>();
            return order;
        }

        internal static JoinMode Mode(CoopServerState server, ModuleIndex modules)
        {
            var patch = modules?.Find("CoopChinese");
            if (server.Modules.Contains("CoopChinese", StringComparer.OrdinalIgnoreCase) &&
                patch != null && CoopSupport.CompareVersion(patch.Version, "1.3.4") >= 0)
                return JoinMode.Companion;
            return !server.InProcess && string.IsNullOrEmpty(server.Password) ? JoinMode.Native : JoinMode.Manual;
        }

        internal static ProcessStartInfo Prepare(GameInfo game, CoopServerState server, JoinMode mode)
        {
            if (!server.CanReopen || !ParseModules("_MODULES_*" + string.Join("*", server.Modules) + "*_MODULES_").SequenceEqual(server.Modules))
                throw new InvalidOperationException("服务器未就绪，或客户端、启动器还在运行。");
            var args = GameLauncher.Args(server.Modules);
            if (mode == JoinMode.Native) args += " /autoconnect " + Endpoint;
            return GameLauncher.Prepare(game, Path.Combine(game.BinDir, "Bannerlord.exe"), args);
        }

        internal static async Task<string> Start(GameInfo game, int expectedPid, string directPassword = null)
        {
            var server = CoopServerProbe.Find(game);
            if (server == null || server.Pid != expectedPid || !server.CanReopen)
                return "窗口状态已变化，请等助手重新检测。没有启动新窗口。";
            var index = ModuleScanner.Scan(game);
            foreach (var id in server.Modules)
                if (index.Find(id) == null) return "缺少服务器正在使用的模组 " + id + "，未启动。";
            var mode = Mode(server, index);
            if (server.InProcess && mode == JoinMode.Companion && directPassword == null)
                return "请确认这局的 Coop 密码后再重连。";
            var start = Prepare(game, server, mode);
            if (GameLauncher.IsRunning(game, expectedPid) || !CoopServerProbe.UdpPorts(expectedPid).Contains(CoopSupport.DirectPort))
                return "服务器或客户端状态已变化，请稍后再试。";
            if (mode != JoinMode.Companion)
            {
                using (var client = Process.Start(start))
                    if (client == null) throw new InvalidOperationException("客户端未启动");
                return mode == JoinMode.Native ? "客户端已启动，正在直连本机服务器。" :
                    "客户端已启动。旧版中文补丁需要手动加入，选择「加入联机沙盒 → 直接连接」，填 " + Endpoint + " 和 Coop 密码。";
            }
            bool requested = await StartWithBridge(start, () => {
                var current = CoopServerProbe.Find(game);
                if (current == null || !current.Ready || current.Pid != expectedPid ||
                    current.InProcess != server.InProcess || !current.Modules.SequenceEqual(server.Modules)) return null;
                return current.InProcess ? directPassword : current.Password ?? "";
            }, TimeSpan.FromMinutes(3));
            return requested ? "已请求重连本机服务器，进度请看游戏窗口。" :
                "未确认重连。若已回到主菜单，请用「加入联机沙盒 → 直接连接」加入 " + Endpoint + "。";
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint clientPid);

        // One attempt per child. No password on the command line, clipboard, disk or in the environment.
        internal static async Task<bool> StartWithBridge(ProcessStartInfo start, Func<string> password, TimeSpan timeout)
        {
            var id = Guid.NewGuid().ToString("N");
            var acl = new PipeSecurity();
            using (var me = WindowsIdentity.GetCurrent())
                acl.AddAccessRule(new PipeAccessRule(me.User, PipeAccessRights.FullControl, AccessControlType.Allow));
            start.EnvironmentVariables[RequestId] = id;
            using (var pipe = new NamedPipeServerStream(PipePrefix + id, PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 512, 512, acl))
            using (var client = Process.Start(start))
            {
                if (client == null) throw new InvalidOperationException("客户端未启动");
                var exited = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                client.Exited += (s, e) => exited.TrySetResult(true);
                client.EnableRaisingEvents = true;
                var limit = Task.Delay(timeout);
                var connected = pipe.WaitForConnectionAsync();
                if (await Task.WhenAny(connected, exited.Task, limit) != connected) return false;
                await connected;
                if (client.HasExited || !GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint peer) || peer != client.Id)
                    return false;
                var value = password();
                if (value == null) return false;
                var bytes = Encoding.UTF8.GetBytes(value);
                if (bytes.Length > 256) return false;
                using (var writer = new BinaryWriter(pipe, Encoding.UTF8, true))
                {
                    writer.Write(bytes.Length);
                    writer.Write(bytes);
                    writer.Flush();
                }
                var ack = new byte[1];
                var read = pipe.ReadAsync(ack, 0, 1);
                return await Task.WhenAny(read, exited.Task, limit) == read && await read == 1 && ack[0] == 1;
            }
        }
    }
}
