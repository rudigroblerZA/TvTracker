#!/usr/bin/env python3
"""Fills a running copy of the app with one member, Tess Harper, who watches well-known shows from TVmaze, and a few
others who rate them, for pictures of real shows (README.md). Safe to run again.

    scripts/store-screenshots/fill-real.py
"""
import datetime, json, os, pathlib, subprocess, time, urllib.error, urllib.parse, urllib.request
from concurrent.futures import ThreadPoolExecutor

ROOT = pathlib.Path(__file__).resolve().parents[2]
GATEWAY = os.environ.get("GATEWAY_URL", "http://localhost:5110")
KEYCLOAK = os.environ.get("KEYCLOAK_URL", "http://localhost:8080")
PASSWORD = "load-test"
WATCHING, PLANNED, COMPLETED, PAUSED = 0, 1, 2, 3

# The show, how it stands with her, how many aired episodes she has left, her stars, and the days since her last one.
SHOWS = [
    ("Severance", WATCHING, 2, 5, 2), ("Slow Horses", WATCHING, 3, 5, 4), ("Only Murders in the Building", WATCHING, 4, 4, 6),
    ("The Gilded Age", WATCHING, 5, 4, 9), ("Yellowjackets", WATCHING, 6, 4, 12), ("Silo", WATCHING, 4, 4, 15),
    ("House of the Dragon", WATCHING, 5, 4, 20), ("Abbott Elementary", WATCHING, 7, 5, 24),
    ("The Bear", COMPLETED, 0, 5, 30), ("Succession", COMPLETED, 0, 5, 60), ("Fleabag", COMPLETED, 0, 5, 90),
    ("Chernobyl", COMPLETED, 0, 5, 110), ("Ted Lasso", COMPLETED, 0, 4, 130), ("Dark", COMPLETED, 0, 5, 170),
    ("Breaking Bad", COMPLETED, 0, 5, 200), ("The Queen's Gambit", COMPLETED, 0, 4, 290), ("Broadchurch", COMPLETED, 0, 4, 310),
    ("Stranger Things", PAUSED, 9, 4, 150), ("The Last of Us", PLANNED, 0, 0, 0), ("Andor", PLANNED, 0, 0, 0),
    ("Shōgun", PLANNED, 0, 0, 0), ("The White Lotus", PLANNED, 0, 0, 0),
]
# Not followed: something for her picks to choose from.
OTHERS = ["Better Call Saul", "Foundation", "Hacks", "Poker Face", "The Diplomat", "Black Mirror", "The Crown", "Mindhunter",
          "Station Eleven", "For All Mankind", "Happy Valley", "Line of Duty", "Fargo", "True Detective", "The Expanse", "Killing Eve"]


def call(method, url, token=None, body=None):
    request = urllib.request.Request(url, method=method, data=None if body is None else json.dumps(body).encode())
    request.add_header("Content-Type", "application/json")
    if token:
        request.add_header("Authorization", f"Bearer {token}")
    for wait in (5, 20, 40, 0):
        try:
            with urllib.request.urlopen(request, timeout=90) as response:
                text = response.read()
            break
        except urllib.error.HTTPError as refused:
            # Searches are limited by the minute.
            if refused.code != 429 or not wait:
                raise RuntimeError(f"{method} {url}: {refused.code} {refused.read()[:300]}") from None
            time.sleep(wait)
    return json.loads(text) if text else None


def sign_in(user, password=PASSWORD):
    form = urllib.parse.urlencode({"grant_type": "password", "client_id": "tvtracker-loadgen", "username": user, "password": password})
    with urllib.request.urlopen(f"{KEYCLOAK}/realms/tvtracker/protocol/openid-connect/token", form.encode()) as response:
        return json.load(response)["access_token"]


def find(title):
    found = call("GET", f"{GATEWAY}/catalog/api/v1/shows?" + urllib.parse.urlencode({"search": title}))["items"]
    return next((show["id"] for show in found if show["title"].casefold() == title.casefold()), None)


def aired(show):
    """The show's regular episodes that have aired, in order."""
    now = datetime.datetime.now(datetime.timezone.utc)
    seasons = call("GET", f"{GATEWAY}/catalog/api/v1/shows/{show}")["seasons"]
    episodes = []
    for number in sorted(s["number"] for s in seasons if s["number"] > 0):
        for e in call("GET", f"{GATEWAY}/catalog/api/v1/shows/{show}/seasons/{number}")["episodes"]:
            at = e.get("airsAtUtc")
            if at and datetime.datetime.fromisoformat(at.replace("Z", "+00:00")) < now:
                episodes.append((e["id"], datetime.datetime.fromisoformat(at.replace("Z", "+00:00"))))
    return episodes


subprocess.run(["dotnet", "run", "--project", ROOT / "src/Tools/TvTracker.LoadGen", "--", "setup", "--users", "9", "--prefix", "shot-",
                "--url", GATEWAY, "--keycloak", KEYCLOAK], check=True, stdout=subprocess.DEVNULL)
tess = sign_in("shot-0001")
me = call("GET", f"{GATEWAY}/identity/api/v1/profile", tess)["userId"]
call("PUT", f"{GATEWAY}/identity/api/v1/profile", tess, {"displayName": "Tess Harper", "avatarUrl": None, "timeZone": "Europe/London", "region": "GB", "language": "en"})
call("PUT", f"{GATEWAY}/identity/api/v1/admin/plans/users/{me}", sign_in("admin", "admin"), {"plan": "plus"})

titles = [s[0] for s in SHOWS] + OTHERS
with ThreadPoolExecutor(4) as pool:
    ids = dict(zip(titles, pool.map(find, titles)))
    # A show new to the catalog is fetched behind the search, at the pace TVmaze allows.
    for _ in range(4):
        late = [t for t in titles if not ids[t]]
        if not late:
            break
        time.sleep(20)
        ids.update(zip(late, pool.map(find, late)))
missing = [t for t in titles if not ids[t]]
print("Not found:", ", ".join(missing) or "none")

now = datetime.datetime.now(datetime.timezone.utc)
for title, status, left, stars, ago in SHOWS:
    show = ids[title]
    if not show:
        continue
    call("POST", f"{GATEWAY}/tracking/api/v1/follows/{show}", tess)
    if status != PLANNED:
        episodes = aired(show)
        seen = episodes[:max(1, len(episodes) - left)]
        # An episode every other evening, back from the last one, though never before it aired.
        watches = [{"episodeId": e, "watchedAtUtc": max(at + datetime.timedelta(hours=2), now - datetime.timedelta(days=ago + 2 * back)).isoformat()}
                   for back, (e, at) in enumerate(reversed(seen))]
        for i in range(0, len(watches), 200):
            call("POST", f"{GATEWAY}/tracking/api/v1/watched/import", tess, {"watches": [w for w in watches[i:i + 200] if w["watchedAtUtc"] < now.isoformat()]})
        call("PUT", f"{GATEWAY}/ratings/api/v1/shows/{show}/rating", tess, {"stars": stars})
        print(f"{title}: {len(seen)} of {len(episodes)}")
    call("PUT", f"{GATEWAY}/tracking/api/v1/follows/{show}/status", tess, {"status": status})

for n in range(2, 10):
    other = sign_in(f"shot-{n:04}")
    call("GET", f"{GATEWAY}/identity/api/v1/profile", other)
    for i, title in enumerate(titles):
        if ids[title] and (i + n) % 3:
            call("PUT", f"{GATEWAY}/ratings/api/v1/shows/{ids[title]}/rating", other, {"stars": 4 + (i * n) % 2})

# Little-known picks are turned down, as she could in the app, until the first page of them is shows people know.
known = {ids[t] for t in titles}
for _ in range(12):
    time.sleep(4)
    picks = [p["showId"] for p in call("GET", f"{GATEWAY}/analytics/api/v1/for-you", tess)][:12]
    unknown = [p for p in picks if p not in known]
    if picks and not unknown:
        break
    for show in unknown:
        call("POST", f"{GATEWAY}/analytics/api/v1/dismissals/{show}", tess)
print("Filled. Give the insights a minute or two, then take the pictures.")
