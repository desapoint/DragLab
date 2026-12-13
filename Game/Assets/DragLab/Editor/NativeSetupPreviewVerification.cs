using System;
using System.IO;
using System.Text;
using UnityEngine;
using DragLab.Data;
using DragLab.Runtime;

namespace DragLab.Editor
{
    public static class NativeSetupPreviewVerification
    {
        public static void Run()
        {
            string[] args=Environment.GetCommandLineArgs();
            string folder=OutputFolder(args);
            bool projectionOnly=Array.IndexOf(args,"--draglab-s10b-setup-preview-projection-only")>=0;
            if(projectionOnly&&Array.IndexOf(args,"--draglab-s10b-setup-preview-run")<0)
                throw new ArgumentException("The projection-only suite requires an isolated S10b report.");

            var log=new StringBuilder();
            int checks=0;
            var vehicles=Resources.LoadAll<VehicleDefinition>("Data/Vehicles");
            void Check(bool ok,string label)
            {
                if(!ok)throw new InvalidOperationException(label);
                checks++;
                log.AppendLine("PASS: "+label);
                if(checks<=8)Debug.Log(label);
                if(checks%100==0)Debug.Log("Setup preview verification completed "+checks+" checks.");
            }
            Debug.Log("Checking setup projections for "+vehicles.Length+" vehicles.");
            NativeSetupPreviewChecks.Run(vehicles,Check);
            if(!projectionOnly)
            {
                Debug.Log("Checking setup load confirmation and durable transaction behavior.");
                NativeSetupPreviewChecks.LoadChecks(vehicles,Check);
            }
            Directory.CreateDirectory(folder);
            string result=Path.Combine(folder,"preview-verification.txt");
            log.AppendLine(projectionOnly?"Suite: projection":"Suite: projection and load");
            log.AppendLine("Cars: "+vehicles.Length+"; checks: "+checks+"; failures: 0");File.WriteAllText(result,log.ToString(),new UTF8Encoding(false));
            Debug.Log("Setup preview verification passed: "+checks+" checks.");
            Debug.Log("Setup preview verification report: "+result);
        }

        static string OutputFolder(string[] args)
        {
            string reports=Path.GetFullPath(Path.Combine(Application.dataPath,"../../reports"));
            int index=Array.IndexOf(args,"--draglab-s10b-setup-preview-run");
            if(index<0)return Path.Combine(reports,"setup-library");

            string run=index+1<args.Length?args[index+1]:"";
            if(!run.StartsWith("setup-preview-",StringComparison.Ordinal)||run!=Path.GetFileName(run)||
                run.IndexOfAny(Path.GetInvalidFileNameChars())>=0)
                throw new ArgumentException("Provide a unique --draglab-s10b-setup-preview-run setup-preview-<run>.");

            string folder=Path.Combine(reports,"save-refactor","S10B",run);
            if(File.Exists(Path.Combine(folder,"preview-verification.txt")))
                throw new IOException("Setup preview verification requires a fresh report folder: "+folder);
            return folder;
        }
    }
}
