#if UNITY_EDITOR
using System.Collections.Generic;
using System.Linq;
using Path = System.IO.Path;
using UnityEngine;
using UnityEditor;

namespace ShaderMotion {
// Describes what a recorder writes into the video, so tools outside Unity (the Blender add-on in
// Blender~/) can decode it without Unity: which slot holds which bone (by transform name/path),
// the per-bone axes that only Unity's Avatar can provide, and the rest pose of the hierarchy.
// Written next to the recorder asset whenever a recorder is built, or via Animator > ExportMotionManifest.
public static class MotionManifest {
	public const string Format = "shadermotion-manifest";
	public const int Version = 2; // 2: shapes, header fingerprint

	[System.Serializable] public class TransformEntry {
		public string name;
		public string path;          // relative to the Animator
		public int parent;           // index into transforms, -1 = child of the Animator
		public float[] localPosition;
		public float[] localRotation; // quaternion x,y,z,w (Unity convention)
		public float[] rootPosition;  // rest position relative to the Animator (unscaled, meters)
		public float[] rootRotation;  // rest rotation relative to the Animator
	}
	[System.Serializable] public class BoneEntry {
		public int transform;  // index into transforms
		public string human;   // HumanBodyBones name, or "" for generic bones
		public int[] slots;    // video slot per axis, -1 = not stored. 3 axes, or 15 for the hips
		public float[] preQ;   // localRotation = preQ * SwingTwist(sign * degrees) * inverse(postQ)
		public float[] postQ;
		public float[] sign;
	}
	[System.Serializable] public class ShapeEntry {
		public string renderer; // SkinnedMeshRenderer path relative to the Animator
		public string name;     // blendshape name
		public int slot;        // video slot, value = 0.5 * weight/100. -1 = not stored
	}
	[System.Serializable] public class Manifest {
		public string format = Format;
		public int version = Version;
		public string avatar;
		public string recorderRoot; // path of the recorder's root bone: hips position is relative to it
		public float humanScale;    // rest hips height; decoded scale / humanScale = avatar scale at recording
		public float positionScale = 2;
		public int[] resolution = {80, 45};
		public int[] tileSize = {2, 1, 3};
		public int tileRadix = 3;
		public TransformEntry[] transforms;
		public BoneEntry[] bones;
		public ShapeEntry[] shapes;
		public int headerSlot = MotionLayout.HeaderSlot;
		public int columns;         // width of the avatar's section of the video, in tile columns
		public int fingerprint;     // 12-bit hash of bones[].slots and shapes[], also stored in the video header
	}

	public static Manifest Create(Animator animator, Transform recorderRoot=null) {
		var skel = new Skeleton(animator, GenericBoneSettings.GetBones(animator));
		var shapeSettings = BlendShapeSettings.GetShapes(animator) ?? new BlendShapeSettings.Shape[0];
		var layout = new MotionLayout(skel, new Morph(animator), shapeCount:shapeSettings.Length);
		var root = animator.transform;

		var transforms = new List<TransformEntry>();
		var indexOf = new Dictionary<Transform, int>();
		int AddTransform(Transform t) {
			if(t == root || !t || !t.IsChildOf(root))
				return -1;
			if(indexOf.TryGetValue(t, out var idx))
				return idx;
			var parent = AddTransform(t.parent); // ancestors first
			var invRoot = Quaternion.Inverse(root.rotation);
			transforms.Add(new TransformEntry{
				name = t.name,
				path = AnimationUtility.CalculateTransformPath(t, root),
				parent = parent,
				localPosition = V(t.localPosition),
				localRotation = Q(t.localRotation),
				rootPosition = V(invRoot * (t.position - root.position)),
				rootRotation = Q(invRoot * t.rotation),
			});
			return indexOf[t] = transforms.Count-1;
		}

		var bones = new List<BoneEntry>();
		for(int b=0; b<skel.bones.Length; b++) {
			if(!skel.bones[b] || skel.dummy[b] || layout.bones[b] == null)
				continue;
			var axes = skel.axes[b];
			bones.Add(new BoneEntry{
				transform = AddTransform(skel.bones[b]),
				human = b < HumanTrait.BoneCount ? ((HumanBodyBones)b).ToString() : "",
				slots = (int[])layout.bones[b].Clone(),
				preQ = Q(axes.preQ), postQ = Q(axes.postQ), sign = V(axes.sign),
			});
		}
		var shapes = shapeSettings.Select((s, k) => new ShapeEntry{
			renderer = s.renderer ? AnimationUtility.CalculateTransformPath(s.renderer.transform, root) : "",
			name = s.name ?? "",
			slot = layout.shapes[k],
		}).ToArray();
		return new Manifest{
			avatar = animator.avatar ? animator.avatar.name : animator.name,
			recorderRoot = recorderRoot && recorderRoot != root ? AnimationUtility.CalculateTransformPath(recorderRoot, root) : "",
			humanScale = skel.humanScale,
			transforms = transforms.ToArray(),
			bones = bones.ToArray(),
			shapes = shapes,
			columns = layout.columns,
			fingerprint = Fingerprint(transforms, bones, shapes),
		};
	}
	// FNV-1a over what decides which slot holds what. Only compared, never recomputed outside Unity.
	static int Fingerprint(List<TransformEntry> transforms, List<BoneEntry> bones, ShapeEntry[] shapes) {
		var text = string.Join("\n", bones.Select(b => $"{transforms[b.transform].path}:{string.Join(",", b.slots)}")
			.Concat(shapes.Select(s => $"{s.renderer}/{s.name}:{s.slot}")));
		uint h = 2166136261;
		foreach(var c in System.Text.Encoding.UTF8.GetBytes(text))
			h = (h ^ c) * 16777619;
		return (int)((h ^ (h >> 12) ^ (h >> 24)) & 0xFFF);
	}
	public static string Write(Animator animator, string path, Transform recorderRoot=null) {
		return Write(Create(animator, recorderRoot), animator, path);
	}
	public static string Write(Manifest manifest, Animator animator, string path) {
		if(EditorApplication.isPlaying)
			Debug.LogWarning("[ShaderMotion] Exporting the manifest in play mode: the rest pose may be wrong."
				+ " Export it in edit mode with the avatar unposed.", animator);
		System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path));
		var json = JsonUtility.ToJson(manifest, true);
		System.IO.File.WriteAllText(path, json);
		AssetDatabase.ImportAsset(path);
		// keep one copy per slot layout, so recordings made before a rebuild still have their manifest.
		// The Blender add-on picks the copy whose fingerprint matches the video by itself.
		var archive = path.Replace(".shadermotion.json", $".layout-{manifest.fingerprint:X3}.shadermotion.json");
		System.IO.File.WriteAllText(archive, json);
		AssetDatabase.ImportAsset(archive);
		Debug.Log($"[ShaderMotion] Wrote motion manifest ({manifest.bones.Length} bones,"
			+ $" {manifest.shapes.Count(s => s.slot >= 0)} blendshapes) to {path}",
			AssetDatabase.LoadAssetAtPath<Object>(path));
		return path;
	}
	public static string DefaultPath(Animator animator) {
		return MeshRecorder.CreatePath(animator, "Recorder").Replace(".asset", ".shadermotion.json");
	}

	[MenuItem("CONTEXT/Animator/ExportMotionManifest")]
	static void ExportFromAnimator(MenuCommand command) {
		var animator = (Animator)command.context;
		var recorder = animator.transform.Find("Recorder")?.GetComponent<SkinnedMeshRenderer>();
		var path = Write(animator, DefaultPath(animator), recorder ? recorder.rootBone : null);
		EditorGUIUtility.PingObject(AssetDatabase.LoadAssetAtPath<Object>(path));
	}

	static float[] V(Vector3 v) => new[]{v.x, v.y, v.z};
	static float[] Q(Quaternion q) => new[]{q.x, q.y, q.z, q.w};
}
}
#endif
