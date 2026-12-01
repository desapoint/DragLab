"""Exercise the S07 schema contract in memory, with no save or Unity writes."""

from pathlib import Path
import sqlite3
import struct


ROOT = Path(__file__).resolve().parents[1]
MIGRATIONS = ROOT / "Game/Assets/DragLab/Resources/Persistence/Migrations"
SCHEMA = ROOT / "tools/fixtures/save-refactor-s07/004-checkout-authority.sql"
CHECKOUT_TABLES = {
    "part_hardware", "part_conditions", "part_members", "loose_part_units",
    "parts_dealer_listings", "owner_slot_bindings", "car_engine_links",
    "engine_placements", "owner_active_tunes", "parts_commerce_epoch",
    "new_part_stock", "new_part_aliases", "parts_cart_hold", "parts_cart_lines",
    "parts_cart_positions", "parts_cart_supply", "cart_checkout_intents",
    "cart_checkout_results",
}


def insert(db, table, **fields):
    columns = ", ".join(fields)
    params = ", ".join("?" for _ in fields)
    db.execute(f"INSERT INTO {table} ({columns}) VALUES ({params})", tuple(fields.values()))


def reject(operation, reason):
    try:
        operation()
    except sqlite3.IntegrityError as error:
        if reason not in str(error):
            raise AssertionError(f"Expected {reason!r}, got {error}") from error
    else:
        raise AssertionError(f"Expected constraint failure containing {reason!r}")


def bits(value):
    return struct.unpack("<q", struct.pack("<d", value))[0]


def f32_bits(value):
    return struct.unpack("<i", struct.pack("<f", value))[0]


def rows(db, sql, *params):
    return db.execute(sql, params).fetchall()


def operation(db, operation_id, kind):
    insert(db, "operation_receipts", save_slot="slot-1", reset_generation=0,
           operation_id=operation_id, command_kind=kind, intent_version=1,
           intent_hex="11" * 32, intent_sha256_hex="22" * 32,
           ledger_revision_before=7, ledger_revision_after=8,
           storage_commit_before=9, storage_commit_after=10, content_revision=1,
           physics_identity="physics", committed_utc_ticks=12,
           domain_receipt_id="receipt-" + operation_id)


def schema_objects(db):
    return rows(db, "SELECT type,name,tbl_name,sql FROM sqlite_schema ORDER BY type,name")


def install_schema(db):
    for name in ("001-records", "002-ownership", "003-typed-economy-fluids-integrity"):
        db.executescript((MIGRATIONS / (name + ".sql.txt")).read_text(encoding="utf-8-sig"))
    db.execute("PRAGMA user_version=3")
    insert(db, "profile_economy", singleton=1, cash=500, revision=7, last_economy_utc_ticks=12)
    insert(db, "owners", id="car-a", kind="car", definition_id="model")
    insert(db, "owners", id="engine-a", kind="engine", definition_id="model")
    operation(db, "old-refill", "FluidTopUp")
    insert(db, "fluid_refill_results", save_slot="slot-1", reset_generation=0, operation_id="old-refill",
           car_id="car-a", cost=5, cash_after=500, oil_added_bits=bits(.25), coolant_added_bits=0,
           oil_after_bits=bits(3.5), coolant_after_bits=bits(6), domain_receipt_id="receipt-old-refill")
    db.commit()

    old_objects = set(schema_objects(db))
    old_economy = rows(db, "SELECT * FROM profile_economy")
    old_receipt = rows(db, "SELECT * FROM operation_receipts")
    old_result = rows(db, "SELECT * FROM fluid_refill_results")
    ddl = SCHEMA.read_text(encoding="utf-8-sig")
    reject(lambda: db.executescript("BEGIN IMMEDIATE;\n" + ddl +
                                    "\nINSERT INTO profile_economy VALUES (2, 0, 0, 0);\nCOMMIT;"),
           "CHECK constraint failed")
    db.rollback()
    assert set(schema_objects(db)) == old_objects
    assert rows(db, "PRAGMA user_version") == [(3,)]
    assert rows(db, "SELECT * FROM profile_economy") == old_economy
    assert rows(db, "SELECT * FROM operation_receipts") == old_receipt
    assert rows(db, "SELECT * FROM fluid_refill_results") == old_result

    db.executescript("BEGIN IMMEDIATE;\n" + ddl + "\nCOMMIT;")
    current_objects = set(schema_objects(db))
    assert old_objects <= current_objects
    assert {row[1] for row in current_objects - old_objects if row[0] == "table"} == CHECKOUT_TABLES
    assert rows(db, "PRAGMA user_version") == [(3,)]
    assert rows(db, "SELECT * FROM profile_economy") == old_economy
    assert rows(db, "SELECT * FROM operation_receipts") == old_receipt
    assert rows(db, "SELECT * FROM fluid_refill_results") == old_result
    actual = {row[1]: (row[4], row[5]) for row in rows(db, "PRAGMA table_list")
              if row[0] == "main" and row[1] in CHECKOUT_TABLES}
    assert actual == {name: (1, 1) for name in CHECKOUT_TABLES}, actual
    print("PASS 18 STRICT/WITHOUT ROWID tables, transactional DDL rollback, v3 object and row preservation")


def add_member(db, member_id, tag, part_id=None, order=None):
    fields = dict(member_id=member_id, type_tag=tag, part_id=part_id, member_order=order,
                  role="tire" if tag == 14 else "member",
                  cylinder=order if tag == 14 and order is not None else -1, valve=-1,
                  health_bits=f32_bits(.75), severity_bits=f32_bits(-0.0),
                  wear_remainder_bits=bits(.25), fault={2: 6, 6: 3}.get(tag, 0),
                  element_definition_id=None if tag == 6 else "authored")
    if tag == 14:
        fields.update(tire_failed=0, tire_temperature_c_bits=bits(20), tire_slip_energy_j_bits=0,
                      tire_distance_m_bits=0, tire_last_contact_work_j_bits=0,
                      tire_consumed_life_bits=0, tire_running_seconds_bits=0)
    insert(db, "part_members", **fields)


def check_hardware(db):
    with db:
        # A transition can stage an ordered child before inserting its affected parent.
        for corner in range(4):
            add_member(db, f"fitted-{corner}", 14, "part-a", corner)
        insert(db, "part_hardware", part_id="part-a", owned_order=7, value_version=1,
               definition_id="tire-pack", location=1, owner_id="car-a", slot="Tires")
        insert(db, "components", id="part-a", definition_id="tire-pack", owner_id="car-a", location=1)
        insert(db, "installed_slots", owner_id="car-a", slot="Tires", part_id="part-a")
        insert(db, "part_conditions", part_id="part-a", health_bits=f32_bits(.75), failed=0,
               running_seconds_bits=bits(-0.0), distance_m_bits=0, stress_exposure_bits=0,
               temperature_c_bits=bits(20), slip_energy_j_bits=0, deposits_bits=0,
               leak_severity_bits=0, adjustment_error_bits=0, service_wear_remainder_bits=0,
               service_count=0, recondition_count=0, last_service="réglage", members_present=1)
        insert(db, "owner_slot_bindings", owner_id="car-a", slot="Tires", part_id="part-a", binding_order=0)
        insert(db, "car_engine_links", car_id="car-a", engine_assembly_id="")
        insert(db, "engine_placements", engine_id="engine-a", parent_vehicle_id=None, storage_id="storage")
        insert(db, "owner_active_tunes", owner_id="car-a", value_version=1, value_blob=b"\0\xfe\xff")
        for tag in range(1, 15):
            add_member(db, f"member-{tag}", tag)
            insert(db, "loose_part_units", member_id=f"member-{tag}", owned_order=100 + tag,
                   definition_id="authored", storage_id="garage", unit_price=0, tire_unit=int(tag == 14))
        db.execute("UPDATE loose_part_units SET owned_order=NULL WHERE member_id='member-14'")
        insert(db, "parts_dealer_listings", listing_id="member-14", listing_order=80, paid_price=10,
               member_id="member-14")
        insert(db, "part_hardware", part_id="dealer-pack", definition_id="used-part",
               value_version=1, location=0, owner_id="", slot="")
        insert(db, "parts_dealer_listings", listing_id="dealer-pack", listing_order=95, paid_price=45,
               part_id="dealer-pack")
        reject(lambda: add_member(db, "unknown", 15), "CHECK constraint failed")
        reject(lambda: add_member(db, "half-binding", 1, part_id="part-a"), "CHECK constraint failed")
        reject(lambda: add_member(db, "same-position", 1, part_id="part-a", order=0), "UNIQUE constraint failed")
        reject(lambda: db.execute("UPDATE part_conditions SET clutch_version=1"), "CHECK constraint failed")
        reject(lambda: db.execute("UPDATE part_members SET tire_failed=1 WHERE member_id='member-1'"), "CHECK constraint failed")
        reject(lambda: db.execute("UPDATE part_members SET role='' WHERE member_id='member-1'"), "CHECK constraint failed")
        db.execute("UPDATE part_members SET role=? WHERE member_id='member-1'", ("\0piston",))
        reject(lambda: db.execute("UPDATE part_conditions SET health_bits=0.5"), "cannot store REAL")
        reject(lambda: db.execute("UPDATE owner_active_tunes SET value_version=2"), "CHECK constraint failed")
        reject(lambda: insert(db, "parts_dealer_listings", listing_id="wrong", listing_order=90,
                              paid_price=1, member_id="member-1"), "CHECK constraint failed")

    assert rows(db, "SELECT DISTINCT type_tag FROM part_members ORDER BY type_tag") == [(i,) for i in range(1, 15)]
    assert rows(db, "SELECT running_seconds_bits,last_service FROM part_conditions") == [(bits(-0.0), "réglage")]
    assert rows(db, "SELECT severity_bits,tire_temperature_c_bits FROM part_members WHERE member_id='fitted-0'") == [
        (f32_bits(-0.0), bits(20))]
    assert rows(db, "SELECT engine_assembly_id FROM car_engine_links") == [("",)]
    assert rows(db, "SELECT parent_vehicle_id FROM engine_placements") == [(None,)]
    assert rows(db, "SELECT value_blob,typeof(value_blob) FROM owner_active_tunes") == [(b"\0\xfe\xff", "blob")]
    assert rows(db, "SELECT fault,element_definition_id FROM part_members WHERE member_id='member-6'") == [(3, None)]
    assert rows(db, "SELECT role FROM part_members WHERE member_id='member-1'") == [("\0piston",)]
    assert rows(db, "SELECT owned_order,owner_id,slot FROM part_hardware WHERE part_id='dealer-pack'") == [(None, "", "")]
    assert rows(db, "SELECT id FROM components WHERE id='dealer-pack'") == []
    with db:
        db.execute("UPDATE engine_placements SET parent_vehicle_id=''")
    assert rows(db, "SELECT parent_vehicle_id FROM engine_placements") == [("",)]
    print("PASS typed member tags, condition/clutch shape, signed zero, raw text, BLOB and FK/position checks")


def check_cart(db):
    with db:
        insert(db, "parts_commerce_epoch", singleton=1, market_version=2, market_seed=23,
               market_generation=3, guarantee_at_refresh=4, completed_runs=9)
        insert(db, "new_part_stock", market_generation=3, stock_order=17, units=3,
               initial_units=8, delivery_percent=8, discovered=1)
        for index, name in enumerate(("catalogue-a", "catalogue-b")):
            insert(db, "new_part_aliases", market_generation=3, stock_order=17, alias_order=index,
                   definition_id=name)
        insert(db, "parts_cart_hold", singleton=1, car_id="car-a", hold_version=1,
               created_run=0, expires_run=9, market_generation=0)
        # Invalid/stale destinations can remain as draft data until checkout validates them.
        insert(db, "parts_cart_lines", singleton=1, line_order=0, action=1, quantity=99,
               install=1, prepared_block=0, definition_id="catalogue-a", destination=777)
        for index, position in enumerate(("position-0", "position-1", None, "")):
            insert(db, "parts_cart_positions", singleton=1, line_order=0, position_order=index,
                   position_id=position)
        insert(db, "parts_cart_supply", singleton=1, supply_order=0, definition_id="catalogue-b",
               units=0, market_generation=0)
        reject(lambda: db.execute("UPDATE parts_cart_hold SET expires_run=10"), "CHECK constraint failed")
        reject(lambda: db.execute("UPDATE parts_cart_lines SET quantity=100"), "CHECK constraint failed")
        reject(lambda: db.execute("UPDATE new_part_stock SET delivery_percent=11"), "CHECK constraint failed")

    assert rows(db, "SELECT market_generation,units FROM parts_cart_supply") == [(0, 0)]
    assert rows(db, "SELECT position_id FROM parts_cart_positions ORDER BY position_order") == [
        ("position-0",), ("position-1",), (None,), ("",)]
    queries = (
        "SELECT stock_order FROM new_part_aliases WHERE market_generation=3 AND definition_id='catalogue-b'",
        "SELECT units FROM new_part_stock WHERE market_generation=3 AND stock_order=17",
        "SELECT * FROM part_members WHERE part_id='part-a' ORDER BY member_order",
        "SELECT * FROM owner_slot_bindings WHERE owner_id='car-a' ORDER BY binding_order",
        "SELECT * FROM parts_cart_positions WHERE singleton=1 AND line_order=0 ORDER BY position_order",
        "SELECT * FROM cart_checkout_results WHERE save_slot='slot-1' AND reset_generation=0 AND operation_id='checkout'",
    )
    for query in queries:
        detail = " | ".join(row[3] for row in rows(db, "EXPLAIN QUERY PLAN " + query))
        assert "SEARCH" in detail and "TEMP B-TREE" not in detail, (query, detail)
    print("PASS historical reservations, stable order and 6 scoped index access paths")


def check_atomic_bundle(db):
    payload = bytes(range(256)) * 20

    def apply_bundle():
        operation(db, "checkout", "CartCheckout")
        for table in ("cart_checkout_intents", "cart_checkout_results"):
            insert(db, table, save_slot="slot-1", reset_generation=0, operation_id="checkout",
                   value_version=1, value_blob=payload)
        db.execute("UPDATE profile_economy SET cash=450,revision=8")
        db.execute("UPDATE new_part_stock SET units=1")
        db.execute("DELETE FROM parts_cart_hold")
        db.execute("DELETE FROM parts_dealer_listings WHERE listing_id='member-14'")
        db.execute("DELETE FROM loose_part_units WHERE member_id='member-14'")
        db.execute("UPDATE part_members SET part_id=NULL,member_order=NULL,cylinder=-1 WHERE member_id='fitted-1'")
        insert(db, "loose_part_units", member_id="fitted-1", owned_order=150,
               definition_id="authored", storage_id="garage", unit_price=10, tire_unit=1)
        db.execute("UPDATE part_members SET part_id='part-a',member_order=1,cylinder=1 WHERE member_id='member-14'")

    db.execute("BEGIN IMMEDIATE")
    apply_bundle()
    reject(lambda: db.execute("UPDATE new_part_stock SET units=-1"), "CHECK constraint failed")
    db.rollback()
    assert rows(db, "SELECT cash,revision FROM profile_economy") == [(500, 7)]
    assert rows(db, "SELECT units FROM new_part_stock") == [(3,)]
    assert rows(db, "SELECT listing_id FROM parts_dealer_listings ORDER BY listing_order") == [("member-14",), ("dealer-pack",)]
    assert rows(db, "SELECT market_generation,units FROM parts_cart_supply") == [(0, 0)]
    assert rows(db, "SELECT value_blob FROM cart_checkout_results") == []
    assert rows(db, "SELECT part_id,member_order FROM part_members WHERE member_id='fitted-1'") == [("part-a", 1)]
    assert rows(db, "SELECT part_id,member_order FROM part_members WHERE member_id='member-14'") == [(None, None)]

    with db:
        apply_bundle()
        reject(lambda: operation(db, "checkout", "FluidTopUp"), "UNIQUE constraint failed")
    assert rows(db, "SELECT cash,revision FROM profile_economy") == [(450, 8)]
    assert rows(db, "SELECT units FROM new_part_stock") == [(1,)]
    assert rows(db, "SELECT member_id FROM part_members WHERE part_id='part-a' ORDER BY member_order") == [
        ("fitted-0",), ("member-14",), ("fitted-2",), ("fitted-3",)]
    assert rows(db, "SELECT m.health_bits,m.cylinder,u.owned_order FROM part_members m "
                    "JOIN loose_part_units u USING (member_id) WHERE m.member_id='fitted-1'") == [
        (f32_bits(.75), -1, 150)]
    for table in ("parts_cart_hold", "parts_cart_lines", "parts_cart_positions", "parts_cart_supply"):
        assert rows(db, f"SELECT * FROM {table}") == []
    assert rows(db, "SELECT listing_id,listing_order,paid_price FROM parts_dealer_listings") == [("dealer-pack", 95, 45)]
    assert rows(db, "SELECT value_blob,typeof(value_blob) FROM cart_checkout_intents") == [(payload, "blob")]
    assert rows(db, "SELECT value_blob FROM cart_checkout_results") == [(payload,)]
    assert rows(db, "SELECT length(intent_hex) FROM operation_receipts WHERE operation_id='checkout'") == [(64,)]
    assert rows(db, "SELECT owner_id FROM part_hardware WHERE part_id='part-a'") == [("car-a",)]
    assert rows(db, "SELECT operation_id,cost FROM fluid_refill_results") == [("old-refill", 5)]

    with db:
        db.execute("DELETE FROM operation_receipts")
    assert rows(db, "SELECT * FROM cart_checkout_intents") == []
    assert rows(db, "SELECT * FROM cart_checkout_results") == []
    assert rows(db, "SELECT * FROM fluid_refill_results") == []
    assert rows(db, "PRAGMA foreign_key_check") == []
    assert rows(db, "PRAGMA integrity_check") == [("ok",)]
    print("PASS synthetic atomic bundle/rollback, same-ID member transfer, 5,120-byte body, command key and reset cascade")


def main():
    db = sqlite3.connect(":memory:")
    try:
        db.execute("PRAGMA foreign_keys=ON")
        print(f"SQLite {sqlite3.sqlite_version} on an isolated in-memory database")
        install_schema(db)
        check_hardware(db)
        check_cart(db)
        check_atomic_bundle(db)
    finally:
        db.close()


if __name__ == "__main__":
    main()
