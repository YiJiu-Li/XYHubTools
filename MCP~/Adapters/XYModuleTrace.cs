// Optional. Copy once into a shared *runtime* assembly in a test checkout.
// Guard the field and each call with UNITY_EDITOR. No dependency on the Editor assembly.
#if UNITY_EDITOR
using System;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using UnityEngine;

namespace XY.Bridge.Diagnostics
{
    public sealed class XYModuleTrace
    {
        const string SinkKey = "Framework.XYEditor.Bridge.Trace.v1";
        readonly object session;

        static object Send(string op, object token, string subject, string key, string value,
            string file, string member, int line)
        {
            try
            {
                var sink = AppDomain.CurrentDomain.GetData(SinkKey)
                    as Func<string, object, string, string, string, string, string, int, object>;
                if (sink == null || (op != "enter" && token == null)) return null;
                return sink(op, token, subject, key, value, file, member, line);
            }
            catch (Exception) { return null; } // A missing or older Bridge must not abort a business callback.
        }

        public XYModuleTrace(string moduleInstance, GameObject root = null,
            [CallerFilePath] string file = "", [CallerMemberName] string member = "", [CallerLineNumber] int line = 0)
        {
            session = Send("enter", null, moduleInstance, "", "", file, member, line);
            if (session != null && root)
                Send("watch", Tuple.Create(session, root), "", "", "", file, member, line);
        }

        public void Exit([CallerFilePath] string file = "", [CallerMemberName] string member = "",
            [CallerLineNumber] int line = 0) => Send("exit", session, "", "", "", file, member, line);

        public void Cleanup([CallerFilePath] string file = "", [CallerMemberName] string member = "",
            [CallerLineNumber] int line = 0) => Send("cleanup", session, "", "", "", file, member, line);

        public Request Begin(string operation, string resourceKey, [CallerFilePath] string file = "",
            [CallerMemberName] string member = "", [CallerLineNumber] int line = 0)
            => new Request(Send("start", session, operation, "", resourceKey, file, member, line));

        public sealed class Request
        {
            readonly object token;
            internal Request(object token) { this.token = token; }

            // Optional Task wrapper. For UniTask/native callbacks call Complete at the original await/callback.
            public async Task<T> Run<T>(Func<Task<T>> load, [CallerFilePath] string file = "",
                [CallerMemberName] string member = "", [CallerLineNumber] int line = 0)
            {
                try
                {
                    T result = await load();
                    Complete("returned", file, member, line);
                    return result;
                }
                catch (OperationCanceledException) { Complete("canceled", file, member, line); throw; }
                catch (Exception) { Complete("faulted", file, member, line); throw; }
            }

            public void Complete(string outcome, [CallerFilePath] string file = "",
                [CallerMemberName] string member = "", [CallerLineNumber] int line = 0)
                => Send("complete", token, "", "", outcome, file, member, line);

            // Call only after the real setter and successful readback. Never infer a write from a load.
            public void Written(string target, string property, string observedValue,
                [CallerFilePath] string file = "", [CallerMemberName] string member = "", [CallerLineNumber] int line = 0)
                => Send("write", token, target, property, observedValue, file, member, line);
        }
    }
}
#endif
