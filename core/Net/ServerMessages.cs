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
}

/// <summary>Why the host refused an intent. Shown to the player who asked.</summary>
public enum RejectCode : byte
{
    Busy = 1,
    UnknownBait = 2,
    LandsOnLand = 3,
    NotHelloFirst = 4,
}

/// <summary>A host result or broadcast. The host decides; clients show it.</summary>
public interface IServerMessage
{
    ServerMessageType Type { get; }
}

public sealed record Welcome(ushort ProtocolVersion) : IServerMessage
{ public ServerMessageType Type => ServerMessageType.Welcome; }

/// <summary>The host refused the join (version or content mismatch). The client should leave.</summary>
public sealed record Rejected(string Reason) : IServerMessage
{ public ServerMessageType Type => ServerMessageType.Rejected; }

/// <summary>
/// The lobby's clock and weather. Sent on join, when the weather changes and every few seconds.
/// Overrides are the host's debug settings; null uses the real calendar.
/// </summary>
public sealed record WorldSync(double TotalHours, float TimeOfDay, Weather Weather, bool AfterRain,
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

/// <summary>One player's line: where the bobber is and how the fight is going.</summary>
public sealed record LineUpdate(ulong PlayerId, FishingState State, float LandX, float LandZ,
    float Tension, float Progress, bool Thrashing, bool WindingUp) : IServerMessage
{ public ServerMessageType Type => ServerMessageType.LineUpdate; }

/// <summary>Something happened on a player's line: a bite, a catch, a snapped line. FishId is empty when no fish.</summary>
public sealed record FishingNews(ulong PlayerId, FishingEventKind Kind, string FishId, float SizeCm) : IServerMessage
{ public ServerMessageType Type => ServerMessageType.FishingNews; }

public sealed record ActionRejected(MessageType For, RejectCode Code) : IServerMessage
{ public ServerMessageType Type => ServerMessageType.ActionRejected; }

/// <summary>The host refused a move: the player is put back here.</summary>
public sealed record ChatLine(ulong PlayerId, string Text) : IServerMessage
{ public ServerMessageType Type => ServerMessageType.ChatLine; }
public sealed record BiteSignal(ulong PlayerId, string Tug, float Seconds, bool RequiresChoice = false, bool Tension = true) : IServerMessage
{ public ServerMessageType Type => ServerMessageType.BiteSignal; }
public sealed record PlayerCorrection(float X, float Y, float Z) : IServerMessage
{ public ServerMessageType Type => ServerMessageType.PlayerCorrection; }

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
            case Welcome m: w.U16(m.ProtocolVersion); break;
            case Rejected m: w.Str(m.Reason); break;
            case WorldSync m:
                w.U64(BitConverter.DoubleToUInt64Bits(m.TotalHours)); w.F32(m.TimeOfDay); w.U8((byte)m.Weather); w.U8(m.AfterRain ? (byte)1 : (byte)0);
                w.U8(Opt(m.SeasonOverride)); w.U8(Opt(m.TideOverride)); w.U8(Opt(m.MoonOverride));
                break;
            case SpotEventStarted m:
                w.U8((byte)m.Kind); w.U8(Opt(m.ChumTier)); w.U8((byte)m.Water); w.F32(m.X); w.F32(m.Z); w.F32(m.Radius);
                w.U64(BitConverter.DoubleToUInt64Bits(m.EndsAtHour)); w.U64(m.ByPlayer);
                break;
            case PlayerMoved m: w.U64(m.PlayerId); w.F32(m.X); w.F32(m.Y); w.F32(m.Z); w.F32(m.Yaw); w.U16(m.AnimationId); break;
            case PlayerLeft m: w.U64(m.PlayerId); break;
            case LineUpdate m:
                w.U64(m.PlayerId); w.U8((byte)m.State); w.F32(m.LandX); w.F32(m.LandZ); w.F32(m.Tension); w.F32(m.Progress);
                w.U8((byte)((m.Thrashing ? 1 : 0) | (m.WindingUp ? 2 : 0)));
                break;
            case FishingNews m: w.U64(m.PlayerId); w.U8((byte)m.Kind); w.Str(m.FishId); w.F32(m.SizeCm); break;
            case ActionRejected m: w.U8((byte)m.For); w.U8((byte)m.Code); break;
            case ChatLine m: w.U64(m.PlayerId); w.Str(m.Text); break;
            case BiteSignal m: w.U64(m.PlayerId); w.Str(m.Tug); w.F32(m.Seconds);
                w.U8((byte)((m.RequiresChoice ? 1 : 0) | (m.Tension ? 2 : 0)));
                break;
            case PlayerCorrection m: w.F32(m.X); w.F32(m.Y); w.F32(m.Z); break;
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
                return r.U16(out var ver) ? new Welcome(ver) : null;
            case ServerMessageType.Rejected:
                return r.Str(ProtocolLimits.MaxChatBytes, out var reason) ? new Rejected(MessageCodec.SanitizeChat(reason)) : null;
            case ServerMessageType.WorldSync:
            {
                if (!r.U64(out var totalBits) || !r.F32(out var tod) || !r.U8(out var weather) || !r.U8(out var afterRain)
                    || !r.U8(out var season) || !r.U8(out var tide) || !r.U8(out var moon)) return null;
                double total = BitConverter.UInt64BitsToDouble(totalBits);
                if (!double.IsFinite(total) || total < 0 || tod is < 0 or >= 24 || afterRain > 1) return null;
                if (!Is<Weather>(weather) || !OptOk<Season>(season) || !OptOk<Tide>(tide) || !OptOk<MoonPhase>(moon)) return null;
                return new WorldSync(total, tod, (Weather)weather, afterRain == 1, Get<Season>(season), Get<Tide>(tide), Get<MoonPhase>(moon));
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
            case ServerMessageType.LineUpdate:
            {
                if (!r.U64(out var pid) || !r.U8(out var state) || !r.F32(out var lx) || !r.F32(out var lz)
                    || !r.F32(out var tension) || !r.F32(out var progress) || !r.U8(out var flags)) return null;
                if (!Is<FishingState>(state) || flags > 3) return null;
                return new LineUpdate(pid, (FishingState)state, lx, lz, Math.Clamp(tension, 0, 1), Math.Clamp(progress, 0, 1), (flags & 1) != 0, (flags & 2) != 0);
            }
            case ServerMessageType.FishingNews:
            {
                if (!r.U64(out var pid) || !r.U8(out var kind) || !r.Str(ProtocolLimits.MaxIdBytes, out var fish) || !r.F32(out var size)) return null;
                if (!Is<FishingEventKind>(kind) || (fish.Length > 0 && !IdPattern().IsMatch(fish)) || size is < 0 or > 10_000) return null;
                return new FishingNews(pid, (FishingEventKind)kind, fish, size);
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
                    && r.F32(out var seconds) && seconds >= 0 && r.U8(out var profile) && profile <= 3
                    ? new BiteSignal(angler, tug, seconds, (profile & 1) != 0, (profile & 2) != 0) : null;
            case ServerMessageType.PlayerCorrection:
                return r.F32(out var cx) && r.F32(out var cy) && r.F32(out var cz) ? new PlayerCorrection(cx, cy, cz) : null;
            default:
                return null;
        }
    }

    private static byte Opt<T>(T? value) where T : struct, Enum => value is { } v ? Convert.ToByte(v) : None;
    private static bool Is<T>(byte b) where T : struct, Enum => Enum.IsDefined(typeof(T), (int)b);
    private static bool OptOk<T>(byte b) where T : struct, Enum => b == None || Is<T>(b);
    private static T? Get<T>(byte b) where T : struct, Enum => b == None ? null : (T)Enum.ToObject(typeof(T), b);
}
