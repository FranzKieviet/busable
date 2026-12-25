"""
Status of each agency load, in the load_runs collection. The API creates the run, the loader updates it.

    { _id: load_id, agency, status: queued | running | succeeded | failed,
      in_progress: true while queued or running (field removed after),
      requested_at, started_at, finished_at, lease_expires_at,
      counts: {stops, routes, ...}, warnings: [str], error: str | null }

Only one run per agency can be in progress: a unique index on agency covers only documents with
in_progress = true, so the API's insert of a second run fails and it returns 409.

A run that crashes (e.g. Lambda kills it at 15 minutes) never marks itself failed, so every
in-progress run carries a lease. The loader renews it as it works; once it has lapsed, the API marks
the run failed and the agency can be loaded again. The loader checks it still owns the run inside
the transaction that swaps the new data live, so a run the API gave up on can never go live.
"""
from datetime import datetime, timedelta, timezone

from pymongo import ReturnDocument

LOAD_RUNS_COLLECTION_NAME = "load_runs"

# Must outlast the longest gap between renewals. Lambda stops a run at 15 minutes, so a lapsed lease
# means the run is gone. The API uses the same lengths (Business/Services/LoadRunsService.cs).
RUNNING_LEASE = timedelta(minutes=20)

STATUS_QUEUED = "queued"
STATUS_RUNNING = "running"
STATUS_SUCCEEDED = "succeeded"
STATUS_FAILED = "failed"


class RunNotActiveError(Exception):
    """The run is no longer this loader's: it finished, or the API marked it failed after its lease lapsed."""


def _now():
    # Mongo stores milliseconds, so drop the rest to keep values comparable after a round trip
    now = datetime.now(timezone.utc)
    return now.replace(microsecond=now.microsecond // 1000 * 1000)


def _in_progress(load_id, status):
    return {"_id": load_id, "status": status, "in_progress": True}


def ensure_indexes(db):
    runs = db[LOAD_RUNS_COLLECTION_NAME]
    runs.create_index(
        [("agency", 1)],
        name="one_in_progress_load_per_agency",
        unique=True,
        partialFilterExpression={"in_progress": True},
    )
    runs.create_index([("agency", 1), ("requested_at", -1)], name="agency_requested_at")


def start_run(db, load_id: str, agency: str) -> dict:
    """Moves a queued run to running. Raises RunNotActiveError if it is not queued (already handled, or given up on)."""
    now = _now()
    run = db[LOAD_RUNS_COLLECTION_NAME].find_one_and_update(
        {**_in_progress(load_id, STATUS_QUEUED), "agency": agency},
        {"$set": {"status": STATUS_RUNNING, "started_at": now, "lease_expires_at": now + RUNNING_LEASE}},
        return_document=ReturnDocument.AFTER,
    )
    if run is None:
        existing = db[LOAD_RUNS_COLLECTION_NAME].find_one({"_id": load_id}, {"status": 1, "agency": 1})
        raise RunNotActiveError(f"Load {load_id} for {agency} is not queued (found: {existing})")
    return run


def renew_lease(db, load_id: str):
    result = db[LOAD_RUNS_COLLECTION_NAME].update_one(
        _in_progress(load_id, STATUS_RUNNING),
        {"$set": {"lease_expires_at": _now() + RUNNING_LEASE}},
    )
    if result.matched_count == 0:
        raise RunNotActiveError(f"Load {load_id} is no longer running")


def complete_run_in_transaction(db, load_id: str, counts: dict, warnings: list, session):
    """Marks the run succeeded as part of the swap transaction. Raises (aborting the swap) if the run is not still running."""
    result = db[LOAD_RUNS_COLLECTION_NAME].update_one(
        _in_progress(load_id, STATUS_RUNNING),
        {
            "$set": {"status": STATUS_SUCCEEDED, "finished_at": _now(), "counts": counts, "warnings": warnings, "error": None},
            "$unset": {"in_progress": "", "lease_expires_at": ""},
        },
        session=session,
    )
    if result.matched_count == 0:
        raise RunNotActiveError(f"Load {load_id} is no longer running, so its data was not swapped in")


def fail_run(db, load_id: str, error: str, warnings: list = None):
    """Marks an in-progress run failed. Does nothing if it already finished."""
    update = {
        "$set": {"status": STATUS_FAILED, "finished_at": _now(), "error": error[:2000]},
        "$unset": {"in_progress": "", "lease_expires_at": ""},
    }
    if warnings:
        update["$set"]["warnings"] = warnings
    db[LOAD_RUNS_COLLECTION_NAME].update_one({"_id": load_id, "in_progress": True}, update)
