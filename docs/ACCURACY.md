# Voice accuracy test — how to run it and read it

Goal: find out how well the app understands **real** speakers on the **real** microphone setup, and compare models on
identical audio. Synthetic Windows voices are only an upper bound.

## 1. Record a session (in the app)

1. Set up the microphone the way it will be used on Sunday (sound-desk feed or the dedicated mic — see the setup notes in the chat/FLOW.md).
2. Turn voice detection **off**.
3. **Settings → Voice detection → "Run the voice accuracy test…"**.
4. A reference appears (e.g. *Romans 8:28*). Press **Space**, say it **the way the preacher normally would**, press **Space** again.
   The app reads the recording with the same chain as live listening and shows what it understood (✓ / ✗) and what the engine heard.
5. Repeat for the 50 prompts. Use **Skip** for anything awkward, **Redo** to re-record one.
   The list always includes the books the small model struggles with (Philippians, Galatians, Colossians, Thessalonians, Habakkuk, Haggai, Zechariah, Malachi) and ranges.

Tips: use **different speakers** (the people who actually preach), and do a second session **in the sanctuary with the sound system on**.
A different seed is used each session, so sessions have different prompts.

Everything is saved to `%APPDATA%\HsmProjector\accuracy\<date-time>\`: one `.wav` per reference plus `session.json`
(what was meant, what was heard, outcome, time). The window's last screen summarises the session and lists every miss.

## 2. Replay the recordings through any model

```bash
# the larger model
dotnet run -c Release --project tools/VoiceBench -- "data/vosk-model-lgraph/vosk-model-en-us-0.22-lgraph" --wavs "%APPDATA%\HsmProjector\accuracy\<session folder>"
# the small model, same audio
dotnet run -c Release --project tools/VoiceBench -- "data/vosk-model/vosk-model-small-en-us-0.15" --wavs "%APPDATA%\HsmProjector\accuracy\<session folder>"
```

It prints the headline accuracy, how the misses split, and each miss as *meant → understood, "what the engine heard"*.
Add `--no-rescue` to see the result without the sound-alike book fallback. Engines such as Azure or Whisper can be added
to the same replay later; the point is that every engine sees exactly the same recordings.

Make a stand-in session from Windows voices (to test the tooling, not for judging accuracy):

```bash
dotnet run -c Release --project tools/VoiceBench -- "<model dir>" 50 5 --synth-session "C:\temp\synth"
```

## 3. How to read the result

| Outcome | Meaning | What to do |
|---|---|---|
| Correct / Correct after repair | A hit | — |
| Right book, wrong verse | A number was misheard (not fixable by repair) | Look at *heard*; usually a number or "to"/"two" |
| Range end missed | Got the start verse, not the end | Often "to" heard as "two" |
| Wrong book | A different book was understood | Dangerous: it shows a wrong verse. Look at *heard* |
| Nothing understood | The engine heard no usable reference | Mic level, noise, accent, or a book the model can't hear |

Rule of thumb for deciding: *wrong book* and *wrong verse* matter more than *nothing understood*, because the operator
sees a wrong card instead of no card. Confirm-first mode catches them; auto-project does not.

## 4. What the synthetic checks have already found

Running a synthetic session through the replay found a real parser gap — "Romans chapter eight **and verse** twenty eight"
was not understood — plus "to" heard as "two" in ranges and "song solomon" for Song of Solomon. All three are fixed and tested.
Synthetic result (50 references, Windows voices): small model 86%, larger model 96%. Real voices will be lower; the
point of the real test is to find what synthetic voices cannot.

---

## 5. Live session test — recording vs transcription

The reference-reading test above scores *verses*. This one scores the *transcription itself*: it saves what the microphone heard
next to what the app wrote, so you can compare them, and replay the same audio through other models.

**Record**
1. **Settings → Voice detection → tick "Save a recording and transcript of each listening session"** and press **Save settings**.
   (Off by default: it stores what is said in the room — tell the people being recorded.)
2. Press **Start listening** on the Scripture tab, talk or run a service segment, press **Stop listening**.
   The microphone line then shows `Session saved: …\sessions\<date-time>`.

The folder holds:

| File | What |
|---|---|
| `audio.wav` | the microphone audio (16 kHz mono) — play it to hear what the app heard |
| `transcript.txt` | the live caption, phrase by phrase, with `[mm:ss]` times into `audio.wav`, and every verse the app detected |
| `events.jsonl` | the same, machine-readable |

**Compare by ear:** play `audio.wav` and read `transcript.txt` next to it — the times line up.

**Compare by numbers (read a script):** write the text you will read into a `.txt` file, read it aloud with listening on, then:

```bash
dotnet run -c Release --project tools/VoiceBench -- "<model dir>" --session "<session folder>" --script "<script.txt>"
```

It prints the live transcript, a replay of the same audio with the model you name, the verses found, and the percentage of words
right (substituted / missed / extra) for the live run and the replay. Run it once per model to compare them on identical audio.
(Without `--script` you still get both transcripts side by side.)

Checked on a recorded sentence (synthetic voice): the live caption and the replay each got 97% of 35 words right; the replay
found "Romans 8:28" (spoken reference) and "John 3:16" (quoted).

---

## 6. Recording a service for transcription **and** song ID

With "Save a recording and transcript" ticked, a listening session now keeps two audio tracks:

| File | Quality | Used for |
|---|---|---|
| `audio.wav` | 16 kHz mono (~115 MB per hour) | transcription — exactly what the speech recogniser heard |
| `audio_hq.wav` | 44.1 kHz mono (~320 MB per hour) | song identification, which needs full-quality audio |

**While recording:** when a song starts, press **★ Mark song** (or the **M** key on the Scripture tab). Each mark is written into
the transcript with its time. A song marked a few seconds late is fine; mark once the singing is under way.

**Afterwards:**

```bash
# transcription: replay the audio through a model (add --script file.txt to score a reading)
dotnet run -c Release --project tools/VoiceBench -- "<model dir>" --session "<session folder>"

# songs: for every mark, save a 12 s clip, show what the lyric listener hears and which library songs match (free, offline)
dotnet run -c Release --project tools/VoiceBench -- "<model dir>" --session-songs "<session folder>"

# the same, and also ask ACRCloud / Shazam with the keys saved in the app (one request per clip, counts against your quota)
dotnet run -c Release --project tools/VoiceBench -- "<model dir>" --session-songs "<session folder>" --identify
```

No marks? Give times instead: `--at 12:30,41:05`. Longer clips: `--len 15`. Clips are saved in the session's `clips/` folder so
you can listen to exactly what was sent.

(`--songs`, without "session-", is a different tool: it tests hymnal-line matching with a computer voice.)

Checked on a synthetic session (computer voice reading song words, test library): the mark produced a clip, the lyric listener
heard the line correctly and matched the right song. Real singing will be much harder than a reading voice, and no
identification request has been made with real keys from a recording yet.

---

## 7. Whisper (local) vs Vosk — first comparison

Model: `data/whisper/ggml-large-v3-turbo-q5_0.bin` (574,041,195 bytes, from huggingface.co/ggerganov/whisper.cpp; SHA-256
`394221709cd5ad1f40c46e6031ca61bce88931e6e088c188294c6d5a55ffa7e2` matched the publisher's). Library: Whisper.net 1.9.1,
Vulkan runtime. Tool: `tools/WhisperBench`.

```bash
dotnet run -c Release --project tools/WhisperBench -- "data/whisper/ggml-large-v3-turbo-q5_0.bin" "data/vosk-model-lgraph/vosk-model-en-us-0.22-lgraph" --gpu 1
# on a recorded session, optionally scored against the text that was read:
#   ... --gpu 1 --session "<session folder>" --script "<script.txt>"
```

**16 spoken sentences (197 words, 7 containing a verse reference), computer voices, measured on this laptop**

| Condition | Words right: Whisper | Vosk (larger model) | Verses: Whisper | Vosk (app chain) |
|---|---|---|---|---|
| clean | 99.5% | 92.4% | 7/7 | 5/7 |
| noisy (SNR 8 dB) | 96.4% | 90.4% | 7/7 | 4/7 |
| very noisy (SNR 3 dB) | 97.0% | 57.4% | 7/7 | 2/7 |

**Speed (time to process one phrase, mostly independent of its length)**

| Hardware | Time | Usable live? |
|---|---|---|
| NVIDIA GTX 1650 (`--gpu 1`) | 1.2–1.8 s | yes |
| AMD integrated graphics (`--gpu 0`) | about 4.8 s for a 6 s clip | marginal |
| Processor only, Ryzen 5 5600H (`--cpu`) | about 29 s for a 6 s clip | no |

**Cautions**
- Computer voices, not real speakers or a real room. Confirm on recorded sessions before trusting the numbers.
- Given pure silence Whisper wrote "Thank you." — the app must only send it audio that contains speech.
- Whisper works on whole phrases: text appears after a pause plus the processing time, not word by word as it does with Vosk.
- Device numbering matters: on this laptop device 0 is the AMD chip, device 1 the NVIDIA card.

### In the app

Whisper is now part of live listening (Settings → Voice detection → **Accurate captions with Whisper**, on by default when the
model file is present). Vosk still provides the live words and spoken references; each finished phrase (cut at a 0.6 s pause,
or every 12 s of non-stop sound) is then read by Whisper, which replaces the caption and feeds verse and quote detection.
A verse already shown for the phrase is not shown twice. If there is no usable graphics card, the model is missing, or the
computer can't keep up, the app says so and continues with Vosk alone.

Measured through the app's own engines with audio fed at real speed (computer voices, GTX 1650): captions **1.1–1.3 s after a
phrase ends**; spoken references within **0.2 s** (Vosk); a quotation with no reference about **2.5 s after its caption** (it
waits for a pause before matching). First start took **14 s** (loading the model, preparing the graphics card); the next start in
the same run took under 2 s.

---

## 8. First real recording: quiet audio was being thrown away (fixed with automatic gain)

A 70-minute recording was very quiet (loud speech around −40 to −46 dBFS; a good level is near −20; the first 10 minutes close
to silent). The speech detector in front of Whisper treats anything under about −49 dBFS as silence, so much of it never reached
Whisper: **25 %** of the audio at minute 16 and **59 %** at minute 35.

**Fix:** `AutoGain` boosts a quiet microphone (up to 30×, never clipping, held during silence) before both recognisers; with it
56 % and 84 % reach Whisper. Setting: *Boost a quiet microphone automatically* (on). Recordings keep the original audio.

**Measured on words that are known** — a reading of 1 Samuel 17:45–47 at minute 62 of that recording, share of the KJV words
recovered:

| Volume | Before | With automatic gain |
|---|---|---|
| as recorded | 78 % | 78 % |
| ×0.2 (weaker mic, simulated) | 2 % | 78 % |
| ×0.07 | 0 % | 78 % |

(The 78 % ceiling includes the reader's own departures from the text.) On the middle excerpt the transcript changed from mostly
nonsense to mostly sensible sentences; the faintest section (minute 16) stayed poor — gain cannot restore speech that is barely
there. Phrase-length settings made no clear difference on the known passage and were left unchanged.

```bash
dotnet run -c Release --project tools/WhisperBench -- "<whisper model>" "<vosk model>" --gpu 1 --file "<recording>" --stats
#   --full --out transcript.txt            transcribe a whole recording
#   --compare --at 960,2100 --len 90 --only A,H,R [--truth known.txt] [--attenuate 0.2]
```

## 9. Cloud transcription — compared with the laptop

Groq `whisper-large-v3` against the laptop (`large-v3-turbo`, with automatic gain), same excerpts of the 70-minute recording.

| 1 Samuel 17:45–47, known words recovered | |
|---|---|
| Laptop, as the app runs it | 78.1 % |
| Cloud, phrases cut as the app cuts them | 79.6 % |
| Cloud, whole excerpt at once | 80.3 % |

That is a tie in practice (one excerpt, 60 s). On the other excerpts, judged by reading them (no known text):

- **Minute 16** (very quiet): unusable from every version.
- **Minute 35**: broadly similar text. The cloud heard "Luke chapter 14" where the laptop produced nonsense; given the whole
  excerpt it also got verse 28 (the following words match Luke 14:28). Cut into phrases it said verse 16 and "chapter 40".
- The cloud took less than half the time over the three excerpts, from this connection on that day.

**Conclusion:** switching to the cloud does not fix this recording. The audio is the limit; try a closer microphone or a desk
feed before judging either.

Run it again (it **uploads** the excerpts) from a terminal that can see your saved key:

```
.	ools\WhisperBenchun-cloud-test.ps1 -Recording "<file>"
```

The excerpt times and the known passage in the script belong to the first recording; change them for another one.
Transcripts are written to `cloud-test\`.
