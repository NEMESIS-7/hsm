# HSM Projector — How It Works, Start to Finish

This document explains what the app does at each step, which piece of code does it, what is proven to work,
and what is not yet. Section 6 is the plan for the one missing feature (finding lyrics online).

Legend: ✅ built and tested · 🟡 built, never tried with the real thing · ⬜ not built

---

## 1. The big picture

Two windows, one brain.

```
 ┌──────────────────────────── Control Panel (operator) ────────────────────────────┐
 │  Scripture │ Songs │ Song ID │ Announcements │ History │ Settings                │
 │                                                                                  │
 │  Voice panel ── detection card ── "Project" button ──┐                           │
 └──────────────────────────────────────────────────────┼───────────────────────────┘
                                                        ▼
                                           ProjectionController  (Core)
                                           holds the CURRENT slide, logs History
                                                        │ SlideChanged event
                                                        ▼
                                  Projection Display (second screen, full-screen)
```

The one rule that keeps this safe: **nothing reaches the projector except through `ProjectionController`**,
and **detection never projects by itself** unless the operator has switched on auto-project.
The operator always sees what was heard before the congregation does.

| Layer | Project | Contains |
|---|---|---|
| Logic, no UI | `HsmProjector.Core` | parser, Bible, songs, voice pipeline, search, settings, projection state |
| UI + hardware | `HsmProjector.App` | WPF windows/panels, microphone (NAudio), speech engines (Vosk, Azure) |
| Tests | `HsmProjector.Tests` | 232 tests (one optional live-network test runs only with `HSM_LIVE=1`) |
| Tool | `tools/VoiceBench` | speaks test references and measures accuracy / CPU |

Data lives in `data/` (Bible, phrases, speech models) and `%APPDATA%\HsmProjector` (your settings, songs).

---

## 2. Flow A — Scripture by voice (explicit reference)

The preacher says: *"Turn to Romans chapter eight verse twenty-eight."*

```
 microphone (16 kHz mono)
   │  NAudio, 100 ms chunks
   ▼
 VoskEngine ─────────────────────────────────────────────┐
   ├─ grammar recogniser   only knows Bible words        │ same audio goes to both
   └─ free recogniser      knows ordinary English        │
   │                                                     │
   └─ BookRescue.Merge: if the free pass heard a sound-alike of a book the
      grammar can't hear ("philippines 4 13") use that text instead
   ▼
 transcript "romans chapter eight verse twenty eight"      (final = after a pause)
   ▼
 VoiceTextNormalizer      words → digits       "romans chapter 8 verse 28"
   ▼
 ReferenceParser          → Romans 8:28
   ▼
 RefRepair                fixes impossible numbers ("fourteen" heard as "forty")
   ▼
 duplicate guard          same verse within 3 s is ignored
   ▼
 Detection card           "Romans 8:28 · explicit"   [Project]  [Dismiss]
   ▼ operator presses Enter (or auto-project is on)
 BibleService.GetByRef → ProjectionController.ShowScripture → display window
```

Key points:
- **Why two recognisers.** The grammar one is very accurate for numbers and book names because it is told what
  words are possible, but it silently ignores words it doesn't know. The free one hears anything but is less
  accurate. Using both gives accuracy plus a safety net.
- **Models.** `data/vosk-model-lgraph` (preferred; hears all 66 books) or `data/vosk-model` (small).
  Larger model: ~1.2 s startup, ~466 MB RAM, ~31% of one CPU core while speaking.
- **RefRepair never touches a valid reference.** It only acts when the heard verse does not exist in that chapter.
- **Badge.** If a repair happened the card says "CORRECTED — check".
- **Speed.** Measured on the audio clock (`VoiceBench --latency`, 60 synthetic utterances, larger model): the verse
  text is available a median **355 ms** (p90 480 ms) after the speaker stops, by waiting for the engine's final
  result. *Early detection* (`PartialReferenceDetector`) shows a reference once it has stayed unchanged in the live
  text for 500 ms: median **175 ms** with 0 wrong first guesses; a 300 ms window was faster but guessed wrong 4/60
  times (a pause in the middle of "three … sixteen"). The final result still confirms or replaces the early card.
  Machine and audio-path delays (and the operator pressing Enter) come on top.
- **Live caption = what was actually said.** The Bible-grammar recogniser is for finding references only; its output for
  ordinary speech is mostly nothing ("[unk]"). The caption therefore shows the free-vocabulary transcript (live partials,
  then each finished phrase; the last three phrases are kept). Checked on a recorded sentence: grammar heard
  "[unk] / one [unk] / [unk] micah romans chapter eight verse twenty eight"; the caption stream read "good morning church we
  are / so glad you are here today / please turn with me to romans chapter eight verse twenty eighth", with 68 live updates.
- **Which microphone.** "System default" never picks a loopback device such as *Stereo Mix* (it records the
  speakers, not a person) — it uses Windows' default or communications recording device instead. The voice panel
  shows "Will use / Listening on: <device>" and a level bar; if nothing above the noise floor arrives for 5 s it
  turns red: "Hearing nothing from …".
- **Fallback engines.** Vosk first, then Azure Speech if a key is set. No microphone → clear message, typing still works.

Status: ✅ logic and 66-book benchmark (97% on synthetic voices) · 🟡 real microphone in a real room ·
🟡 Azure.

---

## 3. Flow B — Scripture by paraphrase / quotation

The preacher does *not* say a reference: *"…for God so loved the world that he gave his only son…"*

```
 final transcript, NO reference found by Flow A
   ▼
 SemanticBuffer     collects speech; waits 2.5 s of quiet; needs ≥ 8 words
   ▼
 SemanticDetectionService
   │
   ├─ Anthropic key set and ≥ 2.5 s since last call?
   │     yes → Claude (claude-haiku-4-5): "which verse is this?"  → reference + confidence
   │     (also catches modern-English paraphrase)
   │
   └─ otherwise / on failure → OFFLINE:
         LocalPhraseIndex   ~350 famous phrases (verse-phrases.json)
         BibleTextIndex     all ~31,000 KJV verses, matched by 3-word runs weighted by rarity
         → the more confident of the two
   ▼
 confidence ≥ 0.75 ?  → Detection card "[AI]" or "[local]"   else nothing
```

Key points:
- **Flow A always wins.** If a reference was spoken, the paraphrase path is skipped for that utterance.
- **What offline can and cannot do.** It finds *KJV wording*, even a partial quote or a quote inside a longer
  sentence (12/12 test quotes found at 0.85–0.99; ordinary sermon talk scored ≤ 0.51, below the 0.75 bar).
  It does **not** understand paraphrase in modern words ("God works everything together for good…"). That needs Claude.
- **Cost / privacy.** Claude path sends the transcript text (not audio) to Anthropic; roughly $0.03 per service
  by the original estimate. Without a key nothing leaves the PC.
- **Always confirm.** Paraphrase matches are guesses; they appear as a card, never straight to the screen.
- **What the paraphrase detector reads (fixed).** The Bible-grammar recogniser turns everything that is not a book name or
  number into nothing, so it cannot be used to recognise a quoted verse: measured with `VoiceBench --paraphrase`, quotes
  found **0 of 14** from that text. The detector now receives the ordinary-speech transcript from the free-vocabulary pass
  (`IFreeTextSource`): **14 of 14** quotes found and **0 of 10** ordinary sermon sentences flagged (highest false score 0.62,
  below the 0.75 bar). If a spoken reference was found in the same utterance, the paraphrase path is skipped for it.
  Synthetic speech only — the real false-alarm rate needs a recorded sermon.

Status: ✅ offline path tested · ✅ reply parsing tested · 🟡 live Claude call (needs your key) ·
🟡 false-positive rate over a real sermon (needs real recordings).

---

## 4a. The service schedule

The **Service** tab holds the running order of a service: songs, Bible readings, announcements and headings. It replaces
the earlier song-only set list (which is carried over the first time).

- **Add:** type a verse (`John 3:16`) or a song title in the box and press **Add**; or use **+ Service** on the Scripture,
  Songs and Announce screens. **Heading** adds a section title. ▲ ▼ and Remove arrange the order.
- **Run:** choosing an item only previews its slides. Click a slide, or press **→ / Page Down**, to project. At the last
  slide, → moves to the next item and shows it on the control screen; the next → puts it on the projector. ← goes back.
- **Keep:** the current service is saved after every change. **Save as** keeps a named copy; **Open** brings one back;
  **New** starts empty.
- **Remote:** `/api/service`, `/api/service/play/{n}`; `/api/setlist` still lists and plays the songs only.

## 4b. Backgrounds

**Backgrounds** tab: add pictures (jpg, png, bmp, gif) or videos (mp4, wmv, avi, mov), or use the four built-in gradients.
Choose one and press **Songs**, **Bible readings**, **Announcements** or **Everything**. A single service item can have its
own (Service tab → **Background ▾**), including none. Files are copied into `%APPDATA%\HsmProjector\media`, so the original can
be moved or the USB stick removed. Videos loop silently and keep playing from slide to slide. Over a background the words are
white with a shadow, and pictures and videos are darkened by the slider (40 % by default). Logo, standby and black screens stay
plain. The browser-source page (`/display`) does not show backgrounds yet.

Checked in the app: a picture, an H.264 mp4 (looping after 30 s), a gradient chosen for one item. Whether a particular video
file plays depends on the codecs on the PC; if it can't, the status bar says so and the plain background is shown.

## 4c. Videos and pictures in the service

Service tab → **+ Video or picture ▾** adds a file as its own item. It fills the screen (nothing is cropped); a video plays
**with sound** through the Windows default sound output, with Play/Pause, Restart and time remaining under the slides. It
stops on its last frame. A black or logo screen pauses it and coming back carries on. While a video is playing, spoken or
quoted verses are never auto-projected over it (the microphone hears the soundtrack). The preview strip shows the name, not
the video. The browser-source page does not show videos or pictures.

Checked in the app with a 4-second MP4: play, pause, restart, play again, blank and back, moving on. A video takes about
**2 seconds** to start the first time and under a second on restart. Sound was not checked by ear.

## 4. Flow C — Songs from the library (manual)

```
 Songs tab → search by title/artist → pick song
   ▼
 slide list (Verse 1, Chorus, …)
   ▼ click / Enter / → / Page Down / ← / Page Up
 ProjectionController.ShowLyric → display window
```

- A **song** is a title, author, artist and a list of **slides** (`label` + `text`).
- **Writing lyrics:** the editor takes plain text. `[Verse 1]` / `[Chorus]` headers set labels; a blank line
  inside a section starts a new slide; with no headers everything becomes "Verse" slides
  (`SongService.ParseLyrics`).
- Stored in `%APPDATA%\HsmProjector\songs.json`. Works fully offline.

Status: ✅ logic and tests · ✅ shown on screen · 🟡 a full editor-save-project run by hand.

---

### Hymnal import (church songs that no online service knows)

`HYMNAL UPDATED.pdf` (46 numbered songs, some in Twi) is imported once: `python tools/HymnalImport/extract_hymnal.py "<pdf>"`
writes `data/hymnal-pages.json`; then **Songs → Import hymnal…** reads it. `HymnalParser` finds each title and number,
removes the layered duplicate copy of every page, turns VERSE/CHORUS/BRIDGE markers into labelled sections, and cuts slides
of at most 4 lines at the end of a phrase. Songs keep their hymnal number, so typing **12** in the Songs search (or the
Song ID search box) jumps to song 12. Importing again replaces songs with the same number. The hymnal's ALL CAPS is kept;
titles are shown in normal case. Lines it flags (missing lyrics, odd characters, no duplicate copy found) are listed
before you confirm, and can be fixed in the song editor.


## 5. Flow D — Identifying a song that is playing

The Song ID tab. Four tiers, each tried only if the one before found nothing.

```
 [Listen]  record 10 s from the mic          (voice detection must be off — one mic, one user)
   ▼
 Tier 1  ACRCloud   audio fingerprint, signed request          needs ACRCloud keys
   ▼ no match / no key
 Tier 2  Shazam via RapidAPI                                    needs RapidAPI key
   ▼ no match / no key
 Tier 3  [Listen for lyrics]  12 s of free-vocabulary speech → fuzzy-match against YOUR library's lyrics
   ▼ no match
 Tier 4  type a title / artist → search YOUR library
```

Result card shows title and artist and whether the song is **in your library**:
- **In library** → "Open" jumps to the Songs tab with it loaded (still not projected).
- **Not in library** → **Get lyrics online…** goes straight to the lyric finder, already searched with the
  identified title and artist, with the best match (exact title + artist, not a remix/live version) pre-selected.
  **Save to library** stores it and opens it in the Songs tab, ready to project; **Edit first…** opens the editor
  with the lyrics filled in. "Add to library…" still opens an empty editor for typing lyrics yourself.
- If the song is already in the library, saving reuses it instead of making a duplicate.

Honest limits:
- Tiers 1–2 recognise *recorded* music. A live band or congregation singing often won't fingerprint.
- **Tier 3 can only find songs you already have.** It matches what it hears against your stored lyrics.
- Nothing is ever projected automatically from a song ID.

Status: ✅ request signing, response parsing, library matching tested ·
🟡 real ACRCloud / Shazam calls · 🟡 real singing into Tier 3.

**The gap (now closed):** a song identified but not in the library gets a **Find lyrics online…** button next to
"Add to library…" — see Section 6.

---

## 6. Flow E — Finding lyrics online ✅ built (decisions below were settled)

Source: **LRCLIB** (free, no key, community lyrics database). It returns lyrics for a title + artist.
Checked against the live service: `GET https://lrclib.net/api/search?track_name=…&artist_name=…` returns a list that
already includes `plainLyrics`, so one request per lookup. Timed lyrics (`syncedLyrics`) are ignored.

**What was decided:** licence notice **plus** a Settings checkbox ("My church holds a licence") — lookup is blocked
until it is ticked (the first search asks Yes/No and records the answer); an on/off setting for online lookup, on by
default; labels are guessed (repeated stanza = Chorus, the rest Verse 1, 2, …) and fixable in the editor;
at most 4 lines per slide.

**Where it lives:** `LrclibService` (search + parsing), `LyricsToSlides` (stanzas → labelled slides),
`LyricFinderWindow` (search, preview, "Use these lyrics"), opened from the song editor's
**Find lyrics online…** button and from the Song ID result card.

```
 Entry points (any of these):
   a) Song ID result, "Not in your library"  →  [Find lyrics online]
   b) Songs tab → New song → [Find lyrics online]
   c) manual search with no library hit       →  [Search online]
   ▼
 LrclibService.Search(title, artist)           GET https://lrclib.net/api/…   (internet needed)
   ▼
 candidate list  (title · artist · album · duration)      operator picks one
   ▼
 LyricsToSlides                       plain lyrics → slides
   • blank-line-separated stanzas → one slide each
   • lines per slide capped (long stanzas split in two)
   • detects a repeated stanza and labels it "Chorus"; the rest "Verse 1, 2, …"
   • strips things like "[Chorus]" duplicates, timestamps, trailing credits
   ▼
 SongEditorWindow (existing)          PRE-FILLED, operator reviews and edits
   ▼ Save
 library → LyricSearch index rebuilt → available offline from now on, and findable by Tier 3
   ▼
 project from the Songs tab as in Flow C        (never auto-projected)
```

Design rules:
1. **Operator reviews before saving.** Fetched lyrics are a draft, not trusted text — they can be wrong, partial,
   or have another version's wording.
2. **Cached forever once saved.** Online lookup happens once per song; after that it is a normal library song.
3. **Failure is quiet.** No internet / not found → message, and the manual editor stays available.
4. **Nothing is sent but the title and artist** the operator already sees.
5. **Tier 3 improvement (optional, later).** When a Tier 3 listen finds no library match, offer a search of LRCLIB
   with the best few words heard.

### Decisions (settled)

| # | Question | Decision |
|---|---|---|
| 1 | Copyright / CCLI | Notice in the finder window + Settings checkbox "My church holds a licence"; lookup blocked until ticked |
| 2 | Online lookup on/off | Setting, on by default |
| 3 | Auto-labelling | Guess Chorus/Verse; shown in the editor so it can be fixed |
| 4 | Lines per slide | 4 (a 5-line chorus becomes 3 + 2) |
| 5 | Timed lyrics | Ignored for now |

Tested: `Amazing Grace` fetched live → 4 verses + chorus (repeated 3×), every slide ≤ 4 lines.
Not yet tried by hand: the Yes/No licence prompt, a search from inside the window, saving and then projecting.

---

## 7. What is proven vs. what still needs the real world

| Area | Proven here | Needs real-world test |
|---|---|---|
| Reference parser, Bible lookup, repair, rescue | 216 automated tests | — |
| Voice accuracy | synthetic voices: 97% of 66 books heard | **real microphone, sanctuary noise, Ghanaian-accent speakers** |
| Voice CPU / startup | measured: 1.2 s, 31% of a core | the church PC |
| Offline quote detection | 12/12 quotes, 0 false alarms in 5 sermon sentences | a real sermon recording |
| Claude paraphrase | reply parsing only | live call with a key |
| Song ID tiers 1–2 | signing/parsing | ACRCloud + RapidAPI keys, real songs |
| Tier 3 lyric listening | matching logic | real singing |
| Display on a second monitor | single-screen layout verified | actual projector / second screen |
| Lyrics from LRCLIB | live fetch + slide splitting; window opens in the real app | the licence prompt, a full search → save → project run by hand |

---

## 8. Build order from here

1. ~~Decide Section 6 questions~~ done.
2. ~~Build `LrclibService` + `LyricsToSlides` with tests~~ done.
3. ~~Wire "Find lyrics online" into Song ID and the editor~~ done.
4. Real-world pass: microphone in the sanctuary → record a sample sermon → replay it through the pipeline,
   tune thresholds from actual misses and false alarms.
5. Package the installer.
