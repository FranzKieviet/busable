"""
The agencies Busable can load, read from agencies/agencies.json at the repo root.

That one file is shared with the API, which only accepts agency ids from it. The API and dataloader
Docker images are built from separate folders, so each Dockerfile copies the file in from a named
build context (see the Dockerfiles and .github/workflows/infra.yml). Locally the loader reads it
straight from the repo.
"""
import json
import os
import urllib.parse
from pathlib import Path

_HERE = Path(__file__).resolve().parent
# In the image the file sits next to main.py; in the repo it is in agencies/ at the root
_CANDIDATE_PATHS = (
    _HERE.parent / "agencies.json",
    _HERE.parents[1] / "agencies" / "agencies.json",
)

# 511.org serves every Bay Area operator's feed and needs an API key, which is never checked in
API_511_HOST = "api.511.org"
API_511_KEY_ENV = "GTFS_511_API_KEY"


def agencies_file() -> Path:
    override = os.getenv("AGENCIES_FILE")
    if override:
        return Path(override)
    for path in _CANDIDATE_PATHS:
        if path.exists():
            return path
    raise FileNotFoundError(f"agencies.json not found, looked in: {', '.join(str(p) for p in _CANDIDATE_PATHS)}")


def load_agencies() -> dict:
    """Returns {agency id: {id, display_name, gtfs_url}}."""
    with agencies_file().open(encoding="utf-8") as fh:
        agencies = json.load(fh)["agencies"]
    by_id = {}
    for agency in agencies:
        if agency["id"] in by_id:
            raise ValueError(f"Agency id {agency['id']} is listed twice in agencies.json")
        by_id[agency["id"]] = agency
    return by_id


def get_agency(agency_id: str) -> dict:
    agencies = load_agencies()
    if agency_id not in agencies:
        raise ValueError(f"Unknown agency '{agency_id}'. It must be listed in agencies.json.")
    return agencies[agency_id]


def download_url(agency: dict) -> str:
    """The agency's GTFS URL, with the 511 API key added for Bay Area feeds."""
    url = agency["gtfs_url"]
    parts = urllib.parse.urlsplit(url)
    if parts.hostname != API_511_HOST:
        return url
    key = os.getenv(API_511_KEY_ENV)
    if not key:
        raise RuntimeError(f"{agency['id']} is downloaded from 511.org, which needs an API key in {API_511_KEY_ENV}")
    query = urllib.parse.parse_qsl(parts.query) + [("api_key", key)]
    return urllib.parse.urlunsplit(parts._replace(query=urllib.parse.urlencode(query)))


def redact(url: str) -> str:
    """The URL with any api_key hidden, for logs and load_runs."""
    parts = urllib.parse.urlsplit(url)
    query = [(k, "****" if k.lower() == "api_key" else v) for k, v in urllib.parse.parse_qsl(parts.query)]
    return urllib.parse.urlunsplit(parts._replace(query=urllib.parse.urlencode(query, safe="*")))
