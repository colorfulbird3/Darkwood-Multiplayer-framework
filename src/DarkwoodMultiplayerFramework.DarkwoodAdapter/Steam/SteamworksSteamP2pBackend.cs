using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using BepInEx.Logging;
using DarkwoodMultiplayerFramework.Network;
using Steamworks;

namespace DarkwoodMultiplayerFramework.DarkwoodAdapter;

/// <summary>
/// Steamworks.NET implementation of the Steam P2P transport boundary.
/// Uses SteamNetworkingSockets (P2P virtual ports, NAT traversal/relay, reliable messages)
/// and SteamFriends Rich Presence ("connect") plus GameRichPresenceJoinRequested_t.
/// Callbacks only enqueue data; all transport work happens on the Unity main thread.
/// </summary>
internal sealed class SteamworksSteamP2pBackend : ISteamP2pBackend
{
    private readonly ManualLogSource? log;
    private readonly ConcurrentQueue<SteamP2pBackendEvent> events = new ConcurrentQueue<SteamP2pBackendEvent>();
    private readonly ConcurrentQueue<SteamP2pJoinRequest> joinRequests = new ConcurrentQueue<SteamP2pJoinRequest>();
    private readonly Callback<SteamNetConnectionStatusChangedCallback_t> connectionCallback;
    private readonly Callback<GameRichPresenceJoinRequested_t> joinCallback;
    private readonly IntPtr[] receivePointers = new IntPtr[SteamP2pTransportLimits.ReceiveBatchSize];
    private readonly ulong localSteamId;
    private bool disposed;
    private bool relayInitialized;
    internal Func<bool>? AllowIncoming;
    private readonly Dictionary<ulong, SteamSendQueue> sends = new();
    private readonly Dictionary<ulong, ulong> accepted = new();

    internal bool IsFriend(ulong id)
    {
        var peer = new CSteamID(id);
        return id != LocalSteamId && peer.IsValid() &&
            SteamFriends.GetFriendRelationship(peer) == EFriendRelationship.k_EFriendRelationshipFriend;
    }

    public SteamworksSteamP2pBackend(ManualLogSource? log = null)
    {
        this.log = log;
        localSteamId = SteamUser.GetSteamID().m_SteamID;
        if (localSteamId == 0) throw new InvalidOperationException("Steam user is not logged on.");
        try
        {
            connectionCallback = new Callback<SteamNetConnectionStatusChangedCallback_t>(OnConnectionStatusChanged);
            joinCallback = new Callback<GameRichPresenceJoinRequested_t>(OnJoinRequested);
        }
        catch
        {
            try { connectionCallback?.Dispose(); } catch { }
            try { joinCallback?.Dispose(); } catch { }
            throw;
        }
    }

    public bool IsAvailable => !disposed;
    public ulong LocalSteamId => localSteamId;

    public void InitRelayNetworkAccess()
    {
        if (disposed || relayInitialized) return;
        try
        {
            SteamNetworkingUtils.InitRelayNetworkAccess();
            relayInitialized = true;
        }
        catch (Exception error)
        {
            log?.LogWarning("[P2P] InitRelayNetworkAccess failed: " + error.Message);
        }
    }

    public ulong CreateListenSocket(int virtualPort)
    {
        if (disposed || virtualPort <= 0 || virtualPort > 65535) return 0;
        var socket = SteamNetworkingSockets.CreateListenSocketP2P(virtualPort, 0, Array.Empty<SteamNetworkingConfigValue_t>());
        return socket.m_HSteamListenSocket;
    }

    public void CloseListenSocket(ulong socket)
    {
        if (disposed || socket == 0) return;
        try { SteamNetworkingSockets.CloseListenSocket(new HSteamListenSocket((uint)socket)); }
        catch (Exception error) { log?.LogWarning("[P2P] CloseListenSocket failed: " + error.Message); }
    }

    public ulong ConnectP2P(ulong remoteSteamId, int virtualPort)
    {
        if (disposed || remoteSteamId == 0 || virtualPort <= 0 || virtualPort > 65535) return 0;
        if (!IsFriend(remoteSteamId)) return 0;
        var identity = new SteamNetworkingIdentity();
        identity.Clear();
        identity.SetSteamID64(remoteSteamId);
        var connection = SteamNetworkingSockets.ConnectP2P(ref identity, virtualPort, 0, Array.Empty<SteamNetworkingConfigValue_t>());
        return connection.m_HSteamNetConnection;
    }

    public bool AcceptConnection(ulong connection)
    {
        if (disposed || connection == 0) return false;
        var handle = new HSteamNetConnection((uint)connection);
        if (AllowIncoming?.Invoke() != true || accepted.Count >= 8 ||
            !SteamNetworkingSockets.GetConnectionInfo(handle, out var info)) return false;
        var remote = info.m_identityRemote.GetSteamID64();
        if (!IsFriend(remote) || accepted.ContainsValue(remote)) return false;
        if (SteamNetworkingSockets.AcceptConnection(handle) != EResult.k_EResultOK) return false;
        accepted[connection] = remote;
        return true;
    }

    public bool CloseConnection(ulong connection, int reason, string debug)
    {
        if (disposed || connection == 0) return false;
        sends.Remove(connection);
        accepted.Remove(connection);
        try { return SteamNetworkingSockets.CloseConnection(new HSteamNetConnection((uint)connection), reason, debug ?? string.Empty, false); }
        catch (Exception error) { log?.LogWarning("[P2P] CloseConnection failed: " + error.Message); return false; }
    }

    public bool SendReliable(ulong connection, byte[] data, int offset, int count)
    {
        if (disposed || connection == 0 || data == null) return false;
        if (offset < 0 || count <= 0 || offset + count > data.Length) return false;
        if (count > SteamP2pTransportLimits.MaxMessageBytes || count > Constants.k_cbMaxSteamNetworkingSocketsMessageSizeSend) return false;
        if (!sends.TryGetValue(connection, out var queue))
            sends[connection] = queue = new SteamSendQueue((buffer,start,length) => Write(connection,buffer,start,length));
        if (!queue.Send(data,offset,count)) FailSend(connection);
        return true; // deliver fatal errors during Tick, outside the caller's send loop
    }

    private void FailSend(ulong connection)
    {
        log?.LogWarning("[P2P] Steam 发送失败或积压超限，正在断开连接。");
        CloseConnection(connection, 1002, "send failed");
        events.Enqueue(new SteamP2pBackendEvent { Connection = connection, State = SteamP2pConnectionState.Dead });
    }

    private SteamWriteResult Write(ulong connection, byte[] data, int offset, int count)
    {
        var pinned = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            var pointer = pinned.AddrOfPinnedObject();
            if (offset != 0) pointer = IntPtr.Add(pointer, offset);
            var result = SteamNetworkingSockets.SendMessageToConnection(
                new HSteamNetConnection((uint)connection),
                pointer,
                (uint)count,
                Constants.k_nSteamNetworkingSend_ReliableNoNagle,
                out _);
            if (result == EResult.k_EResultOK) return SteamWriteResult.Sent;
            if (result == EResult.k_EResultLimitExceeded) return SteamWriteResult.Busy;
            log?.LogWarning($"[P2P] SendMessageToConnection failed result={result} bytes={count}");
            return SteamWriteResult.Failed;
        }
        catch (Exception error)
        {
            log?.LogWarning("[P2P] SendReliable failed: " + error.Message);
            return SteamWriteResult.Failed;
        }
        finally
        {
            pinned.Free();
        }
    }

    public int ReceiveMessages(ulong connection, List<byte[]> output, int maxMessages)
    {
        if (disposed || connection == 0 || output == null || maxMessages <= 0) return 0;
        var limit = Math.Min(maxMessages, receivePointers.Length);
        Array.Clear(receivePointers, 0, limit);
        int received;
        try
        {
            received = SteamNetworkingSockets.ReceiveMessagesOnConnection(
                new HSteamNetConnection((uint)connection), receivePointers, limit);
        }
        catch (Exception error)
        {
            log?.LogWarning("[P2P] ReceiveMessagesOnConnection failed: " + error.Message);
            return 0;
        }
        if (received <= 0) return 0;
        for (var i = 0; i < received && i < limit; i++)
        {
            var pointer = receivePointers[i];
            if (pointer == IntPtr.Zero) continue;
            try
            {
                var message = SteamNetworkingMessage_t.FromIntPtr(pointer);
                if (message.m_cbSize < 0 || message.m_cbSize > SteamP2pTransportLimits.MaxMessageBytes)
                {
                    log?.LogWarning($"[P2P] dropped invalid message size={message.m_cbSize}");
                    continue;
                }
                if (message.m_cbSize == 0)
                {
                    output.Add(Array.Empty<byte>());
                    continue;
                }
                var data = new byte[message.m_cbSize];
                Marshal.Copy(message.m_pData, data, 0, message.m_cbSize);
                output.Add(data);
            }
            catch (Exception error)
            {
                log?.LogWarning("[P2P] receive message decode failed: " + error.Message);
            }
            finally
            {
                SteamNetworkingMessage_t.Release(pointer);
                receivePointers[i] = IntPtr.Zero;
            }
        }
        return output.Count;
    }

    public void PollEvents(List<SteamP2pBackendEvent> output)
    {
        if (output == null) return;
        ulong failed = 0;
        foreach (var entry in sends)
            if (!entry.Value.Flush()) { failed = entry.Key; break; }
        if (failed != 0) FailSend(failed);
        while (events.TryDequeue(out var change))
        {
            if (change.State == SteamP2pConnectionState.Dead)
            {
                accepted.Remove(change.Connection);
                sends.Remove(change.Connection);
            }
            output.Add(change);
        }
    }

    public void PollJoinRequests(List<SteamP2pJoinRequest> output)
    {
        if (output == null) return;
        while (joinRequests.TryDequeue(out var request)) output.Add(request);
    }

    public bool SetRichPresence(string key, string value)
    {
        if (disposed) return false;
        try { return SteamFriends.SetRichPresence(key, value); }
        catch (Exception error)
        {
            log?.LogWarning("[P2P] SetRichPresence failed: " + error.Message);
            return false;
        }
    }

    public void ClearRichPresence()
    {
        if (disposed) return;
        try { SteamFriends.SetRichPresence("connect", null!); SteamFriends.SetRichPresence("status", null!); }
        catch (Exception error) { log?.LogWarning("[P2P] ClearRichPresence failed: " + error.Message); }
    }

    public string GetLaunchCommandLine()
    {
        if (disposed) return string.Empty;
        try
        {
            var length = SteamApps.GetLaunchCommandLine(out var commandLine, 4096);
            if (length >= 0 && !string.IsNullOrEmpty(commandLine)) return commandLine!;
        }
        catch (Exception error)
        {
            log?.LogWarning("[P2P] GetLaunchCommandLine failed: " + error.Message);
        }
        return string.Empty;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { connectionCallback?.Dispose(); } catch { }
        try { joinCallback?.Dispose(); } catch { }
        while (events.TryDequeue(out _)) { }
        while (joinRequests.TryDequeue(out _)) { }
    }

    private void OnConnectionStatusChanged(SteamNetConnectionStatusChangedCallback_t change)
    {
        if (disposed) return;
        try
        {
            var info = change.m_info;
            events.Enqueue(new SteamP2pBackendEvent
            {
                Connection = change.m_hConn.m_HSteamNetConnection,
                State = (SteamP2pConnectionState)info.m_eState,
                OldState = (SteamP2pConnectionState)change.m_eOldState,
                ListenSocket = info.m_hListenSocket.m_HSteamListenSocket,
                Incoming = info.m_hListenSocket.m_HSteamListenSocket != 0,
                RemoteSteamId = info.m_identityRemote.GetSteamID64(),
                Debug = info.m_szEndDebug ?? string.Empty
            });
        }
        catch (Exception error)
        {
            log?.LogWarning("[P2P] connection callback decode failed: " + error.Message);
        }
    }

    private void OnJoinRequested(GameRichPresenceJoinRequested_t request)
    {
        if (disposed) return;
        try
        {
            joinRequests.Enqueue(new SteamP2pJoinRequest
            {
                FriendSteamId = request.m_steamIDFriend.m_SteamID,
                ConnectString = request.m_rgchConnect ?? string.Empty
            });
        }
        catch (Exception error)
        {
            log?.LogWarning("[P2P] join request callback decode failed: " + error.Message);
        }
    }
}
