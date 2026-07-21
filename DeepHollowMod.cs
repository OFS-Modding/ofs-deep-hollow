using System.Runtime.InteropServices;
using OFS.Sdk;

namespace OFS.DeepHollow;

public sealed class DeepHollowMod : IOFSMod
{
    public const string SiteRootName = "OFS Deep Hollow Site";
    public static readonly UnityVector3 SiteArrival = new(4000f, 52f, 4030f);
    private const string AcquireMiningFieldTopic = "deep-hollow/mining-field/acquire";
    private const string ReleaseMiningFieldTopic = "deep-hollow/mining-field/release";

    private readonly List<IDisposable> _resources = [];
    private readonly List<UnityObject> _objects = [];
    private IModContext? _context;
    private UnityObject _siteRoot;
    private UnityObject _entrance;
    private IMiningAreaSpawner? _spawner;
    private readonly List<UnityObject> _suspendedSpawners = [];
    private UnityObject _pickup;
    private UnityObject _profile;
    private UnityVector3 _returnPosition;
    private UnityQuaternion _returnRotation = UnityQuaternion.Identity;
    private bool _initialized;
    private bool _initializing;
    private int _retryFrames;
    private bool _enterRequested;
    private int _waitLogFrames;
    private bool _loadCompleted;
    private int _visualRefreshFrames;
    private readonly HashSet<string> _miningFieldLeases = new(StringComparer.Ordinal);
    private bool _playerInside;

    public void Load(IModContext context)
    {
        _context = context;
        context.Events.LoadCompleted += OnLoadCompleted;
        _resources.Add(context.Messages.Subscribe(
            AcquireMiningFieldTopic,
            message => SetMiningFieldLease(message.SenderModId, acquire: true)));
        _resources.Add(context.Messages.Subscribe(
            ReleaseMiningFieldTopic,
            message => SetMiningFieldLease(message.SenderModId, acquire: false)));
        _resources.Add(context.Mechanics.Register(new MechanicDefinition(
            "deep-hollow-bootstrap",
            _ => Update())));
        if (context.Input.IsAvailable)
        {
            _resources.Add(context.Input.Register(new ModInputActionDefinition(
                "deep-hollow-travel",
                InputBinding.ForKey(ModKey.F8),
                _ => ToggleTravel(),
                CapturePolicy: InputCapturePolicy.NoFrameworkUi)));
        }
        context.Log.Info("Deep Hollow loaded; waiting for a local Factory host.");
    }

    public void Unload()
    {
        StopMiningField();
        for (var index = _resources.Count - 1; index >= 0; --index)
            _resources[index].Dispose();
        _resources.Clear();
        if (_context is not null)
        {
            if (!_entrance.IsNull) _context.Unity.Destroy(_entrance);
            if (!_siteRoot.IsNull) _context.Unity.Destroy(_siteRoot);
        }
        _objects.Clear();
        if (_context is not null) _context.Events.LoadCompleted -= OnLoadCompleted;
        _context = null;
    }

    private void TryInitialize()
    {
        if (_retryFrames > 0)
        {
            _retryFrames--;
            return;
        }
        if (_initialized || _initializing || _context is null ||
            !_context.Network.IsServerActive) return;
        var player = _context.Players.Local;
        if (player is null) return;

        _initializing = true;
        try
        {
            BuildSite(player);
            PrepareMiningProfile();
            _initialized = true;
            _context.Log.Info(
                "DEEP_HOLLOW_READY: site and mining profile prepared.");
        }
        catch (Exception exception)
        {
            _retryFrames = 300;
            _context.Log.Error(exception, "DEEP_HOLLOW_INITIALIZATION_FAILED");
        }
        finally
        {
            _initializing = false;
        }
    }

    private void Update()
    {
        TryInitialize();
        if (_initialized && _enterRequested)
        {
            EnterSite();
        }
        if (_visualRefreshFrames > 0 && --_visualRefreshFrames == 0)
        {
            RefreshSiteVisuals();
        }
        if (_initialized && _loadCompleted && _miningFieldLeases.Count > 0 &&
            _spawner is not { IsAlive: true })
        {
            StartMiningField();
            MatchSiteLayerToMiningNodes();
            _context?.Log.Info($"DEEP_HOLLOW_FIELD_ACQUIRED: leases={_miningFieldLeases.Count}.");
        }
    }

    private void BuildSite(IPlayer player)
    {
        var context = _context!;
        _siteRoot = context.Unity.CreateGameObject(SiteRootName);
        context.Unity.DontDestroyOnLoad(_siteRoot);
        _objects.Add(_siteRoot);

        var rock = CreateMaterial(
            "Deep Hollow Rock", new UnityColor(0.075f, 0.085f, 0.095f, 1f), unlit: true);
        var steel = CreateMaterial(
            "Deep Hollow Steel", new UnityColor(0.22f, 0.25f, 0.28f, 1f), unlit: true);
        var safety = CreateMaterial(
            "Deep Hollow Safety", new UnityColor(0.92f, 0.32f, 0.035f, 1f), unlit: true);
        var oreGlow = CreateMaterial(
            "Deep Hollow Ore Glow", new UnityColor(0.08f, 0.72f, 0.9f, 1f), unlit: true);
        var cube = context.Assets.CreateMesh(
            "Deep Hollow Cube", CubeGeometry(), uploadMeshData: true);
        _resources.Add(cube);

        AddBlock("Floor", new(4000f, 49.5f, 3999f), new(30f, 1f, 68f), rock, cube, true);
        AddBlock("Left Wall", new(3985f, 54f, 3999f), new(1.5f, 10f, 68f), rock, cube, true);
        AddBlock("Right Wall", new(4015f, 54f, 3999f), new(1.5f, 10f, 68f), rock, cube, true);
        AddBlock("Back Wall", new(4000f, 54f, 4033f), new(30f, 10f, 1.5f), rock, cube, true);
        AddBlock("Ceiling", new(4000f, 59f, 3999f), new(30f, 1f, 68f), rock, cube, true);
        AddBlock("Front Wall", new(4000f, 54f, 3965f), new(30f, 10f, 1.2f), rock, cube, true);

        for (var z = 3972f; z <= 4028f; z += 8f)
        {
            AddBlock($"Beam L {z}", new(3988f, 54f, z), new(0.7f, 8f, 0.7f), steel, cube, true);
            AddBlock($"Beam R {z}", new(4012f, 54f, z), new(0.7f, 8f, 0.7f), steel, cube, true);
            AddBlock($"Beam T {z}", new(4000f, 57.7f, z), new(24.5f, 0.7f, 0.7f), steel, cube, true);
        }
        for (var z = 3975f; z <= 4027f; z += 8f)
        {
            AddBlock($"Guide L {z}", new(3996f, 50.1f, z), new(0.22f, 0.22f, 7f), steel, cube, false);
            AddBlock($"Guide R {z}", new(4004f, 50.1f, z), new(0.22f, 0.22f, 7f), steel, cube, false);
            AddBlock($"Ore Lamp {z}", new(4000f, 58.42f, z), new(3.5f, 0.18f, 0.65f), oreGlow, cube, false);
        }

        var playerTransform = player.Transform;
        _returnPosition = playerTransform.Position;
        _returnRotation = playerTransform.Rotation;
        _entrance = AddBlock(
            "Deep Hollow Entrance",
            new UnityVector3(
                playerTransform.Position.X + 3f,
                playerTransform.Position.Y + 1.5f,
                playerTransform.Position.Z),
            new UnityVector3(1.2f, 3f, 1.2f),
            safety,
            cube,
            true,
            parent: default);
        context.Unity.AddComponent(
            _entrance, "Assembly-CSharp.dll", string.Empty, "Interactable");
        _resources.Add(context.Interactions.Register(new InteractionDefinition(
            "deep-hollow-enter",
            _entrance,
            Primary: _ => EnterSite(),
            DisplayName: "Deep Hollow Mine",
            PrimaryMode: ModInteractionMode.Press,
            PrimaryPrompt: PrimaryInteractionPrompt.Interact)));

        var exit = AddBlock(
            "Deep Hollow Return",
            new(3992.5f, 51.5f, 4031f),
            new(1.2f, 3f, 1.2f),
            safety,
            cube,
            true);
        context.Unity.AddComponent(
            exit, "Assembly-CSharp.dll", string.Empty, "Interactable");
        _resources.Add(context.Interactions.Register(new InteractionDefinition(
            "deep-hollow-exit",
            exit,
            Primary: _ => ExitSite(),
            DisplayName: "Return to Factory",
            PrimaryMode: ModInteractionMode.Press,
            PrimaryPrompt: PrimaryInteractionPrompt.Interact)));
    }

    private void PrepareMiningProfile()
    {
        var context = _context!;
        var pickups = context.Unity.FindComponents(
            "Assembly-CSharp.dll", string.Empty, "T_Item", activeOnly: false);
        _pickup = pickups.FirstOrDefault(value =>
            string.Equals(context.Unity.GetName(value), "ItemPrefab", StringComparison.Ordinal));
        if (_pickup.IsNull) _pickup = pickups.FirstOrDefault();
        if (_pickup.IsNull) throw new InvalidOperationException("No vanilla T_Item prefab is loaded.");

        var ores = context.Content.Items.GetAll()
            .Where(item => item.IsNode || item.NodeHealth > 0 || !item.NodeVisualPrefab.IsNull)
            .Take(3)
            .ToArray();
        if (ores.Length == 0) throw new InvalidOperationException("No vanilla ore definitions are loaded.");
        var entries = ores
            .Select(item => new ItemSpawnEntryDefinition(item.Asset, 3, 5, 1, 2))
            .ToArray();
        _profile = context.Content.ItemSpawnProfiles.Create(
            "OFS_DeepHollow_Profile",
            new ItemSpawnProfileBlueprint(2.5f, 1.5f, entries, entries, entries, []));
    }

    private void StartMiningField()
    {
        if (_spawner is { IsAlive: true }) return;
        var context = _context!;
        _suspendedSpawners.Clear();
        foreach (var existing in context.Content.MiningAreaSpawners.GetLoaded(activeOnly: true))
        {
            context.Unity.SetActive(existing.GameObject, false);
            _suspendedSpawners.Add(existing.GameObject);
        }
        _spawner = context.Content.MiningAreaSpawners.Create(
            new MiningAreaSpawnerBlueprint(
                "OFS_DeepHollow_Spawner",
                UnityTransform.Identity,
                _pickup,
                _profile,
                [
                    Rule("Deep Hollow Surface", MiningLayerKind.Surface, 4000f, 51f, 3984f),
                    Rule("Deep Hollow Middle", MiningLayerKind.Middle, 4000f, 51f, 4002f),
                    Rule("Deep Hollow Deep", MiningLayerKind.Deep, 4000f, 51f, 4020f)
                ],
                RandomYawRotation: true,
                ReferenceEdge: 12f,
                BaseCapacityAtReference: 9,
                MinCapacityPerRule: 3,
                CapacityByArea: false,
                EqualDistributionAcrossRules: true)
            {
                ProfileSelection = MiningProfileSelectionMode.FallbackOnly
            });
        _spawner.SpawnNowOnServer();
    }

    private void StopMiningField()
    {
        _spawner?.Remove();
        _spawner = null;
        if (_context is null) return;
        foreach (var spawner in _suspendedSpawners)
            if (!spawner.IsNull) _context.Unity.SetActive(spawner, true);
        _suspendedSpawners.Clear();
    }

    private static MiningSpawnRuleBlueprint Rule(
        string name, MiningLayerKind layer, float x, float y, float z) =>
        new(name, layer, new UnityTransform(
            new UnityVector3(x, y, z),
            UnityQuaternion.Identity,
            UnityVector3.One), 14f, 4f);

    private void ToggleTravel()
    {
        if (!_initialized || _context?.Players.Local is not { } player) return;
        var position = player.Transform.Position;
        var atSite = MathF.Abs(position.X - SiteArrival.X) < 100f &&
                     MathF.Abs(position.Z - SiteArrival.Z) < 100f;
        if (atSite) ExitSite(); else EnterSite();
    }

    private void EnterSite()
    {
        if (_context?.Players.Local is not { } player) return;
        var activeSpawners = _context.Content.MiningAreaSpawners.GetLoaded(activeOnly: true);
        if (!_loadCompleted || activeSpawners.Count == 0 ||
            activeSpawners.Any(value => !value.InitialCountsCalculated))
        {
            if (!_enterRequested || ++_waitLogFrames >= 300)
            {
                _waitLogFrames = 0;
                var states = !_loadCompleted
                    ? "save load not completed"
                    : activeSpawners.Count == 0
                    ? "vanilla mining spawner not loaded"
                    : string.Join(", ", activeSpawners.Select(value =>
                        $"{_context.Unity.GetName(value.GameObject)}:ready={value.InitialCountsCalculated}"));
                _context.Log.Info($"DEEP_HOLLOW_WAITING: {states}.");
            }
            _enterRequested = true;
            return;
        }
        _enterRequested = false;
        _waitLogFrames = 0;
        try
        {
            StartMiningField();
            MatchSiteLayerToMiningNodes();
        }
        catch (Exception exception)
        {
            StopMiningField();
            _context.Log.Error(exception, "DEEP_HOLLOW_MINING_FIELD_FAILED");
            return;
        }
        _returnPosition = player.Transform.Position;
        _returnRotation = player.Transform.Rotation;
        _playerInside = true;
        player.IsInDigsite = true;
        player.Teleport(SiteArrival, UnityQuaternion.Identity);
        _visualRefreshFrames = 3;
        _context.Log.Info(
            $"DEEP_HOLLOW_ENTERED: geometry={_objects.Count}, rules={_spawner?.Rules.Count ?? 0}, " +
            $"rootActive={!_context.Unity.FindActiveGameObject(SiteRootName).IsNull}, " +
            $"meshBindings={_context.Assets.ActiveMeshBindings.Count}, " +
            $"materialBindings={_context.Assets.ActiveRendererBindings.Count}.");
    }

    private void RefreshSiteVisuals()
    {
        if (_context is null || _siteRoot.IsNull) return;
        _context.Unity.SetActive(_siteRoot, false);
        _context.Unity.SetActive(_siteRoot, true);
        _context.Log.Info(
            $"DEEP_HOLLOW_VISUALS_REFRESHED: meshBindings={_context.Assets.ActiveMeshBindings.Count}, " +
            $"materialBindings={_context.Assets.ActiveRendererBindings.Count}.");
    }

    private void MatchSiteLayerToMiningNodes()
    {
        var context = _context!;
        var siteNode = context.Content.MiningNodes.GetLoaded()
            .FirstOrDefault(node =>
            {
                var position = context.Unity.GetTransform(node.GameObject).Position;
                return Math.Abs(position.X - 4000f) < 24f &&
                       Math.Abs(position.Z - 3999f) < 42f;
            });
        if (siteNode is null) return;

        // The digsite camera excludes Unity's Default layer on one of its camera stacks.
        var api = context.UnsafeIl2Cpp;
        var gameObjectClass = api.FindClass(
            "UnityEngine.CoreModule.dll", "UnityEngine", "GameObject");
        if (gameObjectClass == 0) return;
        var getLayer = api.FindMethod(gameObjectClass, "get_layer", 0);
        var setLayer = api.FindMethod(gameObjectClass, "set_layer", 1);
        if (getLayer == 0 || setLayer == 0) return;
        var boxedLayer = api.Invoke(getLayer, siteNode.GameObject.Pointer);
        var layerData = api.Unbox(boxedLayer);
        if (layerData == 0) return;
        var layer = Marshal.ReadInt32(layerData);
        foreach (var instance in _objects.Where(instance => !instance.IsNull))
            _ = api.Invoke(setLayer, instance.Pointer, Il2CppArgument.FromInt32(layer));
        context.Log.Info($"DEEP_HOLLOW_LAYER_READY: matched mining-node layer {layer}.");
    }

    private void OnLoadCompleted(SaveEvent _)
    {
        _loadCompleted = true;
        _context?.Log.Info("DEEP_HOLLOW_LOAD_READY: vanilla save placement completed.");
    }

    private void ExitSite()
    {
        if (_context?.Players.Local is not { } player) return;
        _playerInside = false;
        player.IsInDigsite = false;
        player.Teleport(
            new UnityVector3(_returnPosition.X, _returnPosition.Y + 0.25f, _returnPosition.Z),
            _returnRotation);
        if (_miningFieldLeases.Count == 0) StopMiningField();
        _context.Log.Info("DEEP_HOLLOW_EXITED: vanilla mining field restored.");
    }

    private void SetMiningFieldLease(string ownerId, bool acquire)
    {
        if (acquire)
        {
            _miningFieldLeases.Add(ownerId);
            return;
        }
        _miningFieldLeases.Remove(ownerId);
        if (_miningFieldLeases.Count == 0 && !_playerInside)
        {
            StopMiningField();
            _context?.Log.Info("DEEP_HOLLOW_FIELD_RELEASED: no onsite operation is using the field.");
        }
    }

    private IModMaterial CreateMaterial(string name, UnityColor color, bool unlit = false)
    {
        var material = _context!.Assets.CreateMaterial(
            unlit ? "Universal Render Pipeline/Unlit" : "Universal Render Pipeline/Lit", name);
        if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
        else if (material.HasProperty("_Color")) material.SetColor("_Color", color);
        _resources.Add(material);
        return material;
    }

    private UnityObject AddBlock(
        string name,
        UnityVector3 position,
        UnityVector3 scale,
        IModMaterial material,
        IModMesh mesh,
        bool collider,
        UnityObject parent = default)
    {
        var context = _context!;
        if (parent.IsNull) parent = _siteRoot;
        var block = context.Unity.CreateGameObject(name, parent);
        context.Unity.SetTransform(block, new UnityTransform(position, UnityQuaternion.Identity, scale));
        var filter = context.Unity.AddComponent(
            block, "UnityEngine.CoreModule.dll", "UnityEngine", "MeshFilter");
        var renderer = context.Unity.AddComponent(
            block, "UnityEngine.CoreModule.dll", "UnityEngine", "MeshRenderer");
        _resources.Add(context.Assets.BindMeshFilter(filter, mesh));
        _resources.Add(context.Assets.BindRendererMaterial(renderer, 0, material));
        if (collider) _resources.Add(context.Physics.AddBoxCollider(block));
        _objects.Add(block);
        return block;
    }

    private static ModMeshGeometry CubeGeometry()
    {
        UnityVector3[] vertices =
        [
            new(-.5f,-.5f,-.5f), new(.5f,-.5f,-.5f), new(.5f,.5f,-.5f), new(-.5f,.5f,-.5f),
            new(-.5f,-.5f,.5f), new(.5f,-.5f,.5f), new(.5f,.5f,.5f), new(-.5f,.5f,.5f),
            new(-.49f,-.49f,-.49f), new(.49f,-.49f,-.49f), new(.49f,.49f,-.49f), new(-.49f,.49f,-.49f),
            new(-.49f,-.49f,.49f), new(.49f,-.49f,.49f), new(.49f,.49f,.49f), new(-.49f,.49f,.49f)
        ];
        int[] front =
        [
            0,2,1, 0,3,2, 1,2,6, 1,6,5, 5,6,7, 5,7,4,
            4,7,3, 4,3,0, 3,7,6, 3,6,2, 4,0,1, 4,1,5
        ];
        var indices = new int[front.Length * 2];
        Array.Copy(front, indices, front.Length);
        for (var index = 0; index < front.Length; index += 3)
        {
            indices[front.Length + index] = front[index] + 8;
            indices[front.Length + index + 1] = front[index + 2] + 8;
            indices[front.Length + index + 2] = front[index + 1] + 8;
        }
        return new ModMeshGeometry(vertices, [new ModSubMeshDefinition(indices)]);
    }
}
