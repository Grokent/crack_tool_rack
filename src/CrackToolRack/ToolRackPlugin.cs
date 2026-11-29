using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using Mirror;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace CrackToolRack
{
    /// <summary>
    /// Adds a buildable scaffolding piece that is a horizontal crossbeam with four
    /// tool-holder clamps mounted along its top. The clamps and their stow logic are
    /// the game's own <see cref="CartCargoBed"/> tool rack prefab; the beam is the
    /// game's horizontal crossbeam, so the piece spans and bolts between two poles
    /// exactly like the vanilla crossbeam.
    /// </summary>
    [BepInPlugin(Guid, "Tool Rack", Version)]
    public sealed class ToolRackPlugin : BaseUnityPlugin
    {
        public const string Guid = "Grokent.CrackToolRack";
        public const string Version = "1.1.1";

        /// <summary>
        /// PieceType has values 0..10 in the shipped game. 11 is unused and is
        /// transmitted by the game as a VarInt, so appending a value is network safe.
        /// </summary>
        public static readonly PieceType RackType = (PieceType)11;

        /// <summary>
        /// The same rack piece, but with the holder clamps on the opposite face of
        /// the beam. A second piece type is the cheapest way to persist the facing:
        /// the type travels in the scaffold save data and in <c>ScaffoldSync.RpcPlace</c>,
        /// so no custom save field or network message is needed. The piece visual is
        /// the same horizontal beam, so the two types are indistinguishable until a
        /// rack is spawned.
        /// </summary>
        public static readonly PieceType RackMirrorType = (PieceType)12;

        internal static ToolRackPlugin Instance;
        internal static ManualLogSource Log;

        private static readonly Dictionary<int, NetworkIdentity> Racks = new Dictionary<int, NetworkIdentity>();
        private static readonly List<CartCargoBed> RackBeds = new List<CartCargoBed>();

        private static ScaffoldPieceDefinition _definition;
        private static ScaffoldPieceDefinition _mirrorDefinition;
        private static GameObject _visualTemplate;
        private static ScaffoldManager _templateOwner;
        private static Sprite _icon;

        private static ConfigEntry<float> _heightOffset;
        private static ConfigEntry<float> _yawOffset;
        private static ConfigEntry<float> _forwardOffset;
        private static ConfigEntry<float> _slotSpacingScale;
        private static ConfigEntry<bool> _showPreview;
        private static ConfigEntry<string> _rotateKey;
        private static ConfigEntry<bool> _verbose;
        private static uint? _rackAssetId;

        private static InputAction _rotateAction;
        private static bool _mirrorNext;

        private static GameObject _previewRoot;
        private static Transform _previewOwner;
        private static readonly List<MeshRenderer> PreviewRenderers = new List<MeshRenderer>();
        private static FieldInfo _pendingPieceMaterialField;
        private static Material _previewMaterial;
        private static Material _previewWhiteMaterial;

        private const string RackNameKey = "ScaffoldingPiece_ToolRack";
        private const string RackPrefabPath = "Incremental/PF_ToolRack";
        private const string BeamPieceName = "CrossBeamH";

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            _heightOffset = Config.Bind(
                "Rack", "HeightOffset", 0.020f,
                "Height of the clamp row above the crossbeam centre. 0.020 puts the clamp row at the beam mid-line.");
            _yawOffset = Config.Bind(
                "Rack", "YawOffset", 90f,
                "Rotation of the rack around the beam. 90 lays the four clamps along the beam.");
            _forwardOffset = Config.Bind(
                "Rack", "ForwardOffset", 0.130f,
                "How far the clamp row sits in front of the beam centre line. 0.130 leaves the clamp backs inside the beam and the fronts protruding.");
            _slotSpacingScale = Config.Bind(
                "Rack", "SlotSpacingScale", 0.70f,
                "Scales the four holder positions toward the centre. 1.0 is the cart spacing.");
            _showPreview = Config.Bind(
                "Rack", "ShowPlacementPreview", true,
                "Show a hologram of the holder clamps while placing a Tool Rack, so the facing is visible before the piece is built.");
            _rotateKey = Config.Bind(
                "Rack", "RotateKey", "<Keyboard>/r",
                "Input System binding that flips the Tool Rack to the opposite face of the beam while placing it.");
            _verbose = Config.Bind("Debug", "VerboseLogging", false, "Log every rack spawn/remove.");

            CreateRotateAction();
            new Harmony(Guid).PatchAll();
            SaveManager.GroundItemsRestored += OnGroundItemsRestored;
            Logger.LogInfo("Tool Rack loaded.");
        }

        private void OnDestroy()
        {
            SaveManager.GroundItemsRestored -= OnGroundItemsRestored;
            if (_rotateAction != null)
            {
                _rotateAction.Disable();
                _rotateAction.Dispose();
                _rotateAction = null;
            }
            HidePreview();
            if (_previewWhiteMaterial != null)
            {
                Object.Destroy(_previewWhiteMaterial);
                _previewWhiteMaterial = null;
            }
        }

        private void Update()
        {
            if (!GameMode.IsStory || _rotateAction == null || !_rotateAction.WasPressedThisFrame())
            {
                return;
            }
            Toolbox toolbox = LocalToolbox();
            if (toolbox == null || !IsRackType(toolbox.CurrentPieceType))
            {
                return;
            }
            _mirrorNext = !_mirrorNext;
            Log?.LogInfo("[ToolRack] next placement " + (_mirrorNext ? "mirrored" : "normal"));
        }

        internal static bool MirrorNext => _mirrorNext;

        internal static InputAction RotateAction => _rotateAction;

        internal static bool IsRackType(PieceType type)
        {
            return type == RackType || type == RackMirrorType;
        }

        /// <summary>
        /// True when this exact beam already carries a rack. The game's overlap
        /// check is type-sensitive, so without this a mirrored rack (type 12) could
        /// be stacked onto a normal one (type 11) on the same beam. Beam identity is
        /// compared by connection points: the same physical beam can be expressed as
        /// a different cell and rotation in the neighbouring cell.
        /// </summary>
        internal static bool HasRackAt(Toolbox toolbox, Vector3Int cell, byte rotation)
        {
            ScaffoldManager manager = toolbox != null ? toolbox.ScaffoldManager : null;
            ScaffoldGrid grid = manager != null ? manager.Grid : null;
            if (grid == null)
            {
                return false;
            }

            ScaffoldPieceDefinition def = grid.GetDefinition(RackType);
            if (def == null)
            {
                return false;
            }
            ScaffoldPieceData candidate = new ScaffoldPieceData
            {
                type = RackType,
                gridCell = cell,
                rotation = rotation
            };
            ConnectionPointId[] candidatePoints = candidate.GetConnectionPoints(def);
            if (candidatePoints.Length == 0)
            {
                return false;
            }

            foreach (KeyValuePair<int, ScaffoldPieceData> entry in grid.pieces)
            {
                ScaffoldPieceData existing = entry.Value;
                if (!IsRackType(existing.type))
                {
                    continue;
                }
                ScaffoldPieceDefinition existingDef = grid.GetDefinition(existing.type);
                if (existingDef == null)
                {
                    continue;
                }
                ConnectionPointId[] existingPoints = existing.GetConnectionPoints(existingDef);
                if (existingPoints.Length != candidatePoints.Length)
                {
                    continue;
                }
                bool same = true;
                for (int i = 0; i < candidatePoints.Length && same; i++)
                {
                    bool found = false;
                    for (int j = 0; j < existingPoints.Length; j++)
                    {
                        if (candidatePoints[i] == existingPoints[j])
                        {
                            found = true;
                            break;
                        }
                    }
                    same = found;
                }
                if (same)
                {
                    return true;
                }
            }
            return false;
        }

        private static Toolbox LocalToolbox()
        {
            // The network identity carries PlayerController; Player is a sibling
            // component reached through PlayerController.player (Player.Local).
            Player player = Player.Local;
            return player != null ? player.HeldItem as Toolbox : null;
        }

        private static void CreateRotateAction()
        {
            string binding = _rotateKey != null ? _rotateKey.Value : "<Keyboard>/r";
            try
            {
                _rotateAction = new InputAction("RotateToolRack", InputActionType.Button, binding);
            }
            catch (Exception ex)
            {
                Log?.LogWarning("[ToolRack] invalid RotateKey '" + binding + "', falling back to R: " + ex.Message);
                _rotateAction = new InputAction("RotateToolRack", InputActionType.Button, "<Keyboard>/r");
            }
            _rotateAction.Enable();
        }

        private static void Verbose(string message)
        {
            if (_verbose != null && _verbose.Value)
            {
                Log?.LogInfo(message);
            }
        }

        // ---------------------------------------------------------------- setup

        /// <summary>
        /// The cart rack spaces its holders for the wide cart deck. Pull them toward
        /// the middle when the rack is our story-mode piece. Runs on server and
        /// clients so the tool poses match on every machine.
        /// </summary>
        internal static void OnCartCargoBedAwake(CartCargoBed bed)
        {
            if (!GameMode.IsStory || bed == null || !_rackAssetId.HasValue)
            {
                return;
            }
            NetworkIdentity identity = bed.GetComponent<NetworkIdentity>();
            if (identity == null || identity.assetId != _rackAssetId.Value)
            {
                return;
            }
            Transform[] slots = AccessTools.FieldRefAccess<CartCargoBed, Transform[]>("slots")(bed);
            if (slots == null)
            {
                return;
            }
            float scale = _slotSpacingScale != null ? _slotSpacingScale.Value : 0.7f;
            for (int i = 0; i < slots.Length; i++)
            {
                Transform slot = slots[i];
                if (slot == null)
                {
                    continue;
                }
                Vector3 local = slot.localPosition;
                local.x *= scale;
                slot.localPosition = local;
            }
            Verbose("[ToolRack] compressed holder spacing by " + scale);
        }

        internal static void OnScaffoldManagerAwake(ScaffoldManager manager)
        {
            if (!GameMode.IsStory)
            {
                return;
            }
            EnsureRackPrefabRegistered();
            BuildDefinition(manager);
        }

        private static NetworkIdentity LoadRackPrefab()
        {
            NetworkIdentity prefab = Resources.Load<NetworkIdentity>(RackPrefabPath);
            if (prefab == null)
            {
                Log?.LogError("[ToolRack] no prefab at Resources/" + RackPrefabPath);
            }
            return prefab;
        }

        private static void EnsureRackPrefabRegistered()
        {
            NetworkIdentity prefab = LoadRackPrefab();
            if (prefab == null)
            {
                return;
            }
            // Same runtime registration the game uses for the incremental racks.
            _rackAssetId = prefab.assetId;
            if (!NetworkClient.prefabs.ContainsKey(prefab.assetId))
            {
                NetworkClient.RegisterPrefab(prefab.gameObject);
                Verbose("[ToolRack] registered " + RackPrefabPath);
            }
        }

        private static void BuildDefinition(ScaffoldManager manager)
        {
            Dictionary<PieceType, ScaffoldPieceDefinition> lookup =
                AccessTools.FieldRefAccess<ScaffoldManager, Dictionary<PieceType, ScaffoldPieceDefinition>>("_defLookup")(manager);
            if (lookup == null)
            {
                Log?.LogError("[ToolRack] ScaffoldManager has no definition lookup");
                return;
            }
            // Both types are always created together, so one existing entry means
            // the template already belongs to a live definition.
            if (lookup.ContainsKey(RackType) || lookup.ContainsKey(RackMirrorType))
            {
                return;
            }
            if (!lookup.TryGetValue(PieceType.CrossBeamH, out ScaffoldPieceDefinition beam) || beam == null || beam.visualPrefab == null)
            {
                Log?.LogError("[ToolRack] could not find the " + BeamPieceName + " definition");
                return;
            }

            if (_visualTemplate != null)
            {
                Object.Destroy(_visualTemplate);
                _visualTemplate = null;
            }

            // An active template parked far below the world: Instantiate() copies the
            // active state, and SpawnVisual expects an active prefab. Parking it out of
            // view keeps the visible scene clean without making spawned visuals inactive.
            _visualTemplate = Object.Instantiate(beam.visualPrefab);
            _visualTemplate.name = "PF_Scaffolding_ToolRack";
            _visualTemplate.transform.position = new Vector3(0f, -5000f, 0f);
            _visualTemplate.transform.rotation = Quaternion.identity;
            Object.DontDestroyOnLoad(_visualTemplate);
            _templateOwner = manager;

            ScaffoldPieceDefinition def = CreateRackDefinition(beam, RackType);
            ScaffoldPieceDefinition mirror = CreateRackDefinition(beam, RackMirrorType);

            lookup[RackType] = def;
            lookup[RackMirrorType] = mirror;
            _definition = def;
            _mirrorDefinition = mirror;

            var piecesField = AccessTools.FieldRefAccess<ScaffoldManager, ScaffoldPieceDefinition[]>("pieceDefinitions");
            ScaffoldPieceDefinition[] pieces = piecesField(manager);
            List<ScaffoldPieceDefinition> list = pieces == null
                ? new List<ScaffoldPieceDefinition>()
                : new List<ScaffoldPieceDefinition>(pieces);
            if (!list.Contains(def))
            {
                list.Add(def);
            }
            if (!list.Contains(mirror))
            {
                list.Add(mirror);
            }
            piecesField(manager) = list.ToArray();

            Log?.LogInfo("[ToolRack] registered piece types 11/12 (Tool Rack + mirror), slots=" +
                         def.connectionSlots.Length + " bolts=" + def.BoltedSlotCount);
        }

        private static ScaffoldPieceDefinition CreateRackDefinition(ScaffoldPieceDefinition beam, PieceType type)
        {
            ScaffoldPieceDefinition def = ScriptableObject.CreateInstance<ScaffoldPieceDefinition>();
            def.type = type;
            def.nameId = RackNameKey;
            def.minBoltsToPlace = beam.minBoltsToPlace;
            def.minBoltsToFail = beam.minBoltsToFail;
            def.stabilityProduction = beam.stabilityProduction;
            def.groundProductionBoost = beam.groundProductionBoost;
            def.stabilityCost = beam.stabilityCost;
            def.halfCellXZ = beam.halfCellXZ;
            def.visualPrefab = _visualTemplate;
            def.icon = EnsureIcon();

            // CreateInstance runs OnEnable before visualPrefab is assigned, which
            // caches an empty slot list. Clear it and rebuild from the prefab.
            AccessTools.FieldRefAccess<ScaffoldPieceDefinition, ConnectionSlotDef[]>("_cachedSlots")(def) = null;
            AccessTools.FieldRefAccess<ScaffoldPieceDefinition, Vector3[]>("_cachedPlacementRefs")(def) = null;
            AccessTools.Method(typeof(ScaffoldPieceDefinition), "BuildSlots").Invoke(def, null);
            return def;
        }

        private static Sprite EnsureIcon()
        {
            if (_icon != null)
            {
                return _icon;
            }
            try
            {
                Assembly asm = Assembly.GetExecutingAssembly();
                using (Stream stream = asm.GetManifestResourceStream("CrackToolRack.icon.png"))
                {
                    if (stream == null)
                    {
                        Log?.LogWarning("[ToolRack] embedded icon missing");
                        return null;
                    }
                    byte[] bytes;
                    using (MemoryStream memory = new MemoryStream())
                    {
                        stream.CopyTo(memory);
                        bytes = memory.ToArray();
                    }
                    Texture2D texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                    texture.LoadImage(bytes);
                    texture.name = "TEX_ToolRack_Icon";
                    _icon = Sprite.Create(
                        texture,
                        new Rect(0f, 0f, texture.width, texture.height),
                        new Vector2(0.5f, 0.5f),
                        100f);
                    _icon.name = "ToolRackIcon";
                }
            }
            catch (Exception ex)
            {
                Log?.LogError("[ToolRack] icon load failed: " + ex);
            }
            return _icon;
        }

        internal static void AddPieceToToolbox(Toolbox toolbox)
        {
            if (!GameMode.IsStory)
            {
                return;
            }
            var field = AccessTools.FieldRefAccess<Toolbox, PieceType[]>("availablePieces");
            PieceType[] pieces = field(toolbox) ?? Array.Empty<PieceType>();
            for (int i = 0; i < pieces.Length; i++)
            {
                if (pieces[i] == RackType)
                {
                    return;
                }
            }
            PieceType[] next = new PieceType[pieces.Length + 1];
            Array.Copy(pieces, next, pieces.Length);
            next[pieces.Length] = RackType;
            field(toolbox) = next;
            Verbose("[ToolRack] added piece to toolbox " + toolbox.name);
        }

        // -------------------------------------------------------------- spawning

        internal static void OnSpawnVisual(ScaffoldManager manager, int pieceId)
        {
            if (!NetworkServer.active)
            {
                return;
            }
            ScaffoldGrid grid = manager.Grid;
            if (grid == null)
            {
                return;
            }
            ScaffoldPieceData? piece = grid.GetPiece(pieceId);
            if (!piece.HasValue || !IsRackType(piece.Value.type))
            {
                return;
            }
            SpawnRack(grid, pieceId, piece.Value);
        }

        private static void SpawnRack(ScaffoldGrid grid, int pieceId, ScaffoldPieceData piece)
        {
            if (Racks.ContainsKey(pieceId))
            {
                return;
            }
            NetworkIdentity prefab = LoadRackPrefab();
            if (prefab == null)
            {
                return;
            }

            ScaffoldPieceDefinition def = grid.GetDefinition(piece.type);
            Vector3 cellWorld = grid.CellToWorld(piece.gridCell, def.halfCellXZ);
            Quaternion pieceRot = piece.RotationQuaternion;

            // The crossbeam mesh is centred 1.5 m along the piece's local -X, and its
            // tube is 0.204 tall. The rack prefab's clamp row runs along its local X
            // and sits 0.1 m off its own centre, so rotate it 90 degrees and cancel
            // that offset to centre the clamps on the beam. The mirrored piece type
            // rotates the rack the other way, which hangs the clamps on the opposite
            // face of the same beam.
            int side = piece.type == RackMirrorType ? -1 : 1;
            Quaternion rackRot = pieceRot * Quaternion.Euler(0f, side * _yawOffset.Value, 0f);
            Vector3 beamCentre = cellWorld + pieceRot * new Vector3(-1.5f, 0f, 0f);
            Vector3 clampShift = rackRot * new Vector3(0f, 0f, 0.1f);
            Vector3 position = beamCentre
                               + Vector3.up * _heightOffset.Value
                               - clampShift
                               + pieceRot * new Vector3(side * _forwardOffset.Value, 0f, 0f);

            NetworkIdentity rack = Object.Instantiate(prefab, position, rackRot);
            rack.name = "ToolRack_" + pieceId;
            NetworkServer.Spawn(rack.gameObject);

            Racks[pieceId] = rack;
            CartCargoBed bed = rack.GetComponent<CartCargoBed>();
            if (bed != null)
            {
                RackBeds.Add(bed);
                TuneBedTrigger(rack);
            }
            else
            {
                Log?.LogError("[ToolRack] spawned rack has no CartCargoBed");
            }
            Verbose("[ToolRack] spawned rack for piece " + pieceId + " at " + position);
        }

        /// <summary>
        /// The cart bed trigger is offset to the cart's front and is 3.4 m wide.
        /// Centre it on the beam and shrink it so tools dropped on either side of the
        /// rack are caught, without grabbing items on the floor underneath.
        /// </summary>
        private static void TuneBedTrigger(NetworkIdentity rack)
        {
            Transform[] children = rack.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < children.Length; i++)
            {
                Transform child = children[i];
                if (child == null || child.name != "Bed")
                {
                    continue;
                }
                BoxCollider collider = child.GetComponent<BoxCollider>();
                if (collider == null)
                {
                    continue;
                }
                collider.center = new Vector3(0f, 0.30f, 0f);
                collider.size = new Vector3(2.9f, 1.2f, 1.2f);
                Verbose("[ToolRack] centred bed trigger");
                return;
            }
        }

        // -------------------------------------------------------------- preview

        /// <summary>
        /// Mirrors the placement ghost with a hologram of the clamp row. The ghost
        /// only previews the beam; without this the player cannot see which face the
        /// rack will be built on until after placing it.
        /// </summary>
        internal static void OnGhostPreviewUpdated(PlacementGhost ghost, PieceType pieceType)
        {
            if (ghost == null || !IsRackType(pieceType) || (_showPreview != null && !_showPreview.Value))
            {
                HidePreview();
                return;
            }
            MeshRenderer ghostRenderer = ghost.GetComponent<MeshRenderer>();
            if (ghostRenderer == null || !ghostRenderer.enabled)
            {
                HidePreview();
                return;
            }
            EnsurePreview(ghost);
            if (_previewRoot == null)
            {
                return;
            }

            // The ghost always carries the toolbox's visible type (11); the mirror
            // toggle is applied when the placement command is sent, so the preview
            // has to read the toggle itself.
            bool mirrored = pieceType == RackMirrorType || (pieceType == RackType && _mirrorNext);
            int side = mirrored ? -1 : 1;
            Quaternion pieceRot = ghost.transform.rotation;
            Vector3 piecePos = ghost.transform.position;
            Quaternion rackRot = pieceRot * Quaternion.Euler(0f, side * _yawOffset.Value, 0f);
            Vector3 beamCentre = piecePos + pieceRot * new Vector3(-1.5f, 0f, 0f);
            Vector3 position = beamCentre
                               + Vector3.up * _heightOffset.Value
                               - rackRot * new Vector3(0f, 0f, 0.1f)
                               + pieceRot * new Vector3(side * _forwardOffset.Value, 0f, 0f);
            _previewRoot.transform.SetPositionAndRotation(position, rackRot);

            // Match the white hologram the game uses for an unbolted scaffolding
            // piece, not the green placement ghost material. Apply it to every
            // renderer under the preview root: the holder clones must not keep
            // their palette material.
            Material material = PreviewMaterial(ghost);
            if (material != null)
            {
                bool changed = material != _previewMaterial;
                _previewMaterial = material;
                Renderer[] renderers = _previewRoot.GetComponentsInChildren<Renderer>(true);
                for (int i = 0; i < renderers.Length; i++)
                {
                    Renderer renderer = renderers[i];
                    if (renderer == null)
                    {
                        continue;
                    }
                    renderer.SetPropertyBlock(null);
                    renderer.sharedMaterial = material;
                }
                if (changed)
                {
                    Renderer first = renderers.Length > 0 ? renderers[0] : null;
                    Log?.LogInfo("[ToolRack] preview material: " + material.name +
                                 " on " + renderers.Length + " renderers" +
                                 (first != null && first.sharedMaterial != null
                                     ? " (first now " + first.sharedMaterial.name + ")"
                                     : ""));
                }
            }
        }

        private static Material PreviewMaterial(PlacementGhost ghost)
        {
            Material pending = PendingPieceMaterial(ghost);
            if (pending == null)
            {
                return null;
            }
            if (_previewWhiteMaterial == null)
            {
                if (pending.shader == null)
                {
                    return pending;
                }
                // A private instance so forcing white cannot tint any real pending
                // piece material. Keep the source alpha so the hologram stays ghostly.
                _previewWhiteMaterial = new Material(pending.shader);
                _previewWhiteMaterial.name = "ToolRackPreviewWhite";
                _previewWhiteMaterial.CopyPropertiesFromMaterial(pending);
                _previewWhiteMaterial.shaderKeywords = pending.shaderKeywords;
                _previewWhiteMaterial.renderQueue = pending.renderQueue;
                if (_previewWhiteMaterial.HasProperty("_Color"))
                {
                    Color color = pending.HasProperty("_Color")
                        ? pending.GetColor("_Color")
                        : Color.white;
                    _previewWhiteMaterial.SetColor("_Color", new Color(1f, 1f, 1f, color.a));
                }
                if (_previewWhiteMaterial.HasProperty("_BaseColor"))
                {
                    Color baseColor = pending.HasProperty("_BaseColor")
                        ? pending.GetColor("_BaseColor")
                        : Color.white;
                    _previewWhiteMaterial.SetColor("_BaseColor", new Color(1f, 1f, 1f, baseColor.a));
                }
                Log?.LogInfo("[ToolRack] built white preview material from " + pending.name);
            }
            return _previewWhiteMaterial;
        }

        private static Material PendingPieceMaterial(PlacementGhost ghost)
        {
            try
            {
                Toolbox toolbox = LocalToolbox();
                ScaffoldManager manager = toolbox != null ? toolbox.ScaffoldManager : null;
                if (manager == null)
                {
                    manager = ScaffoldManager.Instance;
                }
                if (manager != null)
                {
                    if (_pendingPieceMaterialField == null)
                    {
                        _pendingPieceMaterialField =
                            AccessTools.Field(typeof(ScaffoldManager), "pendingPieceMaterial");
                    }
                    Material pending = _pendingPieceMaterialField != null
                        ? _pendingPieceMaterialField.GetValue(manager) as Material
                        : null;
                    if (pending != null)
                    {
                        return pending;
                    }
                }
            }
            catch (Exception ex)
            {
                Verbose("[ToolRack] pending-piece material lookup failed: " + ex.Message);
            }
            MeshRenderer renderer = ghost.GetComponent<MeshRenderer>();
            return renderer != null ? renderer.sharedMaterial : null;
        }

        private static void EnsurePreview(PlacementGhost ghost)
        {
            Transform owner = ghost.transform;
            if (_previewRoot != null && _previewOwner == owner)
            {
                return;
            }
            HidePreview();

            NetworkIdentity prefab = LoadRackPrefab();
            if (prefab == null)
            {
                return;
            }

            GameObject root = new GameObject("ToolRackPlacementPreview");
            root.transform.SetParent(owner, false);
            root.transform.localPosition = Vector3.zero;
            root.transform.localRotation = Quaternion.identity;

            float scale = _slotSpacingScale != null ? _slotSpacingScale.Value : 0.7f;
            for (int i = 0; i < prefab.transform.childCount; i++)
            {
                Transform child = prefab.transform.GetChild(i);
                if (child == null || !child.name.StartsWith("Slot", StringComparison.Ordinal))
                {
                    continue;
                }
                GameObject clone = Object.Instantiate(child.gameObject, root.transform);
                clone.name = "Preview_" + child.name;
                clone.transform.localPosition = new Vector3(
                    child.localPosition.x * scale,
                    child.localPosition.y,
                    child.localPosition.z);
                clone.transform.localRotation = child.localRotation;
                clone.transform.localScale = child.localScale;

                // A preview must never collide with the placement raycast, the
                // scaffold trigger or the stow logic.
                Collider[] colliders = clone.GetComponentsInChildren<Collider>(true);
                for (int j = 0; j < colliders.Length; j++)
                {
                    Object.Destroy(colliders[j]);
                }
                MonoBehaviour[] behaviours = clone.GetComponentsInChildren<MonoBehaviour>(true);
                for (int j = 0; j < behaviours.Length; j++)
                {
                    Object.Destroy(behaviours[j]);
                }

                MeshRenderer renderer = clone.GetComponent<MeshRenderer>();
                if (renderer != null)
                {
                    renderer.shadowCastingMode = ShadowCastingMode.Off;
                    renderer.receiveShadows = false;
                    PreviewRenderers.Add(renderer);
                }
            }

            _previewRoot = root;
            _previewOwner = owner;
            if (PreviewRenderers.Count == 0)
            {
                Log?.LogWarning("[ToolRack] placement preview built with no clamp renderers");
            }
            else
            {
                Log?.LogInfo("[ToolRack] built placement preview with " + PreviewRenderers.Count +
                             " clamp renderers (first material " +
                             (PreviewRenderers[0].sharedMaterial != null
                                 ? PreviewRenderers[0].sharedMaterial.name
                                 : "none") + ")");
            }
        }

        private static void HidePreview()
        {
            PreviewRenderers.Clear();
            if (_previewRoot != null)
            {
                Object.Destroy(_previewRoot);
            }
            _previewRoot = null;
            _previewOwner = null;
            _previewMaterial = null;
        }

        internal static void OnApplyRemove(int pieceId)
        {
            if (!Racks.TryGetValue(pieceId, out NetworkIdentity rack))
            {
                return;
            }
            Racks.Remove(pieceId);
            DestroyRack(rack);
            Verbose("[ToolRack] removed rack for piece " + pieceId);
        }

        private static void DestroyRack(NetworkIdentity rack)
        {
            if (rack == null)
            {
                return;
            }
            CartCargoBed bed = rack.GetComponent<CartCargoBed>();
            if (bed != null)
            {
                RackBeds.Remove(bed);
            }
            if (NetworkServer.active)
            {
                NetworkServer.Destroy(rack.gameObject);
            }
            else
            {
                Object.Destroy(rack.gameObject);
            }
        }

        internal static void DestroyAllRacks()
        {
            if (Racks.Count == 0)
            {
                RackBeds.Clear();
                return;
            }
            List<NetworkIdentity> racks = new List<NetworkIdentity>(Racks.Values);
            Racks.Clear();
            RackBeds.Clear();
            for (int i = 0; i < racks.Count; i++)
            {
                DestroyRack(racks[i]);
            }
        }

        internal static void OnScaffoldManagerDestroyed(ScaffoldManager manager)
        {
            DestroyAllRacks();
            // Only the manager that created the template may destroy it. Scene
            // teardown order can otherwise let an old manager free the new one.
            if (_templateOwner == manager && _visualTemplate != null)
            {
                Object.Destroy(_visualTemplate);
                _visualTemplate = null;
                _templateOwner = null;
            }
        }

        internal static void OnSnapshotPrefix()
        {
            DestroyAllRacks();
        }

        internal static void OnSnapshotPostfix()
        {
            // Tools restored before the racks existed are still lying at their saved
            // rack pose. Give the beds a short window to collect them.
            RestowAllBeds(5f);
        }

        private static void OnGroundItemsRestored()
        {
            RestowAllBeds(3f);
        }

        private static void RestowAllBeds(float seconds)
        {
            if (!NetworkServer.active)
            {
                return;
            }
            for (int i = RackBeds.Count - 1; i >= 0; i--)
            {
                CartCargoBed bed = RackBeds[i];
                if (bed == null)
                {
                    RackBeds.RemoveAt(i);
                    continue;
                }
                bed.ServerTakeAnythingFor(seconds);
            }
        }
    }

    // ------------------------------------------------------------------ patches

    [HarmonyPatch(typeof(ScaffoldManager), "Awake")]
    internal static class ScaffoldManagerAwakePatch
    {
        [HarmonyPostfix]
        private static void Postfix(ScaffoldManager __instance)
        {
            ToolRackPlugin.OnScaffoldManagerAwake(__instance);
        }
    }

    [HarmonyPatch(typeof(CartCargoBed), "Awake")]
    internal static class CartCargoBedAwakePatch
    {
        [HarmonyPostfix]
        private static void Postfix(CartCargoBed __instance)
        {
            ToolRackPlugin.OnCartCargoBedAwake(__instance);
        }
    }

    [HarmonyPatch(typeof(Toolbox), "Awake")]
    internal static class ToolboxAwakePatch
    {
        [HarmonyPostfix]
        private static void Postfix(Toolbox __instance)
        {
            ToolRackPlugin.AddPieceToToolbox(__instance);
        }
    }

    [HarmonyPatch(typeof(Toolbox), "CmdPlacePiece")]
    internal static class ToolboxPlacePiecePatch
    {
        [HarmonyPrefix]
        private static bool Prefix(Toolbox __instance, ref PieceType type, Vector3Int cell, byte rotation)
        {
            if (type != ToolRackPlugin.RackType)
            {
                return true;
            }
            // The two rack types are different enum values, so the game's
            // type-sensitive overlap check would let one be stacked on the other.
            if (ToolRackPlugin.HasRackAt(__instance, cell, rotation))
            {
                Tips.Show("Tip_ToolRackAlreadyFitted");
                return false;
            }
            if (ToolRackPlugin.MirrorNext)
            {
                type = ToolRackPlugin.RackMirrorType;
                ToolRackPlugin.Log?.LogInfo("[ToolRack] placing mirrored rack at " + cell + " rot " + rotation);
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(Toolbox), "GetActionPrompts")]
    internal static class ToolboxActionPromptsPatch
    {
        [HarmonyPostfix]
        private static void Postfix(Toolbox __instance, List<string> list)
        {
            if (list == null || __instance == null || !ToolRackPlugin.IsRackType(__instance.CurrentPieceType))
            {
                return;
            }
            if (ToolRackPlugin.RotateAction == null)
            {
                return;
            }
            list.Add(InputPromptHelper.Prompt(ToolRackPlugin.RotateAction, "Prompt_RotateToolRack"));
        }
    }

    [HarmonyPatch(typeof(PlacementGhost), "UpdatePreview")]
    internal static class PlacementGhostUpdatePreviewPatch
    {
        [HarmonyPostfix]
        private static void Postfix(PlacementGhost __instance, PieceType pieceType)
        {
            ToolRackPlugin.OnGhostPreviewUpdated(__instance, pieceType);
        }
    }

    [HarmonyPatch(typeof(ScaffoldManager), "SpawnVisual")]
    internal static class ScaffoldManagerSpawnVisualPatch
    {
        [HarmonyPostfix]
        private static void Postfix(ScaffoldManager __instance, int pieceId)
        {
            ToolRackPlugin.OnSpawnVisual(__instance, pieceId);
        }
    }

    [HarmonyPatch(typeof(ScaffoldManager), "ApplyRemove")]
    internal static class ScaffoldManagerApplyRemovePatch
    {
        [HarmonyPostfix]
        private static void Postfix(int pieceId)
        {
            ToolRackPlugin.OnApplyRemove(pieceId);
        }
    }

    [HarmonyPatch(typeof(ScaffoldManager), "LoadFromSnapshot")]
    internal static class ScaffoldManagerLoadSnapshotPatch
    {
        [HarmonyPrefix]
        private static void Prefix()
        {
            ToolRackPlugin.OnSnapshotPrefix();
        }

        [HarmonyPostfix]
        private static void Postfix()
        {
            ToolRackPlugin.OnSnapshotPostfix();
        }
    }

    [HarmonyPatch(typeof(ScaffoldManager), "OnDestroy")]
    internal static class ScaffoldManagerDestroyPatch
    {
        [HarmonyPostfix]
        private static void Postfix(ScaffoldManager __instance)
        {
            ToolRackPlugin.OnScaffoldManagerDestroyed(__instance);
        }
    }

    [HarmonyPatch(typeof(LocalizationManager), "GetText", new[] { typeof(string), typeof(System.Random), typeof(string) })]
    internal static class LocalizationToolRackPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(string key, ref string __result)
        {
            if (key == "ScaffoldingPiece_ToolRack")
            {
                __result = "Tool Rack";
                return false;
            }
            if (key == "Prompt_RotateToolRack")
            {
                __result = "Flip Rack";
                return false;
            }
            if (key == "Tip_ToolRackAlreadyFitted")
            {
                __result = "This beam already carries a Tool Rack.";
                return false;
            }
            return true;
        }
    }
}
