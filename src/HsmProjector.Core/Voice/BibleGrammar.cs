namespace HsmProjector.Core.Voice;

/// <summary>
/// Vocabulary handed to the offline recogniser. Restricting a small model to these words
/// (plus [unk] for everything else) stops it hallucinating random words for "Habakkuk" or "twenty-eight".
/// </summary>
public static class BibleGrammar
{
    public static readonly string[] Words =
    {
        // OT books
        "genesis", "exodus", "leviticus", "numbers", "deuteronomy", "joshua", "judges", "ruth", "samuel", "kings",
        "chronicles", "ezra", "nehemiah", "esther", "job", "psalms", "psalm", "proverbs", "ecclesiastes", "song",
        "solomon", "songs", "isaiah", "jeremiah", "lamentations", "ezekiel", "daniel", "hosea", "joel", "amos",
        "obadiah", "jonah", "micah", "nahum", "habakkuk", "zephaniah", "haggai", "zechariah", "malachi",
        // NT books
        "matthew", "mark", "luke", "john", "acts", "romans", "corinthians", "galatians", "ephesians", "philippians",
        "colossians", "thessalonians", "timothy", "titus", "philemon", "hebrews", "james", "peter", "jude", "revelation",
        // ordinals / structure
        "first", "second", "third", "chapter", "verse", "verses", "and", "through", "to",
        // numbers
        "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve",
        "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen",
        "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety", "hundred",
        // everything else (filler, accents, the rest of the sentence)
        "[unk]",
    };
}
