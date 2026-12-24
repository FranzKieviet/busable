import json

import pytest

from conftest import zip_feed
from lib import agencies
from transit_dataloader.gtfs_feed import FeedError, GtfsFeed, REQUIRED_FILES

MINIMAL = {
    "agency": "agency_id,agency_name\n1,Test",
    "stops": "stop_id,stop_name,stop_lat,stop_lon\nA,Alpha,37.0,-122.0",
    "routes": "route_id,route_short_name,route_long_name\nR,R,Route",
    "trips": "trip_id,route_id,service_id,direction_id\nT,R,S,0",
    "stop_times": "trip_id,arrival_time,departure_time,stop_id,stop_sequence\nT,08:00:00,08:00:00,A,1",
}


def test_repo_agency_list_is_valid_and_has_ac_transit():
    listed = agencies.load_agencies()
    assert "ac-transit" in listed
    for agency in listed.values():
        assert set(agency) == {"id", "display_name", "gtfs_url"}
        assert agency["gtfs_url"].startswith(("http://", "https://"))


def test_unknown_agency_is_rejected():
    with pytest.raises(ValueError, match="Unknown agency"):
        agencies.get_agency("not-an-agency")


def test_511_feeds_need_a_key_which_is_added_and_redacted(monkeypatch):
    agency = {"id": "ac-transit", "gtfs_url": "https://api.511.org/transit/datafeeds?operator_id=AC"}
    monkeypatch.delenv(agencies.API_511_KEY_ENV, raising=False)
    with pytest.raises(RuntimeError, match=agencies.API_511_KEY_ENV):
        agencies.download_url(agency)

    monkeypatch.setenv(agencies.API_511_KEY_ENV, "secret-key")
    url = agencies.download_url(agency)
    assert "operator_id=AC" in url and "api_key=secret-key" in url
    assert "secret-key" not in agencies.redact(url)


def test_other_feeds_are_used_as_listed(monkeypatch):
    monkeypatch.delenv(agencies.API_511_KEY_ENV, raising=False)
    agency = {"id": "x", "gtfs_url": "https://example.com/gtfs.zip"}
    assert agencies.download_url(agency) == "https://example.com/gtfs.zip"


def test_agency_list_with_duplicate_ids_is_rejected(tmp_path, monkeypatch):
    path = tmp_path / "agencies.json"
    entry = {"id": "a", "display_name": "A", "gtfs_url": "https://example.com/a.zip"}
    path.write_text(json.dumps({"agencies": [entry, entry]}))
    monkeypatch.setenv("AGENCIES_FILE", str(path))
    with pytest.raises(ValueError, match="twice"):
        agencies.load_agencies()


def test_zip_feed_reads_files_in_a_subfolder(tmp_path):
    path = zip_feed(tmp_path / "feed.zip", MINIMAL, prefix="gtfs_lax-master/catalina_express/")
    with GtfsFeed.from_zip(path) as feed:
        feed.require(REQUIRED_FILES)
        assert [row["stop_name"] for row in feed.rows("stops")] == ["Alpha"]


def test_zip_feed_missing_required_files_fails(tmp_path):
    tables = {k: v for k, v in MINIMAL.items() if k != "stop_times"}
    path = zip_feed(tmp_path / "feed.zip", tables)
    with GtfsFeed.from_zip(path) as feed:
        with pytest.raises(FeedError, match="stop_times.txt"):
            feed.require(REQUIRED_FILES)


def test_byte_order_mark_is_dropped(tmp_path):
    path = tmp_path / "bom.zip"
    import zipfile
    with zipfile.ZipFile(path, "w") as zf:
        zf.writestr("stops.txt", "﻿stop_id,stop_name\nA,Alpha\n".encode("utf-8"))
    with GtfsFeed.from_zip(path) as feed:
        assert next(feed.rows("stops"))["stop_id"] == "A"
