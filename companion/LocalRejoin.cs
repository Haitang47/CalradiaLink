using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CoopChinese
{
    // The launch request is process-local and single-use. Normal games and servers never join.
    internal sealed class LocalRejoin
    {
        const string Marker = "CALRADIALINK_LOCAL_JOIN_V1";
        const string Prefix = "CalradiaLink.LocalJoin.";
        readonly Stopwatch lifetime = Stopwatch.StartNew();
        readonly string id;
        Task<Invitation> pending;
        bool finished;

        private LocalRejoin(string id) { this.id = id; }

        internal static LocalRejoin TakeRequest()
        {
            string marker = Environment.GetEnvironmentVariable(Marker);
            if (string.IsNullOrEmpty(marker)) return null;
            Environment.SetEnvironmentVariable(Marker, null);
            if (!Guid.TryParseExact(marker, "N", out _) ||
                Environment.GetCommandLineArgs().Any(x => x.Equals("/server", StringComparison.OrdinalIgnoreCase) ||
                    x.Equals("/autoconnect", StringComparison.OrdinalIgnoreCase))) return null;
            return new LocalRejoin(marker);
        }

        internal static Type Resolve(string name)
        {
            var game = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(x => x.GetName().Name == "GameInterface");
            return game?.GetType("GameInterface.Services." + name);
        }

        // Use exactly the same direct join path as the in-game menu, including local Steam invites.
        internal static void Connect(Type menu, string password)
        {
            using (var vm = (IDisposable)Activator.CreateInstance(menu))
            {
                menu.GetProperty("Ip").SetValue(vm, "127.0.0.1:4200");
                menu.GetProperty("Password").SetValue(vm, password);
                menu.GetMethod("ActionConnect", Type.EmptyTypes).Invoke(vm, null);
            }
        }

        public bool Tick(Action<string> log)
        {
            if (finished) return true;
            try
            {
                if (pending == null && lifetime.Elapsed.TotalMinutes >= 3) return true;
                bool ready = Resolve("GameState.GameStateQuery")?.GetProperty("IsAtMainMenu")?.GetValue(null) as bool? == true;
                if (pending == null)
                {
                    if (ready) pending = Task.Run(() => Receive(id));
                    return false;
                }
                if (!pending.IsCompleted) return false;
                finished = true;
                using (var invite = pending.GetAwaiter().GetResult())
                {
                    if (ready && invite != null)
                    {
                        Connect(Resolve("UI.CoopConnectMenuVM"), invite.Value);
                        invite.Acknowledge();
                        log("已请求加入本机联机服务器");
                    }
                }
            }
            catch (Exception ex) { log("本机重连未完成，请从主菜单直接连接。" + ex.GetType().Name); }
            return true;
        }

        internal sealed class Invitation : IDisposable
        {
            readonly NamedPipeClientStream pipe;
            readonly Timer timer;
            internal readonly string Value;
            internal Invitation(NamedPipeClientStream pipe, Timer timer, string value)
            {
                this.pipe = pipe;
                this.timer = timer;
                Value = value;
            }
            internal void Acknowledge() { pipe.WriteByte(1); pipe.Flush(); }
            public void Dispose() { timer.Dispose(); pipe.Dispose(); }
        }

        internal static Invitation Receive(string id)
        {
            var pipe = new NamedPipeClientStream(".", Prefix + id, PipeDirection.InOut,
                PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            var timer = new Timer(_ => pipe.Dispose(), null, 12000, Timeout.Infinite);
            try
            {
                pipe.Connect(2500);
                using (var reader = new BinaryReader(pipe, Encoding.UTF8, true))
                {
                    int length = reader.ReadInt32();
                    if (length < 0 || length > 256) throw new InvalidDataException();
                    byte[] bytes = reader.ReadBytes(length);
                    if (bytes.Length != length) throw new EndOfStreamException();
                    return new Invitation(pipe, timer, Encoding.UTF8.GetString(bytes));
                }
            }
            catch
            {
                timer.Dispose();
                pipe.Dispose();
                return null;
            }
        }
    }
}
