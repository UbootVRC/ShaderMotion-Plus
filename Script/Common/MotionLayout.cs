using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using System.Text.RegularExpressions;

namespace ShaderMotion {
public class MotionLayout {
	public readonly int[][] bones;
	public readonly int[] blends;
	public readonly int[] shapes; // video slot per BlendShapeSettings entry, -1 = no room
	public MotionLayout(Skeleton skeleton, Morph morph, (int,int,int)[] boneLayout=null, (int,int,int)[] blendLayout=null,
			int shapeCount=0) {
		bones = new int[skeleton.bones.Length][];
		int index = -1;
		foreach(var (start, length, bone) in boneLayout??defaultHumanLayout) {
			index = start >= 0 ? start : index;
			var endIndex = index + length;
			if(length <= 3) {
				bones[bone] = Enumerable.Repeat(-1, 3).ToArray();
				for(int i=0; i<3; i++)
					if(length == 3 || HumanTrait.MuscleFromBone(bone, i) >= 0)
						bones[bone][i] = index++;
			} else if(length == 12) {
				bones[bone] = Enumerable.Repeat(-1, 3).Concat(Enumerable.Range(index, 12)).ToArray();
				index += 12;
			}
			Debug.Assert(index == endIndex);
		}
		// generic bones (physbones etc.): 3 swing-twist slots each, in list order after the reserved range
		int genericEnd = GenericSlotStart;
		for(int b=HumanTrait.BoneCount, slot=GenericSlotStart; b<skeleton.bones.Length; b++, slot+=3) {
			if(slot+3 > GenericSlotEnd) {
				Debug.LogWarning($"[ShaderMotion] Only the first {MaxGenericBones} generic bones fit in the video;"
					+ $" {skeleton.bones.Length-b} more are not recorded.");
				break;
			}
			bones[b] = new[]{slot, slot+1, slot+2};
			genericEnd = slot+3;
		}
		// blendshapes: 1 slot each, counting down from the end of the generic range, so adding shapes never
		// moves a bone and vice versa. Shapes that would overlap the generic bones are dropped.
		shapes = Enumerable.Range(0, shapeCount).Select(k => GenericSlotEnd-1-k)
			.Select(slot => slot >= genericEnd ? slot : -1).ToArray();
		if(shapes.Contains(-1))
			Debug.LogWarning($"[ShaderMotion] Only {shapes.Count(x => x >= 0)} of {shapeCount} blendshapes fit next to"
				+ $" the generic bones; the rest are not recorded.");
		blends = Enumerable.Repeat(-1, morph.blends.Length).ToArray();
		index = -1;
		foreach(var (start, length, blend) in blendLayout??defaultBlendLayout) {
			index = start >= 0 ? start : index;
			blends[blend] = index;
			index += length;
		}
	}

	// Generic bones start after upstream's reserved slots (130~144) and stop before column 37,
	// where the mirrored stripe of layer 1 begins. Layers 2+ would overlap them too,
	// so generic bones assume a single recorded avatar on layer 0.
	public const int GenericSlotStart = 145;
	public const int GenericSlotEnd = 37 * 45;
	public const int MaxGenericBones = (GenericSlotEnd - GenericSlotStart) / 3;

	// Header in upstream's reserved range: a marker, then a 12-bit fingerprint of the slot layout
	// (4 bits per slot, coarse enough to survive video compression). Decoders compare it with the manifest.
	public const int HeaderSlot = 141;
	public const float HeaderMarker = 0.75f;
	public static (int slot, float value)[] HeaderValues(int fingerprint) {
		return new[]{(HeaderSlot, HeaderMarker)}.Concat(Enumerable.Range(0, 3).Select(i =>
			(HeaderSlot+1+i, ((fingerprint >> (4*i) & 15) + 0.5f) / 16))).ToArray();
	}

	// rough count of unused data slots for the editor UIs
	public static int SlotsFree(Animator animator) {
		return GenericSlotEnd - GenericSlotStart
			- 3 * (GenericBoneSettings.GetBones(animator)?.Length ?? 0)
			- (BlendShapeSettings.GetShapes(animator)?.Length ?? 0);
	}

	public static (int, int, int)[] defaultBlendLayout = new []{
		( 80, 2, (int)BlendSpacePreset.LipSync),
		( 82, 2, (int)BlendSpacePreset.Blink),
		( 88, 2, (int)BlendSpacePreset.Emotion),
	};
	public static (int, int, int)[] defaultHumanLayout = new []{
		// roughly ordered by HumanTrait.GetBoneDefaultHierarchyMass
		(  0,12, (int)HumanBodyBones.Hips),
		( -1, 3, (int)HumanBodyBones.Spine),
		( -1, 3, (int)HumanBodyBones.Chest),
		( -1, 3, (int)HumanBodyBones.UpperChest),
		( -1, 3, (int)HumanBodyBones.Neck),
		( -1, 3, (int)HumanBodyBones.Head),
		( 27, 3, (int)HumanBodyBones.LeftUpperLeg),
		( -1, 3, (int)HumanBodyBones.RightUpperLeg),
		( -1, 3, (int)HumanBodyBones.LeftLowerLeg),
		( -1, 3, (int)HumanBodyBones.RightLowerLeg),
		( -1, 3, (int)HumanBodyBones.LeftFoot),
		( -1, 3, (int)HumanBodyBones.RightFoot),

		( 45, 3, (int)HumanBodyBones.LeftShoulder),
		( -1, 3, (int)HumanBodyBones.RightShoulder),
		( -1, 3, (int)HumanBodyBones.LeftUpperArm),
		( -1, 3, (int)HumanBodyBones.RightUpperArm),
		( -1, 3, (int)HumanBodyBones.LeftLowerArm),
		( -1, 3, (int)HumanBodyBones.RightLowerArm),
		( -1, 3, (int)HumanBodyBones.LeftHand),
		( -1, 3, (int)HumanBodyBones.RightHand),
		( 69, 1, (int)HumanBodyBones.LeftToes), // toe > eye in mass
		( -1, 1, (int)HumanBodyBones.RightToes),
		( -1, 2, (int)HumanBodyBones.LeftEye), // TODO: merge with lookat
		( -1, 2, (int)HumanBodyBones.RightEye),
		// ( -1, 2, (int)HumanBodyBones.Jaw), // TODO: deprecated. merge with lipsync
		// 77~89: reserved (morph)

		( 90, 2, (int)HumanBodyBones.LeftThumbProximal),
		( -1, 1, (int)HumanBodyBones.LeftThumbIntermediate),
		( -1, 1, (int)HumanBodyBones.LeftThumbDistal),
		( -1, 2, (int)HumanBodyBones.LeftIndexProximal),
		( -1, 1, (int)HumanBodyBones.LeftIndexIntermediate),
		( -1, 1, (int)HumanBodyBones.LeftIndexDistal),
		( -1, 2, (int)HumanBodyBones.LeftMiddleProximal),
		( -1, 1, (int)HumanBodyBones.LeftMiddleIntermediate),
		( -1, 1, (int)HumanBodyBones.LeftMiddleDistal),
		( -1, 2, (int)HumanBodyBones.LeftRingProximal),
		( -1, 1, (int)HumanBodyBones.LeftRingIntermediate),
		( -1, 1, (int)HumanBodyBones.LeftRingDistal),
		( -1, 2, (int)HumanBodyBones.LeftLittleProximal),
		( -1, 1, (int)HumanBodyBones.LeftLittleIntermediate),
		( -1, 1, (int)HumanBodyBones.LeftLittleDistal),
		(110, 2, (int)HumanBodyBones.RightThumbProximal),
		( -1, 1, (int)HumanBodyBones.RightThumbIntermediate),
		( -1, 1, (int)HumanBodyBones.RightThumbDistal),
		( -1, 2, (int)HumanBodyBones.RightIndexProximal),
		( -1, 1, (int)HumanBodyBones.RightIndexIntermediate),
		( -1, 1, (int)HumanBodyBones.RightIndexDistal),
		( -1, 2, (int)HumanBodyBones.RightMiddleProximal),
		( -1, 1, (int)HumanBodyBones.RightMiddleIntermediate),
		( -1, 1, (int)HumanBodyBones.RightMiddleDistal),
		( -1, 2, (int)HumanBodyBones.RightRingProximal),
		( -1, 1, (int)HumanBodyBones.RightRingIntermediate),
		( -1, 1, (int)HumanBodyBones.RightRingDistal),
		( -1, 2, (int)HumanBodyBones.RightLittleProximal),
		( -1, 1, (int)HumanBodyBones.RightLittleIntermediate),
		( -1, 1, (int)HumanBodyBones.RightLittleDistal),
		// 130~144: reserved
	};
}
}