// Stand-in for VRCAvatarDescriptor used by UnityPlayersTest (copy it next to the Editor folder, not into it).
using UnityEngine;
public class FakeDescriptor : MonoBehaviour {
	[System.Serializable] public class Layer { public int type = 5; public bool isDefault = true; public RuntimeAnimatorController animatorController; }
	public bool customizeAnimationLayers, customExpressions;
	public Layer[] baseAnimationLayers = {new Layer()};
	public ScriptableObject expressionsMenu, expressionParameters;
}
