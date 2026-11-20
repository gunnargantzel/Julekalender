"""Make at least one door available now for smoke draws."""
from __future__ import annotations

import random
import sys
from datetime import datetime, timezone
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from auth import get_client

client = get_client("dv-data")
now = datetime.now(timezone.utc).isoformat().replace("+00:00", "Z")

cals = list(
    client.records.list(
        "jul_kalender",
        filter="jul_year eq 2026",
        select=["jul_kalenderid"],
        top=1,
    )
)
if not cals:
    raise SystemExit("No calendar")
cal_id = cals[0]["jul_kalenderid"]

# Update existing sample doors to be available now
doors = list(
    client.records.list(
        "jul_luke",
        select=["jul_lukeid", "jul_prizename", "jul_status", "jul_availablefrom"],
        top=20,
    )
)
updated = 0
for d in doors:
    client.records.update(
        "jul_luke",
        d["jul_lukeid"],
        {
            "jul_availablefrom": now,
            "jul_status": 1,
            "jul_drawcount": 0,
            "jul_winnerposition": random.randint(1, 5),  # win soon for smoke
        },
    )
    updated += 1
    print(f"Updated {d.get('jul_prizename')} -> available now, winpos set")

if updated == 0:
    client.records.create(
        "jul_luke",
        {
            "jul_prizename": "Smoke Premie",
            "jul_date": now,
            "jul_slot": "S",
            "jul_availablefrom": now,
            "jul_status": 1,
            "jul_drawcount": 0,
            "jul_winnerposition": 1,
            "jul_CalendarId@odata.bind": f"/jul_kalenders({cal_id})",
        },
    )
    print("Created smoke door")

print(f"Done, doors touched={updated}")
