using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderMotion {
public class MotionPlayer : MonoBehaviour  {
	[SerializeField]
	public RenderTexture motionBuffer;
	public Animator animator;
	public SkinnedMeshRenderer shapeRenderer;
	public int layer;
	public float humanScale = -1;

	[Header("Advanced settings")]
	public bool applyHumanPose;
	[Tooltip("Disable this avatar's PhysBones while playing, when GenericBoneSettings supplies recorded physbone motion")]
	public bool disablePhysBones = true;
	public Vector2Int resolution = new Vector2Int(80,45);
	public Vector3Int tileSize = new Vector3Int(2,1,3);
	public int tileRadix = 3;
	
	[System.NonSerialized]
	private GPUReader gpuReader = new GPUReader();
	[System.NonSerialized]
	private Skeleton skeleton;
	[System.NonSerialized]
	private MotionDecoder decoder;
	[System.NonSerialized]
	private List<Behaviour> disabledPhysBones = new List<Behaviour>();

	void OnEnable() {
		if(!animator)
			animator = GetComponent<Animator>();
		if(!shapeRenderer)
			shapeRenderer = (animator?.GetComponentsInChildren<SkinnedMeshRenderer>() ?? new SkinnedMeshRenderer[0])
				.Where(smr => (smr.sharedMesh?.blendShapeCount??0) > 0).FirstOrDefault();

		var genericBones = GenericBoneSettings.GetBones(animator);
		skeleton = new Skeleton(animator, genericBones);
		var morph = new Morph(animator);
		var layout = new MotionLayout(skeleton, morph);
		decoder = new MotionDecoder(skeleton, morph, layout, resolution.x, resolution.y,
			tileWidth:tileSize.x, tileHeight:tileSize.y, tileDepth:tileSize.z, tileRadix:tileRadix);

		// recorded physbone motion replaces the simulation, so don't let local physbones fight it
		if(genericBones != null && disablePhysBones)
			foreach(var pb in GenericBoneSettings.GetPhysBones(animator))
				if(pb.enabled) {
					pb.enabled = false;
					disabledPhysBones.Add(pb);
				}
	}
	void OnDisable() {
		foreach(var pb in disabledPhysBones)
			if(pb)
				pb.enabled = true;
		disabledPhysBones.Clear();
		skeleton = null;
		decoder = null;
	}
	void Update() {
		var request = gpuReader.Request(motionBuffer);
		if(request != null && !request.Value.hasError) {
			decoder.Update(request.Value, layer);
			if(applyHumanPose)
				ApplyHumanPose();
			else
				ApplyTransform();
			ApplyBlendShape();
		}
	}

	const float shapeWeightEps = 0.1f;
	private HumanPoseHandler poseHandler;
	private HumanPose humanPose;
	private Vector3[] swingTwists;
	void ApplyScale() {
		if(humanScale != 0)
			skeleton.root.localScale = (humanScale > 0 ? humanScale : decoder.motions[0].s)
				/ skeleton.humanScale * Vector3.one;
	}
	void ApplyHumanPose() {
		if(poseHandler == null) {
			poseHandler = new HumanPoseHandler(skeleton.root.GetComponent<Animator>().avatar, skeleton.root);
			poseHandler.GetHumanPose(ref humanPose);
		}
		ApplyScale();
		var motions = decoder.motions;
		System.Array.Resize(ref swingTwists, HumanTrait.BoneCount);
		for(int i=0; i<HumanTrait.BoneCount; i++)
			swingTwists[i] = motions[i].t;
		HumanPoser.SetBoneSwingTwists(ref humanPose, swingTwists);
		HumanPoser.SetHipsPositionRotation(ref humanPose, motions[0].t, motions[0].q, motions[0].s);
		poseHandler.SetHumanPose(ref humanPose);
		ApplyBoneRotations(HumanTrait.BoneCount); // generic bones aren't part of the human pose
	}
	void ApplyTransform() {
		ApplyScale();
		skeleton.bones[0].position = skeleton.root.TransformPoint(
			decoder.motions[0].t / (decoder.motions[0].s/skeleton.humanScale));
		ApplyBoneRotations(0);
	}
	void ApplyBoneRotations(int start) {
		for(int i=start; i<skeleton.bones.Length; i++)
			if(skeleton.bones[i] && (i < HumanTrait.BoneCount || decoder.layout.bones[i] != null)) {
				var axes = skeleton.axes[i];
				if(!skeleton.dummy[i])
					skeleton.bones[i].localRotation = axes.preQ * decoder.motions[i].q * Quaternion.Inverse(axes.postQ);
				else // TODO: this assumes non-dummy precedes dummy bone and breaks for missing Neck
					skeleton.bones[i].localRotation *= axes.postQ * decoder.motions[i].q * Quaternion.Inverse(axes.postQ);
			}
	}
	void ApplyBlendShape() {
		if(shapeRenderer) {
			var mesh = shapeRenderer.sharedMesh;
			foreach(var kv in decoder.shapes) {
				var idx = mesh.GetBlendShapeIndex(kv.Key);
				if(idx >= 0)
					shapeRenderer.SetBlendShapeWeight(idx,
						Mathf.Round(Mathf.Clamp01(kv.Value)*100/shapeWeightEps)*shapeWeightEps);
			}
		}
	}
}
}