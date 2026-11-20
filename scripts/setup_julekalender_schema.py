"""Create Julekalender solution, tables, lookups, alternate keys, forms, views, model-driven app."""
from __future__ import annotations

import json
import sys
import time
import uuid
from enum import IntEnum
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from auth import get_client

SOLUTION = "Julekalender"
PUBLISHER_UNIQUE = "Julekalender"
PREFIX = "jul"


class LukeStatus(IntEnum):
    available = 1
    won = 2
    closed = 3


class TrekningResult(IntEnum):
    lose = 0
    win = 1


class GevinstStatus(IntEnum):
    unclaimed = 0
    claimed = 1
    finaldistributed = 2


def retry(fn, attempts=8, delay=5):
    last = None
    for i in range(attempts):
        try:
            return fn()
        except Exception as e:  # noqa: BLE001
            last = e
            msg = str(e).lower()
            if i == attempts - 1:
                raise
            if any(x in msg for x in ("lock", "0x80040216", "0x80060891", "metadata", "another customization")):
                print(f"  retry {i+1}/{attempts}: {e}")
                time.sleep(delay)
                continue
            raise
    raise last


def ensure_solution(client):
    pubs = list(
        client.records.list(
            "publisher",
            filter=f"uniquename eq '{PUBLISHER_UNIQUE}'",
            select=["publisherid", "customizationprefix"],
            top=1,
        )
    )
    if not pubs:
        raise SystemExit("Publisher Julekalender (jul) not found. Create it first.")
    publisher_id = pubs[0]["publisherid"]
    print(f"Publisher: {publisher_id} prefix={pubs[0].get('customizationprefix')}")

    sols = list(
        client.records.list(
            "solution",
            filter=f"uniquename eq '{SOLUTION}'",
            select=["solutionid", "uniquename"],
            top=1,
        )
    )
    if sols:
        print(f"Solution exists: {sols[0]['solutionid']}")
        return sols[0]["solutionid"], publisher_id

    sid = client.records.create(
        "solution",
        {
            "uniquename": SOLUTION,
            "friendlyname": "Julekalender",
            "version": "1.0.0.0",
            "description": "NFC julekalender for ansatte",
            "publisherid@odata.bind": f"/publishers({publisher_id})",
        },
    )
    print(f"Created solution: {sid}")
    return sid, publisher_id


def ensure_table(client, schema_name, columns, primary_column, display_name, display_collection):
    existing = client.tables.get(schema_name)
    if existing:
        print(f"Reusing table: {schema_name}")
        return existing

    def create():
        return client.tables.create(
            schema_name,
            columns,
            solution=SOLUTION,
            primary_column=primary_column,
            display_name=display_name,
            # display_collection may not be supported on all SDK versions
        )

    try:
        info = retry(create)
    except TypeError:
        info = retry(
            lambda: client.tables.create(
                schema_name,
                columns,
                solution=SOLUTION,
                primary_column=primary_column,
                display_name=display_name,
            )
        )
    print(f"Created table: {schema_name} -> {info}")
    return info


def ensure_lookup(client, referencing, field, referenced, display_name):
    cols = client.tables.list_columns(referencing, select=["LogicalName", "AttributeType"])
    logical = field.lower()
    if any(c.get("LogicalName") == logical for c in cols):
        print(f"Reusing lookup: {referencing}.{logical}")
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


def ensure_alternate_key(client, table, key_name, columns, display_name):
    try:
        keys = client.tables.get_alternate_keys(table)
    except Exception:  # noqa: BLE001
        keys = []
    existing_names = {
        (k.get("SchemaName") or k.get("schema_name") or k.get("LogicalName") or "").lower()
        for k in (keys or [])
    }
    if key_name.lower() in existing_names:
        print(f"Reusing alternate key: {table}.{key_name}")
        return

    def create():
        return client.tables.create_alternate_key(
            table, key_name, columns, display_name=display_name
        )

    retry(create)
    print(f"Created alternate key: {table}.{key_name} on {columns}")


def add_solution_component(client, component_id, component_type):
    # ComponentType 1=Entity, 60=Form, 26=View, 80=AppModule
    try:
        client.records.create  # noqa: B018 — just ensure client works
    except Exception:
        pass
    # Use unbound action via raw if SDK has no helper — try invoke if available
    from PowerPlatform.Dataverse.client import DataverseClient  # type: ignore

    # Prefer Web API via dataverse CLI fallback from shell; here use records if action supported
    # SDK clients often expose .actions or .request — keep simple via subprocess in shell if needed.
    print(f"NOTE: ensure component {component_id} type={component_type} in solution {SOLUTION}")


def create_or_update_main_form(client, entity, primary_name, extra_fields):
    """Mutate default main form to include key fields; publish later."""
    rows = list(
        client.records.list(
            "systemform",
            select=["formid", "name", "formxml"],
            filter=f"objecttypecode eq '{entity}' and type eq 2",
            top=5,
        )
    )
    if not rows:
        print(f"No main form for {entity}")
        return None
    # Prefer Information / main customizable form
    form = rows[0]
    for r in rows:
        if "information" in (r.get("name") or "").lower() or "hoved" in (r.get("name") or "").lower():
            form = r
            break
    form_id = form["formid"]
    xml = form.get("formxml") or ""
    # Ensure primary appears; Dataverse default forms usually already include primary name.
    # Add missing controls by appending cells into first section if absent.
    for field in [primary_name, *extra_fields]:
        if f'datafieldname="{field}"' in xml or f"datafieldname='{field}'" in xml:
            continue
        cell_id = str(uuid.uuid4()).upper()
        cell = (
            f'<cell id="{{{cell_id}}}" showlabel="true" locklevel="0">'
            f'<labels><label description="{field}" languagecode="1033" />'
            f'<label description="{field}" languagecode="1044" /></labels>'
            f'<control id="{field}" classid="{{4273EDBD-AC1D-40d3-9FB2-095C621B552D}}" '
            f'datafieldname="{field}" disabled="false" /></cell>'
        )
        # Insert before first </rows>
        if "</rows>" in xml:
            xml = xml.replace("</rows>", f"<row>{cell}</row></rows>", 1)
    client.records.update("systemform", form_id, {"formxml": xml, "name": f"{entity} Main"})
    print(f"Updated main form for {entity}: {form_id}")
    return form_id


def ensure_view(client, entity, name, primary, columns, object_type_code):
    existing = list(
        client.records.list(
            "savedquery",
            filter=f"returnedtypecode eq '{entity}' and name eq '{name}'",
            select=["savedqueryid", "name"],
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
    layout = f"""<grid name="resultset" object="{object_type_code}" jump="{primary}" select="1" icon="1" preview="1">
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


def get_otc(client, logical_name):
    # list_columns / get may not include OTC; use metadata via records is hard.
    # Fall back to EntityDefinitions through client if available.
    try:
        meta = client.tables.get(logical_name)
        for key in ("ObjectTypeCode", "object_type_code", "objectTypeCode"):
            if isinstance(meta, dict) and meta.get(key) is not None:
                return meta[key]
            if hasattr(meta, key):
                return getattr(meta, key)
            if hasattr(meta, "get") and meta.get(key) is not None:
                return meta.get(key)
    except Exception:  # noqa: BLE001
        pass
    return None


def ensure_app(client, app_unique, app_name, entities):
    existing = list(
        client.records.list(
            "appmodule",
            filter=f"uniquename eq '{app_unique}'",
            select=["appmoduleid", "uniquename", "name"],
            top=1,
        )
    )
    if existing:
        print(f"Reusing app: {existing[0]['appmoduleid']}")
        return existing[0]["appmoduleid"]

    # Minimal app module — sitemap added separately
    app_id = client.records.create(
        "appmodule",
        {
            "uniquename": app_unique,
            "name": app_name,
            "description": "Model-driven admin for NFC julekalender",
            "webresourceid": None,
            "url": None,
            "clienttype": 4,  # Unified Interface
        },
    )
    print(f"Created appmodule: {app_id}")
    return app_id


def main():
    client = get_client("dv-metadata")
    ensure_solution(client)

    # Phase 1: tables (no lookups yet)
    print("\n=== Tables ===")
    ensure_table(
        client,
        "jul_kalender",
        {
            "jul_year": "int",
            "jul_startdate": "datetime",
            "jul_lastdrawdate": "datetime",
            "jul_enddate": "datetime",
            "jul_status": "string",
            "jul_timezone": "string",
            "jul_maxdrawsperdoor": "int",
            "jul_maxattemptsperdevice": "int",
        },
        primary_column="jul_name",
        display_name="Kalender",
        display_collection="Kalendere",
    )
    ensure_table(
        client,
        "jul_enhet",
        {
            "jul_createdat": "datetime",
            "jul_lastseenat": "datetime",
        },
        primary_column="jul_tokenhash",
        display_name="Enhet",
        display_collection="Enheter",
    )
    ensure_table(
        client,
        "jul_luke",
        {
            "jul_date": "datetime",
            "jul_slot": "string",
            "jul_availablefrom": "datetime",
            "jul_status": LukeStatus,
            "jul_prizedescription": "string",  # memo via string if needed
            "jul_prizeimage": "string",
            "jul_winnerposition": "int",
            "jul_drawcount": "int",
            "jul_wonat": "datetime",
        },
        primary_column="jul_prizename",
        display_name="Luke",
        display_collection="Luker",
    )
    ensure_table(
        client,
        "jul_trekning",
        {
            "jul_drawnumber": "int",
            "jul_result": TrekningResult,
            "jul_createdat": "datetime",
            "jul_message": "string",
        },
        primary_column="jul_requestid",
        display_name="Trekning",
        display_collection="Trekninger",
    )
    ensure_table(
        client,
        "jul_gevinst",
        {
            "jul_wonat": "datetime",
            "jul_claimedat": "datetime",
            "jul_status": GevinstStatus,
        },
        primary_column="jul_claimcodehash",
        display_name="Gevinst",
        display_collection="Gevinster",
    )
    ensure_table(
        client,
        "jul_auditlog",
        {
            "jul_entityname": "string",
            "jul_entityid": "string",
            "jul_oldvalue": "string",
            "jul_newvalue": "string",
            "jul_actor": "string",
            "jul_createdat": "datetime",
        },
        primary_column="jul_action",
        display_name="Auditlogg",
        display_collection="Auditlogger",
    )

    print("\nWaiting for metadata propagation...")
    time.sleep(20)

    print("\n=== Lookups ===")
    ensure_lookup(client, "jul_luke", "jul_CalendarId", "jul_kalender", "Kalender")
    ensure_lookup(client, "jul_luke", "jul_WinnerDeviceId", "jul_enhet", "Vinnerenhet")
    ensure_lookup(client, "jul_trekning", "jul_LukeId", "jul_luke", "Luke")
    ensure_lookup(client, "jul_trekning", "jul_EnhetId", "jul_enhet", "Enhet")
    ensure_lookup(client, "jul_gevinst", "jul_LukeId", "jul_luke", "Luke")
    ensure_lookup(client, "jul_gevinst", "jul_EnhetId", "jul_enhet", "Enhet")

    print("\nWaiting after lookups...")
    time.sleep(20)

    print("\n=== Alternate keys ===")
    ensure_alternate_key(client, "jul_enhet", "jul_tokenhash_key", ["jul_tokenhash"], "Token hash")
    ensure_alternate_key(client, "jul_trekning", "jul_requestid_key", ["jul_requestid"], "Request id")
    ensure_alternate_key(
        client,
        "jul_trekning",
        "jul_luke_drawnumber_key",
        ["jul_lukeid", "jul_drawnumber"],
        "Luke + draw number",
    )
    ensure_alternate_key(client, "jul_gevinst", "jul_lukeid_key", ["jul_lukeid"], "Luke")

    print("\n=== Forms ===")
    form_specs = {
        "jul_kalender": ("jul_name", ["jul_year", "jul_startdate", "jul_lastdrawdate", "jul_enddate", "jul_status", "jul_timezone", "jul_maxdrawsperdoor", "jul_maxattemptsperdevice"]),
        "jul_enhet": ("jul_tokenhash", ["jul_createdat", "jul_lastseenat"]),
        "jul_luke": ("jul_prizename", ["jul_date", "jul_slot", "jul_availablefrom", "jul_status", "jul_drawcount", "jul_winnerposition", "jul_prizeimage", "jul_wonat"]),
        "jul_trekning": ("jul_requestid", ["jul_drawnumber", "jul_result", "jul_createdat", "jul_message"]),
        "jul_gevinst": ("jul_claimcodehash", ["jul_wonat", "jul_claimedat", "jul_status"]),
        "jul_auditlog": ("jul_action", ["jul_entityname", "jul_entityid", "jul_actor", "jul_createdat"]),
    }
    for entity, (primary, extras) in form_specs.items():
        try:
            create_or_update_main_form(client, entity, primary, extras)
        except Exception as e:  # noqa: BLE001
            print(f"Form warning {entity}: {e}")

    print("\n=== Views ===")
    # OTC via CLI later if None — use placeholder and fix
    view_specs = [
        ("jul_kalender", "Aktive kalendere", "jul_name", ["jul_name", "jul_year", "jul_status", "jul_startdate", "jul_enddate"]),
        ("jul_luke", "Alle luker", "jul_prizename", ["jul_prizename", "jul_date", "jul_slot", "jul_status", "jul_drawcount"]),
        ("jul_enhet", "Alle enheter", "jul_tokenhash", ["jul_tokenhash", "jul_createdat", "jul_lastseenat"]),
        ("jul_trekning", "Alle trekninger", "jul_requestid", ["jul_requestid", "jul_drawnumber", "jul_result", "jul_createdat"]),
        ("jul_gevinst", "Alle gevinster", "jul_claimcodehash", ["jul_claimcodehash", "jul_status", "jul_wonat", "jul_claimedat"]),
        ("jul_auditlog", "Alle auditlogger", "jul_action", ["jul_action", "jul_entityname", "jul_actor", "jul_createdat"]),
    ]
    for entity, name, primary, cols in view_specs:
        otc = get_otc(client, entity) or 0
        try:
            ensure_view(client, entity, name, primary, cols, otc)
        except Exception as e:  # noqa: BLE001
            print(f"View warning {entity}: {e}")

    print("\n=== Model-driven app ===")
    try:
        ensure_app(client, "jul_Julekalender", "Julekalender", list(form_specs.keys()))
    except Exception as e:  # noqa: BLE001
        print(f"App warning: {e}")

    print("\nDONE schema setup")


if __name__ == "__main__":
    main()
