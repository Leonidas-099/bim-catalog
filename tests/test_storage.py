import io
import os
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

from fastapi import HTTPException

import storage


class StorageTest(unittest.TestCase):
    def test_paths_and_rollback(self):
        with tempfile.TemporaryDirectory() as tmp, patch.dict(os.environ, {"BIM_STORAGE_ROOT": tmp}):
            storage.prepare_library()
            self.assertTrue((Path(tmp) / "Арматура").is_dir())
            item = {"category": "../Арматура", "name": "/../Кран", "id": 7}
            with storage.publication() as files:
                key, size, _ = storage.save(files, item, "../doc.pdf", io.BytesIO(b"first"))
            self.assertEqual(size, 5)
            self.assertEqual(len(Path(key).parts), 3)
            with self.assertRaises(HTTPException), storage.publication() as files:
                storage.save(files, item, "doc.pdf", io.BytesIO(b"other"))
                storage.save(files, item, "empty.pdf", io.BytesIO())
            self.assertEqual(storage.existing(key).read_bytes(), b"first")
            self.assertEqual(len(list(Path(tmp).rglob("*.pdf"))), 1)
            (Path(tmp) / "link").symlink_to(Path(tmp).parent)
            for path in ["../outside", "link/outside", "/outside"]:
                with self.assertRaises(HTTPException):
                    storage.checked(path)
