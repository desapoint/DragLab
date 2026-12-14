#if UNITY_EDITOR
using System;
using System.IO;
using System.Text;
using DragLab.Runtime;
using UnityEditor;
using UnityEngine;

namespace DragLab.Editor
{
    public static class Schema8VehiclePurchaseMigrationVerification
    {
        const string RunFlag = "--draglab-s10c-schema8-migration-run";
        const string Prefix = "schema8-migration-";
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        public static void RunStandalone()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Schema-8 migration verification requires batch Editor outside Play Mode.");
            var args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, RunFlag);
            string run = index >= 0 && index + 1 < args.Length ? args[index + 1] : string.Empty;
            if (!run.StartsWith(Prefix, StringComparison.Ordinal) || run.Length <= Prefix.Length || run != Path.GetFileName(run)
                || run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Provide a unique " + RunFlag + " " + Prefix + "<run>.");

            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../.."));
            string reportRoot = Path.GetFullPath(Path.Combine(root, "reports/save-refactor/S10C"));
            string output = Path.GetFullPath(Path.Combine(reportRoot, run));
            if (!output.StartsWith(reportRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Migration output escaped reports/save-refactor/S10C.");
            if (Directory.Exists(output)) throw new IOException("Refusing to reuse an existing migration run directory.");
            Directory.CreateDirectory(output);
            var report = new StringBuilder();
            try { Schema8VehiclePurchaseMigrationChecks.RunStandalone(output, report); }
            finally
            {
                string verification = Path.Combine(output, "verification.txt");
                if (!File.Exists(verification)) File.WriteAllText(verification, report.ToString(), Utf8);
            }
        }
    }
}
#endif
