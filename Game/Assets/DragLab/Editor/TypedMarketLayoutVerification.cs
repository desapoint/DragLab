using System;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;
using DragLab.Runtime;

namespace DragLab.Editor
{
    /// <summary>Isolated batch entry point for the S10c detached typed market-layout matrix.</summary>
    public static class TypedMarketLayoutVerification
    {
        public static void RunStandalone()
        {
            string[] args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, "--draglab-s10c-typed-market-layout-run");
            string run = index >= 0 && index + 1 < args.Length ? args[index + 1] : "";
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode ||
                !run.StartsWith("typed-market-layout-", StringComparison.Ordinal) || run != Path.GetFileName(run) ||
                run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Provide a unique --draglab-s10c-typed-market-layout-run typed-market-layout-<run> in the batch Editor.");

            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S10C"));
            string output = Path.GetFullPath(Path.Combine(root, run));
            if (!output.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || Directory.Exists(output))
                throw new IOException("Typed market-layout checks require a fresh run folder under reports/save-refactor/S10C.");
            Directory.CreateDirectory(output);
            var report = new StringBuilder("Unity " + Application.unityVersion + Environment.NewLine);
            TypedMarketLayoutChecks.RunStandalone(output, report);
            Debug.Log("S10c typed market-layout verification report: " + Path.Combine(output, "verification.txt"));
        }
    }
}
