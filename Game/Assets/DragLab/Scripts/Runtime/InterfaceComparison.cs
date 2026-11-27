using System.Collections.Generic;

namespace DragLab.Runtime
{
    // Development fixtures can still select a presentation directly.
    internal static class InterfaceComparison
    {
        static readonly HashSet<string> replacementRoutes = new HashSet<string> { "Garage", "Settings", "Parts", "Tuning", "Race setup", "Business", "Recovery", "Stats" };
        static bool NativeOnly(string route)=>NativeMobile.Touch&&(NativeMenuShell.Supports(route)||NativeRaceHud.Supports(route)||NativeRaceResults.Supports(route));
        internal static bool IsReplacement(string route) => NativeOnly(route)||replacementRoutes.Contains(route);
        internal static void SetReplacement(string route, bool enabled)
        { if(NativeOnly(route))return;if (enabled) replacementRoutes.Add(route); else replacementRoutes.Remove(route); }
    }
}
