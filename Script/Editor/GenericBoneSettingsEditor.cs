using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEditor;

namespace ShaderMotion {
[CustomEditor(typeof(GenericBoneSettings))]
public class GenericBoneSettingsEditor : Editor {
	public override void OnInspectorGUI() {
		var settings = (GenericBoneSettings)target;
		var animator = settings.GetComponent<Animator>();
		if(!animator || !animator.isHuman) {
			EditorGUILayout.HelpBox("Put this on the avatar root, next to a humanoid Animator.", MessageType.Error);
			DrawDefaultInspector();
			return;
		}

		var count = settings.bones?.Length ?? 0;
		var missing = settings.bones?.Count(b => !b) ?? 0;
		EditorGUILayout.HelpBox(
			$"{count} / {MotionLayout.MaxGenericBones} extra bones ({count*3} video slots).\n" +
			$"{MotionLayout.DescribeSize(animator)}\n" +
			"The video stores slot numbers, not names: record and decode with this same list. " +
			"Only append to it after recording, or older recordings decode onto the wrong bones.",
			count > MotionLayout.MaxGenericBones ? MessageType.Error : MessageType.Info);
		if(missing > 0)
			EditorGUILayout.HelpBox($"{missing} entries are missing. They keep their slots so later bones don't shift.",
				MessageType.Warning);

		using(new EditorGUILayout.HorizontalScope()) {
			if(GUILayout.Button(new GUIContent("Add PhysBone chains",
					"Append every transform moved by a VRC PhysBone on this avatar")))
				Append(settings, GenericBoneSettings.GetPhysBoneTransforms(animator));
			using(new EditorGUI.DisabledScope(Selection.transforms.Length == 0))
				if(GUILayout.Button(new GUIContent("Add selected",
						"Append the transforms selected in the Hierarchy (e.g. bones moved by animations)")))
					Append(settings, Selection.transforms.Where(t => t.IsChildOf(settings.transform))
						.OrderBy(t => HierarchyOrder(t, settings.transform)));
		}
		DrawDefaultInspector();
	}
	static void Append(GenericBoneSettings settings, IEnumerable<Transform> bones) {
		var animator = settings.GetComponent<Animator>();
		var human = new HashSet<Transform>(Enumerable.Range(0, HumanTrait.BoneCount)
			.Select(i => animator.GetBoneTransform((HumanBodyBones)i)).Where(t => t));
		var existing = new HashSet<Transform>(settings.bones ?? new Transform[0]);
		var added = bones.Where(t => t && t != settings.transform && !human.Contains(t) && existing.Add(t)).ToArray();
		Undo.RecordObject(settings, "Add generic bones");
		settings.bones = (settings.bones ?? new Transform[0]).Concat(added).ToArray();
		EditorUtility.SetDirty(settings);
		Debug.Log($"[ShaderMotion] Added {added.Length} bones ({settings.bones.Length} total).", settings);
	}
	static string HierarchyOrder(Transform t, Transform root) {
		var path = new List<int>();
		for(; t && t != root; t = t.parent)
			path.Insert(0, t.GetSiblingIndex());
		return string.Join(".", path.Select(i => i.ToString("D5")));
	}
}
}
