import base64
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from auth import get_client

dll = Path(__file__).resolve().parents[1] / "backend/plugins/bin/Release/net462/Julekalender.Plugins.dll"
client = get_client("dv-metadata")
content = base64.b64encode(dll.read_bytes()).decode()
asms = list(
    client.records.list(
        "pluginassembly",
        filter="name eq 'Julekalender.Plugins'",
        select=["pluginassemblyid", "version"],
        top=1,
    )
)
aid = asms[0]["pluginassemblyid"]
client.records.update(
    "pluginassembly",
    aid,
    {"content": content, "version": "1.0.0.4"},
)
print(f"updated {aid} bytes={dll.stat().st_size}")
