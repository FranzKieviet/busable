import hashlib
import sys
from datetime import datetime
from pathlib import Path

PROJECT_ROOT = Path(__file__).resolve().parents[2]
if str(PROJECT_ROOT) not in sys.path:
    sys.path.insert(0, str(PROJECT_ROOT))

from lib.mongodb import load_agency_transit_data, STOPS_COLLECTION_NAME, ROUTES_COLLECTION_NAME
from transit_dataloader.gtfs_feed import GtfsFeed

# The loader functions below raise on bad data rather than returning partial results:
# a failed load must be recorded as failed and leave the live data in place.

### For local testing: loads the copy of the AC Transit feed in data/ (see main)
AGENCY = "ac-transit"
LOCAL_DATA_DIR = Path(__file__).parent / "data"
ROUTE_COLOR_PALETTE = [
    # --- Red & Crimson (1-10) ---
    "#E6194B", "#C8102E", "#9A0007", "#D32F2F", "#B71C1C",
    "#FF1744", "#880E4F", "#E53935", "#AD1457", "#D81B60",

    # --- Orange & Amber (11-20) ---
    "#F58231", "#D95F02", "#E65100", "#FF6F00", "#BF360C",
    "#EF6C00", "#F4511E", "#D84315", "#E6AB02", "#A6761D",

    # --- Gold & Dark Yellow (21-30) ---
    "#808000", "#B7950B", "#B58900", "#9A6324", "#7D6608",
    "#D4AC0D", "#AF601A", "#883500", "#6E2C00", "#935116",

    # --- Green & Lime (31-40) ---
    "#3CB44B", "#1B9E77", "#66A61E", "#2E7D32", "#1B5E20",
    "#008000", "#00A86B", "#006400", "#558B2F", "#33691E",

    # --- Teal & Mint (41-50) ---
    "#469990", "#008577", "#00695C", "#004D40", "#008080",
    "#005F73", "#0A9396", "#007A78", "#116466", "#014F56",

    # --- Cyan & Light Blue (51-60) ---
    "#42D4F4", "#00838F", "#006064", "#0288D1", "#01579B",
    "#0077B6", "#0096C7", "#00B4D8", "#03045E", "#023E8A",

    # --- Blue & Navy (61-70) ---
    "#4363D8", "#1F78B4", "#000075", "#1565C0", "#0D47A1",
    "#1E3A8A", "#1D4ED8", "#2563EB", "#1A237E", "#0F172A",

    # --- Purple & Indigo (71-80) ---
    "#911EB4", "#7570B3", "#6A1B9A", "#4A148C", "#512DA8",
    "#311B92", "#4C1D95", "#581C87", "#6B21A8", "#7E22CE",

    # --- Magenta & Deep Pink (81-90) ---
    "#F032E6", "#E7298A", "#C2185B", "#880E4F", "#A21CAF",
    "#BE185D", "#9D174D", "#831843", "#701A75", "#86198F",

    # --- Brown & Earth Tones (91-100) ---
    "#5C4033", "#4A235A", "#421880", "#5D4037", "#3E2723",
    "#4A3B32", "#5B3A29", "#3B2F2F", "#4A0E17", "#31111D",
]


def get_id(agency, type, id, direction_id=None):
    if direction_id is not None:
        return agency + "_" + type + "_" + id + "_" + direction_id
    return agency + "_" + type + "_" + id

def get_route_color(route):
    """
    Returns a hex color (#RRGGBB). Uses the agency supplied
    route_color when valid, otherwise picks a palette color from a hash of the
    route_id so the color is stable across data loads.
    """
    digest = hashlib.md5(route["route_id"].encode("utf-8")).hexdigest()
    return ROUTE_COLOR_PALETTE[int(digest, 16) % len(ROUTE_COLOR_PALETTE)]

def process_routes(agency, feed):
    """
    Creates routes:
    {
        "route_id": {
            "_id": "AC_7",
            "route_short_name": "7",
            "route_long_name": "San Pablo Avenue",
            "route_color": "#4363D8"
        }
    }
    """
    routes = {}
    for route in feed.rows("routes"):
        new_route = {}
        new_route_id = get_id(agency, "route", route["route_id"])
        new_route["_id"] = new_route_id
        new_route["route_short_name"] = route["route_short_name"]
        new_route["route_long_name"] = route["route_long_name"]
        new_route["route_color"] = get_route_color(route)
        routes[route["route_id"]] = new_route
    print(f"Processed {len(routes)} routes for agency {agency}")
    return routes

def process_trips(agency, feed):
    """
    Creates trips:
    {
        "trip_id": "AC_7_0",
        "route_id": "AC_7"
    }
    """
    trips = {}
    for trip in feed.rows("trips"):
        trips[trip["trip_id"]] = get_id(agency, "route", trip["route_id"], trip["direction_id"])
    print(f"Processed {len(trips)} trips for agency {agency}")
    return trips

def seconds_to_time(total_seconds):
    """Converts total seconds to HH:MM:SS, hours can go past 24 like GTFS times."""
    total_seconds = int(round(total_seconds))
    return f"{total_seconds // 3600:02d}:{total_seconds % 3600 // 60:02d}:{total_seconds % 60:02d}"

def fill_missing_times(trip_list):
    """
    GTFS only requires times on timepoints, other stops can have blank arrival/departure times.
    Fills those in place by interpolating between the surrounding timed stops, using
    shape_dist_traveled when the feed has it and the number of stops otherwise.
    """
    for stop in trip_list:
        # A stop with only one of the two times gets the same value for both
        if not stop["arrival_time"]:
            stop["arrival_time"] = stop["departure_time"]
        if not stop["departure_time"]:
            stop["departure_time"] = stop["arrival_time"]

    timed = [i for i, stop in enumerate(trip_list) if stop["arrival_time"]]
    for start, end in zip(timed, timed[1:]):
        if end - start < 2:
            continue
        start_sec = time_to_seconds(trip_list[start]["departure_time"])
        end_sec = time_to_seconds(trip_list[end]["arrival_time"])
        try:
            dists = [float(trip_list[i]["shape_dist_traveled"]) for i in range(start, end + 1)]
        except ValueError:
            dists = None
        if not dists or dists[-1] <= dists[0]:
            dists = list(range(start, end + 1))
        for i in range(start + 1, end):
            fraction = (dists[i - start] - dists[0]) / (dists[-1] - dists[0])
            time = seconds_to_time(start_sec + fraction * (end_sec - start_sec))
            trip_list[i]["arrival_time"] = time
            trip_list[i]["departure_time"] = time

def process_trip_times(agency, feed, trips):
    """
    Creates trips times:
    {
        "trip_id": [
            {
                "stop_id": "stop_100234",
                "arrival_time": "08:00:00",
                "departure_time": "08:01:00",
                "route_id": "AC_7"
            },
            {
                "stop_id": "stop_100235",
                "arrival_time": "08:05:00",
                "departure_time": "08:06:00",
                "route_id": "AC_7"
            }
        ]

    Only the first trip seen for each route (per the trips mapping) is kept, since callers
    use a single representative trip per route and holding every stop_time runs out of memory
    for large agencies.
    """
    trip_times = {}
    representative_trips = {}
    #Process each time a bus stops at a stop, and add it to the trips dictionary
    for trip_time in feed.rows("stop_times"):
        route_id = trips[trip_time["trip_id"]]
        if representative_trips.setdefault(route_id, trip_time["trip_id"]) != trip_time["trip_id"]:
            continue
        new_trip_time ={
                "stop_id": get_id(agency, "stop", trip_time["stop_id"]),
                "arrival_time": trip_time["arrival_time"],
                "departure_time": trip_time["departure_time"],
                "route_id": route_id,
                "stop_sequence": int(trip_time["stop_sequence"]),
                "shape_dist_traveled": trip_time.get("shape_dist_traveled", "")
            }
        if trip_time["trip_id"] in trip_times:
            trip_times[trip_time["trip_id"]].append(new_trip_time)
        else:
            trip_times[trip_time["trip_id"]] = [new_trip_time]

    #Sort the trips by stop sequence for each trip_id, some feeds leave times blank on non-timepoint stops
    for trip_id in trip_times:
        trip_times[trip_id] = sorted(trip_times[trip_id], key=lambda x: x["stop_sequence"])
        fill_missing_times(trip_times[trip_id])
    print(f"Processed {len(trip_times)} trips for agency {agency}")
    return trip_times

def create_basic_stops(agency, feed):
    """
    Creates basic stops:
    {
        "stop_id": {
            "stop_id": "ac-transit_stop_100234",
            "stop_name": "El Cerrito Plaza BART",
            "agency": "ac-transit",
            "location": {
                "type": "Point",
                "coordinates": [-122.302, 37.898]
            },
            "routes_served": [],
            "next_connections": []
        }
    }
    """
    stops = {}

    for stop in feed.rows("stops"):
        new_stop = {}
        new_stop_id = get_id(agency, "stop", stop["stop_id"])
        new_stop["stop_id"] = new_stop_id
        new_stop["stop_name"] = stop["stop_name"]
        new_stop["agency"] = agency
        new_stop["routes_served"] = []
        new_stop["next_connections"] = []

        #Add location:
        new_stop["location"] = {
            "type": "Point",
            "coordinates": [float(stop["stop_lon"]), float(stop["stop_lat"])]
        }
        stops[new_stop_id] = new_stop
    print(f"Processed {len(stops)} stops for agency {agency}")
    return stops

def calculate_travel_time(departure_time, arrival_time):
    """
    Calculates the travel time in seconds between two times in the format HH:MM:SS.
    """
    try:
        departure_time_parts = departure_time.split(":")
        arrival_time_parts = arrival_time.split(":")

        departure_seconds = int(departure_time_parts[0]) * 3600 + int(departure_time_parts[1]) * 60 + int(departure_time_parts[2])
        arrival_seconds = int(arrival_time_parts[0]) * 3600 + int(arrival_time_parts[1]) * 60 + int(arrival_time_parts[2])

        return arrival_seconds - departure_seconds
    except Exception as e:
        print(f"Error calculating travel time between {departure_time} and {arrival_time}: {e}")
        return 0

def process_stops(agency, feed):
    routes = process_routes(agency, feed)
    trips = process_trips(agency, feed)
    trip_times = process_trip_times(agency, feed, trips)
    stops = create_basic_stops(agency, feed)

    trip_gtfs_route_ids = {trip["trip_id"]: trip["route_id"] for trip in feed.rows("trips")}

    seen_routes = set()

    for trip_id, trip_list in trip_times.items():
        # Skip this trip if we've already processed this route
        route_id = trip_list[0]["route_id"] if trip_list else None
        if route_id in seen_routes:
            continue
        seen_routes.add(route_id)
        route = routes[trip_gtfs_route_ids[trip_id]]

        # trip_list is a list of stops for this trip, sorted by arrival time
        for i, trip_stop in enumerate(trip_list):
            stop_id = trip_stop["stop_id"]

            # Add route to routes_served if not already there
            route_info = {
                "route_id": route_id,
                "route_short_name": route["route_short_name"],
                "route_long_name": route["route_long_name"],
                "route_color": route["route_color"]
            }
            if route_info not in stops[stop_id]["routes_served"]:
                stops[stop_id]["routes_served"].append(route_info)

            # Add the next stop connection
            if i < len(trip_list) - 1:
                next_stop = trip_list[i + 1]
                next_stop_connection = {
                    "stop_id": next_stop["stop_id"],
                    "route_id": route_id,
                    "travel_time_sec": calculate_travel_time(trip_stop["departure_time"], next_stop["arrival_time"])
                }
                stops[stop_id]["next_connections"].append(next_stop_connection)
            # Add the previous stop connection
            if i > 0:
                prev_stop = trip_list[i - 1]
                prev_stop_connection = {
                    "stop_id": prev_stop["stop_id"],
                    "route_id": route_id,
                    "travel_time_sec": calculate_travel_time(prev_stop["departure_time"], trip_stop["arrival_time"])
                }
                stops[stop_id]["next_connections"].append(prev_stop_connection)
    return stops

def time_to_seconds(hms):
    """Converts HH:MM:SS to total seconds."""
    hours, minutes, seconds = map(int, hms.split(":"))
    return hours * 3600 + minutes * 60 + seconds


def get_agency_display_name(agency):
    """Returns a human-friendly agency name for route documents."""
    aliases = {
        "ac-transit": "AC Transit"
    }
    return aliases.get(agency.lower(), agency.replace("-", " ").title())


def get_direction_name(direction_id):
    """Maps GTFS direction_id to a human-readable label."""
    direction_id = str(direction_id)
    if direction_id == "0":
        return "Outbound"
    if direction_id == "1":
        return "Inbound"
    return f"Direction {direction_id}"


def route_direction_id(agency, trip):
    """The id of the routes document for a trip's route and direction, e.g. ac-transit_route_W_0."""
    return get_id(agency, "route", trip["route_id"], str(trip.get("direction_id", "0")))


def process_route_documents(agency, feed):
    """
    Creates route documents shaped like:
    {
        "route_id": "ac-transit_route_W_0",
        "agency": "ac-transit",
        "route_short_name": "W",
        "route_color": "#4363D8",
        "direction": "Outbound",
        "ordered_stops": [
            {"stop_id": "ac-transit_stop_3", "sequence": 0, "cumulative_time_sec": 0},
            {"stop_id": "ac-transit_stop_6529", "sequence": 1, "cumulative_time_sec": 117}
        ]
    }
    """
    route_metadata = process_routes(agency, feed)
    trip_rows = {}
    for trip in feed.rows("trips"):
        trip_rows[trip["trip_id"]] = trip

    # Key by route and direction so process_trip_times keeps a trip for each direction
    trip_times = process_trip_times(agency, feed, {
        trip_id: route_direction_id(agency, trip)
        for trip_id, trip in trip_rows.items()
    })
    route_docs = {}
    seen_trip_paths = set()

    for trip_id, trip_stops in trip_times.items():
        if not trip_stops:
            continue

        trip = trip_rows.get(trip_id)
        if not trip:
            continue

        route_id = trip["route_id"]
        route_meta = route_metadata.get(route_id, {})
        route_short_name = route_meta.get("route_short_name") or trip.get("trip_short_name") or route_id
        direction_id = trip.get("direction_id", "0")
        route_key = (route_id, str(direction_id))

        if route_key in seen_trip_paths:
            continue
        seen_trip_paths.add(route_key)

        first_stop_time = time_to_seconds(trip_stops[0]["arrival_time"])
        ordered_stops = []
        for sequence, stop in enumerate(trip_stops):
            cumulative_time_sec = max(0, time_to_seconds(stop["arrival_time"]) - first_stop_time)
            ordered_stops.append({
                "stop_id":  stop["stop_id"],
                "sequence": sequence,
                "cumulative_time_sec": cumulative_time_sec,
            })

        # Same id format as routes_served on stops, so a route id from a stop finds its route document
        doc_id = route_direction_id(agency, trip)
        route_docs[doc_id] = {
            "route_id": doc_id,
            "agency": agency,
            "route_short_name": route_short_name,
            "route_color": route_meta.get("route_color") or get_route_color(trip),
            "direction": get_direction_name(direction_id),
            "ordered_stops": ordered_stops,
        }

    print(f"Processed {len(route_docs)} route documents for agency {agency}")
    return route_docs


def build_agency_documents(agency, feed, warnings=None):
    """
    Builds the new documents for one agency: {collection name: [documents]}.
    Every agency gets fares; agencies on the timetable allowlist also get patterns and trips. Every agency's documents
    include all of these collections (empty where there is nothing), so a load always replaces all of the agency's
    data at once.
    """
    # Imported here: timetables and fares build on the helpers in this module
    from transit_dataloader.timetables import (
        TIMETABLE_AGENCIES, PATTERNS_COLLECTION_NAME, TRIPS_COLLECTION_NAME, build_timetables,
    )
    from transit_dataloader.fares import FARES_COLLECTION_NAME, build_fares

    warnings = [] if warnings is None else warnings
    stops = list(process_stops(agency, feed).values())
    routes = list(process_route_documents(agency, feed).values())
    patterns, trips = build_timetables(agency, feed, warnings) if agency in TIMETABLE_AGENCIES else ([], [])
    fares = build_fares(agency, feed, routes, warnings)
    return {
        STOPS_COLLECTION_NAME: stops,
        ROUTES_COLLECTION_NAME: routes,
        PATTERNS_COLLECTION_NAME: patterns,
        TRIPS_COLLECTION_NAME: trips,
        FARES_COLLECTION_NAME: fares,
    }


def main():
    """Loads the AC Transit feed in data/ straight into Mongo, without a load_runs record. For local testing."""
    data_version = datetime.now().strftime("%Y%m%d_%H%M%S")
    warnings = []
    with GtfsFeed.from_directory(LOCAL_DATA_DIR / AGENCY) as feed:
        docs = build_agency_documents(AGENCY, feed, warnings)
    for warning in warnings:
        print(f"Warning: {warning}")
    load_agency_transit_data(agency=AGENCY, docs_by_collection_name=docs, load_id=data_version)


if __name__ == "__main__":
    main()
