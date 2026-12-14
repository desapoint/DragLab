using System;
using System.Collections.Generic;
using System.Linq;

namespace DragLab.Infrastructure
{
    internal static partial class Schema4CheckoutTables
    {
        // Dormant schema-8 families. The selected schema-7 writer and its
        // per-version table lists do not read or publish these records.
        static readonly Table[] VehiclePurchaseTables =
        {
            new Table("owned_car_core",
                "car_id,definition_id,car_order,chassis_id,custom_name,garage_job_id,installed_version,fuel_initialized,fuel_litres_bits,fuel_cumulative_used_bits,fuel_flow_bits,mass_version,service_version,thermal_utc_ticks,mileage_bits,best_quarter_bits,best_sixty_foot_bits,best_eighth_bits,best_trap_bits,best_reaction_bits,completed_runs", "TTITttIIIIIIIIIIIIIII", 0),
            new Table("owned_car_history_notes",
                "car_id,note_order,note", "TIT", 0,1),
            new Table("owned_engine_core",
                "engine_id,definition_id,engine_order,custom_name", "TTIt", 0),
            new Table("garage_selection",
                "singleton,car_id", "It", 0),
            new Table("vehicle_market_header",
                "singleton,market_version,purchases,knowledge_revision,first_purchase_pending", "IIIII", 0),
            new Table("market_offer_keys",
                "offer_kind,offer_id,offer_order", "ITI", 0,1),
            new Table("vehicle_dealer_offers",
                "offer_kind,offer_id,model,paint,used,mileage_bits,price,reputation,catalogue_price,disclosure_version,estimate_seed,inspected,first_starter,engine_runs,drives,reported_condition_bits,tune_version,tune_blob,fuel_litres_bits,fuel_cumulative_used_bits,fuel_flow_bits", "ITTtIIIIIIIIIIIIIBIII", 0,1),
            new Table("vehicle_offer_history_notes",
                "offer_kind,offer_id,note_order,note_text", "ITIT", 0,1,2),
            new Table("prepared_engine_offers",
                "offer_kind,offer_id,model,used,price,quantity,assembly_instance_id,vehicle_definition_id,parent_vehicle_id,storage_id,custom_name,tune_version,tune_blob", "ITTIIITTtttIB", 0,1),
            new Table("seller_offer_fluids",
                "offer_kind,offer_id,value_version,oil_litres_bits,coolant_litres_bits,oil_temperature_c_bits,oil_pressure_bar_bits,coolant_pressure_bar_bits,oil_condition_bits,oil_consumed_litres_bits,oil_leaked_litres_bits,coolant_lost_litres_bits,service_elapsed_seconds_bits,oil_burn_lps_bits,oil_leak_lps_bits,coolant_leak_lps_bits,coolant_vent_lps_bits", "ITIIIIIIIIIIIIIII", 0,1),
            new Table("seller_part_hardware",
                "offer_kind,offer_id,part_order,part_id,definition_id,value_version,location,owner_id,slot,storage_id", "ITITTIIttt", 0,1,3),
            new Table("seller_part_conditions",
                "offer_kind,offer_id,part_id,member_array_kind,health_bits,failed,failure_reason,running_seconds_bits,distance_m_bits,stress_exposure_bits,temperature_c_bits,slip_energy_j_bits,deposits_bits,leak_severity_bits,adjustment_error_bits,service_wear_remainder_bits,service_count,recondition_count,last_service,clutch_version,clutch_oil_litres_bits,clutch_oil_condition_bits", "ITTIIItIIIIIIIIIIItiii", 0,1,2),
            new Table("seller_part_members",
                "offer_kind,offer_id,part_id,member_id,member_order,type_tag,element_definition_id,role,cylinder,valve,health_bits,severity_bits,wear_remainder_bits,fault,tire_failed,tire_failure_reason,tire_temperature_c_bits,tire_slip_energy_j_bits,tire_distance_m_bits,tire_last_contact_work_j_bits,tire_consumed_life_bits,tire_running_seconds_bits", "ITTTIItTIIIIIIitiiiiii", 0,1,2,3),
            new Table("seller_engine_bindings",
                "offer_kind,offer_id,binding_order,slot,part_id", "ITITT", 0,1,2),
        };

        static readonly Dictionary<string, Table> VehiclePurchaseByName =
            VehiclePurchaseTables.ToDictionary(table => table.Name, StringComparer.Ordinal);
        static readonly Lazy<Table[]> Schema8Tables =
            new Lazy<Table[]>(() => Schema7Tables.Concat(VehiclePurchaseTables).ToArray());
        static readonly Lazy<Dictionary<string, Table>> Schema8ByName =
            new Lazy<Dictionary<string, Table>>(() => Schema8Tables.Value.ToDictionary(table => table.Name, StringComparer.Ordinal));

        internal static TypedStateRecord[] ReadVehiclePurchaseRows(SqliteNative db)
            => ReadTables(db, VehiclePurchaseTables);

        internal static TypedStateRecord[] ReadSchema8RetainedRows(SqliteNative db)
            => ReadTables(db, Schema7Tables);

        internal static bool IsVehiclePurchaseTable(string name)
            => VehiclePurchaseByName.ContainsKey(name);

        internal static void InsertVehiclePurchaseRows(SqliteNative db, IReadOnlyList<TypedStateRecord> rows)
            => InsertTables(db, rows, VehiclePurchaseTables, VehiclePurchaseByName);

        // The caller reads and authenticates prior from this transaction before supplying desired.
        internal static void ReconcileSchema8(SqliteNative db, IReadOnlyList<TypedStateRecord> prior,
            IReadOnlyList<TypedStateRecord> desired)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
            if (!db.IsInTransaction || db.Scalar("PRAGMA user_version") != "8")
                throw new InvalidOperationException("Schema 8 reconciliation requires a caller-owned schema 8 transaction.");
            Reconcile(db, prior, desired, Schema8Tables.Value, Schema8ByName.Value);
        }
    }
}
