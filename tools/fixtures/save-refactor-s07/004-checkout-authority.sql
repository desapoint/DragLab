-- S07 schema 4 executable DDL draft. Review fixture only; not an active migration.
-- Existing 001-003 remain authoritative until an approved migration is installed.
-- part_members.type_tag registry: 1 Piston, 2 ConnectingRod, 3 PistonRing,
-- 4 Bearing, 5 Valve, 6 ValveSpring, 7 ValveSeal, 8 Follower, 9 Wheel,
-- 10 Ignition, 11 SparkPlug, 12 GlowPlug, 13 FuelSystem, 14 Tire.
-- Nullable or empty owner links are raw game values. Reconcile them with the
-- owner/component projections when validating reconstructed state. Dealer parts
-- are outside the owned components projection and keep their physical rows here.

CREATE TABLE part_hardware (
  part_id TEXT PRIMARY KEY NOT NULL,
  owned_order INTEGER UNIQUE CHECK(owned_order IS NULL OR owned_order >= 0),
  definition_id TEXT NOT NULL,
  value_version INTEGER NOT NULL CHECK(value_version=1),
  location INTEGER NOT NULL CHECK(location BETWEEN 0 AND 2),
  owner_id TEXT,
  slot TEXT,
  storage_id TEXT,
  CHECK((location=0 AND COALESCE(owner_id,'')='' AND COALESCE(slot,'')='') OR
        (location>0 AND owned_order IS NOT NULL AND COALESCE(owner_id,'')<>'' AND COALESCE(slot,'')<>''))
) STRICT, WITHOUT ROWID;

CREATE TABLE part_conditions (
  part_id TEXT PRIMARY KEY NOT NULL REFERENCES part_hardware(part_id) ON DELETE CASCADE DEFERRABLE INITIALLY DEFERRED,
  health_bits INTEGER NOT NULL,
  failed INTEGER NOT NULL CHECK(failed IN (0,1)),
  failure_reason TEXT,
  running_seconds_bits INTEGER NOT NULL,
  distance_m_bits INTEGER NOT NULL,
  stress_exposure_bits INTEGER NOT NULL,
  temperature_c_bits INTEGER NOT NULL,
  slip_energy_j_bits INTEGER NOT NULL,
  deposits_bits INTEGER NOT NULL,
  leak_severity_bits INTEGER NOT NULL,
  adjustment_error_bits INTEGER NOT NULL,
  service_wear_remainder_bits INTEGER NOT NULL,
  service_count INTEGER NOT NULL,
  recondition_count INTEGER NOT NULL,
  last_service TEXT,
  members_present INTEGER NOT NULL CHECK(members_present IN (0,1)),
  clutch_version INTEGER,
  clutch_oil_litres_bits INTEGER,
  clutch_oil_condition_bits INTEGER,
  CHECK((clutch_version IS NULL AND clutch_oil_litres_bits IS NULL AND clutch_oil_condition_bits IS NULL) OR
        (clutch_version IS NOT NULL AND clutch_oil_litres_bits IS NOT NULL AND clutch_oil_condition_bits IS NOT NULL))
) STRICT, WITHOUT ROWID;

CREATE TABLE part_members (
  member_id TEXT PRIMARY KEY NOT NULL,
  part_id TEXT REFERENCES part_hardware(part_id) ON DELETE CASCADE DEFERRABLE INITIALLY DEFERRED,
  member_order INTEGER CHECK(member_order IS NULL OR member_order >= 0),
  type_tag INTEGER NOT NULL CHECK(type_tag BETWEEN 1 AND 14),
  element_definition_id TEXT,
  role TEXT NOT NULL CHECK(role<>''),
  cylinder INTEGER NOT NULL CHECK(cylinder BETWEEN -1 AND 15),
  valve INTEGER NOT NULL CHECK(valve BETWEEN -1 AND 7),
  health_bits INTEGER NOT NULL,
  severity_bits INTEGER NOT NULL,
  wear_remainder_bits INTEGER NOT NULL,
  fault INTEGER NOT NULL CHECK(fault BETWEEN 0 AND 6),
  tire_failed INTEGER CHECK(tire_failed IS NULL OR tire_failed IN (0,1)),
  tire_failure_reason TEXT,
  tire_temperature_c_bits INTEGER,
  tire_slip_energy_j_bits INTEGER,
  tire_distance_m_bits INTEGER,
  tire_last_contact_work_j_bits INTEGER,
  tire_consumed_life_bits INTEGER,
  tire_running_seconds_bits INTEGER,
  UNIQUE(part_id,member_order),
  CHECK((part_id IS NULL AND member_order IS NULL) OR (part_id IS NOT NULL AND member_order IS NOT NULL)),
  CHECK((type_tag = 14 AND tire_failed IS NOT NULL AND tire_temperature_c_bits IS NOT NULL AND tire_slip_energy_j_bits IS NOT NULL AND tire_distance_m_bits IS NOT NULL AND tire_last_contact_work_j_bits IS NOT NULL AND tire_consumed_life_bits IS NOT NULL AND tire_running_seconds_bits IS NOT NULL) OR
        (type_tag <> 14 AND tire_failed IS NULL AND tire_failure_reason IS NULL AND tire_temperature_c_bits IS NULL AND tire_slip_energy_j_bits IS NULL AND tire_distance_m_bits IS NULL AND tire_last_contact_work_j_bits IS NULL AND tire_consumed_life_bits IS NULL AND tire_running_seconds_bits IS NULL))
) STRICT, WITHOUT ROWID;

CREATE TABLE loose_part_units (
  member_id TEXT PRIMARY KEY NOT NULL REFERENCES part_members(member_id) ON DELETE CASCADE DEFERRABLE INITIALLY DEFERRED,
  owned_order INTEGER UNIQUE CHECK(owned_order IS NULL OR owned_order >= 0),
  definition_id TEXT NOT NULL,
  storage_id TEXT,
  unit_price INTEGER NOT NULL CHECK(unit_price>=0),
  tire_unit INTEGER NOT NULL CHECK(tire_unit IN (0,1))
) STRICT, WITHOUT ROWID;

CREATE TABLE parts_dealer_listings (
  listing_id TEXT PRIMARY KEY NOT NULL,
  listing_order INTEGER NOT NULL UNIQUE CHECK(listing_order >= 0),
  paid_price INTEGER NOT NULL CHECK(paid_price>=0),
  part_id TEXT UNIQUE REFERENCES part_hardware(part_id) DEFERRABLE INITIALLY DEFERRED,
  member_id TEXT UNIQUE REFERENCES loose_part_units(member_id) DEFERRABLE INITIALLY DEFERRED,
  CHECK((part_id IS NOT NULL AND member_id IS NULL AND listing_id=part_id) OR
        (part_id IS NULL AND member_id IS NOT NULL AND listing_id=member_id))
) STRICT, WITHOUT ROWID;

CREATE TABLE owner_slot_bindings (
  owner_id TEXT NOT NULL REFERENCES owners(id) ON DELETE CASCADE DEFERRABLE INITIALLY DEFERRED,
  slot TEXT NOT NULL,
  part_id TEXT NOT NULL UNIQUE REFERENCES part_hardware(part_id) DEFERRABLE INITIALLY DEFERRED,
  binding_order INTEGER NOT NULL CHECK(binding_order >= 0),
  PRIMARY KEY(owner_id,slot),
  UNIQUE(owner_id,binding_order)
) STRICT, WITHOUT ROWID;

CREATE TABLE car_engine_links (
  car_id TEXT PRIMARY KEY NOT NULL REFERENCES owners(id) ON DELETE CASCADE DEFERRABLE INITIALLY DEFERRED,
  engine_assembly_id TEXT
) STRICT, WITHOUT ROWID;

CREATE TABLE engine_placements (
  engine_id TEXT PRIMARY KEY NOT NULL REFERENCES owners(id) ON DELETE CASCADE DEFERRABLE INITIALLY DEFERRED,
  parent_vehicle_id TEXT,
  storage_id TEXT
) STRICT, WITHOUT ROWID;

CREATE TABLE owner_active_tunes (
  owner_id TEXT PRIMARY KEY NOT NULL REFERENCES owners(id) ON DELETE CASCADE DEFERRABLE INITIALLY DEFERRED,
  value_version INTEGER NOT NULL CHECK(value_version=1),
  value_blob BLOB NOT NULL
) STRICT, WITHOUT ROWID;

CREATE TABLE parts_commerce_epoch (
  singleton INTEGER PRIMARY KEY CHECK(singleton=1),
  market_version INTEGER NOT NULL CHECK(market_version=2),
  market_seed INTEGER NOT NULL,
  market_generation INTEGER NOT NULL UNIQUE CHECK(market_generation>=0),
  guarantee_at_refresh INTEGER NOT NULL CHECK(guarantee_at_refresh BETWEEN 0 AND 20),
  completed_runs INTEGER NOT NULL CHECK(completed_runs>=0)
) STRICT, WITHOUT ROWID;

CREATE TABLE new_part_stock (
  market_generation INTEGER NOT NULL REFERENCES parts_commerce_epoch(market_generation) DEFERRABLE INITIALLY DEFERRED,
  stock_order INTEGER NOT NULL CHECK(stock_order >= 0),
  units INTEGER NOT NULL CHECK(units BETWEEN 0 AND initial_units),
  initial_units INTEGER NOT NULL CHECK(initial_units>=0),
  delivery_percent INTEGER NOT NULL CHECK(delivery_percent BETWEEN 5 AND 10),
  discovered INTEGER NOT NULL CHECK(discovered IN (0,1)),
  PRIMARY KEY(market_generation,stock_order)
) STRICT, WITHOUT ROWID;

CREATE TABLE new_part_aliases (
  market_generation INTEGER NOT NULL,
  stock_order INTEGER NOT NULL,
  alias_order INTEGER NOT NULL CHECK(alias_order >= 0),
  definition_id TEXT NOT NULL,
  PRIMARY KEY(market_generation,stock_order,alias_order),
  UNIQUE(market_generation,definition_id),
  FOREIGN KEY(market_generation,stock_order) REFERENCES new_part_stock(market_generation,stock_order) ON DELETE CASCADE DEFERRABLE INITIALLY DEFERRED
) STRICT, WITHOUT ROWID;

CREATE TABLE parts_cart_hold (
  singleton INTEGER PRIMARY KEY CHECK(singleton=1),
  car_id TEXT NOT NULL,
  hold_version INTEGER NOT NULL CHECK(hold_version=1),
  created_run INTEGER NOT NULL CHECK(created_run>=0),
  expires_run INTEGER NOT NULL CHECK(expires_run=created_run+9),
  market_generation INTEGER NOT NULL CHECK(market_generation>=0)
) STRICT, WITHOUT ROWID;

CREATE TABLE parts_cart_lines (
  singleton INTEGER NOT NULL,
  line_order INTEGER NOT NULL CHECK(line_order BETWEEN 0 AND 99),
  action INTEGER NOT NULL CHECK(action BETWEEN 0 AND 5),
  quantity INTEGER NOT NULL CHECK(quantity BETWEEN 1 AND 99),
  install INTEGER NOT NULL CHECK(install IN (0,1)),
  prepared_block INTEGER NOT NULL CHECK(prepared_block IN (0,1)),
  preparation_owner TEXT,
  definition_id TEXT,
  asset_id TEXT,
  role TEXT,
  destination INTEGER NOT NULL,
  destination_id TEXT,
  PRIMARY KEY(singleton,line_order),
  FOREIGN KEY(singleton) REFERENCES parts_cart_hold(singleton) ON DELETE CASCADE DEFERRABLE INITIALLY DEFERRED
) STRICT, WITHOUT ROWID;

CREATE TABLE parts_cart_positions (
  singleton INTEGER NOT NULL,
  line_order INTEGER NOT NULL,
  position_order INTEGER NOT NULL CHECK(position_order >= 0),
  position_id TEXT,
  PRIMARY KEY(singleton,line_order,position_order),
  FOREIGN KEY(singleton,line_order) REFERENCES parts_cart_lines(singleton,line_order) ON DELETE CASCADE DEFERRABLE INITIALLY DEFERRED
) STRICT, WITHOUT ROWID;

CREATE TABLE parts_cart_supply (
  singleton INTEGER NOT NULL,
  supply_order INTEGER NOT NULL CHECK(supply_order >= 0),
  definition_id TEXT NOT NULL,
  units INTEGER NOT NULL CHECK(units BETWEEN 0 AND 25344),
  market_generation INTEGER NOT NULL CHECK(market_generation>=0),
  PRIMARY KEY(singleton,supply_order),
  FOREIGN KEY(singleton) REFERENCES parts_cart_hold(singleton) ON DELETE CASCADE DEFERRABLE INITIALLY DEFERRED
) STRICT, WITHOUT ROWID;

CREATE TABLE cart_checkout_intents (
  save_slot TEXT NOT NULL,
  reset_generation INTEGER NOT NULL,
  operation_id TEXT NOT NULL,
  value_version INTEGER NOT NULL CHECK(value_version=1),
  value_blob BLOB NOT NULL,
  PRIMARY KEY(save_slot,reset_generation,operation_id),
  FOREIGN KEY(save_slot,reset_generation,operation_id) REFERENCES operation_receipts(save_slot,reset_generation,operation_id) ON DELETE CASCADE DEFERRABLE INITIALLY DEFERRED
) STRICT, WITHOUT ROWID;

CREATE TABLE cart_checkout_results (
  save_slot TEXT NOT NULL,
  reset_generation INTEGER NOT NULL,
  operation_id TEXT NOT NULL,
  value_version INTEGER NOT NULL CHECK(value_version=1),
  value_blob BLOB NOT NULL,
  PRIMARY KEY(save_slot,reset_generation,operation_id),
  FOREIGN KEY(save_slot,reset_generation,operation_id) REFERENCES operation_receipts(save_slot,reset_generation,operation_id) ON DELETE CASCADE DEFERRABLE INITIALLY DEFERRED
) STRICT, WITHOUT ROWID;
