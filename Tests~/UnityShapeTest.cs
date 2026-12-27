// Unity test for ShapeRecorder.BuildMesh (the blendshape probe mesh). Not part of the package: Unity ignores
// folders ending in ~. To run it, copy this file into an Editor folder of a project that has ShaderMotion, then:
//   Unity.exe -batchmode -nographics -projectPath <project> -executeMethod ShapeTest.Run -logFile log.txt
// and look for "[ShapeTest]" lines in log.txt (exit code 0 = all passed).
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEditor;
using ShaderMotion;

public static class ShapeTest {
	static int fails;
	static void Check(bool ok, string msg) {
		if(ok) Debug.Log("[ShapeTest] ok   " + msg);
		else { fails++; Debug.LogError("[ShapeTest] FAIL " + msg); }
	}
	static bool Near(float a, float b, float eps=1e-4f) => Mathf.Abs(a-b) <= eps;

	public static void Run() {
		fails = 0;
		try { Body(); }
		catch(System.Exception e) { fails++; Debug.LogError("[ShapeTest] EXCEPTION " + e); }
		Debug.Log($"[ShapeTest] DONE fails={fails}");
		EditorApplication.Exit(fails == 0 ? 0 : 1);
	}

	static void Body() {
		// avatar-ish hierarchy with an FBX-style mesh root (rotated, scaled)
		var root = new GameObject("Root").transform;
		var hips = new GameObject("Hips").transform; hips.SetParent(root, false); hips.localPosition = new Vector3(0, 1, 0);
		var head = new GameObject("Head").transform; head.SetParent(hips, false); head.localPosition = new Vector3(0, 0.6f, 0);
		var face = new GameObject("Face"); face.transform.SetParent(root, false);
		face.transform.localRotation = Quaternion.Euler(-90, 0, 0); face.transform.localScale = Vector3.one * 100;

		// source mesh: a quad near the head, 2 submeshes, uv0, 3D uv1, colors, 3 blendshapes
		var src = new Mesh{name = "FaceMesh"};
		var toMesh = face.transform.worldToLocalMatrix;
		var verts = new[]{new Vector3(-.1f,1.6f,0), new Vector3(.1f,1.6f,0), new Vector3(-.1f,1.8f,0), new Vector3(.1f,1.8f,0)}
			.Select(v => toMesh.MultiplyPoint3x4(v)).ToArray();
		src.vertices = verts;
		src.normals = Enumerable.Repeat(Vector3.forward, 4).ToArray();
		src.tangents = Enumerable.Repeat(new Vector4(1,0,0,1), 4).ToArray();
		src.uv = new[]{new Vector2(0,0), new Vector2(1,0), new Vector2(0,1), new Vector2(1,1)};
		src.SetUVs(1, new List<Vector3>{new Vector3(1,2,3), new Vector3(4,5,6), new Vector3(7,8,9), new Vector3(1,1,1)});
		src.colors = new[]{Color.red, Color.green, Color.blue, Color.gray};
		src.subMeshCount = 2;
		src.SetTriangles(new[]{0,2,1}, 0);
		src.SetTriangles(new[]{1,2,3}, 1);
		src.bindposes = new[]{head.worldToLocalMatrix * face.transform.localToWorldMatrix};
		src.boneWeights = Enumerable.Repeat(new BoneWeight{boneIndex0 = 0, weight0 = 1}, 4).ToArray();
		var d = new Vector3[4]; d[0] = new Vector3(0, 0, 0.001f);
		src.AddBlendShapeFrame("jawOpen", 100, d, d, null);
		src.AddBlendShapeFrame("mouthSmileLeft", 50, d, null, null);
		src.AddBlendShapeFrame("mouthSmileLeft", 100, d.Select(x => x*3).ToArray(), null, null);
		src.AddBlendShapeFrame("other", 100, d, null, null);

		var probes = new List<(int shape, int slot)>{(0, 1664), (1, 1663)};
		var mesh = new Mesh();
		var bones = ShapeRecorder.BuildMesh(mesh, src, new[]{head}, hips, face.transform, probes);

		Check(mesh.vertexCount == 8, $"vertex count {mesh.vertexCount}");
		Check(bones.SequenceEqual(new[]{head, hips}), "bones = original + hips");
		Check(mesh.bindposes.Length == 2, "bindposes");
		Check(mesh.blendShapeCount == 3 && Enumerable.Range(0,3).All(i =>
			mesh.GetBlendShapeName(i) == src.GetBlendShapeName(i)
			&& mesh.GetBlendShapeFrameCount(i) == src.GetBlendShapeFrameCount(i)), "blendshape names/frames kept");
		Check(mesh.subMeshCount == 3 && mesh.GetTriangles(1).SequenceEqual(new[]{1,2,3}), "submeshes kept + probe submesh");
		Check(mesh.GetIndices(2).SequenceEqual(new[]{4,5,4, 6,7,6}), $"probe indices {string.Join(",", mesh.GetIndices(2))}");
		var uv1 = new List<Vector3>(); mesh.GetUVs(1, uv1);
		Check(mesh.GetVertexAttributeDimension(UnityEngine.Rendering.VertexAttribute.TexCoord1) == 3 && uv1[1] == new Vector3(4,5,6), "uv1 stays 3D");
		Check(mesh.colors[2] == Color.blue, "colors kept");
		Check(mesh.uv[4] == new Vector2(1664, 0) && mesh.uv[5] == new Vector2(7, 1) && mesh.uv[6] == new Vector2(1663, 0), "probe uv0");
		var dn = new Vector3[8]; var dv = new Vector3[8];
		mesh.GetBlendShapeFrameVertices(0, 0, dv, dn, null);
		Check(dn[0] == d[0] && dv[0] == d[0], "original blendshape deltas kept");

		// skin it: rotate the hips, "head chop" the head, set weights, bake, read the probes like the shader does
		var smr = face.AddComponent<SkinnedMeshRenderer>();
		smr.sharedMesh = mesh; smr.bones = bones;
		hips.localRotation = Quaternion.Euler(10, 70, -20);
		head.localScale = Vector3.one * 1e-4f;
		var weights = new[]{73f, 30f, 100f};
		for(int i=0; i<3; i++) smr.SetBlendShapeWeight(i, weights[i]);
		var baked = new Mesh();
		smr.BakeMesh(baked);
		var bv = baked.vertices; var bn = baked.normals;
		for(int j=0; j<2; j++) {
			var n0 = bn[4+2*j]; var delta = bv[5+2*j] - bv[4+2*j];
			var dataRaw = Vector3.Dot(n0, delta) / Vector3.Dot(n0, n0) / 2;
			Debug.Log($"[ShapeTest] probe {j}: |n|={n0.magnitude} data={dataRaw}");
			// BakeMesh normalizes normals and the probe frame here is 1 unit (0.01 * mesh scale 100), so raw = data
			Check(Near(dataRaw, j == 0 ? 0.365f : 0.15f, 1e-4f), $"probe {j} reads 0.5*weight ({dataRaw})");
			Check(Vector3.Cross(n0.normalized, delta.normalized).magnitude < 1e-3f, $"probe {j} moves along its normal");
		}

		// restore
		var settings = root.gameObject.AddComponent<BlendShapeSettings>();
		settings.originals = new[]{new BlendShapeSettings.Original{renderer = smr, mesh = src, bones = new[]{head},
			materials = new Material[2]}};
		ShapeRecorder.Restore(settings);
		Check(smr.sharedMesh == src && smr.bones.Length == 1 && settings.originals.Length == 0, "restore");

		// face tracking preset: exact names only, not avatar-base sliders that happen to start with "Eye"/"Jaw"
		var ft = new[]{"JawOpen", "jawOpen", "Jaw_Open", "FT/JawOpen", "mouthSmile_L", "EyeClosedLeft", "v2/MouthSmileLeft",
			"ue_TongueOut", "Mouth_Smile_Left", "Eye_Left_Blink", "eyeBlinkRight", "LipSuckUpperLeft"};
		var notFt = new[]{"Eye Slit", "Cheek Fluff +", "Nose +", "Brow +", "Jaw +", "Jaw Width +", "Eye Socket +",
			"Eye Socket -", "vrc.v_aa", "Blink", "Body Thick", "MouthSmileFluff"};
		foreach(var n in ft) Check(BlendShapeSettings.IsFaceTrackingShape(n), $"face tracking: {n}");
		foreach(var n in notFt) Check(!BlendShapeSettings.IsFaceTrackingShape(n), $"not face tracking: {n}");

		// visemes preset: VRChat viseme names bare or prefixed, and blinks
		var vis = new[]{"AA", "CH", "DD", "IH", "EE", "FF", "KK", "NN", "OH", "OU", "PP", "RR", "SS", "Sil", "TH",
			"vrc.v_aa", "v_ch", "Viseme_OU", "vrc.v_e", "vrc.blink_left", "Blink", "Blink_R"};
		var notVis = new[]{"Eye Slit", "Jaw +", "Vein", "visible", "Cheek Fluff +", "Nose +"};
		foreach(var n in vis) Check(BlendShapeSettings.IsVisemeOrBlinkShape(n), $"viseme/blink: {n}");
		foreach(var n in notVis) Check(!BlendShapeSettings.IsVisemeOrBlinkShape(n), $"not viseme: {n}");

		// header values round trip
		var hv = MotionLayout.HeaderValues(0xA5C, 21);
		Check(hv[0] == (141, 0.75f), "header marker");
		var fp = Enumerable.Range(0, 3).Sum(i => (int)(hv[1+i].value * 16) << (4*i));
		Check(fp == 0xA5C, $"header fingerprint {fp:X}");
		Check(hv[4].slot == 139 && (int)(hv[4].value*16) == 5 && hv[5].slot == 140 && (int)(hv[5].value*16) == 1, "header width");
		Check(MotionLayout.PlayerLayers.Select(MotionLayout.LayerColumn).SequenceEqual(new[]{0, 0, 13, 13}), "player columns");
		Check(MotionLayout.LayerColumn(11) == 15 && MotionLayout.LayerColumn(2) == 3, "original layers unchanged");
		Check(MotionLayout.ColumnsFor(3*110 + 109) == 13 && MotionLayout.PlayersThatFit(13) == 3, "Druffle-sized avatar: 13 columns, 3 players");
	}
}
