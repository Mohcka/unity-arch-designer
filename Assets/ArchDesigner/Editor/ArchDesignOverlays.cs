using System;
using UnityEditor;
using UnityEditor.Overlays;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace ArchDesigner.Editor
{
    /// <summary>
    /// Build Mode UI as Scene view overlays (UI Toolkit). They only show while Build Mode is active
    /// (ITransientOverlay) and can be dragged, docked to the Scene view edges, or collapsed like any overlay.
    /// Each overlay polls a small state key and rebuilds its content when Build Mode state changes.
    /// </summary>
    abstract class ArchOverlayBase : Overlay, ITransientOverlay
    {
        public bool visible => ArchDesignMode.Active && ArchDesignMode.Target != null;

        VisualElement root;
        string key;

        public override VisualElement CreatePanelContent()
        {
            root = new VisualElement();
            root.style.paddingLeft = root.style.paddingRight = 2;
            root.style.paddingTop = root.style.paddingBottom = 2;
            Refresh(true);
            root.schedule.Execute(() => Refresh(false)).Every(100);
            return root;
        }

        void Refresh(bool force)
        {
            if (root == null) return;
            if (!visible) { if (key != null) { key = null; root.Clear(); } return; }
            PlaceOnce();
            string k = Key();
            if (force || k != key) { key = k; root.Clear(); Build(root); }
            else Tick();
        }

        // First time an overlay appears, float it somewhere sensible; afterwards the user's layout wins.
        void PlaceOnce()
        {
            string pref = "ArchDesigner.OverlayPlaced.v2." + id;
            if (EditorPrefs.GetBool(pref, false) || containerWindow == null) return;
            EditorPrefs.SetBool(pref, true);
            if (!floating) Undock();
            floatingPosition = DefaultPosition(containerWindow.position.size);
        }

        protected abstract Vector2 DefaultPosition(Vector2 windowSize);
        protected abstract string Key();
        protected abstract void Build(VisualElement root);
        protected virtual void Tick() { }

        // ---- small UI helpers

        protected static VisualElement Row()
        {
            var r = new VisualElement();
            r.style.flexDirection = FlexDirection.Row;
            r.style.alignItems = Align.Center;
            r.style.marginBottom = 2;
            return r;
        }

        protected static Button Btn(string text, Action click, string tooltip = null, float width = 0)
        {
            var b = new Button(click) { text = text, tooltip = tooltip };
            if (width > 0) b.style.width = width;
            return b;
        }

        protected static ToolbarToggle ToggleBtn(string text, bool value, Action<bool> set, string tooltip = null)
        {
            var t = new ToolbarToggle { text = text, value = value, tooltip = tooltip };
            t.style.borderLeftWidth = t.style.borderRightWidth = t.style.borderTopWidth = t.style.borderBottomWidth = 1;
            t.style.marginLeft = t.style.marginRight = 1;
            t.style.height = 20;
            t.RegisterValueChangedCallback(e => set(e.newValue));
            return t;
        }

        protected static Label Bold(string text)
        {
            var l = new Label(text);
            l.style.unityFontStyleAndWeight = FontStyle.Bold;
            l.style.marginLeft = 2; l.style.marginRight = 4;
            return l;
        }
    }

    [Overlay(typeof(SceneView), "ArchDesigner/BuildBar", "Build Mode", true)]
    class ArchBuildBarOverlay : ArchOverlayBase
    {
        protected override Vector2 DefaultPosition(Vector2 ws) => new Vector2(10, 30);

        protected override string Key()
        {
            var lvl = ArchDesignMode.CurrentLevel;
            return ArchDesignMode.Target.GetInstanceID() + "|" + ArchDesignMode.LevelIndex + "|" + ArchDesignMode.LevelLabel + "|" + lvl.name + "|" + ArchDesignMode.Target.data.levels.Count + "|" + ArchDesignMode.HasAttic
                + "|" + ArchDesignMode.ShowRoof + ArchDesignMode.ShowCeilings + ArchDesignMode.Cutaway;
        }

        protected override void Build(VisualElement root)
        {
            var b = ArchDesignMode.Target;

            var r1 = Row();
            r1.Add(Bold(b.name));
            r1.Add(Btn("▼", () => ArchDesignMode.StepLevel(-1), "Floor below (PgDn)", 24));
            var lvl = new Label(ArchDesignMode.LevelLabel);
            lvl.style.minWidth = 90; lvl.style.unityTextAlign = TextAnchor.MiddleCenter;
            r1.Add(lvl);
            var up = Btn("▲", () => ArchDesignMode.StepLevel(1), ArchDesignMode.IsRoofLevel ? "Already on the roof" : "Floor above, then the roof (PgUp)", 24);
            up.SetEnabled(!ArchDesignMode.IsRoofLevel);
            r1.Add(up);
            r1.Add(Btn("+ Floor", ArchDesignMode.AddFloor, ArchDesignMode.HasAttic ? "Add a floor under the attic (the attic and roof move up)" : "Add a floor on top"));
            var attic = Btn("+ Attic", ArchDesignMode.AddAttic, "Add an attic under the roof: walls are cut to the roof slope, rooms get a flat ceiling where the roof is higher than the attic's Height");
            attic.SetEnabled(!ArchDesignMode.HasAttic);
            r1.Add(attic);
            root.Add(r1);

            var r2 = Row();
            r2.Add(ToggleBtn("Roof", ArchDesignMode.ShowRoof, v => ArchDesignMode.ShowRoof = v));
            r2.Add(ToggleBtn("Ceilings", ArchDesignMode.ShowCeilings, v => ArchDesignMode.ShowCeilings = v));
            r2.Add(ToggleBtn("Cutaway", ArchDesignMode.Cutaway, v => ArchDesignMode.Cutaway = v, "Cut walls down to see inside"));
            root.Add(r2);

            var r3 = Row();
            var snap = new FloatField("Snap") { value = ArchDesignMode.SnapSize, isDelayed = true };
            snap.labelElement.style.minWidth = 34;
            snap.style.width = 100;
            snap.RegisterValueChangedCallback(e => { ArchDesignMode.SnapSize = e.newValue; snap.SetValueWithoutNotify(ArchDesignMode.SnapSize); });
            r3.Add(snap);
            r3.Add(Btn("Snap All", ArchDesignMode.SnapAll, "Snap every wall end and room corner to the snap grid"));
            var spacer = new VisualElement(); spacer.style.flexGrow = 1; r3.Add(spacer);
            var exit = Btn("Exit", ArchDesignMode.Exit, "Leave Build Mode");
            exit.style.unityFontStyleAndWeight = FontStyle.Bold;
            r3.Add(exit);
            root.Add(r3);
        }
    }

    [Overlay(typeof(SceneView), "ArchDesigner/Tools", "Build Tools", true)]
    class ArchToolsOverlay : ArchOverlayBase
    {
        protected override Vector2 DefaultPosition(Vector2 ws) => new Vector2(10, 165);

        protected override string Key() => ArchDesignMode.CurrentTool + "|" + ArchDesignMode.IsRoofLevel;

        protected override void Build(VisualElement root)
        {
            root.style.width = 84;
            foreach (ArchDesignMode.Tool t in Enum.GetValues(typeof(ArchDesignMode.Tool)))
            {
                var tool = t;
                var tg = ToggleBtn(t.ToString(), ArchDesignMode.CurrentTool == t, v => { if (v) ArchDesignMode.CurrentTool = tool; });
                tg.style.height = 22;
                tg.SetEnabled(ArchDesignMode.IsToolAllowed(t));
                tg.style.marginBottom = 2;
                root.Add(tg);
            }
        }

        protected override void Tick()
        {
            // Clicking the active tool's toggle unticks it; put it back.
            var root = rootVisualElement;
            if (root == null) return;
            root.Query<ToolbarToggle>().ForEach(t =>
            {
                bool on = t.text == ArchDesignMode.CurrentTool.ToString();
                if (t.value != on) t.SetValueWithoutNotify(on);
            });
        }
    }

    [Overlay(typeof(SceneView), "ArchDesigner/Properties", "Build Properties", true)]
    class ArchPropertiesOverlay : ArchOverlayBase
    {
        IMGUIContainer inspector;

        protected override Vector2 DefaultPosition(Vector2 ws) => new Vector2(Mathf.Max(400, ws.x - 400), 30);

        protected override string Key()
        {
            var b = ArchDesignMode.Target;
            return ArchDesignMode.LevelLabel + "|" + ArchDesignMode.CurrentTool + "|" + ArchDesignMode.SelectedId + "|" + ArchDesignMode.SelectedPointCount + ArchDesignMode.PointSelectionIsOutdoorOnly + "|" + ArchDesignMode.LevelIndex
                + "|" + ArchDesignMode.PaintKey + "|" + b.palette.Count + "|" + b.GetInstanceID() + "|" + RoofsKey(b);
        }

        static string RoofsKey(ArchBuilding b)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var r in b.data.roofs) sb.Append(r.id).Append(r.type).Append(r.size).Append(r.pitch).Append(';');
            return sb.ToString();
        }

        protected override void Build(VisualElement root)
        {
            root.style.width = 270;
            var tool = ArchDesignMode.CurrentTool;

            var hint = new Label(ArchDesignMode.Hint());
            hint.style.whiteSpace = WhiteSpace.Normal;
            hint.style.fontSize = 10;
            hint.style.marginBottom = 4;
            root.Add(hint);

            if (tool == ArchDesignMode.Tool.Wall || tool == ArchDesignMode.Tool.Room)
            {
                var f = new FloatField("Wall Thickness") { value = ArchDesignMode.WallThickness, isDelayed = true };
                f.RegisterValueChangedCallback(e => { ArchDesignMode.WallThickness = e.newValue; f.SetValueWithoutNotify(ArchDesignMode.WallThickness); });
                root.Add(f);
            }
            if (tool == ArchDesignMode.Tool.Room)
            {
                var t = new Toggle("Outdoor (porch)") { value = ArchDesignMode.OutdoorRoom };
                t.RegisterValueChangedCallback(e => ArchDesignMode.OutdoorRoom = e.newValue);
                root.Add(t);
            }
            if (ArchDesignMode.IsRoofLevel && (tool == ArchDesignMode.Tool.Roof || (tool == ArchDesignMode.Tool.Select && ArchDesignMode.SelectedId == null)))
            {
                if (tool == ArchDesignMode.Tool.Roof)
                {
                    var en = new EnumField("New Roof Type", ArchDesignMode.RoofKind);
                    en.RegisterValueChangedCallback(e => ArchDesignMode.RoofKind = (RoofType)e.newValue);
                    root.Add(en);
                }

                var roofs = ArchDesignMode.Target.data.roofs;
                var header = Bold(roofs.Count == 0 ? "No roofs yet" : "Existing roofs");
                header.style.marginTop = 6;
                root.Add(header);
                for (int i = 0; i < roofs.Count; i++)
                {
                    var r = roofs[i]; string rid = r.id;
                    var row = Row();
                    var label = new Label((i + 1) + ". " + r.type + "  " + r.size.x.ToString("0.#") + " x " + r.size.y.ToString("0.#") + " m, " + r.pitch.ToString("0") + "°");
                    label.style.flexGrow = 1;
                    row.Add(label);
                    row.Add(Btn("Select", () => ArchDesignMode.SelectElement(rid), "Select this roof to move, resize, rotate and edit its properties"));
                    root.Add(row);
                }
            }
            if (tool == ArchDesignMode.Tool.Select && ArchDesignMode.Target.data.roofs.Exists(r => r.id == ArchDesignMode.SelectedId))
            {
                var tip = new Label("Drag the gizmo to move, an edge dot to resize, the blue ring to rotate (Ctrl = no snapping).");
                tip.style.whiteSpace = WhiteSpace.Normal;
                tip.style.fontSize = 10;
                tip.style.color = new Color(0.55f, 0.85f, 1f);
                root.Add(tip);
            }
            if (tool == ArchDesignMode.Tool.Paint)
            {
                foreach (var slot in ArchDesignMode.Target.palette)
                {
                    string key = slot.key;
                    var r = Row();
                    var sw = new VisualElement();
                    sw.style.width = 16; sw.style.height = 16; sw.style.marginRight = 4;
                    if (slot.material != null && slot.material.HasProperty("_Color"))
                    {
                        var c = slot.material.color; c.a = 1;
                        sw.style.backgroundColor = c;
                    }
                    r.Add(sw);
                    var tg = ToggleBtn(key, ArchDesignMode.PaintKey == key, v => { if (v) ArchDesignMode.PaintKey = key; });
                    tg.style.flexGrow = 1;
                    r.Add(tg);
                    root.Add(r);
                }
            }
            if (tool == ArchDesignMode.Tool.Select)
            {
                int n = ArchDesignMode.SelectedPointCount;
                if (n > 0)
                {
                    root.Add(Bold(n + " point" + (n == 1 ? "" : "s") + " selected"));
                    var scope = new Label(ArchDesignMode.PointSelectionIsOutdoorOnly
                        ? "Porch / patio edit: shared corners move only the outdoor area, not the house."
                        : "Moves every wall and room corner at these points.");
                    scope.style.whiteSpace = WhiteSpace.Normal; scope.style.fontSize = 10;
                    scope.style.color = new Color(0.55f, 0.85f, 1f);
                    root.Add(scope);
                }
                string id = ArchDesignMode.SelectedId;
                if (id != null) root.Add(Bold("Selected: " + id));
                else if (!ArchDesignMode.IsRoofLevel) root.Add(Bold("Floor: " + ArchDesignMode.CurrentLevel.name));

                var scroll = new ScrollView(ScrollViewMode.Vertical);
                scroll.style.maxHeight = 420;
                inspector = new IMGUIContainer(() =>
                {
                    float oldLabel = EditorGUIUtility.labelWidth;
                    EditorGUIUtility.labelWidth = 105;
                    ArchDesignMode.DrawProperties();
                    EditorGUIUtility.labelWidth = oldLabel;
                });
                scroll.Add(inspector);
                root.Add(scroll);
            }
            else inspector = null;
        }

        // Keep the IMGUI inspector in sync with undo / scene edits.
        protected override void Tick() => inspector?.MarkDirtyRepaint();
    }
}
