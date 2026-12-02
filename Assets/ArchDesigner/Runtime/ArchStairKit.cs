using UnityEngine;

namespace ArchDesigner
{
    /// <summary>
    /// The turned parts of a Wood-style stair: a baluster, a newel post and a handrail, as exported from the Blender
    /// Stair Generator's templates. The generator copies them into the stair's mesh, stretched to fit, the same way
    /// the Blender node setup does.
    ///
    /// Meshes as they come out of Blender's FBX export (forward -Z, up Y): Y up with the bottom at 0, centred on X/Z;
    /// the handrail runs from Z 0 towards -Z, with its underside at Y 0. The generator turns them 180 degrees so -Z
    /// points up the stairs.
    /// </summary>
    [CreateAssetMenu(menuName = "Arch Designer/Stair Kit", fileName = "StairKit")]
    public class ArchStairKit : ScriptableObject
    {
        [Tooltip("One baluster per tread, stretched to reach the handrail.")]
        public Mesh baluster;
        [Tooltip("A post at the bottom and top of the railing, stretched to its height.")]
        public Mesh newel;
        [Tooltip("Stretched along the slope from the bottom post to the top post.")]
        public Mesh handrail;
    }
}
