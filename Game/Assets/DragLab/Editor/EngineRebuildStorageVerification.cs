using System;
using UnityEditor;
using UnityEngine;
using DragLab.Runtime;

namespace DragLab.Editor
{
    /// <summary>Batch Editor entry point for selected-save migration and scoped rebuild verification.</summary>
    public static class EngineRebuildStorageVerification
    {
        public static void Run()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Run the rebuild storage checks in a separate batch Editor.");
            SqlitePluginSetup.Configure();
            EngineRebuildStorageChecks.Run();
        }
    }
}
