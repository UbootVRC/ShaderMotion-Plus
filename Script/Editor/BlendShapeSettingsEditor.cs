using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEditor;

namespace ShaderMotion {
[CustomEditor(typeof(BlendShapeSettings))]
public class BlendShapeSettingsEditor : Editor {
	SkinnedMeshRenderer source;

	public override void OnInspectorGUI() {
		var settings = (BlendShapeSettings)target;
		var animator = settings.GetComponent<Animator>();
		if(!animator || !animator.isHuman) {
			EditorGUILayout.HelpBox("Put this on the avatar root, next to a humanoid Animator.", MessageType.Error);
			DrawDefaultInspector();
			return;
		}
		var count = settings.shapes?.Length ?? 0;
		EditorGUILayout.HelpBox(
			$"{count} blendshapes ({count} video slots, ~{MotionLayout.SlotsFree(animator)} free).\n" +
			$"{MotionLayout.DescribeSize(animator)}\n" +
			"Building the recorder swaps these renderers' meshes for copies with hidden probe vertices, so the face " +
			"animates exactly as before. After changing a list, click Setup Motion Recorder and Setup Animator, then upload again.",
			MessageType.Info);
		DrawStatus(settings, animator);

		if(!source)
			source = animator.GetComponentsInChildren<SkinnedMeshRenderer>(true)
				.Where(r => r.sharedMesh && !r.name.EndsWith("Recorder"))
				.OrderByDescending(r => FaceTrackingCount(settings.SourceMesh(r)))
				.ThenByDescending(r => settings.SourceMesh(r)?.blendShapeCount ?? 0).FirstOrDefault();
		source = (SkinnedMeshRenderer)EditorGUILayout.ObjectField("Mesh", source, typeof(SkinnedMeshRenderer), true);
		using(new EditorGUI.DisabledScope(!source || !source.transform.IsChildOf(animator.transform)))
			foreach(var (label, match) in BlendShapeSettings.presets)
				if(GUILayout.Button($"Add {label}")) {
					var mesh = settings.SourceMesh(source);
					// visemes: also whatever the avatar descriptor uses for lip sync and eyelids on this mesh
					var extra = label.StartsWith("Visemes") ? new HashSet<string>(DescriptorShapes(animator, source, mesh))
						: new HashSet<string>();
					var names = Enumerable.Range(0, mesh?.blendShapeCount ?? 0)
						.Select(i => mesh.GetBlendShapeName(i)).Where(n => match(n) || extra.Contains(n)).ToArray();
					if(names.Length == 0)
						EditorUtility.DisplayDialog("ShaderMotion", $"No blendshapes on {source.name} match \"{label}\"."
							+ " If the face tracking shapes are on another mesh, pick it in the Mesh field.", "OK");
					else
						Append(settings, source, names);
				}
		using(new EditorGUI.DisabledScope((settings.shapes?.Length ?? 0) == 0))
			if(GUILayout.Button("Clear list")) {
				Undo.RecordObject(settings, "Clear blendshapes");
				settings.shapes = new BlendShapeSettings.Shape[0];
				EditorUtility.SetDirty(settings);
			}

		using(new EditorGUI.DisabledScope((settings.originals?.Length ?? 0) == 0))
			if(GUILayout.Button(new GUIContent("Restore original meshes",
					"Put back the meshes and materials the recorder replaced (e.g. to upload without recording)")))
				ShapeRecorder.Restore(settings);
		DrawDefaultInspector();
	}
	// per renderer: is the generated probe mesh in place? plus a heads-up about upload-time mesh optimizers
	static void DrawStatus(BlendShapeSettings settings, Animator animator) {
		var lines = new List<string>();
		var warn = false;
		foreach(var group in (settings.shapes ?? new BlendShapeSettings.Shape[0]).Where(s => s.renderer)
				.GroupBy(s => s.renderer)) {
			var smr = group.Key;
			var orig = (settings.originals ?? new BlendShapeSettings.Original[0]).FirstOrDefault(o => o.renderer == smr);
			var swapped = orig.mesh && smr.sharedMesh && smr.sharedMesh != orig.mesh;
			warn |= !swapped;
			lines.Add($"{smr.name}: {group.Count()} shapes, " + (swapped ? "probe mesh in place (ready to record)"
				: "still the original mesh. Build the recorder before uploading, or nothing is recorded"));
		}
		var optimizers = animator.GetComponentsInChildren<Component>(true).Where(c => c)
			.Select(c => c.GetType().Name).Where(n => optimizerTypes.Contains(n)).Distinct().ToArray();
		if(optimizers.Length > 0) {
			warn = true;
			lines.Add($"Found {string.Join(", ", optimizers)}: avatar optimizers rebuild meshes at upload and can drop the"
				+ " hidden probe triangles. If blendshapes come out empty, exclude the face mesh from them.");
		}
		if(lines.Count > 0)
			EditorGUILayout.HelpBox(string.Join("\n", lines), warn ? MessageType.Warning : MessageType.None);
	}
	static readonly HashSet<string> optimizerTypes = new HashSet<string>{
		"TraceAndOptimize", "MergeSkinnedMesh", "d4rkAvatarOptimizer"};

	// lip sync visemes and eyelid shapes the VRChat avatar descriptor assigns to smr (read by reflection, no SDK needed)
	static IEnumerable<string> DescriptorShapes(Animator animator, SkinnedMeshRenderer smr, Mesh mesh) {
		var desc = animator.GetComponents<Component>().FirstOrDefault(c => c && c.GetType().Name == "VRCAvatarDescriptor");
		if(!desc || !mesh)
			yield break;
		var t = desc.GetType();
		if(t.GetField("VisemeSkinnedMesh")?.GetValue(desc) as SkinnedMeshRenderer == smr
				&& t.GetField("VisemeBlendShapes")?.GetValue(desc) is string[] visemes)
			foreach(var v in visemes)
				if(!string.IsNullOrEmpty(v))
					yield return v;
		var look = t.GetField("customEyeLookSettings")?.GetValue(desc);
		var lt = look?.GetType();
		if(look != null && lt.GetField("eyelidsSkinnedMesh")?.GetValue(look) as SkinnedMeshRenderer == smr
				&& lt.GetField("eyelidsBlendshapes")?.GetValue(look) is int[] eyelids)
			foreach(var i in eyelids)
				if(i >= 0 && i < mesh.blendShapeCount)
					yield return mesh.GetBlendShapeName(i);
	}
	static int FaceTrackingCount(Mesh mesh) {
		return mesh ? Enumerable.Range(0, mesh.blendShapeCount)
			.Count(i => BlendShapeSettings.IsFaceTrackingShape(mesh.GetBlendShapeName(i))) : 0;
	}
	static void Append(BlendShapeSettings settings, SkinnedMeshRenderer smr, IEnumerable<string> names) {
		var existing = new HashSet<(SkinnedMeshRenderer, string)>(
			(settings.shapes ?? new BlendShapeSettings.Shape[0]).Select(s => (s.renderer, s.name)));
		var added = names.Where(n => existing.Add((smr, n)))
			.Select(n => new BlendShapeSettings.Shape{renderer = smr, name = n}).ToArray();
		Undo.RecordObject(settings, "Add blendshapes");
		settings.shapes = (settings.shapes ?? new BlendShapeSettings.Shape[0]).Concat(added).ToArray();
		EditorUtility.SetDirty(settings);
		Debug.Log($"[ShaderMotion] Added {added.Length} blendshapes from {smr.name} ({settings.shapes.Length} total).", settings);
	}
}
}
