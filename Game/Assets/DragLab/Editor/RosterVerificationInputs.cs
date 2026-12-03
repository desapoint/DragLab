using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace DragLab.Editor
{
    internal static class RosterVerificationInputs
    {
        internal const string ManifestVariable = "DRAGLAB_ROSTER_VERIFICATION_MANIFEST";
        const string TextureRoot = "Assets/DragLab/Resources/Sprites/Vehicles/roster/";
        const string VehicleRoot = "Assets/DragLab/Resources/Data/Vehicles/";
        const string PanelPath = "Assets/DragLab/Resources/UI/NativePanel.asset";

        internal static (List<string> Textures, List<string> Vehicles, string Panel, string ReportDirectory) Read()
        {
            string manifest = Environment.GetEnvironmentVariable(ManifestVariable);
            if (string.IsNullOrWhiteSpace(manifest) || !Path.IsPathRooted(manifest) || !File.Exists(manifest))
                throw new InvalidOperationException("Roster input manifest missing. Use tools/Invoke-Unity.ps1 -Action RosterArtVerify or CarPreviewFilteringVerify.");

            string[] paths = File.ReadAllLines(manifest, Encoding.UTF8);
            var textures = new List<string>();
            var vehicles = new List<string>();
            string panel = null;
            var uniquePaths = new HashSet<string>(StringComparer.Ordinal);
            foreach (string path in paths)
            {
                if (path.Contains('\\') || Array.Exists(path.Split('/'), segment => segment is "" or "." or "..") ||
                    !uniquePaths.Add(path))
                    throw new InvalidDataException("Invalid or duplicate roster asset path: " + path);
                if (path.StartsWith(TextureRoot, StringComparison.Ordinal) && path.EndsWith(".png", StringComparison.Ordinal))
                    textures.Add(path);
                else if (path.StartsWith(VehicleRoot, StringComparison.Ordinal) && path.EndsWith(".asset", StringComparison.Ordinal))
                    vehicles.Add(path);
                else if (path == PanelPath)
                    panel = path;
                else
                    throw new InvalidDataException("Unexpected roster asset path: " + path);
            }
            if (textures.Count == 0) throw new InvalidDataException("Roster texture manifest is empty.");
            return (textures, vehicles, panel, Path.GetDirectoryName(manifest));
        }
    }
}
