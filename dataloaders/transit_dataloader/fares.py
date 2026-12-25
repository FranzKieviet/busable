"""
An agency's fares, from fare_attributes.txt and fare_rules.txt, plus daily caps from fare_caps.json.

fares: { fare_id, agency, one_way_price, currency, route_ids, contains_zones,
         daily_cap, daily_cap_source, daily_cap_checked_on, is_active, load_id }

- one_way_price and daily_cap are integer cents.
- route_ids are the routes documents (route and direction) the fare's rules name. Empty means the rules name no
  route, which in GTFS means the fare is not limited to particular routes.
- contains_zones are the zones (contains_id) the fare's rules name. They are kept as given rather than used to
  decide which fare applies to a ride.
- GTFS has no daily caps, so they come from fare_caps.json, one entry per fare with the page the number was read
  from and the date it was checked. A cap stays null until it has been confirmed there.

Fares never fail a load: a feed without fare_attributes.txt loads with no fares and a "no fare data" warning.
"""
import json
from decimal import Decimal, InvalidOperation
from pathlib import Path

from lib.mongodb import FARES_COLLECTION_NAME  # noqa: F401 (re-exported for the loader)
from transit_dataloader.dataloader import get_id, route_direction_id

FARE_CAPS_FILE = Path(__file__).parent / "fare_caps.json"

NO_FARE_DATA = "no fare data"


class FareCapsError(Exception):
    """fare_caps.json is invalid, e.g. a cap without the source it was read from."""


def load_fare_caps(agency: str, path: Path = FARE_CAPS_FILE) -> dict:
    """{gtfs fare_id: {daily_cap, source, checked_on}} for one agency."""
    with open(path, encoding="utf-8") as fh:
        entries = json.load(fh)["fares"]
    caps = {}
    for entry in entries:
        if entry["agency"] != agency:
            continue
        fare_id = entry["fare_id"]
        if fare_id in caps:
            raise FareCapsError(f"fare_caps.json lists {agency} fare {fare_id} twice")
        cap = entry.get("daily_cap")
        if cap is not None:
            if not isinstance(cap, int) or isinstance(cap, bool) or cap <= 0:
                raise FareCapsError(f"fare_caps.json: daily_cap for {agency} {fare_id} must be whole cents, got {cap!r}")
            if not entry.get("source") or not entry.get("checked_on"):
                raise FareCapsError(f"fare_caps.json: daily_cap for {agency} {fare_id} needs a source and checked_on date")
        checked_on = entry.get("checked_on")
        if checked_on is not None and not (isinstance(checked_on, int) and 19000101 <= checked_on <= 99991231):
            raise FareCapsError(f"fare_caps.json: checked_on for {agency} {fare_id} must be a YYYYMMDD number, got {checked_on!r}")
        caps[fare_id] = {"daily_cap": cap, "source": entry.get("source"), "checked_on": checked_on}
    return caps


def price_to_cents(price: str) -> int:
    """'3.00' -> 300. Raises ValueError unless the price is a whole number of cents."""
    try:
        cents = Decimal(price.strip()) * 100
    except InvalidOperation:
        raise ValueError(f"not a number: {price!r}") from None
    if cents != cents.to_integral_value() or cents < 0:
        raise ValueError(f"not a whole number of cents: {price!r}")
    return int(cents)


def build_fares(agency: str, feed, routes: list, warnings: list, caps_path: Path = FARE_CAPS_FILE) -> list:
    """Returns the agency's fare documents. routes are the agency's new routes documents."""
    if not feed.has("fare_attributes"):
        warnings.append(f"{NO_FARE_DATA}: the feed has no fare_attributes.txt")
        return []

    caps = load_fare_caps(agency, caps_path)

    # A GTFS route_id names a route in both directions; routes documents are one per direction
    route_docs_by_gtfs_route = {}
    for trip in feed.rows("trips"):
        route_docs_by_gtfs_route.setdefault(trip["route_id"], set()).add(route_direction_id(agency, trip))
    loaded_route_ids = {r["route_id"] for r in routes}

    fares = {}
    for row in feed.rows("fare_attributes"):
        gtfs_fare_id = row["fare_id"].strip()
        try:
            cents = price_to_cents(row["price"])
        except ValueError as e:
            warnings.append(f"Fare {gtfs_fare_id} skipped: price {e}")
            continue
        cap = caps.get(gtfs_fare_id, {})
        fares[gtfs_fare_id] = {
            "fare_id": get_id(agency, "fare", gtfs_fare_id),
            "agency": agency,
            "one_way_price": cents,
            "currency": row["currency_type"].strip(),
            "route_ids": set(),
            "contains_zones": set(),
            "daily_cap": cap.get("daily_cap"),
            "daily_cap_source": cap.get("source"),
            "daily_cap_checked_on": cap.get("checked_on"),
        }

    unknown_routes = set()
    origin_destination_rules = set()
    if feed.has("fare_rules"):
        for rule in feed.rows("fare_rules"):
            fare = fares.get(rule["fare_id"].strip())
            if fare is None:
                continue
            route_id = (rule.get("route_id") or "").strip()
            if route_id:
                route_docs = route_docs_by_gtfs_route.get(route_id, set()) & loaded_route_ids
                if route_docs:
                    fare["route_ids"].update(route_docs)
                else:
                    unknown_routes.add(route_id)
            zone = (rule.get("contains_id") or "").strip()
            if zone:
                fare["contains_zones"].add(zone)
            if (rule.get("origin_id") or "").strip() or (rule.get("destination_id") or "").strip():
                origin_destination_rules.add(rule["fare_id"].strip())

    if unknown_routes:
        warnings.append(f"fare_rules.txt names routes with no trips, left out of route_ids: {sorted(unknown_routes)[:10]}")
    if origin_destination_rules:
        warnings.append(f"Fares {sorted(origin_destination_rules)[:10]} have origin/destination zone rules, which are not stored")
    missing_caps = sorted(set(caps) - set(fares))
    if missing_caps:
        warnings.append(f"fare_caps.json lists fares not in the feed: {missing_caps}")

    docs = []
    for fare in fares.values():
        fare["route_ids"] = sorted(fare["route_ids"])
        fare["contains_zones"] = sorted(fare["contains_zones"])
        docs.append(fare)
    print(f"Processed {len(docs)} fares for agency {agency}")
    return docs
