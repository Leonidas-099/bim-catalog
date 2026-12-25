"""Private library on a local disk or a mounted network share."""
import hashlib
import logging
import os
import re
import unicodedata
from contextlib import contextmanager
from pathlib import Path
from uuid import uuid4

from fastapi import HTTPException


CATEGORIES = {"Арматура", "Двери", "Окна", "Оборудование"}
logger = logging.getLogger(__name__)


def prepare_library():
    for category in CATEGORIES:
        checked(category).mkdir(parents=True, exist_ok=True)


def root():
    return Path(os.getenv("BIM_STORAGE_ROOT", "data")).resolve()


def component(value):
    name = unicodedata.normalize("NFC", value)
    name = re.sub(r'[<>:"/\\|?*\x00-\x1f]', "_", name).strip(" .")
    if re.fullmatch(r"(CON|PRN|AUX|NUL|COM\d|LPT\d)(\..*)?", name, re.I):
        name = "_" + name
    return name.encode()[:190].decode(errors="ignore").rstrip(" .") or "_"


def directory(item):
    return Path(component(item["category"])) / f'{component(item["name"])} [{item["id"]}]'


def checked(relative):
    base = root()
    path = base
    for part in Path(relative).parts:
        path = path / part
        if part == ".." or path.is_symlink() or not path.is_relative_to(base):
            raise HTTPException(400, "Недопустимый путь к файлу.")
    return path


@contextmanager
def publication():
    """Track only newly created files until the database transaction commits."""
    created = []
    try:
        yield created
    except BaseException:
        for path in reversed(created):
            path.unlink(missing_ok=True)
        raise


@contextmanager
def deletion():
    """Move files aside until the database transaction has committed."""
    moved = []

    def stage(key):
        if not key:
            return
        path = checked(key)
        if not path.exists():
            return
        if not path.is_file():
            raise HTTPException(409, "По пути файла находится каталог.")
        pending = path.with_name(f".delete-{uuid4().hex}")
        path.rename(pending)
        moved.append((path, pending))

    try:
        yield stage
    except BaseException:
        for path, pending in reversed(moved):
            pending.rename(path)
        raise
    else:
        for path, pending in moved:
            try:
                pending.unlink(missing_ok=True)
            except OSError:
                logger.exception("Не удалось удалить файл %s", pending)


def remove_empty_family_directory(item):
    try:
        checked(directory(item)).rmdir()
    except (OSError, HTTPException):
        pass  # The folder may be absent, or it may contain unmanaged files.


def save(created, item, filename, stream, revision=None):
    folder = checked(directory(item))
    folder.mkdir(parents=True, exist_ok=True)
    suffix = Path(filename).suffix
    if not re.fullmatch(r"\.[a-zA-Z0-9]{1,16}", suffix):
        raise HTTPException(400, "Проверьте расширение файла.")
    stem = component(Path(filename).stem)
    label = f"r{revision}" if revision else "копия"
    for index in range(1000):
        extra = "" if not index else f" ({label}{'-'+str(index) if index > 1 else ''})"
        name = stem + extra + suffix
        path = checked(directory(item) / name)
        try:
            output = path.open("xb")
        except FileExistsError:
            continue
        created.append(path)
        break
    else:
        raise HTTPException(409, "Слишком много одноимённых файлов.")

    digest = hashlib.sha256()
    with output:
        while chunk := stream.read(1024 * 1024):
            digest.update(chunk)
            output.write(chunk)
        size = output.tell()
        if not size:
            raise HTTPException(400, "Нельзя опубликовать пустой файл.")
        output.flush()
        os.fsync(output.fileno())
    return str(path.relative_to(root())), size, digest.hexdigest()


def existing(key):
    path = checked(key)
    if not path.is_file():
        raise HTTPException(404, "Файл отсутствует в хранилище.")
    return path
