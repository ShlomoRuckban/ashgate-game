using System;
using System.Collections.Generic;
using Ashgate.Online.Instances;
using Ashgate.Online.Protocol;
using Godot;

namespace Ashgate.Online;

/// <summary>
/// One end of the town-dungeon control link over ENet on the loopback address: the town listens (<see cref="Listen"/>), each dungeon
/// connects (<see cref="Connect"/>). Messages use <see cref="ControlLink.Catalog"/>, each with its kind's delivery and channel; the
/// game's catalog never reads them. <see cref="Poll"/> hands over connects, then packets, then closes, so a goodbye queued before a
/// drop is read. The dungeon's end talks to peer 1 (the town).
/// </summary>
public sealed class ControlLinkPeer : IDisposable
{
    public const int ServerPeer = 1;

    private readonly ENetMultiplayerPeer _peer;
    private readonly HashSet<int> _connected = [];
    private readonly List<int> _joined = [];
    private readonly List<int> _dropped = [];

    private ControlLinkPeer(ENetMultiplayerPeer peer)
    {
        _peer = peer;
        _peer.PeerConnected += OnConnected;
        _peer.PeerDisconnected += OnDisconnected;
    }

    /// <summary>Connections open now.</summary>
    public int Count => _connected.Count;

    public static ControlLinkPeer? Listen(int port, int maxLinks, out string? error)
    {
        var peer = new ENetMultiplayerPeer();
        peer.SetBindIP("127.0.0.1");
        var err = peer.CreateServer(port, Math.Max(1, maxLinks), MessageCatalog.MaxChannel);
        error = err == Error.Ok ? null : $"the control link's port {port} on 127.0.0.1 can't be opened ({err})";
        return err == Error.Ok ? new ControlLinkPeer(peer) : null;
    }

    public static ControlLinkPeer? Connect(string host, int port, out string? error)
    {
        var peer = new ENetMultiplayerPeer();
        var err = peer.CreateClient(host, port, MessageCatalog.MaxChannel);
        error = err == Error.Ok ? null : $"the control link to {host}:{port} can't be opened ({err})";
        return err == Error.Ok ? new ControlLinkPeer(peer) : null;
    }

    public bool IsConnected(int id) => _connected.Contains(id);

    public void Poll(Action<int> connected, Action<int, byte[]> packet, Action<int> closed)
    {
        // ENet closes a client's peer when the town drops the link, and polling a closed peer logs an engine error.
        if (_peer.GetConnectionStatus() != MultiplayerPeer.ConnectionStatus.Disconnected) _peer.Poll();
        foreach (var id in _joined) connected(id);
        _joined.Clear();
        while (_peer.GetAvailablePacketCount() > 0)
        {
            var id = _peer.GetPacketPeer();
            packet(id, _peer.GetPacket());
        }
        foreach (var id in _dropped) closed(id);
        _dropped.Clear();
    }

    /// <summary>Sends a control-link message; false (with why) when it can't be encoded or the link isn't open.</summary>
    public bool Send(int id, IMessage message, out string? error)
    {
        error = null;
        if (!_connected.Contains(id))
        {
            error = $"link {id} isn't open";
            return false;
        }
        if (!MessageCodec.TryEncode(message, out var bytes, out var refusal, ControlLink.Catalog))
        {
            error = $"{message.Kind} couldn't be encoded ({refusal})";
            return false;
        }
        var type = ControlLink.Catalog.Find((byte)message.Kind)!;
        _peer.SetTargetPeer(id);
        EnetTransport.Put(_peer, bytes, type);
        return true;
    }

    /// <summary>Closes a link after its queued packets went out.</summary>
    public void CloseLater(int id)
    {
        if (_connected.Contains(id)) _peer.GetPeer(id)?.PeerDisconnectLater();
    }

    public void Dispose()
    {
        _peer.PeerConnected -= OnConnected;
        _peer.PeerDisconnected -= OnDisconnected;
        _peer.Close();
        _connected.Clear();
    }

    private void OnConnected(long id)
    {
        _connected.Add((int)id);
        _joined.Add((int)id);
    }

    private void OnDisconnected(long id)
    {
        _connected.Remove((int)id);
        _dropped.Add((int)id);
    }
}
