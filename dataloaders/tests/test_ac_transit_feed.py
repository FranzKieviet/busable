"""Checks against the AC Transit feed checked in under transit_dataloader/data/ac-transit."""
import pytest

from transit_dataloader.dataloader import AGENCY, LOCAL_DATA_DIR, build_agency_documents
from transit_dataloader.gtfs_feed import GtfsFeed


@pytest.fixture(scope="module")
def ac_transit():
    warnings = []
    with GtfsFeed.from_directory(LOCAL_DATA_DIR / AGENCY) as feed:
        docs = build_agency_documents(AGENCY, feed, warnings)
    return docs, warnings


def test_counts(ac_transit):
    docs, _ = ac_transit
    assert len(docs["stops"]) == 4160
    assert len(docs["routes"]) == 157
    assert len(docs["trips"]) == 13099
    assert sum(len(t["arrivals"]) for t in docs["trips"]) == 615654
    assert len(docs["patterns"]) >= 203


def test_every_trip_has_a_time_for_each_stop_of_its_pattern(ac_transit):
    docs, _ = ac_transit
    stops_per_pattern = {p["pattern_id"]: len(p["stops"]) for p in docs["patterns"]}
    for trip in docs["trips"]:
        assert len(trip["arrivals"]) == len(trip["departures"]) == stops_per_pattern[trip["pattern_id"]]
        assert all(a <= d for a, d in zip(trip["arrivals"], trip["departures"]))


def test_patterns_reference_routes_and_stops_that_exist(ac_transit):
    docs, _ = ac_transit
    route_ids = {r["route_id"] for r in docs["routes"]}
    stop_ids = {s["stop_id"] for s in docs["stops"]}
    for pattern in docs["patterns"]:
        assert pattern["route_id"] in route_ids
        assert all(s["stop_id"] in stop_ids for s in pattern["stops"])


def test_trip_1070(ac_transit):
    docs, _ = ac_transit
    trip = next(t for t in docs["trips"] if t["trip_id"] == "ac-transit_trip_1070")
    assert trip["arrivals"][:2] == [37500, 37654]


def test_feed_has_expired(ac_transit):
    _, warnings = ac_transit
    assert any("Feed has expired" in w for w in warnings)
