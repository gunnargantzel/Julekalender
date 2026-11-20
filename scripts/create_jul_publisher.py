import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from auth import get_client

UNIQUE = "Julekalender"
FRIENDLY = "Julekalender"
PREFIX = "jul"

client = get_client("dv-solution")

existing = list(
    client.records.list(
        "publisher",
        filter=f"uniquename eq '{UNIQUE}' or customizationprefix eq '{PREFIX}'",
        select=["publisherid", "uniquename", "friendlyname", "customizationprefix"],
        top=5,
    )
)
if existing:
    for p in existing:
        print(
            f"EXISTS: {p.get('uniquename')} | prefix={p.get('customizationprefix')} | "
            f"id={p.get('publisherid')}"
        )
    sys.exit(0)

publisher_id = client.records.create(
    "publisher",
    {
        "uniquename": UNIQUE,
        "friendlyname": FRIENDLY,
        "customizationprefix": PREFIX,
        "description": "Publisher for NFC julekalender (prefix jul_)",
    },
)
print(f"CREATED: {UNIQUE} | prefix={PREFIX} | id={publisher_id}")
