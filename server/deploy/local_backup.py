"""TripCloud local recovery snapshots. Off-host encryption and transfer are a separate policy."""
from datetime import datetime, timezone
from contextlib import closing
import os
import pathlib
import shutil
import sqlite3
import subprocess
import tempfile

base = pathlib.Path("/var/backups/tripcloud")
source = pathlib.Path("/var/lib/tripcloud/cloud.db")
password = "/etc/tripcloud/backup.key"
gpg = ["gpg", "--no-options", "--batch", "--no-tty", "--pinentry-mode", "loopback",
       "--passphrase-file", password, "--no-symkey-cache"]


def check(path):
    with closing(sqlite3.connect(path.as_uri() + "?mode=ro", uri=True)) as db:
        if db.execute("PRAGMA quick_check").fetchall() != [("ok",)]:
            raise RuntimeError("Database consistency check failed")
        db.execute("SELECT count(*) FROM AspNetUsers").fetchone()
        db.execute("SELECT count(*) FROM Documents").fetchone()


def run():
    os.umask(0o077)
    size = source.stat().st_size
    if shutil.disk_usage(base).free < size * 3 + 2 * 1024**3:
        raise RuntimeError("Insufficient disk for a verified backup")
    target = base / (datetime.now(timezone.utc).strftime("cloud-%Y-%m-%d") + ".db.gpg")
    with tempfile.TemporaryDirectory(dir=base) as tmp:
        folder = pathlib.Path(tmp)
        os.environ["GNUPGHOME"] = str(folder)
        snap, encrypted, restore = folder/"copy.db", folder/"cloud.db.gpg", folder/"restore.db"
        with closing(sqlite3.connect(source.as_uri()+"?mode=ro",uri=True)) as src:
            with closing(sqlite3.connect(snap)) as dst:
                src.backup(dst,pages=128,sleep=0.1)
        check(snap)
        subprocess.run(gpg + ["--cipher-algo","AES256","-o",encrypted,"--symmetric",snap],check=True)
        subprocess.run(gpg + ["-o",restore,"--decrypt",encrypted],check=True)
        check(restore)
        encrypted.replace(target)
    for old in sorted(base.glob("cloud-????-??-??.db.gpg"))[:-3]:
        old.unlink()


if __name__ == "__main__":
    run()
