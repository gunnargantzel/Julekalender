"""Clear trekning history and reset door counters for clean smoke tests."""
from __future__ import annotations

import random
import sys
from datetime import datetime, timezone
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from auth import get_client

client = get_client("dv-data")
now = datetime.now(timezone.utc).isoformat().replace("+00:00", "Z")

# Delete trekninger (batch)
while True:
    rows = list(
        client.records.list(
            "jul_trekning",
            select=["jul_trekningid"],
            top=50,
        )
    )
    if not rows:
        break
    for r in rows:
        client.records.delete("jul_trekning", r["jul_trekningid"])
    print(f"deleted {len(rows)} trekninger")

# Delete gevinster
while True:
    rows = list(
        client.records.list(
            "jul_gevinst",
            select=["jul_gevinstid"],
            top=50,
        )
    )
    if not rows:
        break
    for r in rows:
        client.records.delete("jul_gevinst", r["jul_gevinstid"])
    print(f"deleted {len(rows)} gevinster")

doors = list(
    client.records.list(
        "jul_luke",
        select=["jul_lukeid", "jul_prizename"],
        top=50,
    )
)
for d in doors:
    client.records.update(
        "jul_luke",
        d["jul_lukeid"],
        {
            "jul_availablefrom": now,
            "jul_status": 1,
            "jul_drawcount": 0,
            "jul_winnerposition": random.randint(3, 15),
            "jul_wonat": None,
        },
    )
    print(f"reset {d.get('jul_prizename')}")

print("reset done")
