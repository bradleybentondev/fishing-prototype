using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using FishingGame.Core.Net;
using Steamworks;

namespace FishingGame.Net;

/// <summary>
/// ITransport over Steam's ISteamNetworkingMessages: connectionless P2P with NAT punch-through and relay.
/// Sessions are accepted only from peers the caller allows (current lobby members).
/// </summary>
public sealed class SteamTransport : ITransport, IDisposable
{
    public int Channel { get; set; }

    private readonly Func<ulong, bool> _allowPeer;
    private readonly Callback<SteamNetworkingMessagesSessionRequest_t> _sessionRequest;
    private readonly IntPtr[] _buffer = new IntPtr[64];

    public SteamTransport(Func<ulong, bool> allowPeer)
    {
        _allowPeer = allowPeer;
        _sessionRequest = Callback<SteamNetworkingMessagesSessionRequest_t>.Create(OnSessionRequest);
    }

    public ulong LocalId => SteamUser.GetSteamID().m_SteamID;

    /// <summary>Packets dropped on receipt because they were over the size cap.</summary>
    public int OversizedDropped { get; private set; }

    public unsafe bool Send(ulong to, ReadOnlySpan<byte> data, Delivery delivery)
    {
        var identity = new SteamNetworkingIdentity();
        identity.SetSteamID(new CSteamID(to));
        int flags = (delivery == Delivery.Reliable
            ? Constants.k_nSteamNetworkingSend_Reliable
            : Constants.k_nSteamNetworkingSend_Unreliable) | Constants.k_nSteamNetworkingSend_AutoRestartBrokenSession;

        fixed (byte* ptr = data)
        {
            return SteamNetworkingMessages.SendMessageToUser(ref identity, (IntPtr)ptr, (uint)data.Length, flags, Channel)
                == EResult.k_EResultOK;
        }
    }

    public int Receive(List<ReceivedPacket> into, int max = 64)
    {
        int n = SteamNetworkingMessages.ReceiveMessagesOnChannel(Channel, _buffer, Math.Min(max, _buffer.Length));
        int added = 0;
        for (int i = 0; i < n; i++)
        {
            try
            {
                var msg = SteamNetworkingMessage_t.FromIntPtr(_buffer[i]);
                if (msg.m_cbSize <= 0 || msg.m_cbSize > ProtocolLimits.MaxMessageBytes) { OversizedDropped++; continue; }
                var bytes = new byte[msg.m_cbSize];
                Marshal.Copy(msg.m_pData, bytes, 0, msg.m_cbSize);
                into.Add(new ReceivedPacket(msg.m_identityPeer.GetSteamID().m_SteamID, bytes));
                added++;
            }
            finally
            {
                SteamNetworkingMessage_t.Release(_buffer[i]);
            }
        }
        return added;
    }

    /// <summary>
    /// Steam's own round-trip estimate to a peer, and whether traffic goes through Valve's relay.
    /// Null until the session to that peer is connected.
    /// </summary>
    public (int PingMs, bool Relayed)? Quality(ulong peer)
    {
        var identity = new SteamNetworkingIdentity();
        identity.SetSteamID(new CSteamID(peer));
        var state = SteamNetworkingMessages.GetSessionConnectionInfo(ref identity, out var info, out var status);
        if (state != ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected || status.m_nPing < 0)
            return null;
        return (status.m_nPing, (info.m_nFlags & Constants.k_nSteamNetworkConnectionInfoFlags_Relayed) != 0);
    }

    /// <summary>Closes the P2P session with a peer that left, so a stale session can't linger into the next lobby.</summary>
    public void ClosePeer(ulong id)
    {
        var identity = new SteamNetworkingIdentity();
        identity.SetSteamID(new CSteamID(id));
        SteamNetworkingMessages.CloseSessionWithUser(ref identity);
    }

    private void OnSessionRequest(SteamNetworkingMessagesSessionRequest_t request)
    {
        var identity = request.m_identityRemote;
        if (_allowPeer(identity.GetSteamID().m_SteamID))
            SteamNetworkingMessages.AcceptSessionWithUser(ref identity);
    }

    public void Dispose() => _sessionRequest.Dispose();
}
