#if UNITY_EDITOR
using System.Collections.Generic;
using System.Linq;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEditor;

namespace ShaderMotion {
// Records blendshape weights by swapping each listed face renderer's mesh for a copy with "probe" vertex
// pairs, drawn by the MeshRecorder material in an extra submesh. A recorded shape moves its probe by
// (weight/100) * ProbeSize, which the recorder shader turns into a slot value of 0.5 * weight/100.
// Because the probes live inside the face mesh, whatever drives the face (visemes, face tracking,
// gestures, toggles) is recorded with no extra setup. The probes are skinned to the hips, not the
// head, because VRChat shrinks the head bone in first person.
public static class ShapeRecorder {
	const float ProbeSize = 0.01f; // probe frame size in mesh units: big enough to stay precise in float

	public static void Apply(Animator animator, MotionLayout layout) {
		var settings = animator.GetComponent<BlendShapeSettings>();
		if(!settings || settings.shapes == null || settings.shapes.Length == 0)
			return;
		var hips = animator.GetBoneTransform(HumanBodyBones.Hips);
		var material = Resources.Load<Material>("MeshRecorder");
		Undo.RecordObject(settings, "Record blendshapes");
		var originals = (settings.originals ?? new BlendShapeSettings.Original[0]).Where(o => o.renderer).ToList();
		int recorded = 0;

		foreach(var group in settings.shapes.Select((shape, k) => (shape, k)).Where(x => x.shape.renderer)
				.GroupBy(x => x.shape.renderer)) {
			var smr = group.Key;
			if(!smr.transform.IsChildOf(animator.transform)) {
				Debug.LogWarning($"[ShaderMotion] {smr.name} is not part of this avatar; its blendshapes are skipped.", smr);
				continue;
			}
			var idx = originals.FindIndex(o => o.renderer == smr);
			if(idx < 0) {
				originals.Add(new BlendShapeSettings.Original{renderer = smr, mesh = smr.sharedMesh,
					materials = smr.sharedMaterials, bones = smr.bones});
				idx = originals.Count-1;
			}
			var orig = originals[idx];
			if(!orig.mesh)
				continue;

			var probes = new List<(int shape, int slot)>();
			foreach(var (shape, k) in group) {
				var index = orig.mesh.GetBlendShapeIndex(shape.name);
				if(index < 0)
					Debug.LogWarning($"[ShaderMotion] {smr.name} has no blendshape \"{shape.name}\"; skipped.", smr);
				else if(layout.shapes[k] >= 0)
					probes.Add((index, layout.shapes[k]));
			}

			var path = MeshRecorder.CreatePath(animator, $"{smr.name}Shapes");
			var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(System.IO.Path.ChangeExtension(path, "mesh"));
			if(!mesh) {
				System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
				mesh = new Mesh();
				AssetDatabase.CreateAsset(mesh, System.IO.Path.ChangeExtension(path, "mesh"));
			}
			var bones = BuildMesh(mesh, orig.mesh, orig.bones ?? new Transform[0], hips, smr.transform, probes);
			mesh.name = $"{orig.mesh.name} (ShaderMotion shapes)";
			EditorUtility.SetDirty(mesh);

			// materials: one per original submesh, then the recorder. Extra materials (multi-pass tricks)
			// would land on the probe submesh, whose triangles are degenerate, so they only lose that pass.
			var mats = orig.materials ?? new Material[0];
			var sub = orig.mesh.subMeshCount;
			if(mats.Length > sub)
				Debug.LogWarning($"[ShaderMotion] {smr.name} has more materials than submeshes; the extra"
					+ " material passes are not drawn while recording.", smr);
			var bounds = smr.localBounds;
			Undo.RecordObject(smr, "Record blendshapes");
			smr.sharedMesh = mesh;
			smr.bones = bones;
			smr.sharedMaterials = Enumerable.Range(0, sub).Select(i => i < mats.Length ? mats[i] : mats.LastOrDefault())
				.Append(material).Concat(mats.Skip(sub)).ToArray();
			smr.localBounds = bounds;
			EditorUtility.SetDirty(smr);
			recorded += probes.Count;
		}
		settings.originals = originals.ToArray();
		EditorUtility.SetDirty(settings);
		Debug.Log($"[ShaderMotion] Recording {recorded} blendshapes.", settings);
	}

	public static void Restore(BlendShapeSettings settings) {
		foreach(var o in settings.originals ?? new BlendShapeSettings.Original[0]) {
			if(!o.renderer || !o.mesh)
				continue;
			Undo.RecordObject(o.renderer, "Restore original meshes");
			var bounds = o.renderer.localBounds;
			o.renderer.sharedMesh = o.mesh;
			o.renderer.bones = o.bones;
			o.renderer.sharedMaterials = o.materials;
			o.renderer.localBounds = bounds;
			EditorUtility.SetDirty(o.renderer);
		}
		Undo.RecordObject(settings, "Restore original meshes");
		settings.originals = new BlendShapeSettings.Original[0];
		EditorUtility.SetDirty(settings);
	}

	// Copies src into mesh (every vertex attribute, skin weights, submeshes and blendshapes) and appends
	// one probe vertex pair per (shape, slot). Returns the renderer's bone list.
	public static Transform[] BuildMesh(Mesh mesh, Mesh src, Transform[] srcBones, Transform hips,
			Transform meshRoot, List<(int shape, int slot)> probes) {
		int n = src.vertexCount, m = n + 2*probes.Count;
		var bones = new List<Transform>(srcBones);
		var bindposes = new List<Matrix4x4>(src.bindposes);
		var skinned = bindposes.Count > 0;
		int hipsIndex = -1;
		if(skinned && hips) {
			hipsIndex = bones.IndexOf(hips);
			if(hipsIndex < 0 || hipsIndex >= bindposes.Count) {
				hipsIndex = bindposes.Count;
				bones = bones.Take(hipsIndex).Concat(Enumerable.Repeat<Transform>(null, hipsIndex - bones.Count)).ToList();
				bones.Add(hips);
				bindposes.Add(hips.worldToLocalMatrix * meshRoot.localToWorldMatrix);
			}
		}
		// probe frame: identity rotation at the hips' bind position (any frame works: only relative offsets count)
		var origin = hipsIndex >= 0 ? (Vector3)bindposes[hipsIndex].inverse.GetColumn(3) : src.bounds.center;

		mesh.Clear();
		mesh.ClearBlendShapes();
		mesh.indexFormat = m > 65535 ? IndexFormat.UInt32 : src.indexFormat;

		var vertices = new List<Vector3>(m);
		src.GetVertices(vertices);
		for(int j=0; j<probes.Count; j++)
			vertices.AddRange(new[]{origin, origin});
		mesh.SetVertices(vertices);

		var normals = new List<Vector3>(m);
		src.GetNormals(normals);
		normals.AddRange(Enumerable.Repeat(Vector3.zero, n - normals.Count));
		normals.AddRange(Enumerable.Repeat(new Vector3(0, ProbeSize, 0), 2*probes.Count));
		mesh.SetNormals(normals);

		var tangents = new List<Vector4>(m);
		src.GetTangents(tangents);
		tangents.AddRange(Enumerable.Repeat(new Vector4(0, 0, 0, 1), n - tangents.Count));
		tangents.AddRange(Enumerable.Repeat(new Vector4(0, 0, ProbeSize, 0), 2*probes.Count));
		mesh.SetTangents(tangents);

		for(int ch=0; ch<8; ch++) {
			var attr = VertexAttribute.TexCoord0 + ch;
			if(ch > 0 && !src.HasVertexAttribute(attr))
				continue;
			var dim = src.HasVertexAttribute(attr) ? src.GetVertexAttributeDimension(attr) : 2;
			var uvs = new List<Vector4>(m);
			src.GetUVs(ch, uvs);
			uvs.AddRange(Enumerable.Repeat(Vector4.zero, n - uvs.Count));
			foreach(var (_, slot) in probes)
				uvs.AddRange(ch == 0 ? new[]{new Vector4(slot, 0), new Vector4(7/*axis: pos.y*/, 1/*sign*/)}
					: new[]{Vector4.zero, Vector4.zero});
			if(dim <= 2)
				mesh.SetUVs(ch, uvs.Select(v => (Vector2)v).ToList());
			else if(dim == 3)
				mesh.SetUVs(ch, uvs.Select(v => (Vector3)v).ToList());
			else
				mesh.SetUVs(ch, uvs);
		}
		if(src.HasVertexAttribute(VertexAttribute.Color)) {
			var colors = new List<Color>(m);
			src.GetColors(colors);
			colors.AddRange(Enumerable.Repeat(Color.white, 2*probes.Count));
			mesh.SetColors(colors);
		}

		if(skinned) {
			var perVertex = src.GetBonesPerVertex();
			var weights = src.GetAllBoneWeights();
			using(var newPerVertex = new NativeArray<byte>(m, Allocator.Temp))
			using(var newWeights = new NativeArray<BoneWeight1>(weights.Length + (hipsIndex >= 0 ? 2*probes.Count : 0),
					Allocator.Temp)) {
				var pv = newPerVertex; var nw = newWeights;
				for(int i=0; i<perVertex.Length; i++)
					pv[i] = perVertex[i];
				for(int i=0; i<weights.Length; i++)
					nw[i] = weights[i];
				if(hipsIndex >= 0)
					for(int i=0; i<2*probes.Count; i++) {
						pv[n+i] = 1;
						nw[weights.Length+i] = new BoneWeight1{boneIndex = hipsIndex, weight = 1};
					}
				mesh.bindposes = bindposes.ToArray();
				mesh.SetBoneWeights(pv, nw);
			}
		}

		mesh.subMeshCount = src.subMeshCount + 1;
		for(int i=0; i<src.subMeshCount; i++)
			mesh.SetIndices(src.GetIndices(i, false), src.GetTopology(i), i, false, (int)src.GetBaseVertex(i));
		// same degenerate-triangle pairs as the Recorder mesh: (a, b, a) per probe
		mesh.SetIndices(Enumerable.Range(0, probes.Count*3).Select(i => i/3*2+i%3%2).ToArray(),
			MeshTopology.Triangles, src.subMeshCount, false, n);
		var bounds = src.bounds;
		bounds.Encapsulate(origin);
		mesh.bounds = bounds;

		// blendshapes: originals unchanged (same names and order), plus the probe offset on recorded shapes
		var dv = new Vector3[m]; var dn = new Vector3[m]; var dt = new Vector3[m];
		var sv = new Vector3[n]; var sn = new Vector3[n]; var st = new Vector3[n];
		for(int shape=0; shape<src.blendShapeCount; shape++)
			for(int f=0; f<src.GetBlendShapeFrameCount(shape); f++) {
				src.GetBlendShapeFrameVertices(shape, f, sv, sn, st);
				System.Array.Clear(dv, n, m-n);
				System.Array.Copy(sv, dv, n); System.Array.Copy(sn, dn, n); System.Array.Copy(st, dt, n);
				var weight = src.GetBlendShapeFrameWeight(shape, f);
				for(int j=0; j<probes.Count; j++)
					if(probes[j].shape == shape)
						dv[n+2*j+1] = new Vector3(0, ProbeSize * weight/100, 0);
				mesh.AddBlendShapeFrame(src.GetBlendShapeName(shape), weight, dv, dn, dt);
			}
		return bones.ToArray();
	}
}
}
#endif
