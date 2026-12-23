#if UNITY_EDITOR
using System;
using System.IO;
using System.Text;
using DragLab.Infrastructure;
using UnityEditor;
using UnityEngine;

namespace DragLab.Runtime
{
    internal static class Schema8IsolatedChecks
    {
        internal static void Run(string name, string title, string database, Action<string, Action<bool, string>> scenario)
        {
            string flag = "--draglab-s10c-" + name + "-run";
            var arguments = Environment.GetCommandLineArgs();
            int at = Array.IndexOf(arguments, flag);
            string run = at >= 0 && at + 1 < arguments.Length ? arguments[at + 1] : "";
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode ||
                !System.Text.RegularExpressions.Regex.IsMatch(run, @"\Aschema8-" + name + @"-[a-z0-9-]{1,42}\z"))
                throw new ArgumentException("Use the batch Editor with " + flag + " schema8-" + name + "-<id>.");
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S10C", run));
            if (Directory.Exists(root)) throw new IOException("Choose a fresh schema 8 fixture path.");
            Directory.CreateDirectory(root);

            int count = 0;
            var report = new StringBuilder("S10C_SCHEMA8_" + title + "\n");
            void Check(bool ok, string label)
            {
                if (!ok) throw new InvalidOperationException(label);
                count++;
                report.AppendLine("PASS|" + label);
            }
            try
            {
                SqliteStateStore.PrepareSelectedSchema8();
                scenario(Path.Combine(root, database), Check);
                report.AppendLine("RESULT|PASS|assertions=" + count);
            }
            catch (Exception error)
            {
                report.AppendLine("RESULT|FAIL|assertions=" + count).AppendLine(error.ToString());
                throw;
            }
            finally
            {
                RaceCheckpointStore.Retire(Path.Combine(root, database), false);
                SqliteStateStore.FailureInjection = null;
                SqliteStateStore.DrainBackups();
                SqliteStateStore.Invalidate();
                File.WriteAllText(Path.Combine(root, "verification.txt"), report.ToString(), new UTF8Encoding(false, true));
            }
        }
    }
}
#endif
