using UnityEngine;

[ExecuteAlways]
public sealed class CaptureActivationProbe : MonoBehaviour
{
    public static int Activations;
    private void OnEnable() { ++Activations; }
}
