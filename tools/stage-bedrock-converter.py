#!/usr/bin/env python3
"""Build-only staging of the optional Chunker CLI. The launcher never downloads it."""

import argparse
import hashlib
import json
from pathlib import Path
import shutil
import tempfile
import urllib.request
import urllib.parse
import zipfile

NAME = "chunker-cli-1.21.0.jar"
URL = "https://github.com/HiveGamesOSS/Chunker/releases/download/1.21.0/" + NAME
REVISION = "50aaf6d82e8b68929279161b790d95fdddfe0a40"
EXPECTED = "63148e587f5ee5a2ca7ebae1079b235c82ae4d1eff8f7a8a8a3398332513dda6"
SIZE = 31883497


class ReleaseRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        url = urllib.parse.urlsplit(newurl)
        if url.scheme != "https" or url.hostname not in {
            "github.com", "release-assets.githubusercontent.com", "objects.githubusercontent.com"
        }:
            raise ValueError("unexpected release redirect")
        return super().redirect_request(req, fp, code, msg, headers, newurl)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", required=True, type=Path)
    parser.add_argument("--jar", type=Path, help="use a cached upstream JAR instead of HTTPS")
    parser.add_argument("--archive", type=Path, help="create the optional ZIP for release, without user files")
    args = parser.parse_args()
    dest = args.output / "tools" / "bedrock-converter"
    if dest.exists() or dest.is_symlink():
        parser.error("refusing to merge with an existing component directory")
    source = args.jar.open("rb") if args.jar else urllib.request.build_opener(ReleaseRedirect()).open(URL, timeout=120)
    with source:
        data = source.read(SIZE + 1)
    if len(data) != SIZE or hashlib.sha256(data).hexdigest() != EXPECTED:
        parser.error("upstream JAR did not match the pinned identifier")
    dest.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=dest.parent) as tmp:
        stage = Path(tmp) / "component"
        shutil.copytree(Path(__file__).resolve().parent / "bedrock-notices", stage)
        (stage / NAME).write_bytes(data)
        with zipfile.ZipFile(stage / NAME) as archive:
            (stage / "Apache-2.0.txt").write_bytes(archive.read("META-INF/LICENSE"))
        # Informational only: the SHA256 trust root lives in the host, not alongside the JAR.
        info = {"adapter": "tipcl-bedrock-worker", "version": "1.21.0", "sourceRevision": REVISION,
                "file": NAME, "sha256": EXPECTED, "url": URL, "targetVersion": "1.21.10", "javaMinimum": 17}
        (stage / "engine.json").write_text(json.dumps(info, indent=2) + "\n", encoding="utf-8")
        stage.rename(dest)
    if args.archive:
        args.archive.parent.mkdir(parents=True, exist_ok=True)
        with zipfile.ZipFile(args.archive, "x", compression=zipfile.ZIP_STORED) as output:
            for item in sorted(dest.iterdir()):
                if not item.is_file() or item.is_symlink():
                    parser.error("invalid staged file")
                entry = zipfile.ZipInfo(item.relative_to(args.output).as_posix(), (2026, 1, 1, 0, 0, 0))
                entry.create_system = 3
                entry.external_attr = 0o100644 << 16
                output.writestr(entry, item.read_bytes())
    print(f"Staged {NAME} ({EXPECTED}) in {dest}")


if __name__ == "__main__":
    main()
