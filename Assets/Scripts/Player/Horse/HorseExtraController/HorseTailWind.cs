using UnityEngine;
using UnityChan;

// Read the motor after KCC (-100), before SpringManager solves the chain (0).
[DefaultExecutionOrder(-50)]
[RequireComponent(typeof(SpringManager))]
public sealed class HorseTailWind : MonoBehaviour
{
    [SerializeField, Min(0f)] float windStrength = .06f;
    [SerializeField, Range(0f,1f)] float runningLift = .78f;
    [SerializeField, Min(0f)] float flutterStrength = .012f;
    [SerializeField, Min(.1f)] float frequency = 1.35f;
    [SerializeField, Min(0f)] float tipDelay = .38f;
    [SerializeField, Range(0f,1f)] float motionCompensation = .94f;

    Horse horse;
    SpringBone[] bones;
    Vector3[] restForces;
    Vector3 wind;
    Vector3 lastPosition;
    Vector3 lastDockOffset;
    bool tracking;
    float phase;

    void Awake()
    {
        horse = GetComponentInParent<Horse>();
        bones = GetComponent<SpringManager>().springBones;
        restForces = new Vector3[bones.Length];
        for (int i = 0; i < bones.Length; i++)
            restForces[i] = bones[i].springForce;
    }

    void FixedUpdate()
    {
        if (!horse || !horse.kcc) return;
        // KCC restores the visible root to InitialTickPosition before SpringManager runs.
        Vector3 position = horse.transform.position;
        Vector3 delta = tracking ? position - lastPosition : Vector3.zero;
        Vector3 dockOffset = bones.Length>0 ? bones[0].transform.position-position : Vector3.zero;
        Vector3 dockDelta = tracking ? Vector3.ProjectOnPlane(dockOffset-lastDockOffset,Vector3.up) : Vector3.zero;
        lastDockOffset = dockOffset;
        lastPosition = position;
        tracking = true;
        bool warped = delta.sqrMagnitude > 4f;
        Vector3 travel = Vector3.ProjectOnPlane(delta, Vector3.up);
        Vector3 shift = warped ? delta : travel * motionCompensation;
        if (warped) wind = Vector3.zero;
        Vector3 velocity = warped ? Vector3.zero : travel / Time.fixedDeltaTime;
        // Smooth the relative wind through turns and let it decay after braking.
        wind = Vector3.Lerp(wind, -velocity, 1f - Mathf.Exp(-7f * Time.fixedDeltaTime));
        horse.EnsureSpeedReferences();
        float speed = Mathf.Clamp01(wind.magnitude / Mathf.Max(.01f, horse.InitialRunSpeed));
        // Bring the dock up during a run, before the horse reaches top speed.
        float carry = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.16f, .85f, speed));
        // The dock also travels sideways around the motor pivot when steering.
        shift += dockDelta * (warped ? 1f : motionCompensation * carry);
        float pressure = speed * speed;
        Vector3 back = wind.normalized;
        Vector3 side = Vector3.Cross(back, Vector3.up);
        float rate = 2f * Mathf.PI * frequency;
        phase = Mathf.Repeat(phase + rate * Time.fixedDeltaTime, 2f * Mathf.PI);

        for (int i = 0; i < bones.Length; i++)
        {
            // Carry both Verlet positions together so translation does not stretch the chain.
            bones[i].TranslateHistory(shift);
            float t = (float)i / Mathf.Max(1, bones.Length - 1);
            // Support the proximal chain without pulling the tip into a straight line.
            float rootWeight = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.22f, .84f, t));
            Vector3 rest = restForces[i];
            rest.y *= 1f - runningLift * carry * rootWeight;
            float wave = phase - rate * tipDelay * t;
            Vector3 flutter = side * Mathf.Sin(wave) + Vector3.up * (.7f * Mathf.Cos(wave));
            float sweep = windStrength * Mathf.Lerp(.22f, 1f, rootWeight);
            bones[i].springForce = rest + back * (sweep * pressure)
                + flutter * (flutterStrength * carry * t * t);
        }
    }

    void OnDisable()
    {
        wind = Vector3.zero;
        tracking = false;
        if (restForces == null) return;
        for (int i = 0; i < bones.Length; i++)
            if (bones[i]) bones[i].springForce = restForces[i];
    }
}
