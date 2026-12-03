using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;

namespace ShaderMotion {
// Ordered list of blendshapes to record. Like GenericBoneSettings, the video stores slot numbers, not
// names: entry i always lands in the same slot, so only append after recording with it.
// Building the recorder swaps each listed renderer's mesh for a copy with hidden "probe" vertices
// (see ShapeRecorder), so everything that already animates the face (visemes, face tracking,
// expression toggles) drives the recording. The original meshes are remembered here for restoring.
public class BlendShapeSettings : MonoBehaviour
#if SHADERMOTION_VRCSDK
	, VRC.SDKBase.IEditorOnly
#endif
{
	[System.Serializable]
	public struct Shape {
		public SkinnedMeshRenderer renderer;
		public string name;
	}
	[System.Serializable]
	public struct Original {
		public SkinnedMeshRenderer renderer;
		public Mesh mesh;
		public Material[] materials;
		public Transform[] bones;
	}
	public Shape[] shapes = new Shape[0];
	[HideInInspector]
	public Original[] originals = new Original[0];

	public static Shape[] GetShapes(Animator animator) {
		var settings = animator ? animator.GetComponent<BlendShapeSettings>() : null;
		return settings && settings.shapes != null && settings.shapes.Length > 0
			? (Shape[])settings.shapes.Clone() : null;
	}
	// The mesh to read shapes from: the original if the renderer currently shows a generated copy.
	public Mesh SourceMesh(SkinnedMeshRenderer smr) {
		foreach(var o in originals ?? new Original[0])
			if(o.renderer == smr && o.mesh)
				return o.mesh;
		return smr ? smr.sharedMesh : null;
	}

	// shape name presets, matched case-insensitively against the mesh's blendshape names
	public static readonly (string label, Regex pattern)[] presets = {
		("Face tracking (Unified Expressions / ARKit / SRanipal)", new Regex(
			@"^(eye|brow|nose|nasal|cheek|jaw|mouth|lip|tongue|throat|neck|softpalate)", RegexOptions.IgnoreCase)),
		("Visemes and blink", new Regex(@"^(vrc\.)?(v_|blink)", RegexOptions.IgnoreCase)),
		("All shapes", new Regex(".")),
	};
}
}
