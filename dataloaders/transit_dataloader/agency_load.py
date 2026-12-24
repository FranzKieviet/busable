"""
Loads one agency's GTFS feed, as started by POST /admin/loads.

The API records a queued run in load_runs and invokes the dataloader Lambda asynchronously with
{"action": "load_agency", "agency": ..., "load_id": ...}. This module then:

1. moves the run to running (or stops, if it is no longer queued),
2. downloads the agency's feed from the URL in agencies.json and checks the files it needs are there,
3. builds the new documents, and
4. swaps them live, marking the run succeeded in the same transaction.

Any failure marks the run failed with the error and re-raises, and the live data is left as it was.
"""
import time
import traceback

from lib import load_runs
from lib.agencies import get_agency, download_url, redact
from lib.mongodb import get_database, describe_target, load_agency_transit_data
from transit_dataloader.dataloader import build_agency_documents
from transit_dataloader.gtfs_feed import REQUIRED_FILES, download_feed


def run_agency_load(agency_id: str, load_id: str) -> dict:
    db = get_database()
    print(f"Load {load_id}: agency {agency_id}, writing to {describe_target()}")
    try:
        load_runs.start_run(db, load_id, agency_id)
    except load_runs.RunNotActiveError as e:
        # Not ours to run (a repeated event, or the API already gave up on it). Nothing to record.
        print(f"Skipping: {e}")
        return {"load_id": load_id, "agency": agency_id, "status": "skipped"}

    warnings = []
    started = time.monotonic()
    try:
        agency = get_agency(agency_id)
        url = download_url(agency)
        with download_feed(url, redact(url)) as feed:
            feed.require(REQUIRED_FILES)
            load_runs.renew_lease(db, load_id)
            docs = build_agency_documents(agency_id, feed, warnings)
        for warning in warnings:
            print(f"Warning: {warning}")

        load_runs.renew_lease(db, load_id)
        counts = {name: len(collection_docs) for name, collection_docs in docs.items()}
        load_agency_transit_data(
            agency=agency_id,
            docs_by_collection_name=docs,
            load_id=load_id,
            ensure_indexes=load_runs.ensure_indexes,
            in_swap_transaction=lambda session: load_runs.complete_run_in_transaction(db, load_id, counts, warnings, session),
        )
    except BaseException as e:
        print(f"Load {load_id} for {agency_id} failed:\n{traceback.format_exc()}")
        try:
            load_runs.fail_run(db, load_id, f"{type(e).__name__}: {e}", warnings)
        except Exception as record_error:
            print(f"Could not record load {load_id} as failed (its lease will lapse instead): {record_error}")
        raise

    seconds = round(time.monotonic() - started, 1)
    print(f"Load {load_id} for {agency_id} succeeded in {seconds}s: {counts}")
    return {"load_id": load_id, "agency": agency_id, "status": load_runs.STATUS_SUCCEEDED, "counts": counts, "seconds": seconds}
