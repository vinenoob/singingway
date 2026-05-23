# Claude Code Project Prompt: FFXIV Synced Lyrics Plugin

Copy everything below the line into Claude Code as your initial prompt. It is written to be handed off cold — it contains the goal, the constraints, the architecture, the known hard problems, and the build order.

---

## Project: A Dalamud plugin that displays time-synced lyrics for the currently playing FFXIV BGM

I want to build a Final Fantasy XIV plugin (Dalamud / XIVLauncher ecosystem, C#) that detects the song currently playing in-game and displays its lyrics in an ImGui overlay, scrolling and highlighting the active line in karaoke style as the song plays.

Please act as my pair programmer for this. Before writing large amounts of code, propose the project structure and confirm the approach with me. Work incrementally and keep each step compilable.

### Environment and references

- Language: C#, targeting the current Dalamud API level. Assume the latest stable Dalamud.
- Start from the official **goatcorp SamplePlugin** template (https://github.com/goatcorp/SamplePlugin) as the project skeleton.
- The single most important reference is **perchbirdd/OrchestrionPlugin** (https://github.com/perchbirdd/OrchestrionPlugin), specifically the `BGMSystem/BGMController.cs` and `BGMSystem/BGMAddressResolver.cs` files. They already solve "what song is playing." Read them and reuse their approach (with attribution); do not reinvent the memory scanning.
- Use **Lumina** (bundled with Dalamud) to read the `BGM` Excel sheet to map a BGM row ID to song metadata.
- Use **FFXIVClientStructs** (https://github.com/aers/FFXIVClientStructs) as the reference for any game struct layouts.
- The community song-info spreadsheet referenced by Orchestrion is useful for human-readable song names/locations.

### Core mechanism: detecting the current song

FFXIV plays BGM through an array of 12 BGM scenes (`BGMScene[12]`) with priority-based playback — lower index = higher priority. The currently audible song is the song ID in the highest-priority active scene. Implement a `BgmWatcher` that:

1. Resolves the BGM system memory addresses via signature scanning (port from OrchestrionPlugin's resolver).
2. On every framework update tick, reads the scene array and determines the current top-priority song ID.
3. Fires a `SongChanged` event when that ID changes from the previous tick, passing the new song ID.

### The hard problem: there is NO exposed playback position

This is the central design constraint and I want it handled explicitly. The game does not expose a readily-readable "elapsed milliseconds into the current track" field that the community tooling uses. So we cannot trivially read the playhead. We will use **detection-time anchoring** as the primary clock:

- When `SongChanged` fires, record an anchor timestamp (use Dalamud's `Framework` time / a monotonic tick, not wall-clock `DateTime.Now`).
- Elapsed time = current tick − anchor tick.
- This works well for FFXIV vocal tracks specifically because they almost always start from the beginning when triggered (boss phase, cutscene, zone-in).

**Critical complication — looping.** FFXIV BGM tracks loop, and the loop point is NOT the natural end of the file: tracks have an intro section followed by a loop section. A naive elapsed timer drifts out of sync once the track loops. Therefore the lyric data format must carry loop metadata, and the elapsed calculation must fold time back into the loop region:

```
if (elapsedMs > introLenMs + loopLenMs)
    positionMs = introLenMs + ((elapsedMs - introLenMs) % loopLenMs)
else
    positionMs = elapsedMs
```

Make the clock source an interface (e.g. `IPlayheadClock`) with the anchoring implementation behind it, so that if I later reverse-engineer a real sample-position field from the sound engine, I can swap the clock without touching the renderer or data format.

### Data format

Per song, a record like:

```csharp
class SongLyrics {
    uint BgmId;
    string Title;
    int IntroLenMs;
    int LoopLenMs;
    List<LyricLine> Lines; // each: { int TimeMs; string Text; }
}
```

- Lyrics are authored by hand and stored as local, user-supplied files (LRC-style `[mm:ss.xx]` format is fine — write a parser that converts LRC to the above). Do NOT bundle copyrighted lyrics in the plugin repo; load them from a user config directory. Ship maybe one public-domain or placeholder example so the pipeline is testable.
- Loop points (`IntroLenMs`, `LoopLenMs`) are authored per song; note in comments that exact values can be datamined from the game's `.scd` audio files if precision is needed.

### UI / rendering

- An ImGui overlay window (toggleable via a `/lyrics` chat command and a settings checkbox).
- Each frame: compute `positionMs` from the clock, binary-search `Lines` for the active line, render lines with the active one highlighted; optionally show a small progress indicator.
- Settings window with: enable/disable, font scale, and a **manual sync offset slider** (±2000ms) that nudges `positionMs` — this lets the user hand-correct drift and papers over anchoring imprecision.
- Persist config via Dalamud's `IPluginConfiguration`.

### Build order (do these as discrete, verified steps)

1. Scaffold from SamplePlugin; get an empty plugin loading with a `/lyrics` command that opens a blank ImGui window. Confirm it builds and loads.
2. Implement `BgmWatcher` (scene-array reading + `SongChanged` event). Prove it by logging the current BGM id/name to the Dalamud log as I move between zones.
3. Implement the `IPlayheadClock` anchoring clock with loop-folding.
4. Implement the LRC parser and `SongLyrics` model; load from a config dir; include one example file.
5. Wire the renderer: highlight the active line off `positionMs`. Test with "Answers" as the canonical vocal track.
6. Add the settings window: font scale + manual offset slider + enable toggle.
7. Polish: handle song-not-found gracefully (hide window), handle rapid song changes, dispose hooks/handlers cleanly on plugin unload.

### Constraints and notes

- Clean up all hooks, event subscriptions, and framework callbacks on `Dispose()` — leaked hooks crash the game on plugin reload.
- Don't block the framework thread; keep per-frame work cheap (binary search, no allocation in the hot path).
- I understand third-party plugins are against Square Enix's ToS; this is a personal project and that's an accepted risk — no need to warn me repeatedly.
- Prefer small, reviewable commits. After each build-order step, stop and let me test in-game before continuing.

Start by reading the SamplePlugin and OrchestrionPlugin structures, then propose your file/class layout for step 1.
