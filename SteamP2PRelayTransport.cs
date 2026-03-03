using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Netcode;
using UnityEngine;
using Steamworks;

[RequireComponent(typeof(USteamClient))]
public class SteamP2PRelayTransport : NetworkTransport
{
    private const int STEAM_CHANNEL_RELIABLE = 0;
    private const int STEAM_CHANNEL_UNRELIABLE = 1;

    private Dictionary<ulong, CSteamID> connectedClients = new();

    private bool steamInitialized = false;
    private CSteamID localSteamId;

    public override ulong ServerClientId => localSteamId.m_SteamID;

    public override void Initialize(NetworkManager networkManager = null)
    {
        if (!SteamAPI.Init())
        {
            Debug.LogError("SteamAPI failed to init.");
            return;
        }

        steamInitialized = true;
        localSteamId = SteamUser.GetSteamID();
        Debug.Log($"Steam Initialized: {localSteamId}");
    }

    public override bool StartServer()
    {
        if (!steamInitialized) return false;
        // We treat a server as simply "listening" for P2P packets
        return true;
    }

    public override bool StartClient()
    {
        if (!steamInitialized) return false;
        // Client side: nothing special here until PollEvent tries to receive
        return true;
    }

    public override void Shutdown()
    {
        SteamAPI.Shutdown();
        steamInitialized = false;
        connectedClients.Clear();
    }

    public override void DisconnectLocalClient()
    {
        foreach (var kvp in connectedClients)
        {
            CSteamID steamId = kvp.Value;
            SteamNetworking.CloseP2PSessionWithUser(steamId);
        }
        connectedClients.Clear();
    }

    public override void DisconnectRemoteClient(ulong clientId)
    {
        if (connectedClients.TryGetValue(clientId, out CSteamID steamId))
        {
            SteamNetworking.CloseP2PSessionWithUser(steamId);
            connectedClients.Remove(clientId);
        }
    }

    public override ulong GetCurrentRtt(ulong clientId)
    {
        return (ulong)USteamClient.GetPingToHost();
    }

    public override void Send(ulong clientId, ArraySegment<byte> payload, NetworkDelivery networkDelivery)
    {
        if (!connectedClients.ContainsKey(clientId))
            return;

        CSteamID steamId = connectedClients[clientId];
        EP2PSend sendType = networkDelivery switch
        {
            NetworkDelivery.Reliable => EP2PSend.k_EP2PSendReliable,
            NetworkDelivery.ReliableSequenced => EP2PSend.k_EP2PSendReliable,
            NetworkDelivery.ReliableFragmentedSequenced => EP2PSend.k_EP2PSendReliable,
            NetworkDelivery.Unreliable => EP2PSend.k_EP2PSendUnreliable,
            NetworkDelivery.UnreliableSequenced => EP2PSend.k_EP2PSendUnreliable,
            _ => EP2PSend.k_EP2PSendReliable,
        };

        SteamNetworking.SendP2PPacket(steamId, payload.Array, (uint)payload.Count, sendType, STEAM_CHANNEL_RELIABLE);
    }

    public override NetworkEvent PollEvent(out ulong clientId, out ArraySegment<byte> payload, out float receiveTime)
    {
        clientId = 0;
        payload = default;
        receiveTime = 0f;

        if (!steamInitialized)
            return NetworkEvent.Nothing;

        while (SteamNetworking.IsP2PPacketAvailable(out uint size, STEAM_CHANNEL_RELIABLE))
        {
            byte[] buffer = new byte[size];
            if (SteamNetworking.ReadP2PPacket(buffer, size, out uint bytesRead, out CSteamID remoteId, STEAM_CHANNEL_RELIABLE))
            {
                ulong id = remoteId.m_SteamID;
                if (!connectedClients.ContainsKey(id))
                {
                    connectedClients[id] = remoteId;
                    clientId = id;
                    payload = new ArraySegment<byte>(buffer, 0, (int)bytesRead);
                    receiveTime = Time.time;
                    return NetworkEvent.Connect;
                }

                clientId = id;
                payload = new ArraySegment<byte>(buffer, 0, (int)bytesRead);
                receiveTime = Time.time;
                return NetworkEvent.Data;
            }
        }

        return NetworkEvent.Nothing;
    }
}
