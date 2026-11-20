"""Forms, views, model-driven app — continue after lookups/keys."""
from __future__ import annotations

import json
import re
import shutil
import subprocess
import sys
import time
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
        "app=dataverse-skills/1.5.0;skill=dv-metadata;agent=cursor",
    ]
    if body is not None:
        body_file = Path("scripts/_tmp_body.json")
        body_file.write_text(json.dumps(body), encoding="utf-8")
        args.extend(["--body-file", str(body_file)])
    proc = subprocess.run(args, capture_output=True, text=True, check=False)
    out = (proc.stdout or "") + (proc.stderr or "")
    if proc.returncode != 0:
        print(f"API {method} {path} rc={proc.returncode}: {out[:500]}")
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


def get_otc(logical: str) -> int:
    out = api(
        "GET",
        f"/api/data/v9.2/EntityDefinitions(LogicalName='{logical}')?%24select=ObjectTypeCode,MetadataId",
    )
    m = re.search(r'"ObjectTypeCode"\s*:\s*(\d+)', out)
    return int(m.group(1)) if m else 0


def get_metadata_id(logical: str) -> str | None:
    out = api(
        "GET",
        f"/api/data/v9.2/EntityDefinitions(LogicalName='{logical}')?%24select=MetadataId",
    )
    m = re.search(r'"MetadataId"\s*:\s*"([^"]+)"', out)
    return m.group(1) if m else None


def ensure_view(client, entity, name, primary, columns, otc):
    existing = list(
        client.records.list(
            "savedquery",
            filter=f"returnedtypecode eq '{entity}' and name eq '{name}'",
            select=["savedqueryid"],
            top=1,
        )
    )
    if existing:
        print(f"Reusing view {name}")
        add_to_solution(existing[0]["savedqueryid"], 26)
        return existing[0]["savedqueryid"]
    attrs = "\n".join(f'    <attribute name="{c}" />' for c in columns)
    fetch = f"""<fetch version="1.0" output-format="xml-platform" mapping="logical" distinct="false">
  <entity name="{entity}">
{attrs}
    <order attribute="{primary}" descending="false" />
    <filter type="and"><condition attribute="statecode" operator="eq" value="0" /></filter>
  </entity>
</fetch>"""
    cells = "\n".join(f'    <cell name="{c}" width="150" />' for c in columns)
    layout = f"""<grid name="resultset" object="{otc}" jump="{primary}" select="1" icon="1" preview="1">
  <row name="result" id="{entity}id">
{cells}
  </row>
</grid>"""
    vid = client.records.create(
        "savedquery",
        {
            "name": name,
            "returnedtypecode": entity,
            "querytype": 0,
            "fetchxml": fetch,
            "layoutxml": layout,
            "isdefault": True,
            "iscustomizable": {"Value": True},
        },
    )
    print(f"Created view {name}: {vid}")
    add_to_solution(vid, 26)
    return vid


def tweak_forms(client):
    specs = {
        "jul_kalender": ["jul_name", "jul_year", "jul_status", "jul_startdate", "jul_enddate"],
        "jul_luke": ["jul_prizename", "jul_date", "jul_slot", "jul_status", "jul_drawcount", "jul_calendarid"],
        "jul_enhet": ["jul_tokenhash", "jul_createdat", "jul_lastseenat"],
        "jul_trekning": ["jul_requestid", "jul_drawnumber", "jul_result", "jul_lukeid", "jul_enhetid"],
        "jul_gevinst": ["jul_claimcodehash", "jul_status", "jul_wonat", "jul_lukeid"],
        "jul_auditlog": ["jul_action", "jul_entityname", "jul_actor", "jul_createdat"],
    }
    for entity, fields in specs.items():
        rows = list(
            client.records.list(
                "systemform",
                select=["formid", "name", "formxml"],
                filter=f"objecttypecode eq '{entity}' and type eq 2",
                top=5,
            )
        )
        if not rows:
            print(f"No form {entity}")
            continue
        form = rows[0]
        xml = form.get("formxml") or ""
        changed = False
        for field in fields:
            if f'datafieldname="{field}"' in xml:
                continue
            cell_id = str(uuid.uuid4()).upper()
            cell = (
                f'<cell id="{{{cell_id}}}" showlabel="true">'
                f'<labels><label description="{field}" languagecode="1033" /></labels>'
                f'<control id="{field}" classid="{{4273EDBD-AC1D-40d3-9FB2-095C621B552D}}" '
                f'datafieldname="{field}" disabled="false" /></cell>'
            )
            if "</rows>" in xml:
                xml = xml.replace("</rows>", f"<row>{cell}</row></rows>", 1)
                changed = True
        if changed:
            client.records.update("systemform", form["formid"], {"formxml": xml})
            print(f"Updated form {entity}")
        else:
            print(f"Form ok {entity}")
        add_to_solution(form["formid"], 60)


def ensure_composite_key(client):
    try:
        keys = client.tables.get_alternate_keys("jul_trekning") or []
    except Exception as e:  # noqa: BLE001
        print(f"keys list failed: {e}")
        keys = []
    names = []
    for k in keys:
        if hasattr(k, "schema_name"):
            names.append(str(k.schema_name).lower())
        elif isinstance(k, dict):
            names.append(str(k.get("SchemaName") or k.get("schema_name") or "").lower())
        else:
            names.append(str(k).lower())
    if any("luke_drawnumber" in n or "lukeid" in n and "draw" in n for n in names):
        print("Composite key exists")
        return
    try:
        client.tables.create_alternate_key(
            "jul_trekning",
            "jul_luke_drawnumber_key",
            ["jul_lukeid", "jul_drawnumber"],
            display_name="Luke + draw number",
        )
        print("Created composite key")
    except Exception as e:  # noqa: BLE001
        print(f"Composite key: {e}")


def create_app(client, otcs: dict[str, int]):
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
        print(f"Reusing app {app_id}")
    else:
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

    subareas = []
    for logical in ENTITIES:
        subareas.append(
            f'<SubArea Id="sub_{logical}" Entity="{logical}" '
            f'Client="All,Outlook,OutlookLaptopClient,OutlookWorkstationClient,Web" '
            f'AvailableOffline="true" PassParams="false" Sku="All,OnPremise,Live,SPLA" />'
        )
    sitemap_xml = (
        '<SiteMap IntroducedVersion="1.0">'
        '<Area Id="area_jul" ResourceId="SitemapDesigner.NewTitle" '
        'DescriptionResourceId="SitemapDesigner.NewTitle" ShowGroups="true" IntroducedVersion="1.0">'
        '<Group Id="group_jul" ResourceId="SitemapDesigner.NewGroup" '
        'DescriptionResourceId="SitemapDesigner.NewGroup" IntroducedVersion="1.0" IsProfile="false">'
        + "".join(subareas)
        + "</Group></Area></SiteMap>"
    )
    sm_existing = list(
        client.records.list(
            "sitemap",
            filter="sitemapnameunique eq 'jul_julekalender_sitemap'",
            select=["sitemapid"],
            top=1,
        )
    )
    if sm_existing:
        sm_id = sm_existing[0]["sitemapid"]
        client.records.update("sitemap", sm_id, {"sitemapxml": sitemap_xml})
        print(f"Updated sitemap {sm_id}")
    else:
        sm_id = client.records.create(
            "sitemap",
            {
                "sitemapname": "Julekalender Sitemap",
                "sitemapnameunique": "jul_julekalender_sitemap",
                "sitemapxml": sitemap_xml,
            },
        )
        print(f"Created sitemap {sm_id}")

    components = []
    for logical in ENTITIES:
        mid = get_metadata_id(logical)
        if mid:
            components.append({"type": 1, "id": mid})
    components.append({"type": 62, "id": sm_id})

    # AddAppComponents expects AppModuleComponents collection
    out = api(
        "POST",
        "/api/data/v9.2/AddAppComponents",
        {
            "AppId": app_id,
            "Components": [{"typeid": str(c["type"]), "id": c["id"]} for c in components],
        },
    )
    print("AddAppComponents:", out[:400])

    # Fallback: appmodulesitemaps relationship
    try:
        client.records.create(
            "appmodulesiteMap",
            {
                "appmoduleid@odata.bind": f"/appmodules({app_id})",
                "sitemapid@odata.bind": f"/sitemaps({sm_id})",
            },
        )
    except Exception as e:  # noqa: BLE001
        print(f"appmodulesitemap bind: {e}")

    pub = api("POST", "/api/data/v9.2/PublishXml", {
        "ParameterXml": "<importexportxml><entities>"
        + "".join(f"<entity>{e}</entity>" for e in ENTITIES)
        + "</entities></importexportxml>"
    })
    print("PublishXml:", pub[:200])
    pub2 = api("POST", f"/api/data/v9.2/appmodules({app_id})/Microsoft.Dynamics.CRM.PublishApp", {})
    # try PublishAllXml
    api("POST", "/api/data/v9.2/PublishAllXml", {})
    print("Publish done")
    return app_id


def main():
    print("dataverse bin:", DATAVERSE, Path(DATAVERSE).exists() if DATAVERSE else False)
    client = get_client("dv-metadata")
    ensure_composite_key(client)

    for e in ENTITIES:
        mid = get_metadata_id(e)
        if mid:
            add_to_solution(mid, 1)
            print(f"Solution+entity {e}")

    tweak_forms(client)

    otcs = {e: get_otc(e) for e in ENTITIES}
    print("OTCs", otcs)
    views = [
        ("jul_kalender", "Aktive kalendere", "jul_name", ["jul_name", "jul_year", "jul_status", "jul_startdate", "jul_enddate"]),
        ("jul_luke", "Alle luker", "jul_prizename", ["jul_prizename", "jul_date", "jul_slot", "jul_status", "jul_drawcount"]),
        ("jul_enhet", "Alle enheter", "jul_tokenhash", ["jul_tokenhash", "jul_createdat", "jul_lastseenat"]),
        ("jul_trekning", "Alle trekninger", "jul_requestid", ["jul_requestid", "jul_drawnumber", "jul_result", "jul_createdat"]),
        ("jul_gevinst", "Alle gevinster", "jul_claimcodehash", ["jul_claimcodehash", "jul_status", "jul_wonat", "jul_claimedat"]),
        ("jul_auditlog", "Alle auditlogger", "jul_action", ["jul_action", "jul_entityname", "jul_actor", "jul_createdat"]),
    ]
    for entity, name, primary, cols in views:
        try:
            ensure_view(client, entity, name, primary, cols, otcs[entity])
        except Exception as e:  # noqa: BLE001
            print(f"View {name}: {e}")

    create_app(client, otcs)
    print("DONE forms/views/app")


if __name__ == "__main__":
    main()
