import os
import urllib.parse

from transit_dataloader.agency_load import run_agency_load
from place_dataloader.dataloader import main as place_lambda_handler, PLACE_REGIONS

LOAD_AGENCY_ACTION = "load_agency"


def extract_s3_file_name(event):
    detail = event.get("detail", {})
    bucket = detail.get("bucket", {}).get("name")
    key = detail.get("object", {}).get("key")
    if key is None:
        raise ValueError("Missing S3 object key in event")
    key = urllib.parse.unquote_plus(key)
    file_name = os.path.basename(key)
    return bucket, key, file_name


def lambda_handler(event, context):
    """Route incoming events to the appropriate dataloader.

    - {"action": "load_agency", "agency": ..., "load_id": ...}: an agency load started by POST /admin/loads
      (the API invokes this Lambda asynchronously, see transit_dataloader/agency_load.py).
    - An S3 "Object Created" event for triggers/places/{region}.txt (e.g. `bay-area.txt`, `central.txt`,
      `socal.txt`, case-insensitive): runs the places dataloader for that region.

    Errors are raised, not returned, so Lambda records the invocation as failed.
    """
    if isinstance(event, dict) and event.get("action") == LOAD_AGENCY_ACTION:
        return run_agency_load(agency_id=event["agency"], load_id=event["load_id"])

    _, _, file_name = extract_s3_file_name(event)
    region = os.path.splitext(file_name or "")[0].lower()
    if region in PLACE_REGIONS:
        print(f"Trigger file is {file_name} — running places dataloader for region {region}")
        return place_lambda_handler(region)

    raise ValueError(f"Unrecognized event: trigger file {file_name} is not a places region ({', '.join(PLACE_REGIONS)})")
