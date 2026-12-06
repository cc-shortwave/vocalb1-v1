namespace VocalB1.Core.Models;

/// <summary>
/// Applies word/unit objects onto a track by position: units take the existing notes in beat order,
/// extra units are appended after the last note, and surplus notes are dropped from the tail. Also
/// handles rest conversion and synchronization with segments edited outside the lyric bar.
/// </summary>
public static class LyricPhraseComposer
{
    /// <summary>Outcome of a text commit, counted per pronunciation unit.</summary>
    public sealed record ApplyResult(int Reused, int Added, int Removed);

    /// <summary>
    /// Applies a parsed lyric onto a track. Lyric units map onto the existing notes in beat order:
    /// with an equal count every note stays exactly as it is (only the text and sample change), extra
    /// units are appended after the last note with the default unit length and pitch, and notes beyond
    /// the last unit are removed from the tail. Appended units never depend on the old layout.
    /// </summary>
    public static ApplyResult Apply(
        LyricPhrase phrase,
        IReadOnlyList<LyricWord> template,
        LyricDocument track,
        double defaultUnitBeats,
        double defaultTransitionFrames,
        string defaultPitch)
    {
        ArgumentNullException.ThrowIfNull(phrase);
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(track);

        var slots = track.Segments.OrderBy(s => s.BeatStart).ToList();
        // Appended units continue after the last existing note; the old layout decides nothing else.
        var cursor = slots.Count > 0 ? slots.Max(s => s.BeatEnd) : 1.0;

        var rebuilt = new List<LyricWord>(template.Count);
        var reused = 0;
        var added = 0;
        var removed = 0;
        var index = 0;

        foreach (var templateWord in template)
        {
            var word = new LyricWord { Surface = templateWord.Surface };

            foreach (var source in templateWord.Units)
            {
                LyricUnit unit;
                if (index < slots.Count)
                {
                    var slot = slots[index];
                    unit = CopyUnit(source, slot.BeatStart, Math.Max(0.01, slot.BeatEnd - slot.BeatStart));

                    if (unit.IsRest)
                    {
                        // A rest keeps the slot's beat span: the note there is muted.
                        RemoveSegment(slot, track);
                        removed++;
                    }
                    else
                    {
                        unit.SegmentId = slot.Id;
                        // Per-note overrides belong to the note, not to the syllable: keep them.
                        unit.Vowel = slot.Vowel;
                        unit.FormantHz = slot.FormantHz?.ToArray();
                        unit.FormantBandwidthHz = slot.FormantBandwidthHz?.ToArray();
                        unit.FormantGainDb = slot.FormantGainDb?.ToArray();
                        unit.PreferAbsoluteAudio = slot.PreferAbsoluteAudio;
                        ApplyLyricOnly(slot, unit);
                        reused++;
                    }
                }
                else
                {
                    unit = CopyUnit(source, cursor, defaultUnitBeats);
                    if (!unit.IsRest)
                    {
                        AddSegmentForUnit(track, unit, cursor, defaultUnitBeats,
                            defaultTransitionFrames, defaultPitch);
                        added++;
                    }

                    cursor += defaultUnitBeats;
                }

                word.Units.Add(unit);
                index++;
            }

            rebuilt.Add(word);
        }

        for (; index < slots.Count; index++)
        {
            RemoveSegment(slots[index], track);
            removed++;
        }

        phrase.Words.Clear();
        phrase.Words.AddRange(rebuilt);
        track.Segments.Sort((a, b) => a.BeatStart.CompareTo(b.BeatStart));
        return new ApplyResult(reused, added, removed);
    }

    /// <summary>
    /// Converts every pronunciation unit of a word into a rest of the same beat span and removes its
    /// segments. The original text stays in <see cref="LyricUnit.Text"/> for the detail tooltip.
    /// </summary>
    public static void MuteWord(LyricPhrase phrase, LyricWord word, LyricDocument track)
    {
        ArgumentNullException.ThrowIfNull(phrase);
        ArgumentNullException.ThrowIfNull(word);
        ArgumentNullException.ThrowIfNull(track);

        foreach (var unit in word.Units)
        {
            if (unit.IsRest)
                continue;

            RemoveSegment(unit, track);
            unit.IsRest = true;
            unit.Audio = string.Empty;
            unit.Display = "休止";
        }
    }

    /// <summary>
    /// Removes a rest word from the phrase. When <paramref name="pullFollowing"/> is true, the words
    /// after it are moved left by its span so the strip stays contiguous.
    /// </summary>
    public static void RemoveWord(LyricPhrase phrase, LyricWord word, LyricDocument track, bool pullFollowing)
    {
        ArgumentNullException.ThrowIfNull(phrase);
        ArgumentNullException.ThrowIfNull(word);
        ArgumentNullException.ThrowIfNull(track);

        var length = word.BeatEnd - word.BeatStart;
        var index = phrase.Words.IndexOf(word);
        RemoveWordSegments(word, track);
        phrase.Words.Remove(word);

        if (!pullFollowing || index < 0 || length <= 0)
            return;

        for (var i = index; i < phrase.Words.Count; i++)
            ShiftWord(phrase.Words[i], -length, track);
    }

    /// <summary>
    /// Keeps the phrase consistent with the track after edits made outside the lyric bar:
    /// deleted segments drop their unit, moved/resized segments update their unit's timing, changed
    /// sample or lyric text updates the unit, and segments not yet represented gain a word object.
    /// Returns the number of changes.
    /// </summary>
    public static int SyncWithSegments(LyricPhrase phrase, LyricDocument track)
    {
        ArgumentNullException.ThrowIfNull(phrase);
        ArgumentNullException.ThrowIfNull(track);

        var changes = 0;
        var segmentsById = new Dictionary<string, VoiceSegment>();
        foreach (var segment in track.Segments)
            segmentsById[segment.Id] = segment;

        var deleted = new List<LyricUnit>();

        foreach (var word in phrase.Words)
        {
            var surfaceBefore = string.Concat(word.Units.Select(u => u.Text));
            var textChanged = false;

            foreach (var unit in word.Units)
            {
                if (unit.IsRest)
                    continue;

                if (unit.SegmentId is not string id || !segmentsById.TryGetValue(id, out var segment))
                {
                    // Deleted outside the lyric bar: the unit disappears with its segment.
                    deleted.Add(unit);
                    changes++;
                    continue;
                }

                var length = Math.Max(0.01, segment.BeatEnd - segment.BeatStart);
                if (Math.Abs(unit.BeatStart - segment.BeatStart) > 1e-9
                    || Math.Abs(unit.Length - length) > 1e-9)
                {
                    unit.BeatStart = segment.BeatStart;
                    unit.Length = length;
                    changes++;
                }

                if (!string.Equals(unit.Audio, segment.Audio, StringComparison.Ordinal))
                {
                    unit.Audio = segment.Audio;
                    unit.Display = LyricPhrase.SampleLabel(segment.Audio);
                    changes++;
                }

                var text = segment.Lyric;
                if (!string.IsNullOrEmpty(text) && !string.Equals(unit.Text, text, StringComparison.Ordinal))
                {
                    unit.Text = text;
                    textChanged = true;
                    changes++;
                }
            }

            // A one-unit word follows its note directly; kana surfaces (already the concatenation of
            // their units) keep following too, while kanji surfaces stay untouched.
            if (textChanged
                && (word.Units.Count == 1 || string.Equals(word.Surface, surfaceBefore, StringComparison.Ordinal)))
            {
                word.Surface = string.Concat(word.Units.Select(u => u.Text));
            }
        }

        if (deleted.Count > 0)
        {
            foreach (var unit in deleted)
            foreach (var word in phrase.Words)
                word.Units.Remove(unit);
            phrase.Words.RemoveAll(w => w.Units.Count == 0);
        }

        var referenced = new HashSet<string>(StringComparer.Ordinal);
        foreach (var word in phrase.Words)
        foreach (var unit in word.Units)
        {
            if (!unit.IsRest && unit.SegmentId is { } id)
                referenced.Add(id);
        }

        foreach (var segment in track.Segments.OrderBy(s => s.BeatStart))
        {
            if (referenced.Contains(segment.Id))
                continue;

            var word = LyricPhrase.WordFromSegment(segment);
            var index = phrase.Words.FindIndex(w => w.BeatStart > word.BeatStart + 1e-9);
            if (index < 0)
                phrase.Words.Add(word);
            else
                phrase.Words.Insert(index, word);

            referenced.Add(segment.Id);
            changes++;
        }

        return changes;
    }

    /// <summary>Copies a template unit onto the given beat slot; the slot geometry always wins.</summary>
    private static LyricUnit CopyUnit(LyricUnit source, double beatStart, double length) => new()
    {
        Text = source.Text,
        Audio = source.Audio,
        Display = source.Display,
        SrcPitch = source.SrcPitch,
        KeepUnvoicedHead = source.KeepUnvoicedHead,
        IsRest = source.IsRest,
        BeatStart = beatStart,
        Length = length,
        Vowel = source.Vowel,
        FormantHz = source.FormantHz?.ToArray(),
        FormantBandwidthHz = source.FormantBandwidthHz?.ToArray(),
        FormantGainDb = source.FormantGainDb?.ToArray(),
        Phoneme = source.Phoneme,
        PreferAbsoluteAudio = source.PreferAbsoluteAudio,
    };

    /// <summary>Creates a new segment for a voiced unit and binds it back onto the unit.</summary>
    private static void AddSegmentForUnit(
        LyricDocument track,
        LyricUnit unit,
        double start,
        double length,
        double transitionFrames,
        string defaultPitch)
    {
        var segment = new VoiceSegment
        {
            Audio = unit.Audio,
            SrcPitch = unit.SrcPitch,
            DstPitch = defaultPitch,
            BeatStart = start,
            BeatEnd = start + length,
            Transition = track.Segments.Any(s => s.BeatEnd <= start + 1e-9)
                ? transitionFrames
                : 0,
            KeepUnvoicedHead = unit.KeepUnvoicedHead,
            LyricOverride = unit.Text,
            Phoneme = unit.Phoneme,
            Vowel = unit.Vowel,
            FormantHz = unit.FormantHz?.ToArray(),
            FormantBandwidthHz = unit.FormantBandwidthHz?.ToArray(),
            FormantGainDb = unit.FormantGainDb?.ToArray(),
            PreferAbsoluteAudio = unit.PreferAbsoluteAudio,
        };
        track.Segments.Add(segment);
        track.AddPitchAnchor(segment);
        unit.SegmentId = segment.Id;
        unit.BeatStart = start;
        unit.Length = length;
    }

    /// <summary>
    /// Swaps only the syllable of an existing note (sample, source pitch and lyric text). Timing, pitch,
    /// pitch curve and the per-note formant/vowel overrides are left exactly as they were.
    /// </summary>
    private static void ApplyLyricOnly(VoiceSegment segment, LyricUnit unit)
    {
        segment.Audio = unit.Audio;
        segment.SrcPitch = unit.SrcPitch;
        segment.KeepUnvoicedHead = unit.KeepUnvoicedHead;
        segment.LyricOverride = unit.Text;
        segment.Phoneme = unit.Phoneme;
    }

    private static void RemoveSegment(VoiceSegment segment, LyricDocument track)
    {
        track.PitchRaster?.ClearRange(segment.BeatStart, segment.BeatEnd);
        track.Segments.RemoveAll(s => s.Id == segment.Id);
        track.PitchLine.RemoveAll(p => p.SegmentId == segment.Id);
    }

    private static void RemoveSegment(LyricUnit unit, LyricDocument track)
    {
        if (unit.SegmentId is not string id)
            return;

        var segment = track.Segments.FirstOrDefault(s => s.Id == id);
        if (segment is not null)
            RemoveSegment(segment, track);

        unit.SegmentId = null;
    }

    private static void RemoveWordSegments(LyricWord word, LyricDocument track)
    {
        foreach (var unit in word.Units)
        {
            RemoveSegment(unit, track);
            unit.SegmentId = null;
        }
    }

    private static void ShiftWord(LyricWord word, double delta, LyricDocument track)
    {
        if (Math.Abs(delta) < 1e-12)
            return;

        foreach (var unit in word.Units)
        {
            unit.BeatStart += delta;

            if (unit.SegmentId is not string id)
                continue;

            var segment = track.Segments.FirstOrDefault(s => s.Id == id);
            if (segment is null)
                continue;

            segment.BeatStart += delta;
            segment.BeatEnd += delta;
            track.PitchRaster?.ShiftRange(segment.BeatStart - delta, segment.BeatEnd - delta, delta);
            foreach (var point in track.PitchLine)
            {
                if (point.SegmentId == id)
                    point.Beat += delta;
            }
        }
    }
}
