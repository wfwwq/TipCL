"""Create and package a single-file TipCL Node extension without running it."""
import argparse
import hashlib
import json
import re
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo

ROOT = Path(__file__).resolve().parents[2]
EXAMPLE = ROOT / "plugins/examples/hello-ui"
TYPES = "src/TipCL.Core/Resources/plugin-host/tipcl-plugin"
MANIFEST = "tipcl-plugin.json"
ENTRY = "index.mjs"


def check_id(value):
    if not isinstance(value, str) or not re.fullmatch(r"[a-z0-9][a-z0-9_.-]{1,63}", value):
        raise ValueError("id 需为 2~64 位小写字母、数字、-_.，以字母或数字开头")
    if ".." in value or value.endswith(".") or value == "host" or value.startswith("tipcl."):
        raise ValueError("请避开连续点、末尾点、host 和官方扩展前缀 tipcl.")


def init(plugin_id):
    check_id(plugin_id)
    project = Path(plugin_id)
    manifest = json.loads((EXAMPLE / MANIFEST).read_text(encoding="utf-8"))
    manifest.update(id=plugin_id, name=plugin_id)
    code = (EXAMPLE / ENTRY).read_text(encoding="utf-8").replace("../../../" + TYPES, "./tipcl-plugin")
    types = (ROOT / (TYPES + ".d.ts")).read_bytes()
    project.mkdir()
    (project / MANIFEST).write_text(json.dumps(manifest, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    (project / ENTRY).write_text(code, encoding="utf-8")
    (project / "tipcl-plugin.d.ts").write_bytes(types)
    print(project)


def pack(project):
    # Only the two runtime files belong in the archive, never the developer's whole directory.
    files = {}
    for name in (MANIFEST, ENTRY):
        source = project / name
        if source.is_symlink() or not source.is_file():
            raise ValueError(f"需要普通文件：{source}")
        files[name] = source.read_bytes()
    manifest = json.loads(files[MANIFEST])
    if not isinstance(manifest, dict) or manifest.get("runtime") != "node" or manifest.get("main") != ENTRY:
        raise ValueError("只支持 runtime 为 node、main 为 index.mjs 的单文件扩展")
    if "client" in manifest or "install" in manifest:
        raise ValueError("此打包器不包含客户端文件或依赖安装配置")
    plugin_id, version = manifest.get("id"), manifest.get("version")
    check_id(plugin_id)
    if not isinstance(version, str) or not re.fullmatch(r"(?:0|[1-9][0-9]*)(?:\.(?:0|[1-9][0-9]*)){2}", version):
        raise ValueError("请使用三段数字版本号，如 0.1.0")
    output = Path("dist") / f"{plugin_id}-{version}.zip"
    output.parent.mkdir(exist_ok=True)
    with ZipFile(output, "x") as archive:
        for name, data in files.items():
            archive.writestr(ZipInfo(name), data, compress_type=ZIP_DEFLATED)
    print(f"{output}  SHA-256: {hashlib.sha256(output.read_bytes()).hexdigest()}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    commands.add_parser("init", help="在当前目录创建项目").add_argument("id")
    commands.add_parser("pack", help="打包到当前目录的 dist/").add_argument("project", type=Path)
    args = parser.parse_args()
    try:
        if args.command == "init":
            init(args.id)
        else:
            pack(args.project)
    except (OSError, ValueError) as error:
        parser.error(str(error))
