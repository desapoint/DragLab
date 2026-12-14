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
            string[] args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, "--draglab-s10b-setup-load-storage-run");
            string run = index >= 0 && index + 1 < args.Length ? args[index + 1] : "";
            if (!Application.isBatchMode || UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode ||
                !run.StartsWith("setup-load-storage-", StringComparison.Ordinal) || run != Path.GetFileName(run) ||
                run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Provide a unique --draglab-s10b-setup-load-storage-run setup-load-storage-<run> in the batch Editor.");

            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S10B"));
            string output = Path.GetFullPath(Path.Combine(root, run));
            if (!output.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || Directory.Exists(output))
                throw new IOException("S10b setup-load storage checks require a new run folder under reports/save-refactor/S10B.");
            Directory.CreateDirectory(output);
            string result = Path.Combine(output, "setup-load-storage.txt");
            var report = new StringBuilder("Unity " + Application.unityVersion + Environment.NewLine);
            try
            {
                SetupLoadStorageChecks.RunStandalone(output, report);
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
                Debug.Log("S10b setup-load storage checks: " + output);
            }
        }
    }
}
