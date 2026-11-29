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
        public const string Version = "1.0.0";

        /// <summary>
        /// PieceType has values 0..10 in the shipped game. 11 is unused and is
        /// transmitted by the game as a VarInt, so appending a value is network safe.
        /// </summary>
        public static readonly PieceType RackType = (PieceType)11;

        internal static ToolRackPlugin Instance;
        internal static ManualLogSource Log;

        private static readonly Dictionary<int, NetworkIdentity> Racks = new Dictionary<int, NetworkIdentity>();
        private static readonly List<CartCargoBed> RackBeds = new List<CartCargoBed>();

        private static ScaffoldPieceDefinition _definition;
        private static GameObject _visualTemplate;
        private static ScaffoldManager _templateOwner;
        private static Sprite _icon;

        private static ConfigEntry<float> _heightOffset;
        private static ConfigEntry<float> _yawOffset;
        private static ConfigEntry<float> _forwardOffset;
        private static ConfigEntry<float> _slotSpacingScale;
        private static ConfigEntry<bool> _verbose;
        private static uint? _rackAssetId;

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
            _verbose = Config.Bind("Debug", "VerboseLogging", false, "Log every rack spawn/remove.");

            new Harmony(Guid).PatchAll();
            SaveManager.GroundItemsRestored += OnGroundItemsRestored;
            Logger.LogInfo("Tool Rack loaded.");
        }

        private void OnDestroy()
        {
            SaveManager.GroundItemsRestored -= OnGroundItemsRestored;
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
            if (lookup.ContainsKey(RackType))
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

            ScaffoldPieceDefinition def = ScriptableObject.CreateInstance<ScaffoldPieceDefinition>();
            def.type = RackType;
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

            lookup[RackType] = def;
            _definition = def;

            var piecesField = AccessTools.FieldRefAccess<ScaffoldManager, ScaffoldPieceDefinition[]>("pieceDefinitions");
            ScaffoldPieceDefinition[] pieces = piecesField(manager);
            List<ScaffoldPieceDefinition> list = pieces == null
                ? new List<ScaffoldPieceDefinition>()
                : new List<ScaffoldPieceDefinition>(pieces);
            if (!list.Contains(def))
            {
                list.Add(def);
            }
            piecesField(manager) = list.ToArray();

            Log?.LogInfo("[ToolRack] registered piece type 11 (Tool Rack), slots=" +
                         def.connectionSlots.Length + " bolts=" + def.BoltedSlotCount);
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
            if (!piece.HasValue || piece.Value.type != RackType)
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

            ScaffoldPieceDefinition def = grid.GetDefinition(RackType);
            Vector3 cellWorld = grid.CellToWorld(piece.gridCell, def.halfCellXZ);
            Quaternion pieceRot = piece.RotationQuaternion;

            // The crossbeam mesh is centred 1.5 m along the piece's local -X, and its
            // tube is 0.204 tall. The rack prefab's clamp row runs along its local X
            // and sits 0.1 m off its own centre, so rotate it 90 degrees and cancel
            // that offset to centre the clamps on the beam.
            Quaternion rackRot = pieceRot * Quaternion.Euler(0f, _yawOffset.Value, 0f);
            Vector3 beamCentre = cellWorld + pieceRot * new Vector3(-1.5f, 0f, 0f);
            Vector3 clampShift = rackRot * new Vector3(0f, 0f, 0.1f);
            Vector3 position = beamCentre
                               + Vector3.up * _heightOffset.Value
                               - clampShift
                               + pieceRot * new Vector3(_forwardOffset.Value, 0f, 0f);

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
            return true;
        }
    }
}
