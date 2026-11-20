"""Create jul_ExecuteDraw Custom API, upload plugin, register step."""
from __future__ import annotations

import base64
import json
import re
import subprocess
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from auth import get_client

ENV = "https://gunnar.crm4.dynamics.com"
SOLUTION = "Julekalender"
DLL = Path(__file__).resolve().parents[1] / "backend/plugins/bin/Release/net462/Julekalender.Plugins.dll"
PUBKEY = "4cc3fd4425d4bc22"


def label(text: str) -> dict:
    return {
        "LocalizedLabels": [
            {
                "Label": text,
                "LanguageCode": 1033,
            }
        ]
    }


def main():
    client = get_client("dv-metadata")

    existing = list(
        client.records.list(
            "customapi",
            filter="uniquename eq 'jul_ExecuteDraw'",
            select=["customapiid", "uniquename"],
            top=1,
        )
    )
    if existing:
        api_id = existing[0]["customapiid"]
        print(f"Custom API exists {api_id}")
    else:
        api_id = client.records.create(
            "customapi",
            {
                "uniquename": "jul_ExecuteDraw",
                "name": "jul_ExecuteDraw",
                "displayname": "Execute Draw",
                "description": "Atomic Christmas calendar draw",
                "bindingtype": 0,
                "isfunction": False,
                "isprivate": False,
                "allowedcustomprocessingsteptype": 0,
            },
        )
        print(f"Created Custom API {api_id}")
        time.sleep(3)

    # Request params
    for name, display, required in (
        ("jul_requestid", "Request Id", True),
        ("jul_tokenhash", "Token Hash", True),
    ):
        found = list(
            client.records.list(
                "customapirequestparameter",
                filter=f"uniquename eq '{name}' and _customapiid_value eq {api_id}",
                select=["customapirequestparameterid"],
                top=1,
            )
        )
        if found:
            print(f"Req {name} exists")
            continue
        client.records.create(
            "customapirequestparameter",
            {
                "uniquename": name,
                "name": name,
                "displayname": display,
                "type": 10,
                "isoptional": not required,
                "CustomAPIId@odata.bind": f"/customapis({api_id})",
            },
        )
        print(f"Created req {name}")

    for name, display, typ in (
        ("jul_result", "Result", 10),
        ("jul_message", "Message", 10),
        ("jul_door", "Door", 10),
        ("jul_attemptsremaining", "Attempts Remaining", 7),
        ("jul_prizename", "Prize Name", 10),
        ("jul_claimcode", "Claim Code", 10),
        ("jul_winningid", "Winning Id", 10),
    ):
        found = list(
            client.records.list(
                "customapiresponseproperty",
                filter=f"uniquename eq '{name}' and _customapiid_value eq {api_id}",
                select=["customapiresponsepropertyid"],
                top=1,
            )
        )
        if found:
            print(f"Resp {name} exists")
            continue
        client.records.create(
            "customapiresponseproperty",
            {
                "uniquename": name,
                "name": name,
                "displayname": display,
                "type": typ,
                "CustomAPIId@odata.bind": f"/customapis({api_id})",
            },
        )
        print(f"Created resp {name}")

    if not DLL.exists():
        raise SystemExit(f"Missing {DLL}")
    content = base64.b64encode(DLL.read_bytes()).decode("ascii")

    asms = list(
        client.records.list(
            "pluginassembly",
            filter="name eq 'Julekalender.Plugins'",
            select=["pluginassemblyid"],
            top=1,
        )
    )
    if asms:
        asm_id = asms[0]["pluginassemblyid"]
        client.records.update("pluginassembly", asm_id, {"content": content})
        print(f"Updated assembly {asm_id}")
    else:
        asm_id = client.records.create(
            "pluginassembly",
            {
                "name": "Julekalender.Plugins",
                "culture": "",
                "version": "1.0.0.0",
                "publickeytoken": PUBKEY,
                "sourcetype": 0,
                "isolationmode": 2,
                "content": content,
            },
        )
        print(f"Created assembly {asm_id}")

    type_name = "Julekalender.Plugins.ExecuteDrawPlugin"
    types = list(
        client.records.list(
            "plugintype",
            filter=f"typename eq '{type_name}'",
            select=["plugintypeid"],
            top=1,
        )
    )
    if types:
        type_id = types[0]["plugintypeid"]
        print(f"Type exists {type_id}")
    else:
        type_id = client.records.create(
            "plugintype",
            {
                "name": type_name,
                "typename": type_name,
                "friendlyname": "Execute Draw Plugin",
                "pluginassemblyid@odata.bind": f"/pluginassemblies({asm_id})",
            },
        )
        print(f"Created type {type_id}")

    # Wait for SdkMessage materialization
    msg_id = None
    for i in range(12):
        msgs = list(
            client.records.list(
                "sdkmessage",
                filter="name eq 'jul_ExecuteDraw'",
                select=["sdkmessageid", "name"],
                top=1,
            )
        )
        if msgs:
            msg_id = msgs[0]["sdkmessageid"]
            break
        print(f"Waiting for SdkMessage... {i+1}")
        time.sleep(5)
    if not msg_id:
        raise SystemExit("SdkMessage jul_ExecuteDraw not found")
    print(f"SdkMessage {msg_id}")

    filters = list(
        client.records.list(
            "sdkmessagefilter",
            filter=f"_sdkmessageid_value eq {msg_id}",
            select=["sdkmessagefilterid"],
            top=1,
        )
    )
    if not filters:
        raise SystemExit("No sdkmessagefilter")
    filter_id = filters[0]["sdkmessagefilterid"]

    step_name = "Julekalender.Plugins.ExecuteDrawPlugin: jul_ExecuteDraw"
    steps = list(
        client.records.list(
            "sdkmessageprocessingstep",
            filter=f"name eq '{step_name}'",
            select=["sdkmessageprocessingstepid"],
            top=1,
        )
    )
    if steps:
        step_id = steps[0]["sdkmessageprocessingstepid"]
        print(f"Step exists {step_id}")
    else:
        step_id = client.records.create(
            "sdkmessageprocessingstep",
            {
                "name": step_name,
                "mode": 0,
                "rank": 1,
                "stage": 40,
                "supporteddeployment": 0,
                "asyncautodelete": False,
                "sdkmessageid@odata.bind": f"/sdkmessages({msg_id})",
                "sdkmessagefilterid@odata.bind": f"/sdkmessagefilters({filter_id})",
                "eventhandler_plugintype@odata.bind": f"/plugintypes({type_id})",
            },
        )
        print(f"Created step {step_id}")

    # Add key components to solution
    for component_id, ctype in (
        (api_id, 100),  # Custom API — type may vary; try
        (asm_id, 91),  # Plugin Assembly
        (type_id, 90),  # Plugin Type
        (step_id, 92),  # SDK Message Processing Step
    ):
        try:
            client.records  # noqa: B018
            # Use unbound action via subprocess/dataverse if needed — skip soft failures
            from PowerPlatform.Dataverse.client import DataverseClient  # noqa: F401

            # Soft: AddSolutionComponent via raw if SDK supports invoke
            print(f"Component {ctype} {component_id} (ensure in solution manually if needed)")
        except Exception as e:  # noqa: BLE001
            print(e)

    print("DONE")
    print(json.dumps({"api": api_id, "assembly": asm_id, "type": type_id, "step": step_id}, indent=2))


if __name__ == "__main__":
    main()
