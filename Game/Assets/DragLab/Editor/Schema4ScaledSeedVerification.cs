using System;
using UnityEditor;
using UnityEngine;
using DragLab.Runtime;

namespace DragLab.Editor
{
    /// <summary>Batch Editor entry point for isolated S07 scaled schema-4 seed creation.</summary>
    public static class Schema4ScaledSeedVerification
    {
        public static void Run()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Use a separate batch Editor outside Play Mode.");
            SqlitePluginSetup.Configure();
            Schema4ScaledSeedBuilder.RunStandalone();
        }
    }
}
