using UnityEngine;

public class HorseHeadController : MonoBehaviour
{
    [SerializeField] private GameObject headTrackingTarget;
    [SerializeField] private Horse player;
    [SerializeField] private float turnMoveDistance;
    [SerializeField] private float maxMoveDistance;
    [SerializeField] private float turnSmoothSpeed = 5f;

    private const float RecoveryRate = 5f;
    private bool recovering;
    private float avoidanceSide;
    private float lookSide;
    private float lookDuration = 0.36f;
    private bool wasBacking;
    private float lookElapsed = 0.36f, startYaw, startTargetX;
    private readonly System.Random lookRandom = new System.Random();
    internal float BackingLookYaw { get; private set; }
    private HorseGroundFootIK diagnostics;
    private HorseBodyController body;
    private Transform head;
    private Collider obstacle;
    private float obstacleDot, obstacleDistance, previousX, previousPitch, nextLog, peakWrite;
    private Quaternion previousLocal, previousWorld;
    private int writes, switches;
    private bool sampled;

    private void OnEnable()
    {
        if (player == null) return;

        diagnostics = player.GetComponentInChildren<HorseGroundFootIK>(true);
        body = player.GetComponentInChildren<HorseBodyController>(true);
        var origin = player.ObstacleCheckOrigin;
        head = origin && origin.name == "Bone_Head_end" ? origin.parent : origin;
        sampled = false;
        obstacle = null;
        recovering = false;
        writes = switches = 0;
        peakWrite = 0f;

        player.onTurn += OnTurn;
    }

    private void OnDisable()
    {
        if (player) player.onTurn -= OnTurn;
        lookSide = BackingLookYaw = 0f;
        wasBacking = false;
        lookElapsed = lookDuration;
    }

    private void OnTurn(float turnDirection)
    {
        if (!headTrackingTarget || !player) return;

        // Begin looking as reverse input builds, before the foot planner leaves its dead zone.
        bool backing = player.horizontalSpeed < -0.01f && player.IsStableGrounded;
        float target = backing ? 0f : Mathf.Clamp(turnDirection * turnMoveDistance, -maxMoveDistance, maxMoveDistance);
        float current = headTrackingTarget.transform.localPosition.x;
        float rate = Mathf.Max(0f, turnSmoothSpeed);
        Vector3 center = player.GetObstacleDetectCenter();
        Collider nearest = player.IsObstacleInFront(out int count)
            ? GetNearestObstacle(player.GetObstacleHitBuffer(), count, center)
            : null;
        // Crossfade both controls from their current values, even after a quick reversal.
        if (backing != wasBacking)
        {
            wasBacking = backing;
            lookDuration = backing ? 0.36f : 0.75f;
            startYaw = BackingLookYaw;
            startTargetX = current;
            lookElapsed = 0f;
        }
        if (nearest || recovering) lookElapsed = lookDuration;
        bool blending = lookElapsed < lookDuration;
        lookElapsed = Mathf.Min(lookDuration, lookElapsed + Time.fixedDeltaTime);
        float blend = Mathf.SmoothStep(0f, 1f, lookElapsed / lookDuration);

        // During reverse the hindquarters travel opposite the signed yaw.
        if (!backing && !blending) lookSide = 0f;
        else if (backing && Mathf.Abs(turnDirection) > 0.1f)
            lookSide = player.horizontalSpeed < -0.1f ? -Mathf.Sign(turnDirection) : Mathf.Sign(turnDirection);
        else if (backing && lookSide == 0f) lookSide = lookRandom.Next(2) == 0 ? -1f : 1f;

        float look = 0f;
        if (backing && !nearest && !recovering)
            look = lookSide * (40f + 2f * Mathf.Sin(Time.fixedTime * 2f));
        float desiredYaw = blending ? Mathf.Lerp(startYaw, look, blend) : look;
        float yawRate = nearest ? 360f : blending ? 180f : 120f;
        BackingLookYaw = Mathf.MoveTowards(BackingLookYaw, desiredYaw, yawRate * Time.fixedDeltaTime);
        if (nearest)
        {
            recovering = false;
            Vector3 delta = nearest.ClosestPoint(center) - center;
            float distance = delta.magnitude;
            float dot = Vector3.Dot(delta.normalized, player.transform.right);
            // Keep the chosen side while head motion moves the probe across the same obstacle.
            if (nearest != obstacle)
                avoidanceSide = Mathf.Abs(dot) < 0.01f ? Mathf.Sign(current) : -Mathf.Sign(dot);
            ObserveObstacle(nearest, dot, distance);
            float proximity = 1f - Mathf.Clamp01(distance / Mathf.Max(player.obstacleCheckSphereRadius, 0.001f));
            target = Mathf.Lerp(target, avoidanceSide * maxMoveDistance, proximity);
            float excess = Mathf.InverseLerp(turnMoveDistance, maxMoveDistance, Mathf.Abs(current));
            rate *= 1f + 9f * Mathf.Max(proximity, excess);
        }
        else
        {
            if (obstacle) recovering = true;
            ObserveObstacle(null);
            if (recovering) rate = RecoveryRate;
        }

        float next = Mathf.Lerp(current, target, 1f - Mathf.Exp(-rate * Time.deltaTime));
        if (blending)
        {
            float maxDelta = 2f * turnMoveDistance * Time.fixedDeltaTime / lookDuration;
            next = Mathf.MoveTowards(current, Mathf.Lerp(startTargetX, target, blend), maxDelta);
        }
        if (Mathf.Abs(next - target) < 0.01f)
        {
            next = target;
            recovering = false;
        }
        if (next != current) ApplyHeadPosition(next);
    }

    private void ApplyHeadPosition(float offset)
    {
        if (headTrackingTarget == null) return;

        Vector3 localPos = headTrackingTarget.transform.localPosition;
        if (diagnostics && diagnostics.DebugOnFootIKTarget)
        {
            writes++;
            peakWrite = Mathf.Max(peakWrite, Mathf.Abs(offset - localPos.x));
        }
        localPos.x = offset;
        headTrackingTarget.transform.localPosition = localPos;
    }

    private void ObserveObstacle(Collider hit, float dot = 0f, float distance = 0f)
    {
        if (obstacle != hit) switches++;
        obstacle = hit;
        obstacleDot = dot;
        obstacleDistance = distance;
    }

    private void LateUpdate()
    {
        if (!diagnostics || !diagnostics.DebugOnFootIKTarget || !head || !headTrackingTarget || !player)
        {
            sampled = false;
            return;
        }

        float x = headTrackingTarget.transform.localPosition.x;
        float pitch = body ? body.BodyPitch : float.NaN;
        Quaternion local = head.localRotation;
        Quaternion world = head.rotation;
        float dx = sampled ? x - previousX : 0f;
        float dp = sampled ? Mathf.DeltaAngle(previousPitch, pitch) : 0f;
        float dl = sampled ? Quaternion.Angle(previousLocal, local) : 0f;
        float dw = sampled ? Quaternion.Angle(previousWorld, world) : 0f;
        // Keep the previous rendered frame as baseline even between periodic reports.
        if (!sampled || switches > 0 || peakWrite > 0.05f || Mathf.Abs(dx) > 0.05f ||
            dl > 2f || dw > 3f || Mathf.Abs(dp) > 1f || Time.unscaledTime >= nextLog)
        {
            string hit = obstacle ? $"{obstacle.name}#{obstacle.GetInstanceID()}" : "none";
            int layer = obstacle ? obstacle.gameObject.layer : -1;
            string layerName = layer >= 0 ? LayerMask.LayerToName(layer) : "none";
            bool self = obstacle && obstacle.transform.IsChildOf(player.transform);
            Debug.Log($"[HorseHead] frame={Time.frameCount}, fixedTime={Time.fixedTime:F3}, yawRate={player.TurnYawRate:F2}, " +
                      $"avoiding={obstacle != null}, hit={hit}, layer={layerName}({layer}), self={self}, switches={switches}, " +
                      $"distance={obstacleDistance:F3}, dot={obstacleDot:F4}, targetX={x:F4}, deltaX={dx:F4}, writes={writes}, peakWrite={peakWrite:F4}, " +
                      $"headLocal={local.eulerAngles:F2}, headWorld={world.eulerAngles:F2}, localDelta={dl:F3}, worldDelta={dw:F3}, " +
                      $"bodyPitch={pitch:F2}, pitchDelta={dp:F3}", this);
            nextLog = Time.unscaledTime + 0.25f;
        }
        previousX = x;
        previousPitch = pitch;
        previousLocal = local;
        previousWorld = world;
        sampled = true;
        switches = writes = 0;
        peakWrite = 0f;
    }

    private Collider GetNearestObstacle(Collider[] buffer, int count, Vector3 referencePos)
    {
        Collider nearest = null;
        float nearestDist = float.MaxValue;

        for (int i = 0; i < count; i++)
        {
            if (buffer[i] == null) continue;

            Vector3 closest = buffer[i].ClosestPoint(referencePos);
            float dist = Vector3.Distance(referencePos, closest);

            if (dist < nearestDist)
            {
                nearestDist = dist;
                nearest = buffer[i];
            }
        }

        return nearest;
    }
}
