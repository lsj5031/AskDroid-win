namespace AskDroid.Services;

internal enum ConversationTurnStatus
{
    Running,
    Completed,
    Failed,
    Interrupted,
    SessionBreak,
}

internal sealed class ConversationTurn
{
    public required Guid Id { get; init; }
    public required string Question { get; init; }
    public required IReadOnlyList<AttachedImage> Images { get; init; }
    public string Answer { get; set; } = string.Empty;
    public string Thinking { get; set; } = string.Empty;
    public List<string> Log { get; } = new();
    public ConversationTurnStatus Status { get; set; } = ConversationTurnStatus.Running;
    public string? Error { get; set; }
    public string? DurationText { get; set; }
    public string? TokenSummary { get; set; }
    public string? ArchivePath { get; set; }
}

internal enum PendingDelivery
{
    Steering,
    Queued,
}

internal sealed record PendingMessage(
    Guid Id,
    string Text,
    IReadOnlyList<AttachedImage> Images,
    PendingDelivery Delivery);

internal sealed class ConversationState
{
    private readonly List<ConversationTurn> _turns = new();
    private readonly List<PendingMessage> _pending = new();

    public IReadOnlyList<ConversationTurn> Turns => _turns;
    public IReadOnlyList<PendingMessage> Pending => _pending;
    public DateTimeOffset? StartedAt { get; private set; }
    public string? Title { get; set; }
    public string? ArchiveBase { get; set; }
    public string? Model { get; set; }
    public bool NeedsSessionBreak { get; set; }
    public SessionSummary? ResumedSession { get; private set; }

    public void Resume(SessionSummary session, IReadOnlyList<ConversationTurn> turns)
    {
        Clear();
        ResumedSession = session;
        Title = session.Title;
        _turns.AddRange(turns);
    }

    public ConversationTurn BeginTurn(string prompt, IReadOnlyList<AttachedImage> images)
    {
        StartedAt ??= DateTimeOffset.Now;
        if (NeedsSessionBreak && (_turns.Count > 0 || ResumedSession is not null))
        {
            _turns.Add(new ConversationTurn
            {
                Id = Guid.NewGuid(),
                Question = "Previous session expired — starting fresh",
                Images = Array.Empty<AttachedImage>(),
                Status = ConversationTurnStatus.SessionBreak,
            });
            NeedsSessionBreak = false;
            ResumedSession = null;
        }

        var turn = new ConversationTurn
        {
            Id = Guid.NewGuid(),
            Question = prompt,
            Images = images.ToArray(),
        };
        _turns.Add(turn);
        return turn;
    }

    public PendingMessage AddPending(string prompt, IReadOnlyList<AttachedImage> images, PendingDelivery delivery)
    {
        var pending = new PendingMessage(Guid.NewGuid(), prompt, images.ToArray(), delivery);
        _pending.Add(pending);
        return pending;
    }

    public bool RemovePending(Guid id) => _pending.RemoveAll(item => item.Id == id) > 0;

    public PendingMessage? TakeNextQueued()
    {
        var next = _pending.FirstOrDefault(item => item.Delivery == PendingDelivery.Queued);
        if (next is not null)
            _pending.Remove(next);
        _pending.RemoveAll(item => item.Delivery == PendingDelivery.Steering);
        return next;
    }

    public void AcceptFirstSteer()
    {
        var index = _pending.FindIndex(item => item.Delivery == PendingDelivery.Steering);
        if (index >= 0)
            _pending.RemoveAt(index);
    }

    public void ReconcileSteering(IReadOnlyList<string> messages)
    {
        var available = _pending.Where(item => item.Delivery == PendingDelivery.Steering).ToList();
        var reconciled = new List<PendingMessage>();
        foreach (var message in messages)
        {
            var existing = available.FirstOrDefault(item => item.Text == message);
            if (existing is not null)
            {
                available.Remove(existing);
                reconciled.Add(existing);
            }
            else
            {
                reconciled.Add(new PendingMessage(
                    Guid.NewGuid(), message, Array.Empty<AttachedImage>(), PendingDelivery.Steering));
            }
        }
        reconciled.AddRange(_pending.Where(item => item.Delivery == PendingDelivery.Queued));
        _pending.Clear();
        _pending.AddRange(reconciled);
    }

    public IReadOnlyList<ArchivedTurn> CompletedArchiveTurns() => _turns
        .Where(turn => turn.Status == ConversationTurnStatus.Completed)
        .Select(turn => new ArchivedTurn(
            turn.Question,
            turn.Answer,
            turn.Images,
            turn.DurationText))
        .ToArray();

    public void Clear()
    {
        _turns.Clear();
        _pending.Clear();
        StartedAt = null;
        Title = null;
        ArchiveBase = null;
        Model = null;
        NeedsSessionBreak = false;
        ResumedSession = null;
    }

    public static string DerivedTitle(string question)
    {
        var collapsed = string.Join(' ', question
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (collapsed.Length <= 3)
            return string.Empty;
        return collapsed.Length <= 48 ? collapsed : collapsed[..48].Trim();
    }
}
