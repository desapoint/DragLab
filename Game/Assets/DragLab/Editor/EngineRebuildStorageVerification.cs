using System;
using UnityEditor;
using UnityEngine;
using DragLab.Runtime;

namespace DragLab.Editor
{
    /// <summary>Batch Editor entry point for the focused S09c selected-save migration checks.</summary>
    public static class EngineRebuildStorageVerification
    {
        public static void Run()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Run S09c rebuild migration checks in a separate batch Editor.");
            SqlitePluginSetup.Configure();
            EngineRebuildStorageChecks.Run();
        }
    }
}
