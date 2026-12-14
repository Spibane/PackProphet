namespace PackProphet.Engine;

using PackProphet.Data;
using PackProphet.State;

/// <summary>
/// Whether an opening about to be logged has already been logged.
///
/// WHAT THIS IS FOR
/// ==================================================================================
/// The screenshot reader makes it easy to import the same picture twice — a folder chosen again,
/// a phone that hands over yesterday's shots along with today's, a batch retried after a browser
/// reload. Every one of those adds five cards to the collection and a row to the pack log that
/// records an opening that never happened, and neither is visible afterwards: the log says a pack
/// was opened and nothing in it says the picture was the same picture.
///
/// The app already knows enough to notice. A logged opening carries its pack and its cards, which
/// is exactly what a reading produces, so the two can simply be compared.
///
/// WHY IT WARNS AND DOES NOT REFUSE
/// ----------------------------------------------------------------------------------
/// Because a match is not proof. Two packs of the same booster really can come out with the same
/// five cards: the three common slots draw from a pool in the low tens, and over a few hundred
/// packs of one booster the birthday arithmetic puts a genuine repeat at percentage points rather
/// than at nothing. Refusing it would make the app deny an event the user watched happen, with no
/// way to overrule it, and the wrong answer would be permanent and silent.
///
/// A warning has the opposite failure: the user reads a sentence naming the date the earlier one
/// was logged, and settles in a second the one thing this code cannot — whether they were there.
///
/// WHAT IT DELIBERATELY DOES NOT DO
/// ----------------------------------------------------------------------------------
/// It does not fingerprint the image. Pixels would catch a re-upload of the same file and miss a
/// re-crop, a re-compression or a second screenshot of the same still screen, and would need a
/// store of hashes that has to be synced, migrated and pruned. The cards are the evidence that
/// survives all of that, and they are already in the save.
///
/// It has no time window either. A duplicate found six weeks later is still a duplicate, and a
/// window only decides which ones go unmentioned. The date is reported instead, which is the part
/// a person needs to judge it — "logged four minutes ago" and "logged in March" are the same match
/// and very different news.
/// </summary>
public static class RepeatOpenings
{
    /// <summary>
    /// What makes two openings the same: one booster, and one multiset of cards.
    ///
    /// Order-insensitive, because it is not evidence. The reader walks a screenshot's slots left
    /// to right and a crop that shifts a row would reorder them without changing what came out of
    /// the pack. Duplicates are kept — a pack with two of a card is not a pack with one.
    /// </summary>
    public static string Fingerprint(string set, string pack, IEnumerable<string> ownershipKeys) =>
        string.Join(
            "\u0000",
            [set, pack, .. ownershipKeys.OrderBy(k => k, StringComparer.Ordinal)]);

    /// <inheritdoc cref="Fingerprint(string, string, IEnumerable{string})"/>
    public static string Fingerprint(PackOpenEvent opening) =>
        Fingerprint(opening.Set, opening.Pack, opening.OwnershipKeys);

    /// <summary>
    /// The most recent logged opening that this one would repeat, or null if there is none.
    ///
    /// The most recent rather than the first, because the message names a date and the useful date
    /// is the nearest one: "you logged this an hour ago" is the sentence that identifies the
    /// import the user is probably repeating.
    /// </summary>
    /// <param name="packKey">A pack key, "set:pack", as the identifier and the picker both use.</param>
    public static PackOpenEvent? Match(
        IEnumerable<PackOpenEvent> log, string packKey, IEnumerable<string> ownershipKeys)
    {
        if (CardIndex.SplitPackKey(packKey) is not var (set, pack)) return null;

        var want = Fingerprint(set, pack, ownershipKeys);

        PackOpenEvent? best = null;
        foreach (var opening in log)
            if (Fingerprint(opening) == want && (best is null || opening.At > best.At))
                best = opening;

        return best;
    }
}
