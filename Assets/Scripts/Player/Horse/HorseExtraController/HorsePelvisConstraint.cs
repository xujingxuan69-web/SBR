using Unity.Collections;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Animations.Rigging;

[System.Serializable]
public struct HorsePelvisConstraintData : IAnimationJobData
{
    [SerializeField] private Transform pelvis;

    public Transform Pelvis => pelvis;
    bool IAnimationJobData.IsValid() => pelvis;
    void IAnimationJobData.SetDefaultValues() => pelvis = null;
}

public struct HorsePelvisConstraintJob : IWeightedAnimationJob
{
    public TransformStreamHandle pelvis;
    public NativeArray<Vector3> positionOffset;
    public NativeArray<Quaternion> rotationOffset;
    public NativeArray<Vector3> lastAppliedPositionOffset;
    public NativeArray<float> lastAppliedWeight;
    public FloatProperty jobWeight { get; set; }

    public void ProcessRootMotion(AnimationStream stream) { }

    public void ProcessAnimation(AnimationStream stream)
    {
        float weight = jobWeight.Get(stream);
        if (lastAppliedPositionOffset.IsCreated)
            lastAppliedPositionOffset[0] = Vector3.zero;
        if (lastAppliedWeight.IsCreated)
            lastAppliedWeight[0] = 0f;
        if (weight <= 0f || !pelvis.IsValid(stream) ||
            !positionOffset.IsCreated || !rotationOffset.IsCreated)
            return;

        Vector3 position = pelvis.GetPosition(stream);
        Quaternion rotation = pelvis.GetRotation(stream);
        Vector3 appliedOffset = positionOffset[0] * weight;
        if (lastAppliedPositionOffset.IsCreated)
            lastAppliedPositionOffset[0] = appliedOffset;
        if (lastAppliedWeight.IsCreated)
            lastAppliedWeight[0] = weight;
        pelvis.SetPosition(stream, position + appliedOffset);
        pelvis.SetRotation(stream, Quaternion.SlerpUnclamped(Quaternion.identity,
            rotationOffset[0], weight) * rotation);
    }
}

public class HorsePelvisConstraintJobBinder : AnimationJobBinder<HorsePelvisConstraintJob, HorsePelvisConstraintData>
{
    public override HorsePelvisConstraintJob Create(Animator animator, ref HorsePelvisConstraintData data, Component component)
    {
        var constraint = (HorsePelvisConstraint)component;
        constraint.Initialize();
        return new HorsePelvisConstraintJob
        {
            pelvis = animator.BindStreamTransform(data.Pelvis),
            positionOffset = constraint.PositionOffset,
            rotationOffset = constraint.RotationOffset,
            lastAppliedPositionOffset = constraint.LastAppliedPositionOffsetData,
            lastAppliedWeight = constraint.LastAppliedWeightData
        };
    }

    public override void Destroy(HorsePelvisConstraintJob job) { }
}

[AddComponentMenu("Animation Rigging/Horse Pelvis Constraint")]
public class HorsePelvisConstraint : RigConstraint<HorsePelvisConstraintJob, HorsePelvisConstraintData, HorsePelvisConstraintJobBinder>
{
    private NativeArray<Vector3> positionOffset;
    private NativeArray<Quaternion> rotationOffset;
    private NativeArray<Vector3> lastAppliedPositionOffset;
    private NativeArray<float> lastAppliedWeight;

    internal NativeArray<Vector3> PositionOffset => positionOffset;
    internal NativeArray<Quaternion> RotationOffset => rotationOffset;
    internal NativeArray<Vector3> LastAppliedPositionOffsetData => lastAppliedPositionOffset;
    internal NativeArray<float> LastAppliedWeightData => lastAppliedWeight;
    public Vector3 LastAppliedPositionOffset =>
        lastAppliedPositionOffset.IsCreated ? lastAppliedPositionOffset[0] : Vector3.zero;
    public float LastAppliedWeight => lastAppliedWeight.IsCreated ? lastAppliedWeight[0] : 0f;

    internal void Initialize()
    {
        if (!positionOffset.IsCreated)
            positionOffset = new NativeArray<Vector3>(1, Allocator.Persistent);
        if (!rotationOffset.IsCreated)
        {
            rotationOffset = new NativeArray<Quaternion>(1, Allocator.Persistent);
            rotationOffset[0] = Quaternion.identity;
        }
        if (!lastAppliedPositionOffset.IsCreated)
            lastAppliedPositionOffset = new NativeArray<Vector3>(1, Allocator.Persistent);
        if (!lastAppliedWeight.IsCreated)
            lastAppliedWeight = new NativeArray<float>(1, Allocator.Persistent);
    }

    public void SetCompensation(Vector3 worldPositionOffset, Quaternion worldRotationOffset)
    {
        Initialize();
        positionOffset[0] = worldPositionOffset;
        rotationOffset[0] = worldRotationOffset;
    }

    private void OnDestroy()
    {
        if (positionOffset.IsCreated) positionOffset.Dispose();
        if (rotationOffset.IsCreated) rotationOffset.Dispose();
        if (lastAppliedPositionOffset.IsCreated) lastAppliedPositionOffset.Dispose();
        if (lastAppliedWeight.IsCreated) lastAppliedWeight.Dispose();
    }
}
