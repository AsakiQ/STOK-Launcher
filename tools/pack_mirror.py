"""Assemble the pinned client pack without executing any downloaded code."""
import concurrent.futures, hashlib, json, pathlib, subprocess, zipfile
from urllib.parse import urlsplit

ROOT = pathlib.Path("staging")
BASE_URL = "https://cdn.modrinth.com/data/Qh5QFdgD/versions/8uGJNTRY/Fantasy%20MC%20NeoForge-1.13.4.mrpack"
BASE_HASH = "6c0fe3f41913e0eb6db858c84a2b812ac535675118f3a451603d65c70ddbfdc91781ef3a449191aa10ad4f1f0665b7fe7d355e7608aeec1cfc6cc0f11c4802c0"
PREFIXES = ("mods/", "resourcepacks/", "shaderpacks/")
COUNT = 162

def download(url, sha512, destination):
    assert urlsplit(url).netloc == "cdn.modrinth.com" and url.startswith("https://cdn.modrinth.com/data/")
    subprocess.run(["curl","--proto","=https","-fsS","--retry","4","--max-time","300",
                    "-A","AsakiQ/STOK-Launcher (pack mirror)","-o",str(destination),url], check=True)
    with destination.open("rb") as stream:
        if hashlib.file_digest(stream, "sha512").hexdigest() != sha512:
            raise ValueError("Hash mismatch: " + destination.name)

def fetch(item):
    path = item["path"]
    dest = ROOT / item["hashes"]["sha512"]
    download(item["downloads"][0], dest.name, dest)
    assert dest.stat().st_size == item["fileSize"]
    return path, dest

if __name__ == "__main__":
    ROOT.mkdir()
    base = pathlib.Path("base.mrpack")
    download(BASE_URL, BASE_HASH, base)
    with zipfile.ZipFile(base) as z:
        index = json.loads(z.read("modrinth.index.json"))
    files = [i for i in index["files"] if i["path"].startswith(PREFIXES)]
    assert len(files) == COUNT == len({i["path"].lower() for i in files}) == len({i["hashes"]["sha512"] for i in files})
    with concurrent.futures.ThreadPoolExecutor(5) as pool:
        with zipfile.ZipFile("Stok-Fantasy-1.13.4.zip","w",zipfile.ZIP_STORED) as z:
            for path, src in pool.map(fetch, files):
                z.write(src,path)
            z.write("README.md","CREDITS.md")
    print("Verified SHA-512 and size for", len(files), "files")
