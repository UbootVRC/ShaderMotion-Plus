using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using System.Text.RegularExpressions;

namespace ShaderMotion {
public class MotionLayout {
	public readonly int[][] bones;
	public readonly int[] blends;
	public readonly int[] shapes; // video slot per BlendShapeSettings entry, -1 = no room
	public readonly int columns;  // width of this avatar's section of the video, in tile columns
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
		// blendshapes: 1 slot each, right after the generic bones, so the avatar's section stays as narrow as
		// possible and leaves room for other players. Adding bones moves them, which the fingerprint catches.
		shapes = Enumerable.Range(genericEnd, shapeCount).Select(slot => slot < GenericSlotEnd ? slot : -1).ToArray();
		columns = ColumnsFor(genericEnd - GenericSlotStart + shapes.Count(x => x >= 0));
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

	// Generic bones and blendshapes start after upstream's reserved slots (130~144) and stop before column 37.
	// How many players fit in one video depends on how wide everyone's section is, see PlayersThatFit.
	public const int GenericSlotStart = 145;
	public const int GenericSlotEnd = 37 * 45;
	public const int MaxGenericBones = (GenericSlotEnd - GenericSlotStart) / 3;

	// Several players in one video: P1 starts at the left edge, P2 at the right edge (mirrored), P3 at column 13
	// going right, P4 next to it going left (mirrored). So P1+P2 may use 20 columns each, P1+P2+P3 13 each,
	// and with all four P3 and P4 share 14. The Layer animations in VRC_Avatar_Addon use these values.
	public static readonly int[] PlayerLayers = {0, 1, 38, 39};
	// first column of a layer, counted from its edge of the frame. Same as layerOffset in VideoLayout.hlsl
	public static int LayerColumn(int layer) => layer < 12 ? layer/2 * 3 : layer/2 - 6;
	public static int ColumnsFor(int extraSlots) => (GenericSlotStart + extraSlots + 44) / 45;
	public static int PlayersThatFit(int columns) => columns <= 7 ? 4 : columns <= 13 ? 3 : columns <= 20 ? 2 : 1;

	// Header in upstream's reserved range, 4 bits per slot so it survives video compression:
	// 139~140 section width in columns (low bits first), 141 marker, 142~144 12-bit fingerprint of the slot layout.
	// Decoders compare the fingerprint with the manifest, and use the width to notice players that overlap.
	public const int HeaderSlot = 141;
	public const float HeaderMarker = 0.75f;
	public static (int slot, float value)[] HeaderValues(int fingerprint, int columns) {
		float Nibble(int x, int i) => ((x >> (4*i) & 15) + 0.5f) / 16;
		return new[]{(HeaderSlot, HeaderMarker)}
			.Concat(Enumerable.Range(0, 3).Select(i => (HeaderSlot+1+i, Nibble(fingerprint, i))))
			.Concat(Enumerable.Range(0, 2).Select(i => (HeaderSlot-2+i, Nibble(columns, i)))).ToArray();
	}

	// one line for the editor UIs: how big this avatar's section is and who else fits next to it
	public static string DescribeSize(Animator animator) {
		var columns = Mathf.Min(ColumnsFor(GenericSlotEnd - GenericSlotStart - SlotsFree(animator)), GenericSlotEnd / 45);
		var players = PlayersThatFit(columns);
		return $"Uses {columns} of the video's 40 columns: " + (players == 1
			? "too wide to share a video with a player this size." : $"up to {players} players this size fit in one video.");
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