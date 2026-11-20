"""Seed a few doors available today and tomorrow (Europe/Oslo) for testing."""
from __future__ import annotations

import random
import sys
from datetime import date, datetime, timedelta, timezone
from pathlib import Path
from zoneinfo import ZoneInfo

sys.path.insert(0, str(Path(__file__).resolve().parent))
from auth import get_client

OSLO = ZoneInfo("Europe/Oslo")
client = get_client("dv-data")

cals = list(
    client.records.list(
        "jul_kalender",
        filter="jul_year eq 2026",
        select=["jul_kalenderid", "jul_name"],
        top=1,
    )
)
if not cals:
    raise SystemExit("No 2026 calendar — create one first")
cal_id = cals[0]["jul_kalenderid"]
print(f"Calendar {cal_id}")

today = datetime.now(OSLO).date()
tomorrow = today + timedelta(days=1)


def day_start_utc(d: date) -> str:
    local = datetime(d.year, d.month, d.day, 0, 0, 0, tzinfo=OSLO)
    return local.astimezone(timezone.utc).isoformat().replace("+00:00", "Z")


# Soft-close older smoke doors so they don't dominate selection
existing = list(
    client.records.list(
        "jul_luke",
        select=["jul_lukeid", "jul_prizename", "jul_slot", "jul_status"],
        top=100,
    )
)
for d in existing:
    name = d.get("jul_prizename") or ""
    if name.startswith("Test "):
        continue
    # leave real Dec doors alone if they look like Premie N...
    if name.startswith("Premie ") and d.get("jul_status") == 1:
        client.records.update(
            "jul_luke",
            d["jul_lukeid"],
            {"jul_status": 3},  # closed — keep history, exclude from draw
        )
        print(f"Closed old smoke door {name}")

created = 0
for day, label in ((today, "I dag"), (tomorrow, "I morgen")):
    for slot in ("A", "B"):
        prize = f"Test {label} {slot}"
        found = list(
            client.records.list(
                "jul_luke",
                filter=f"jul_prizename eq '{prize}'",
                select=["jul_lukeid"],
                top=1,
            )
        )
        payload = {
            "jul_prizename": prize,
            "jul_prizedescription": f"Testpremie for {label} (luke {slot})",
            "jul_date": day_start_utc(day),
            "jul_slot": slot,
            "jul_availablefrom": day_start_utc(day),
            "jul_status": 1,  # available
            "jul_drawcount": 0,
            "jul_winnerposition": random.randint(2, 8),
            "jul_CalendarId@odata.bind": f"/jul_kalenders({cal_id})",
        }
        if found:
            luke_id = found[0]["jul_lukeid"]
            # Clear prior draws on this test door so attempts reset
            draws = list(
                client.records.list(
                    "jul_trekning",
                    filter=f"_jul_lukeid_value eq {luke_id}",
                    select=["jul_trekningid"],
                    top=50,
                )
            )
            for t in draws:
                client.records.delete("jul_trekning", t["jul_trekningid"])
            wins = list(
                client.records.list(
                    "jul_gevinst",
                    filter=f"_jul_lukeid_value eq {luke_id}",
                    select=["jul_gevinstid"],
                    top=10,
                )
            )
            for w in wins:
                client.records.delete("jul_gevinst", w["jul_gevinstid"])
            update = {k: v for k, v in payload.items() if not k.endswith("@odata.bind")}
            client.records.update("jul_luke", luke_id, update)
            print(f"Updated {prize} available={day} winpos={payload['jul_winnerposition']}")
        else:
            client.records.create("jul_luke", payload)
            created += 1
            print(f"Created {prize} available={day} winpos={payload['jul_winnerposition']}")

print(f"Done. today={today} tomorrow={tomorrow} created={created}")
print("Today's doors are drawable now; tomorrow's appear after midnight Europe/Oslo.")
