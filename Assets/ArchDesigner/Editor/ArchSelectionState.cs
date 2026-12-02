using System.Collections.Generic;
using UnityEngine;

namespace ArchDesigner.Editor
{
    /// <summary>
    /// Design-mode point selection, kept in an object so edits can record it with Undo:
    /// undo/redo then puts the highlighted points back where the geometry goes.
    /// </summary>
    class ArchSelectionState : ScriptableObject
    {
        public List<Vector2> points = new List<Vector2>();

        static ArchSelectionState instance;

        public static ArchSelectionState Instance
        {
            get
            {
                if (instance == null)
                {
                    instance = CreateInstance<ArchSelectionState>();
                    instance.hideFlags = HideFlags.HideAndDontSave;
                }
                return instance;
            }
        }
    }
}
