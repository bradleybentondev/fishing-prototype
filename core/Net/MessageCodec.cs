using System.Text.RegularExpressions;
using FishingGame.Core.Fish;

namespace FishingGame.Core.Net;

/// <summary>
/// Encodes and decodes client messages. Layout: one byte of MessageType, then the payload, nothing after.
/// Decoding checks everything that needs no game state: size, shape, ranges, string encoding.
/// Checks that need game state (distance moved, is a cast active) belong to the host's game code.
/// </summary>
public static partial class MessageCodec
{
    [GeneratedRegex("^[a-z][a-z0-9_]{1,47}$")]
    private static partial Regex IdPattern();

    public static byte[] Encode(IClientMessage message)
    {
        var w = new PacketWriter();
        w.U8((byte)message.Type);
        switch (message)
        {
            case Hello m: w.U16(m.ProtocolVersion); w.Str(m.BuildId); w.U64(m.ContentPackHash); break;
            case MoveState m: w.F32(m.X); w.F32(m.Y); w.F32(m.Z); w.F32(m.Yaw); w.U16(m.AnimationId); break;
            case Emote m: w.U16(m.EmoteId); break;
            case ChatMessage m: w.Str(m.Text); break;
            case CosmeticLoadout m:
                w.U8((byte)m.CosmeticIds.Count);
                foreach (var id in m.CosmeticIds) w.U16(id);
                break;
            case CastRequest m: w.F32(m.Yaw); w.F32(m.Power); w.Str(m.BaitId); break;
            case HookSet m: w.U8((byte)m.Choice); break;
            case CancelCast: break;
            case ReelInput m: w.F32(m.Strength); break;
            case ScoutRequest m: w.U16(m.SpotId); break;
            case JournalShareOffer m: w.U64(m.TargetSteamId); break;
            case JournalShareChunk m: w.U32(m.ShareId); w.U16(m.Index); w.U16(m.Total); w.Bytes(m.Data); break;
            case NotePlay m: w.U8(m.InstrumentId); w.U8(m.Note); w.U8(m.Velocity); break;
            case PropInteract m: w.U16(m.PropId); w.F32(m.ImpulseX); w.F32(m.ImpulseY); w.F32(m.ImpulseZ); break;
            case ChumThrow m: w.F32(m.Yaw); w.U8((byte)m.Tier); break;
            default: throw new ArgumentException($"Unknown message {message.GetType().Name}");
        }
        return w.ToArray();
    }

    /// <summary>Returns false with a short reason for anything malformed. Never throws.</summary>
    public static bool TryDecode(ReadOnlySpan<byte> data, out IClientMessage? message, out string error)
    {
        message = null;
        error = "";
        if (data.Length == 0) { error = "empty"; return false; }
        if (data.Length > ProtocolLimits.MaxMessageBytes) { error = "too large"; return false; }

        var r = new PacketReader(data);
        r.U8(out var typeByte);
        var type = (MessageType)typeByte;
        if (!Enum.IsDefined(type)) { error = $"unknown type {typeByte}"; return false; }

        message = Read(type, ref r, out error);
        if (message is null) { if (error.Length == 0) error = $"malformed {type}"; return false; }
        if (!r.AtEnd) { message = null; error = $"trailing bytes after {type}"; return false; }
        return true;
    }

    private static IClientMessage? Read(MessageType type, ref PacketReader r, out string error)
    {
        error = "";
        switch (type)
        {
            case MessageType.Hello:
                return r.U16(out var ver) && r.Str(ProtocolLimits.MaxBuildIdBytes, out var build) && r.U64(out var hash)
                    ? new Hello(ver, build, hash) : null;

            case MessageType.MoveState:
                return r.F32(out var x) && r.F32(out var y) && r.F32(out var z) && r.F32(out var yaw) && r.U16(out var anim)
                    ? new MoveState(x, y, z, yaw, anim) : null;

            case MessageType.Emote:
                return r.U16(out var emote) ? new Emote(emote) : null;

            case MessageType.ChatMessage:
            {
                if (!r.Str(ProtocolLimits.MaxChatBytes, out var text)) return null;
                text = SanitizeChat(text);
                if (text.Length == 0) { error = "empty chat"; return null; }
                if (text.Length > ProtocolLimits.MaxChatChars) { error = "chat too long"; return null; }
                return new ChatMessage(text);
            }

            case MessageType.CosmeticLoadout:
            {
                if (!r.U8(out var count) || count > ProtocolLimits.MaxCosmeticSlots) return null;
                var ids = new ushort[count];
                for (int i = 0; i < count; i++) if (!r.U16(out ids[i])) return null;
                if (ids.Distinct().Count() != ids.Length) { error = "duplicate cosmetic"; return null; }
                return new CosmeticLoadout(ids);
            }

            case MessageType.CastRequest:
            {
                if (!r.F32(out var castYaw) || !r.F32(out var power) || !r.Str(ProtocolLimits.MaxIdBytes, out var bait)) return null;
                if (power is < 0 or > 1) { error = "cast power out of range"; return null; }
                if (!IdPattern().IsMatch(bait)) { error = "bad bait id"; return null; }
                return new CastRequest(castYaw, power, bait);
            }

            case MessageType.HookSet:
                return r.U8(out var choice) && Enum.IsDefined((HookChoice)choice)
                    ? new HookSet((HookChoice)choice) : null;
            case MessageType.CancelCast: return new CancelCast();

            case MessageType.ReelInput:
                return r.F32(out var strength) ? new ReelInput(Math.Clamp(strength, 0f, 1f)) : null;

            case MessageType.ScoutRequest:
                return r.U16(out var spot) ? new ScoutRequest(spot) : null;

            case MessageType.JournalShareOffer:
                return r.U64(out var target) && target != 0 ? new JournalShareOffer(target) : null;

            case MessageType.JournalShareChunk:
            {
                if (!r.U32(out var shareId) || !r.U16(out var index) || !r.U16(out var total)
                    || !r.Bytes(ProtocolLimits.JournalChunkBytes, out var bytes)) return null;
                if (total == 0 || total > ProtocolLimits.MaxJournalChunks || index >= total) { error = "bad chunk index"; return null; }
                return new JournalShareChunk(shareId, index, total, bytes);
            }

            case MessageType.NotePlay:
            {
                if (!r.U8(out var instrument) || !r.U8(out var note) || !r.U8(out var velocity)) return null;
                if (note > ProtocolLimits.MaxMidiValue || velocity > ProtocolLimits.MaxMidiValue) { error = "note out of range"; return null; }
                return new NotePlay(instrument, note, velocity);
            }

            case MessageType.PropInteract:
            {
                if (!r.U16(out var prop) || !r.F32(out var ix) || !r.F32(out var iy) || !r.F32(out var iz)) return null;
                float mag = MathF.Sqrt(ix * ix + iy * iy + iz * iz);
                if (mag > ProtocolLimits.MaxPropImpulse)
                {
                    float k = ProtocolLimits.MaxPropImpulse / mag;
                    ix *= k; iy *= k; iz *= k;
                }
                return new PropInteract(prop, ix, iy, iz);
            }

            case MessageType.ChumThrow:
            {
                if (!r.F32(out var chumYaw) || !r.U8(out var tier)) return null;
                if (tier > (byte)FishingGame.Core.Fish.Rarity.Rare) { error = "bad chum tier"; return null; }
                return new ChumThrow(chumYaw, (FishingGame.Core.Fish.Rarity)tier);
            }

            default:
                return null;
        }
    }

    /// <summary>Strips control and invisible formatting characters and trims. The word filter runs after this.</summary>
    public static string SanitizeChat(string text)
    {
        var chars = text.Where(c => !char.IsControl(c)
            && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).ToArray();
        return new string(chars).Trim();
    }
}
