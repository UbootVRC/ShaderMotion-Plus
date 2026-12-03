using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderMotion {
// Ordered list of non-humanoid bones to record (physbone chains, animated accessories, ...).
// The video only stores slot numbers, not bone names: entry i is always written to the same slots.
// So the recorder and the decoder must both read this list from the same avatar, and editing it
// after recording makes older recordings decode onto the wrong bones.
// Missing (null) entries keep their slots, so deleting a bone doesn't shift the bones after it.
// It's only needed in the editor (the recorder mesh bakes the bones in), so in VRChat projects it's
// marked IEditorOnly: the SDK strips it silently on upload instead of warning and "auto fixing" it away.
public class GenericBoneSettings : MonoBehaviour
#if SHADERMOTION_VRCSDK
	, VRC.SDKBase.IEditorOnly
#endif
{
	public Transform[] bones = new Transform[0];

	public static Transform[] GetBones(Animator animator) {
		var settings = animator ? animator.GetComponent<GenericBoneSettings>() : null;
		return settings && settings.bones != null && settings.bones.Length > 0
			? (Transform[])settings.bones.Clone() : null;
	}

	// VRChat SDK types are matched by name so this package doesn't depend on the SDK.
	static readonly string[] physBoneTypeNames = {"VRCPhysBoneBase", "VRCPhysBone"};
	public static bool IsPhysBone(Component c) {
		for(var t = c ? c.GetType() : null; t != null; t = t.BaseType)
			if(physBoneTypeNames.Contains(t.Name))
				return true;
		return false;
	}
	public static IEnumerable<Behaviour> GetPhysBones(Component root) {
		return root.GetComponentsInChildren<Behaviour>(true).Where(IsPhysBone);
	}

	// Every transform a physbone component moves, depth-first in hierarchy order.
	// Humanoid bones are skipped (they're already recorded) and so are their subtrees,
	// unless the humanoid bone is the physbone's own root.
	public static IEnumerable<Transform> GetPhysBoneTransforms(Animator animator) {
		var human = new HashSet<Transform>(Enumerable.Range(0, HumanTrait.BoneCount)
			.Select(i => animator.GetBoneTransform((HumanBodyBones)i)).Where(t => t));
		foreach(var pb in GetPhysBones(animator)) {
			var root = GetField<Transform>(pb, "rootTransform") ?? pb.transform;
			var ignore = new HashSet<Transform>(
				(GetField<System.Collections.IEnumerable>(pb, "ignoreTransforms") ?? new Transform[0])
				.OfType<Transform>().Where(t => t));
			foreach(var t in Walk(root, true, human, ignore))
				yield return t;
		}
	}
	static IEnumerable<Transform> Walk(Transform t, bool isRoot, HashSet<Transform> human, HashSet<Transform> ignore) {
		if(ignore.Contains(t) || (!isRoot && human.Contains(t)))
			yield break;
		if(!human.Contains(t))
			yield return t;
		foreach(Transform child in t)
			foreach(var x in Walk(child, false, human, ignore))
				yield return x;
	}
	static T GetField<T>(object obj, string name) where T : class {
		for(var type = obj.GetType(); type != null; type = type.BaseType) {
			var field = type.GetField(name, System.Reflection.BindingFlags.Instance
				| System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
			if(field != null) {
				var value = field.GetValue(obj) as T;
				return value is Object o && !o ? null : value; // unity fake-null
			}
		}
		return null;
	}
}
}
