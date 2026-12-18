using Unity.Collections;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Animations.Rigging;

[System.Serializable]
public struct HorsePelvisConstraintData : IAnimationJobData
{
    [SerializeField] private Transform pelvis;

    public Transform Pelvis => pelvis;
    internal Transform Body => pelvis ? pelvis.Find("Bone_Body") : null;
    bool IAnimationJobData.IsValid() => pelvis;
    void IAnimationJobData.SetDefaultValues() => pelvis = null;
}

public struct HorsePelvisConstraintJob : IWeightedAnimationJob
{
    public NativeArray<Pose> undoPelvis;
    public TransformStreamHandle pelvis, body, neck, upperNeck, head;
    public NativeArray<Vector3> positionOffset;
    public NativeArray<Quaternion> rotationOffset;
    public NativeArray<Vector3> lastAppliedPositionOffset;
    public NativeArray<float> lastAppliedWeight;
    public FloatProperty jobWeight { get; set; }

    public void ProcessRootMotion(AnimationStream stream) { }

    public void ProcessAnimation(AnimationStream stream)
    {
        float weight = jobWeight.Get(stream);
        undoPelvis[0] = undoPelvis[1] = Pose.identity;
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
        Quaternion tilt = Quaternion.SlerpUnclamped(Quaternion.identity, rotationOffset[0], weight);
        Quaternion inverse = Quaternion.Inverse(tilt);
        // Map compensated descendants back to this evaluation's animated world pose.
        undoPelvis[0] = new Pose(position - inverse * (position + appliedOffset), inverse);
        pelvis.SetPosition(stream, position + appliedOffset);
        pelvis.SetRotation(stream, tilt * rotation);
        undoPelvis[1] = undoPelvis[0];
        if ((rotationOffset[1] == Quaternion.identity && rotationOffset[4] == Quaternion.identity) || !body.IsValid(stream)) return;

        // Front legs inherit the additional chest pivot. Undo chest first, then Core.
        Vector3 pivot = body.GetPosition(stream);
        Quaternion flex = Quaternion.SlerpUnclamped(Quaternion.identity, rotationOffset[1], weight);
        body.SetRotation(stream, flex * body.GetRotation(stream));
        Quaternion frontInverse = inverse * Quaternion.Inverse(flex);
        undoPelvis[1] = new Pose(undoPelvis[0].position + inverse * pivot - frontInverse * pivot, frontInverse);

        // Preserve the yaw already evaluated by HeadTracking.
        if (!neck.IsValid(stream) || !upperNeck.IsValid(stream)) return;
        neck.SetRotation(stream, Quaternion.SlerpUnclamped(Quaternion.identity, rotationOffset[2], weight)
            * neck.GetRotation(stream));
        upperNeck.SetRotation(stream, Quaternion.SlerpUnclamped(Quaternion.identity, rotationOffset[3], weight)
            * upperNeck.GetRotation(stream));
        if (head.IsValid(stream) && rotationOffset[4] != Quaternion.identity)
            head.SetRotation(stream, Quaternion.SlerpUnclamped(Quaternion.identity, rotationOffset[4], weight)
                * head.GetRotation(stream));
    }
}

public class HorsePelvisConstraintJobBinder : AnimationJobBinder<HorsePelvisConstraintJob, HorsePelvisConstraintData>
{
    public override HorsePelvisConstraintJob Create(Animator animator, ref HorsePelvisConstraintData data, Component component)
    {
        var constraint = (HorsePelvisConstraint)component;
        constraint.Initialize();
        Transform body = data.Body;
        Transform neck = body ? body.Find("Bone_Neck") : null;
        Transform upperNeck = neck ? neck.Find("Bone_Neck1") : null;
        Transform head = upperNeck ? upperNeck.Find("Bone_Head") : null;
        return new HorsePelvisConstraintJob
        {
            pelvis = animator.BindStreamTransform(data.Pelvis),
            body = body ? animator.BindStreamTransform(body) : default,
            neck = neck ? animator.BindStreamTransform(neck) : default,
            upperNeck = upperNeck ? animator.BindStreamTransform(upperNeck) : default,
            head = head ? animator.BindStreamTransform(head) : default,
            undoPelvis = constraint.UndoPelvis,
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
    internal NativeArray<Pose> UndoPelvis { get; private set; }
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
        if (!UndoPelvis.IsCreated)
        {
            var poses = new NativeArray<Pose>(2, Allocator.Persistent);
            poses[0] = poses[1] = Pose.identity;
            UndoPelvis = poses;
        }
        if (!positionOffset.IsCreated)
            positionOffset = new NativeArray<Vector3>(1, Allocator.Persistent);
        if (!rotationOffset.IsCreated)
        {
            rotationOffset = new NativeArray<Quaternion>(5, Allocator.Persistent);
            for (int i = 0; i < rotationOffset.Length; i++) rotationOffset[i] = Quaternion.identity;
        }
        if (!lastAppliedPositionOffset.IsCreated)
            lastAppliedPositionOffset = new NativeArray<Vector3>(1, Allocator.Persistent);
        if (!lastAppliedWeight.IsCreated)
            lastAppliedWeight = new NativeArray<float>(1, Allocator.Persistent);
    }

    public void SetCompensation(Vector3 worldPositionOffset, Quaternion worldRotationOffset, Vector3 right, float posture, Vector3 up, float lookYaw)
    {
        Initialize();
        positionOffset[0] = worldPositionOffset;
        rotationOffset[0] = worldRotationOffset;
        rotationOffset[1] = Quaternion.AngleAxis(-6f * posture, right);
        // Distribute the glance across both neck joints and the head after HeadTracking.
        rotationOffset[2] = Quaternion.AngleAxis(0.4f * lookYaw, up) * Quaternion.AngleAxis(-7f * posture, right);
        rotationOffset[3] = Quaternion.AngleAxis(0.35f * lookYaw, up) * Quaternion.AngleAxis(10f * posture, right);
        rotationOffset[4] = Quaternion.AngleAxis(0.25f * lookYaw, up);
    }

    private void OnDestroy()
    {
        if (UndoPelvis.IsCreated) UndoPelvis.Dispose();
        if (positionOffset.IsCreated) positionOffset.Dispose();
        if (rotationOffset.IsCreated) rotationOffset.Dispose();
        if (lastAppliedPositionOffset.IsCreated) lastAppliedPositionOffset.Dispose();
        if (lastAppliedWeight.IsCreated) lastAppliedWeight.Dispose();
    }
}
