"""Continue: lookups, keys, forms, views, sitemap + model-driven app."""
from __future__ import annotations

import subprocess
import sys
import time
import uuid
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from auth import get_client

SOLUTION = "Julekalender"
ENV = "https://gunnar.crm4.dynamics.com"


def retry(fn, attempts=12, delay=8):
    last = None
    for i in range(attempts):
        try:
            return fn()
        except Exception as e:  # noqa: BLE001
            last = e
            msg = str(e).lower()
            transient = any(
                x in msg
                for x in (
                    "lock",
                    "0x80040216",
                    "0x80060891",
                    "metadata",
                    "another",
                    "entitycustomization",
                    "try again",
                    "timeout",
                )
            )
            if i == attempts - 1 or not transient:
                raise
            print(f"  retry {i+1}/{attempts}: {e}")
            time.sleep(delay)
    raise last


def ensure_lookup(client, referencing, field, referenced, display_name):
    cols = client.tables.list_columns(referencing, select=["LogicalName"])
    logicals = {c.get("LogicalName", "").lower() for c in cols}
    candidates = {field.lower(), field.replace("Id", "id").lower(), f"{field.lower()}"}
    # Schema jul_CalendarId -> logical jul_calendarid
    if any(c in logicals for c in candidates) or any("calendar" in l and referencing == "jul_luke" and "device" not in l for l in logicals if field.lower().endswith("calendarid")):
        # more precise check
        pass
    simple = field.lower()
    if simple in logicals or simple.replace("id", "id") in logicals:
        # also check without case
        print(f"Reusing lookup: {referencing}.{simple}")
        return
    # Detect by suffix pattern
    for l in logicals:
        if l.endswith(field.lower().split("_")[-1]) and "lookup" in str(cols):
            pass
    # Check AttributeType Lookup
    detailed = client.tables.list_columns(referencing)
    for c in detailed:
        ln = (c.get("LogicalName") or "").lower()
        if ln == simple or ln == f"{PREFIX_SAFE(field)}":
            print(f"Reusing lookup: {referencing}.{ln}")
            return
        if field.lower().endswith("calendarid") and ln == "jul_calendarid":
            print(f"Reusing lookup: {referencing}.{ln}")
            return
        if field.lower().endswith("winnerdeviceid") and ln == "jul_winnerdeviceid":
            print(f"Reusing lookup: {referencing}.{ln}")
            return
        if field.lower().endswith("lukeid") and ln == "jul_lukeid":
            print(f"Reusing lookup: {referencing}.{ln}")
            return
        if field.lower().endswith("enhetid") and ln == "jul_enhetid":
            print(f"Reusing lookup: {referencing}.{ln}")
            return

    def create():
        return client.tables.create_lookup_field(
            referencing_table=referencing,
            lookup_field_name=field,
            referenced_table=referenced,
            display_name=display_name,
            solution=SOLUTION,
        )

    result = retry(create)
    print(f"Created lookup: {referencing}.{field} -> {referenced} ({result})")
    time.sleep(5)


def PREFIX_SAFE(field: str) -> str:
    return field.lower()


def ensure_alternate_key(client, table, key_name, columns, display_name):
    try:
        keys = client.tables.get_alternate_keys(table) or []
    except Exception:  # noqa: BLE001
        keys = []
    existing = {
        (k.get("SchemaName") or k.get("schema_name") or k.get("LogicalName") or "").lower()
        for k in keys
    }
    if key_name.lower() in existing:
        print(f"Reusing key: {table}.{key_name}")
        return

    def create():
        return client.tables.create_alternate_key(table, key_name, columns, display_name=display_name)

    retry(create)
    print(f"Created key: {table}.{key_name}")
    time.sleep(5)


def get_otc(logical_name: str) -> int:
    path = f"/api/data/v9.2/EntityDefinitions(LogicalName='{logical_name}')?%24select=ObjectTypeCode"
    proc = subprocess.run(
        [
            "dataverse",
            "api",
            "request",
            "--target",
            "dataverse",
            "--method",
            "GET",
            "--path",
            path,
            "--environment",
            ENV,
            "--context",
            "app=dataverse-skills/1.5.0;skill=dv-metadata;agent=cursor",
        ],
        capture_output=True,
        text=True,
        check=False,
    )
    out = proc.stdout + proc.stderr
    import re

    m = re.search(r'"ObjectTypeCode"\s*:\s*(\d+)', out)
    if not m:
        print(f"OTC not found for {logical_name}: {out[:300]}")
        return 0
    return int(m.group(1))


def publish_entities(entities):
    body = Path("scripts/_publish.json")
    ents = "".join(f"<entity>{e}</entity>" for e in entities)
    payload = {
        "ParameterXml": f"<importexportxml><entities>{ents}</entities></importexportxml>"
    }
    body.write_text(json_dumps(payload), encoding="utf-8")
    proc = subprocess.run(
        [
            "dataverse",
            "api",
            "request",
            "--target",
            "dataverse",
            "--method",
            "POST",
            "--path",
            "/api/data/v9.2/PublishXml",
            "--body-file",
            str(body),
            "--environment",
            ENV,
            "--context",
            "app=dataverse-skills/1.5.0;skill=dv-metadata;agent=cursor",
        ],
        capture_output=True,
        text=True,
        check=False,
    )
    print("Publish:", proc.returncode, (proc.stdout or proc.stderr)[:400])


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
        print(f"Reusing view: {name}")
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
    print(f"Created view: {name} ({vid})")
    return vid


def add_to_solution(component_id: str, component_type: int):
    body = Path("scripts/_add_component.json")
    body.write_text(
        json_dumps(
            {
                "ComponentId": component_id,
                "ComponentType": component_type,
                "SolutionUniqueName": SOLUTION,
                "AddRequiredComponents": False,
            }
        ),
        encoding="utf-8",
    )
    proc = subprocess.run(
        [
            "dataverse",
            "api",
            "request",
            "--target",
            "dataverse",
            "--method",
            "POST",
            "--path",
            "/api/data/v9.2/AddSolutionComponent",
            "--body-file",
            str(body),
            "--environment",
            ENV,
            "--context",
            "app=dataverse-skills/1.5.0;skill=dv-solution;agent=cursor",
        ],
        capture_output=True,
        text=True,
        check=False,
    )
    print(f"AddSolutionComponent {component_type} {component_id}: {proc.returncode}")


def json_dumps(obj):
    import json

    return json.dumps(obj)


def create_sitemap_and_app(client, entities_with_otc):
    # Create sitemap webresource-like appmodule component via appmodule + sitemap
    # SiteMap is stored as appmodulesiteMap / sitemap entity depending on API.
    # Modern approach: create appmodule then AddAppComponents

    app_unique = "jul_Julekalender"
    existing = list(
        client.records.list(
            "appmodule",
            filter=f"uniquename eq '{app_unique}'",
            select=["appmoduleid", "uniquename"],
            top=1,
        )
    )
    if existing:
        app_id = existing[0]["appmoduleid"]
        print(f"Reusing app: {app_id}")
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
        print(f"Created app: {app_id}")

    add_to_solution(app_id, 80)

    # Build Area/Group/SubArea sitemap XML
    subareas = []
    for logical, otc in entities_with_otc:
        sid = str(uuid.uuid4())
        subareas.append(
            f'<SubArea Id="sub_{logical}" Entity="{logical}" '
            f'Client="All,Outlook,OutlookLaptopClient,OutlookWorkstationClient,Web" '
            f'AvailableOffline="true" PassParams="false" Sku="All,OnPremise,Live,SPLA" />'
        )
    group_id = str(uuid.uuid4())
    area_id = str(uuid.uuid4())
    sitemap_xml = (
        '<SiteMap IntroducedVersion="1.0">'
        f'<Area Id="area_jul" ResourceId="SitemapDesigner.NewTitle" DescriptionResourceId="SitemapDesigner.NewTitle" ShowGroups="true" IntroducedVersion="1.0">'
        f'<Group Id="group_jul" ResourceId="SitemapDesigner.NewGroup" DescriptionResourceId="SitemapDesigner.NewGroup" IntroducedVersion="1.0" IsProfile="false">'
        + "".join(subareas)
        + "</Group></Area></SiteMap>"
    )

    # sitemap table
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
        print(f"Updated sitemap: {sm_id}")
    else:
        sm_id = client.records.create(
            "sitemap",
            {
                "sitemapname": "Julekalender Sitemap",
                "sitemapnameunique": "jul_julekalender_sitemap",
                "sitemapxml": sitemap_xml,
            },
        )
        print(f"Created sitemap: {sm_id}")

    # Bind sitemap to app via appmodulesitemap / AddAppComponents
    body = Path("scripts/_add_app_components.json")
    body.write_text(
        json_dumps(
            {
                "AppId": app_id,
                "Components": [
                    {"typeid": "1", "id": get_entity_metadata_id(logical)}
                    for logical, _ in entities_with_otc
                ]
                + [{"typeid": "62", "id": sm_id}],
            }
        ),
        encoding="utf-8",
    )
    # typeid 1 = entity, 62 = sitemap (commonly)
    proc = subprocess.run(
        [
            "dataverse",
            "api",
            "request",
            "--target",
            "dataverse",
            "--method",
            "POST",
            "--path",
            "/api/data/v9.2/AddAppComponents",
            "--body-file",
            str(body),
            "--environment",
            ENV,
            "--context",
            "app=dataverse-skills/1.5.0;skill=dv-metadata;agent=cursor",
        ],
        capture_output=True,
        text=True,
        check=False,
    )
    print("AddAppComponents:", proc.returncode, (proc.stdout or proc.stderr)[:500])

    # Publish app
    pub = Path("scripts/_publish_app.json")
    pub.write_text(json_dumps({"AppModuleId": app_id}), encoding="utf-8")
    proc2 = subprocess.run(
        [
            "dataverse",
            "api",
            "request",
            "--target",
            "dataverse",
            "--method",
            "POST",
            "--path",
            "/api/data/v9.2/PublishApp",
            "--body-file",
            str(pub),
            "--environment",
            ENV,
            "--context",
            "app=dataverse-skills/1.5.0;skill=dv-metadata;agent=cursor",
        ],
        capture_output=True,
        text=True,
        check=False,
    )
    print("PublishApp:", proc2.returncode, (proc2.stdout or proc2.stderr)[:400])
    return app_id


def get_entity_metadata_id(logical: str) -> str:
    path = f"/api/data/v9.2/EntityDefinitions(LogicalName='{logical}')?%24select=MetadataId"
    proc = subprocess.run(
        [
            "dataverse",
            "api",
            "request",
            "--target",
            "dataverse",
            "--method",
            "GET",
            "--path",
            path,
            "--environment",
            ENV,
            "--context",
            "app=dataverse-skills/1.5.0;skill=dv-metadata;agent=cursor",
        ],
        capture_output=True,
        text=True,
        check=False,
    )
    import re

    m = re.search(r'"MetadataId"\s*:\s*"([^"]+)"', proc.stdout + proc.stderr)
    return m.group(1) if m else str(uuid.uuid4())


def tweak_forms(client):
    specs = {
        "jul_kalender": ["jul_name", "jul_year", "jul_status", "jul_startdate", "jul_enddate"],
        "jul_luke": ["jul_prizename", "jul_date", "jul_slot", "jul_status", "jul_drawcount"],
        "jul_enhet": ["jul_tokenhash", "jul_createdat", "jul_lastseenat"],
        "jul_trekning": ["jul_requestid", "jul_drawnumber", "jul_result", "jul_createdat"],
        "jul_gevinst": ["jul_claimcodehash", "jul_status", "jul_wonat"],
        "jul_auditlog": ["jul_action", "jul_entityname", "jul_actor", "jul_createdat"],
    }
    for entity, fields in specs.items():
        rows = list(
            client.records.list(
                "systemform",
                select=["formid", "name", "formxml"],
                filter=f"objecttypecode eq '{entity}' and type eq 2",
                top=3,
            )
        )
        if not rows:
            print(f"No form for {entity}")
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
            add_to_solution(form["formid"], 60)
        else:
            print(f"Form ok {entity}")
            add_to_solution(form["formid"], 60)


def main():
    print("Waiting for customization lock to clear...")
    time.sleep(30)
    client = get_client("dv-metadata")

    print("=== Lookups ===")
    ensure_lookup(client, "jul_luke", "jul_CalendarId", "jul_kalender", "Kalender")
    ensure_lookup(client, "jul_luke", "jul_WinnerDeviceId", "jul_enhet", "Vinnerenhet")
    ensure_lookup(client, "jul_trekning", "jul_LukeId", "jul_luke", "Luke")
    ensure_lookup(client, "jul_trekning", "jul_EnhetId", "jul_enhet", "Enhet")
    ensure_lookup(client, "jul_gevinst", "jul_LukeId", "jul_luke", "Luke")
    ensure_lookup(client, "jul_gevinst", "jul_EnhetId", "jul_enhet", "Enhet")

    print("Waiting after lookups...")
    time.sleep(25)

    print("=== Alternate keys ===")
    ensure_alternate_key(client, "jul_enhet", "jul_tokenhash_key", ["jul_tokenhash"], "Token hash")
    ensure_alternate_key(client, "jul_trekning", "jul_requestid_key", ["jul_requestid"], "Request id")
    # Composite key may need logical names for lookup columns
    try:
        ensure_alternate_key(
            client,
            "jul_trekning",
            "jul_luke_drawnumber_key",
            ["jul_lukeid", "jul_drawnumber"],
            "Luke + draw number",
        )
    except Exception as e:  # noqa: BLE001
        print(f"Composite key warning: {e}")
    try:
        ensure_alternate_key(client, "jul_gevinst", "jul_lukeid_key", ["jul_lukeid"], "Luke")
    except Exception as e:  # noqa: BLE001
        print(f"Gevinst key warning: {e}")

    entities = [
        "jul_kalender",
        "jul_luke",
        "jul_enhet",
        "jul_trekning",
        "jul_gevinst",
        "jul_auditlog",
    ]
    for e in entities:
        meta = client.tables.get(e)
        mid = getattr(meta, "metadata_id", None) or (meta.get("metadata_id") if isinstance(meta, dict) else None)
        if mid:
            add_to_solution(mid, 1)

    print("=== Forms ===")
    tweak_forms(client)

    print("=== Views ===")
    otcs = {}
    for e in entities:
        otcs[e] = get_otc(e)
        print(f"OTC {e}={otcs[e]}")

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
            vid = ensure_view(client, entity, name, primary, cols, otcs[entity])
            add_to_solution(vid, 26)
        except Exception as e:  # noqa: BLE001
            print(f"View warning {name}: {e}")

    publish_entities(entities)

    print("=== Model-driven app ===")
    create_sitemap_and_app(client, [(e, otcs[e]) for e in entities])

    print("DONE")


if __name__ == "__main__":
    main()
