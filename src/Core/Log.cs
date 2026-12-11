using System.Collections.Generic;
using UnityEngine;

namespace Crucible.Core
{
    // Player.log lines "[Crucible.<Part>] msg". Safe from any thread.
    public static class Log
    {
        public const string Prefix = "[Crucible";
        static readonly Dictionary<string, int> errors = new Dictionary<string, int>();

        public static void Info(string part, string msg) { Debug.Log(Line(part, msg)); }
        public static void Warn(string part, string msg) { Debug.LogWarning(Line(part, msg)); }

        public static void Error(string part, string msg)
        {
            lock (errors) { errors.TryGetValue(part ?? "", out int n); errors[part ?? ""] = n + 1; }
            Debug.LogError(Line(part, msg));
        }

        // Errors logged per part so far (Status tab).
        public static Dictionary<string, int> ErrorCounts()
        {
            lock (errors) return new Dictionary<string, int>(errors);
        }

        static string Line(string part, string msg) =>
            string.IsNullOrEmpty(part) ? Prefix + "] " + msg : Prefix + "." + part + "] " + msg;
    }
}
