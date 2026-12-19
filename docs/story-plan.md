# World Tour story mode: plan

Status: built in 0.2.0 (see the README for how it plays). Decisions (2026-12-19): light & funny tone; fans + money + crew economy;
story choices may add/remove gig events (only when the tour's gig-events option allows them); free retries.

## Hard rules (unchanged)
- Everything lives in World Tour's own save. The game's XP, currencies, cosmetics, achievements and online
  services are never touched; no rewards are granted in the game.
- Gig events obey the per-tour `GigEventMode`. With events Off, story choices only change fans, money and story.

## Arc
Six chapters = the tour's six regions:

1. **Hometown**: garage band, first paid show, meet the manager.
2. **National**: first van, first rival encounter.
3. **Neighbours**: first border crossing, first festival offer.
4. **Continental**: buzz builds, record-label interest.
5. **Overseas**: big venues, the rival gets dirty.
6. **World Headliner**: stadium finale.

Each chapter has:
- an intro card when it begins;
- one mid-chapter decision (a bigger fork than a normal event card);
- a **headline show** at the last stop, with a longer setlist and an encore picked by the player.

## Systems
- **Fans** (per region and in total)
  - Earned per song from stars, a full-combo bonus and first clears.
  - Lost a little on bad shows, but never below zero for the region.
  - Fans gate venue size: a stop's venue tier is the minimum of its planned tier and what the region's fans allow.
- **Money**
  - Earned from the gig fee (venue tier × fans) plus merch (fans).
  - Spent on crew, travel, rehearsals and event-card choices. It can't go below zero: if you can't afford a choice, that choice is disabled.
- **Crew**: hire once each, plus an upkeep cut of gig fees.

  | Crew | Effect |
  |---|---|
  | Sound tech | Halves the chance of Equipment Malfunction and Hard to See |
  | Guitar tech | Halves the chance of chart modifiers |
  | Manager+ | Better booking offers and fees |
  | Lighting designer | Flavour; unlocks "Light show" cards (links to Venue Builder later) |
- **Travel**: van → bus → plane. Each upgrade lowers the chance of travel event cards and unlocks overseas legs without a "stranded" card.
- **Rehearsal**: pay money before a stop to mark one setlist song as rehearsed. Story effect only: a better review and a fan bonus if you get 4+ stars on it.
- **Booking offers**: some stops offer two gigs.
  - Safe: a smaller venue, few events.
  - Risky: a festival slot, more events, higher fees and more fans.
- **Rival band**
  - Generated name, nemesis lines on cards.
  - Two "battle" gigs per tour: beat the rival's score target, which scales with stop difficulty. Winning swings fans between the bands.
- **Reviews**
  - After each show, a press blurb from templates keyed on accuracy, stars, full combo and fail. Includes a fake outlet name and a star rating.
  - Kept for the end poster.

## Event cards
- **Timing**: 0–1 per stop, before the show. More appear in later chapters; fewer with better travel and crew.
- **Shape**: text plus 2–3 choices. Each choice has a cost or requirement and effects: money ±, fans ±, add/remove a gig event at the next show, an extra song (busking or encore), or a rival or story flag.
- **Example**: "The van dies outside Lyon."
  - Pay 400 for repairs.
  - Busk in the square: an extra song at the next stop, +fans.
  - Call the rival band for a lift: −pride, a rival flag, and they'll mention it.

## Failure
- Retry freely, as now.
- A show under the star target costs some regional fans and gets a harsh review. The stop stays uncleared until it's beaten.

## Ending
- Finale headline show, then a **tour poster** screen:
  - cities and map route;
  - total fans and money;
  - best performance per region;
  - press quotes;
  - rival result.
- Saved to tour history.
- Optional achievements are stored in World Tour's own save only.

## Content (moddable)
- `story.json` is embedded, and a user override file is loaded from `BepInEx\config\BackstagePass.WorldTour\story\*.json`. It holds:
  - chapter cards;
  - event cards;
  - review templates;
  - rival names and lines;
  - manager tips.
- Placeholders: `{band}`, `{city}`, `{country}`, `{rival}`, `{song}`, `{money}`, `{fans}`.
- Conditions:
  - chapter range;
  - crew, travel or flag requirements;
  - only if gig events are on, needed for event-changing choices.
- A seeded RNG per stop, so a tour's story is reproducible, as setlists already are.
- Starter set: about 40 event cards, 12 chapter cards, about 60 review lines, and 10 rival encounters.

## Save changes (TourState v2, migrated from v1)
- `Fans` (per region), `Money`
- `Crew`, `Travel`
- `Flags`
- `Reviews`
- `RivalName`, `RivalScore`
- `PendingEffects` (events added or removed for the next show)
- `Rehearsed`
- Chosen booking offers

## Build order
1. Economy core: fans, money, rewards after a show, venue gating.
2. Card engine, the JSON format, and about 15 cards.
3. Crew, travel and rehearsal shop, plus event-chance modifiers.
4. Rival band and battle gigs.
5. Reviews and the tour poster.
6. The full starter content pass and tests (deterministic per seed, migration, money never negative, events never applied when the mode forbids them).
