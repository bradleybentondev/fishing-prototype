namespace FishingGame.Core.Net;

/// <summary>Every number the host enforces lives here, so they can be tuned in one place.</summary>
public static class ProtocolLimits
{
    public const ushort ProtocolVersion = 4;

    /// <summary>Hard cap on any client message, journal chunks included.</summary>
    public const int MaxMessageBytes = 1024;

    public const int MaxBuildIdBytes = 32;
    public const int MaxChatChars = 200;
    public const int MaxChatBytes = MaxChatChars * 4;
    public const int MaxKickReasonChars = 100;
    public const int MaxKickReasonBytes = MaxKickReasonChars * 4;
    public const int MaxIdBytes = 48;
    public const int MaxCosmeticSlots = 8;

    /// <summary>Most players one lobby may hold, the host's own seat included. Seats are numbered 0 to MaxPlayers - 1.</summary>
    public const int MaxPlayers = 12;

    public const int JournalChunkBytes = 900;
    public const int MaxJournalBytes = 64 * 1024;
    public const int MaxJournalChunks = (MaxJournalBytes + JournalChunkBytes - 1) / JournalChunkBytes;

    public const byte MaxMidiValue = 127;
    public const float MaxPropImpulse = 10f;

    public const int StrikesBeforeKick = 10;
    public const double StrikeWindowSeconds = 60;

    /// <summary>Token bucket per sender and message type: refill rate per second, and burst size.</summary>
    public static (double PerSecond, double Burst) RateFor(MessageType type) => type switch
    {
        MessageType.Hello => (0.5, 3), // retries and rejoins are normal; a flood is not
        MessageType.MoveState => (20, 20),
        MessageType.Emote => (2, 2),
        MessageType.ChatMessage => (1, 5),
        MessageType.CosmeticLoadout => (0.5, 1),
        MessageType.CastRequest => (1, 1),
        MessageType.HookSet => (4, 4),
        MessageType.ReelInput => (20, 20),
        MessageType.CancelCast => (2, 2),
        MessageType.ScoutRequest => (0.2, 1),
        MessageType.JournalShareOffer => (0.1, 1),
        MessageType.JournalShareChunk => (20, 20),
        MessageType.NotePlay => (20, 20),
        MessageType.PropInteract => (5, 5),
        MessageType.ChumThrow => (1.0 / 30, 1),
        MessageType.VoteKick => (0.2, 2), // one per 5 s, burst of 2
        _ => (0, 0),
    };
}
