# Backstage Pass World Tour

A fan-made BepInEx 6 (IL2CPP) plugin that adds a world-tour career mode to a Unity rhythm game (Steam app 4452700), played with your custom songs from the [Backstage Pass](https://github.com/Codewow/backstage-pass) song loader.

Unofficial and not affiliated with or endorsed by the game's developers or publisher.

## What it does

- **Pick your home country on a world map.** The tour starts with a hometown show and then expands outward region by region. The cities are real (Natural Earth data) and are routed nearest-neighbour.
- **Choose your band's characters per instrument** (guitar, bass, drums, vocals, gamepad).
  - Only characters you already own or have unlocked in the game are offered, using the game's own check.
  - During tour songs each local player appears as the character for the instrument they play.
  - Your profile is never changed.
- **Each stop books a setlist of 2–5 songs from your custom-song library.**
  - Songs are fitted to the stop's difficulty (which ramps up over the tour) and to your band's line-up, with a small bias towards genres the region likes.
  - No song repeats while the library lasts.
- **Clear a stop to open the next one.** You need at least 3 stars (configurable) on every song. Clearing the last city of a region opens the next region. A tour poster and a history of past tours are included.
- **Story mode:** fans, money, a crew, a rival band, event cards and press reviews (see below).
- **Gig events:**
  - The game's own note modifiers, as used by its tour bosses: Strum Only, Tap Only, Double Notes, lane swaps, Reflection, Shift Up/Down, Wicked Mode.
  - Events this mod adds: **Equipment Malfunction** (the highway cuts out for a few seconds), **Fog on the Highway** and **Hard to See**.
  - See `docs/research.md` for which events are native and which are reimplemented.

## Story mode

Each region of the tour is a chapter of the band's story (Hometown, National, Neighbours, Continental, Overseas, World Headliner). The tone is light and silly; all story text is original.

- **Fans and money.**
  - Songs earn fans in the stop's region from stars, a full-combo bonus and clearing the song. Replays only pay for improvements; a song under the star target costs a few fans (never below zero). Retries are free.
  - A stop's first clear pays a gig fee (venue size, fans) plus merch; each crew member takes a 5% cut.
  - Fans decide the venue: a stop plays the smaller of its planned size and what your fans allow. The finale is always a stadium.
- **Spending.** Money never goes below zero; anything you can't afford is disabled.
  - **Crew** (once each): sound tech (halves highway mishaps), guitar tech (halves chart modifiers), Manager+ (more booking offers, better fees), lighting designer (light-show cards).
  - **Travel**: van, then tour bus, then plane. Fewer road troubles, and the plane stops you getting stranded on a new continent.
  - **Rehearsal**: pay before a show to rehearse one song; 4+ stars on it earns extra fans and a better review.
- **Before a show.** Some stops offer a safe gig or a risky festival slot. Then 0-1 event cards (2-3 choices: money, fans, a bonus song at the next show, flags the story remembers, or adding/removing a gig event). Each chapter opens with an intro card and has one big decision.
- **Gig events from the story** only appear when the tour's gig-events option allows that kind of event. With events off, story choices only change fans, money and the story.
- **Headline shows** (the last city of each region): one more song, and you pick an encore from your best-played songs.
- **The rival band** has a generated name, turns up on cards, and fights two battle gigs: beat their show rating (stars and accuracy) to swing fans your way. A lost battle can be won back by replaying.
- **Press reviews** after every song, one kept per show. At the end, a **tour poster** (route, fans, money, best show per region, press quotes, rival result) goes into your history, and World Tour's own achievements are recorded.

Rewards and achievements exist only in World Tour's save; nothing in the game's progress, currencies, cosmetics or achievements changes.

### Writing story content

The story text is `src/Data/story.json` (embedded). Extra files with the same format in `BepInEx/config/BackstagePass.WorldTour/story/*.json` are loaded on top: a card with an existing id replaces it, everything else is added. Cards that break the rules (no free way out, unknown gig event, more than 3 choices...) are skipped with a log line.

- Card kinds: `intro`, `decision`, `event`, `rival`, `battle`, `stranded`.
- Conditions (`when`): `chapters` [min, max], `crew`, `notCrew`, `minTravel`, `maxTravel` (`van`, `bus`, `plane`), `flags`, `notFlags`, `minFans`.
- Choice fields: `text`, `result`, `cost`, `when`, `effects` (`money`, `fans`, `rivalFans`, `addEvent`/`removeEvent` = `any`, `chart`, `mishap` or an event key, `nextShow`, `extraSong`, `setFlags`, `clearFlags`). Numbers grow with the chapter.
- Placeholders: `{band}`, `{city}`, `{country}`, `{rival}`, `{song}`, `{money}`, `{fans}` (and `{accuracy}` in reviews).

## Safety

- **Separate progress file:** `BepInEx/config/BackstagePass.WorldTour/worldtour.json` (save format v2; v1 files are migrated, and tours in progress start their story with back pay for cleared stops). The game's tour/career saves, profile, XP, currencies, unlocks and achievements are never touched.
- **While a World Tour song plays** (from launch until you're back in the menus):
  - all HTTP requests are blocked;
  - the game's performance tracking is cancelled and its stat saving is disabled;
  - XP, best scores, quests, replays, achievements and analytics updates are skipped.
  - If any of these safety hooks can't be installed, World Tour won't launch songs.
- **Custom songs only (v1).** The game's built-in songs are not booked, because the mod can't verify every progression path for them without running the game.
- **Results are read-only:** score, stars and accuracy are copied from the game's result data.
- **Offline only:** World Tour won't launch while you're in an online room, or while the game's own tour mode is active.

## Use

- **Opening it:** press **F6** in the menus, or pick **World Tour** in the mod manager's *Backstage* menu.
- **New tour:** click a country, name the band, pick the line-up, then pick characters and press **Start the tour!**
- **Playing a stop:** select it in the list or on the map, then **Book this show**, then **Play** on each song. Your instrument and difficulty are the ones you set in the game.
- **After each song** you land back in World Tour with the result. Esc goes back or closes.

## Settings

The settings are in `BepInEx/config/local.backstagepass.worldtour.cfg`:

| Section | Settings |
|---|---|
| `[General]` | `Hotkey`, `UiScale`, `BlockGameInput`, `ReopenAfterGig` |
| `[Tour]` | `MinStarsPerSong`, `Regions`, `StopsPerRegion` |
| `[Modifiers]` | `Enabled`, `NativeModifiers`, `MalfunctionEverySeconds`, `MalfunctionLengthSeconds`, `FogFadeScale`, `ShowEventBanner` |
| `[Band]` | `ApplyCharacters` |
| `[Safety]` | `SkipAnalyticsForTourSongs` |

## Build

**Requirements:**
- the .NET 8 SDK (the plugin targets net6.0)
- the game with BepInEx installed and launched once
- the Backstage Pass loader built next to this repo (`..\BackstagePass\src\bin\Release\net6.0\BackstagePass.dll`, or pass `-p:LoaderDll=...`)

**Steps:**
1. Copy `local.props.example` to `local.props` and set `GameDir` to the game folder. `local.props` is not committed.
2. Run `dotnet build src -c Release`. The output is `src/bin/Release/net6.0/BackstagePass.WorldTour.dll`. Copy it to `BepInEx/plugins/BackstagePass.WorldTour/` yourself.
3. Run the offline tests with `dotnet run --project tests/WorldTourTests`. They cover:
   - map hit-testing
   - tour determinism
   - setlist rules
   - save round trip and versioning
   - story mode: content validation, determinism per seed, v1 migration, money never negative, gig events never added when the option forbids them

## Layout

| Path | Purpose |
|---|---|
| `src/Model/` | Pure logic, tested offline: world data and point-in-polygon, map rasteriser, tour generator, setlist/modifier picking, unlock rules, save file, story engine, story content, tour poster |
| `src/Game/` | Game integration: launcher, offline guards and result capture, gig effects, band characters, input block, mod-manager registration |
| `src/UI/` | IMGUI overlay (world map, band setup, tour, story cards, crew & travel, tour poster) |
| `src/Data/world.txt` | Baked Natural Earth countries and cities |
| `src/Data/story.json` | Story mode text: chapter and event cards, reviews, outlets, rival names, manager tips |
| `docs/story-plan.md` | The story mode design |
| `tools/bake_world.py` | Rebuilds `world.txt` from Natural Earth GeoJSON |
| `docs/research.md` | How the game's tour, launch, modifier and cosmetic systems work, and how this mod uses them |

## Attribution

Map and city data: **Natural Earth** (https://www.naturalearthdata.com/), 1:110m Admin 0 countries and 1:50m populated places. Public domain. Coordinates are rounded to 0.1 degree.

## License

MIT, see `LICENSE`.
