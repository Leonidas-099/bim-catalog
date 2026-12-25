"""Integration test. Set TEST_DATABASE_URL to a disposable PostgreSQL database."""
import os
import re
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch
from uuid import uuid4

import psycopg
from fastapi.testclient import TestClient
from psycopg.conninfo import make_conninfo


@unittest.skipUnless(os.getenv("TEST_DATABASE_URL"), "requires a temporary PostgreSQL database")
class LibraryTest(unittest.TestCase):
    def test_publication_and_migration(self):
        schema = "test_" + uuid4().hex
        url = os.environ["TEST_DATABASE_URL"]
        with psycopg.connect(url, autocommit=True) as db:
            db.execute(f"CREATE SCHEMA {schema}")
            try:
                with tempfile.TemporaryDirectory() as root, patch.dict(os.environ, {
                    "BIM_STORAGE_ROOT": root, "BIM_API_TOKEN": "test-token",
                    "DATABASE_URL": make_conninfo(url, options=f"-c search_path={schema}")
                }):
                    self.check_library(Path(root))
            finally:
                db.execute(f"DROP SCHEMA {schema} CASCADE")

    def check_library(self, root):
        import app
        from migrate_files import migrate

        with patch.dict(app.credentials, editor="test-password"), TestClient(app.app) as client:
            def token(page):
                return re.search('name="csrf" value="([^"]+)"', client.get(page).text)[1]

            client.post("/login", data=dict(username="editor", password="test-password", csrf=token("/login")))
            data = dict(csrf=token("/families/new"), year="2025", name="Кран", category="Арматура",
                        discipline="Общие", folder_id="")
            response = client.post("/families/new", data=data, files=[
                ("file", ("Кран.rfa", b"first")), ("attachments", ("sizes.csv", b"table")),
                ("attachments", ("spec.xlsx", b"spec"))])
            self.assertIn("sizes.csv", response.text)
            folder = root / "Арматура" / "Кран [1]"
            self.assertEqual((folder / "Кран.rfa").read_bytes(), b"first")
            url = "/families/1"
            response = client.post(url + "/versions/new", data=data, files=[
                ("file", ("Кран.rfa", b"second")), ("attachments", ("", b""))])
            self.assertEqual(response.status_code, 200, response.text[:300])
            self.assertEqual((folder / "Кран (r2).rfa").read_bytes(), b"second")
            response = client.post(url + "/attachments", data=data, files={"attachments": ("doc.pdf", b"pdf")})
            self.assertIn("doc.pdf", response.text)
            self.assertEqual(client.get(url + "/attachments/3").content, b"pdf")
            bad = client.post(url + "/attachments", data=data, files=[
                ("attachments", ("rollback.csv", b"test")), ("attachments", ("bad.exe", b"test"))])
            self.assertEqual(bad.status_code, 400)
            self.assertFalse((folder / "rollback.csv").exists())
            with app.db() as conn:
                self.assertEqual(conn.execute("SELECT COUNT(content) AS n FROM versions").fetchone()["n"], 0)
                conn.execute("""INSERT INTO versions(family_id,revision,year,filename,notes,content)
                             VALUES(1,3,2025,'old.rfa','',?)""", (b"legacy",))
            client.cookies.clear()
            self.assertEqual(client.get(url + "/attachments/3").status_code, 401)

            def api(rev):
                return client.get(f"/api/v1{url}/versions/{rev}/file",
                                  headers={"Authorization": "Bearer test-token"}).content

            self.assertEqual(api(3), b"legacy")
            self.assertEqual(migrate(), 1)
            self.assertEqual(migrate(), 0)
            self.assertEqual([api(i) for i in (1, 2, 3)], [b"first", b"second", b"legacy"])
