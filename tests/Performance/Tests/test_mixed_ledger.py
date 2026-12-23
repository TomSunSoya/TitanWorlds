import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "Analysis"))
import mixed_ledger as ledger
from acceptance115.diagnostics import blocked_batches


def pair():
    def sample(n):
        return dict(
            planet_id="103",
            scan_id=str(n),
            tick=str(n * 60),
            kind="checkpoint",
            inventory_notes="",
            box_slot_detail="2:0:1001:4:50",
            station_slot_detail="1:0:1001:7:100:0:1",
            box_storage="1001:4",
            station_storage="1001:11",
            station_in_transit_items="1001:2",
            belt_items="1001:3",
            inserter_items="1001:1",
            assemblers="1",
            active=str(2 - n),
            cycles=str(n - 1),
            station_demand="1:0:1001:1000",
        )

    def component(n):
        return dict(
            scan_id=str(n),
            tick=str(n * 60),
            kind="checkpoint",
            planet_id="103",
            entity_id="5",
            recipe_id="1",
            time="0",
            cycle_count=str(n - 1),
            extra_cycle_count="0",
            replicating=str(2 - n),
            served_all="0",
            produced_all=str(n - 1),
        )

    return list(map(sample, (1, 2))), list(map(component, (1, 2)))


class MixedLedgerTests(unittest.TestCase):
    @staticmethod
    def blocked_copper():
        # One ore is already consumed. The output is full at the first
        # observation. On release one copper ingot moves onto the belt.
        rows, machines = pair()
        rows[0].update(active="0")
        rows[1].update(belt_items="1001:3;1104:1")
        for machine in machines:
            machine.update(recipe_id="3", replicating="0", served_all="0", produced_all="100")
        machines[0]["time"] = "600000"
        machines[1]["time"] = "0"
        return rows, machines

    def test_paid_batch_waits_for_output_then_settles_once(self):
        first, later = ledger.audited_series(*self.blocked_copper())
        self.assertEqual(first["locations"]["waiting_output"][1002], 1)
        self.assertEqual(first["totalActive"], 0)
        self.assertEqual(first["inventory"][1002], 1)
        self.assertEqual(later["inventory"][1002], 0)
        self.assertEqual(later["made"][1104], 1)
        self.assertEqual(later["used"][1002], 1)
        self.assertEqual(first["balance"], later["balance"])

    def test_running_batch_at_capacity_is_not_counted_twice(self):
        rows, machines = self.blocked_copper()
        rows[0]["active"] = machines[0]["replicating"] = "1"
        first, later = ledger.audited_series(rows, machines)
        self.assertEqual(first["inventory"][1002], 1)
        self.assertEqual(first["totalActive"], 1)
        self.assertEqual(first["balance"], later["balance"])

    def test_unfinished_or_empty_or_extra_ore_still_fails(self):
        for value in ("0", "599999"):
            rows, machines = self.blocked_copper()
            machines[0]["time"] = value
            with self.assertRaisesRegex(ValueError, "residual|unrecognized"):
                ledger.audited_series(rows, machines)
        rows, machines = self.blocked_copper()
        machines[0]["produced_all"] = machines[1]["produced_all"] = "99"
        with self.assertRaisesRegex(ValueError, "residual|unrecognized"):
            ledger.audited_series(rows, machines)
        rows, machines = self.blocked_copper()
        machines[1]["served_all"] = "1"
        with self.assertRaisesRegex(ValueError, "residual"):
            ledger.audited_series(rows, machines)

    def test_stock_and_in_process_counted_once_orders_ignored(self):
        a, b = ledger.audited_series(*pair())
        self.assertEqual(a["balance"], b["balance"])
        self.assertEqual(a["inventory"][1001], 18)
        self.assertEqual(a["stationOre"][103], 7)
        self.assertEqual(b["inventory"][1101], 1)
        self.assertEqual(b["made"][1101], 1)

    def test_outlet_compares_independent_counts_and_reports_partial_recovery(self):
        def scan(tick, n, store):
            return dict(
                tick=tick, downstream=store,
                machines=[
                    dict(id=i, replicating=i >= n, time=600000 if i < n else 0,
                         produced=100 if i < n else 0, cycleCount=int(i >= n))
                    for i in range(10)
                ],
            )

        observations = [scan(60, 10, 3000), scan(120, 8, 103)]
        series = [
            dict(tick=60, locations={"waiting_output": {1002: 10}}),
            dict(tick=120, locations={"waiting_output": {1002: 8}}),
        ]
        audit = blocked_batches(series, observations, 60, 2900)
        self.assertEqual(audit["delivered"], 3)
        self.assertEqual(audit["machinesWithNewCycles"], 2)
        self.assertEqual(audit["heldAtEnd"], 8)
        with self.assertRaisesRegex(ValueError, "no simultaneous saturation"):
            blocked_batches(series, observations, 60, 2897)
        series[1]["locations"]["waiting_output"][1002] = 7
        with self.assertRaisesRegex(ValueError, "disagree"):
            blocked_batches(series, observations, 60, 2900)

    def test_material_in_transit_cannot_disappear(self):
        rows, detail = pair()
        rows[1]["station_in_transit_items"] = ""
        with self.assertRaisesRegex(ValueError, "residual"):
            ledger.audited_series(rows, detail)

    def test_actual_arrival(self):
        rows, detail = pair()
        rows[1].update(
            station_in_transit_items="",
            station_storage="1001:13",
            station_slot_detail="1:0:1001:9:100:0:1",
        )
        series = ledger.audited_series(rows, detail)
        self.assertEqual(series[1]["stationOre"][103], 9)

    def test_boundary_postdates_observation(self):
        rows, detail = pair()
        rows[1].update(box_storage="1001:1", station_storage="1001:8", box_slot_detail="2:0:1001:1:50")
        e = dict(item=1001, amount=-3, tick=60)
        ledger.audited_series(rows, detail, [e])
        with self.assertRaisesRegex(ValueError, "residual"):
            ledger.audited_series(rows, detail, [dict(e, tick=120)])

    def test_extra_output_does_not_consume_more_input(self):
        rows, detail = pair()
        detail[1].update(extra_cycle_count="1", produced_all="2")
        ledger.audited_series(rows, detail)

    def test_duplicated_component_and_partial_coverage_fail(self):
        rows, detail = pair()
        with self.assertRaisesRegex(ValueError, "duplicate"):
            ledger.audited_series(rows, detail + detail[:1])
        with self.assertRaisesRegex(ValueError, "missing"):
            ledger.audited_series(rows, detail[:1])

    def test_reject_clock_mismatch_unknown_recipe_and_skipped_inventory(self):
        for field, value in (("tick", "61"), ("recipe_id", "99999")):
            rows, detail = pair()
            detail[0][field] = value
            with self.assertRaises(ValueError):
                ledger.audited_series(rows, detail)
        for field, value in (("inventory_notes", "belt_cargo=skipped"), ("box_storage", "1001:3")):
            rows, detail = pair()
            rows[0][field] = value
            with self.assertRaises(ValueError):
                ledger.audited_series(rows, detail)
