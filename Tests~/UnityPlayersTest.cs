// End-to-end test for several players in one video. Builds fake avatars, sets them up with the same functions as
// the SetupAvatar window, switches Record and P1-P4 through their FX controllers, and renders them with the
// RecordOther camera. Copy it into an Editor folder and FakeDescriptor.cs into Assets of a throwaway project, then run
//   Unity.exe -batchmode -projectPath <project> -executeMethod PlayersTest.Run -logFile log.txt     (needs a GPU)
//   python Tests~/check_players.py <project>/PlayersTest
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEditor;
using UnityEditor.Animations;
using ShaderMotion;
using ShaderMotion.Addon;

public class PlayersTest {
	const string Out = "PlayersTest";
	static int fails;
	static void Check(bool ok, string msg) {
		if(ok) Debug.Log("[PlayersTest] ok   " + msg);
		else { fails++; Debug.LogError("[PlayersTest] FAIL " + msg); }
	}
	public static void Run() {
		try { Body(); }
		catch(System.Exception e) { fails++; Debug.LogError("[PlayersTest] EXCEPTION " + e); }
		Debug.Log($"[PlayersTest] DONE fails={fails}");
		EditorApplication.Exit(fails == 0 ? 0 : 1);
	}

	[System.Serializable] class Truth {
		public string manifest; public int player; public string[] paths; public float[] rotations; public float[] weights;
	}
	[System.Serializable] class Scene { public string image; public Truth[] truths; }
	[System.Serializable] class Scenes { public Scene[] scenes; }

	static readonly (string name, string parent, Vector3 pos)[] Human = {
		("Hips", null, new Vector3(0,1,0)), ("Spine", "Hips", new Vector3(0,1.2f,0)), ("Head", "Spine", new Vector3(0,1.6f,0)),
		("LeftUpperLeg", "Hips", new Vector3(-.1f,.95f,0)), ("LeftLowerLeg", "LeftUpperLeg", new Vector3(-.1f,.5f,0)), ("LeftFoot", "LeftLowerLeg", new Vector3(-.1f,.08f,0)),
		("RightUpperLeg", "Hips", new Vector3(.1f,.95f,0)), ("RightLowerLeg", "RightUpperLeg", new Vector3(.1f,.5f,0)), ("RightFoot", "RightLowerLeg", new Vector3(.1f,.08f,0)),
		("LeftUpperArm", "Spine", new Vector3(-.2f,1.45f,0)), ("LeftLowerArm", "LeftUpperArm", new Vector3(-.45f,1.45f,0)), ("LeftHand", "LeftLowerArm", new Vector3(-.7f,1.45f,0)),
		("RightUpperArm", "Spine", new Vector3(.2f,1.45f,0)), ("RightLowerArm", "RightUpperArm", new Vector3(.45f,1.45f,0)), ("RightHand", "RightLowerArm", new Vector3(.7f,1.45f,0)),
	};

	static Animator MakeAvatar(string name, int boneCount, int shapeCount, bool ownFX) {
		var root = new GameObject(name);
		var t = new Dictionary<string, Transform>();
		foreach(var (n, p, pos) in Human) {
			t[n] = new GameObject(n).transform;
			t[n].SetParent(p == null ? root.transform : t[p], false);
			t[n].position = pos;
		}
		var desc = new HumanDescription{
			human = Human.Select(h => new HumanBone{boneName=h.name, humanName=h.name, limit=new HumanLimit{useDefaultValues=true}}).ToArray(),
			skeleton = new[]{root.transform}.Concat(Human.Select(h => t[h.name])).Select(x => new SkeletonBone{
				name=x.name, position=x.localPosition, rotation=x.localRotation, scale=x.localScale}).ToArray(),
			upperArmTwist=.5f, lowerArmTwist=.5f, upperLegTwist=.5f, lowerLegTwist=.5f, armStretch=.05f, legStretch=.05f};
		var avatar = AvatarBuilder.BuildHumanAvatar(root, desc);
		Check(avatar.isValid && avatar.isHuman, $"{name}: humanoid avatar");
		AssetDatabase.CreateAsset(avatar, $"Assets/Fake/{name}.asset");
		var animator = root.AddComponent<Animator>();
		animator.avatar = avatar;

		// "physbones": chains of 5 hanging off the hips
		var bones = new List<Transform>();
		for(int i=0; i<boneCount; i++) {
			var b = new GameObject($"Tail{i}").transform;
			b.SetParent(i%5 == 0 ? t["Hips"] : bones[i-1], false);
			b.localPosition = new Vector3(0.01f*(i%7), -0.05f, -0.05f);
			b.localRotation = Quaternion.Euler(10*(i%4), 7*(i%3), 0);
			bones.Add(b);
		}
		root.AddComponent<GenericBoneSettings>().bones = bones.ToArray();

		// a face with blendshapes
		var mesh = new Mesh{vertices = new[]{new Vector3(-.1f,1.6f,0), new Vector3(.1f,1.6f,0), new Vector3(0,1.8f,0)},
			normals = Enumerable.Repeat(Vector3.forward, 3).ToArray(), triangles = new[]{0,1,2},
			boneWeights = Enumerable.Repeat(new BoneWeight{weight0=1}, 3).ToArray(),
			bindposes = new[]{t["Head"].worldToLocalMatrix}};
		for(int i=0; i<shapeCount; i++)
			mesh.AddBlendShapeFrame($"Shape{i}", 100, new[]{Vector3.up*.01f, Vector3.zero, Vector3.zero}, null, null);
		AssetDatabase.CreateAsset(mesh, $"Assets/Fake/{name}Face.mesh");
		var smr = new GameObject("Body").AddComponent<SkinnedMeshRenderer>();
		smr.transform.SetParent(root.transform, false);
		smr.sharedMesh = mesh; smr.bones = new[]{t["Head"]}; smr.rootBone = t["Head"];
		smr.sharedMaterial = AssetDatabase.GetBuiltinExtraResource<Material>("Default-Diffuse.mat");
		root.AddComponent<BlendShapeSettings>().shapes = Enumerable.Range(0, shapeCount)
			.Select(i => new BlendShapeSettings.Shape{renderer=smr, name=$"Shape{i}"}).ToArray();

		var d = root.AddComponent<FakeDescriptor>();
		if(ownFX) {
			var fx = AnimatorController.CreateAnimatorControllerAtPath($"Assets/Fake/{name}OwnFX.controller");
			fx.AddParameter("Mine", AnimatorControllerParameterType.Bool);
			d.baseAnimationLayers[0].animatorController = fx;
			d.baseAnimationLayers[0].isDefault = false;
		}
		// the SetupAvatar buttons, in the order the guide gives, then once more like after adding something
		for(int i=0; i<2; i++) {
			VRCASetup.CreateRecorder(animator);
			VRCASetup.SetupPrefab(animator);
			VRCASetup.SetupDescriptor(animator);
			if(ownFX && i == 0) { // damage it like an avatar seen in the wild: a layer lost its contents. Setup must repair it
				var broken = (AnimatorController)d.baseAnimationLayers[0].animatorController;
				var layers = broken.layers;
				var lost = layers.First(l => l.name == "SMVRCA_Layer");
				Object.DestroyImmediate(lost.stateMachine, true);
				lost.stateMachine = null;
				// and a synced layer of the avatar's own, which never has a state machine
				broken.layers = layers.Append(new AnimatorControllerLayer{name="MySynced", syncedLayerIndex=0}).ToArray();
			}
		}
		var controller = (AnimatorController)d.baseAnimationLayers[0].animatorController;
		Check(controller != Resources.Load<AnimatorController>("SMVRCAFX"), $"{name}: has its own FX controller ({controller.name})");
		Check(controller.layers.Count(l => l.name == "SMVRCA_Layer") == 1, $"{name}: setup twice doesn't duplicate layers");
		Check(!ownFX || controller.parameters.Any(p => p.name == "Mine") && controller.layers.Any(l => l.name == "MySynced"
			&& l.syncedLayerIndex == 0), $"{name}: own FX kept");
		Check(controller.layers.First(l => l.name == "SMVRCA_Layer").stateMachine?.states.Length == 4, $"{name}: P1-P4 layer is complete");
		animator.runtimeAnimatorController = controller;
		foreach(var x in root.GetComponentsInChildren<Transform>(true))
			x.gameObject.layer = 9; // like other people's avatars in VRChat
		foreach(var x in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
			x.forceMatrixRecalculationPerRender = true; // several pictures in one editor frame, each with a new pose
		return animator;
	}

	static Truth Pose(Animator animator, int player, bool record, System.Random rnd) {
		animator.Rebind();
		animator.SetInteger("SMVRCA_Layer", player);
		animator.SetBool("SMVRCA_Recorder", record);
		for(int i=0; i<10; i++)
			animator.Update(0.1f);
		var recorder = animator.transform.Find("Recorder").GetComponent<SkinnedMeshRenderer>();
		Check(recorder.enabled == record, $"{animator.name}: Record {(record ? "on" : "off")}");
		float R(float x) => (float)(rnd.NextDouble()*2-1) * x;
		var settings = animator.GetComponent<GenericBoneSettings>();
		foreach(var b in settings.bones)
			b.localRotation *= Quaternion.Euler(R(50), R(50), R(50));
		var smr = animator.transform.Find("Body").GetComponent<SkinnedMeshRenderer>();
		var weights = new List<float>();
		for(int i=0; i<smr.sharedMesh.blendShapeCount; i++) {
			weights.Add((float)rnd.NextDouble()*100);
			smr.SetBlendShapeWeight(i, weights[i]);
		}
		var manifest = MotionManifest.DefaultPath(animator);
		return new Truth{player=player, manifest=System.IO.Path.GetFullPath(manifest), weights=weights.ToArray(),
			paths=settings.bones.Select(b => AnimationUtility.CalculateTransformPath(b, animator.transform)).ToArray(),
			rotations=settings.bones.SelectMany(b => new[]{b.localRotation.x, b.localRotation.y, b.localRotation.z, b.localRotation.w}).ToArray()};
	}

	static void Body() {
		PlayerSettings.colorSpace = ColorSpace.Linear;
		System.IO.Directory.CreateDirectory(Out);
		AssetDatabase.CreateFolder("Assets", "Fake");
		foreach(var guid in AssetDatabase.FindAssets("t:Shader", new[]{"Assets/ShaderMotion"})) {
			var shader = AssetDatabase.LoadAssetAtPath<Shader>(AssetDatabase.GUIDToAssetPath(guid));
			var errors = ShaderUtil.GetShaderMessages(shader).Where(m => m.severity == UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error).ToArray();
			if(shader.name == "Motion/MeshPlayerGlobal")
				continue; // upstream's UsePass line reports an error, unrelated to this test
			Check(errors.Length == 0, $"shader {shader.name} {string.Join("; ", errors.Select(e => e.message))}");
		}
		var big = Enumerable.Range(0, 3).Select(i => MakeAvatar($"Big{i}", 110, 109, i == 1)).ToArray(); // 13 columns
		var small = Enumerable.Range(0, 2).Select(i => MakeAvatar($"Small{i}", 30, 80, false)).ToArray(); // 7 columns
		var bystander = MakeAvatar("Bystander", 20, 60, false); // wears a recorder but doesn't record
		var all = big.Concat(small).Append(bystander).ToArray();
		for(int i=0; i<all.Length; i++)
			all[i].transform.position = new Vector3(i-2.5f, 0, (i%3)-1);

		var cam = new GameObject("Cam").AddComponent<Camera>();
		cam.CopyFrom(Resources.Load<GameObject>("SMVRCA").GetComponentsInChildren<Camera>(true).First(c => c.name == "CameraOther"));
		cam.transform.position = new Vector3(0, 1.5f, 8);
		var rnd = new System.Random(1);
		var scenes = new List<Scene>();
		void Shoot(string name, params (Animator a, int player)[] who) {
			var truths = new List<Truth>();
			foreach(var a in all) {
				var w = who.Where(x => x.a == a).ToArray();
				var truth = Pose(a, w.Length > 0 ? w[0].player : 0, w.Length > 0, rnd);
				if(w.Length > 0)
					truths.Add(truth);
			}
			var rt = new RenderTexture(1920, 1080, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
			RenderTexture.active = rt;
			GL.Clear(true, true, new Color(.2f, .5f, .3f));
			cam.targetTexture = rt;
			cam.Render();
			RenderTexture.active = rt;
			var tex = new Texture2D(1920, 1080, TextureFormat.RGB24, false);
			tex.ReadPixels(new Rect(0, 0, 1920, 1080), 0, 0);
			var path = System.IO.Path.GetFullPath($"{Out}/{name}.png");
			System.IO.File.WriteAllBytes(path, tex.EncodeToPNG());
			scenes.Add(new Scene{image=path, truths=truths.ToArray()});
		}
		Shoot("solo", (big[0], 0));
		Shoot("three_big", (big[0], 0), (big[1], 1), (big[2], 2));
		Shoot("four", (big[0], 0), (big[1], 1), (small[0], 2), (small[1], 3));
		Shoot("swapped", (big[1], 0), (small[1], 1), (big[0], 2));
		System.IO.File.WriteAllText($"{Out}/truth.json", JsonUtility.ToJson(new Scenes{scenes=scenes.ToArray()}));
	}
}
