using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime;
using Il2CppTMPro;
using Il2CppVertigo.Snowbreed.Client;
using UnityEngine;

namespace Backpack
{
    /// <summary>
    /// A row of small item icons above another player's name tag: what that player keeps hidden
    /// in their inventory slots, which is where the backpack puts things.
    ///
    /// How the game shows wrist items there: PlayerNameViewModule (one per remote player) listens
    /// to the insert and remove events of both hands' grab-release (wrist) slots, taken from the
    /// HandBehaviours' grabbableInventorySlotBehaviour, and passes each item to
    /// PlayerNamePlateBehaviour.AddItemToInventory / RemoveItemFromInventory. The nameplate in
    /// use, CombinedPlayerNamePlateBehaviour, draws them through two fixed shader properties,
    /// _Inventory1Icon and _Inventory2Icon (its static constructor), one per wrist. There is no
    /// room there for more, so the backpack draws its own row just above the plate, with the same
    /// icon the plate uses (ClientSnowbreedItem.InventoryIcon), and a "+N" label when there are
    /// more than <c>name_tag_icons</c>.
    ///
    /// What is counted: items in the player's SelectionWheel and Holster slots whose slot is
    /// hidden (InteractableSlot.IsInteractableHidden). The slots and the hidden flag come from the
    /// server, so this works for any player whose backpack is in their slots, and needs the mod
    /// only on the PC that draws the row. A player who uses the selection wheel has their wheel
    /// items counted too: the game hides those the same way when the wheel closes
    /// (SelectionWheelHandleSlotBehaviour.OnDisable), and nothing on another PC tells the two apart.
    /// Local objects only: sprites and a label, no collider, nothing sent.
    /// </summary>
    public static class NameTags
    {
        private const float IconSize = 0.045f, IconGap = 0.008f, AbovePlate = 0.09f;

        private sealed class Row
        {
            public IntPtr Pawn;
            public string Name;
            public GameObject Root;
            public readonly List<SpriteRenderer> Icons = new List<SpriteRenderer>();
            public TextMeshPro More;
            public Transform Plate;
            public readonly List<Sprite> Sprites = new List<Sprite>();
            public int Total;
            public bool Seen;
        }

        private static readonly Dictionary<IntPtr, Row> Rows = new Dictionary<IntPtr, Row>();
        private static double _nextScan;
        private static bool _failed;
        private static Material _spriteMat;
        private static Sprite _blank;
        private static TMP_FontAsset _font;
        private static Material _fontMat;
        private static double _fontRetryAt;

        public static string Summary()
        {
            if (_failed) return "off after a failure";
            if (!Settings.Current.NameTags) return "off";
            int players = 0, items = 0;
            foreach (var r in Rows.Values) if (r.Total > 0) { players++; items += r.Total; }
            return $"on, {players} player(s) with {items} stored item(s) shown";
        }

        public static void Tick(Settings s)
        {
            if (_failed) return;
            try
            {
                if (!s.NameTags || !Game.Alive(Game.Items)) { HideAll(); return; }
                if (Clock.Now >= _nextScan) { _nextScan = Clock.Now + 0.5; Scan(s); }
                Place();
            }
            catch (Exception e) { _failed = true; HideAll(); Log.Fail("drawing the backpack rows on the name tags (name tags are off for this run)", e); }
        }

        private static void Scan(Settings s)
        {
            foreach (var r in Rows.Values) r.Seen = false;
            foreach (var pawn in Game.RemotePawns())
            {
                if (!Rows.TryGetValue(pawn.Pointer, out var row)) { row = new Row { Pawn = pawn.Pointer }; Rows[pawn.Pointer] = row; }
                row.Seen = true;
                row.Plate = PlateOf(pawn);
                row.Sprites.Clear();
                var eq = Game.EquipmentOf(pawn);
                if (eq != null)
                {
                    SnowbreedInteractableHandleSlot[] none = Array.Empty<SnowbreedInteractableHandleSlot>();
                    IEnumerable<SnowbreedInteractableHandleSlot> wheel = none, holster = none;
                    try { wheel = Game.WheelSlots(eq.SelectionWheel); } catch { }
                    try { holster = Game.HolsterSlots(eq.Holster); } catch { }
                    Collect(wheel, row.Sprites);
                    Collect(holster, row.Sprites);
                }
                if (row.Sprites.Count != row.Total)
                {
                    row.Name ??= Name(pawn);
                    Log.Line($"name tags: {row.Name} keeps {row.Sprites.Count} item(s) hidden in their inventory slots{(Game.Alive(row.Plate) ? "" : " (no name tag found)")}");
                    row.Total = row.Sprites.Count;
                }
                Build(row, s);
            }
            var gone = new List<IntPtr>();
            foreach (var kv in Rows) if (!kv.Value.Seen) gone.Add(kv.Key);
            foreach (var k in gone) { Destroy(Rows[k]); Rows.Remove(k); }
        }

        private static void Collect(IEnumerable<SnowbreedInteractableHandleSlot> slots, List<Sprite> into)
        {
            foreach (var slot in slots)
            {
                try
                {
                    if (!Game.Alive(slot) || !slot.HasInteractableInserted || !slot.IsInteractableHidden) continue;
                    var it = Game.InteractorOf(slot.Interactable?.TryCast<SnowbreedInteractableHandle>());
                    Sprite icon = null;
                    try { icon = it?.Item?.InventoryIcon; } catch { }
                    into.Add(Game.Alive(icon) ? icon : null);
                }
                catch { }
            }
        }

        private static Transform PlateOf(ClientPlayerEntity pawn)
        {
            try
            {
                var module = pawn.GetModuleOfType(Il2CppType.Of<PlayerNameViewModule>())?.TryCast<PlayerNameViewModule>();
                var plate = module?.playerNamePlateBehaviour;
                return Game.Alive(plate) ? plate.transform : null;
            }
            catch { return null; }
        }

        private static int _rowsMade;
        private static string Name(ClientPlayerEntity pawn) => $"remote player {++_rowsMade}";

        /// <summary>Makes the row's objects match its sprites: up to name_tag_icons icons and a "+N" label.</summary>
        private static void Build(Row row, Settings s)
        {
            var tag = Plan.TagFor(row.Sprites.Count, s.NameTagIcons);
            if (!tag.Visible) { if (Game.Alive(row.Root)) row.Root.SetActive(false); return; }
            if (!Game.Alive(row.Root))
            {
                row.Root = new GameObject("Backpack name tag row");
                UnityEngine.Object.DontDestroyOnLoad(row.Root);
                row.Icons.Clear();
                row.More = null;
            }
            EnsureShared();
            while (row.Icons.Count < tag.Icons)
            {
                var go = new GameObject("Backpack icon");
                go.transform.SetParent(row.Root.transform, false);
                var sr = go.AddComponent<SpriteRenderer>();
                if (_spriteMat != null) sr.sharedMaterial = _spriteMat;
                sr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                sr.receiveShadows = false;
                row.Icons.Add(sr);
            }
            for (var i = 0; i < row.Icons.Count; i++)
            {
                var sr = row.Icons[i];
                if (!Game.Alive(sr)) continue;
                var on = i < tag.Icons;
                sr.gameObject.SetActive(on);
                if (!on) continue;
                var sp = row.Sprites[i] ?? _blank;
                sr.sprite = sp;
                sr.color = row.Sprites[i] != null ? Color.white : new Color(0.7f, 0.7f, 0.7f, 0.9f);
                // Scale the sprite so its larger side is IconSize, whatever its pixels per unit.
                var size = Game.Alive(sp) ? sp.bounds.size : Vector3.one;
                var big = Mathf.Max(size.x, size.y, 1e-4f);
                sr.transform.localScale = Vector3.one * (IconSize / big);
                sr.transform.localPosition = new Vector3(Plan.IconX(i, tag.Icons, tag.More > 0, IconSize, IconGap), 0f, 0f);
            }
            if (tag.More > 0 && !Game.Alive(row.More)) row.More = MakeLabel(row.Root.transform);
            if (Game.Alive(row.More))
            {
                row.More.gameObject.SetActive(tag.More > 0);
                row.More.text = Plan.MoreText(tag.More);
                row.More.transform.localPosition = new Vector3(Plan.IconX(tag.Icons, tag.Icons, true, IconSize, IconGap), 0f, 0f);
            }
            row.Root.SetActive(true);
        }

        /// <summary>Every frame: each row sits just above its name tag, faces the camera, and shows only while the tag does.</summary>
        private static void Place()
        {
            var cam = Game.Head;
            foreach (var row in Rows.Values)
            {
                if (!Game.Alive(row.Root) || row.Total <= 0) continue;
                var plateOn = Game.Alive(row.Plate) && row.Plate.gameObject.activeInHierarchy;
                if (row.Root.activeSelf != plateOn) row.Root.SetActive(plateOn);
                if (!plateOn) continue;
                var pos = row.Plate.position + Vector3.up * AbovePlate;
                row.Root.transform.position = pos;
                if (Game.Alive(cam))
                {
                    var away = pos - cam.position;
                    var dist = away.magnitude;
                    if (dist > 1e-3f) row.Root.transform.rotation = Quaternion.LookRotation(away / dist, Vector3.up);
                    // A little larger far away, so a row 15 m off is still readable.
                    row.Root.transform.localScale = Vector3.one * Mathf.Clamp(dist / 4f, 1f, 4f);
                }
            }
        }

        private static void EnsureShared()
        {
            if (_spriteMat == null)
            {
                var sh = Shader.Find("Sprites/Default");
                if (sh != null) { _spriteMat = new Material(sh); UnityEngine.Object.DontDestroyOnLoad(_spriteMat); }
            }
            if (!Game.Alive(_blank))
            {
                var tex = new Texture2D(4, 4);
                var px = new Color[16];
                for (var i = 0; i < px.Length; i++) px[i] = Color.white;
                tex.SetPixels(px);
                tex.Apply();
                UnityEngine.Object.DontDestroyOnLoad(tex);
                _blank = Sprite.Create(tex, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f), 100f);
                UnityEngine.Object.DontDestroyOnLoad(_blank);
            }
            if (!Game.Alive(_font) && Clock.Now >= _fontRetryAt)
            {
                _fontRetryAt = Clock.Now + 5.0;
                try
                {
                    // The game's UI text is TextMeshProUGUI; its font asset and material work for a 3D label too.
                    foreach (var t in UnityEngine.Object.FindObjectsOfType<TMP_Text>(true))
                    {
                        if (!Game.Alive(t) || !Game.Alive(t.font)) continue;
                        _font = t.font;
                        _fontMat = t.fontSharedMaterial;
                        Log.Line($"name tags: font `{_font.name}`");
                        break;
                    }
                }
                catch (Exception e) { Log.Fail("finding a font for the name tag label", e); }
            }
        }

        private static TextMeshPro MakeLabel(Transform parent)
        {
            if (!Game.Alive(_font)) return null;
            try
            {
                var go = new GameObject("Backpack more");
                go.transform.SetParent(parent, false);
                var tmp = go.AddComponent(Il2CppType.Of<TextMeshPro>()).TryCast<TextMeshPro>();
                if (tmp == null) { UnityEngine.Object.Destroy(go); return null; }
                tmp.font = _font;
                if (Game.Alive(_fontMat)) tmp.fontSharedMaterial = _fontMat;
                tmp.fontSize = 0.35f;
                tmp.alignment = TextAlignmentOptions.Center;
                tmp.enableWordWrapping = false;
                tmp.overflowMode = TextOverflowModes.Overflow;
                tmp.richText = false;
                tmp.rectTransform.sizeDelta = new Vector2(IconSize * 2f, IconSize);
                var r = go.GetComponent<Renderer>();
                if (Game.Alive(r)) { r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; r.receiveShadows = false; }
                return tmp;
            }
            catch (Exception e) { Log.Fail("making the name tag label", e); return null; }
        }

        private static void HideAll()
        {
            foreach (var r in Rows.Values) try { if (Game.Alive(r.Root) && r.Root.activeSelf) r.Root.SetActive(false); } catch { }
        }

        private static void Destroy(Row r)
        {
            try { if (Game.Alive(r.Root)) UnityEngine.Object.Destroy(r.Root); } catch { }
        }
    }
}
