"""Consistent SQLite snapshot to an encrypted restic repository configured by the operator."""
import os
import pathlib
import sqlite3
import subprocess
import tempfile
from contextlib import closing


def snapshot(database: pathlib.Path, output: pathlib.Path):
    with closing(sqlite3.connect(database.resolve().as_uri() + "?mode=ro", uri=True)) as source:
        with closing(sqlite3.connect(output)) as copy:
            source.backup(copy, pages=128, sleep=0.1)
            if copy.execute("PRAGMA quick_check").fetchone() != ("ok",):
                raise RuntimeError("Invalid SQLite snapshot")


if __name__ == "__main__":
    if not os.environ.get("RESTIC_REPOSITORY") or not os.environ.get("RESTIC_PASSWORD_FILE"):
        raise SystemExit("Set RESTIC_REPOSITORY and RESTIC_PASSWORD_FILE before backing up.")
    os.umask(0o077)
    folder = pathlib.Path(os.environ.get("Cloud__Directory", "/var/lib/tripcloud"))
    with tempfile.TemporaryDirectory(dir=folder) as tmp:
        database = pathlib.Path(tmp) / "cloud.db"
        snapshot(folder / "cloud.db", database)
        subprocess.run(["restic", "backup", "--tag", "tripcloud", "cloud.db"], cwd=tmp, check=True)
