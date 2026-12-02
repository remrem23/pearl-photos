"""T87: what the import did and when, read back from a library's catalog after a large-library run.

Usage: python -I import-timeline.py <library.sqlite> <report.md>

The catalog is opened read-only. Times are minutes after the first item entered the catalog (Add folder). Reported:
photo details (and capture dates) for 50 / 90 / 100 % of the library, small thumbnails for the same shares, when
the Live Photo pass finished, the duplicate check (files and GB hashed, first and last), thumbnails marked
"could not be decoded" (and how many were written after an error that was not decoding, so not real damage), and
the background failures Pearl recorded.
"""
import sqlite3
import sys
from datetime import datetime


def when(text):
    # Catalog times are ISO 8601 UTC with up to 7 fractional digits; Python takes 6.
    text = text.replace("Z", "+00:00")
    if "." in text:
        head, tail = text.split(".", 1)
        digits = tail[:len(tail) - len(tail.lstrip("0123456789"))]
        zone = tail[len(digits):]
        text = f"{head}.{digits[:6]}{zone}"
    return datetime.fromisoformat(text)


def shares(times, total, start):
    times = sorted(times)
    cells = []
    for share in (50, 90, 100):
        needed = -(-total * share // 100)
        cells.append(f"{(when(times[needed - 1]) - start).total_seconds() / 60:.1f} min" if needed and len(times) >= needed else "not reached")
    return cells


def main():
    catalog, report = sys.argv[1], sys.argv[2]
    db = sqlite3.connect(f"file:{catalog}?mode=ro", uri=True)
    one = lambda sql: db.execute(sql).fetchone()
    start = when(one("SELECT MIN(imported_at_utc) FROM assets")[0])
    items = one("SELECT COUNT(*) FROM assets")[0]
    lines = [f"# Import timeline: {items:,} items", "", "Minutes after the first item entered the catalog.", "",
             "| What | 50 % | 90 % | 100 % | Done |", "|---|---|---|---|---|"]

    details = [row[0] for row in db.execute(
        "SELECT updated_at_utc FROM jobs WHERE job_type = 'ExtractMetadata' AND status IN ('Completed', 'Failed')")]
    details_total = one("SELECT COUNT(*) FROM jobs WHERE job_type = 'ExtractMetadata'")[0]
    lines.append(f"| Photo details read (capture date, camera, place) | {' | '.join(shares(details, details_total, start))} | {len(details):,} of {details_total:,} |")

    thumbs = [row[0] for row in db.execute(
        "SELECT updated_at_utc FROM thumbnail_status WHERE small_status = 'Completed'")]
    # The movie of a Live Photo has no tile of its own.
    thumbs_total = one("SELECT COUNT(*) FROM thumbnail_status WHERE asset_id NOT IN "
                       "(SELECT motion_asset_id FROM live_photos WHERE status = 'Complete' AND motion_asset_id IS NOT NULL)")[0]
    lines.append(f"| Small thumbnails made | {' | '.join(shares(thumbs, thumbs_total, start))} | {len(thumbs):,} of {thumbs_total:,} |")
    dated = one("SELECT COUNT(*) FROM assets WHERE taken_at_utc IS NOT NULL")[0]
    lines += ["", f"- Items with a capture date now: {dated:,} of {items:,}."]

    live = one("SELECT MAX(created_at_utc) FROM diagnostic_events WHERE event_code = 'LivePhotoPairingCompleted'")[0]
    pairs = one("SELECT COUNT(*) FROM live_photos WHERE status = 'Complete'")[0]
    lines.append(f"- Live Photo pass finished: {(when(live) - start).total_seconds() / 60:.1f} min, {pairs:,} pairs." if live
                 else "- Live Photo pass: not finished.")

    hashed, first, last, size = one(
        "SELECT COUNT(*), MIN(h.created_at_utc), MAX(h.created_at_utc), COALESCE(SUM(a.file_size), 0) "
        "FROM asset_hashes h JOIN assets a ON a.id = h.asset_id")
    lines.append(f"- Duplicate check: {hashed:,} files ({size / 1024 ** 3:.1f} GB) read whole, from {(when(first) - start).total_seconds() / 60:.1f} to {(when(last) - start).total_seconds() / 60:.1f} min."
                 if hashed else "- Duplicate check: no file hashed yet.")

    for variant in ("small", "medium"):
        # A real decode failure is stored with the file's fingerprint; one written after an unexpected error has none.
        failed, false = one(
            f"SELECT COUNT(*), COALESCE(SUM({variant}_fingerprint IS NULL), 0) FROM thumbnail_status "
            f"WHERE {variant}_status = 'Failed' AND {variant}_error = 'DecodeFailed'")
        lines.append(f"- {variant.capitalize()} thumbnails marked \"could not be decoded; it may be damaged\": {failed:,}"
                     f" ({false:,} of them written after an error that was not decoding: not real damage).")

    retries = db.execute(
        "SELECT message, COUNT(*) FROM diagnostic_events WHERE event_code = 'JobRetrying' GROUP BY message ORDER BY 2 DESC LIMIT 10").fetchall()
    lines.append("- Background failures recorded (once per message and session): " + (
        "; ".join(f"{message} (x{count})" for message, count in retries) if retries else "none."))

    with open(report, "w", encoding="utf-8") as stream:
        stream.write("\n".join(lines) + "\n")
    print("\n".join(lines))


if __name__ == "__main__":
    main()
