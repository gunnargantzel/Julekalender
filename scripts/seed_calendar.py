"""Seed 2026 calendar + doors for smoke testing."""
from __future__ import annotations

import random
import sys
from datetime import datetime, timedelta, timezone
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from auth import get_client

client = get_client("dv-data")

existing = list(
    client.records.list(
        "jul_kalender",
        filter="jul_year eq 2026",
        select=["jul_kalenderid", "jul_name"],
        top=1,
    )
)
if existing:
    cal_id = existing[0]["jul_kalenderid"]
    print(f"Calendar exists {cal_id}")
else:
    cal_id = client.records.create(
        "jul_kalender",
        {
            "jul_name": "Pasinfo Julekalender 2026",
            "jul_year": 2026,
            "jul_startdate": "2026-12-01T00:00:00Z",
            "jul_lastdrawdate": "2026-12-22T00:00:00Z",
            "jul_enddate": "2026-12-24T00:00:00Z",
            "jul_status": "active",
            "jul_timezone": "Europe/Oslo",
            "jul_maxdrawsperdoor": 30,
            "jul_maxattemptsperdevice": 2,
        },
    )
    print(f"Created calendar {cal_id}")

doors = list(
    client.records.list(
        "jul_luke",
        filter=f"_jul_calendarid_value eq {cal_id}",
        select=["jul_lukeid"],
        top=5,
    )
)
if doors:
    print(f"Doors already present ({len(doors)}+)")
else:
    # Create a few sample doors for smoke (full 48 can be seeded later)
    for day in range(1, 4):
        for slot in ("A", "B"):
            available = datetime(2026, 12, day, 0, 0, tzinfo=timezone.utc)
            client.records.create(
                "jul_luke",
                {
                    "jul_prizename": f"Premie {day}{slot}",
                    "jul_date": available.isoformat().replace("+00:00", "Z"),
                    "jul_slot": slot,
                    "jul_availablefrom": available.isoformat().replace("+00:00", "Z"),
                    "jul_status": 1,  # available
                    "jul_drawcount": 0,
                    "jul_winnerposition": random.randint(1, 30),
                    "jul_CalendarId@odata.bind": f"/jul_kalenders({cal_id})",
                },
            )
            print(f"Created door {day}{slot}")

print("Seed done")
