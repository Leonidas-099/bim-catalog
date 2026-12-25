"""Move legacy BYTEA versions one at a time after a backup."""
import hashlib
import io

import storage
from app import db, family, initialize_database


def migrate():
    initialize_database()
    count = 0
    with db() as conn:
        versions = conn.execute("""
            SELECT family_id,revision FROM versions
            WHERE storage_key IS NULL AND content IS NOT NULL ORDER BY family_id,revision
        """).fetchall()
    for version in versions:
        fid, rev = version["family_id"], version["revision"]
        with storage.publication() as created, db() as conn:
            conn.execute("SELECT pg_advisory_xact_lock(?)", (fid,))
            row = conn.execute("""
                SELECT filename,content FROM versions WHERE family_id=? AND revision=?
                AND storage_key IS NULL AND content IS NOT NULL FOR UPDATE
            """, (fid, rev)).fetchone()
            if not row:
                continue
            key, size, digest = storage.save(created, family(conn, fid), row["filename"],
                                             io.BytesIO(row["content"]), rev)
            with storage.existing(key).open("rb") as source:
                if hashlib.file_digest(source, "sha256").hexdigest() != hashlib.sha256(row["content"]).hexdigest():
                    raise IOError(f"Ошибка проверки {key}")
            conn.execute("""
                UPDATE versions SET storage_key=?, file_size=?, sha256=?, content=NULL
                WHERE family_id=? AND revision=?
            """, (key, size, digest, fid, rev))
            count += 1
    return count


if __name__ == "__main__":
    print(f"Перенесено редакций: {migrate()}")
