// VoiceBench — repeatable accuracy test for the spoken-reference pipeline.
//
// Synthesizes spoken Bible references with Windows voices (several voices/speeds, clean and noisy),
// runs them through the SAME Vosk + Bible-grammar + VoiceTextNormalizer + ReferenceParser chain the app uses,
// and reports how often the right verse comes out. Synthetic speech is easier than a real room, so
// treat the numbers as an upper bound / regression guard, not a promise.
//
// usage: VoiceBench <vosk-model-dir> [samples=400] [seed=1] [--no-grammar] [--csv out.csv]

using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using System.Text;
using System.Text.Json;
using HsmProjector.Core.Bible;
using HsmProjector.Core.Voice;
using HsmProjector.Core.Search;
using HsmProjector.Core.Services;
using HsmProjector.Core.Songs;
using Vosk;

var modelDir = args.Length > 0 ? args[0] : throw new ArgumentException("model dir required");
var samples = args.Length > 1 && int.TryParse(args[1], out var n) ? n : 400;
var seed = args.Length > 2 && int.TryParse(args[2], out var sd) ? sd : 1;
var useGrammar = !args.Contains("--no-grammar");
var useRescue = !args.Contains("--no-rescue");   // free-vocabulary second pass (BookRescue)
var csvPath = args.SkipWhile(a => a != "--csv").Skip(1).FirstOrDefault();

// --synth-session <folder> [count]: write a session folder (wav + session.json) from Windows voices — a stand-in for a
// real recording, used to test the replay path and as a regression fixture.
if (args.Contains("--synth-session"))
{
    var outDir = args.SkipWhile(a => a != "--synth-session").Skip(1).First();
    var bibleS = new BibleService();
    bibleS.LoadTranslationFromFile("kjv", Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "data", "kjv.json"));
    var prompts = AccuracyTest.BuildPrompts(bibleS, samples, seed);
    var sess = new AccuracySession { Device = "SAPI synthetic", Engine = "n/a", Model = "n/a" };
    Directory.CreateDirectory(outDir);
    var voicesS = new[] { "Microsoft David Desktop", "Microsoft Zira Desktop" };
    string[] phr = { "{0} chapter {1} verse {2}", "turn with me to {0} {1} {2}", "{0} {1} {2}", "{0} chapter {1} and verse {2}" };
    var r2 = new Random(seed);
    for (var i = 0; i < prompts.Count; i++)
    {
        var p = prompts[i].Expected;
        var spoken = ReferenceSpeech(bibleS, p);
        var file = $"{i + 1:00}_{p.Book}_{p.Chapter}_{p.Verse}.wav";
        using (var sy = new SpeechSynthesizer())
        {
            sy.SelectVoice(voicesS[r2.Next(voicesS.Length)]);
            sy.SetOutputToWaveFile(Path.Combine(outDir, file), new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
            sy.Speak(string.Format(phr[r2.Next(phr.Length)], spoken.Book, spoken.Chapter, spoken.VerseText));
        }
        sess.Items.Add(new AccuracyItem { Index = i + 1, File = file, Expected = prompts[i].Display, Book = p.Book, Chapter = p.Chapter, Verse = p.Verse, EndVerse = p.EndVerse });
    }
    sess.Save(outDir);
    Console.WriteLine($"wrote {sess.Items.Count} recordings to {outDir}");
    return;

    static (string Book, int Chapter, string VerseText) ReferenceSpeech(BibleService b, BibleRef r)
    {
        // "Romans" / "1 Corinthians" read the way a person says them
        var name = b.FormatReference(r.Book, 1, 1).Split(' ');   // e.g. ["1","Corinthians","1:1"]
        var book = string.Join(' ', name.Take(name.Length - 1))
            .Replace("1 ", "first ").Replace("2 ", "second ").Replace("3 ", "third ");
        return (book, r.Chapter, r.EndVerse is { } e ? $"{r.Verse} to {e}" : r.Verse.ToString());
    }
}

// --wavs <session folder>: replay recorded sessions (from the app's accuracy test) through THIS model and score them.
// Run it once per model to compare them on identical audio.
if (args.Contains("--wavs"))
{
    var dir = args.SkipWhile(a => a != "--wavs").Skip(1).First();
    var session = AccuracySession.Load(dir);
    var bibleW = new BibleService();
    bibleW.LoadTranslationFromFile("kjv", Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "data", "kjv.json"));
    Vosk.Vosk.SetLogLevel(-1);
    var wm = new Model(modelDir);
    var wgrammar = JsonSerializer.Serialize(BibleGrammar.Words);
    string Read(VoskRecognizer rec, byte[] pcm)
    {
        var sb = new StringBuilder();
        for (var off = 0; off < pcm.Length; off += 3200)
        {
            var len = Math.Min(3200, pcm.Length - off);
            if (rec.AcceptWaveform(pcm[off..(off + len)], len)) sb.Append(' ').Append(JsonDocument.Parse(rec.Result()).RootElement.GetProperty("text").GetString());
        }
        sb.Append(' ').Append(JsonDocument.Parse(rec.FinalResult()).RootElement.GetProperty("text").GetString());
        return sb.ToString().Replace("[unk]", "").Trim();
    }
    var replay = new AccuracySession { Device = session.Device, Engine = "Vosk replay", Model = Path.GetFileName(modelDir) };
    var sw2 = System.Diagnostics.Stopwatch.StartNew();
    foreach (var item in session.Items.Where(i => !i.Skipped))
    {
        var wav = File.ReadAllBytes(Path.Combine(dir, item.File));
        var pcm = wav[44..].Concat(new byte[32000]).ToArray();
        sw2.Restart();
        using var g = new VoskRecognizer(wm, 16000f, wgrammar);
        using var f = new VoskRecognizer(wm, 16000f);
        var heard = useRescue ? BookRescue.Merge(Read(g, pcm), Read(f, pcm)) : Read(g, pcm);
        sw2.Stop();
        var res = AccuracyTest.Score(item.ExpectedRef, heard, bibleW);
        replay.Items.Add(new AccuracyItem
        {
            Index = item.Index, File = item.File, Expected = item.Expected, Book = item.Book, Chapter = item.Chapter, Verse = item.Verse,
            EndVerse = item.EndVerse, Heard = heard, Got = res.Got is null ? "" : AccuracyTest.Format(res.Got, bibleW),
            Outcome = res.Outcome, RecognizeMs = (int)sw2.ElapsedMilliseconds,
        });
    }
    var recorded = session.Items.Where(i => !i.Skipped).ToList();
    Console.WriteLine($"Session {Path.GetFileName(dir)}  ·  mic: {session.Device}  ·  replayed with: {replay.Model}{(useRescue ? "" : "  (no rescue pass)")}");
    Console.WriteLine(replay.Summarize());
    if (recorded.Count > 0 && session.Engine != "n/a")        // synthetic sessions carry no in-app result
    {
        var then = recorded.Count(i => i.Outcome is AccuracyOutcome.Correct or AccuracyOutcome.Repaired);
        var now = replay.Items.Count(i => i.Outcome is AccuracyOutcome.Correct or AccuracyOutcome.Repaired);
        Console.WriteLine($"\nWhen recorded (in the app): {then}/{recorded.Count}    this replay: {now}/{recorded.Count}");
    }
    return;
}

if (args.Contains("--songs"))
{
    // Can the app find the right hymnal song from what it HEARS? Speaks hymnal lines (a text-to-speech voice, not singing),
    // transcribes them with free-vocabulary Vosk (what "Listen for lyrics" uses) and ranks songs with LyricSearchService.
    var pagesPath = Path.Combine(Environment.GetEnvironmentVariable("HSM_DATA") ?? Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "data"), "hymnal-pages.json");
    var hymnal = HymnalParser.Parse(HymnalImporter.LoadPages(pagesPath));
    var library = hymnal.Songs.Select(h => new Song { Id = h.Number.ToString(), Title = h.Title, Number = h.Number, Slides = SongService.ParseLyrics(h.RawLyrics) }).ToList();
    var search = new LyricSearchService();
    search.RebuildIndex(library);
    Console.WriteLine($"library: {library.Count} songs, {library.Sum(s => s.Slides.Count)} slides");

    Vosk.Vosk.SetLogLevel(-1);
    var sm = new Model(modelDir);
    var srng = new Random(seed);
    var svoices = new[] { "Microsoft David Desktop", "Microsoft Zira Desktop" };
    string SpeakAndHear(string text, string voice)
    {
        var wav = Path.Combine(Path.GetTempPath(), $"vb-s-{Environment.ProcessId}.wav");
        using (var sy = new SpeechSynthesizer())
        {
            sy.SelectVoice(voice);
            sy.SetOutputToWaveFile(wav, new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
            sy.Speak(text);
        }
        var pcm = File.ReadAllBytes(wav)[44..].Concat(new byte[16000]).ToArray();
        using var rec = new VoskRecognizer(sm, 16000f);
        var sb = new StringBuilder();
        for (var off = 0; off < pcm.Length; off += 3200)
        {
            var len = Math.Min(3200, pcm.Length - off);
            if (rec.AcceptWaveform(pcm[off..(off + len)], len)) sb.Append(' ').Append(JsonDocument.Parse(rec.Result()).RootElement.GetProperty("text").GetString());
        }
        sb.Append(' ').Append(JsonDocument.Parse(rec.FinalResult()).RootElement.GetProperty("text").GetString());
        return sb.ToString().Replace("[unk]", "").Trim();
    }

    var cases = library.SelectMany(s => s.Slides.Select((sl, i) => (Song: s, Slide: sl, Index: i))).OrderBy(_ => srng.Next()).Take(samples).ToList();
    var modes = new[] { ("whole slide", 99), ("first 2 lines", 2) };
    foreach (var (modeName, maxLines) in modes)
    {
        int top1 = 0, top3 = 0, total = 0, silent = 0;
        var misses = new List<string>();
        foreach (var c in cases)
        {
            var spoken = string.Join(". ", LyricSearchService.CleanForSearch(c.Slide.Text).Split((char)10).Select(l => l.Trim()).Where(l => l.Length > 0).Take(maxLines));
            var heard = SpeakAndHear(spoken.ToLowerInvariant(), svoices[srng.Next(svoices.Length)]);
            total++;
            if (heard.Length == 0) silent++;
            var ranked = search.MatchSlides(heard, 20).GroupBy(m => m.SongId).Select(g => g.First()).ToList();   // already best-first
            var rank = ranked.FindIndex(m => m.SongId == c.Song.Id);
            if (rank == 0) top1++;
            if (rank is >= 0 and < 3) top3++;
            if (rank != 0) misses.Add($"  #{c.Song.Number} {c.Song.Title} [{c.Slide.Label}] → rank {(rank < 0 ? "none" : (rank + 1).ToString())} ; got #{(ranked.Count > 0 ? ranked[0].SongTitle : "-")} ; heard: {heard}");
        }
        Console.WriteLine($"{Environment.NewLine}{modeName}: {total} tests — right song first {top1} ({100.0 * top1 / total:0}%), in top 3 {top3} ({100.0 * top3 / total:0}%), heard nothing {silent}");
        foreach (var m in misses.Take(12)) Console.WriteLine(m);
    }
    return;
}

// --session <folder> [--script <text file>]: replay a saved listening session (audio.wav + events.jsonl written by the app when
// "Save a recording and transcript" is on) through THIS model: what it transcribes, which verses it finds, and — if you read a
// known script — the word error rate of the live transcript and of this replay.
if (args.Contains("--session"))
{
    var folder = args.SkipWhile(a => a != "--session").Skip(1).First();
    var scriptPath = args.SkipWhile(a => a != "--script").Skip(1).FirstOrDefault();
    var wavBytes = File.ReadAllBytes(Path.Combine(folder, "audio.wav"));
    var pcmAll = wavBytes[44..];
    Console.WriteLine($"Session {Path.GetFileName(folder)}   audio {pcmAll.Length / 32000.0:0.0} s   replayed with {Path.GetFileName(modelDir)}\n");

    // What the app showed live
    var liveLines = new List<string>();
    var evPath = Path.Combine(folder, "events.jsonl");
    if (File.Exists(evPath))
        foreach (var line in File.ReadLines(evPath))
        {
            var el = JsonDocument.Parse(line).RootElement;
            if (el.GetProperty("kind").GetString() == "caption") liveLines.Add(el.GetProperty("text").GetString() ?? "");
        }
    Console.WriteLine("LIVE transcript (as it appeared in the app):");
    foreach (var l in liveLines) Console.WriteLine("   " + l);
    if (liveLines.Count == 0) Console.WriteLine("   (none saved)");

    // Replay: ordinary-speech recogniser for the transcript, Bible-grammar recogniser for references
    Vosk.Vosk.SetLogLevel(-1);
    var sm = new Model(modelDir);
    using var sFree = new VoskRecognizer(sm, 16000f);
    using var sGram = new VoskRecognizer(sm, 16000f, JsonSerializer.Serialize(BibleGrammar.Words));
    var sBible = new BibleService();
    sBible.LoadTranslationFromFile("kjv", Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "data", "kjv.json"));
    var sIndex = new BibleTextIndex(); sIndex.Build(sBible);
    var replayLines = new List<(double T, string Text)>();
    var gramText = new List<string>();
    var padded = pcmAll.Concat(new byte[32000]).ToArray();
    for (var off = 0; off < padded.Length; off += 3200)
    {
        var len = Math.Min(3200, padded.Length - off);
        var piece = padded[off..(off + len)];
        var t = (off + len) / 32000.0;
        if (sFree.AcceptWaveform(piece, len))
        { var x = JsonDocument.Parse(sFree.Result()).RootElement.GetProperty("text").GetString() ?? ""; if (x.Length > 0) replayLines.Add((t, x)); }
        if (sGram.AcceptWaveform(piece, len))
        { var x = JsonDocument.Parse(sGram.Result()).RootElement.GetProperty("text").GetString() ?? ""; if (x.Length > 0) gramText.Add(x.Replace("[unk]", "")); }
    }
    { var x = JsonDocument.Parse(sFree.FinalResult()).RootElement.GetProperty("text").GetString() ?? ""; if (x.Length > 0) replayLines.Add((padded.Length / 32000.0, x)); }
    { var x = JsonDocument.Parse(sGram.FinalResult()).RootElement.GetProperty("text").GetString() ?? ""; if (x.Length > 0) gramText.Add(x.Replace("[unk]", "")); }

    Console.WriteLine("\nREPLAY transcript (same audio, this model):");
    foreach (var (t, x) in replayLines) Console.WriteLine($"   [{(int)(t / 60):00}:{(int)(t % 60):00}] {x}");

    var found = new List<string>();
    foreach (var g in gramText)
        foreach (var r in VoiceTextNormalizer.ParseSpoken(g)) found.Add($"{sBible.FormatReference(r.Book, r.Chapter, r.Verse, r.EndVerse)}  (spoken reference)");
    foreach (var (t, x) in replayLines)
        if (sIndex.Match(x, 1, 0.75).FirstOrDefault() is { } q) found.Add($"{q.Reference}  (quote {q.Confidence:0.00}: “{x[..Math.Min(50, x.Length)]}…”)");
    Console.WriteLine("\nVerses found in the replay:");
    foreach (var f in found.Distinct()) Console.WriteLine("   " + f);
    if (found.Count == 0) Console.WriteLine("   (none)");

    if (scriptPath is not null)
    {
        var script = File.ReadAllText(scriptPath);
        var live = WordErrorRate.Compute(script, string.Join(' ', liveLines));
        var replay = WordErrorRate.Compute(script, string.Join(' ', replayLines.Select(r => r.Text)));
        Console.WriteLine($"\nAgainst the script ({live.ReferenceWords} words):");
        Console.WriteLine($"   live in the app : {100 * live.Accuracy,5:0.0}% of words right   (substituted {live.Substitutions}, missed {live.Deletions}, extra {live.Insertions})");
        Console.WriteLine($"   this replay     : {100 * replay.Accuracy,5:0.0}% of words right   (substituted {replay.Substitutions}, missed {replay.Deletions}, extra {replay.Insertions})");
    }
    return;
}

// --session-songs <session folder> [--at 12:30,41:05] [--len 12] [--identify]: work on song identification from a recording. For each
// "Mark song" moment (or --at time) it saves a clip you can listen to, shows what the lyric listener would hear and which
// library songs that matches (free, offline), and — only with --identify — sends the clip to ACRCloud/Shazam using the keys
// saved in the app (each clip is one request against your quota).
if (args.Contains("--session-songs"))
{
    var folder = args.SkipWhile(a => a != "--session-songs").Skip(1).First();
    var len = double.TryParse(args.SkipWhile(a => a != "--len").Skip(1).FirstOrDefault(), out var l) ? l : 12.0;
    var atArg = args.SkipWhile(a => a != "--at").Skip(1).FirstOrDefault();
    var identify = args.Contains("--identify");
    static double Seconds(string s) => s.Split(':').Aggregate(0.0, (total, part) => total * 60 + double.Parse(part, System.Globalization.CultureInfo.InvariantCulture));
    var points = atArg is not null
        ? atArg.Split(',').Select(a => new SessionMark(Seconds(a.Trim()), "at " + a.Trim())).ToList()
        : SessionReader.Marks(folder).ToList();
    if (points.Count == 0)
    {
        Console.WriteLine("No marks in this session. Press \"Mark song\" (M) while recording, or give times with --at 12:30,41:05");
        return;
    }
    var hq = File.Exists(Path.Combine(folder, "audio_hq.wav"));
    Console.WriteLine($"Session {Path.GetFileName(folder)}: {points.Count} point(s), {len:0} s clips from {(hq ? "audio_hq.wav (full quality)" : "audio.wav (speech quality only — song ID may do worse)")}");

    var songSettings = new SettingsService().Current;
    var songs = new SongService();
    var lyricSearch = new LyricSearchService(); lyricSearch.RebuildIndex(songs.List());
    var identifier = new SongIdentificationService();
    if (identify) Console.WriteLine($"Will send {points.Count} identification request(s) using your saved keys.");
    Vosk.Vosk.SetLogLevel(-1);
    var songModel = new Model(modelDir);
    var clipDir = Path.Combine(folder, "clips");
    Directory.CreateDirectory(clipDir);

    foreach (var p in points)
    {
        var stamp = $"{(int)(p.Seconds / 60):00}m{(int)(p.Seconds % 60):00}s";
        Console.WriteLine($"\n── {stamp}  ({p.Label})");
        var clip = SessionReader.Clip(folder, hq ? "audio_hq.wav" : "audio.wav", p.Seconds, len);
        var speech = SessionReader.Clip(folder, "audio.wav", p.Seconds, len);
        if (clip is null || speech is null) { Console.WriteLine("   past the end of the recording"); continue; }
        var clipPath = Path.Combine(clipDir, $"song_{stamp}.wav");
        File.WriteAllBytes(clipPath, clip);
        Console.WriteLine($"   clip: {clipPath}");

        using (var rec = new VoskRecognizer(songModel, 16000f))                      // what "Listen for lyrics" would hear
        {
            var pcm = speech[44..];
            var words = new StringBuilder();
            for (var off = 0; off < pcm.Length; off += 3200)
            {
                var got = Math.Min(3200, pcm.Length - off);
                if (rec.AcceptWaveform(pcm[off..(off + got)], got)) words.Append(' ').Append(JsonDocument.Parse(rec.Result()).RootElement.GetProperty("text").GetString());
            }
            words.Append(' ').Append(JsonDocument.Parse(rec.FinalResult()).RootElement.GetProperty("text").GetString());
            var heard = words.ToString().Trim();
            Console.WriteLine($"   lyrics heard: {(heard.Length == 0 ? "(nothing)" : heard)}");
            var matches = lyricSearch.MatchSlides(heard, 3);
            Console.WriteLine($"   library match: {(matches.Count == 0 ? $"none (library has {songs.Count} songs)" : string.Join("; ", matches.Select(m => $"{m.SongTitle} [{m.Label}] {m.Score:0.00}")))}");
        }
        if (identify)
        {
            var r = await identifier.IdentifyAsync(clip, songSettings, songs.List());
            Console.WriteLine(r.Found ? $"   identified: {r.Title} — {r.Artist} (tier {r.Tier}){(r.InLibrary ? ", in library" : "")}" : $"   not identified: {r.Notes}");
        }
    }
    if (!identify) Console.WriteLine("\nAdd --identify to also try ACRCloud / Shazam on these clips.");
    return;
}

// --paraphrase: does the quote/paraphrase detector work on SPEECH? Speaks Bible quotes and ordinary sermon talk, reads each
// with the Bible-grammar recogniser (what the live detector used to receive) and the free-vocabulary one, and runs the
// full-Bible quote index on both texts.
if (args.Contains("--paraphrase"))
{
    var bibleP = new BibleService();
    bibleP.LoadTranslationFromFile("kjv", Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "data", "kjv.json"));
    var index = new BibleTextIndex(); index.Build(bibleP);
    Vosk.Vosk.SetLogLevel(-1);
    var pm2 = new Model(modelDir);
    var pgrammar = JsonSerializer.Serialize(BibleGrammar.Words);
    (string Said, string Ref)[] quotes =
    {
        ("for god so loved the world that he gave his only begotten son", "John 3:16"),
        ("the lord is my shepherd i shall not want", "Psalm 23:1"),
        ("i can do all things through christ which strengtheneth me", "Philippians 4:13"),
        ("trust in the lord with all thine heart and lean not unto thine own understanding", "Proverbs 3:5"),
        ("be strong and of a good courage be not afraid neither be thou dismayed", "Joshua 1:9"),
        ("all things work together for good to them that love god", "Romans 8:28"),
        ("the lord is my light and my salvation whom shall i fear", "Psalm 27:1"),
        ("they that wait upon the lord shall renew their strength", "Isaiah 40:31"),
        ("now faith is the substance of things hoped for the evidence of things not seen", "Hebrews 11:1"),
        ("in the beginning god created the heaven and the earth", "Genesis 1:1"),
        ("seek ye first the kingdom of god and his righteousness", "Matthew 6:33"),
        ("for by grace are ye saved through faith and that not of yourselves it is the gift of god", "Ephesians 2:8"),
        ("brothers and sisters the bible says i can do all things through christ which strengtheneth me", "Philippians 4:13"),
        ("and so we remember that for god so loved the world that he gave his only begotten son", "John 3:16"),
    };
    string[] talk =
    {
        "please remember to park in the lower lot after service so the buses can get through",
        "the offering will be collected after the second hymn this morning and then we will have the announcements",
        "i want to thank everyone who helped with the food drive this week it was a great blessing",
        "god is good all the time and all the time god is good",
        "let us bow our heads and pray for our nation and our leaders and our families",
        "this morning we are going to talk about forgiveness and what it means for our families",
        "the love of god is greater than anything we face today and he will carry us through",
        "the lord has been good to us this year and we thank him for his blessings",
        "we are gathered here today to worship and to hear the word of god",
        "i remember when i was a young man and i went to my first church service with my father",
    };
    byte[] SayP(string text)
    {
        var path = Path.Combine(Path.GetTempPath(), $"vb-p-{Environment.ProcessId}.wav");
        using (var sy = new SpeechSynthesizer())
        {
            sy.SelectVoice("Microsoft David Desktop");
            sy.SetOutputToWaveFile(path, new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
            sy.Speak(text);
        }
        return File.ReadAllBytes(path)[44..].Concat(new byte[32000]).ToArray();
    }
    string Read(VoskRecognizer rec, byte[] pcm)
    {
        var sb = new StringBuilder();
        for (var off = 0; off < pcm.Length; off += 3200)
        {
            var len = Math.Min(3200, pcm.Length - off);
            if (rec.AcceptWaveform(pcm[off..(off + len)], len)) sb.Append(' ').Append(JsonDocument.Parse(rec.Result()).RootElement.GetProperty("text").GetString());
        }
        sb.Append(' ').Append(JsonDocument.Parse(rec.FinalResult()).RootElement.GetProperty("text").GetString());
        return sb.ToString().Replace("[unk]", "").Trim();
    }
    (string Ref, double Conf) Best(string text) { var m = index.Match(text, 1, 0).FirstOrDefault(); return m is null ? ("-", 0) : (m.Reference, m.Confidence); }

    int gHit = 0, fHit = 0, gFalse = 0, fFalse = 0;
    Console.WriteLine("QUOTES (should be detected at ≥ 0.75)");
    foreach (var (said, want) in quotes)
    {
        var pcm = SayP(said);
        using var g = new VoskRecognizer(pm2, 16000f, pgrammar);
        using var f = new VoskRecognizer(pm2, 16000f);
        var gt = Read(g, pcm); var ft = Read(f, pcm);
        var gb = Best(gt); var fb = Best(ft);
        var gOk = gb.Conf >= 0.75 && gb.Ref == want; var fOk = fb.Conf >= 0.75 && fb.Ref == want;
        if (gOk) gHit++; if (fOk) fHit++;
        Console.WriteLine($"  want {want,-17} grammar-text: {(gOk ? "HIT " : "miss")} {gb.Conf:0.00}  free-text: {(fOk ? "HIT " : "miss")} {fb.Conf:0.00}   free heard: “{ft}”");
        Console.WriteLine($"  {"",-22}grammar heard: “{gt}”");
    }
    Console.WriteLine("\nORDINARY TALK (should NOT be detected)");
    foreach (var said in talk)
    {
        var pcm = SayP(said);
        using var g = new VoskRecognizer(pm2, 16000f, pgrammar);
        using var f = new VoskRecognizer(pm2, 16000f);
        var gt = Read(g, pcm); var ft = Read(f, pcm);
        var gb = Best(gt); var fb = Best(ft);
        if (gb.Conf >= 0.75) gFalse++; if (fb.Conf >= 0.75) fFalse++;
        Console.WriteLine($"  grammar {gb.Conf:0.00} ({gb.Ref})   free {fb.Conf:0.00} ({fb.Ref})   “{said[..Math.Min(60, said.Length)]}…”");
    }
    Console.WriteLine($"\nWith the GRAMMAR transcript (what live detection used): quotes found {gHit}/{quotes.Length}, false alarms {gFalse}/{talk.Length}");
    Console.WriteLine($"With the FREE-VOCABULARY transcript:                    quotes found {fHit}/{quotes.Length}, false alarms {fFalse}/{talk.Length}");
    return;
}

if (args.Contains("--latency"))
{
    // How long after the speaker STOPS does the verse appear? Audio is fed in 100 ms chunks and time is read off the
    // audio clock (what the preacher would experience), comparing "wait for the engine's final result" with
    // PartialReferenceDetector at several stability windows.
    Vosk.Vosk.SetLogLevel(-1);
    var lm = new Model(modelDir);
    var lgrammar = JsonSerializer.Serialize(BibleGrammar.Words);
    var lrng = new Random(seed);
    var lbooks = new (string Spoken, string Key)[]
    {
        ("john","john"),("romans","romans"),("psalm","psalms"),("genesis","genesis"),("first corinthians","1corinthians"),
        ("isaiah","isaiah"),("matthew","matthew"),("jeremiah","jeremiah"),("proverbs","proverbs"),("hebrews","hebrews"),
        ("ephesians","ephesians"),("james","james"),("revelation","revelation"),("acts","acts"),("luke","luke"),
        ("mark","mark"),("joshua","joshua"),("second timothy","2timothy"),("exodus","exodus"),("first peter","1peter"),
    };
    var lverses = new[] { (3, 16), (8, 28), (23, 1), (4, 13), (6, 33), (1, 9), (12, 2), (5, 7), (10, 17), (2, 8), (46, 10), (11, 6), (29, 11), (40, 31) };
    var lvoices = new[] { "Microsoft David Desktop", "Microsoft Zira Desktop" };
    string[] ltemplates = { "{0} chapter {1} verse {2}", "turn with me to {0} {1} {2}", "{0} {1} {2}", "let us read {0} chapter {1} verse {2}" };
    var thresholds = new[] { 300, 500, 700, 1000 };
    var n2 = samples;
    var finalLat = new List<double>();
    var perT = thresholds.ToDictionary(t => t, _ => (Lat: new List<double>(), Right: 0, Wrong: 0, Missed: 0));
    var finalRight = 0;

    for (var i = 0; i < n2; i++)
    {
        var (spoken, key) = lbooks[lrng.Next(lbooks.Length)];
        var (c, v) = lverses[lrng.Next(lverses.Length)];
        var sentence = string.Format(ltemplates[lrng.Next(ltemplates.Length)], spoken, c, v);
        var voiceName = lvoices[lrng.Next(lvoices.Length)];
        var wavPath = Path.Combine(Path.GetTempPath(), $"vb-l-{Environment.ProcessId}.wav");
        using (var sy = new SpeechSynthesizer())
        {
            sy.SelectVoice(voiceName);
            sy.Rate = lrng.Next(0, 2);
            sy.SetOutputToWaveFile(wavPath, new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
            sy.Speak(sentence);
        }
        var speech = File.ReadAllBytes(wavPath)[44..];
        var speechEndMs = speech.Length / 32.0;                                   // 16 kHz × 2 bytes = 32 bytes/ms
        var pcm = speech.Concat(new byte[16000 * 2 * 2]).ToArray();              // 2 s of silence after the speaker stops

        using var lrec = new VoskRecognizer(lm, 16000f, lgrammar);
        var timeline = new List<(long Ms, string Text)>();
        double? finalAt = null;
        string finalText = "";
        for (var off = 0; off < pcm.Length; off += 3200)
        {
            var len = Math.Min(3200, pcm.Length - off);
            var ms = (long)((off + len) / 32.0);
            if (lrec.AcceptWaveform(pcm[off..(off + len)], len))
            {
                var t = JsonDocument.Parse(lrec.Result()).RootElement.GetProperty("text").GetString() ?? "";
                if (t.Length > 0 && finalAt is null) { finalAt = ms; finalText = t; }
                timeline.Add((ms, t));
            }
            else timeline.Add((ms, JsonDocument.Parse(lrec.PartialResult()).RootElement.GetProperty("partial").GetString() ?? ""));
        }

        var expected = new BibleRef(key, c, v);
        var parsedFinal = VoiceTextNormalizer.ParseSpoken(finalText.Replace("[unk]", "")).FirstOrDefault();
        if (finalAt is not null && parsedFinal == expected) { finalRight++; finalLat.Add(finalAt.Value - speechEndMs); }

        foreach (var th in thresholds)
        {
            var det = new PartialReferenceDetector(th);
            BibleRef? fired = null; long firedAt = 0;
            foreach (var (ms, text) in timeline)
            {
                var r = det.Update(text.Replace("[unk]", ""), ms);
                if (r is not null && fired is null) { fired = r; firedAt = ms; }      // the first thing it would show
            }
            var s = perT[th];
            if (fired is null) perT[th] = (s.Lat, s.Right, s.Wrong, s.Missed + 1);
            else if (fired == expected) { s.Lat.Add(firedAt - speechEndMs); perT[th] = (s.Lat, s.Right + 1, s.Wrong, s.Missed); }
            else perT[th] = (s.Lat, s.Right, s.Wrong + 1, s.Missed);
        }
        if ((i + 1) % 20 == 0) Console.Error.WriteLine($"  {i + 1}/{n2}…");
    }

    static string Pct(List<double> xs, double p) => xs.Count == 0 ? "   n/a" : $"{xs.OrderBy(x => x).ElementAt((int)Math.Min(xs.Count - 1, xs.Count * p)),6:0}";
    Console.WriteLine($"\nLatency = audio-clock ms from the END of speech to the verse appearing (lower is better), {n2} utterances");
    Console.WriteLine($"{"method",-26}{"median",8}{"p90",8}   right / wrong-first / never");
    Console.WriteLine($"{"wait for final result",-26}{Pct(finalLat, .5),8}{Pct(finalLat, .9),8}   {finalRight}/{n2} correct");
    foreach (var th in thresholds)
    {
        var s = perT[th];
        Console.WriteLine($"{$"early, stable {th} ms",-26}{Pct(s.Lat, .5),8}{Pct(s.Lat, .9),8}   {s.Right} / {s.Wrong} / {s.Missed}");
    }
    return;
}

if (args.Contains("--perf"))
{
    // Startup time + CPU cost of the live pipeline (grammar recogniser + free-vocabulary rescue pass).
    var proc = System.Diagnostics.Process.GetCurrentProcess();
    Vosk.Vosk.SetLogLevel(-1);
    var sw0 = System.Diagnostics.Stopwatch.StartNew();
    var pm = new Model(modelDir);
    var tModel = sw0.Elapsed.TotalSeconds;
    sw0.Restart();
    using var gRec = new VoskRecognizer(pm, 16000f, JsonSerializer.Serialize(BibleGrammar.Words));
    var tGrammar = sw0.Elapsed.TotalSeconds;
    sw0.Restart();
    using var fRec = new VoskRecognizer(pm, 16000f);
    var tFree = sw0.Elapsed.TotalSeconds;

    var wav = Path.Combine(Path.GetTempPath(), $"vb-perf-{Environment.ProcessId}.wav");
    using (var sy = new SpeechSynthesizer())
    {
        sy.SetOutputToWaveFile(wav, new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
        for (var k = 0; k < 6; k++)
            sy.Speak("Turn with me to John chapter three verse sixteen. For God so loved the world that he gave his only son. Also Romans chapter eight verse twenty eight.");
    }
    var audio = File.ReadAllBytes(wav)[44..];
    File.Delete(wav);
    var seconds = audio.Length / 32000.0;

    void Feed(bool grammar, bool free)
    {
        for (var off = 0; off < audio.Length; off += 3200)
        {
            var len = Math.Min(3200, audio.Length - off);
            var piece = audio[off..(off + len)];
            if (free) fRec.AcceptWaveform(piece, len);
            if (grammar) gRec.AcceptWaveform(piece, len);
        }
        if (grammar) gRec.FinalResult();
        if (free) fRec.FinalResult();
    }
    double Cpu(bool g, bool f)
    {
        proc.Refresh();
        var c0 = proc.TotalProcessorTime;
        Feed(g, f);
        proc.Refresh();
        return (proc.TotalProcessorTime - c0).TotalSeconds;
    }
    var cpuG = Cpu(true, false);
    var cpuBoth = Cpu(true, true);
    proc.Refresh();
    Console.WriteLine($"model load            {tModel,6:0.00} s");
    Console.WriteLine($"grammar recogniser    {tGrammar,6:0.00} s  (graph build)");
    Console.WriteLine($"free recogniser       {tFree,6:0.00} s");
    Console.WriteLine($"startup total         {tModel + tGrammar + tFree,6:0.00} s");
    Console.WriteLine($"audio fed             {seconds,6:0.0} s");
    Console.WriteLine($"CPU, grammar only     {cpuG,6:0.0} s  = {100 * cpuG / seconds,4:0}% of one core while speaking");
    Console.WriteLine($"CPU, grammar + free   {cpuBoth,6:0.0} s  = {100 * cpuBoth / seconds,4:0}% of one core while speaking");
    Console.WriteLine($"memory (working set)  {proc.WorkingSet64 / 1048576.0,6:0} MB");
    return;
}

// (spoken book, canonical key, chapter, verse, endVerse?)
var refs = new (string Spoken, string Book, int C, int V, int? E)[]
{
    ("john", "john", 3, 16, null), ("romans", "romans", 8, 28, 30), ("psalm", "psalms", 23, 1, 6),
    ("genesis", "genesis", 1, 1, 3), ("first corinthians", "1corinthians", 13, 4, 7), ("philippians", "philippians", 4, 13, null),
    ("second timothy", "2timothy", 3, 16, null), ("isaiah", "isaiah", 40, 31, null), ("matthew", "matthew", 6, 33, null),
    ("jeremiah", "jeremiah", 29, 11, null), ("proverbs", "proverbs", 3, 5, 6), ("hebrews", "hebrews", 11, 1, null),
    ("ephesians", "ephesians", 2, 8, 9), ("galatians", "galatians", 5, 22, 23), ("james", "james", 1, 5, null),
    ("revelation", "revelation", 21, 4, null), ("acts", "acts", 1, 8, null), ("luke", "luke", 15, 20, null),
    ("mark", "mark", 16, 15, null), ("joshua", "joshua", 1, 9, null), ("first peter", "1peter", 5, 7, null),
    ("second chronicles", "2chronicles", 7, 14, null), ("habakkuk", "habakkuk", 2, 3, null), ("deuteronomy", "deuteronomy", 31, 6, null),
    ("first john", "1john", 1, 9, null), ("third john", "3john", 1, 2, null), ("colossians", "colossians", 3, 23, null),
    ("psalm", "psalms", 119, 105, null), ("psalm", "psalms", 91, 1, 2), ("psalm", "psalms", 139, 14, null),
    ("psalm", "psalms", 46, 10, null), ("psalm", "psalms", 150, 6, null), ("exodus", "exodus", 14, 14, null),
    ("first samuel", "1samuel", 17, 47, null), ("second kings", "2kings", 6, 16, null), ("malachi", "malachi", 3, 10, null),
    ("zechariah", "zechariah", 4, 6, null), ("nehemiah", "nehemiah", 8, 10, null), ("lamentations", "lamentations", 3, 22, 23),
    ("ezekiel", "ezekiel", 36, 26, null), ("daniel", "daniel", 3, 17, null), ("micah", "micah", 6, 8, null),
    ("first thessalonians", "1thessalonians", 5, 16, 18), ("second corinthians", "2corinthians", 5, 17, null), ("titus", "titus", 2, 11, null),
};

string[] ones = { "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen" };
string[] tens = { "", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety" };
string Say(int x) =>
    x < 20 ? ones[x]
    : x < 100 ? tens[x / 10] + (x % 10 > 0 ? " " + ones[x % 10] : "")
    : ones[x / 100] + " hundred" + (x % 100 > 0 ? " and " + Say(x % 100) : "");

// Templates: (name, rangeOnly, builder)
var templates = new (string Name, bool RangeOnly, Func<(string B, string Book, int C, int V, int? E), string> Build)[]
{
    ("chapter-verse",  false, r => $"{r.B} chapter {Say(r.C)} verse {Say(r.V)}"),
    ("bare-numbers",   false, r => $"{r.B} {Say(r.C)} {Say(r.V)}"),
    ("sentence",       false, r => $"turn with me to {r.B} chapter {Say(r.C)} verse {Say(r.V)}"),
    ("book-of",        false, r => $"the book of {r.B} {Say(r.C)} verse {Say(r.V)}"),
    ("range-through",  true,  r => $"{r.B} {Say(r.C)} verses {Say(r.V)} through {Say(r.E!.Value)}"),
    ("range-to",       true,  r => $"{r.B} chapter {Say(r.C)} verse {Say(r.V)} to {Say(r.E!.Value)}"),
};


// ── --books mode: which of the 66 books does the recogniser actually hear? ─────────────────────────
if (args.Contains("--books"))
{
    var all = new (string Spoken, string Book)[]
    {
        ("genesis","genesis"),("exodus","exodus"),("leviticus","leviticus"),("numbers","numbers"),("deuteronomy","deuteronomy"),
        ("joshua","joshua"),("judges","judges"),("ruth","ruth"),("first samuel","1samuel"),("second samuel","2samuel"),
        ("first kings","1kings"),("second kings","2kings"),("first chronicles","1chronicles"),("second chronicles","2chronicles"),
        ("ezra","ezra"),("nehemiah","nehemiah"),("esther","esther"),("job","job"),("psalm","psalms"),("proverbs","proverbs"),
        ("ecclesiastes","ecclesiastes"),("song of solomon","songofsolomon"),("isaiah","isaiah"),("jeremiah","jeremiah"),
        ("lamentations","lamentations"),("ezekiel","ezekiel"),("daniel","daniel"),("hosea","hosea"),("joel","joel"),("amos","amos"),
        ("obadiah","obadiah"),("jonah","jonah"),("micah","micah"),("nahum","nahum"),("habakkuk","habakkuk"),("zephaniah","zephaniah"),
        ("haggai","haggai"),("zechariah","zechariah"),("malachi","malachi"),("matthew","matthew"),("mark","mark"),("luke","luke"),
        ("john","john"),("acts","acts"),("romans","romans"),("first corinthians","1corinthians"),("second corinthians","2corinthians"),
        ("galatians","galatians"),("ephesians","ephesians"),("philippians","philippians"),("colossians","colossians"),
        ("first thessalonians","1thessalonians"),("second thessalonians","2thessalonians"),("first timothy","1timothy"),
        ("second timothy","2timothy"),("titus","titus"),("philemon","philemon"),("hebrews","hebrews"),("james","james"),
        ("first peter","1peter"),("second peter","2peter"),("first john","1john"),("second john","2john"),("third john","3john"),
        ("jude","jude"),("revelation","revelation"),
    };
    Vosk.Vosk.SetLogLevel(-1);
    var bm = new Model(modelDir);
    var gj = JsonSerializer.Serialize(BibleGrammar.Words);
    string Recog(byte[] pcm, bool grammar)
    {
        pcm = pcm.Concat(new byte[16000]).ToArray();
        using var rec = grammar ? new VoskRecognizer(bm, 16000f, gj) : new VoskRecognizer(bm, 16000f);
        using var freeRec = grammar && useRescue ? new VoskRecognizer(bm, 16000f) : null;
        var sb = new StringBuilder();
        var fb = new StringBuilder();
        for (var off = 0; off < pcm.Length; off += 3200)
        {
            var len = Math.Min(3200, pcm.Length - off);
            var piece = pcm[off..(off + len)];
            if (freeRec is not null && freeRec.AcceptWaveform(piece, len)) fb.Append(' ').Append(JsonDocument.Parse(freeRec.Result()).RootElement.GetProperty("text").GetString());
            if (rec.AcceptWaveform(piece, len)) sb.Append(' ').Append(JsonDocument.Parse(rec.Result()).RootElement.GetProperty("text").GetString());
        }
        sb.Append(' ').Append(JsonDocument.Parse(rec.FinalResult()).RootElement.GetProperty("text").GetString());
        var g = sb.ToString().Replace("[unk]", "").Trim();
        if (freeRec is null) return g;
        fb.Append(' ').Append(JsonDocument.Parse(freeRec.FinalResult()).RootElement.GetProperty("text").GetString());
        return BookRescue.Merge(g, fb.ToString().Trim());
    }
    byte[] Syn(string text, string voice)
    {
        var path = Path.Combine(Path.GetTempPath(), $"vb-b-{Environment.ProcessId}.wav");
        using (var sy = new SpeechSynthesizer())
        {
            sy.SelectVoice(voice);
            sy.SetOutputToWaveFile(path, new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
            sy.Speak(text);
        }
        return File.ReadAllBytes(path)[44..];
    }
    var bvoices = new[] { "Microsoft David Desktop", "Microsoft Zira Desktop" };
    int gOk = 0, fOk = 0, total = 0;
    Console.WriteLine($"{"book",-20} grammar  free   (heard w/ grammar | heard free, David)");
    foreach (var (spoken, book) in all)
    {
        int g = 0, f = 0; string gh = "", fh = "";
        foreach (var v in bvoices)
        {
            var pcm = Syn($"{spoken} chapter three verse sixteen", v);
            var gt = Recog(pcm, true); var ft = Recog(pcm, false);
            if (v.Contains("David")) { gh = gt; fh = ft; }
            if (VoiceTextNormalizer.ParseSpoken(gt).FirstOrDefault()?.Book == book) g++;
            if (VoiceTextNormalizer.ParseSpoken(ft).FirstOrDefault()?.Book == book) f++;
        }
        gOk += g; fOk += f; total += 2;
        Console.WriteLine($"{spoken,-20} {g}/2      {f}/2    {gh} | {fh}");
    }
    Console.WriteLine($"{'\n'}BOOKS heard - grammar: {gOk}/{total} ({100.0 * gOk / total:0}%)   free vocabulary: {fOk}/{total} ({100.0 * fOk / total:0}%)");
    return;
}

var bible = new BibleService();
bible.LoadTranslationFromFile("kjv", Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "data", "kjv.json"));
var useRepair = !args.Contains("--no-repair");
var rng = new Random(seed);
var voices = new[] { "Microsoft David Desktop", "Microsoft Zira Desktop" };
var rates = new[] { -2, 0, 2 };
var conditions = new[] { "clean", "quiet", "noisy" };

Vosk.Vosk.SetLogLevel(-1);
var model = new Model(modelDir);
var grammarJson = JsonSerializer.Serialize(BibleGrammar.Words);

byte[] Synth(string text, string voice, int rate)
{
    var path = Path.Combine(Path.GetTempPath(), $"vb-{Environment.ProcessId}.wav");
    using (var s = new SpeechSynthesizer())
    {
        s.SelectVoice(voice);
        s.Rate = rate;
        s.SetOutputToWaveFile(path, new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
        s.Speak(text);
    }
    var all = File.ReadAllBytes(path);
    return all[44..];
}

byte[] Degrade(byte[] pcm, string cond)
{
    if (cond == "clean") return pcm;
    var gain = cond == "quiet" ? 0.25 : 0.8;
    var snrDb = cond == "quiet" ? 15.0 : 8.0;
    var samplesArr = new short[pcm.Length / 2];
    Buffer.BlockCopy(pcm, 0, samplesArr, 0, pcm.Length);
    var rms = Math.Sqrt(samplesArr.Select(x => (double)x * x).Average());
    var noiseRms = rms * gain / Math.Pow(10, snrDb / 20);
    var outB = new byte[pcm.Length];
    var o = new short[samplesArr.Length];
    for (var i = 0; i < o.Length; i++)
    {
        // Box-Muller gaussian noise
        var u1 = 1.0 - rng.NextDouble(); var u2 = rng.NextDouble();
        var g = Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
        o[i] = (short)Math.Clamp(samplesArr[i] * gain + g * noiseRms, short.MinValue, short.MaxValue);
    }
    Buffer.BlockCopy(o, 0, outB, 0, outB.Length);
    return outB;
}

var results = new List<(string Template, string Voice, int Rate, string Cond, string Said, string Heard, string Expected, string Got, bool Ok, double Ms)>();
var sw = new System.Diagnostics.Stopwatch();

for (var i = 0; i < samples; i++)
{
    var r = refs[rng.Next(refs.Length)];
    var tpls = templates.Where(t => !t.RangeOnly || r.E is not null).ToArray();
    var t = tpls[rng.Next(tpls.Length)];
    var voice = voices[rng.Next(voices.Length)];
    var rate = rates[rng.Next(rates.Length)];
    var cond = conditions[rng.Next(conditions.Length)];

    var said = t.Build(r);
    var pcm = Degrade(Synth(said, voice, rate), cond);
    pcm = pcm.Concat(new byte[16000]).ToArray(); // 0.5 s trailing silence

    sw.Restart();
    using var rec = useGrammar ? new VoskRecognizer(model, 16000f, grammarJson) : new VoskRecognizer(model, 16000f);
    using var freeRec = useGrammar && useRescue ? new VoskRecognizer(model, 16000f) : null;
    var heard = new StringBuilder();
    var freeHeard = new StringBuilder();
    for (var off = 0; off < pcm.Length; off += 3200)
    {
        var len = Math.Min(3200, pcm.Length - off);
        var piece = pcm[off..(off + len)];
        if (freeRec is not null && freeRec.AcceptWaveform(piece, len))
            freeHeard.Append(' ').Append(JsonDocument.Parse(freeRec.Result()).RootElement.GetProperty("text").GetString());
        if (rec.AcceptWaveform(piece, len))
            heard.Append(' ').Append(JsonDocument.Parse(rec.Result()).RootElement.GetProperty("text").GetString());
    }
    heard.Append(' ').Append(JsonDocument.Parse(rec.FinalResult()).RootElement.GetProperty("text").GetString());
    if (freeRec is not null) freeHeard.Append(' ').Append(JsonDocument.Parse(freeRec.FinalResult()).RootElement.GetProperty("text").GetString());
    sw.Stop();

    var text = heard.ToString().Replace("[unk]", "").Trim();
    if (freeRec is not null) text = BookRescue.Merge(text, freeHeard.ToString().Trim());
    var parsed = VoiceTextNormalizer.ParseSpoken(text).FirstOrDefault();
    if (parsed is not null && useRepair) parsed = RefRepair.Repair(parsed, bible, null, out _);
    var expected = new BibleRef(r.Book, r.C, r.V, r.E);
    // Single-verse templates carry no end verse; only range templates are expected to return one.
    if (!t.RangeOnly) expected = expected with { EndVerse = null };

    var ok = parsed == expected;
    string F(BibleRef? b) => b is null ? "(none)" : $"{b.Book} {b.Chapter}:{b.Verse}{(b.EndVerse is { } e ? "-" + e : "")}";
    results.Add((t.Name, voice.Replace("Microsoft ", "").Replace(" Desktop", ""), rate, cond, said, text, F(expected), F(parsed), ok, sw.Elapsed.TotalMilliseconds));
    if ((i + 1) % 50 == 0) Console.Error.WriteLine($"  {i + 1}/{samples}…");
}

void Table(string title, Func<(string Template, string Voice, int Rate, string Cond, string Said, string Heard, string Expected, string Got, bool Ok, double Ms), string> key)
{
    Console.WriteLine($"\n{title}");
    foreach (var g in results.GroupBy(key).OrderBy(g => g.Key))
        Console.WriteLine($"  {g.Key,-16} {g.Count(x => x.Ok),4}/{g.Count(),-4} {100.0 * g.Count(x => x.Ok) / g.Count(),5:0.0}%");
}

var okCount = results.Count(x => x.Ok);
Console.WriteLine($"\nGrammar: {(useGrammar ? "Bible grammar" : "none (free vocabulary)")}   samples: {results.Count}   seed: {seed}");
Console.WriteLine($"OVERALL: {okCount}/{results.Count} = {100.0 * okCount / results.Count:0.0}%");
Table("By template", x => x.Template);
Table("By condition", x => x.Cond);
Table("By voice", x => x.Voice);
Table("By speed", x => x.Rate.ToString());
Console.WriteLine($"\nRecognition time per utterance (ms): median {results.Select(x => x.Ms).OrderBy(x => x).ElementAt(results.Count / 2):0}, max {results.Max(x => x.Ms):0}");

Console.WriteLine("\nFAILURES (up to 40):");
foreach (var f in results.Where(x => !x.Ok).Take(40))
    Console.WriteLine($"  [{f.Template}/{f.Cond}] said: {f.Said}\n      heard: '{f.Heard}'\n      want {f.Expected}   got {f.Got}");

if (csvPath is not null)
    File.WriteAllLines(csvPath, new[] { "template,voice,rate,cond,said,heard,expected,got,ok" }
        .Concat(results.Select(x => $"{x.Template},{x.Voice},{x.Rate},{x.Cond},\"{x.Said}\",\"{x.Heard}\",{x.Expected},{x.Got},{x.Ok}")));
