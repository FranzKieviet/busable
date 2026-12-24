"""
Reading a GTFS feed, from a downloaded zip or from a folder of .txt files (the AC Transit copy in data/).

A zip is streamed to a temporary file and each table is read row by row from the zip,
so neither the zip nor a whole table (stop_times.txt for LA Metro is hundreds of MB) is held in memory.
"""
import csv
import io
import os
import tempfile
import zipfile
from pathlib import Path

import requests

# Without these a feed cannot produce stops and routes
REQUIRED_FILES = ("agency", "stops", "routes", "trips", "stop_times")

DOWNLOAD_CHUNK_BYTES = 1024 * 1024
# Lambda's /tmp is sized in Terraform (ephemeral_storage); stop well before a feed could fill it
MAX_DOWNLOAD_BYTES = 1500 * 1024 * 1024
HEADERS = {"User-Agent": "BusableDataloader/1.0 (GTFS import; python-requests)", "Accept": "*/*"}


class FeedError(Exception):
    """The feed could not be downloaded, or is missing files it needs."""


def _zip_members(zf: zipfile.ZipFile) -> dict:
    """Maps each table name to its file in the zip, even if it's inside a sub-folder (e.g. the LA Metro GitLab archives)."""
    members = {}
    for member in zf.namelist():
        name = member.split("/")[-1].lower()
        if name.endswith(".txt") and name[:-4] not in members:
            members[name[:-4]] = member
    return members


class GtfsFeed:
    """A GTFS feed. Use as a context manager so a downloaded zip is deleted afterwards."""

    def __init__(self, members: dict, opener, cleanup=None):
        # members maps a table name ("stops") to whatever opener needs to open it
        self._members = members
        self._opener = opener
        self._cleanup = cleanup

    @classmethod
    def from_zip(cls, zip_path):
        zf = zipfile.ZipFile(zip_path)
        return cls(_zip_members(zf), zf.open, zf.close)

    @classmethod
    def from_directory(cls, path):
        path = Path(path)
        if not path.is_dir():
            raise FeedError(f"GTFS folder {path} does not exist")
        members = {p.stem.lower(): p for p in path.glob("*.txt")}
        return cls(members, lambda p: open(p, "rb"))

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        self.close()

    def close(self):
        if self._cleanup:
            self._cleanup()
            self._cleanup = None

    def has(self, name: str) -> bool:
        return name in self._members

    def require(self, names):
        missing = [f"{n}.txt" for n in names if not self.has(n)]
        if missing:
            raise FeedError(f"GTFS feed is missing required files: {', '.join(missing)}")

    def rows(self, name: str):
        """Yields each row of a table as a dict. Raises FeedError if the feed has no such table."""
        if not self.has(name):
            raise FeedError(f"GTFS feed has no {name}.txt")
        with self._opener(self._members[name]) as raw:
            # utf-8-sig drops the byte order mark some feeds (e.g. OCTA) start with
            text = io.TextIOWrapper(raw, encoding="utf-8-sig", errors="replace", newline="")
            yield from csv.DictReader(text)


def download_zip(url: str, display_url: str) -> str:
    """Streams url to a temporary file and returns its path. The caller deletes it."""
    fd, path = tempfile.mkstemp(prefix="gtfs_", suffix=".zip")
    try:
        with os.fdopen(fd, "wb") as out:
            try:
                with requests.get(url, headers=HEADERS, stream=True, timeout=(30, 120)) as res:
                    if res.status_code != 200:
                        raise FeedError(f"Download of {display_url} failed: HTTP {res.status_code}")
                    size = 0
                    for chunk in res.iter_content(chunk_size=DOWNLOAD_CHUNK_BYTES):
                        size += len(chunk)
                        if size > MAX_DOWNLOAD_BYTES:
                            raise FeedError(f"Download of {display_url} is over {MAX_DOWNLOAD_BYTES // (1024 * 1024)} MB")
                        out.write(chunk)
            except requests.RequestException as e:
                # The exception text can include the full URL, so report the redacted one
                raise FeedError(f"Download of {display_url} failed: {type(e).__name__}") from None
        if not zipfile.is_zipfile(path):
            raise FeedError(f"Download of {display_url} is not a zip file")
        print(f"Downloaded {display_url} ({size / (1024 * 1024):.1f} MB)")
        return path
    except BaseException:
        os.remove(path)
        raise


def download_feed(url: str, display_url: str) -> GtfsFeed:
    """Downloads a feed into a temporary zip, which is deleted when the feed is closed."""
    path = download_zip(url, display_url)
    try:
        zf = zipfile.ZipFile(path)
    except zipfile.BadZipFile as e:
        os.remove(path)
        raise FeedError(f"Download of {display_url} is not a valid zip: {e}") from None

    def cleanup():
        zf.close()
        os.remove(path)

    return GtfsFeed(_zip_members(zf), zf.open, cleanup)
