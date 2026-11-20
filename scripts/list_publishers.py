import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from auth import get_client

client = get_client("dv-solution")
pubs = list(
    client.records.list(
        "publisher",
        filter="customizationprefix ne 'none' and uniquename ne 'MicrosoftCorporation'",
        select=["publisherid", "uniquename", "friendlyname", "customizationprefix"],
        top=20,
    )
)
for p in pubs:
    print(
        f"{p.get('uniquename')} | prefix={p.get('customizationprefix')} | "
        f"{p.get('friendlyname')} | {p.get('publisherid')}"
    )

print("--- solutions ---")
sols = list(
    client.records.list(
        "solution",
        filter="uniquename eq 'Julekalender'",
        select=["solutionid", "uniquename", "friendlyname", "version", "_publisherid_value"],
        top=5,
    )
)
for s in sols:
    print(s)
if not sols:
    print("(no Julekalender solution yet)")
