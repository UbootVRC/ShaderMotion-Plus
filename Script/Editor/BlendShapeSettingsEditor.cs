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
			"Building the recorder swaps these renderers' meshes for copies with hidden probe vertices, so the face " +
			"animates exactly as before. Only append to this list after recording, or older recordings decode wrongly.",
			MessageType.Info);

		if(!source)
			source = animator.GetComponentsInChildren<SkinnedMeshRenderer>(true)
				.Where(r => r.sharedMesh && !r.name.EndsWith("Recorder"))
				.OrderByDescending(r => settings.SourceMesh(r)?.blendShapeCount ?? 0).FirstOrDefault();
		source = (SkinnedMeshRenderer)EditorGUILayout.ObjectField("Mesh", source, typeof(SkinnedMeshRenderer), true);
		using(new EditorGUI.DisabledScope(!source || !source.transform.IsChildOf(animator.transform)))
			foreach(var (label, pattern) in BlendShapeSettings.presets)
				if(GUILayout.Button($"Add {label}")) {
					var mesh = settings.SourceMesh(source);
					Append(settings, source, Enumerable.Range(0, mesh?.blendShapeCount ?? 0)
						.Select(i => mesh.GetBlendShapeName(i)).Where(n => pattern.IsMatch(n)));
				}

		using(new EditorGUI.DisabledScope((settings.originals?.Length ?? 0) == 0))
			if(GUILayout.Button(new GUIContent("Restore original meshes",
					"Put back the meshes and materials the recorder replaced (e.g. to upload without recording)")))
				ShapeRecorder.Restore(settings);
		DrawDefaultInspector();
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
