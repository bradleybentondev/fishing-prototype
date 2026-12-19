using FishingGame.Core.Fish;

namespace FishingGame.Core.Net;

/// <summary>Wire ids of client-to-host messages. Never renumber: add new ones at the end.</summary>
public enum MessageType : byte
{
    Hello = 1,
    MoveState = 2,
    Emote = 3,
    ChatMessage = 4,
    CosmeticLoadout = 5,
    CastRequest = 6,
    HookSet = 7,
    ReelInput = 8,
    CancelCast = 9,
    ScoutRequest = 10,
    JournalShareOffer = 11,
    JournalShareChunk = 12,
    NotePlay = 13,
    PropInteract = 14,
    ChumThrow = 15,
}

/// <summary>A client intent. Clients ask; the host decides.</summary>
public interface IClientMessage
{
    MessageType Type { get; }
}

public sealed record Hello(ushort ProtocolVersion, string BuildId, ulong ContentPackHash) : IClientMessage
{ public MessageType Type => MessageType.Hello; }

public sealed record MoveState(float X, float Y, float Z, float Yaw, ushort AnimationId) : IClientMessage
{ public MessageType Type => MessageType.MoveState; }

public sealed record Emote(ushort EmoteId) : IClientMessage
{ public MessageType Type => MessageType.Emote; }

public sealed record ChatMessage(string Text) : IClientMessage
{ public MessageType Type => MessageType.ChatMessage; }

public sealed record CosmeticLoadout(IReadOnlyList<ushort> CosmeticIds) : IClientMessage
{ public MessageType Type => MessageType.CosmeticLoadout; }

/// <summary>Power is 0 to 1. The host checks the landing point and rolls the catch.</summary>
public sealed record CastRequest(float Yaw, float Power, string BaitId) : IClientMessage
{ public MessageType Type => MessageType.CastRequest; }

public sealed record HookSet(HookChoice Choice = HookChoice.Timed) : IClientMessage
{ public MessageType Type => MessageType.HookSet; }

/// <summary>Strength is clamped to 0 to 1 on decode.</summary>
public sealed record ReelInput(float Strength) : IClientMessage
{ public MessageType Type => MessageType.ReelInput; }

public sealed record CancelCast : IClientMessage
{ public MessageType Type => MessageType.CancelCast; }

public sealed record ScoutRequest(ushort SpotId) : IClientMessage
{ public MessageType Type => MessageType.ScoutRequest; }

public sealed record JournalShareOffer(ulong TargetSteamId) : IClientMessage
{ public MessageType Type => MessageType.JournalShareOffer; }

public sealed record JournalShareChunk(uint ShareId, ushort Index, ushort Total, byte[] Data) : IClientMessage
{ public MessageType Type => MessageType.JournalShareChunk; }

public sealed record NotePlay(byte InstrumentId, byte Note, byte Velocity) : IClientMessage
{ public MessageType Type => MessageType.NotePlay; }

/// <summary>Throws chum where a half-power cast would land, facing Yaw. Tier is Common, Uncommon or Rare.</summary>
public sealed record ChumThrow(float Yaw, FishingGame.Core.Fish.Rarity Tier) : IClientMessage
{ public MessageType Type => MessageType.ChumThrow; }

/// <summary>Impulse magnitude is clamped to MaxPropImpulse on decode.</summary>
public sealed record PropInteract(ushort PropId, float ImpulseX, float ImpulseY, float ImpulseZ) : IClientMessage
{ public MessageType Type => MessageType.PropInteract; }
