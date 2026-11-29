#!/usr/bin/env python3
r"""Generate the XOR-masked byte arrays that hold the built-in AI endpoint / token.

Why this exists
---------------
`src/TipCL.Core/Launcher/Ai/Defaults.cs`(以及 Windows 侧的同一份文件)不写明文域名与
`sk-` 令牌,而是把它们存成**单字节 XOR 的字节数组** —— 机器人扫仓库、扫二进制时抓不到
可用的明文地址与密钥(明文写死的位置正是爬虫最爱)。轮换线路或令牌时只改这两段数组,
不必动任何调用点。

这个脚本就是「现算那段数组」用的:**它只吃命令行参数,不存任何密钥**(所以密钥不会
因为这个工具而被提交进仓库)。

用法
----
    # 线路地址(默认掩码 90,与 Defaults.cs 里的 _GW_MASK 对齐)
    python3 tools/ai-endpoint-mask.py array --text https://api.example.org --mask 90 --name CF

    # 内置令牌(默认掩码 55,与 _TOK_MASK 对齐)
    python3 tools/ai-endpoint-mask.py array --text sk-xxxx --mask 55 --name TOKEN

    # 反向核对:把数组还原回明文(排障时确认线上跑的是哪条线)
    python3 tools/ai-endpoint-mask.py unmask --bytes 50,46,46,42 --mask 90

输出直接贴进 Defaults.cs,替换对应数组的字面量与 `new byte[N]` 里的长度 N。
注意:注释里**不要**写下明文地址/令牌 —— 那是这套混淆唯一怕的东西。
"""
from __future__ import annotations

import argparse
import sys


def mask_bytes(text: str, mask: int) -> list[int]:
    return [(b ^ mask) & 0xFF for b in text.encode("utf-8")]


def unmask_bytes(values: list[int], mask: int) -> str:
    return bytes((v ^ mask) & 0xFF for v in values).decode("utf-8", errors="replace")


def format_array(values: list[int], indent: str = "\t\t", per_line: int = 10) -> str:
    lines = []
    for i in range(0, len(values), per_line):
        chunk = values[i : i + per_line]
        lines.append(indent + ", ".join(str(v) for v in chunk))
    return ",\n".join(lines)


def parse_ints(raw: str) -> list[int]:
    out = []
    for part in raw.replace("[", "").replace("]", "").split(","):
        part = part.strip()
        if part:
            out.append(int(part, 0))
    return out


def main(argv: list[str]) -> int:
    ap = argparse.ArgumentParser(description="内置 AI 线路/令牌的 XOR 混淆数组生成器")
    sub = ap.add_subparsers(dest="cmd", required=True)

    gen = sub.add_parser("array", help="明文 -> C# 字节数组(可直接贴进 Defaults.cs)")
    gen.add_argument("--text", required=True, help="明文(地址或令牌);只在本进程内存里出现")
    gen.add_argument("--mask", type=int, default=90, help="掩码字节(地址用 90,令牌用 55)")
    gen.add_argument("--name", default="", help="数组名(只影响输出注释)")

    un = sub.add_parser("unmask", help="字节数组 -> 明文(核对用)")
    un.add_argument("--bytes", required=True, help="逗号分隔的十进制/0x 字节,如 50,46,46,42")
    un.add_argument("--mask", type=int, default=90, help="掩码字节")

    args = ap.parse_args(argv)

    if args.cmd == "array":
        mask = args.mask & 0xFF
        values = mask_bytes(args.text, mask)
        name = ("// " + args.name + " : ") if args.name else ""
        print(f"{name}{len(args.text)} bytes, mask {mask}")
        print(f"\tprivate static readonly byte[] _BYTES = new byte[{len(values)}]")
        print("\t{")
        print(format_array(values) + "")
        print("\t};")
        # 自证:同一掩码能还原回原文,否则说明参数用错了
        assert unmask_bytes(values, mask) == args.text
        print("// 自证:同一掩码可还原原文本 OK")
        return 0

    values = parse_ints(args.bytes)
    print(unmask_bytes(values, args.mask & 0xFF))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
