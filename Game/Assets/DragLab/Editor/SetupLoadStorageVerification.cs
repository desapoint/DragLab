using System;
using System.IO;
using System.Text;
using UnityEngine;
using DragLab.Runtime;

namespace DragLab.Editor
{
    /// <summary>Isolated batch entry point for the S10b selected-owner setup-load storage checks.</summary>
    public static class SetupLoadStorageVerification
    {
        public static void RunStandalone()
        {
            Run(false);
        }

        public static void RunSchema8Standalone()
        {
            Run(true);
        }

        static void Run(bool schema8)
        {
            string[] args = Environment.GetCommandLineArgs();
            string flag = schema8 ? "--draglab-s10c-setup-load-storage-run" : "--draglab-s10b-setup-load-storage-run";
            int index = Array.IndexOf(args, flag);
            string run = index >= 0 && index + 1 < args.Length ? args[index + 1] : "";
            if (!Application.isBatchMode || UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode ||
                !run.StartsWith("setup-load-storage-", StringComparison.Ordinal) || run != Path.GetFileName(run) ||
                run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Provide a unique setup-load-storage-<run> with the S10b or S10c setup-load storage batch flag.");

            string phase = schema8 ? "S10C" : "S10B";
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/" + phase));
            string output = Path.GetFullPath(Path.Combine(root, run));
            if (!output.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || Directory.Exists(output))
                throw new IOException("Setup-load storage checks require a new run folder under reports/save-refactor/" + phase + ".");
            Directory.CreateDirectory(output);
            string result = Path.Combine(output, schema8 ? "setup-load-storage-schema8.txt" : "setup-load-storage.txt");
            var report = new StringBuilder("Unity " + Application.unityVersion + Environment.NewLine);
            try
            {
                if (schema8) SetupLoadStorageChecks.RunSchema8(output, report);
                else SetupLoadStorageChecks.RunStandalone(output, report);
            }
            catch (Exception error)
            {
                report.AppendLine("RESULT|FAIL");
                report.AppendLine(error.ToString());
                throw;
            }
            finally
            {
                File.WriteAllText(result, report.ToString(), new UTF8Encoding(false));
                Debug.Log(phase + " setup-load storage checks: " + output);
            }
        }
    }
}
