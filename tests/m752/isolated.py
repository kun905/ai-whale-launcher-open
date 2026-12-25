# SPDX-License-Identifier: AGPL-3.0-only
"""Run the launcher device rehearsal on an owned, transient Windows PG instance."""
import argparse
import contextlib
import json
import os
from pathlib import Path
import secrets
import shutil
import socket
import subprocess
import sys
import tempfile
import time

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
BACKEND = ROOT.parent / "sub2api-launcher-m71/backend"
PORT = 57483


def run(cmd, cwd, env, timeout=240, **kwargs):
    kwargs.setdefault("stdout", sys.stdout)
    kwargs.setdefault("stderr", sys.stderr)
    subprocess.run(cmd, cwd=cwd, env=env, check=True, timeout=timeout,
                   creationflags=subprocess.CREATE_NO_WINDOW, **kwargs)


@contextlib.contextmanager
def cluster(pg, clean):
    # A running instance is never used, stopped, modified or reconfigured.
    with socket.socket() as sock:
        sock.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
        sock.bind(("127.0.0.1", PORT))
    temp = Path(tempfile.gettempdir()).resolve()
    base = Path(tempfile.mkdtemp(prefix="WhalePg752-", dir=temp)).resolve()
    if base.parent != temp or not base.name.startswith("WhalePg752-"):
        raise RuntimeError("Unexpected temp directory")
    data = base / "data"
    ctl = [pg / "pg_ctl.exe", "-D", data]
    pw = secrets.token_hex(32)
    try:
        secret = base / "init.pw"
        with secret.open("xb") as stream:
            stream.write((pw + "\n").encode())
        try:
            run([pg / "initdb.exe", "-D", data, "-U", "whale_test", "-E", "UTF8",
                 "--locale=C", "--auth-host=scram-sha-256", "--auth-local=reject",
                 "--pwfile=" + str(secret)], base, clean, stdout=subprocess.DEVNULL)
        finally:
            secret.unlink()
        run([*ctl, "-l", base / "server.log", "-o",
             f"-p {PORT} -h 127.0.0.1 -c log_statement=none -c log_min_error_statement=panic",
             "-w", "start"], base, clean, stdout=subprocess.DEVNULL)
        pid = (data / "postmaster.pid").read_text().splitlines()
        if Path(pid[1]).resolve() != data or int(pid[3]) != PORT or pid[5] != "127.0.0.1":
            raise RuntimeError("Unexpected PostgreSQL cluster identity")
        print("PASS new PostgreSQL on loopback, random SCRAM credential, no reuse", flush=True)
        yield base, dict(clean, WHALE_TEST_LOOPBACK="1", PGPASSWORD=pw)
    finally:
        if (data / "postmaster.pid").is_file():
            run([*ctl, "-w", "-m", "fast", "stop"], base, clean, timeout=90,
                stdout=subprocess.DEVNULL)
        if ((data / "postmaster.pid").exists() or base.resolve() != base or
                base.parent != temp or not base.name.startswith("WhalePg752-")):
            raise RuntimeError("Refusing to clean an unverified or active cluster")
        for attempt in range(10):
            try:
                shutil.rmtree(base)
                break
            except PermissionError:
                if attempt == 9:
                    raise
                time.sleep(.35)
        print("PASS temporary PostgreSQL instance stopped and removed", flush=True)


def main():
    p = argparse.ArgumentParser()
    p.add_argument("--pg-bin", type=Path, default=Path(os.environ["LOCALAPPDATA"]) /
                   "AIWhaleBuild/pg-bin/bin")
    p.add_argument("--go", type=Path, default=ROOT.parent / ".tools/go/bin/go.exe")
    p.add_argument("--codex", type=Path)
    args = p.parse_args()
    pg = args.pg_bin.resolve(strict=True)
    go = args.go.resolve(strict=True)
    for name in ("pg_ctl.exe", "initdb.exe", "postgres.exe"):
        (pg / name).resolve(strict=True)
    clean = {k: v for k, v in os.environ.items()
             if not k.upper().startswith(("PG", "WHALE_TEST_", "M75_"))}
    clean.update(GOPROXY="off", GOWORK="off", GOTOOLCHAIN="auto")
    with cluster(pg, clean) as (base, protected):
        overlay = base / "migration.json"
        path = BACKEND / "internal/repository/launcher_upgrade_752_test.go"
        overlay.write_text(json.dumps({"Replace": {str(path): str(HERE / "upgrade_test.go")}}),
                           encoding="utf-8")
        test = base / "repository.test.exe"
        run([go, "test", "-tags", "unit", "-overlay=" + str(overlay),
             "-c", "-o", test, "./internal/repository"], BACKEND, clean)
        run([test, "-test.v", "-test.count=1", "-test.timeout=150s",
             "-test.run=^TestLauncher.*Postgres$"], BACKEND / "internal/repository", protected)
        if args.codex:
            run([sys.executable, "-I", "-B", HERE.parent / "m75/interop.py", "--go", go,
                 "--codex", args.codex.resolve(strict=True), "--postgres", "--full"],
                ROOT, protected, timeout=550)


if __name__ == "__main__":
    main()
