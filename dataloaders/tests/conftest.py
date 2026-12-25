import sys
import zipfile
from pathlib import Path

import pytest

# Import the dataloader packages (lib, transit_dataloader) the way main.py does
DATALOADERS = Path(__file__).resolve().parents[1]
if str(DATALOADERS) not in sys.path:
    sys.path.insert(0, str(DATALOADERS))


def write_feed(directory: Path, tables: dict) -> Path:
    """Writes {table name: csv text} as a GTFS folder and returns it."""
    directory.mkdir(parents=True, exist_ok=True)
    for name, text in tables.items():
        (directory / f"{name}.txt").write_text(text.strip() + "\n", encoding="utf-8")
    return directory


def zip_feed(path: Path, tables: dict, prefix: str = "") -> Path:
    with zipfile.ZipFile(path, "w") as zf:
        for name, text in tables.items():
            zf.writestr(f"{prefix}{name}.txt", text.strip() + "\n")
    return path


@pytest.fixture
def make_feed(tmp_path):
    def make(tables, name="feed"):
        return write_feed(tmp_path / name, tables)
    return make
