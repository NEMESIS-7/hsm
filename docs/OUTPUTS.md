# Fitting into existing church systems — plan

Today the app has one output: a full-screen **Projection Display** window on a chosen monitor (HDMI to the projector).
Most churches also have a livestream/video chain (OBS, vMix, ATEM switchers, Resolume, …). This lists how the app
can feed those, what each needs, and the order I suggest.

## Options

| # | Feature | What it gives the church | Needs | Effort | Risk |
|---|---|---|---|---|---|
| 1 | **Browser-source output** — the app serves the live slide at `http://<this-pc>:PORT/` (with a transparent-background option) | OBS "Browser Source", vMix "Web Browser", any browser/TV on the same network (also a stage/confidence screen) | Nothing to install. No licence. | Small | Low |
| 2 | **Remote control API** (HTTP, and later OSC) — next/previous slide, blank, logo, project a verse or song by name | Stream Deck, Bitfocus Companion, a phone browser as a clicker, other software triggering slides | Nothing to install | Small | Low |
| 3 | **NDI output** — sends the slide as a video source on the network, optionally with transparency (lower-third) | OBS (obs-ndi), vMix, ATEM-based setups, Resolume, any NDI receiver | NDI runtime on the PC (free download from NDI; I found none installed here) + a third-party .NET wrapper; redistribution has licence terms to read before shipping | Medium | Medium — can't be tested here without the runtime |
| 4 | **Display modes** — full screen, lower-third (verse in a bar at the bottom over transparency), chroma-key green | Stream overlays, key/fill workflows | Pairs with 1 and 3 | Medium | Low |
| 5 | **Song import** — CCLI SongSelect text/USR, OpenSong, OpenLP, plain text folders | Move an existing library over instead of retyping | The church's existing files | Medium | Low |
| 6 | **More Bible translations** (ASV, WEB already supported by the loader; add the files) | Modern English and local-language translations | Licensed/public-domain data files | Small | Licensing for non-public-domain |
| 7 | **Stage / confidence monitor** — a second page for the preacher or band showing the next slide and notes | Preacher sees what's on screen without looking back | Built on option 1 | Small | Low |

## Suggested order

1. **Browser-source output (1)** — the quickest route into OBS/vMix and needs nothing installed.
2. **Remote control API (2)** — makes Stream Deck/Companion and phone control possible.
3. **Display modes (4)** — lower-third makes the browser output actually useful for a livestream.
4. **NDI (3)** — worth doing once we know the church's video chain uses it; it needs the runtime installed and I can only test it with it present.
5. **Song import (5)** — when the church tells us what they are moving from.

## Questions that decide the order

- What do they stream or switch with now — OBS, vMix, an ATEM, a hardware mixer, nothing?
- Is there a Stream Deck or a phone/tablet for control?
- Where is the sound/projector PC relative to the video PC (same machine or across a network)?
- What song library do they already have, and in which program?

---

## Status

**Built and checked** (options 1, 2 and the lower-third part of 4): the app can serve a web page and a control API.
Settings → *Network output*: turn it on, pick a port, and optionally allow other computers (then an access token is required
for control). It is **off by default**; with "other computers" off it only answers on this PC.

| URL | What |
|---|---|
| `http://localhost:8765/display` | live display (OBS Browser Source, vMix Web Browser, any browser) |
| `…/display?transparent=1` | transparent background (blank = nothing) |
| `…/display?transparent=1&mode=lowerthird` | verse/lyric in a bar at the bottom, for stream overlays |
| `…/api/state` | JSON of what is on screen |
| `…/api/next` `/api/prev` `/api/blank` `/api/logo` `/api/clear` | control (GET or POST) |
| `…/api/project?ref=John 3:16` | project a verse |
| `…/api/songs?q=grace` and `…/api/song/<id>/slide/1` | find and project a song slide |

Checked: 269 automated tests, plus the real app answering the API and a browser following slide changes live
(including a fade between verses and the lower-third layout).
Not yet checked: inside OBS or vMix themselves, from another computer on the network (firewall prompts), a Stream Deck.
Not built: NDI, stage/confidence page, song import.
