using System;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;
using DragLab.Runtime;

namespace DragLab.Editor
{
    /// <summary>Isolated batch entry point for the S10c listing and transfer characterization.</summary>
    public static class VehiclePurchaseVerification
    {
        public static void RunStandalone()
        {
            string[] args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, "--draglab-s10c-vehicle-purchase-run");
            string run = index >= 0 && index + 1 < args.Length ? args[index + 1] : "";
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode ||
                !run.StartsWith("vehicle-purchase-", StringComparison.Ordinal) || run != Path.GetFileName(run) ||
                run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Provide a unique --draglab-s10c-vehicle-purchase-run vehicle-purchase-<run> in the batch Editor.");

            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S10C"));
            string output = Path.GetFullPath(Path.Combine(root, run));
            if (!output.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || Directory.Exists(output))
                throw new IOException("S10c vehicle-purchase checks require a fresh run folder under reports/save-refactor/S10C.");
            Directory.CreateDirectory(output);
            var report = new StringBuilder("Unity " + Application.unityVersion + Environment.NewLine);
            VehiclePurchaseChecks.RunStandalone(output, report);
            Debug.Log("S10c vehicle-purchase verification report: " + Path.Combine(output, "verification.txt"));
        }
    }
}
