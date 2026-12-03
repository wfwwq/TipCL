"""路线 B 压测：真实 Fabric 1.21.1 服务端 + RCON 驱动，所有数字都来自本次运行。

用法（服务端目录、Java、RCON 端口用环境变量覆盖）：
  TIPCL_TM_SERVER=<服务端目录> TIPCL_TM_JAVA=<java>     python loadtest.py <mod.jar|none> <phase> [out.json] [segment_bytes]

phase:
  fill100k  4 条 /fill 拼成 100x100x10 (100000 块) + undo
  mixed     4 轮 50x50x10 (25000 块) fill/break 交替 + undo 最后一轮
  none      mod.jar 传 none 时不加载模组，只跑命令，用作基线

服务端需要：mods/ 为空、server.properties 开 RCON、level-name 与本脚本的 WORLD 一致。
"""
import json
import os
import re
import socket
import struct
import subprocess
import sys
import time

HERE = os.path.dirname(os.path.abspath(__file__))
BASE = os.environ.get("TIPCL_TM_SERVER", os.path.join(HERE, "run-server"))
JAVA = os.environ.get(
    "TIPCL_TM_JAVA",
    os.path.join(os.environ.get("JAVA_HOME", ""), "bin", "java.exe" if os.name == "nt" else "java"),
)
RCON_PORT = int(os.environ.get("TIPCL_TM_RCON_PORT", "25586"))
RCON_PASS = os.environ.get("TIPCL_TM_RCON_PASS", "tmtest123")
WORLD = os.environ.get("TIPCL_TM_WORLD", "loadtest")


def log(msg):
    print(msg, flush=True)


class Rcon:
    def __init__(self):
        self.sock = socket.create_connection(("127.0.0.1", RCON_PORT), timeout=30)
        self.rid = 0
        self._send(3, RCON_PASS)
        self._recv()

    def _send(self, typ, body):
        self.rid += 1
        payload = struct.pack("<ii", self.rid, typ) + body.encode("utf-8") + b"\x00\x00"
        self.sock.sendall(struct.pack("<i", len(payload)) + payload)
        return self.rid

    def _recv(self, timeout=60):
        self.sock.settimeout(timeout)
        raw = b""
        while len(raw) < 4:
            chunk = self.sock.recv(4 - len(raw))
            if not chunk:
                return None
            raw += chunk
        (length,) = struct.unpack("<i", raw)
        data = b""
        while len(data) < length:
            chunk = self.sock.recv(length - len(data))
            if not chunk:
                break
            data += chunk
        _, _, body = struct.unpack("<ii", data[:8]) + (data[8:-2],)
        return body.decode("utf-8", "replace")

    def cmd(self, command, timeout=300):
        """返回 (耗时秒, 响应文本)。"""
        start = time.perf_counter()
        self._send(2, command)
        body = self._recv(timeout)
        return time.perf_counter() - start, body or ""


def wait_rcon(proc, timeout=240):
    deadline = time.time() + timeout
    while time.time() < deadline:
        if proc.poll() is not None:
            raise SystemExit("server exited early: %s" % proc.returncode)
        try:
            return Rcon()
        except OSError:
            time.sleep(1.0)
    raise SystemExit("rcon not ready")


def journal_stats(directory):
    files = []
    total = 0
    for name in sorted(os.listdir(directory)):
        path = os.path.join(directory, name)
        if os.path.isfile(path) and (name.endswith(".tjl") or name.endswith(".tjl.gz")):
            size = os.path.getsize(path)
            total += size
            files.append({"name": name, "bytes": size})
    return {"files": files, "segments": len(files), "total_bytes": total}


def count_lines(directory):
    n = 0
    for name in os.listdir(directory):
        if name.endswith(".tjl"):
            with open(os.path.join(directory, name), "rb") as f:
                n += sum(1 for _ in f)
    return n


def heap_used(pid):
    try:
        jcmd = os.path.join(os.path.dirname(JAVA), "jcmd.exe")
        out = subprocess.run([jcmd, str(pid), "GC.heap_info"], capture_output=True, text=True,
                             timeout=30).stdout
        m = re.search(r"used (\d+)K", out)
        return int(m.group(1)) * 1024 if m else None
    except Exception:
        return None


def peak_ws(pid):
    try:
        out = subprocess.run(["powershell", "-NoProfile", "-Command",
                              "(Get-Process -Id %d).PeakWorkingSet64" % pid],
                             capture_output=True, text=True, timeout=30).stdout.strip()
        return int(out)
    except Exception:
        return None


def parse_op(text, blocks=None):
    for match in re.finditer(r"(op-\d+)\s+(\w+(?:\.\w+)?)\s+(\d+)\s*块", text):
        if blocks is None or int(match.group(3)) == blocks:
            return match.group(1), match.group(2), int(match.group(3))
    return None, None, None


def main():
    jar = sys.argv[1]
    phase = sys.argv[2]
    out_path = sys.argv[3] if len(sys.argv) > 3 else os.path.join(BASE, "..", "load-%s.json" % phase)
    seg_bytes = int(sys.argv[4]) if len(sys.argv) > 4 else 8388608

    journal = os.path.join(BASE, "data", "journal-%s-%d" % (phase, seg_bytes))
    config = os.path.join(BASE, "data", "companion-%s.json" % phase)
    os.makedirs(os.path.dirname(config), exist_ok=True)
    with open(config, "w", encoding="utf-8") as f:
        json.dump({"enabled": True, "recordNatural": False, "flushIntervalMs": 2000,
                   "queueCapacity": 1000000, "segmentMaxBytes": seg_bytes,
                   "ingame": {"enabled": True, "blocksPerTick": 4096,
                              "confirmAbove": 20000, "requireCheats": True}}, f)
    # 每次从空世界开始，段数/日志大小才可复现；但绝不能误删别人的存档。
    if os.environ.get("TIPCL_TM_ALLOW_WIPE") != "1":
        raise SystemExit(
            "refusing to wipe %s; point TIPCL_TM_SERVER at a throwaway test server "
            "and set TIPCL_TM_ALLOW_WIPE=1" % os.path.join(BASE, WORLD))
    import shutil
    for target in (os.path.join(BASE, WORLD), journal):
        if os.path.isdir(target):
            shutil.rmtree(target, ignore_errors=True)
    os.makedirs(journal, exist_ok=True)

    log_path = os.path.join(BASE, "data", "server-%s.log" % phase)
    env = dict(os.environ)
    env["JAVA_HOME"] = os.path.dirname(os.path.dirname(JAVA))
    args = [JAVA, "-Xms1G", "-Xmx2G",
            "-Xlog:gc:file=" + os.path.join(BASE, "data", "gc-%s.log" % phase)]
    if jar != "none":
        args += ["-Dfabric.addMods=" + jar, "-Dtipcl.session=load-" + phase,
                 "-Dtipcl.mc=1.21.1", "-Dtipcl.journal=" + journal,
                 "-Dtipcl.companion.config=" + config]
    args += ["-jar", os.path.join(BASE, "fabric-server.jar"), "nogui"]
    with open(log_path, "w", encoding="utf-8") as log_file:
        proc = subprocess.Popen(args, cwd=BASE, stdout=log_file, stderr=subprocess.STDOUT, env=env)
        result = {"phase": phase, "jar": jar, "world": WORLD, "java": JAVA,
                  "jvm": "-Xms1G -Xmx2G", "segment_max_bytes": seg_bytes, "pid": proc.pid}
        try:
            rcon = wait_rcon(proc)
            rcon.cmd("gamerule randomTickSpeed 0")
            rcon.cmd("gamerule doMobSpawning false")
            # 出生点不一定在 0,0；先把压测区域 forceload，否则 /fill 报 position not loaded
            rcon.cmd("forceload add 0 0 99 99")
            time.sleep(3)
            result["heap_before"] = heap_used(proc.pid)
            result["peak_ws_before"] = peak_ws(proc.pid)

            if phase == "fill100k":
                # 原版 /fill 单条上限 32768，100k 只能拆成 4 条 25k；这正是"连续操作"的口径。
                # y=100..109 一定在空中，保证 100k 全是真实变化（出生点地下本来就是石头）
                ops = [("fill %d 100 0 %d 109 99 minecraft:stone" % (x, x + 24), 25000)
                       for x in (0, 25, 50, 75)]
            else:
                ops = []
                for i in range(4):
                    height = 120 + i * 10
                    if i % 2 == 0:
                        ops.append(("fill 0 %d 0 49 %d 49 minecraft:stone" % (height, height + 9), 25000))
                        ops.append(("fill 0 %d 0 49 %d 49 minecraft:air" % (height, height + 9), 25000))
                    else:
                        ops.append(("fill 50 %d 0 99 %d 49 minecraft:stone" % (height, height + 9), 25000))
                        ops.append(("fill 50 %d 0 99 %d 49 minecraft:air" % (height, height + 9), 25000))

            runs = []
            changed_total = 0
            elapsed_total = 0.0
            for command, blocks in ops:
                elapsed, response = rcon.cmd(command, timeout=600)
                if "Successfully" not in response and "Changed" not in response:
                    raise SystemExit("command failed: %s -> %s" % (command, response))
                match = re.search(r"filled (\d+) block", response)
                changed = int(match.group(1)) if match else blocks
                changed_total += changed
                elapsed_total += elapsed
                runs.append({"command": command, "blocks": blocks, "changed": changed,
                             "seconds": round(elapsed, 3),
                             "blocks_per_second": round(changed / elapsed, 1),
                             "response": response.strip()})
                log("%s -> %.3fs changed=%d (%.0f 块/s)" % (command, elapsed, changed, changed / elapsed))
            result["total_changed"] = changed_total
            result["total_seconds"] = round(elapsed_total, 3)
            result["total_blocks_per_second"] = round(changed_total / elapsed_total, 1)

            time.sleep(4)  # 等 journal 刷盘 + 段切换
            if jar == "none":
                result["ops"] = runs
                result["total_changed"] = changed_total
                result["total_seconds"] = round(elapsed_total, 3)
                result["total_blocks_per_second"] = round(changed_total / elapsed_total, 1)
                with open(out_path, "w", encoding="utf-8") as f:
                    json.dump(result, f, ensure_ascii=False, indent=2)
                log(json.dumps(result, ensure_ascii=False, indent=2))
                return
            result["ops"] = runs
            size_after = journal_stats(journal)
            result["journal_after_ops"] = size_after
            result["journal_lines_after_ops"] = count_lines(journal)
            result["heap_after_ops"] = heap_used(proc.pid)

            _, timeline = rcon.cmd("tipcl timeline")
            log("timeline: " + timeline[:400])
            last_op, cause, blocks = parse_op(timeline)
            result["last_op"] = {"id": last_op, "cause": cause, "blocks": blocks}

            if last_op:
                start = time.perf_counter()
                rcon.cmd("tipcl undo %s confirm" % last_op, timeout=60)
                deadline = time.time() + 600
                undone = False
                polls = 0
                while time.time() < deadline:
                    polls += 1
                    _, show = rcon.cmd("tipcl show %s" % last_op)
                    if "已撤销" in show:
                        undone = True
                        break
                    time.sleep(0.1)
                undo_seconds = time.perf_counter() - start
                result["undo"] = {"op": last_op, "blocks": blocks, "seconds": round(undo_seconds, 3),
                                  "blocks_per_second": round((blocks or 0) / undo_seconds, 1),
                                  "ok": undone, "polls": polls,
                                  "poll_interval_ms": 100}

            # 其余 3 个 25k 操作也撤掉，记录 10 万方块的完整撤销耗时
            if phase == "fill100k":
                total_start = time.perf_counter()
                undone_ops = {result["undo"]["op"]}
                for _ in range(3):
                    _, timeline2 = rcon.cmd("tipcl timeline")
                    rest = [m.group(1) for m in re.finditer(r"(op-\d+)\s+command\s+\d+\s*块", timeline2)
                            if m.group(1) not in undone_ops]
                    if not rest:
                        break
                    op = rest[0]
                    rcon.cmd("tipcl undo %s confirm" % op, timeout=60)
                    deadline = time.time() + 300
                    while time.time() < deadline:
                        _, show = rcon.cmd("tipcl show %s" % op)
                        if "已撤销" in show:
                            break
                        time.sleep(0.1)
                    undone_ops.add(op)
                result["undo_all_100k"] = {"ops": sorted(undone_ops),
                                           "seconds": round(time.perf_counter() - total_start, 3),
                                           "blocks": 100000}

            time.sleep(3)
            result["journal_after_undo"] = journal_stats(journal)
            result["journal_lines_after_undo"] = count_lines(journal)
            result["heap_after_undo"] = heap_used(proc.pid)
            result["peak_ws"] = peak_ws(proc.pid)
        finally:
            try:
                rcon.cmd("stop", timeout=120)
            except Exception:
                pass
            try:
                proc.wait(timeout=180)
            except Exception:
                proc.kill()
            result["exit"] = proc.returncode

    with open(out_path, "w", encoding="utf-8") as f:
        json.dump(result, f, ensure_ascii=False, indent=2)
    log(json.dumps(result, ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()
