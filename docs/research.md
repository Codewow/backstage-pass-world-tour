# Research notes (from the decompiled game code)

Sources: the IL2CPP dump of the game (C# signatures plus ISIL/asm method bodies) for the assemblies
`RebirthClient.Common`, `RebirthClient.Scenes`, `RebirthClient.Venues`, `RebirthCommon.Package` and
`Assembly-CSharp`. No game data was dumped at runtime. The packaged songs were not read.
H = read in a method body, M = inferred from signatures or context.

## 1. The game's own tour mode (and why World Tour doesn't reuse it)

- `RebirthClient.Common.Campaign.Tour : ITour` is a roguelike run, not a career. It holds:
  - inspirations (`RebirthCommon.Engine.Inspirations.Inspire*`, passive perks) and consumables (`Engine.Consumables.*`)
  - crowd desires (`Engine.Desires.Desire*`, per-song goals) and boss mods (`Engine.BossMods.Boss*`)
  - a shop, `CurrentSong`, `SongResults`, `TourStats` and `TourGameState` (Lounge/SongSelect/PostSong/Win/Fail). (H)
- **Starting a run:** `NewTourMenu` fills `TourParameters {Seed, Difficulty, StartingInspiration, InspirationLevel}`. `NewTourMenu.StartTourAsync` then runs `CampaignState.NewTourRoutine`, which calls `TourContainer.InitializeNew` and then `Tour.Initialize`. (H)
- **Songs:** each round, `SongSelectionSubMenu.ShowSongsList` offers candidates picked by `TourSongSelector.PickSongs<TSong>`. The picks are weighted by chart intensity (`TourSongSelectionDefinition`), so there is no fixed setlist. (H)
- **Venues:** `TourHelper.GetVenueInfo(TourStats)` indexes a fixed `TourVenuesDefinition.Venues` list by `TourStats.Venue`. (H)
- **Launching a gig:** `TourTimelineMenu.EnterSong` does three things. (H)
  1. It writes `Profile.Modifiers = Tour.GetBossModModifiers()`.
  2. It builds `GameplayParameters {Type = Campaign, Venue, SongSelection}`.
  3. It calls `LoadingRoutineHelpers.EnqueueGameplayScene` and then `LoadingManager.UnloadSceneAndLoad`.
- **Saving:** the run is saved as local JSON under the game's persistent data folder (`campaign/save{N}/save.json` and `tour.json`). (H)
- **Campaign plays need an active tour:** `LoadGameplayParametersRoutine` refuses a Campaign play without an active tour, and refuses a non-campaign play while a tour is active. (H)

**Decision:** World Tour never creates, loads or writes a game tour or campaign save. It launches ordinary
Quickplay songs and keeps its own progress in `BepInEx/config/BackstagePass.WorldTour/worldtour.json`. It refuses to
launch while the game's own tour is active (`GlobalVariables.Tour != null`).

## 2. Launching a song

- `RebirthClient.Common.Loading.GameplayParameters` is a struct with these fields: (H)
  - `Type` (`RebirthCommon.Info.GameplayType`: Quickplay 0, Practice 1, Campaign 2, Karaoke 3)
  - `Mode` (Standard/Judgements)
  - `Venue` (`VenueIndex`)
  - `SongSelection` (constructor `SongSelection(SongEntry)`)
  - `SpeedPercentage`
  - `GlobalModifiers`
- The game's difficulty-select screen (`DifficultySelect.StartGameAsync`) builds the list with `LoadingRoutineHelpers.EnqueueGameplayScene(List<ILoadingRoutine>, GameplayParameters)` and then calls `GlobalVariables.LoadingManager.UnloadSceneAndLoad(list)`. World Tour does the same (`Game/Launcher.cs`). It only **calls** these methods and never hooks them: one returns UniTask and the other takes a struct. (H)
- Each player's instrument and difficulty come from their profile, the same as in Quickplay.
- **Songs:** `GlobalVariables.Songs.Cache.SongsByID[id]` gives the `SongEntry`. Custom songs are there because the Backstage Pass loader merges them into the game's song list. (H)
- **Venues** (`RebirthClient.Common.Loading.VenueIndex` = the scene build index): (H)

  | Value | Venue | Value | Venue |
  |---|---|---|---|
  | 7 | SteelAndSound | 11 | ArenaExt |
  | 8 | DiveBar | 12 | Skatepark |
  | 9 | Cathedral | 13 | Garage |
  | 10 | Arena | | |

  - 6 (EmptyVenue) makes the game pick a random venue, and 14 is the practice room.
  - `EnqueueGameplayScene` swaps in the empty venue when the player has turned venues off in settings.
  - World Tour maps venue sizes to these: club = 8/13/12, theater = 7/9, arena = 10, stadium = 11.
- **Current scene:** `GlobalVariables.LoadingManager.CurrentScene` (`SceneIndex`: Menu 1, Gameplay 2, Results 3). World Tour only launches from the Menu scene, and it treats the gig as over when the game is back in the Menu scene. (H)

## 3. Keeping tour songs offline and off the game's progression

The game's own paths, from the method bodies: (H)

- `GameplayManager.SpawnPlayers` starts the performance server (`track_stream`, replay upload) only for Quickplay while logged in.
- `GameplayManager.FinishSong`, for non-campaign plays, runs `Band.CreateResultStats()`, then `GameplayAnalyticsReporter.TrySubmit`, then `SaveReplayAndStats(ResultStats)`.
- On the results screen, `ProgressionTracker.UpdateSongStats(SongEntry, ResultStats, GameplayType)` updates best scores, XP and quests and saves. It returns early only when `ResultStats.SaveAllowance == CompletelyDisabled`. Achievements go through `AchievementManager.ApplyResultStats(SongEntry, ResultStats, GameplayType)`.
- No modifier flag (NoScore, PerformanceMode) gates saving. `IsNoScore` is checked only for Karaoke.

What World Tour does while one of its songs is active (`Gig.Active`, from launch until the game is back in the menus; see `Game/Guards.cs`):

| Hook | Effect |
|---|---|
| `HttpClient.SendAsync` / `SendAsyncWorker` prefix | **Every** HTTP request goes to `127.0.0.1:9`, failing closed. This is the same hook point as the loader's gate. |
| `GameplayManager.SpawnPlayers` postfix | Calls `CancelPerformanceServer(...)` and `_band.DisableSaves()`. These are the calls the game itself makes when a player drops out mid-song. |
| `ProgressionTracker.UpdateSongStats` prefix | Skipped (returns false). No XP, best scores or quests. |
| `GameplayManager.SaveReplayAndStats` prefix | Skipped. |
| `AchievementManager.ApplyResultStats` prefix | Skipped. |
| `GameplayAnalyticsReporter.TrySubmit` prefix | Skipped. Optional, because it takes a struct by value. |
| `Band.CreateResultStats` postfix | Read-only copy of `BandScore`, `BandStars`, `BandAccuracy`, `BandFullCombo` and `Failed` into the World Tour save. |

If any required hook fails to install, gigs are disabled and the UI says why.

**Built-in songs:** the hooks above would very likely cover them too. But the game has more listeners on a finished song than this mod can verify without running it (quests, achievements and analytics paths). **v1 therefore books only custom songs** from the loader, which also keeps the loader's own gate in front of them. Built-in songs are never offered.

## 4. Modifiers and gig events

- `RebirthCommon.Engine.NoteModifier` is a `[Flags] long` enum. In the engine, only bits 0 to 22 are implemented, and they are applied when tracks are built (`GuitarTrack.Create`, `DrumTrack.Create`, `PadTrack.Create`, `VocalsEngineTrack.Create`). (H)
- Bits 23 to 48 have names but **no code reads them**: AllYourBase, Consumed, DrivingAutomatic, EvenLess, FadingStar, Jackal, LockedUp, **MultiplierMalfunction**, NoCandy, NoRain, PickPocket, PlanAhead, PleadOneFifth, PoisonousCrowd/Stage, SpeedDemon, StrungOut, SusPains, TaxBracket, TickTock, TripleTrouble, **Vertigo**, XtraXtra, BrutalPowers, **FogOnTheHighway** and **HardToSee**. Fog and HardToSee appear only in a conflict group. (H)
- **Boss mods with a flag:** some boss mods (`RebirthCommon.Engine.BossMods.Boss*`, through `BossMod.GetModifiers`) switch on a flag. (H)

  | Boss mod | Flag |
  |---|---|
  | BossAllStrums | AllStrums 0x100 |
  | BossAllTaps | AllTaps 0x400 |
  | BossDoubleNotes | DoubleNotes 0x2000 |
  | BossGreenYellowFlip | GYFlips 0x2 |
  | BossRedBlueFlip | RBFlips 0x4 |
  | BossImproperPhrasing | 0x8 |
  | BossReflection | MirrorNotes 0x10 |
  | BossShiftDown | ToTheLeft 0x20 |
  | BossShitUp | ToTheRight 0x40 |
  | BossWickedMode | NoteShuffle 0x80 |

- **Boss mods that are engine actors:** the other boss mods are `Actor` subclasses with engine callbacks, such as:
  - `BossTickTock`: health drain on a timer
  - `BossBrainDrain`: disables star-power phrases
  - `BossFadingStar`: star-power drain on misses
  - `BossShortCircuit`: deactivates 1–2 of the run's *inspirations*, so it has nothing to do with the highway

  They need a live `ITour`, which a normal play doesn't have.
- **Debuffs, inspirations, consumables and crowd desires** (`Engine.Debuffs.*`, `Engine.Inspirations.*`, `Engine.Consumables.*`, `Engine.Desires.*`) all depend on the run state (`ITour`, shop, currency). They can't be used outside the game's tour without driving that tour, which would write its save.
- **Allowed per part** (`NoteModifierSets`, the flags the normal Modifiers panel offers): (H)
  - five-fret: AllStrums, AllHopos, AllTaps, HoposToTaps, TapsToHopos, GYFlips, RBFlips, ToTheLeft, ToTheRight, DoubleNotes, MirrorNotes, NoteShuffle
  - drums: NoKicks
  - pad: MirrorNotes
  - vocals: UnPitchedOnly, AutoStagePower, OctaveEnforcement
- **How modifiers reach the engine:** `GameplayManager.GetInstrumentSelection(Player)` returns `Profile.GetInstrumentSelection(global)`, which goes into `EngineConfig.InstrumentSelection` and then into `*Track.Create`. `Profile.Modifiers` is saved with the profile (`PlayerContainer.Save`), and the difficulty panel strips flags that aren't allowed. (H)

**How World Tour drives them:**

- **Native:** a postfix on `GameplayManager.GetInstrumentSelection(Player)` ORs the stop's flags into the returned `InstrumentSelection.Modifiers`. It is masked to the flags the game allows for that part, and it never writes the profile. A postfix on `GameplayManager.GetModifiers(Player)` keeps the HUD consistent.

| World Tour event | Kind | How |
|---|---|---|
| Strum Only | native | AllStrums 0x100 (as BossAllStrums) |
| Tap Only | native | AllTaps 0x400 (as BossAllTaps) |
| Double Notes | native | DoubleNotes 0x2000 |
| Green/Yellow Swap | native | GYFlips 0x2 |
| Red/Blue Swap | native | RBFlips 0x4 |
| Reflection | native | MirrorNotes 0x10 (five-fret and pad) |
| Shift Down / Shift Up | native | ToTheLeft 0x20 / ToTheRight 0x40 |
| Wicked Mode | native | NoteShuffle 0x80 |
| **Equipment Malfunction** | reimplemented | The highway camera (`HighwayCamera.Camera.enabled = false`) cuts out for about 2.5 s at random times (first one after at least 15 s) with an "Equipment malfunction!" banner. The game has the `MultiplierMalfunction` name but no implementation. |
| Fog on the Highway | reimplemented | `HighwayCamera.FadeDistance` (pushed to the highway depth-fade shader as `_FadeDistance`) is multiplied by `FogFadeScale` and restored afterwards. The game has the `FogOnTheHighway` name but no implementation. |
| Hard to See | reimplemented | The highway camera flickers for about 1.2 s now and then. The game has the `HardToSee` name but no implementation. |

The highway cameras are found with `FindObjectsOfType<HighwayCamera>()`. Everything is restored when the gig ends.

## 5. Characters (band setup)

- **Character list:** `GlobalVariables.Cosmetics` (`CosmeticsManager`), then `.Config` (`CosmeticsConfig`), then `Characters` (`IReadOnlyList<CharacterCosmetic>`). `DefaultCharacter` gives the default. Each character has `Id` (`"Character." + name`) and `ToLocalizedName()`. (H)
- **Ownership:** `Cosmetic.IsAvailable()` (= `CosmeticsManager.IsAvailable`) is synchronous and reads only local state. It is true if any of these holds: (H)
  - `Source == UnlockedByDefault`
  - the cosmetic's id is in the rewarded set
  - its unlock type is in the unlocked set

  World Tour lists only characters for which it returns true. It never calls `Reward`, `Unlock`, `SetSeenAsAvailable` or `Save`.
- **Characters and instruments:** characters aren't tied to instruments. A player's character is `Profile.Persona.Character` (`Persona.get_Character()` falls back to the default if the stored one isn't available). The game's tour has per-instrument band members (`Campaign.BandMembersData` / `BandMemberProfile`), but those live in the campaign save. (H)
- **Spawning:** `PerformerSpawner.SpawnFromProfiles` calls `profile.Persona.get_Character()` for each player. Empty band slots get random available characters. (H)

**How World Tour applies the band:**

- A postfix on `Persona.get_Character()` (no arguments, returns a class) returns the chosen character for each local player. The choice is keyed by the instrument in `Profile.Instrument`; the gamepad has its own pick.
  - The override is armed at launch and released at `VenueController.GameplayStart`, or after 90 s.
  - It is re-checked with `IsAvailable()`.
- Nothing is written. The profile JSON stores `CharacterId`, which reads the field, not the getter.
- Filler (non-player) band members keep the game's random picks. Changing them would mean hooking `PerformerSpawner.Spawn`, which returns `UniTask`, so it is not done in v1.

## 6. IL2CPP hazards respected

These methods are not hooked:
- anything returning `UniTask` / `UniTask<T>` (loading routines, `StartGameAsync`, `Results.StartAsync`, `PerformerSpawner.Spawn*`)
- anything taking `NativeList` (`SpawnPlayer`)
- generic methods

There is no `__args` anywhere. The hooks used have class or primitive arguments, with two exceptions:
- `GetInstrumentSelection` returns the blittable struct `InstrumentSelection` (16 bytes: two byte enums and a long enum).
- `TrySubmit` takes `GameplayParameters` by value. That hook is optional (`[Safety] SkipAnalyticsForTourSongs`).

## 7. The native UI on the Home Screen

From the signatures and method bodies of `RebirthClient.Menu.MainMenu.MainMenu` and `RebirthClient.Common.Menu.*`:

- **The Home Screen lists** are four CanvasGroups: `_mainSubMenu`, `_playSubMenu`, `_campaignSubMenu`, `_trainingSubMenu`. `SetActiveSubMenu(SubMenu, force)` completes the running sequence, activates the new list, tweens alphas (`Tween.Alpha`) and selects an element with `NavGroup.SelectElement`. The current list is a static (`_currentSubMenu`), so it survives a scene reload. (H)
- **Preview cards:** `ShowPreview(CanvasGroup)` returns if the card is already current, otherwise activates it and fades it in while the old one fades out. The entries call it from their persistent `_onSelected` event. (H)
- **The Tour entry** in `_playSubMenu` is the one whose persistent submit call is `ShowCampaignSubMenu`; its persistent `ShowPreview` call names its card. (M: read from the persistent calls at runtime, with a label-key and last-entry fallback.)
- **Navigation:** a `HierarchicalNavGroup` collects the `Navigatable`s under it in hierarchy order (`SetHierarchyDirty()` after changes). Presses end up in `SubmittableNavigatable.Submit(Player)` (controller, keyboard and mouse). `NavGroup.AddOnRedListenerAndKey` adds the back action and its navbar label. `CarouselField` (a `FieldNavigatable`) handles left/right itself. (H)
- **Dialogs:** `MainMenu._dialogManager` (`DialogManager`) has `SpawnTextEntryDialog` (a `TMP_InputField`) and `SpawnTwoButtonDialog`. Their buttons only call the given action; the action dismisses the dialog. (H)

**How World Tour uses them** (`src/UI/Native/`):

| Piece | Built from |
|---|---|
| Play-menu entry | a clone of the game's Tour entry (events emptied), inserted right after it |
| Its preview card | a clone of the Tour entry's card: title/description replaced, its largest picture shows the World Tour map |
| Page list | a clone of `_trainingSubMenu` (CanvasGroup + NavGroup), emptied to one button template |
| Buttons | clones of that template (labels via `LocalizeText.SetTextDirectly`, the LocalizeText disabled) |
| Choices | clones of a settings `CarouselField` row (its `SettingField` destroyed, events emptied), or cycling buttons |
| Info panel | a panel next to the list, styled like a preview card, TextMeshPro text in the game's font, a `RawImage` with the map |
| Band name, abandon | the game's text-entry and two-button dialogs |

Hooks (Harmony id `local.backstagepass.worldtour`): postfix `MainMenu.OnEnable`; prefixes `MainMenu.OnDisable`, `MainMenu.SetActiveSubMenu`, `MainMenu.ShowPreview` and `SubmittableNavigatable.Submit`. They take only `__instance`, one class argument or `ref bool __result`. Each acts only on World Tour's own objects or while World Tour's page is open, and passes everything else through, so the mod manager's hooks on the same methods (its own Harmony id, its own objects) keep working.

While the page is open the game's four lists and preview cards are forced hidden every frame (the game's fades can otherwise leave one visible underneath), and the game's own list switches are blocked. Any exception tears down what was added and switches to the classic overlay for the session.
