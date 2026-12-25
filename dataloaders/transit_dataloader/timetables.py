"""
Full timetables for RAPTOR: every trip of an agency, grouped into patterns.

A pattern is one exact ordered list of stops, with each stop's boarding rules, within one route and direction.
Two trips share a pattern only if all of that matches, so every trip of a pattern can be scanned the same way.

patterns: { pattern_id, route_id, agency, stops: [{stop_id, can_board, can_exit}], is_active, load_id }
trips:    { trip_id, pattern_id, agency, headsign, runs_on: [1..7], start_date, end_date,
            arrivals: [int], departures: [int], is_active, load_id }

arrivals[i] and departures[i] are for the pattern's stops[i], in seconds from the start of the service day.
They do not wrap at midnight: 25:10:00 is 90600.
"""
import hashlib
import json
from datetime import datetime
from zoneinfo import ZoneInfo

from lib.mongodb import PATTERNS_COLLECTION_NAME, TRIPS_COLLECTION_NAME  # noqa: F401 (re-exported for the loader)
from transit_dataloader.dataloader import fill_missing_times, get_id, route_direction_id, time_to_seconds

# Agencies whose timetables are built. Every other agency still loads stops and routes only.
TIMETABLE_AGENCIES = {"ac-transit"}

# Every agency Busable loads is in California
SERVICE_TIMEZONE = ZoneInfo("America/Los_Angeles")

# calendar.txt day columns, numbered 1 = Monday to 7 = Sunday
DAY_COLUMNS = ("monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday")

# pickup_type / drop_off_type 1 means "not available". Blank, 0, 2 (phone) and 3 (ask the driver) still allow it.
NOT_AVAILABLE = "1"


class TimetableError(Exception):
    """The feed can't produce a correct timetable (e.g. no calendar.txt, or a trip with an unknown service_id)."""


def read_calendar(feed) -> dict:
    """Returns {service_id: {runs_on, start_date, end_date}} from calendar.txt. calendar_dates.txt is ignored."""
    if not feed.has("calendar"):
        raise TimetableError("calendar.txt is missing, so trips' service days are unknown")
    services = {}
    for row in feed.rows("calendar"):
        service_id = row["service_id"].strip()
        try:
            services[service_id] = {
                "runs_on": [day for day, column in enumerate(DAY_COLUMNS, start=1) if row[column].strip() == "1"],
                "start_date": int(row["start_date"]),
                "end_date": int(row["end_date"]),
            }
        except (KeyError, ValueError) as e:
            raise TimetableError(f"calendar.txt has an invalid row for service {service_id}: {e}") from None
    if not services:
        raise TimetableError("calendar.txt has no services")
    return services


def pattern_id_for(agency: str, route_id: str, direction_id: str, stops: list) -> str:
    """A hash of the route, direction, stops and boarding rules, so the same pattern gets the same id every load."""
    key = json.dumps([route_id, direction_id, [[s["stop_id"], s["can_board"], s["can_exit"]] for s in stops]], separators=(",", ":"))
    return get_id(agency, "pattern", hashlib.sha256(key.encode("utf-8")).hexdigest()[:16])


def _read_stop_times(agency, feed, known_trips):
    """
    {gtfs trip_id: [(stop_sequence, stop_id, arrival, departure, pickup_type, drop_off_type, shape_dist), ...]}.
    stop_times.txt need not be grouped or ordered by trip, so every row is collected before any trip is built.
    """
    stop_times = {}
    stop_ids = {}  # one shared string per stop id, rather than one per stop time
    unknown = set()
    for row in feed.rows("stop_times"):
        trip_id = row["trip_id"]
        if trip_id not in known_trips:
            unknown.add(trip_id)
            continue
        raw_stop = row["stop_id"]
        stop_id = stop_ids.get(raw_stop)
        if stop_id is None:
            stop_id = stop_ids[raw_stop] = get_id(agency, "stop", raw_stop)
        stop_times.setdefault(trip_id, []).append((
            int(row["stop_sequence"]),
            stop_id,
            row["arrival_time"].strip(),
            row["departure_time"].strip(),
            (row.get("pickup_type") or "").strip(),
            (row.get("drop_off_type") or "").strip(),
            row.get("shape_dist_traveled") or "",
        ))
    if unknown:
        raise TimetableError(f"stop_times.txt has {len(unknown)} trip ids not in trips.txt, e.g. {sorted(unknown)[:5]}")
    return stop_times


def build_timetables(agency: str, feed, warnings: list, today: int = None):
    """Returns (patterns, trips) for one agency. Appends anything worth knowing that doesn't stop the load to warnings."""
    calendar = read_calendar(feed)

    trips_meta = {}
    unknown_services = set()
    for trip in feed.rows("trips"):
        service_id = trip["service_id"].strip()
        if service_id not in calendar:
            unknown_services.add(service_id)
            continue
        trips_meta[trip["trip_id"]] = trip
    if unknown_services:
        raise TimetableError(f"trips.txt uses service ids not in calendar.txt: {sorted(unknown_services)[:10]}")

    stop_times = _read_stop_times(agency, feed, trips_meta)

    patterns = {}
    trips = []
    without_stop_times = []
    untimed = []
    for gtfs_trip_id, trip in trips_meta.items():
        rows = stop_times.pop(gtfs_trip_id, None)
        if not rows:
            without_stop_times.append(gtfs_trip_id)
            continue
        rows.sort(key=lambda r: r[0])

        # Same interpolation as the routes collection, for stops without a time of their own
        timed = [{"arrival_time": r[2], "departure_time": r[3], "shape_dist_traveled": r[6]} for r in rows]
        fill_missing_times(timed)
        if any(not t["arrival_time"] or not t["departure_time"] for t in timed):
            # Only possible if the first or last stop has no time, which GTFS does not allow
            untimed.append(gtfs_trip_id)
            continue

        stops = [{"stop_id": r[1], "can_board": r[4] != NOT_AVAILABLE, "can_exit": r[5] != NOT_AVAILABLE} for r in rows]
        route_id = route_direction_id(agency, trip)
        direction_id = str(trip.get("direction_id", "0"))
        pattern_id = pattern_id_for(agency, route_id, direction_id, stops)
        if pattern_id not in patterns:
            patterns[pattern_id] = {"pattern_id": pattern_id, "route_id": route_id, "agency": agency, "stops": stops}

        service = calendar[trip["service_id"].strip()]
        trips.append({
            "trip_id": get_id(agency, "trip", gtfs_trip_id),
            "pattern_id": pattern_id,
            "agency": agency,
            "headsign": trip.get("trip_headsign", ""),
            "runs_on": service["runs_on"],
            "start_date": service["start_date"],
            "end_date": service["end_date"],
            "arrivals": [time_to_seconds(t["arrival_time"]) for t in timed],
            "departures": [time_to_seconds(t["departure_time"]) for t in timed],
        })

    if without_stop_times:
        warnings.append(f"{len(without_stop_times)} trips have no stop times and were skipped, e.g. {without_stop_times[:5]}")
    if untimed:
        warnings.append(f"{len(untimed)} trips have a first or last stop without a time and were skipped, e.g. {untimed[:5]}")

    today = today or int(datetime.now(SERVICE_TIMEZONE).strftime("%Y%m%d"))
    last_service_day = max(service["end_date"] for service in calendar.values())
    if last_service_day < today:
        warnings.append(f"Feed has expired: calendar.txt service ended {last_service_day}")

    print(f"Built {len(trips)} trips in {len(patterns)} patterns for agency {agency}")
    return list(patterns.values()), trips
