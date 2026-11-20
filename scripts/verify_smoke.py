import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from auth import get_client

c = get_client("dv-query")
print("kalender", len(list(c.records.list("jul_kalender", select=["jul_name"], top=5))))
print("luke", len(list(c.records.list("jul_luke", select=["jul_prizename"], top=10))))
print("enhet", len(list(c.records.list("jul_enhet", select=["jul_tokenhash"], top=5))))
apps = list(
    c.records.list(
        "appmodule",
        filter="name eq 'Julekalender'",
        select=["name", "uniquename", "appmoduleid"],
        top=3,
    )
)
print("apps", apps)
views = list(
    c.records.list(
        "savedquery",
        filter="name eq 'Alle luker'",
        select=["name", "savedqueryid"],
        top=3,
    )
)
print("views", views)
