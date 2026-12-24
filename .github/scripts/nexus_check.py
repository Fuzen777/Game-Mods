"""Adds a release's changelog on Nexus Mods if it isn't there yet, then checks the upload.

Run by .github/workflows/nexus-upload.yml after the zip is uploaded. It checks that Nexus has stored the
new mod version and every changelog line, that no line is stored twice, and that the public changelog page
(the mod's Logs tab) shows them. The changelog is posted only when none of its lines are stored for that
version, so a re-run never adds it twice. Results go to the job summary; the job fails when something is
missing, so GitHub reports it.

Environment: NEXUS_API_KEY, MOD_ID, GAME, VERSION, NOTES_FILE, ADD_CHANGELOG (true/false).
Optional: STORE_WAIT (s, default 300), PAGE_WAIT (s, default 1200).
"""
import html
import json
import os
import re
import sys
import time
import urllib.error
import urllib.request

API = "https://api.nexusmods.com/v3"
KEY = os.environ["NEXUS_API_KEY"]
MOD_ID = os.environ["MOD_ID"]
GAME = os.environ["GAME"]
VERSION = os.environ["VERSION"]
ADD_CHANGELOG = os.environ.get("ADD_CHANGELOG", "true") == "true"
STORE_WAIT = int(os.environ.get("STORE_WAIT", "300"))
PAGE_WAIT = int(os.environ.get("PAGE_WAIT", "1200"))
SUMMARY = os.environ.get("GITHUB_STEP_SUMMARY")


def norm(text):
    return re.sub(r"\s+", " ", text).strip()


with open(os.environ["NOTES_FILE"], encoding="utf-8") as f:
    LINES = [norm(line) for line in f.read().splitlines() if norm(line)]


def api(path, body=None):
    request = urllib.request.Request(
        API + path,
        data=None if body is None else json.dumps(body).encode(),
        method="GET" if body is None else "POST",
        headers={"apikey": KEY, "Content-Type": "application/json", "User-Agent": "Game-Mods-nexus-upload"},
    )
    with urllib.request.urlopen(request, timeout=60) as response:
        return json.load(response)


def stored_lines():
    data = api(f"/mods/{MOD_ID}/changelogs?page_size=100")["data"]
    return [norm(entry) for item in data if item.get("version") == VERSION for entry in item.get("entries") or []]


def mod_info():
    return api(f"/mods/{MOD_ID}")["data"]


def page_status(game_scoped_id):
    """(fetched, shown, detail) for the public Logs tab."""
    url = f"https://www.nexusmods.com/{GAME}/mods/{game_scoped_id}?tab=logs"
    request = urllib.request.Request(url, headers={
        "User-Agent": "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36",
        "Accept": "text/html", "Cache-Control": "no-cache"})
    try:
        with urllib.request.urlopen(request, timeout=60) as response:
            page = response.read().decode("utf-8", "replace")
    except urllib.error.HTTPError as e:
        return False, False, f"page not readable from GitHub (HTTP {e.code})"
    except Exception as e:  # network trouble: not a verdict on Nexus
        return False, False, f"page not readable from GitHub ({e.__class__.__name__})"
    text = norm(html.unescape(re.sub(r"<[^>]+>", " ", page)))
    missing = [line for line in LINES if line not in text]
    if VERSION not in text or missing:
        return True, False, f"{len(LINES) - len(missing)} of {len(LINES)} lines shown"
    return True, True, f"all {len(LINES)} lines shown"


results = []   # (check, ok: True/False/None, detail)
failed = False

# 1. Changelog: post it only when Nexus has none of its lines for this version.
stored = stored_lines()
have = [line for line in LINES if line in stored]
if not LINES:
    changelog_action = "release has no notes, nothing to add"
elif have and len(have) == len(LINES):
    changelog_action = "already stored, not posted again"
elif have:
    changelog_action = f"{len(have)} of {len(LINES)} lines already stored (edited by hand?), not posted again"
elif not ADD_CHANGELOG:
    changelog_action = "not stored, and adding it was turned off for this run"
else:
    api(f"/mods/{MOD_ID}/changelogs", {"version": VERSION, "changelog": "\n".join(LINES)})
    changelog_action = "posted"
print(f"Changelog: {changelog_action}")

# 2. Stored: mod version and every changelog line (writes can take a moment to read back).
deadline = time.time() + STORE_WAIT
while True:
    info = mod_info()
    stored = stored_lines()
    version_ok = info.get("version") == VERSION
    lines_ok = all(line in stored for line in LINES)
    if (version_ok and lines_ok) or time.time() >= deadline:
        break
    time.sleep(15)

results.append(("Mod version on Nexus", version_ok, f"{info.get('version')} (expected {VERSION})"))
missing_stored = [line for line in LINES if line not in stored]
results.append(("Changelog stored", not missing_stored,
                f"{changelog_action}; {len(LINES) - len(missing_stored)} of {len(LINES)} lines stored"))
duplicates = sorted({line for line in stored if stored.count(line) > 1})
results.append(("No duplicate lines", True if not duplicates else None,
                "none" if not duplicates else f"{len(duplicates)} line(s) stored more than once"))
failed |= not version_ok or bool(missing_stored)

# 3. Public page: the Logs tab shows the version and its lines (it can lag behind the API).
game_scoped_id = info.get("game_scoped_id")
page_url = f"https://www.nexusmods.com/{GAME}/mods/{game_scoped_id}?tab=logs"
if not LINES:
    results.append(("Public changelog page", None, "nothing to look for"))
else:
    started = time.time()
    while True:
        fetched, shown, detail = page_status(game_scoped_id)
        if not fetched or shown or missing_stored or time.time() - started >= PAGE_WAIT:
            break
        time.sleep(60)
    waited = int(time.time() - started)
    if not fetched:
        results.append(("Public changelog page", None, f"{detail}; check it by hand"))
    elif shown:
        results.append(("Public changelog page", True, f"{detail} after {waited // 60} min"))
    else:
        why = ("although Nexus has it stored: don't add it by hand"
               if not missing_stored else "the changelog isn't fully stored either, see above")
        results.append(("Public changelog page", False, f"{detail} after {waited // 60} min; {why}"))
        failed = True

# Report.
mark = {True: "✅", False: "❌", None: "⚠️"}
summary = [f"### Nexus check: {GAME} mod {game_scoped_id}, version {VERSION}", "",
           "| Check | Result | Detail |", "| --- | --- | --- |"]
for name, ok, detail in results:
    summary.append(f"| {name} | {mark[ok]} | {detail} |")
    level = {False: "error", None: "warning"}.get(ok)
    if level:
        print(f"::{level} title={name}::{detail}")
    print(f"{mark[ok]} {name}: {detail}")
summary += ["", f"[Changelog page]({page_url})"]
if duplicates:
    summary += ["", "Lines stored more than once:", ""] + [f"- {line}" for line in duplicates]
if SUMMARY:
    with open(SUMMARY, "a", encoding="utf-8") as f:
        f.write("\n".join(summary) + "\n")
sys.exit(1 if failed else 0)
