using System;
using System.IO;
using DragLab.Domain;

namespace DragLab.Infrastructure
{
    /// <summary>Explicit version-1 storage codec for one owner's active Tune.</summary>
    internal static class TypedActiveTuneRecord
    {
        internal const string Table = "owner_active_tunes";
        internal const int ValueVersion = 1;
        internal const int BasePayloadBytes = 261;
        internal const int MaximumPayloadBytes = 319;

        internal static TypedStateRecord Capture(string ownerId, Tune tune)
        {
            if (ownerId == null) throw new ArgumentNullException(nameof(ownerId));
            if (ownerId.Length == 0) throw new ArgumentException("Owner ID must be nonempty.", nameof(ownerId));
            return new TypedStateRecord(Table, ownerId, new[]
            {
                TypedStateField.Text("owner_id", ownerId),
                TypedStateField.Int64("value_version", ValueVersion),
                TypedStateField.Blob("value_blob", CaptureValue(tune))
            });
        }

        internal static byte[] CaptureValue(Tune tune)
        {
            if (tune == null) throw new ArgumentNullException(nameof(tune));
            AwdSpec awd = tune.awd;
            byte[] payload;
            using (var stream = new MemoryStream(MaximumPayloadBytes))
            using (var writer = new BinaryWriter(stream))
            {
                WriteFloat(writer, tune.camTimingDegrees);
                WriteFloat(writer, tune.driverMassKg);
                WriteFloat(writer, tune.payloadMassKg);
                WriteFloat(writer, tune.payloadPositionM);
                WriteFloat(writer, tune.payloadHeightM);
                WriteFloat(writer, tune.launchRpm);
                WriteFloat(writer, tune.finalDrive);
                WriteFloat(writer, tune.tirePressurePsi);
                WriteFloat(writer, tune.shiftRpm);
                writer.Write(tune.engineLevel);
                writer.Write(tune.tireLevel);
                writer.Write(tune.weightLevel);
                writer.Write(tune.gearboxLevel);
                writer.Write(tune.exhaustLevel);
                writer.Write((int)tune.inductionUpgrade);
                writer.Write((int)tune.blowOffValve);
                WriteFloat(writer, tune.turboSize);
                WriteFloat(writer, tune.boostSetting);
                WriteFloat(writer, tune.superchargerPulley);
                writer.Write(tune.controlLevel);
                writer.Write((int)tune.twoStep);
                writer.Write((int)tune.launchPreload);
                writer.Write((int)tune.antiLag);
                writer.Write((int)tune.limiter);
                writer.Write((int)tune.twoStepStyle);
                writer.Write((int)tune.limiterCut);
                writer.Write((int)tune.twoStepCut);
                WriteFloat(writer, tune.revLimitRpm);
                WriteFloat(writer, tune.wheelDiameter);
                WriteFloat(writer, tune.wheelWidth);
                WriteFloat(writer, tune.wheelMass);
                WriteFloat(writer, tune.frontWheelDiameter);
                WriteFloat(writer, tune.rearWheelDiameter);
                WriteFloat(writer, tune.frontWheelWidth);
                WriteFloat(writer, tune.rearWheelWidth);
                WriteFloat(writer, tune.frontTirePressurePsi);
                WriteFloat(writer, tune.rearTirePressurePsi);
                WriteBoolean(writer, tune.coldStart);
                writer.Write((int)tune.transmissionUpgrade);
                WriteFloat(writer, tune.flywheelMass);
                WriteBoolean(writer, tune.awdConfigured);
                WriteFloat(writer, tune.frontLeftGrip);
                WriteFloat(writer, tune.frontRightGrip);
                WriteFloat(writer, tune.rearLeftGrip);
                WriteFloat(writer, tune.rearRightGrip);
                WriteBoolean(writer, tune.partsResolved);
                WriteBoolean(writer, tune.partLimiterAdjustable);
                WriteBoolean(writer, tune.partTwoStepAdjustable);
                WriteBoolean(writer, tune.partShiftLight);
                WriteBoolean(writer, tune.partShiftLightAdjustable);
                WriteBoolean(writer, tune.partTuningConfigured);
                WriteBoolean(writer, tune.partBoostAdjustable);
                WriteBoolean(writer, tune.partPulleyAdjustable);
                WriteBoolean(writer, tune.partValveAdjustable);
                WriteBoolean(writer, tune.partFinalDriveAdjustable);
                WriteFloat(writer, tune.partTurboSize);
                WriteFloat(writer, tune.partFixedBoost);
                WriteFloat(writer, tune.partBoostMin);
                WriteFloat(writer, tune.partBoostMax);
                WriteFloat(writer, tune.partFixedPulley);
                WriteFloat(writer, tune.partPulleyMin);
                WriteFloat(writer, tune.partPulleyMax);
                WriteFloat(writer, tune.partFixedFinalDrive);
                WriteFloat(writer, tune.partFinalDriveMin);
                WriteFloat(writer, tune.partFinalDriveMax);
                writer.Write((int)tune.partFixedValve);
                WriteFloat(writer, tune.shiftLightRpm);
                WriteFloat(writer, tune.partGearCapacity);
                WriteFloat(writer, tune.partPower);
                WriteFloat(writer, tune.partGrip);
                WriteFloat(writer, tune.partMass);
                WriteFloat(writer, tune.partShift);
                WriteFloat(writer, tune.partCapacity);
                WriteFloat(writer, tune.partBoost);

                WriteBoolean(writer, awd != null);
                if (awd != null)
                {
                    writer.Write((int)awd.mode);
                    WriteFloat(writer, awd.centerSpeedRatio);
                    WriteFloat(writer, awd.torqueBiasRatio);
                    WriteFloat(writer, awd.centerPreloadNm);
                    WriteFloat(writer, awd.frontBias);
                    WriteFloat(writer, awd.minimumFront);
                    WriteFloat(writer, awd.maximumFront);
                    WriteBoolean(writer, awd.primaryFront);
                    WriteBoolean(writer, awd.isolateFailedAxle);
                    WriteFloat(writer, awd.maximumSecondary);
                    WriteFloat(writer, awd.responseSeconds);
                    WriteFloat(writer, awd.slipThreshold);
                    WriteFloat(writer, awd.preload);
                    WriteFloat(writer, awd.freeShaftInertiaKgM2);
                    WriteFloat(writer, awd.freeShaftDragNm);
                    WriteFloat(writer, awd.freeShaftViscousDrag);
                }
                writer.Flush();
                payload = stream.ToArray();
            }

            int expectedLength = awd == null ? BasePayloadBytes : MaximumPayloadBytes;
            if (payload.Length != expectedLength)
                throw new InvalidDataException("Active tune payload has an invalid encoded size.");
            return payload;
        }

        internal static Tune Restore(TypedStateRecord row)
        {
            if (row == null) throw new ArgumentNullException(nameof(row));
            if (!string.Equals(row.TableName, Table, StringComparison.Ordinal)) throw Invalid("Unexpected active tune table.");
            var fields = row.Fields();
            if (fields.Length != 3
                || fields[0].Name != "owner_id" || fields[0].Kind != TypedStateValueKind.Text
                || fields[1].Name != "value_version" || fields[1].Kind != TypedStateValueKind.Int64
                || fields[2].Name != "value_blob" || fields[2].Kind != TypedStateValueKind.Blob)
                throw Invalid("Active tune row has an unexpected field shape.");
            string ownerId = row.ReadText("owner_id");
            if (string.IsNullOrEmpty(ownerId) || !string.Equals(ownerId, row.RecordKey, StringComparison.Ordinal))
                throw Invalid("Active tune owner key does not match its row key.");
            long version = row.ReadInt64("value_version");
            if (version != ValueVersion) throw Invalid("Unsupported active tune value version.");
            return RestoreValue(ValueVersion, fields[2]);
        }

        internal static Tune RestoreValue(int valueVersion, TypedStateField payloadField)
        {
            try
            {
                if (valueVersion != ValueVersion) throw Invalid("Unsupported active tune value version.");
                if (payloadField == null || payloadField.Kind != TypedStateValueKind.Blob) throw Invalid("Active tune payload is missing.");
                var payloadBytes = payloadField.BlobBytes;
                int payloadLength = payloadBytes.Length;
                if (payloadLength != BasePayloadBytes && payloadLength != MaximumPayloadBytes) throw Invalid("Active tune payload has an invalid size.");
                byte presence = payloadBytes[BasePayloadBytes - 1];
                if (presence > 1 || (presence == 0) != (payloadLength == BasePayloadBytes)) throw Invalid("Active tune AWD presence does not match its payload size.");

                var tune = new Tune();
                using (var stream = new MemoryStream(payloadField.BlobCopy(), false))
                using (var reader = new BinaryReader(stream))
                {
                    tune.camTimingDegrees = ReadFloat(reader);
                    tune.driverMassKg = ReadFloat(reader);
                    tune.payloadMassKg = ReadFloat(reader);
                    tune.payloadPositionM = ReadFloat(reader);
                    tune.payloadHeightM = ReadFloat(reader);
                    tune.launchRpm = ReadFloat(reader);
                    tune.finalDrive = ReadFloat(reader);
                    tune.tirePressurePsi = ReadFloat(reader);
                    tune.shiftRpm = ReadFloat(reader);
                    tune.engineLevel = reader.ReadInt32();
                    tune.tireLevel = reader.ReadInt32();
                    tune.weightLevel = reader.ReadInt32();
                    tune.gearboxLevel = reader.ReadInt32();
                    tune.exhaustLevel = reader.ReadInt32();
                    tune.inductionUpgrade = (EngineUpgradeInduction)reader.ReadInt32();
                    tune.blowOffValve = (BlowOffType)reader.ReadInt32();
                    tune.turboSize = ReadFloat(reader);
                    tune.boostSetting = ReadFloat(reader);
                    tune.superchargerPulley = ReadFloat(reader);
                    tune.controlLevel = reader.ReadInt32();
                    tune.twoStep = (EquipmentSetting)reader.ReadInt32();
                    tune.launchPreload = (EquipmentSetting)reader.ReadInt32();
                    tune.antiLag = (EquipmentSetting)reader.ReadInt32();
                    tune.limiter = (LimiterStyle)reader.ReadInt32();
                    tune.twoStepStyle = (LimiterStyle)reader.ReadInt32();
                    tune.limiterCut = (CutMethod)reader.ReadInt32();
                    tune.twoStepCut = (CutMethod)reader.ReadInt32();
                    tune.revLimitRpm = ReadFloat(reader);
                    tune.wheelDiameter = ReadFloat(reader);
                    tune.wheelWidth = ReadFloat(reader);
                    tune.wheelMass = ReadFloat(reader);
                    tune.frontWheelDiameter = ReadFloat(reader);
                    tune.rearWheelDiameter = ReadFloat(reader);
                    tune.frontWheelWidth = ReadFloat(reader);
                    tune.rearWheelWidth = ReadFloat(reader);
                    tune.frontTirePressurePsi = ReadFloat(reader);
                    tune.rearTirePressurePsi = ReadFloat(reader);
                    tune.coldStart = ReadBoolean(reader);
                    tune.transmissionUpgrade = (TransmissionUpgrade)reader.ReadInt32();
                    tune.flywheelMass = ReadFloat(reader);
                    tune.awdConfigured = ReadBoolean(reader);
                    tune.frontLeftGrip = ReadFloat(reader);
                    tune.frontRightGrip = ReadFloat(reader);
                    tune.rearLeftGrip = ReadFloat(reader);
                    tune.rearRightGrip = ReadFloat(reader);
                    tune.partsResolved = ReadBoolean(reader);
                    tune.partLimiterAdjustable = ReadBoolean(reader);
                    tune.partTwoStepAdjustable = ReadBoolean(reader);
                    tune.partShiftLight = ReadBoolean(reader);
                    tune.partShiftLightAdjustable = ReadBoolean(reader);
                    tune.partTuningConfigured = ReadBoolean(reader);
                    tune.partBoostAdjustable = ReadBoolean(reader);
                    tune.partPulleyAdjustable = ReadBoolean(reader);
                    tune.partValveAdjustable = ReadBoolean(reader);
                    tune.partFinalDriveAdjustable = ReadBoolean(reader);
                    tune.partTurboSize = ReadFloat(reader);
                    tune.partFixedBoost = ReadFloat(reader);
                    tune.partBoostMin = ReadFloat(reader);
                    tune.partBoostMax = ReadFloat(reader);
                    tune.partFixedPulley = ReadFloat(reader);
                    tune.partPulleyMin = ReadFloat(reader);
                    tune.partPulleyMax = ReadFloat(reader);
                    tune.partFixedFinalDrive = ReadFloat(reader);
                    tune.partFinalDriveMin = ReadFloat(reader);
                    tune.partFinalDriveMax = ReadFloat(reader);
                    tune.partFixedValve = (BlowOffType)reader.ReadInt32();
                    tune.shiftLightRpm = ReadFloat(reader);
                    tune.partGearCapacity = ReadFloat(reader);
                    tune.partPower = ReadFloat(reader);
                    tune.partGrip = ReadFloat(reader);
                    tune.partMass = ReadFloat(reader);
                    tune.partShift = ReadFloat(reader);
                    tune.partCapacity = ReadFloat(reader);
                    tune.partBoost = ReadFloat(reader);

                    bool hasAwd = ReadBoolean(reader);
                    if (hasAwd)
                    {
                        tune.awd = new AwdSpec
                        {
                            mode = (AwdMode)reader.ReadInt32(),
                            centerSpeedRatio = ReadFloat(reader),
                            torqueBiasRatio = ReadFloat(reader),
                            centerPreloadNm = ReadFloat(reader),
                            frontBias = ReadFloat(reader),
                            minimumFront = ReadFloat(reader),
                            maximumFront = ReadFloat(reader),
                            primaryFront = ReadBoolean(reader),
                            isolateFailedAxle = ReadBoolean(reader),
                            maximumSecondary = ReadFloat(reader),
                            responseSeconds = ReadFloat(reader),
                            slipThreshold = ReadFloat(reader),
                            preload = ReadFloat(reader),
                            freeShaftInertiaKgM2 = ReadFloat(reader),
                            freeShaftDragNm = ReadFloat(reader),
                            freeShaftViscousDrag = ReadFloat(reader)
                        };
                    }
                    if (stream.Position != stream.Length) throw Invalid("Active tune payload contains excess bytes.");
                }
                return tune;
            }
            catch (EndOfStreamException error)
            {
                throw new InvalidDataException("Active tune row is truncated.", error);
            }
        }

        static InvalidDataException Invalid(string message) => new InvalidDataException(message);
        static void WriteBoolean(BinaryWriter writer, bool value) => writer.Write((byte)(value ? 1 : 0));
        static bool ReadBoolean(BinaryReader reader)
        {
            byte value = reader.ReadByte();
            if (value > 1) throw Invalid("Active tune boolean tag is invalid.");
            return value == 1;
        }
        static void WriteFloat(BinaryWriter writer, float value) => writer.Write(BitConverter.SingleToInt32Bits(value));
        static float ReadFloat(BinaryReader reader) => BitConverter.Int32BitsToSingle(reader.ReadInt32());
    }
}
