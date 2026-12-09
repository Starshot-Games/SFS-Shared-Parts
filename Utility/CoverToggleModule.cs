using System;
using System.Collections.Generic;
using SFS.Builds;
using SFS.Translations;
using SFS.Variables;
using Sirenix.OdinInspector;
using UnityEngine;

namespace SFS.Parts.Modules
{
    // Ported from SFS2's CoverToggleModule. Cycles a part through visual "modes" - each mode
    // activates a set of GameObjects and repositions some transforms.
    //
    // The SFS2 magnet / build-node / interstage repositioning has been intentionally dropped, so this
    // only handles the visual side (active state + local positions).
    public class CoverToggleModule : MonoBehaviour, I_InitializePartModule
    {
        public Mode[] modes;

        // State - persisted through the part's variables (bind a variable name in the inspector to save it)
        public Double_Reference modeIndex;

        int CurrentIndex => modes.Length == 0 ? 0 : Mathf.Clamp((int)modeIndex.Value, 0, modes.Length - 1);

        // After the colliders have output (15), so bounds and joints measured right after creation see the saved mode
        int I_InitializePartModule.Priority => 0;
        void I_InitializePartModule.Initialize() => ApplyMode(CurrentIndex, false, false);

        void Start()
        {
            // Re-apply the saved mode on load
            ApplyMode(CurrentIndex, false, false);
        }
        
        #if UNITY_EDITOR
        void OnValidate()
        {
            ApplyMode(CurrentIndex, false, false);
        }
        #endif

        [Button(ButtonSizes.Medium)]
        public void CycleMode()
        {
            if (modes.Length == 0)
                return;

            int newIndex = (CurrentIndex + 1) % modes.Length;
            bool playing = Application.isPlaying;
            ApplyMode(newIndex, playing, playing);
        }

        // Part description - on/off toggle for two modes, a cycle button for more than two.
        public void Draw(List<CoverToggleModule> modules, StatsMenu drawer, PartDrawSettings settings)
        {
            if (modes.Length < 2 || !(settings.build || settings.game))
                return;

            if (modes.Length == 2)
                drawer.DrawToggle(0, () => Loc.main.Engine_Cover_Label, () => SetMode(modeIndex.Value > 0 ? 0 : 1), () => modeIndex.Value > 0,
                    update => modeIndex.OnChange += update, update => modeIndex.OnChange -= update);
            else
                drawer.DrawButton(0, () => Loc.main.Engine_Cover_Label, () => $"{CurrentIndex + 1}/{modes.Length}", () => SetMode((CurrentIndex + 1) % modes.Length), () => true,
                    update => modeIndex.OnChange += update, update => modeIndex.OnChange -= update);

            void SetMode(int newIndex)
            {
                Undo.main.RecordStatChangeStep(modules, () =>
                {
                    foreach (CoverToggleModule module in modules)
                        module.ApplyMode(newIndex, false, false);
                });
            }
        }

        public void ApplyMode(int newModeIndex, bool createUndo, bool createNewUndoStep)
        {
            if (modes.Length == 0)
                return;

            if (createUndo)
            {
                Part part = transform.GetComponentInParentTree<Part>();
                Undo.main.RecordStatChangeStep(new[] { part }, () => ApplyMode(newModeIndex, false, false), createNewUndoStep);
                return;
            }

            newModeIndex = Mathf.Clamp(newModeIndex, 0, modes.Length - 1);
            Mode newMode = modes[newModeIndex];

            // Disable every other mode's transforms, rather than just the previously applied one. When a
            // blueprint is loaded the variable already holds the saved index before Start() runs, so the
            // "old" mode would be the mode we are switching to - leaving the prefab's default mode visible.
            for (int i = 0; i < modes.Length; i++)
                if (i != newModeIndex)
                    foreach (GameObject t in modes[i].transformActivates)
                        t.SetActive(false);

            // Move transforms
            foreach (MoveTransform move in newMode.transformMoves)
                move.transform.localPosition = move.newPosition;

            // Activate new transforms
            foreach (GameObject t in newMode.transformActivates)
                t.SetActive(true);

            // Cached world colliders (build grid snapping) only refresh on onChange
            foreach (MoveTransform move in newMode.transformMoves)
                RefreshColliders(move.transform.gameObject);
            foreach (GameObject t in newMode.transformActivates)
                RefreshColliders(t);

            modeIndex.Value = newModeIndex;
        }
        static void RefreshColliders(GameObject root)
        {
            foreach (PolygonData polygon in root.GetComponentsInChildren<PolygonData>(true))
                if (polygon.polygon != null)
                    polygon.onChange.Invoke();
        }


        [Serializable]
        public class Mode
        {
            [Title("---")]
            public GameObject[] transformActivates;
            public MoveTransform[] transformMoves;
        }
        [Serializable]
        public class MoveTransform
        {
            public Transform transform;
            public Vector3 newPosition;
        }
    }
}
