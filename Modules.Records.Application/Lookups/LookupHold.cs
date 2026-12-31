using System.Collections.Concurrent;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Lookups;

namespace Modules.Records.Application.Lookups;

/// <summary>Whom the answers of a lookup are held for (roadmap 1G.1, D12): the person, in the session and the agency they asked in. Nobody else, another session of theirs included.</summary>
public sealed record LookupOwner(Guid UserId, string SessionId, Guid AgencyId);

/// <summary>The clocks that are no setting (D12, D25).</summary>
public static class LookupClocks
{
    /// <summary>How long the switch has to take an ask before we say that we do not know whether it did.</summary>
    public static readonly TimeSpan Taken = TimeSpan.FromSeconds(10);

    /// <summary>The longest answers are ever held, counted from the ask.</summary>
    public static readonly TimeSpan LongestHold = TimeSpan.FromMinutes(60);

    /// <summary>How long after the ask something may still come and be noted (D35): past the longest hold, so that what comes after it is.</summary>
    public static readonly TimeSpan Listening = TimeSpan.FromMinutes(90);

    /// <summary>The longest one read waits for something to change.</summary>
    public static readonly TimeSpan LongestRead = TimeSpan.FromSeconds(25);
}

/// <summary>One answer as it is held.</summary>
/// <param name="Number">Its place among the lookup's answers, from 1, in the order they came.</param>
/// <param name="Class">What it is held to (D13), from the files it came from.</param>
/// <param name="Files">The listed files it came from; empty for an answer whose file is on no list or was not said.</param>
/// <param name="Late">It came after its source's time was up, or after we said that we did not know whether the search was made (D25).</param>
public sealed record HeldAnswer(
    int Number, LookupReading Reading, LookupAnswerClass Class, IReadOnlyList<LookupFile> Files, string Text, IReadOnlyList<LookupAnswerField> Fields, DateTime ReceivedAtUtc,
    bool Late)
{
    public override string ToString() => $"(answer {Number})";
}

/// <summary>One source as it stands, for the person who asked.</summary>
public sealed record HeldSource(string Key, string Name, LookupSourceState State, DateTime? EndedAtUtc, IReadOnlyList<HeldAnswer> Answers);

/// <summary>The lookup as it stands, for the person who asked.</summary>
/// <param name="Version">Rises with each change, so a reader can wait for the next one.</param>
/// <param name="Waiting">Whether a source is still waited for.</param>
/// <param name="HeldUntilUtc">When the answers go; null while a source is waited for.</param>
/// <param name="StateReason">The switch's own words where it refused the ask as it was written.</param>
public sealed record HeldView(int Version, LookupOutcome Outcome, bool Waiting, DateTime? HeldUntilUtc, string? StateReason, IReadOnlyList<HeldSource> Sources)
{
    public override string ToString() => $"(version {Version})";
}

/// <summary>What the log is to say of a lookup now: no answer, no count and no reading (D11).</summary>
public sealed record LookupFacts(int Revision, LookupOutcome Outcome, DateTime? EndedAtUtc, IReadOnlyList<LookupSourceFacts> Sources);

public sealed record LookupSourceFacts(string Key, string Name, LookupSourceState State, DateTime? EndedAtUtc, DateTime? ArrivedAfterUtc);

/// <summary>
/// One lookup in memory from just before it is sent (D12, D25): its clocks, how each source stands, and the answers while they are held. Thread-safe. The answers are nowhere
/// else: <see cref="Drop"/> lets go of them, and what comes afterwards is noted by its time and discarded unread (D35).
/// </summary>
public sealed class HeldLookup
{
    private readonly Lock _gate = new();
    private readonly List<Source> _sources;
    private readonly StateProfile _state;
    private readonly TimeSpan _wait;
    private readonly TimeSpan _answerTime;
    private TaskCompletionSource _changed = NewSignal();
    private LookupOutcome _outcome = LookupOutcome.Asked;
    private DateTime? _endedAtUtc;
    private DateTime? _waitEndedAtUtc;
    private DateTime? _lastAnswerAtUtc;
    private string? _stateReason;
    private bool _handedOver;
    private bool _taken;
    private bool _dropped;
    private int _answers;
    private int _version = 1;
    private int _revision = 1;
    private int _kept;

    public HeldLookup(
        Guid id, Guid jurisdictionId, LookupOwner owner, LookupKind kind, StateProfile state, DateTime askedAtUtc, TimeSpan wait, TimeSpan answerTime,
        IReadOnlyList<LookupSourceName> sources)
    {
        (Id, JurisdictionId, Owner, Kind, AskedAtUtc) = (id, jurisdictionId, owner, kind, askedAtUtc);
        (_state, _wait, _answerTime) = (state, wait, answerTime);
        _sources = sources.Select(s => new Source(s.Key, s.Name)).ToList();
        HandedOverAtUtc = askedAtUtc;
    }

    public Guid Id { get; }
    public Guid JurisdictionId { get; }
    public LookupOwner Owner { get; }
    public LookupKind Kind { get; }
    public DateTime AskedAtUtc { get; }

    /// <summary>When it was given to the connector; the clocks of D25 run from it, and none runs before: until then nothing was asked, however long the log takes.</summary>
    public DateTime HandedOverAtUtc { get; private set; }

    /// <summary>When a source that is silent until then reads "no answer in time".</summary>
    public DateTime WaitEndsAtUtc => HandedOverAtUtc + _wait;

    /// <summary>One write of the log about it at a time.</summary>
    public SemaphoreSlim Keeping { get; } = new(1, 1);

    /// <summary>One reader at a time records what it is about to show (D17).</summary>
    public SemaphoreSlim Showing { get; } = new(1, 1);

    /// <summary>Whether a source is still waited for: what counts against the agency's ten at once (D10).</summary>
    public bool Waiting { get { lock (_gate) return _waitEndedAtUtc is null; } }

    public bool Dropped { get { lock (_gate) return _dropped; } }

    /// <summary>Whether the log does not yet say what is known.</summary>
    public bool Unkept { get { lock (_gate) return _kept != _revision; } }

    /// <summary>The next moment a clock runs out: the taking, the wait or the end of listening. Null when none is left.</summary>
    public DateTime? NextClock
    {
        get
        {
            lock (_gate)
            {
                if (!_taken && _outcome == LookupOutcome.Asked)
                    return Earlier(HandedOverAtUtc + LookupClocks.Taken, HandedOverAtUtc + _wait);
                return _waitEndedAtUtc is null ? HandedOverAtUtc + _wait : AskedAtUtc + LookupClocks.Listening;
            }
        }
    }

    public void HandedOver(DateTime atUtc)
    {
        lock (_gate)
            (HandedOverAtUtc, _handedOver) = (atUtc, true);
    }

    /// <summary>One part came. An answer counts whenever it comes: late, it is marked so; after the answers were let go of, only its time is noted.</summary>
    public void Hear(LookupPart part, DateTime nowUtc)
    {
        lock (_gate)
        {
            RunClocks(nowUtc);
            switch (part)
            {
                case LookupTaken:
                    Took(nowUtc);
                    break;
                case LookupRefusedByState refused:
                    if (_waitEndedAtUtc is not null || _answers > 0)
                        break;
                    Took(nowUtc);
                    End(refused.What switch
                    {
                        LookupStateRefusal.Operator => LookupOutcome.StateRefusedOperator,
                        LookupStateRefusal.Connection => LookupOutcome.StateRefusedConnection,
                        _ => LookupOutcome.StateRefusedRequest,
                    }, nowUtc);
                    _stateReason = _dropped || refused.What != LookupStateRefusal.Request ? null : refused.Reason;
                    foreach (var source in _sources)
                        source.Becomes(LookupSourceState.NotAsked, nowUtc);
                    StopWaiting(nowUtc);
                    break;
                case LookupSourceFailed failed:
                    Took(nowUtc);
                    Find(failed.SourceKey).Becomes(LookupSourceState.Failed, nowUtc);
                    WhenAllEnded(nowUtc);
                    break;
                case LookupAnswer answer:
                    Answer(answer, nowUtc);
                    break;
            }
            Changed();
        }
    }

    /// <summary>What the time alone changes: the switch did not say that it took the ask, a source's time is up, the answers have been held long enough.</summary>
    public void Tick(DateTime nowUtc)
    {
        lock (_gate)
        {
            if (RunClocks(nowUtc))
                Changed();
        }
    }

    /// <summary>The connector will say nothing more: it finished, or it broke. A source it left out failed, and is never read as "no record".</summary>
    public void NothingMoreComes(DateTime nowUtc)
    {
        lock (_gate)
        {
            RunClocks(nowUtc);
            // Broken before it took the ask, as far as anyone can tell: the search may have been made (D25).
            if (!_taken && _outcome == LookupOutcome.Asked)
                End(LookupOutcome.NotKnownTaken, nowUtc);
            foreach (var source in _sources)
                source.Becomes(LookupSourceState.Failed, nowUtc);
            WhenAllEnded(nowUtc);
            Changed();
        }
    }

    /// <summary>Lets go of the answers for good (D12): the hold is over, the session or the agency is not the one that asked, the person may not ask any more, or the host stops.</summary>
    public void Drop()
    {
        lock (_gate)
        {
            if (_dropped)
                return;
            _dropped = true;
            _stateReason = null;
            foreach (var source in _sources)
                source.Answers.Clear();
            Changed();
        }
    }

    /// <summary>It as it stands for <paramref name="owner"/>; null for anybody else, and once the answers are gone.</summary>
    public HeldView? For(LookupOwner owner, DateTime nowUtc)
    {
        lock (_gate)
        {
            if (owner != Owner)
                return null;
            if (RunClocks(nowUtc))
                Changed();
            if (_dropped)
                return null;
            return new HeldView(_version, _outcome, _waitEndedAtUtc is null, HeldUntil, _stateReason,
                _sources.Select(s => new HeldSource(s.Key, s.Name, s.State, s.EndedAtUtc, [.. s.Answers])).ToList());
        }
    }

    /// <summary>The sources in <paramref name="view"/> with an answer nobody was shown yet: their first showing is recorded before the view is handed on (D17).</summary>
    public IReadOnlyList<HeldSource> NotShownYet(HeldView view)
    {
        lock (_gate)
            return view.Sources.Where(s => s.Answers.Count > 0 && !Find(s.Key).Shown).ToList();
    }

    /// <summary>Whether an answer of this lookup was shown before.</summary>
    public bool AnyShown { get { lock (_gate) return _sources.Any(s => s.Shown); } }

    public void NowShown(IEnumerable<HeldSource> sources)
    {
        lock (_gate)
            foreach (var source in sources)
                Find(source.Key).Shown = true;
    }

    /// <summary>Completes when the version passes <paramref name="version"/>.</summary>
    public Task ChangedSince(int version)
    {
        lock (_gate)
            return _version > version ? Task.CompletedTask : _changed.Task;
    }

    public LookupFacts Facts()
    {
        lock (_gate)
            return new(_revision, _outcome, _endedAtUtc, _sources.Select(s => new LookupSourceFacts(s.Key, s.Name, s.State, s.EndedAtUtc, s.ArrivedAfterUtc)).ToList());
    }

    /// <summary>The log holds what it was at <paramref name="revision"/>.</summary>
    public void Kept(int revision)
    {
        lock (_gate)
            _kept = Math.Max(_kept, revision);
    }

    public override string ToString() => $"Lookup {Id}";

    // From the later of the last answer and the end of the wait, so that a late answer is not gone as soon as it came, and never past an hour from the ask.
    private DateTime? HeldUntil => _waitEndedAtUtc is not { } ended
        ? null
        : Earlier((_lastAnswerAtUtc is { } last && last > ended ? last : ended) + _answerTime, AskedAtUtc + LookupClocks.LongestHold);

    private bool RunClocks(DateTime nowUtc)
    {
        if (!_handedOver)
            return false;
        var changed = false;
        if (!_taken && _outcome == LookupOutcome.Asked && nowUtc >= HandedOverAtUtc + LookupClocks.Taken)
        {
            End(LookupOutcome.NotKnownTaken, nowUtc);
            changed = true;
        }
        if (_waitEndedAtUtc is null && nowUtc >= HandedOverAtUtc + _wait)
        {
            foreach (var source in _sources)
                source.Becomes(LookupSourceState.NoAnswer, nowUtc);
            if (_taken)
                End(LookupOutcome.Ended, nowUtc);
            StopWaiting(nowUtc);
            changed = true;
        }
        if (!_dropped && HeldUntil is { } until && nowUtc >= until)
        {
            _dropped = true;
            _stateReason = null;
            foreach (var source in _sources)
                source.Answers.Clear();
            changed = true;
        }
        return changed;
    }

    private void Answer(LookupAnswer answer, DateTime nowUtc)
    {
        var source = Find(answer.SourceKey);
        if (_dropped)
        {
            source.ArrivedAfterUtc ??= nowUtc;
            Took(nowUtc);
            return;
        }
        var late = source.State == LookupSourceState.NoAnswer || _outcome == LookupOutcome.NotKnownTaken;
        Took(nowUtc);
        // One that said it failed and answers all the same did answer: a hit is never hidden behind what was said before it.
        if (source.State != LookupSourceState.Answered)
            (source.State, source.EndedAtUtc) = (LookupSourceState.Answered, nowUtc);
        var protectedWhole = answer.Reading is not (LookupReading.Record or LookupReading.NoRecord);
        source.Answers.Add(new HeldAnswer(
            ++_answers,
            protectedWhole ? LookupReading.Unreadable : answer.Reading,
            protectedWhole ? LookupAnswerClass.Protected : LookupFiles.ClassOf(answer.Files, _state),
            answer.Files.Select(f => LookupFiles.Find(f, _state)).OfType<LookupFile>().Distinct().ToList(),
            answer.Text, answer.Fields, nowUtc, late));
        _lastAnswerAtUtc = nowUtc;
        WhenAllEnded(nowUtc);
    }

    /// <summary>The switch did take it. Where we had said that we did not know, the lookup is under way again, or ended if its time is up.</summary>
    private void Took(DateTime nowUtc)
    {
        _taken = true;
        if (_outcome == LookupOutcome.NotKnownTaken)
            (_outcome, _endedAtUtc) = _waitEndedAtUtc is null ? (LookupOutcome.Asked, (DateTime?)null) : (LookupOutcome.Ended, nowUtc);
    }

    private void WhenAllEnded(DateTime nowUtc)
    {
        if (_waitEndedAtUtc is not null || _sources.Any(s => s.State == LookupSourceState.Waiting))
            return;
        End(LookupOutcome.Ended, nowUtc);
        StopWaiting(nowUtc);
    }

    // The first ending stands; Took alone takes back that we did not know, as Lookup.End lets the log do.
    private void End(LookupOutcome outcome, DateTime nowUtc)
    {
        if (_outcome == LookupOutcome.Asked)
            (_outcome, _endedAtUtc) = (outcome, nowUtc);
    }

    private void StopWaiting(DateTime nowUtc) => _waitEndedAtUtc ??= nowUtc;

    private Source Find(string key)
    {
        if (_sources.FirstOrDefault(s => s.Key == key) is { } known)
            return known;
        // One the connector had not named: it is shown and noted by its key, for nothing that comes may go without a word.
        var name = string.IsNullOrWhiteSpace(key) ? "another-source" : key.Length > LookupSource.KeyMaxLength ? key[..LookupSource.KeyMaxLength] : key;
        if (_sources.FirstOrDefault(s => s.Key == name) is { } cut)
            return cut;
        var added = new Source(name, "Another source");
        _sources.Add(added);
        return added;
    }

    private void Changed()
    {
        _version++;
        _revision++;
        var signal = _changed;
        _changed = NewSignal();
        signal.TrySetResult();
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static DateTime Earlier(DateTime a, DateTime b) => a < b ? a : b;

    private sealed class Source(string key, string name)
    {
        public string Key { get; } = key;
        public string Name { get; } = name;
        public LookupSourceState State { get; set; }
        public DateTime? EndedAtUtc { get; set; }
        public DateTime? ArrivedAfterUtc { get; set; }
        public bool Shown { get; set; }
        public List<HeldAnswer> Answers { get; } = [];

        /// <summary>Only while it is waited for: a source's first ending stands until it answers.</summary>
        public void Becomes(LookupSourceState state, DateTime atUtc)
        {
            if (State == LookupSourceState.Waiting)
                (State, EndedAtUtc) = (state, atUtc);
        }
    }
}

/// <summary>
/// The lookups this host is carrying (roadmap 1G.1, D12): the only place an answer is, in memory. It assumes one host, which is what runs (D28); a second would need a hold
/// they share, encrypted and never written down.
/// </summary>
public sealed class LookupHold
{
    /// <summary>How many lookups of one agency are waited for at once (D10).</summary>
    public const int AtOncePerAgency = 10;

    private readonly ConcurrentDictionary<Guid, HeldLookup> _held = new();
    private readonly Lock _taking = new();

    /// <summary>Takes a place for a lookup before it is logged. False when the agency has ten under way; an id that is here already is false too.</summary>
    public bool TryTake(HeldLookup lookup)
    {
        lock (_taking)
            return _held.Values.Count(h => h.Owner.AgencyId == lookup.Owner.AgencyId && h.Waiting) < AtOncePerAgency && _held.TryAdd(lookup.Id, lookup);
    }

    public HeldLookup? Find(Guid id) => _held.GetValueOrDefault(id);

    public IReadOnlyCollection<HeldLookup> All => _held.Values.ToList();

    /// <summary>Forgets one that was never sent, or of which nothing more is to be noted. Its answers go with it.</summary>
    public void Forget(HeldLookup lookup)
    {
        lookup.Drop();
        _held.TryRemove(new KeyValuePair<Guid, HeldLookup>(lookup.Id, lookup));
    }

    /// <summary>Drops the answers a session is held (it ended, or works in another agency now), but for those asked in <paramref name="exceptIn"/>.</summary>
    public void DropSession(string sessionId, Guid? exceptIn = null) =>
        DropWhere(h => string.Equals(h.Owner.SessionId, sessionId, StringComparison.Ordinal) && h.Owner.AgencyId != exceptIn);

    /// <summary>Drops the answers a person is held in an agency: their operator record ended there, or they lost the permission.</summary>
    public void DropPerson(Guid userId, Guid agencyId) => DropWhere(h => h.Owner.UserId == userId && h.Owner.AgencyId == agencyId);

    public void DropAll() => DropWhere(_ => true);

    private void DropWhere(Func<HeldLookup, bool> which)
    {
        foreach (var held in _held.Values.Where(which))
            held.Drop();
    }
}
