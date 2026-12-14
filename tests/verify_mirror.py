"""Optional integration check. Downloads public assets without credentials or running JARs."""
import hashlib
import json
import pathlib
import re
import subprocess
import tempfile
import zipfile

source = pathlib.Path("src/STOK/Program.cs").read_text(encoding="utf8")
manifest = json.loads(pathlib.Path("modpack/manifest.json").read_text(encoding="utf8"))
config = dict(re.findall(r'const string (\w+) = "([^"]+)";', source))
repo = "https://github.com/AsakiQ/STOK-Launcher/releases/download/"

def get(url, dest, alg, digest):
    if not url.startswith(repo):
        raise ValueError("Unexpected origin")
    subprocess.run(["curl", "--proto", "=https", "--proto-redir", "=https", "--retry", "3",
                    "--max-time", "600", "-fsSL", url, "-o", str(dest)],check=True)
    with dest.open("rb") as stream:
        if hashlib.file_digest(stream,alg).hexdigest() != digest:
            raise ValueError("Invalid hash for " + url)
    return dest

with tempfile.TemporaryDirectory() as t:
    root = pathlib.Path(t)
    base = get(config["Mirror"]+"base.mrpack",root/"base","sha512",config["BaseHash"])
    bundle = get(config["Mirror"]+config["Bundle"],root/"files","sha256",config["BundleHash"])
    with zipfile.ZipFile(base) as z:
        index = json.loads(z.read("modrinth.index.json"))
        assert all(index["dependencies"][k]==manifest[k] for k in ("minecraft","neoforge"))
        assert z.testzip() is None
    with zipfile.ZipFile(bundle) as z:
        assert len(index["files"]) == 162
        for item in index["files"]:
            assert z.getinfo(item["path"]).file_size == item["fileSize"]
            with z.open(item["path"]) as file:
                assert hashlib.file_digest(file,"sha512").hexdigest() == item["hashes"]["sha512"]
    for addon in manifest["addons"]:
        get(addon["urls"][0],root/"addon","sha256",addon["sha256"])
    print("GitHub downloads verified: mrpack, 162 indexed files and",len(manifest["addons"]),"add-ons")
