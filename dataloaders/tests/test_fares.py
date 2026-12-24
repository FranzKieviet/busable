import json

import pytest

from transit_dataloader.dataloader import build_agency_documents
from transit_dataloader.fares import FareCapsError, build_fares, load_fare_caps, price_to_cents
from transit_dataloader.gtfs_feed import GtfsFeed

BASE = {
    "agency": "agency_id,agency_name\n1,T",
    "stops": "stop_id,stop_name,stop_lat,stop_lon\nA,A,37.0,-122.0\nB,B,37.1,-122.0",
    "routes": "route_id,route_short_name,route_long_name\nLOCAL,L,Local\nXPRESS,X,Express",
    "trips": "trip_id,route_id,service_id,direction_id\nl0,LOCAL,S,0\nl1,LOCAL,S,1\nx0,XPRESS,S,0",
    "stop_times": "trip_id,arrival_time,departure_time,stop_id,stop_sequence\n"
                  "l0,08:00:00,08:00:00,A,1\nl0,08:10:00,08:10:00,B,2\n"
                  "l1,09:00:00,09:00:00,B,1\nl1,09:10:00,09:10:00,A,2\n"
                  "x0,10:00:00,10:00:00,A,1\nx0,10:10:00,10:10:00,B,2",
}
FARES = {
    "fare_attributes": "fare_id,price,currency_type,payment_method,transfers\nLOCAL,2.50,USD,0,0\nXP,6.5,USD,0,0",
    "fare_rules": "fare_id,route_id,origin_id,destination_id,contains_id\nLOCAL,LOCAL,,,\nXP,XPRESS,,,E\nXP,XPRESS,,,W",
}


def caps_file(tmp_path, entries):
    path = tmp_path / "caps.json"
    path.write_text(json.dumps({"fares": entries}))
    return path


def load(make_feed, tables, tmp_path, caps=()):
    warnings = []
    with GtfsFeed.from_directory(make_feed(tables)) as feed:
        docs = build_agency_documents("t", feed, warnings)
        # Rebuild fares against the test caps file rather than the checked-in one
        fares = build_fares("t", feed, docs["routes"], [], caps_path=caps_file(tmp_path, list(caps)))
    return {f["fare_id"]: f for f in fares}, docs, warnings


def test_prices_in_cents_routes_by_direction_and_zones_kept(make_feed, tmp_path):
    fares, _, _ = load(make_feed, {**BASE, **FARES}, tmp_path)
    local, express = fares["t_fare_LOCAL"], fares["t_fare_XP"]
    assert local["one_way_price"] == 250 and express["one_way_price"] == 650
    assert local["currency"] == "USD"
    # Both directions of the GTFS route, as ids of routes documents
    assert local["route_ids"] == ["t_route_LOCAL_0", "t_route_LOCAL_1"]
    assert express["route_ids"] == ["t_route_XPRESS_0"]
    assert local["contains_zones"] == [] and express["contains_zones"] == ["E", "W"]
    assert local["daily_cap"] is None and local["daily_cap_source"] is None and local["daily_cap_checked_on"] is None


def test_missing_fare_files_do_not_fail_the_load(make_feed, tmp_path):
    fares, docs, warnings = load(make_feed, BASE, tmp_path)
    assert fares == {} and docs["fares"] == []
    assert len(docs["stops"]) == 2
    assert any(w.startswith("no fare data") for w in warnings)


def test_fare_attributes_without_rules_apply_to_no_particular_route(make_feed, tmp_path):
    tables = {**BASE, "fare_attributes": FARES["fare_attributes"]}
    fares, _, _ = load(make_feed, tables, tmp_path)
    assert fares["t_fare_LOCAL"]["route_ids"] == []


def test_confirmed_cap_is_used(make_feed, tmp_path):
    caps = [{"agency": "t", "fare_id": "LOCAL", "daily_cap": 500, "source": "https://example.com/fares", "checked_on": 20261224}]
    fares, _, _ = load(make_feed, {**BASE, **FARES}, tmp_path, caps)
    assert fares["t_fare_LOCAL"]["daily_cap"] == 500
    assert fares["t_fare_LOCAL"]["daily_cap_source"] == "https://example.com/fares"
    assert fares["t_fare_LOCAL"]["daily_cap_checked_on"] == 20261224
    assert fares["t_fare_XP"]["daily_cap"] is None


@pytest.mark.parametrize("entry, message", [
    ({"daily_cap": 500, "source": None, "checked_on": 20261224}, "needs a source"),
    ({"daily_cap": 500, "source": "https://example.com", "checked_on": None}, "needs a source"),
    ({"daily_cap": 5.0, "source": "https://example.com", "checked_on": 20261224}, "whole cents"),
    ({"daily_cap": None, "source": None, "checked_on": "2026-12-24"}, "YYYYMMDD"),
])
def test_cap_without_its_source_is_rejected(tmp_path, entry, message):
    path = caps_file(tmp_path, [{"agency": "t", "fare_id": "LOCAL", **entry}])
    with pytest.raises(FareCapsError, match=message):
        load_fare_caps("t", path)


@pytest.mark.parametrize("price, cents", [("3.00", 300), ("6.5", 650), ("0", 0), (" 2.25 ", 225)])
def test_price_to_cents(price, cents):
    assert price_to_cents(price) == cents


@pytest.mark.parametrize("price", ["2.505", "abc", "-1.00"])
def test_prices_that_are_not_whole_cents_are_rejected(price):
    with pytest.raises(ValueError):
        price_to_cents(price)


def test_checked_in_caps_file_is_valid_and_unconfirmed():
    caps = load_fare_caps("ac-transit")
    assert set(caps) == {"L353", "L353_E", "L353_W", "T361", "TL361"}
    # Not confirmed yet: every cap stays null until a number is checked against its source
    assert all(c["daily_cap"] is None and c["checked_on"] is None for c in caps.values())
