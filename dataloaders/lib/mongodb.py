import os
import pymongo
from pymongo import MongoClient, ReadPreference
from pymongo.read_concern import ReadConcern
from pymongo.write_concern import WriteConcern
from dotenv import load_dotenv

# Load local .env if present (useful for local dev)
load_dotenv()

# Terraform sets this per environment: busable_dev for dev (us-east-1), busable for prod (us-west-2)
MONGO_DATABASE_NAME = os.getenv("MONGO_DATABASE_NAME", "busable")

# Every agency's transit data lives in these collections, and every region's places in the places collection.
# Only documents with is_active = True are served.
STOPS_COLLECTION_NAME = "stops"
ROUTES_COLLECTION_NAME = "routes"
PLACES_COLLECTION_NAME = "places"
# Full timetables, for agencies on the timetable allowlist (transit_dataloader/timetables.py)
PATTERNS_COLLECTION_NAME = "patterns"
TRIPS_COLLECTION_NAME = "trips"
# Every agency's fares (transit_dataloader/fares.py)
FARES_COLLECTION_NAME = "fares"

_client = None


def _mongo_uri():
    """
    Resolves MongoDB connection string with fallbacks for local dev vs Lambda:
    1. Check MONGO_URI
    2. Check MONGO_CONNECTION_STRING
    3. Fallback to local MongoDB instance (single node replica set, see scripts/docker-compose.yml)
    """
    return (
        os.getenv("MONGO_URI")
        or os.getenv("MONGO_CONNECTION_STRING")
        or "mongodb://localhost:27017/?directConnection=true"
    )


def get_mongo_client():
    # One client per process: Lambda reuses the process between invocations
    global _client
    if _client is None:
        _client = MongoClient(_mongo_uri())
    return _client


def get_database():
    return get_mongo_client()[MONGO_DATABASE_NAME]


def describe_target() -> str:
    """Host and database the loader writes to, without credentials, so the logs show where a load went."""
    host = _mongo_uri().split("://", 1)[-1].split("@", 1)[-1].split("/", 1)[0].split("?", 1)[0]
    return f"{host}/{MONGO_DATABASE_NAME}"


def _ensure_transit_indexes(db):
    stops = db[STOPS_COLLECTION_NAME]
    stops.create_index([("location", pymongo.GEOSPHERE), ("is_active", pymongo.ASCENDING)])
    stops.create_index([("stop_id", pymongo.ASCENDING), ("is_active", pymongo.ASCENDING)])
    stops.create_index([("agency", pymongo.ASCENDING), ("is_active", pymongo.ASCENDING)])

    routes = db[ROUTES_COLLECTION_NAME]
    routes.create_index([("route_id", pymongo.ASCENDING), ("is_active", pymongo.ASCENDING)])
    routes.create_index([("agency", pymongo.ASCENDING), ("is_active", pymongo.ASCENDING)])

    # Timetables (transit_dataloader/timetables.py): patterns through a stop, and trips of a pattern
    patterns = db[PATTERNS_COLLECTION_NAME]
    patterns.create_index([("stops.stop_id", pymongo.ASCENDING), ("is_active", pymongo.ASCENDING)])
    patterns.create_index([("agency", pymongo.ASCENDING), ("is_active", pymongo.ASCENDING)])

    trips = db[TRIPS_COLLECTION_NAME]
    trips.create_index([("pattern_id", pymongo.ASCENDING), ("is_active", pymongo.ASCENDING)])
    trips.create_index([("agency", pymongo.ASCENDING), ("is_active", pymongo.ASCENDING)])

    fares = db[FARES_COLLECTION_NAME]
    fares.create_index([("agency", pymongo.ASCENDING), ("is_active", pymongo.ASCENDING)])


def _ensure_places_indexes(db):
    places = db[PLACES_COLLECTION_NAME]
    places.create_index([("location", pymongo.GEOSPHERE), ("is_active", pymongo.ASCENDING)])
    places.create_index([("region", pymongo.ASCENDING), ("is_active", pymongo.ASCENDING)])


def _load_and_swap(client, docs_by_collection, scope_field: str, scope_value: str, load_id: str, in_swap_transaction=None):
    """
    Replaces one scope's documents (an agency's transit data, or a region's places) without ever serving a partial load.

    1. Clear out inactive documents left behind by an earlier load of this scope that failed part way.
    2. Insert the new documents with is_active = False, so the API ignores them while they load.
    3. In one transaction, deactivate the scope's current documents and activate the new ones.
       Readers see either the old set or the new set, never a mix of the two.
       in_swap_transaction(session), if given, runs inside the same transaction; raising from it cancels the swap.
    4. Delete the scope's now inactive (old) documents.

    docs_by_collection maps a collection to the list of new documents for it. A collection with no new
    documents still takes part, so the scope's old documents in it are removed.
    Transactions require a replica set (Atlas, or the local single node replica set in scripts/docker-compose.yml).
    """
    scope_filter = {scope_field: scope_value}
    label = f"{scope_field} {scope_value}"

    # 1. Leftovers from a failed load
    for coll in docs_by_collection:
        stale = coll.delete_many({**scope_filter, "is_active": False}).deleted_count
        if stale:
            print(f"Removed {stale} {coll.name} left inactive by an earlier load of {label}")

    # 2. Insert the new load as inactive
    for coll, docs in docs_by_collection.items():
        for doc in docs:
            doc[scope_field] = scope_value
            doc["is_active"] = False
            doc["load_id"] = load_id
        if docs:
            coll.insert_many(docs, ordered=False)
        print(f"Inserted {len(docs)} {coll.name} for {label} (load {load_id}, inactive)")

    # 3. Swap old and new in one transaction
    def swap(session):
        for coll in docs_by_collection:
            coll.update_many({**scope_filter, "is_active": True}, {"$set": {"is_active": False}}, session=session)
            coll.update_many({**scope_filter, "load_id": load_id}, {"$set": {"is_active": True}}, session=session)
        if in_swap_transaction:
            in_swap_transaction(session)

    with client.start_session() as session:
        session.with_transaction(
            swap,
            read_concern=ReadConcern("snapshot"),
            write_concern=WriteConcern("majority"),
            read_preference=ReadPreference.PRIMARY,
        )
    print(f"Activated load {load_id} for {label}")

    # 4. Remove the previous load. The new load is already live, so a failure here only leaves
    # inactive documents behind, which the API ignores and the next load clears (step 1).
    for coll in docs_by_collection:
        try:
            old = coll.delete_many({**scope_filter, "is_active": False}).deleted_count
            print(f"Deleted {old} {coll.name} from the previous load of {label}")
        except pymongo.errors.PyMongoError as e:
            print(f"Could not delete the previous load's {coll.name} for {label}, the next load will: {e}")


def load_agency_transit_data(agency: str, docs_by_collection_name: dict, load_id: str, in_swap_transaction=None, ensure_indexes=None):
    """
    Swaps in a new load of one agency's transit data. See _load_and_swap.
    docs_by_collection_name maps a collection name (stops, routes, ...) to its new documents.
    """
    stops = docs_by_collection_name.get(STOPS_COLLECTION_NAME) or []
    routes = docs_by_collection_name.get(ROUTES_COLLECTION_NAME) or []
    if not stops or not routes:
        raise ValueError(f"Refusing to load agency {agency}: {len(stops)} stops and {len(routes)} routes. The current data is left in place.")

    client = get_mongo_client()
    db = client[MONGO_DATABASE_NAME]
    _ensure_transit_indexes(db)
    if ensure_indexes:
        ensure_indexes(db)
    _load_and_swap(
        client,
        {db[name]: docs for name, docs in docs_by_collection_name.items()},
        scope_field="agency",
        scope_value=agency,
        load_id=load_id,
        in_swap_transaction=in_swap_transaction,
    )


def load_region_places(region: str, places: list, load_id: str):
    """Swaps in a new load of one region's places. See _load_and_swap."""
    if not places:
        raise ValueError(f"Refusing to load region {region}: no places. The current data is left in place.")

    client = get_mongo_client()
    db = client[MONGO_DATABASE_NAME]
    _ensure_places_indexes(db)
    _load_and_swap(
        client,
        {db[PLACES_COLLECTION_NAME]: places},
        scope_field="region",
        scope_value=region,
        load_id=load_id,
    )
