# App store pictures

Makes the screenshots App Store Connect and Google Play ask for, from the running web app at each device's size. Every
show, poster and person in them is invented (the `mock` catalog and `posters.cjs`), so nobody else's artwork is shown.

The mock catalog's shows would land beside the ones you have, so run this from a second checkout: Aspire names its
data volumes after the folder, which gives the copy databases of its own. Only Keycloak's volume is shared; the invented
members are added to it (`TvTracker.LoadGen cleanup` removes the `load-` ones). Stop your own copy of the app first.

```bash
git worktree add ../tvtracker-shots && cd ../tvtracker-shots
node scripts/store-screenshots/posters.cjs /tmp/posters && python3 -m http.server 8899 --bind 127.0.0.1 --directory /tmp/posters &
Catalog__Provider=mock Catalog__MockPictures=http://localhost:8899 dotnet run --project src/TvTracker.AppHost --launch-profile http
scripts/store-screenshots/fill.sh                     # once, in another terminal
OUT=/tmp/shots node scripts/store-screenshots/shoot.cjs   # or: … iphone-6.9 android-tv graphics
```

`node` needs Playwright and its Chromium. The titles use the Inter font when it is installed.

| Folder | Size | For |
| --- | --- | --- |
| `iphone-6.9` | 1320×2868 | App Store, iPhone (scaled down for the smaller ones) |
| `ipad-13` | 2064×2752 | App Store, iPad: needed because the app runs on it |
| `android-phone` | 1080×1920 | Google Play, phone |
| `android-tablet` | 1440×2560 | Google Play, 7 and 10 inch tablets |
| `android-tv` | 1920×1080 | Google Play, TV |
| `play-feature-graphic.jpg`, `play-tv-banner.jpg` | 1024×500, 1280×720 | Google Play |

The pages, their taglines and the devices are the lists at the top of `shoot.cjs`. Both stores want real screens: keep
the tagline under a fifth of the picture, with no prices, rankings, calls to action or other companies' names. The
script fails when a page shows an error, has a missing picture or is wider than its screen.
