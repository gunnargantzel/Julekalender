"""Create model-driven app + Jul Calendar App security role + application user for Function MI."""
from __future__ import annotations

import json
import re
import shutil
import subprocess
import sys
import uuid
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from auth import get_client

SOLUTION = "Julekalender"
ENV = "https://gunnar.crm4.dynamics.com"
ENTITIES = [
    "jul_kalender",
    "jul_luke",
    "jul_enhet",
    "jul_trekning",
    "jul_gevinst",
    "jul_auditlog",
]
# Function App system-assigned MI from Bicep output
FUNCTION_PRINCIPAL_ID = "a3898061-df70-46f1-8f9c-69a9d6c40f1e"
FUNCTION_APP_ID_URI_NAME = "jul-func-dataverse"

DATAVERSE_JS = str(
    Path.home()
    / "AppData/Roaming/npm/node_modules/@microsoft/dataverse/bin/dataverse.js"
)
NODE = shutil.which("node") or "node"


def api(method: str, path: str, body: dict | None = None) -> str:
    args = [
        NODE,
        DATAVERSE_JS,
        "api",
        "request",
        "--target",
        "dataverse",
        "--method",
        method,
        "--path",
        path,
        "--environment",
        ENV,
        "--context",
        "app=dataverse-skills/1.5.0;skill=dv-admin;agent=cursor",
    ]
    if body is not None:
        f = Path("scripts/_tmp_body.json")
        f.write_text(json.dumps(body), encoding="utf-8")
        args += ["--body-file", str(f)]
    proc = subprocess.run(args, capture_output=True, text=True, check=False)
    out = (proc.stdout or "") + (proc.stderr or "")
    print(f"{method} {path} -> {proc.returncode}")
    if proc.returncode != 0:
        print(out[:800])
    return out


def add_to_solution(component_id: str, component_type: int):
    api(
        "POST",
        "/api/data/v9.2/AddSolutionComponent",
        {
            "ComponentId": component_id,
            "ComponentType": component_type,
            "SolutionUniqueName": SOLUTION,
            "AddRequiredComponents": False,
        },
    )


def get_metadata_id(logical: str) -> str | None:
    out = api(
        "GET",
        f"/api/data/v9.2/EntityDefinitions(LogicalName='{logical}')?%24select=MetadataId",
    )
    m = re.search(r'"MetadataId"\s*:\s*"([^"]+)"', out)
    return m.group(1) if m else None


def ensure_app(client):
    app_unique = "jul_Julekalender"
    existing = list(
        client.records.list(
            "appmodule",
            filter=f"uniquename eq '{app_unique}'",
            select=["appmoduleid"],
            top=1,
        )
    )
    if existing:
        app_id = existing[0]["appmoduleid"]
        print(f"App exists {app_id}")
    else:
        # Omit nullable fields that reject null
        app_id = client.records.create(
            "appmodule",
            {
                "uniquename": app_unique,
                "name": "Julekalender",
                "description": "Administrasjon av NFC-julekalender",
                "clienttype": 4,
            },
        )
        print(f"Created app {app_id}")
    add_to_solution(app_id, 80)

    subareas = "".join(
        f'<SubArea Id="sub_{e}" Entity="{e}" Client="All,Outlook,OutlookLaptopClient,OutlookWorkstationClient,Web" '
        f'AvailableOffline="true" PassParams="false" Sku="All,OnPremise,Live,SPLA" />'
        for e in ENTITIES
    )
    sitemap_xml = (
        '<SiteMap IntroducedVersion="1.0">'
        '<Area Id="area_jul" ResourceId="SitemapDesigner.NewTitle" DescriptionResourceId="SitemapDesigner.NewTitle" ShowGroups="true" IntroducedVersion="1.0">'
        '<Group Id="group_jul" ResourceId="SitemapDesigner.NewGroup" DescriptionResourceId="SitemapDesigner.NewGroup" IntroducedVersion="1.0" IsProfile="false">'
        + subareas
        + "</Group></Area></SiteMap>"
    )
    sm = list(
        client.records.list(
            "sitemap",
            filter="sitemapnameunique eq 'jul_julekalender_sitemap'",
            select=["sitemapid"],
            top=1,
        )
    )
    if sm:
        sm_id = sm[0]["sitemapid"]
        client.records.update("sitemap", sm_id, {"sitemapxml": sitemap_xml})
    else:
        sm_id = client.records.create(
            "sitemap",
            {
                "sitemapname": "Julekalender Sitemap",
                "sitemapnameunique": "jul_julekalender_sitemap",
                "sitemapxml": sitemap_xml,
            },
        )
    print(f"Sitemap {sm_id}")
    add_to_solution(sm_id, 62)

    components = []
    for e in ENTITIES:
        mid = get_metadata_id(e)
        if mid:
            components.append({"typeid": "1", "id": mid})
    components.append({"typeid": "62", "id": sm_id})
    api(
        "POST",
        "/api/data/v9.2/AddAppComponents",
        {"AppId": app_id, "Components": components},
    )
    api(
        "POST",
        "/api/data/v9.2/PublishXml",
        {
            "ParameterXml": "<importexportxml><entities>"
            + "".join(f"<entity>{e}</entity>" for e in ENTITIES)
            + "</entities><apps><app>"
            + app_unique
            + "</app></apps></importexportxml>"
        },
    )
    api("POST", "/api/data/v9.2/PublishAllXml", {})
    return app_id


def ensure_security_role(client):
    role_name = "Jul Calendar App"
    existing = list(
        client.records.list(
            "role",
            filter=f"name eq '{role_name}'",
            select=["roleid", "name"],
            top=5,
        )
    )
    # Prefer non-business-unit duplicates — take first
    if existing:
        role_id = existing[0]["roleid"]
        print(f"Role exists {role_id}")
    else:
        # Need business unit
        bus = list(
            client.records.list(
                "businessunit",
                filter="parentbusinessunitid eq null",
                select=["businessunitid", "name"],
                top=1,
            )
        )
        if not bus:
            raise SystemExit("No root BU")
        role_id = client.records.create(
            "role",
            {
                "name": role_name,
                "businessunitid@odata.bind": f"/businessunits({bus[0]['businessunitid']})",
            },
        )
        print(f"Created role {role_id}")
    add_to_solution(role_id, 20)

    # Privilege depth: Organization = 4 for Create/Read/Write/Append/AppendTo; no Delete
    # Use RolePrivileges via Associate / privilege template
    # Simpler approach: set privileges via Web API for each entity
    for logical in ENTITIES:
        out = api(
            "GET",
            f"/api/data/v9.2/EntityDefinitions(LogicalName='{logical}')/Privileges?%24select=Name,PrivilegeId",
        )
        # Parse privilege names like prvCreatejul_kalender
        ids = re.findall(
            r'"Name"\s*:\s*"(prv(?:Create|Read|Write|Append|AppendTo)[^"]*)"[^}]*"PrivilegeId"\s*:\s*"([^"]+)"',
            out,
            flags=re.S,
        )
        # Fallback looser parse
        if not ids:
            names = re.findall(r'"Name"\s*:\s*"(prv[^"]+)"', out)
            pids = re.findall(r'"PrivilegeId"\s*:\s*"([^"]+)"', out)
            # zip carefully by scanning blocks
            blocks = out.split('"Name"')
            for block in blocks[1:]:
                nm = re.search(r'^\s*:\s*"([^"]+)"', block)
                pid = re.search(r'"PrivilegeId"\s*:\s*"([^"]+)"', block)
                if nm and pid:
                    n = nm.group(1)
                    if n.startswith("prv") and not n.startswith("prvDelete") and any(
                        x in n for x in ("Create", "Read", "Write", "Append")
                    ):
                        ids.append((n, pid.group(1)))

        for name, pid in ids:
            if "Delete" in name:
                continue
            # depth 4 = Organization
            api(
                "POST",
                f"/api/data/v9.2/roles({role_id})/roleprivileges_association/$ref",
                {
                    "@odata.id": f"{ENV}/api/data/v9.2/privileges({pid})",
                },
            )
            # Also set depth via roleprivileges entity if association alone is insufficient
        print(f"Privileges linked for {logical}: {len(ids)}")

    # Set privilege depth Organization via UpdateRolePrivileges action if available
    # Collect privilege ids again for UpdateRolePrivileges
    priv_payload = []
    for logical in ENTITIES:
        out = api(
            "GET",
            f"/api/data/v9.2/privileges?%24filter=startswith(name,'prvCreate{logical}') or startswith(name,'prvRead{logical}') or startswith(name,'prvWrite{logical}') or startswith(name,'prvAppend{logical}') or startswith(name,'prvAppendTo{logical}')&%24select=privilegeid,name",
        )
        for m in re.finditer(
            r'"name"\s*:\s*"(prv[^"]+)"[^}]*"privilegeid"\s*:\s*"([^"]+)"|'
            r'"privilegeid"\s*:\s*"([^"]+)"[^}]*"name"\s*:\s*"(prv[^"]+)"',
            out,
            flags=re.I | re.S,
        ):
            name = m.group(1) or m.group(4)
            pid = m.group(2) or m.group(3)
            if name and "Delete" not in name:
                priv_payload.append(
                    {
                        "PrivilegeId": pid,
                        "Depth": "Global",  # Organization
                    }
                )
    if priv_payload:
        api(
            "POST",
            f"/api/data/v9.2/roles({role_id})/Microsoft.Dynamics.CRM.ReplacePrivilegesRole",
            {"Privileges": [{"PrivilegeId": p["PrivilegeId"], "Depth": 3} for p in priv_payload]},
        )
        # Depth: 0 Basic, 1 Local, 2 Deep, 3 Global(Organization)
    return role_id


def ensure_application_user(client, role_id: str):
    """Create Dataverse application user for Function App managed identity."""
    # Check existing by azureactivedirectoryobjectid
    existing = list(
        client.records.list(
            "systemuser",
            filter=f"azureactivedirectoryobjectid eq {FUNCTION_PRINCIPAL_ID}",
            select=["systemuserid", "fullname", "applicationid"],
            top=1,
        )
    )
    if existing:
        user_id = existing[0]["systemuserid"]
        print(f"App user exists {user_id}")
    else:
        bus = list(
            client.records.list(
                "businessunit",
                filter="parentbusinessunitid eq null",
                select=["businessunitid"],
                top=1,
            )
        )
        # Application users are created via systemuser with applicationid / azureactivedirectoryobjectid
        # First ensure Entra app exists — for MI, applicationid is the MI's app id (= principal id for system-assigned? Actually for MSI the appId equals the service principal's appId which equals object id for system-assigned MI in some cases)
        # System-assigned MI: ApplicationId (client id) differs from Object ID.
        # Fetch from Azure.
        import subprocess as sp

        sp_out = sp.run(
            [
                "az",
                "ad",
                "sp",
                "show",
                "--id",
                FUNCTION_PRINCIPAL_ID,
                "--query",
                "{appId:appId,id:id,displayName:displayName}",
                "-o",
                "json",
            ],
            capture_output=True,
            text=True,
            check=False,
        )
        print(sp_out.stdout)
        info = json.loads(sp_out.stdout)
        app_id = info["appId"]
        # Create via Web API
        out = api(
            "POST",
            "/api/data/v9.2/systemusers",
            {
                "applicationid": app_id,
                "azureactivedirectoryobjectid": FUNCTION_PRINCIPAL_ID,
                "businessunitid@odata.bind": f"/businessunits({bus[0]['businessunitid']})",
                "firstname": "Jul",
                "lastname": "Function App",
            },
        )
        m = re.search(r"systemusers\(([^)]+)\)", out)
        if not m:
            # try OData-EntityId header style in output
            m = re.search(r"([0-9a-fA-F-]{36})", out)
        user_id = m.group(1) if m else None
        # Re-query
        existing = list(
            client.records.list(
                "systemuser",
                filter=f"azureactivedirectoryobjectid eq {FUNCTION_PRINCIPAL_ID}",
                select=["systemuserid"],
                top=1,
            )
        )
        user_id = existing[0]["systemuserid"] if existing else user_id
        print(f"Created app user {user_id}")

    # Assign role
    api(
        "POST",
        f"/api/data/v9.2/systemusers({user_id})/systemuserroles_association/$ref",
        {"@odata.id": f"{ENV}/api/data/v9.2/roles({role_id})"},
    )
    print("Role assigned to application user")
    return user_id


def verify_calendar_lookup(client):
    cols = client.tables.list_columns("jul_luke", select=["LogicalName", "AttributeType"])
    names = sorted(c.get("LogicalName") for c in cols)
    print("jul_luke columns:", [n for n in names if n and n.startswith("jul_")])
    if "jul_calendarid" not in names:
        print("Creating missing jul_CalendarId lookup")
        client.tables.create_lookup_field(
            referencing_table="jul_luke",
            lookup_field_name="jul_CalendarId",
            referenced_table="jul_kalender",
            display_name="Kalender",
            solution=SOLUTION,
        )


def main():
    client = get_client("dv-admin")
    verify_calendar_lookup(client)
    try:
        ensure_app(client)
    except Exception as e:  # noqa: BLE001
        print(f"App error: {e}")
        # retry omit via raw API
        out = api(
            "POST",
            "/api/data/v9.2/appmodules",
            {
                "uniquename": "jul_Julekalender",
                "name": "Julekalender",
                "description": "Administrasjon av NFC-julekalender",
                "clienttype": 4,
            },
        )
        print(out[:500])
    role_id = ensure_security_role(client)
    ensure_application_user(client, role_id)
    print("DONE app+role+user")


if __name__ == "__main__":
    main()
