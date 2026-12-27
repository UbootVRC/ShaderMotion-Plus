#if UNITY_EDITOR
using System.Collections.Generic;
using System.Linq;
using Path = System.IO.Path;
using UnityEngine;
using UnityEditor;
using UnityEditor.Animations;

namespace ShaderMotion.Addon {
// The blendshape probes are part of the avatar's own face meshes, so the shared Layer0~3 and RecorderOn/Off
// animations can't reach them. This gives the avatar copies of those animations that also move (P1~P4) and
// hide (Record off) the probes on its face renderers, and points its FX controller at the copies.
static class FaceClips {
	static readonly string[] Names = {"Layer0", "Layer1", "Layer2", "Layer3", "RecorderOn", "RecorderOff"};

	static string ClipPath(Animator animator, string name) =>
		Path.ChangeExtension(MeshRecorder.CreatePath(animator, name), "anim");
	static string[] FacePaths(Animator animator) {
		var settings = animator.GetComponent<BlendShapeSettings>();
		return (settings?.originals ?? new BlendShapeSettings.Original[0])
			.Where(o => o.renderer && o.renderer.transform.IsChildOf(animator.transform))
			.Select(o => AnimationUtility.CalculateTransformPath(o.renderer.transform, animator.transform))
			.Distinct().ToArray();
	}
	static Dictionary<string, AnimationClip> SourceClips() =>
		Resources.Load<AnimatorController>("SMVRCAFX").animationClips.Where(c => Names.Contains(c.name))
			.GroupBy(c => c.name).ToDictionary(g => g.Key, g => g.First());

	// (Re)write the avatar's clips. With create=false only clips that already exist are updated.
	public static Dictionary<string, AnimationClip> Write(Animator animator, bool create) {
		var faces = FacePaths(animator);
		var clips = new Dictionary<string, AnimationClip>();
		foreach(var (name, source) in SourceClips().Select(kv => (kv.Key, kv.Value))) {
			var path = ClipPath(animator, name);
			var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
			if(!clip) {
				if(!create)
					continue;
				System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path));
				clip = new AnimationClip();
				AssetDatabase.CreateAsset(clip, path);
			}
			EditorUtility.CopySerialized(source, clip);
			clip.name = Path.GetFileNameWithoutExtension(path);
			foreach(var face in faces)
				if(name.StartsWith("Layer")) {
					var binding = AnimationUtility.GetCurveBindings(source).First(b => b.propertyName == "material._Layer");
					var layer = AnimationUtility.GetEditorCurve(source, binding).Evaluate(0);
					SetCurve(clip, face, "material._SMShapeLayer", layer);
				} else
					SetCurve(clip, face, "material._SMShapeHide", name == "RecorderOff" ? 1 : 0);
			EditorUtility.SetDirty(clip);
			clips[name] = clip;
		}
		AssetDatabase.SaveAssets();
		return clips;
	}
	static void SetCurve(AnimationClip clip, string path, string property, float value) =>
		AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(path, typeof(SkinnedMeshRenderer), property),
			AnimationCurve.Constant(0, 1, value));

	// Call after the ShaderMotion layers were merged into the avatar's FX controller.
	public static void Apply(Animator animator, VRCA3Descriptor descriptor) {
		if(FacePaths(animator).Length == 0)
			return; // no blendshapes recorded: the shared animations are enough
		var clips = Write(animator, true);
		var shared = Resources.Load<AnimatorController>("SMVRCAFX");
		var controller = descriptor.GetController(VRCA3Descriptor.FX);
		if(!controller)
			return;
		if(controller == shared) { // the avatar had no FX controller of its own: don't edit the one all avatars share
			var path = Path.ChangeExtension(MeshRecorder.CreatePath(animator, "FX"), "controller");
			controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
			if(controller)
				AnimatorControllerUtil.CopyLayers(shared, controller); // back to the shared clips, replaced below
			else {
				AssetDatabase.CopyAsset(AssetDatabase.GetAssetPath(shared), path);
				controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
			}
			descriptor.SetController(VRCA3Descriptor.FX, controller);
		}
		var replace = SourceClips().ToDictionary(kv => kv.Value, kv => clips[kv.Key]);
		int count = 0;
		foreach(var layer in controller.layers.Where(l => l.stateMachine)) // synced layers have none
			foreach(var state in States(layer.stateMachine))
				if(state.motion is AnimationClip clip && replace.TryGetValue(clip, out var own)) {
					state.motion = own;
					EditorUtility.SetDirty(state);
					count++;
				}
		EditorUtility.SetDirty(controller);
		AssetDatabase.SaveAssets();
		Debug.Log($"[ShaderMotion] Face recording follows Record and P1-P4 ({count} animation states in {controller.name}).",
			controller);
	}
	static IEnumerable<AnimatorState> States(AnimatorStateMachine machine) =>
		machine.states.Select(s => s.state).Concat(machine.stateMachines.SelectMany(m => States(m.stateMachine)));
}
}
#endif
