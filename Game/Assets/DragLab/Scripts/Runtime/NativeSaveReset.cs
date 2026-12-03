using System;
using UnityEngine.UIElements;

namespace DragLab.Runtime
{
    internal sealed partial class NativeMenuShell
    {
        internal void ShowIncompatibleSaveDialog(string status, Action retry = null)
        {
            root.RemoveFromClassList("hidden");
            bool canReset = retry == null;
            OpenDialog(canReset ? "Save reset required" : "Save unavailable",
                canReset
                    ? "The current save could not be loaded. Starting a new game archives the previous save files."
                    : "The save directory could not be opened. Retry once it is available.",
                canReset ? new[]
                {
                    new DialogAction("Reset and start new game", () =>
                    {
                        if(!game.ResetIncompatibleSave(out var error))
                        {
                            var notice = root.Q<Label>("saveResetError");
                            if(notice != null) notice.text = error;
                        }
                    }, true)
                } : new[] { new DialogAction("Retry", retry, true) },
                populate:content =>
                {
                    if(!string.IsNullOrEmpty(status))
                    {
                        var diagnostic = new Label(status) { name="saveResetDetails" };
                        diagnostic.AddToClassList("car-warning");
                        content.Add(diagnostic);
                    }
                    var failure = new Label { name="saveResetError", enableRichText=false };
                    failure.AddToClassList("car-critical");
                    content.Add(failure);
                });
            // It must be impossible to dismiss this modal while the save is blocked.
            var close = root.Q<Button>("modalClose");
            close.SetEnabled(false);
            close.AddToClassList("hidden");
            root.Q("navBar").SetEnabled(false);
        }
    }
}
