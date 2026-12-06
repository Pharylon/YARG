# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

YARG (Yet Another Rhythm Game), a Unity **6000.3.5f2** project in C#. This checkout is a fork of
`YARC-Official/YARG`; upstream work targets the `dev` branch (PRs against `master` are rejected).
Game-independent logic (chart parsing, engines, scoring, song scanning, profiles) lives in the
**`YARG.Core` git submodule**; run `git submodule update --init --recursive` after switching branches
or merging. Assets are in Git LFS.

## Commands

There is no command-line compile other than a full Unity build. All of these run from the repo root.

```bash
# Build the development player into Builds/DevLinux (~10 min). The Unity editor must be closed on
# the project and the game must not be running. "DevBuild result: Succeeded, errors: 2" is normal.
scripts/dev/yarg-remote.sh build

# Launch the build windowed, drive it, screenshot it, close it.
scripts/dev/yarg-remote.sh start [--career-bots]
scripts/dev/yarg-remote.sh do "menu CareerList" "nav Green" "wait 1" "shot /abs/path.png"
scripts/dev/yarg-remote.sh stop
scripts/dev/yarg-remote.sh wipe        # delete the isolated test data; next start re-seeds it

# Career logic tests (plain NUnit, no Unity)
dotnet test Tests/YARG.Career.Tests
dotnet test Tests/YARG.Career.Tests --filter "FullyQualifiedName~CareerFansTests"

# YARG.Core's own tests
dotnet test YARG.Core/YARG.Core.UnitTests
```

Build rules that are easy to get wrong:

- Do not edit source while a build is running; the build picks up a half-edited tree. Stop the game
  before building.
- `Assets/Editor/DevBuild.cs` has two entry points: `BuildLinux` (development build, define
  `YARG_DEV_BUILD`, used by the script) and `BuildLinuxPlaytest` (non-development, define
  `YARG_TEST_BUILD`, output `Builds/PlaytestLinux`). The define picks the data folder under
  `~/.config/unity3d/YARC/YARG/`: `dev`, or `testing` (starts as a copy of the nightly/release data).
  A build with neither define writes into the folder the installed game uses.
- The remote control only exists in development builds (`#if UNITY_EDITOR || DEVELOPMENT_BUILD`), so
  a playtest build cannot be driven or screenshotted by the script.

### Driving the game (DevRemote)

`Assets/Script/Dev/DevRemote*.cs` reads commands from a file and writes results back;
`yarg-remote.sh` is the client, and its header comment is the command reference (nav, menu, click,
shot, state, simulate, band, profile, player, dialog, ready, waitfor, ...). `start` keeps game data in
an isolated folder (`$XDG_RUNTIME_DIR/yarg-dev-remote/data`, seeded from the `dev` data folder plus
the test careers in `scripts/dev/careers`), so test runs never touch real progress. Logs are in that
folder's `logs/` (timestamped) and `../player.log`. Read a screenshot PNG to see the screen; this is
the only way to verify UI work without the editor. `YARG_REMOTE_TIMEOUT=<seconds>` extends the wait
for long commands such as `waitfor scene=Score`.

`xdotool` input does not reach the game under Wayland; use the remote.

### Playtest build for the laptop

The user plays on a separate Linux gaming laptop. Its shared folder is mounted here at
`/mnt/yarg-builds`. A playtest build is a non-development build (no DevRemote), built from `dev`,
which is upstream plus the fork's feature branches (`feature/career-enhancements`,
`feature/linux-xbox-gamepad`; the earlier `dev` is kept as `old-dev`). `Assets/Editor/DevBuild.cs`
and `scripts/dev/` don't exist upstream, so a branch cut from `upstream/dev` (such as a PR fix
branch) can't be built this way.

1. Close the Unity editor on the project and stop the dev build (`scripts/dev/yarg-remote.sh stop`).
   Don't edit source until the build is done.
2. Build (~10 min). "DevBuild result: Succeeded, errors: 2" is normal:

   ```bash
   ~/Unity/Hub/Editor/6000.3.5f2/Editor/Unity -batchmode -quit -nographics -projectPath . \
       -buildTarget Linux64 -executeMethod Editor.DevBuild.BuildLinuxPlaytest -logFile /tmp/playtest-build.log
   grep -E "DevBuild result|error CS" /tmp/playtest-build.log
   ```

   Output: `Builds/PlaytestLinux/` (`YARG`, `YARG_Data/`, `UnityPlayer.so`, ...).
3. Copy it to a new folder on the share named after the branch and commit:
   `cp -r Builds/PlaytestLinux /mnt/yarg-builds/YARG-dev-$(git rev-parse --short HEAD)`.
   Leave older build folders alone unless the user asks to remove them.
4. Put a `run-yarg.sh` launcher in that folder (copy the one from an earlier build folder and update
   the commit in its comment). It does `cd` to its own folder, `chmod +x ./YARG`, and
   `exec ./YARG -download-location "${YARG_DOWNLOADS:-$HOME/.local/share/YARC}" "$@"`, so the game
   finds the official setlists and venues the YARC Launcher downloaded.

What the user needs to know on the laptop:

- **Data folder:** a playtest build (`YARG_TEST_BUILD`) uses `~/.config/unity3d/YARC/YARG/testing`.
  On first launch, if that folder doesn't exist, it is created as a copy of the installed game's
  nightly (else release) data, so settings, profiles and song folders come along but career bands
  from test builds don't. Builds from before the upstream merge (e.g. `YARG-career-bands-420ac359`)
  used the `dev` folder instead. The user said old test progress need not be carried over.
- **Retail Mode** is off in a fresh data folder: Settings → Experimental → Retail Mode.
- **Generated setlists** (Rock Band 1-4, The Beatles: Rock Band, from `scripts/dev/make-setlists.py`)
  and their gig pictures live only in this machine's data folder. To use them on the laptop, copy
  `~/.config/unity3d/YARC/YARG/dev/custom/careers/` (the `.json` files and the content folders
  beside them) into the laptop's `testing/custom/careers/`; the laptop's library must have the same
  songs. Or export them from Settings → Presets → Career as `.preset` files and import them there.

### Career tests

`Tests/YARG.Career.Tests/YARG.Career.Tests.csproj` is **gitignored** (`*.csproj`), so it only exists
locally. It references the assemblies Unity last compiled into `Library/ScriptAssemblies`, so tests of
changed game code are stale until the next Unity compile or build. A new pure-C# file that must be
testable before a build is added to the project as a `<Compile Include=... Link=...>` item (see
`CareerBandHomeLayout.cs` there). Only code that never touches `UnityEngine` can be tested.

## Architecture

**Scenes.** `PersistentScene` is always loaded and owns the singletons (`GlobalVariables`,
`Navigator`, `DialogManager`, `ToastManager`, audio, settings). `MenuScene`,
`Gameplay` and `ScoreScene` are swapped on top of it. `GlobalVariables.State` (`PersistentState`)
carries what the next scene needs: the song, speed, and `CurrentCareer` (a `CareerContext`).
`SetPlaybackSong(song, career = null)` **clears the career context unless one is passed**, so anything
that advances a career setlist must pass `CareerShow.CurrentContext`. `MenuScene` is rebuilt from
scratch after every song; menus that must come back as they were keep that state in statics.

**Menus.** `MenuManager.Menu` enumerates the menus; each is a prefab with a `MenuObject` and is
pushed/popped as a stack. Controller input goes through `Navigator` and a stack of
`NavigationScheme`s: a menu pushes its scheme in `OnEnable` and pops it in `OnDisable`, and the
scheme's entries are also what the bottom button bar shows. List screens derive from
`ListMenu<TViewType, TViewObject>`: `CreateViewList()` returns plain `ViewType` data objects, and a
small pool of `ViewObject` prefab instances is re-assigned to whichever rows are visible. A view
object's `ViewType` therefore changes under it whenever the selection moves; capture the row before
calling anything that changes selection.

**UI text** comes from `Assets/StreamingAssets/lang/en-US.json` via `Localize.Key` /
`Localize.KeyFormat`; new strings need a key there.

**Scores.** `Assets/Script/Scores` wraps sqlite-net. `ScoreContainer` holds the play history
(`GameRecord`, `PlayerScoreRecord`, per profile) and `ScoreContainer.Careers` (`CareerDatabase`) holds
career saves, song completions, bands and band members.

**Presets / custom content.** `CustomContentManager` holds one `CustomContent<T>` container per preset
type. Each has defaults defined in code and custom presets stored as JSON under
`<data>/custom/<type>/`, loaded at startup, edited in Settings → Presets and exchanged as `.preset`
zip files. Careers (setlists) are one such type: `CareerPreset` in `Assets/Script/Career`, defaults in
`CareerPreset.Defaults.cs`. A `CareerSong` only references a library song (by id, hash, short name or
artist/title tuple).

**Career mode** (the main work on this fork, feature branch `feature/career-enhancements`, merged into `dev`;
design in `docs/career-mode-plan.md`, content format in `docs/career-authoring.md`):

- `Assets/Script/Career` is the pure logic: `CareerEvaluation.Evaluate(preset, snapshot)` turns the
  stored completions into unlocked tiers, stars and fans; `CareerFans`, `CareerContracts`,
  `CareerSetlists`, `CareerShow` (multi-song gigs), `CareerBands` (active band, who gets credit),
  `CareerBandSheet` (a band's totals and gig history across all its saves).
- A save belongs to a **band**. A result only counts for the band when one of its member profiles
  played; bots never count unless the dev switch `-career-bots-count` / `career-bots on` is set.
- `Assets/Script/Menu/Career` is the UI. `CareerListMenu` runs three steps on one list (pick band →
  lineup → pick setlist); `CareerMenu` (split into partial files by concern) is the gig/song list of
  one setlist. `CareerBandHome` is the code-built band panel shown on the left of both.

**Prefabs** are edited as YAML by hand when the editor is closed: a new `[SerializeField]` gets a line
on the component, referencing objects by `fileID` (plus `guid` and `type: 3` for another asset).
Much of the career UI is built in code instead, to keep prefab diffs small. New script and asset
files need a `.meta` with a unique guid.

## Conventions

- Code style comes from `.editorconfig`: 4 spaces, CRLF, UTF-8 with BOM, braces always, `_camelCase`
  private fields, `UPPER_SNAKE` constants.
- When merging upstream, keep the upstream version of files and Unity fileIDs/GUIDs wherever they
  conflict and re-apply fork changes on top with minimal diffs; avoid Unity reserialization noise.
- Only originally made or properly licensed assets; no recreations of other games' assets (upstream
  rejects such PRs outright).
- Upstream's rule for AI-assisted contributions: the human submitter must review, understand and be
  able to defend everything submitted.
