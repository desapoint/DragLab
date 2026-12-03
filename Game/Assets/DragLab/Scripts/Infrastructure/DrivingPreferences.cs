using System;
using System.IO;
using System.Linq;
using UnityEngine;
using DragLab.Domain;
namespace DragLab.Infrastructure
{
    internal static class DrivingPreferences
    {
        [Serializable] internal sealed class Data {public int version=1;public DriverSettings driving=new DriverSettings();public int difficulty=1;public bool reverseTouchShifting,onboardingComplete;}
        internal static string FilePath=>Path.Combine(Path.GetDirectoryName(ProfileStore.FilePath),"driving-settings.json");
        static string controlsPath;
        static bool reverseTouchShifting, appliedOnboardingComplete;
        internal static bool OnboardingComplete => PreferenceWriteLease.IsReadFenced
            ? appliedOnboardingComplete : Read(FilePath).onboardingComplete;
        internal static bool ReverseTouchShifting
        {
            get
            {
                if (!PreferenceWriteLease.IsReadFenced && controlsPath != FilePath) ReloadControls();
                return reverseTouchShifting;
            }
        }
        internal static void PublishControls(Data data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            SetControls(data, FilePath);
        }
        internal static void ReloadControls()
        {
            if(PreferenceWriteLease.IsReadFenced)return;
            ReloadControlsCore();
        }
        // Only recovery after resolving a real journal may bypass the read fence.
        internal static void ReloadControlsAfterRecovery() => ReloadControlsCore();
        static void ReloadControlsCore()
        {
            string path = FilePath;
            SetControls(Read(path), path);
        }
        static void SetControls(Data data, string path)
        {
            reverseTouchShifting = data.reverseTouchShifting;
            appliedOnboardingComplete = data.onboardingComplete;
            controlsPath = path;
        }
        internal static Data CreateData(DriverSettings driving,int difficulty,bool? reverse=null,bool? onboardingComplete=null)
        {
            var current = (reverse.HasValue && onboardingComplete.HasValue) || PreferenceWriteLease.IsReadFenced
                ? null : Read(FilePath);
            return new Data { driving = driving.Copy(), difficulty = difficulty,
                reverseTouchShifting = reverse ?? current?.reverseTouchShifting ?? reverseTouchShifting,
                onboardingComplete = onboardingComplete ?? current?.onboardingComplete ?? appliedOnboardingComplete };
        }
        internal static string Encode(Data data)=>JsonUtility.ToJson(data);
        internal static string Encode(DriverSettings driving,int difficulty,bool? reverse=null,bool? onboardingComplete=null)=>Encode(CreateData(driving,difficulty,reverse,onboardingComplete));
        static Data Read(string path)
        {
            if(!File.Exists(path))return new Data();var data=JsonUtility.FromJson<Data>(File.ReadAllText(path,System.Text.Encoding.UTF8));
            if(data==null||data.version!=1||data.driving==null||data.difficulty<0||data.difficulty>2)throw new NotSupportedException("Unsupported or invalid driving preferences; original preserved.");
            foreach(var field in typeof(DriverSettings).GetFields())if(field.FieldType.IsEnum&&!Enum.IsDefined(field.FieldType,field.GetValue(data.driving)))throw new InvalidDataException("Invalid saved driving setting.");return data;
        }
        internal static string AddToJson(string json,string path=null)
        {
            if (PreferenceWriteLease.IsReadFenced)
                throw new InvalidOperationException("Driving preferences cannot be loaded while a preference transaction is active.");
            var data = Read(path ?? FilePath);
            json="{"+string.Join(",",StateRows.Fields(json).Where(f=>f.Key!="driving"&&f.Key!="difficulty").Select(f=>StateRows.Quote(f.Key)+":"+f.Value))+"}";
            return json.Substring(0,json.Length-1)+",\"driving\":"+JsonUtility.ToJson(data.driving)+",\"difficulty\":"+data.difficulty+"}";
        }
        internal static void ApplyLoadedValues(PlayerProfile profile, string path = null)
        {
            if (PreferenceWriteLease.IsReadFenced)
                throw new InvalidOperationException("Driving preferences cannot be loaded while a preference transaction is active.");
            var data = Read(path ?? FilePath);
            profile.driving = data.driving;
            profile.difficulty = data.difficulty;
        }
        static void RequireNoWriterLease()
        {
            if(PreferenceWriteLease.IsHeld)throw new InvalidOperationException("Driving preferences cannot be written while a preference transaction is active.");
        }
        internal static void Ensure(PlayerProfile profile){RequireNoWriterLease();if(!File.Exists(FilePath))SqliteStateStore.AtomicText(FilePath,Encode(profile.driving,profile.difficulty));}
        internal static void SaveIfChanged(PlayerProfile profile){RequireNoWriterLease();string json=Encode(profile.driving,profile.difficulty);if(File.Exists(FilePath)){Read(FilePath);if(File.ReadAllText(FilePath,System.Text.Encoding.UTF8)==json)return;}SqliteStateStore.AtomicText(FilePath,json);}
    }
}
