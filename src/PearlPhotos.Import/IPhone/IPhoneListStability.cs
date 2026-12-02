namespace PearlPhotos.Import;

/// <summary>
/// T140: an iPhone that gives the same number check after check doesn't hide its list for a moment (a "frozen list" gives
/// different numbers, or says it is short): what is missing is most likely kept only in iCloud ("Optimize iPhone Storage"),
/// and plugging in again won't change it. Kept per iPhone (its memory key) for as long as Pearl runs.
/// </summary>
public sealed class IPhoneListStability
{
    /// <summary>Complete checks in a row with the same number that make a list stable.</summary>
    public const int ChecksInARow = 2;

    private readonly Dictionary<string, State> states = new(StringComparer.Ordinal);

    /// <summary>A check read the whole iPhone: its files and objects. True when the list is stable now.</summary>
    public bool NoteCompleteCheck(string deviceKey, int files, int objects)
    {
        var state = Get(deviceKey);
        if (state.Last is { } last && Same(last.Files, files) && Same(last.Objects, objects))
        {
            state.InARow++;
        }
        else
        {
            state.InARow = 1;
        }

        state.Last = (files, objects);
        return IsStable(deviceKey);
    }

    /// <summary>The iPhone said its list was short (a frozen list): the numbers before don't count.</summary>
    public void NoteShortListing(string deviceKey)
    {
        var state = Get(deviceKey);
        state.InARow = 0;
        state.Last = null;
        state.Doubted = true;
    }

    /// <summary>
    /// The person looks for photos that aren't there: Scan again over a finished list, Check from scratch, or a frozen
    /// list's sign. Only then is iCloud named: an iPhone that simply gives the same number twice is just fine.
    /// </summary>
    public void NoteDoubt(string deviceKey) => Get(deviceKey).Doubted = true;

    public bool IsStable(string? deviceKey)
        => deviceKey is not null && states.TryGetValue(deviceKey, out var state) && state.InARow >= ChecksInARow;

    /// <summary>"Probably iCloud": the list is stable and the person was looking for more.</summary>
    public bool IsProbablyICloudLimited(string? deviceKey)
        => IsStable(deviceKey) && states[deviceKey!].Doubted;

    /// <summary>
    /// The same number: a photo or two taken or deleted between two checks (the tester's checks gave 648–653 files of
    /// 659–662 objects) is the same list. A frozen list misses tens or hundreds.
    /// </summary>
    public static bool Same(int a, int b) => Math.Abs(a - b) <= Math.Max(5, Math.Max(a, b) / 100);

    private State Get(string deviceKey)
    {
        if (!states.TryGetValue(deviceKey, out var state))
        {
            state = new State();
            states[deviceKey] = state;
        }

        return state;
    }

    private sealed class State
    {
        public (int Files, int Objects)? Last { get; set; }

        public int InARow { get; set; }

        public bool Doubted { get; set; }
    }
}
