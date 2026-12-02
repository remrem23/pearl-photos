"""T08: search on a large catalog, today's LIKE against an FTS5 trigram index, on a COPY of the catalog.

Usage: python -I search-benchmark.py <library.sqlite> <report.md>

The catalog itself is never written: it is copied (SQLite backup API) next to the report and the index is built in the
copy. Each query runs 5 times; the median is reported. LIKE is the query the grid runs (six columns, '%text%', NOCASE).
FTS5 uses the trigram tokenizer with case folding, which also folds Cyrillic; it needs at least 3 characters.
"""
import os
import sqlite3
import statistics
import sys
import time

TERMS = ["IMG_01", "IMG", "дача", "Дача", "Отпуск", "Canon", "iPhone 15", "2019", "nothing-is-called-this"]
LIKE_SQL = """
SELECT {what} FROM assets a LEFT JOIN asset_metadata am ON am.asset_id = a.id
WHERE a.is_deleted = 0 AND (
    a.original_filename LIKE ?1 COLLATE NOCASE OR a.library_filename LIKE ?1 COLLATE NOCASE
    OR am.camera_make LIKE ?1 COLLATE NOCASE OR am.camera_model LIKE ?1 COLLATE NOCASE
    OR am.lens_model LIKE ?1 COLLATE NOCASE OR am.format LIKE ?1 COLLATE NOCASE)
{tail}"""


def timed(connection, sql, parameters, runs=5):
    times = []
    result = None
    for _ in range(runs):
        start = time.perf_counter()
        result = connection.execute(sql, parameters).fetchall()
        times.append((time.perf_counter() - start) * 1000)
    return statistics.median(times), result


def main():
    catalog, report = sys.argv[1], sys.argv[2]
    copy = os.path.join(os.path.dirname(os.path.abspath(report)), "search-benchmark-copy.sqlite")
    if os.path.exists(copy):
        os.remove(copy)
    source = sqlite3.connect(f"file:{catalog}?mode=ro", uri=True)
    target = sqlite3.connect(copy)
    source.backup(target)
    source.close()
    connection = target
    assets = connection.execute("SELECT COUNT(*) FROM assets WHERE is_deleted = 0").fetchone()[0]
    lines = [f"# Search on {assets:,} items: LIKE (today) and FTS5 trigram", "",
             f"SQLite {sqlite3.sqlite_version}; median of 5 runs; a copy of the catalog.", ""]

    start = time.perf_counter()
    connection.execute("CREATE VIRTUAL TABLE search_fts USING fts5(asset_id UNINDEXED, text, tokenize='trigram case_sensitive 0')")
    connection.execute("""
        INSERT INTO search_fts (asset_id, text)
        SELECT a.id, coalesce(a.original_filename, '') || ' ' || coalesce(a.library_filename, '') || ' ' ||
               coalesce(am.camera_make, '') || ' ' || coalesce(am.camera_model, '') || ' ' || coalesce(am.lens_model, '') || ' ' ||
               coalesce(am.format, '')
        FROM assets a LEFT JOIN asset_metadata am ON am.asset_id = a.id WHERE a.is_deleted = 0""")
    connection.commit()
    build_ms = (time.perf_counter() - start) * 1000
    size_before = os.path.getsize(copy)
    connection.execute("VACUUM")
    lines += [f"FTS5 index built in {build_ms:,.0f} ms; catalog copy with the index {os.path.getsize(copy) / 1048576:,.0f} MB.", ""]

    lines += ["| Search | LIKE: count (ms) | LIKE: first page of 200 by date (ms) | LIKE found | FTS5: count (ms) | FTS5: first page (ms) | FTS5 found |",
              "|---|---|---|---|---|---|---|"]
    for term in TERMS:
        like_count_ms, like_count = timed(connection, LIKE_SQL.format(what="COUNT(*)", tail=""), (f"%{term}%",))
        like_page_ms, _ = timed(connection, LIKE_SQL.format(what="a.id", tail="ORDER BY a.taken_at_utc DESC LIMIT 200"), (f"%{term}%",))
        phrase = '"' + term.replace('"', '""') + '"'
        if len(term) >= 3:
            fts_count_ms, fts_count = timed(connection, "SELECT COUNT(*) FROM search_fts WHERE search_fts MATCH ?1", (phrase,))
            fts_page_ms, _ = timed(connection, """
                SELECT a.id FROM search_fts f JOIN assets a ON a.id = f.asset_id
                WHERE search_fts MATCH ?1 ORDER BY a.taken_at_utc DESC LIMIT 200""", (phrase,))
            fts = f"{fts_count_ms:,.1f} | {fts_page_ms:,.1f} | {fts_count[0][0]:,}"
        else:
            fts = "- | - | (under 3 characters)"
        lines.append(f"| '{term}' | {like_count_ms:,.1f} | {like_page_ms:,.1f} | {like_count[0][0]:,} | {fts} |")

    connection.close()
    os.remove(copy)
    with open(report, "w", encoding="utf-8") as stream:
        stream.write("\n".join(lines) + "\n")
    print("\n".join(lines))


if __name__ == "__main__":
    main()
