using System.Linq;
using System.Numerics;
using Content.Server.Administration;
using Content.Server.Station.Systems;
using Content.Shared.Administration;
using Content.Shared.Bay14;
using Content.Shared.GameTicking;
using Content.Shared.GameTicking.Components;
using Content.Shared.GameTicking.Rules;
using Content.Shared.Interaction;
using Content.Shared.Mobs.Components;
using Robust.Server.GameObjects;
using Robust.Server.GameStates;
using Robust.Server.Player;
using Robust.Shared.Console;
using Robust.Shared.EntitySerialization;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Enums;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Utility;

namespace Content.Server.Bay14;

[RegisterComponent]
public sealed partial class Bay14BenchComponent : Component
{
    [DataField(required: true)] public ResPath Upper;
    [DataField(required: true)] public ResPath Lower;
    [DataField(required: true)] public Vector2 Anchor;
    [DataField(required: true)] public Vector2 UpperSpawn;
    [DataField(required: true)] public Vector2 LowerSpawn;
}

public sealed partial class Bay14BenchSystem : GameRuleSystem<Bay14BenchComponent>
{
    [Dependency] private MapLoaderSystem _loader = default!;
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private ViewSubscriberSystem _views = default!;
    [Dependency] private IPlayerManager _players = default!;
    [Dependency] private ServerStationSystem _station = default!;

    private Bay14BenchComponent? _bench;
    private EntityUid _camera;
    private MapId _upper;
    private MapId _lower;
    private bool _open;
    private bool _probe;
    private bool _project;
    private readonly List<EntityUid> _candidates = new();
    private readonly Dictionary<ICommonSession, EntityUid> _watching = new();

    public override void Initialize()
    {
        base.Initialize();
        _players.PlayerStatusChanged += OnStatus;
        SubscribeLocalEvent<ExpandPvsEvent>(OnExpand);
        SubscribeLocalEvent<RoundEndMessageEvent>(_ => CloseView());
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ => CloseView());
    }

    public override void Shutdown()
    {
        _players.PlayerStatusChanged -= OnStatus;
        base.Shutdown();
    }

    private void OnStatus(object? sender, SessionStatusEventArgs args)
    {
        // The last disconnect can pause simulation before the next Update.
        if (args.NewStatus != SessionStatus.InGame && _watching.ContainsKey(args.Session))
            Stop(args.Session);
        if (args.NewStatus == SessionStatus.Disconnected)
            _revisions.Remove(args.Session);
    }

    protected override void Started(Entity<Bay14BenchComponent, GameRuleComponent> rule, ref GameRuleStartedEvent args)
    {
        if (_bench != null)
            return;

        var config = rule.Comp1;
        _benchLowerPath = config.Lower;
        if (!Load(config.Upper, config.Anchor, config.UpperSpawn, out _upper))
            return;
        if (!Load(config.Lower, config.Anchor, config.LowerSpawn, out _lower))
        {
            _maps.DeleteMap(_upper);
            return;
        }

        _camera = Spawn(null, new MapCoordinates(config.Anchor, _lower));
        _bench = config;
        _open = false;
        Log.Info($"Bay14 ready Z=0 {_upper}, Z=-1 {_lower}. Closed by default. Local diagnostic only.");
    }

    private bool Load(ResPath path, Vector2 center, Vector2 spawn, out MapId id)
    {
        id = MapId.Nullspace;
        var options = DeserializationOptions.Default with { InitializeMaps = true };
        if (!_loader.TryLoadMap(path, out var map, out var grids, options))
            return false;

        id = map.Value.Comp.MapId;
        if (grids.Count == 1)
        {
            var grid = grids.Single();
            if (path == _benchLowerPath)
                _lowerGrid = grid.Owner;
            if (_transform.GetWorldPosition(grid.Owner) == Vector2.Zero &&
                _transform.GetWorldRotation(grid.Owner) == Angle.Zero &&
                grid.Comp.TileSize == 1 &&
                !_maps.GetTileRef(grid, new MapCoordinates(center, id)).Tile.IsEmpty &&
                !_maps.GetTileRef(grid, new MapCoordinates(spawn, id)).Tile.IsEmpty)
                return true;
        }

        Log.Error($"Invalid Bay14 grid or anchor in {path}");
        _maps.DeleteMap(id);
        return false;
    }

    public bool Control(string[] args)
    {
        if (_bench == null)
            return false;
        if (args.Length == 1 && ConfigureFixture(args[0]))
            return true;
        if (args.Length == 1 && args[0] is "project" or "fidelity" or "probe" or "legacy" or "close")
        {
            CloseView();
            _open = args[0] != "close";
            _probe = args[0] == "probe";
            _textured = args[0] == "fidelity";
            _project = _textured || args[0] == "project";
            if (_open && !_project)
                Log.Warning("Bay14 unsafe local diagnostic. Hidden state can be disclosed.");
            return true;
        }

        if (args.Length == 2 && args[0] == "join" &&
            _players.TryGetSessionByUsername(args[1], out var joining) &&
            joining.AttachedEntity == null && joining.Status == SessionStatus.InGame &&
            _station.GetStations().FirstOrNull() is { } station)
        {
            GameTicker.MakeJoinGame(joining, station, "Passenger");
            return true;
        }

        if (args.Length != 2 || args[0] is not ("upper" or "lower" or "hidden" or "away") ||
            !_players.TryGetSessionByUsername(args[1], out var player) ||
            player.AttachedEntity is not { } body)
            return false;

        _transform.SetMapCoordinates(body, args[0] switch
        {
            "upper" => new MapCoordinates(_bench.UpperSpawn, _upper),
            "away" => new MapCoordinates(new Vector2(6.5f, 3.5f), _upper),
            "hidden" => new MapCoordinates(new Vector2(6.5f, 4.5f), _lower),
            _ => new MapCoordinates(_bench.LowerSpawn, _lower),
        });
        if (args[0] == "upper" && !_open)
            SendFrame(player, false, 0, 0);
        return true;
    }

    // Non-recursive counterexample only. Do not query ECS from parallel PVS workers.
    private void OnExpand(ref ExpandPvsEvent args)
    {
        if (!_probe || !_watching.TryGetValue(args.Session, out var body) ||
            args.Session.AttachedEntity != body || _candidates.Count == 0)
            return;
        (args.Entities ??= new()).AddRange(_candidates);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        if (_bench == null)
            return;

        foreach (var (session, body) in _watching.ToArray())
        {
            if (session.AttachedEntity != body || !CanSee(session, body))
                Stop(session);
        }

        if (!_open)
            return;
        _candidates.Clear();
        if (_probe)
        {
            var query = EntityQueryEnumerator<TransformComponent, MetaDataComponent>();
            while (query.MoveNext(out var uid, out var xform, out var meta))
            {
                if (xform.MapID != _lower || xform.ParentUid != xform.GridUid ||
                    !(meta.EntityPrototype?.ID == "CrateEmergencyExplosive" || HasComp<MobStateComponent>(uid)))
                    continue;
                var pos = _transform.GetMapCoordinates(uid);
                var delta = Vector2.Abs(pos.Position - _bench.Anchor);
                if (delta.X < 0.5f && delta.Y < 0.5f &&
                    _interaction.InRangeUnobstructed(new MapCoordinates(_bench.Anchor, _lower), pos,
                        predicate: e => e == uid))
                    _candidates.Add(uid);
            }
        }
        foreach (var session in _players.Sessions)
        {
            if (_watching.ContainsKey(session) || session.AttachedEntity is not { } body || !CanSee(session, body))
                continue;
            if (!_probe && !_project)
                _views.AddViewSubscriber(_camera, session);
            _watching.Add(session, body);
            if (!_project)
                RaiseNetworkEvent(new DeckViewEvent(_upper, _lower, _bench.Anchor, true), session);
            Log.Info($"Bay14 subscribed {session.Name}, total {_watching.Count}");
        }
        if (_project)
            Project(frameTime);
    }

    private bool CanSee(ICommonSession session, EntityUid body)
    {
        return _open && session.Status == SessionStatus.InGame &&
               System.Net.IPAddress.IsLoopback(session.Channel.RemoteEndPoint.Address) &&
               Exists(_camera) && HasComp<MobStateComponent>(body) &&
               TryComp(body, out TransformComponent? transform) && transform.MapID == _upper &&
               _interaction.InRangeUnobstructed(_transform.GetMapCoordinates(body),
                   new MapCoordinates(_bench!.Anchor, _upper), 3f);
    }

    private void Stop(ICommonSession session)
    {
        _watching.Remove(session);
        _previousPeople.Remove(session);
        if (!_probe && !_project)
            _views.RemoveViewSubscriber(_camera, session);
        if (session.Status == SessionStatus.InGame)
        {
            if (_project)
                SendFrame(session, false, 0, 0);
            else
                RaiseNetworkEvent(new DeckViewEvent(_upper, _lower, _bench!.Anchor, false), session);
        }
        Log.Info($"Bay14 unsubscribed {session.Name}, total {_watching.Count}");
    }

    private void CloseView()
    {
        foreach (var session in _watching.Keys.ToArray())
            Stop(session);
        _candidates.Clear();
        _open = false;
        _probe = false;
        _project = false;
        _textured = false;
        _delay = 0;
    }

    protected override void Ended(Entity<Bay14BenchComponent> rule, ref GameRuleEndedEvent args)
    {
        if (_bench != rule.Comp)
            return;
        CloseView();
        _bench = null;
        QueueDel(_camera);
    }
}

[AdminCommand(AdminFlags.Admin)]
public sealed partial class Bay14ViewCommand : IConsoleCommand
{
    [Dependency] private IEntityManager _entities = default!;
    public string Command => "bayview";
    public string Description => "Control the Bay14 visibility lab";
    public string Help => "bayview join|upper|lower|hidden|away <username> or project|fidelity|close|empty|fill|swap|park|center|offset (unsafe local tests: probe, legacy)";

    public void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (shell.Player != null || !_entities.System<Bay14BenchSystem>().Control(args))
            shell.WriteError(Help);
    }
}
