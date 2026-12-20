# HSM Projector — C# / WPF

A native Windows port of the Electron app in `..\hsm`. Same product: two synchronized windows
(operator Control Panel + full-screen Projection Display), live Bible-verse detection from speech,
song library and song identification, announcements and session history.

## Build & run

Requires the .NET SDK (8 or newer). The projects target `net8.0` and roll forward to a newer runtime.

```bash
dotnet test                                   # 399 tests (parser, Bible, songs, voice pipeline, ...)
dotnet run --project src/HsmProjector.App     # start the app
dotnet publish src/HsmProjector.App -c Release -r win-x64 --self-contained false -o publish
```

## Layout

| Project | What it holds |
|---|---|
| `src/HsmProjector.Core` | All logic, no UI: `ReferenceParser`, `BibleService`, `SongService`, `SettingsService`, `ProjectionController`, `VoiceCoordinator` (dual pipeline), `SemanticDetectionService`, `SongIdentificationService`, fuzzy search |
| `src/HsmProjector.App` | WPF UI: control window + panels, display window, slide templates, NAudio microphone, Vosk and Azure speech engines |
| `tests/HsmProjector.Tests` | xUnit tests |
| `data/` | `kjv.json`, `verse-phrases.json`, `vosk-model/` (copied next to the exe on build) |

## How the Electron architecture maps over

| Electron | C# |
|---|---|
| IPC `project:*` channels | `ProjectionController` methods + `SlideChanged` event; the display window just subscribes |
| `electron-store` | JSON files in `%APPDATA%\HsmProjector` (`settings.json` always has `schemaVersion: 1`) |
| Vosk via Python child process | `Vosk` NuGet (native library, no Python) |
| Azure STT (JS SDK) | `Microsoft.CognitiveServices.Speech` |
| Web Speech API / Google STT | dropped (needed a browser) |
| Fuse.js | `FuzzyMatcher` (approximate substring match) |
| MediaRecorder / AudioContext | NAudio |

## Differences worth knowing

- **Phrase matching direction.** Offline verse detection looks for a *known phrase inside the transcript*;
  the JS version searched the transcript inside each phrase. Thresholds were kept (0.55 match / 0.75 to act).
- **Song ID audio.** Records WAV (44.1 kHz mono). ACRCloud gets the WAV; Shazam/RapidAPI gets base64 raw PCM
  as `text/plain` per its documented format. Neither has been exercised with real API keys yet.
- **Tier-3 lyrics** use Vosk without the Bible grammar (free vocabulary) instead of the Web Speech API.
- Letter-spacing on small caps labels is approximated with thin spaces (WPF has no tracking property).
- Fonts: EB Garamond / Inter are used if installed, otherwise Georgia / Segoe UI.

## Voice accuracy benchmark

`tools/VoiceBench` speaks hundreds of Bible references with Windows voices (clean / quiet / noisy, three speeds)
through the same Vosk + grammar + parser chain the app uses and reports accuracy and every failure.

```bash
dotnet run -c Release --project tools/VoiceBench -- "<vosk-model-dir>" 600 7          # accuracy run (samples, seed)
dotnet run -c Release --project tools/VoiceBench -- "<vosk-model-dir>" --books         # which of the 66 books are heard
```

Synthetic voices are easier than a real sanctuary — use the numbers to compare models and catch regressions,
not as a promise. Known limit of the bundled small model (`vosk-model-small-en-us-0.15`): its vocabulary lacks
*Philippians, Galatians, Colossians, Thessalonians, Habakkuk, Haggai, Zechariah* and mishears *Malachi*.
A larger model (e.g. `vosk-model-en-us-0.22-lgraph`) can be dropped into `data/` and selected in
Settings → "Vosk model folder"; re-run `--books` to confirm.

**Sound-alike fallback (`BookRescue`).** In scripture mode the Vosk engine also runs a second, free-vocabulary
recogniser on the same audio. If that transcript contains a word that *sounds like* a book the grammar can't
hear ("philippines 4 13", "gala tions 5 22", "the salon ians 4 13") **and a number follows it**, the rescued
reference replaces the grammar transcript. Matching is by consonant skeleton, so it is deliberately conservative;
the operator still confirms every detection. `--no-rescue` turns it off in the benchmark for comparison.

## Continuous integration (macOS / Windows / Linux)

`.github/workflows/ci.yml` builds and runs the xUnit tests for `HsmProjector.Core` on macOS (Apple Silicon), Windows and
Linux on every push and pull request, and checks that Core compiles for `osx-arm64` and `osx-x64`.
It runs on GitHub, so the project must be in a GitHub repository. The WPF app (`src/HsmProjector.App`) is Windows-only and is
not part of CI. Speech models (`data/vosk-model*`) are git-ignored; the tests do not need them.

## Cloud transcription (optional, off by default)

Settings → Cloud transcription: tick it, paste an API key (Groq by default; any server with the OpenAI
`audio/transcriptions` format works if you give its `https://` address), press **Test connection**, then **Save settings**.
Vosk still shows the live words; each finished phrase is then sent to the cloud. **What is said leaves the computer**, so
agree that with the church first. With no internet, a rejected key or a usage limit, the app says so and uses the local
Whisper (or basic captions), and goes back to the cloud when it can.

## Accurate captions (Whisper)

Put a Whisper model in `data/whisper/` (tested: `ggml-large-v3-turbo-q5_0.bin`, 574 MB, from huggingface.co/ggerganov/whisper.cpp;
not in git). The app then runs it on the graphics card through Vulkan, on top of Vosk — see `docs/ACCURACY.md` section 7. It needs a
dedicated graphics card; without one the app stays on Vosk.
