using System.Text.RegularExpressions;
using FishingGame.Core.Fish;

namespace FishingGame.Core.Net;

/// <summary>Wire ids of host-to-client messages. Never renumber: add new ones at the end.</summary>
public enum ServerMessageType : byte
{
    Welcome = 1,
    Rejected = 2,
    WorldSync = 3,
    SpotEventStarted = 4,
    PlayerMoved = 5,
    PlayerLeft = 6,
    LineUpdate = 7,
    FishingNews = 8,
    ActionRejected = 9,
    PlayerCorrection = 10,
    ChatLine = 11,
    BiteSignal = 12,
    Kicked = 13,
    PlayerJoined = 14,
}

/// <summary>Why the host refused an intent. Shown to the player who asked.</summary>
public enum RejectCode : byte
{
    Busy = 1,
    UnknownBait = 2,
    LandsOnLand = 3,
    NotHelloFirst = 4,
    /// <summary>The intent named a cast that is not this player's current one (an old cast, or none).</summary>
    Stale = 5,
    /// <summary>A CastRequest id the host has already seen from this player: a replay or duplicate.</summary>
    Duplicate = 6,
    /// <summary>The intent is valid on the wire but not permitted: a vote against yourself, the host, or someone not in the lobby.</summary>
    NotAllowed = 7,
    /// <summary>A HookSet for the current cast that arrived after its bite expired.</summary>
    TooLate = 8,
}

/// <summary>A host result or broadcast. The host decides; clients show it.</summary>
public interface IServerMessage
{
    ServerMessageType Type { get; }
}

/// <summary>
/// The host accepted a Hello. SessionId is a fresh non-zero number the client must put on every later message;
/// ClientNonce echoes the Hello it answers, so the client can ignore a Welcome for an earlier attempt.
/// Seat is the bank lane the host gave this player (0 to MaxPlayers - 1); it stays the same while they stay.
/// </summary>
public sealed record Welcome(ushort ProtocolVersion, uint SessionId, uint ClientNonce, byte Seat = 0) : IServerMessage
{ public ServerMessageType Type => ServerMessageType.Welcome; }

/// <summary>The host refused the join (version or content mismatch). The client should leave.</summary>
public sealed record Rejected(string Reason) : IServerMessage
{ public ServerMessageType Type => ServerMessageType.Rejected; }

/// <summary>
/// The lobby's clock and weather. Sent on join, when the weather changes and every few seconds.
/// Overrides are the host's debug settings; null uses the real calendar. AfterRainEndsAtHour is the TotalHours at
/// which the after-rain window ends (infinity while it rains, 0 for none), so every copy of the world ends it together.
/// </summary>
public sealed record WorldSync(double TotalHours, float TimeOfDay, Weather Weather, double AfterRainEndsAtHour,
    Season? SeasonOverride, Tide? TideOverride, MoonPhase? MoonOverride) : IServerMessage
{ public ServerMessageType Type => ServerMessageType.WorldSync; }

/// <summary>A spot event began. ByPlayer is set for chum (0 otherwise).</summary>
public sealed record SpotEventStarted(WorldEvent Kind, Rarity? ChumTier, WaterType Water, float X, float Z, float Radius,
    double EndsAtHour, ulong ByPlayer) : IServerMessage
{ public ServerMessageType Type => ServerMessageType.SpotEventStarted; }

public sealed record PlayerMoved(ulong PlayerId, float X, float Y, float Z, float Yaw, ushort AnimationId) : IServerMessage
{ public ServerMessageType Type => ServerMessageType.PlayerMoved; }

public sealed record PlayerLeft(ulong PlayerId) : IServerMessage
{ public ServerMessageType Type => ServerMessageType.PlayerLeft; }

/// <summary>
/// A player joined (or came back). Sent reliably before their first PlayerMoved. After PlayerLeft a client ignores
/// that player's moves and line updates until this arrives, so a late packet cannot bring them back.
/// </summary>
public sealed record PlayerJoined(ulong PlayerId) : IServerMessage
{ public ServerMessageType Type => ServerMessageType.PlayerJoined; }

/// <summary>
/// One player's line: where the bobber is and how the fight is going. CastId names the cast it belongs to.
/// Seq counts up for every LineUpdate the host makes for this player, reliable or not; a receiver drops any
/// update whose Seq is not newer than the last it applied, because reliable and unreliable packets can reorder.
/// </summary>
public sealed record LineUpdate(ulong PlayerId, FishingState State, float LandX, float LandZ,
    float Tension, float Progress, bool Thrashing, bool WindingUp, uint CastId, uint Seq) : IServerMessage
{ public ServerMessageType Type => ServerMessageType.LineUpdate; }

/// <summary>Something happened on a player's line: a bite, a catch, a snapped line. FishId is empty when no fish.</summary>
public sealed record FishingNews(ulong PlayerId, FishingEventKind Kind, string FishId, float SizeCm, uint CastId) : IServerMessage
{ public ServerMessageType Type => ServerMessageType.FishingNews; }

public sealed record ActionRejected(MessageType For, RejectCode Code) : IServerMessage
{ public ServerMessageType Type => ServerMessageType.ActionRejected; }

/// <summary>The host refused a move: the player is put back here.</summary>
public sealed record ChatLine(ulong PlayerId, string Text) : IServerMessage
{ public ServerMessageType Type => ServerMessageType.ChatLine; }
public sealed record BiteSignal(ulong PlayerId, string Tug, float Seconds, uint CastId, bool RequiresChoice = false, bool Tension = true) : IServerMessage
{ public ServerMessageType Type => ServerMessageType.BiteSignal; }
public sealed record PlayerCorrection(float X, float Y, float Z) : IServerMessage
{ public ServerMessageType Type => ServerMessageType.PlayerCorrection; }

/// <summary>
/// The host removed this player from the lobby (kick, vote or ban). Sent only to the removed player, just before
/// the host drops them. Banned says the host will refuse them if they come back.
/// </summary>
public sealed record Kicked(string Reason, bool Banned) : IServerMessage
{ public ServerMessageType Type => ServerMessageType.Kicked; }

/// <summary>
/// Encodes and decodes host-to-client messages. Clients decode only packets from the current host, and
/// decoding still never throws: a modded host must not be able to crash its players.
/// </summary>
public static partial class ServerCodec
{
    [GeneratedRegex("^[a-z][a-z0-9_]{1,47}$")]
    private static partial Regex IdPattern();

    private const byte None = 255;

    public static byte[] Encode(IServerMessage message)
    {
        var w = new PacketWriter();
        w.U8((byte)message.Type);
        switch (message)
        {
            case Welcome m: w.U16(m.ProtocolVersion); w.U32(m.SessionId); w.U32(m.ClientNonce); w.U8(m.Seat); break;
            case Rejected m: w.Str(m.Reason); break;
            case WorldSync m:
                w.U64(BitConverter.DoubleToUInt64Bits(m.TotalHours)); w.F32(m.TimeOfDay); w.U8((byte)m.Weather); w.U64(BitConverter.DoubleToUInt64Bits(m.AfterRainEndsAtHour));
                w.U8(Opt(m.SeasonOverride)); w.U8(Opt(m.TideOverride)); w.U8(Opt(m.MoonOverride));
                break;
            case SpotEventStarted m:
                w.U8((byte)m.Kind); w.U8(Opt(m.ChumTier)); w.U8((byte)m.Water); w.F32(m.X); w.F32(m.Z); w.F32(m.Radius);
                w.U64(BitConverter.DoubleToUInt64Bits(m.EndsAtHour)); w.U64(m.ByPlayer);
                break;
            case PlayerMoved m: w.U64(m.PlayerId); w.F32(m.X); w.F32(m.Y); w.F32(m.Z); w.F32(m.Yaw); w.U16(m.AnimationId); break;
            case PlayerLeft m: w.U64(m.PlayerId); break;
            case PlayerJoined m: w.U64(m.PlayerId); break;
            case LineUpdate m:
                w.U64(m.PlayerId); w.U8((byte)m.State); w.F32(m.LandX); w.F32(m.LandZ); w.F32(m.Tension); w.F32(m.Progress);
                w.U8((byte)((m.Thrashing ? 1 : 0) | (m.WindingUp ? 2 : 0)));
                w.U32(m.CastId); w.U32(m.Seq);
                break;
            case FishingNews m: w.U64(m.PlayerId); w.U8((byte)m.Kind); w.Str(m.FishId); w.F32(m.SizeCm); w.U32(m.CastId); break;
            case ActionRejected m: w.U8((byte)m.For); w.U8((byte)m.Code); break;
            case ChatLine m: w.U64(m.PlayerId); w.Str(m.Text); break;
            case BiteSignal m: w.U64(m.PlayerId); w.Str(m.Tug); w.F32(m.Seconds); w.U32(m.CastId);
                w.U8((byte)((m.RequiresChoice ? 1 : 0) | (m.Tension ? 2 : 0)));
                break;
            case PlayerCorrection m: w.F32(m.X); w.F32(m.Y); w.F32(m.Z); break;
            case Kicked m: w.Str(m.Reason); w.U8(m.Banned ? (byte)1 : (byte)0); break;
            default: throw new ArgumentException($"Unknown message {message.GetType().Name}");
        }
        return w.ToArray();
    }

    public static bool TryDecode(ReadOnlySpan<byte> data, out IServerMessage? message, out string error)
    {
        message = null;
        error = "";
        if (data.Length == 0) { error = "empty"; return false; }
        if (data.Length > ProtocolLimits.MaxMessageBytes) { error = "too large"; return false; }
        var r = new PacketReader(data);
        r.U8(out var typeByte);
        var type = (ServerMessageType)typeByte;
        if (!Enum.IsDefined(type)) { error = $"unknown type {typeByte}"; return false; }
        message = Read(type, ref r);
        if (message is null) { error = $"malformed {type}"; return false; }
        if (!r.AtEnd) { message = null; error = $"trailing bytes after {type}"; return false; }
        return true;
    }

    private static IServerMessage? Read(ServerMessageType type, ref PacketReader r)
    {
        switch (type)
        {
            case ServerMessageType.Welcome:
                return r.U16(out var ver) && r.U32(out var session) && r.U32(out var nonce) && r.U8(out var seat)
                    && session != 0 && nonce != 0 && seat < ProtocolLimits.MaxPlayers
                    ? new Welcome(ver, session, nonce, seat) : null;
            case ServerMessageType.Rejected:
                return r.Str(ProtocolLimits.MaxChatBytes, out var reason) ? new Rejected(MessageCodec.SanitizeChat(reason)) : null;
            case ServerMessageType.WorldSync:
            {
                if (!r.U64(out var totalBits) || !r.F32(out var tod) || !r.U8(out var weather) || !r.U64(out var rainBits)
                    || !r.U8(out var season) || !r.U8(out var tide) || !r.U8(out var moon)) return null;
                double total = BitConverter.UInt64BitsToDouble(totalBits), rainEnds = BitConverter.UInt64BitsToDouble(rainBits);
                if (!double.IsFinite(total) || total < 0 || tod is < 0 or >= 24 || double.IsNaN(rainEnds) || rainEnds < 0) return null;
                if (!Is<Weather>(weather) || !OptOk<Season>(season) || !OptOk<Tide>(tide) || !OptOk<MoonPhase>(moon)) return null;
                return new WorldSync(total, tod, (Weather)weather, rainEnds, Get<Season>(season), Get<Tide>(tide), Get<MoonPhase>(moon));
            }
            case ServerMessageType.SpotEventStarted:
            {
                if (!r.U8(out var kind) || !r.U8(out var tier) || !r.U8(out var water) || !r.F32(out var x) || !r.F32(out var z)
                    || !r.F32(out var radius) || !r.U64(out var endsBits) || !r.U64(out var by)) return null;
                double ends = BitConverter.UInt64BitsToDouble(endsBits);
                if (!Is<WorldEvent>(kind) || !OptOk<Rarity>(tier) || !Is<WaterType>(water) || radius is <= 0 or > 50 || !double.IsFinite(ends)) return null;
                return new SpotEventStarted((WorldEvent)kind, Get<Rarity>(tier), (WaterType)water, x, z, radius, ends, by);
            }
            case ServerMessageType.PlayerMoved:
                return r.U64(out var id) && r.F32(out var px) && r.F32(out var py) && r.F32(out var pz) && r.F32(out var yaw) && r.U16(out var anim)
                    ? new PlayerMoved(id, px, py, pz, yaw, anim) : null;
            case ServerMessageType.PlayerLeft:
                return r.U64(out var left) ? new PlayerLeft(left) : null;
            case ServerMessageType.PlayerJoined:
                return r.U64(out var joined) ? new PlayerJoined(joined) : null;
            case ServerMessageType.LineUpdate:
            {
                if (!r.U64(out var pid) || !r.U8(out var state) || !r.F32(out var lx) || !r.F32(out var lz)
                    || !r.F32(out var tension) || !r.F32(out var progress) || !r.U8(out var flags)
                    || !r.U32(out var lineCast) || !r.U32(out var seq)) return null;
                if (!Is<FishingState>(state) || flags > 3) return null;
                return new LineUpdate(pid, (FishingState)state, lx, lz, Math.Clamp(tension, 0, 1), Math.Clamp(progress, 0, 1),
                    (flags & 1) != 0, (flags & 2) != 0, lineCast, seq);
            }
            case ServerMessageType.FishingNews:
            {
                if (!r.U64(out var pid) || !r.U8(out var kind) || !r.Str(ProtocolLimits.MaxIdBytes, out var fish) || !r.F32(out var size)
                    || !r.U32(out var newsCast)) return null;
                if (!Is<FishingEventKind>(kind) || (fish.Length > 0 && !IdPattern().IsMatch(fish)) || size is < 0 or > 10_000) return null;
                return new FishingNews(pid, (FishingEventKind)kind, fish, size, newsCast);
            }
            case ServerMessageType.ActionRejected:
                return r.U8(out var forType) && r.U8(out var code) && Enum.IsDefined((MessageType)forType) && Enum.IsDefined((RejectCode)code)
                    ? new ActionRejected((MessageType)forType, (RejectCode)code) : null;
            case ServerMessageType.ChatLine:
                if (!r.U64(out var sender) || !r.Str(ProtocolLimits.MaxChatBytes, out var text)) return null;
                text = MessageCodec.SanitizeChat(text);
                return text.Length is > 0 and <= ProtocolLimits.MaxChatChars ? new ChatLine(sender, text) : null;
            case ServerMessageType.BiteSignal:
                return r.U64(out var angler) && r.Str(12, out var tug) && tug is "Light" or "Strong" or "Heavy"
                    && r.F32(out var seconds) && seconds >= 0 && r.U32(out var biteCast) && r.U8(out var profile) && profile <= 3
                    ? new BiteSignal(angler, tug, seconds, biteCast, (profile & 1) != 0, (profile & 2) != 0) : null;
            case ServerMessageType.PlayerCorrection:
                return r.F32(out var cx) && r.F32(out var cy) && r.F32(out var cz) ? new PlayerCorrection(cx, cy, cz) : null;
            case ServerMessageType.Kicked:
                return r.Str(ProtocolLimits.MaxKickReasonBytes, out var why) && r.U8(out var banned) && banned <= 1
                    ? new Kicked(MessageCodec.SanitizeChat(why), banned == 1) : null;
            default:
                return null;
        }
    }

    private static byte Opt<T>(T? value) where T : struct, Enum => value is { } v ? Convert.ToByte(v) : None;
    private static bool Is<T>(byte b) where T : struct, Enum => Enum.IsDefined(typeof(T), (int)b);
    private static bool OptOk<T>(byte b) where T : struct, Enum => b == None || Is<T>(b);
    private static T? Get<T>(byte b) where T : struct, Enum => b == None ? null : (T)Enum.ToObject(typeof(T), b);
}
