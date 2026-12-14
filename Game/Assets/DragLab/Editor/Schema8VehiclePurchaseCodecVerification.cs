#if UNITY_EDITOR
using System;
using System.IO;
using System.Text;
using DragLab.Runtime;
using UnityEditor;
using UnityEngine;

namespace DragLab.Editor
{
    public static class Schema8VehiclePurchaseCodecVerification
    {
        const string RunFlag = "--draglab-s10c-schema8-codec-run";
        const string Prefix = "schema8-vehicle-codec-";
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        public static void RunStandalone()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Schema-8 vehicle codec verification requires batch Editor outside Play Mode.");
            var args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, RunFlag);
            string run = index >= 0 && index + 1 < args.Length ? args[index + 1] : string.Empty;
            if (!run.StartsWith(Prefix, StringComparison.Ordinal) || run.Length <= Prefix.Length || run != Path.GetFileName(run)
                || run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Provide a unique " + RunFlag + " " + Prefix + "<run>.");

            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../.."));
            string output = Path.GetFullPath(Path.Combine(root, "reports/save-refactor/S10C", run));
            if (!output.StartsWith(Path.GetFullPath(Path.Combine(root, "reports/save-refactor/S10C")) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Codec output escaped its report directory.");
            if (Directory.Exists(output)) throw new IOException("Refusing to reuse an existing codec run directory.");
            Directory.CreateDirectory(output);
            string verification = Path.Combine(output, "verification.txt");
            if (File.Exists(verification)) throw new IOException("A codec verification run may not overwrite existing evidence.");
            var report = new StringBuilder();
            report.AppendLine("run=" + run);
            try { Schema8VehiclePurchaseCodecChecks.RunStandalone(output, report); }
            finally
            {
                if (!File.Exists(verification)) File.WriteAllText(verification, report.ToString(), Utf8);
            }
        }
    }
}
#endif
