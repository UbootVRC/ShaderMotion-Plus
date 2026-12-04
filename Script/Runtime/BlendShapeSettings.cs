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

	// shape name presets, matched against the mesh's blendshape names
	public static readonly (string label, System.Func<string, bool> match)[] presets = {
		("Face tracking (Unified Expressions / ARKit / SRanipal)", IsFaceTrackingShape),
		("Visemes and blink", IsVisemeOrBlinkShape),
		("All shapes", name => true),
	};

	// Exact face tracking shape names (not prefixes: avatar bases have sliders like "Eye Slit" or "Jaw +").
	// Compared without case, spaces, '_', '.' or '-', after any "Folder/" part and a common prefix (ft, ue, v2...).
	// For names ending in Left/Right, the short _L/_R forms count too.
	static readonly string[] faceTrackingNames = {
		// ARKit (52)
		"eyeBlinkLeft", "eyeLookDownLeft", "eyeLookInLeft", "eyeLookOutLeft", "eyeLookUpLeft", "eyeSquintLeft", "eyeWideLeft",
		"eyeBlinkRight", "eyeLookDownRight", "eyeLookInRight", "eyeLookOutRight", "eyeLookUpRight", "eyeSquintRight", "eyeWideRight",
		"jawForward", "jawLeft", "jawRight", "jawOpen", "mouthClose", "mouthFunnel", "mouthPucker", "mouthLeft", "mouthRight",
		"mouthSmileLeft", "mouthSmileRight", "mouthFrownLeft", "mouthFrownRight", "mouthDimpleLeft", "mouthDimpleRight",
		"mouthStretchLeft", "mouthStretchRight", "mouthRollLower", "mouthRollUpper", "mouthShrugLower", "mouthShrugUpper",
		"mouthPressLeft", "mouthPressRight", "mouthLowerDownLeft", "mouthLowerDownRight", "mouthUpperUpLeft", "mouthUpperUpRight",
		"browDownLeft", "browDownRight", "browInnerUp", "browOuterUpLeft", "browOuterUpRight", "cheekPuff",
		"cheekSquintLeft", "cheekSquintRight", "noseSneerLeft", "noseSneerRight", "tongueOut",
		// Unified Expressions (base + blended shapes)
		"EyeLookOutRight", "EyeLookInRight", "EyeLookUpRight", "EyeLookDownRight", "EyeLookOutLeft", "EyeLookInLeft",
		"EyeLookUpLeft", "EyeLookDownLeft", "EyeClosedRight", "EyeClosedLeft", "EyeSquintRight", "EyeSquintLeft",
		"EyeWideRight", "EyeWideLeft", "EyeDilationRight", "EyeDilationLeft", "EyeConstrictRight", "EyeConstrictLeft",
		"BrowPinchRight", "BrowPinchLeft", "BrowLowererRight", "BrowLowererLeft", "BrowInnerUpRight", "BrowInnerUpLeft",
		"BrowOuterUpRight", "BrowOuterUpLeft", "NoseSneerRight", "NoseSneerLeft", "NasalDilationRight", "NasalDilationLeft",
		"NasalConstrictRight", "NasalConstrictLeft", "CheekSquintRight", "CheekSquintLeft", "CheekPuffRight", "CheekPuffLeft",
		"CheekSuckRight", "CheekSuckLeft", "JawBackward", "JawClench", "JawMandibleRaise", "MouthClosed",
		"LipSuckUpperRight", "LipSuckUpperLeft", "LipSuckLowerRight", "LipSuckLowerLeft", "LipSuckCornerRight", "LipSuckCornerLeft",
		"LipFunnelUpperRight", "LipFunnelUpperLeft", "LipFunnelLowerRight", "LipFunnelLowerLeft",
		"LipPuckerUpperRight", "LipPuckerUpperLeft", "LipPuckerLowerRight", "LipPuckerLowerLeft",
		"MouthUpperUpRight", "MouthUpperUpLeft", "MouthLowerDownRight", "MouthLowerDownLeft",
		"MouthUpperDeepenRight", "MouthUpperDeepenLeft", "MouthUpperRight", "MouthUpperLeft", "MouthLowerRight", "MouthLowerLeft",
		"MouthCornerPullRight", "MouthCornerPullLeft", "MouthCornerSlantRight", "MouthCornerSlantLeft",
		"MouthFrownRight", "MouthFrownLeft", "MouthStretchRight", "MouthStretchLeft", "MouthDimpleRight", "MouthDimpleLeft",
		"MouthRaiserUpper", "MouthRaiserLower", "MouthPressRight", "MouthPressLeft", "MouthTightenerRight", "MouthTightenerLeft",
		"TongueUp", "TongueDown", "TongueRight", "TongueLeft", "TongueRoll", "TongueBendDown", "TongueCurlUp",
		"TongueSquish", "TongueFlat", "TongueTwistRight", "TongueTwistLeft", "SoftPalateClose", "ThroatSwallow",
		"NeckFlexRight", "NeckFlexLeft",
		"EyeClosed", "EyeWide", "EyeSquint", "EyeDilation", "EyeConstrict", "BrowDown", "BrowUp", "BrowInnerUp", "BrowOuterUp",
		"BrowExpressionRight", "BrowExpressionLeft", "BrowDownRight", "BrowDownLeft", "BrowUpRight", "BrowUpLeft",
		"MouthSmileRight", "MouthSmileLeft", "MouthSadRight", "MouthSadLeft", "CheekSquint", "CheekSuck", "LipFunnel", "LipPucker",
		"LipSuckUpper", "LipSuckLower", "MouthUpperUp", "MouthLowerDown", "MouthOpen", "MouthStretch", "MouthSmile", "MouthSad",
		"NoseSneer", "MouthX", "MouthUpperX", "MouthLowerX",
		// SRanipal (VIVE)
		"Eye_Left_Blink", "Eye_Left_Wide", "Eye_Left_Right", "Eye_Left_Left", "Eye_Left_Up", "Eye_Left_Down", "Eye_Left_Squeeze",
		"Eye_Right_Blink", "Eye_Right_Wide", "Eye_Right_Right", "Eye_Right_Left", "Eye_Right_Up", "Eye_Right_Down", "Eye_Right_Squeeze",
		"Eye_Frown", "Eye_Left_Frown", "Eye_Right_Frown",
		"Jaw_Right", "Jaw_Left", "Jaw_Forward", "Jaw_Open", "Mouth_Ape_Shape", "Mouth_Upper_Right", "Mouth_Upper_Left",
		"Mouth_Lower_Right", "Mouth_Lower_Left", "Mouth_Upper_Overturn", "Mouth_Lower_Overturn", "Mouth_Pout",
		"Mouth_Smile_Right", "Mouth_Smile_Left", "Mouth_Sad_Right", "Mouth_Sad_Left", "Cheek_Puff_Right", "Cheek_Puff_Left",
		"Cheek_Suck", "Mouth_Upper_UpRight", "Mouth_Upper_UpLeft", "Mouth_Lower_DownRight", "Mouth_Lower_DownLeft",
		"Mouth_Upper_Inside", "Mouth_Lower_Inside", "Mouth_Lower_Overlay", "Tongue_LongStep1", "Tongue_LongStep2",
		"Tongue_Down", "Tongue_Up", "Tongue_Right", "Tongue_Left", "Tongue_Roll", "Tongue_UpLeft_Morph",
		"Tongue_UpRight_Morph", "Tongue_DownLeft_Morph", "Tongue_DownRight_Morph",
	};
	static readonly string[] faceTrackingPrefixes = {"", "ft", "ue", "v2", "vrcft", "arkit", "sranipal", "unified"};
	static HashSet<string> faceTrackingSet;

	// VRChat's 15 visemes, bare ("AA", "Sil") or prefixed ("vrc.v_aa", "v_ch", "Viseme_OU"), and blink shapes.
	// The editor also adds whatever the avatar descriptor uses for lip sync and eyelids.
	static readonly HashSet<string> visemeNames = new HashSet<string>{
		"sil", "pp", "ff", "th", "dd", "kk", "ch", "ss", "nn", "rr", "aa", "e", "ee", "ih", "i", "oh", "o", "ou", "u"};
	public static bool IsVisemeOrBlinkShape(string name) {
		var n = Regex.Replace(Normalize(name), @"^(vrcv|vrc|viseme|vis|v)(?=.)", "");
		return visemeNames.Contains(Normalize(name)) || visemeNames.Contains(n) || n.StartsWith("blink");
	}

	static string Normalize(string name) {
		name = name.Substring(name.LastIndexOf('/') + 1);
		return Regex.Replace(name.ToLowerInvariant(), @"[\s_.\-]", "");
	}
	public static bool IsFaceTrackingShape(string name) {
		if(faceTrackingSet == null) {
			faceTrackingSet = new HashSet<string>();
			foreach(var n in faceTrackingNames.Select(Normalize)) {
				faceTrackingSet.Add(n);
				if(n.EndsWith("left"))  faceTrackingSet.Add(n.Substring(0, n.Length-4) + "l");
				if(n.EndsWith("right")) faceTrackingSet.Add(n.Substring(0, n.Length-5) + "r");
			}
		}
		var norm = Normalize(name);
		return faceTrackingPrefixes.Any(p => norm.StartsWith(p) && faceTrackingSet.Contains(norm.Substring(p.Length)));
	}
}
}
