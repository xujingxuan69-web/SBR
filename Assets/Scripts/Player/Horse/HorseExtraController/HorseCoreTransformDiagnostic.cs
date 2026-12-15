using UnityEngine;

[DefaultExecutionOrder(32000)]
public sealed class HorseCoreTransformDiagnostic : MonoBehaviour
{
    [SerializeField] private Transform core;
    [SerializeField, Min(0.1f)] private float logInterval = 0.5f;

    private Snapshot fixedSnapshot;
    private Snapshot updateSnapshot;
    private Snapshot previousUpdateSnapshot;
    private bool hasUpdateSnapshot;
    private bool hasPreviousUpdateSnapshot;
    private float nextLogTime;

    private struct Snapshot
    {
        public Vector3 worldPosition;
        public Quaternion worldRotation;
        public Vector3 localPosition;
        public Quaternion localRotation;
    }

    private void FixedUpdate()
    {
        fixedSnapshot = Capture();
    }

    private void Update()
    {
        if (hasUpdateSnapshot)
        {
            previousUpdateSnapshot = updateSnapshot;
            hasPreviousUpdateSnapshot = true;
        }

        updateSnapshot = Capture();
        hasUpdateSnapshot = true;
    }

    private void LateUpdate()
    {
        if (!core || Time.unscaledTime < nextLogTime)
            return;

        nextLogTime = Time.unscaledTime + logInterval;
        Snapshot lateSnapshot = Capture();
        Debug.Log(
            $"[HorseCoreTransform:{name}] frame={Time.frameCount}, " +
            $"fixedToUpdate(posΔ={Vector3.Distance(fixedSnapshot.worldPosition, updateSnapshot.worldPosition):F4}, " +
            $"rotΔ={Quaternion.Angle(fixedSnapshot.worldRotation, updateSnapshot.worldRotation):F2}), " +
            $"frameToFrame(posΔ={(hasPreviousUpdateSnapshot ? Vector3.Distance(previousUpdateSnapshot.worldPosition, updateSnapshot.worldPosition) : 0f):F4}, " +
            $"rotΔ={(hasPreviousUpdateSnapshot ? Quaternion.Angle(previousUpdateSnapshot.worldRotation, updateSnapshot.worldRotation) : 0f):F2}), " +
            $"updateToLate(posΔ={Vector3.Distance(updateSnapshot.worldPosition, lateSnapshot.worldPosition):F4}, " +
            $"rotΔ={Quaternion.Angle(updateSnapshot.worldRotation, lateSnapshot.worldRotation):F2}), " +
            $"worldPos fixed/update/late={fixedSnapshot.worldPosition:F3}/{updateSnapshot.worldPosition:F3}/{lateSnapshot.worldPosition:F3}, " +
            $"localPos fixed/update/late={fixedSnapshot.localPosition:F3}/{updateSnapshot.localPosition:F3}/{lateSnapshot.localPosition:F3}, " +
            $"worldRot fixed/update/late={fixedSnapshot.worldRotation.eulerAngles:F1}/{updateSnapshot.worldRotation.eulerAngles:F1}/{lateSnapshot.worldRotation.eulerAngles:F1}, " +
            $"localRot fixed/update/late={fixedSnapshot.localRotation.eulerAngles:F1}/{updateSnapshot.localRotation.eulerAngles:F1}/{lateSnapshot.localRotation.eulerAngles:F1}", this);
    }

    private Snapshot Capture()
    {
        if (!core)
            return default;

        return new Snapshot
        {
            worldPosition = core.position,
            worldRotation = core.rotation,
            localPosition = core.localPosition,
            localRotation = core.localRotation
        };
    }
}
