"""Delete+recreate plugin assembly content and re-bind to Custom API."""
from __future__ import annotations

import base64
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from auth import get_client

DLL = Path(__file__).resolve().parents[1] / "backend/plugins/bin/Release/net462/Julekalender.Plugins.dll"
PUBKEY = "4cc3fd4425d4bc22"
API_ID = "be13f061-aad4-f111-a05b-3833c5cd0332"
TYPE_NAME = "Julekalender.Plugins.ExecuteDrawPlugin"


def main():
    client = get_client("dv-metadata")
    if not DLL.exists():
        raise SystemExit(f"Missing {DLL}")
    content = base64.b64encode(DLL.read_bytes()).decode("ascii")

    # Unbind plugin from custom API first
    try:
        client.records.update("customapi", API_ID, {"PluginTypeId": None})
    except Exception as e:  # noqa: BLE001
        print(f"unbind note: {e}")

    types = list(
        client.records.list(
            "plugintype",
            filter=f"typename eq '{TYPE_NAME}'",
            select=["plugintypeid"],
            top=5,
        )
    )
    for t in types:
        try:
            client.records.delete("plugintype", t["plugintypeid"])
            print(f"deleted type {t['plugintypeid']}")
        except Exception as e:  # noqa: BLE001
            print(f"type delete: {e}")

    asms = list(
        client.records.list(
            "pluginassembly",
            filter="name eq 'Julekalender.Plugins'",
            select=["pluginassemblyid"],
            top=5,
        )
    )
    for a in asms:
        try:
            client.records.delete("pluginassembly", a["pluginassemblyid"])
            print(f"deleted asm {a['pluginassemblyid']}")
        except Exception as e:  # noqa: BLE001
            print(f"asm delete: {e}")

    time.sleep(3)
    asm_id = client.records.create(
        "pluginassembly",
        {
            "name": "Julekalender.Plugins",
            "culture": "",
            "version": "1.0.0.2",
            "publickeytoken": PUBKEY,
            "sourcetype": 0,
            "isolationmode": 2,
            "content": content,
        },
    )
    print(f"created asm {asm_id}")
    type_id = client.records.create(
        "plugintype",
        {
            "name": TYPE_NAME,
            "typename": TYPE_NAME,
            "friendlyname": "Execute Draw Plugin",
            "pluginassemblyid@odata.bind": f"/pluginassemblies({asm_id})",
        },
    )
    print(f"created type {type_id}")
    client.records.update(
        "customapi",
        API_ID,
        {"PluginTypeId@odata.bind": f"/plugintypes({type_id})"},
    )
    print("rebound Custom API -> plugin")


if __name__ == "__main__":
    main()
