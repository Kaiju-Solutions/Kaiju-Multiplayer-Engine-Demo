using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
#if CA_KAIJUSOLUTIONS_MULTIPLAYER
using System.Threading;
using System.Threading.Tasks;
using KaijuSolutions.MultiplayerEngine;
using KaijuSolutions.MultiplayerEngine.Netcode;
#endif
/// <summary>
/// Spawns an owned ghost for each connection in the host world.
/// </summary>
#if CA_KAIJUSOLUTIONS_MULTIPLAYER
public sealed class DemoNetworking : KaijuHostMigrationParticipant
#else
public sealed class DemoNetworking : MonoBehaviour
#endif
{
    [SerializeField] private Player playerPrefab;
    private readonly List<(Connection Connection, Player Player)> _players = new();
#if CA_KAIJUSOLUTIONS_MULTIPLAYER
    private KaijuTransport _transport;
    private readonly Dictionary<ulong, Pose> _observed = new();
    private readonly Dictionary<ulong, Pose> _pending = new();

    public override string MigrationKey => "demo-players";

    protected override void OnEnable()
    {
        base.OnEnable();
        KaijuMultiplayer.OnShutdown += ClearSession;
    }

    protected override void OnDisable()
    {
        KaijuMultiplayer.OnShutdown -= ClearSession;
        base.OnDisable();
    }

    private void ClearSession()
    {
        _observed.Clear();
        _pending.Clear();
    }

    // Keep the last replicated pose even if Netcode despawns the ghost before ownership changes.
    internal void Observe(ulong peer, Transform body)
    {
        if (peer != 0 && KaijuMultiplayer.NetworkState is KaijuNetworkState.Connected or KaijuNetworkState.Hosting)
        {
            _observed[peer] = new Pose(body.position, body.rotation);
        }
    }

    public override Task<object> CaptureLocalMigrationStateAsync(KaijuHostMigrationContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<object>(context.IsNewHost ? new Dictionary<ulong, Pose>(_observed) : null);
    }

    public override Task RestoreLocalMigrationStateAsync(KaijuHostMigrationContext context, object state, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _pending.Clear();
        if (context.IsNewHost && state is Dictionary<ulong, Pose> snapshot)
        {
            foreach (KaijuPeerId peer in KaijuMultiplayer.Peers)
            {
                if (snapshot.TryGetValue(peer.Value, out Pose pose))
                {
                    _pending[peer.Value] = pose;
                }
            }
        }
        return Task.CompletedTask;
    }

    private void Awake()
    {
        _transport = FindAnyObjectByType<KaijuTransport>();
        if (_transport == null)
        {
            _transport = gameObject.AddComponent<KaijuTransport>();
        }
    }
#endif
    private void Update()
    {
#if CA_KAIJUSOLUTIONS_MULTIPLAYER
        NetcodeWorld server = _transport.ServerWorld;
#else
        NetcodeWorld server = ClientServerBootstrap.ServerWorld;
#endif
        for (int i = _players.Count - 1; i >= 0; i--)
        {
            (Connection connection, Player player) = _players[i];
            if (connection.World != server || !connection.IsValid() || connection.GetConnectionState() != ConnectionState.State.Connected)
            {
                if (player != null)
                {
                    Destroy(player.gameObject);
                }
                _players.RemoveAt(i);
            }
        }
        if (server == null || !server.IsCreated || !server.Listening())
        {
            return;
        }
#if CA_KAIJUSOLUTIONS_MULTIPLAYER
        // Wait for the promoted host to restore its snapshot before creating any replacement ghosts.
        if (KaijuMultiplayer.NetworkState != KaijuNetworkState.Hosting)
        {
            return;
        }
#endif
        Spawn(server.LocalConnection);
        foreach (Connection connection in server.AllConnections)
        {
            Spawn(connection);
        }
    }

    private void Spawn(Connection connection)
    {
        if (!connection.IsValid() || connection.GetConnectionState() != ConnectionState.State.Connected)
        {
            return;
        }
        foreach ((Connection existing, Player _) in _players)
        {
            if (existing.World == connection.World && existing.ConnectionEntity == connection.ConnectionEntity)
            {
                return;
            }
        }
#if CA_KAIJUSOLUTIONS_MULTIPLAYER
        // The transport associates the verified lobby peer with its Netcode connection.
        if (!connection.World.EntityManager.HasComponent<KaijuPeer>(connection.ConnectionEntity))
        {
            return;
        }
        ulong peer = connection.World.EntityManager.GetComponentData<KaijuPeer>(connection.ConnectionEntity).Value;
        if (peer == 0)
        {
            return;
        }
        if (!_pending.Remove(peer, out Pose spawn))
        {
            spawn = new Pose(transform.position, playerPrefab.transform.rotation);
        }
#else
        Pose spawn = new(transform.position, playerPrefab.transform.rotation);
#endif
        // Netcode needs a spawned entity before accepting the owner and profile.
        Player player = Instantiate(playerPrefab, spawn.position, spawn.rotation);
        player.Ghost.Spawn();
        player.Ghost.OwnerNetworkId = connection.NetworkId;
#if CA_KAIJUSOLUTIONS_MULTIPLAYER
        player.Peer.Value = peer;
#endif
        _players.Add((connection, player));
    }
}