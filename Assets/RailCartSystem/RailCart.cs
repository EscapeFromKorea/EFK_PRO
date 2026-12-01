using UnityEngine;

/// <summary>
/// 태엽 축 파생 장치 2호 — 레일카. 레일(<see cref="RailPath"/>) 위에 고정돼 그 곡선만 그대로 따라간다.
///
/// [2026-11-30 재설계 — 물리 차량 → 레일 고정 키네마틱]
/// 예전엔 dynamic Rigidbody를 AddForce로 밀고 스프링 복원력으로 레일에 붙여 뒀다. 그래서 플레이어가 부딪히면
/// 밀렸고, 태엽을 많이 감아 세게 가속하면 스프링이 출렁이며 레일을 벗어났다. 이제 카트는 키네마틱이고
/// "레일 위 어디인가"(구간 + t)와 "레일 방향 속력" 두 값만 들고 다니며, 매 물리 스텝 그 지점으로 MovePosition한다.
/// - 플레이어·블록이 밀어도 꿈쩍하지 않고, 앞을 막는 것은 밀어내며 지나간다(사용자 확정).
/// - 탈선·전복·낙하 복구는 없앴다(사용자 확정) — 카트는 레일을 떠날 수 없다.
/// - 속력 계산은 예전 힘 모델을 그대로 옮겼다: 가속 = (구동력 × 태엽 출력 − 구름마찰 × 속력) ÷ 질량,
///   질량 = 기본 질량 + 적재 질량 × cargoMassMultiplier. 그래서 감는 손맛·최고 속도·화물 무게 효과가 같다.
///
/// 발동 규칙(<see cref="activationMode"/>)은 그대로다 — ReleaseDelay는 마지막으로 민 뒤 releaseDelay가 지나야,
/// HoldPad는 발판을 밟는 동안만 구동력이 걸린다(RotatingPlatform과 같은 규칙).
///
/// [에디터 자동 스냅] 플레이 중이 아닐 때 매 프레임 카트를 레일 위 가장 가까운 지점으로 스냅한다 —
/// 웨이포인트를 옮겨도 카트 위치를 손으로 다시 맞출 필요가 없다. 상세: docs/PRD/RailCart.md
/// </summary>
[ExecuteAlways]
[RequireComponent(typeof(Rigidbody))]
public class RailCart : MonoBehaviour, IWindupReceiver, IMovingGround
{
    [Header("연결")]
    [Tooltip("신호를 받을 태엽 축.")]
    public WindupAxle axle;
    [Tooltip("따라갈 레일 경로.")]
    public RailPath path;
    [Tooltip("화물 적재 트리거. 비워두면 화물 없이 항상 기본 질량으로 구동.")]
    public RailCartCargoBay cargoBay;

    [Header("발동 방식")]
    [Tooltip("ReleaseDelay = 마지막으로 민 시점부터 releaseDelay가 지나면 자동 발동. " +
             "HoldPad = activationPad를 밟고 있는 동안만 구동력이 걸리고, 내려오면 즉시 멈춘다.")]
    public WindupActivationMode activationMode = WindupActivationMode.ReleaseDelay;
    [Tooltip("activationMode가 HoldPad일 때만 쓰는 발판. 비워두면 경고를 내고 구동하지 않는다.")]
    public WindupActivationPad activationPad;
    [Tooltip("ReleaseDelay 모드: 축을 마지막으로 민 시점부터 이 시간(초)이 지나야 구동력이 걸린다.")]
    public float releaseDelay = 3f;

    [Header("주행")]
    [Tooltip("카트가 레일 접선 방향으로 도는 속도(도/초). 곡선 이음매에서 방향이 꺾여도 부드럽게 돈다.")]
    public float rotationSpeed = 360f;
    [Tooltip("레일 위 최고 속도(m/s).")]
    public float maxSpeed = 6f;
    [Tooltip("태엽 신호 1(|power|=1)당 구동력.")]
    public float drivingForce = 4000f;
    [Tooltip("적재 질량이 가속에 반영되는 계수. 질량 = 기본 질량 + 적재 질량 합 × 이 값.")]
    public float cargoMassMultiplier = 1f;
    [Tooltip("속력에 비례해 항상 걸리는 구름 마찰. 균형 속도 = drivingForce × 출력 ÷ 이 값. " +
             "560이면 출력 0.84 아래부터 태엽이 풀리는 만큼 속도도 같이 준다(2026-09-06 사용자 확정).")]
    public float rollingFriction = 560f;

    [Header("진단(문제 재현 시에만 켠다)")]
    public bool logDiagnostics = false;

    private Rigidbody rb;
    private float baseMass;
    private int segmentIndex;
    private float t;
    private float speed;            // 레일 방향(구간 진행 방향 +) 속력
    private float outputPower;
    private float lastSwingTime = float.NegativeInfinity;
    private bool warnedMissingPad;
    private Vector3 angularVelocity;
    // [멀티] 참가자 PC는 카트를 굴리지 않아 speed가 0이다 — 서버 자세를 따라간 변위로 속도를 잰다.
    private Vector3 copyVelocity;
    private Vector3 copyLastPosition;
    private Quaternion copyLastRotation;
    private bool copyTracked;

    /// <summary>예전 탈선 상태 조회 호환용 — 이제 카트는 레일을 떠나지 않으므로 항상 true.</summary>
    public bool IsOnRail => true;
    public Vector3 Velocity => MpSync.IsClient ? copyVelocity
        : path != null && path.SegmentCount > 0 ? path.Tangent(segmentIndex, t) * speed : Vector3.zero;

    void Awake()
    {
        rb = GetComponent<Rigidbody>();
        baseMass = rb.mass;
        if (TryFindClosestSegment(out int seg, out float closestT)) { segmentIndex = seg; t = closestT; }
        if (!Application.isPlaying) return;
        rb.isKinematic = true;
        rb.useGravity = false;
        MpBodySync.Ensure(this); // [멀티] 서버가 카트를 굴리고 참가자 PC는 받은 자세를 따라간다
    }

    void OnEnable() { if (axle != null) axle.Subscribe(this); }
    void OnDisable() { if (axle != null) axle.Unsubscribe(this); }

    public void ApplyOutput(float power, float ratio) => outputPower = power;

    /// <summary>한 번 밀 때마다 호출 — "마지막으로 민 시점"만 갱신한다(구동은 ApplyOutput의 연속 신호).</summary>
    public void OnCrankSwing(float direction) => lastSwingTime = Time.time;

    private bool IsReleased()
    {
        if (activationMode != WindupActivationMode.HoldPad) return Time.time - lastSwingTime >= releaseDelay;
        if (activationPad != null) return activationPad.IsHeld;
        if (!warnedMissingPad)
        {
            Debug.LogWarning($"[RailCart] '{name}': activationMode가 HoldPad인데 activationPad가 비어 있어 장치를 작동시키지 않습니다.");
            warnedMissingPad = true;
        }
        return false;
    }

    void Update()
    {
        if (Application.isPlaying || !TryFindClosestSegment(out int seg, out float closestT)) return;
        transform.SetPositionAndRotation(path.Evaluate(seg, closestT), Quaternion.LookRotation(path.Tangent(seg, closestT), Vector3.up));
        segmentIndex = seg;
        t = closestT;
    }

    /// <summary>전체 구간에서 지금 위치에 가장 가까운 구간/t(에디터 스냅과 시작 위치 보정이 공유).</summary>
    private bool TryFindClosestSegment(out int bestSegment, out float bestT)
    {
        bestSegment = 0;
        bestT = 0f;
        if (path == null || path.SegmentCount == 0) return false;
        float bestDistSq = float.MaxValue;
        for (int seg = 0; seg < path.SegmentCount; seg++)
        {
            float candidate = path.ClosestT(seg, transform.position);
            float distSq = (path.Evaluate(seg, candidate) - transform.position).sqrMagnitude;
            if (distSq < bestDistSq) { bestDistSq = distSq; bestSegment = seg; bestT = candidate; }
        }
        return true;
    }

    void FixedUpdate()
    {
        if (Application.isPlaying && MpSync.IsClient)
        {
            TrackServerPose();
            return;
        }
        if (!Application.isPlaying || path == null || path.SegmentCount == 0) return;
        float dt = Time.fixedDeltaTime;
        float mass = baseMass + (cargoBay != null ? cargoBay.TotalCargoMass() : 0f) * cargoMassMultiplier;
        rb.mass = mass;

        float drive = IsReleased() ? drivingForce * outputPower : 0f;
        speed = StepSpeed(speed, drive, rollingFriction, mass, maxSpeed, dt);
        float distance = speed * dt;
        bool hitEnd = Advance(ref segmentIndex, ref t, ref distance);
        if (hitEnd) speed = 0f; // 레일 끝에 닿으면 선다(그 이상 밀지 않는다)

        Vector3 point = path.Evaluate(segmentIndex, t);
        Quaternion target = Quaternion.LookRotation(path.Tangent(segmentIndex, t), Vector3.up);
        Quaternion next = Quaternion.RotateTowards(rb.rotation, target, rotationSpeed * dt);
        (next * Quaternion.Inverse(rb.rotation)).ToAngleAxis(out float angleDeg, out Vector3 axis);
        angularVelocity = angleDeg > 0.001f && angleDeg < 180f ? axis * (angleDeg * Mathf.Deg2Rad / dt) : Vector3.zero;
        rb.MovePosition(point);
        rb.MoveRotation(next);

        if (logDiagnostics)
            Debug.Log($"[RailCart] seg={segmentIndex} t={t:F3} speed={speed:F2} power={outputPower:F2} drive={drive:F0} mass={mass:F1} end={hitEnd}", this);
    }

    // 참가자 PC: MpBodySync(실행 순서 −50)가 서버 자세로 끌어 둔 지난 스텝 변위 = 카트 속도(한 스텝 늦음).
    // 위에 선 내 몸은 이 속도로 수평을 따라간다 — MpBodySync.CarryRiders는 접지한 몸의 수직만 옮긴다.
    private void TrackServerPose()
    {
        float dt = Time.fixedDeltaTime;
        if (copyTracked)
        {
            // 첫 자세 수신 때의 큰 점프가 위에 선 몸을 튕기지 않게 최고 속도의 2배로 자른다.
            copyVelocity = Vector3.ClampMagnitude((rb.position - copyLastPosition) / dt, maxSpeed * 2f);
            (rb.rotation * Quaternion.Inverse(copyLastRotation)).ToAngleAxis(out float angleDeg, out Vector3 axis);
            angularVelocity = angleDeg > 0.001f && angleDeg < 180f ? axis * (angleDeg * Mathf.Deg2Rad / dt) : Vector3.zero;
        }
        copyLastPosition = rb.position;
        copyLastRotation = rb.rotation;
        copyTracked = true;
    }

    /// <summary>위에 서 있는(탑승하지 않은) 도형이 카트와 함께 실려 가도록 접촉점 속도를 알려준다.
    /// 키네마틱 바디는 MovePosition으로 움직여도 Rigidbody 속도가 0이라 PlayerGroundContact가 이 값을 쓴다.</summary>
    public Vector3 PointVelocity(Vector3 worldPoint) => Velocity + Vector3.Cross(angularVelocity, worldPoint - rb.position);

    /// <summary>레일을 따라 distance만큼(음수면 뒤로) 구간을 넘나들며 이동한다. 레일 끝에 막히면 true.</summary>
    private bool Advance(ref int seg, ref float param, ref float distance)
    {
        for (int guard = 0; guard < 16 && Mathf.Abs(distance) > 1e-6f; guard++)
        {
            float rate = ParamSpeed(seg, param);          // dP/dt의 크기(거리 / t 1 단위)
            float nextParam = param + distance / rate;
            if (nextParam >= 0f && nextParam <= 1f) { param = nextParam; return false; }
            float edge = nextParam > 1f ? 1f : 0f;
            distance -= (edge - param) * rate;              // 이 구간에서 쓴 거리를 뺀다
            param = edge;
            int nextSeg = seg + (edge > 0f ? 1 : -1);
            if (nextSeg < 0 || nextSeg >= path.SegmentCount) return true;
            seg = nextSeg;
            param = edge > 0f ? 0f : 1f;
        }
        return false;
    }

    private float ParamSpeed(int seg, float param)
    {
        const float h = 0.01f;
        float a = Mathf.Clamp01(param - h), b = Mathf.Clamp01(param + h);
        return Mathf.Max((path.Evaluate(seg, b) - path.Evaluate(seg, a)).magnitude / (b - a), 0.01f);
    }

    /// <summary>예전 힘 모델의 속력 한 스텝: dv/dt = (구동력 − 마찰 × 속력) ÷ 질량, |속력| ≤ maxSpeed.
    /// 정확해(지수 감쇠)로 풀어 균형 속도가 정확히 구동력 ÷ 마찰이 되고, 가벼운 카트에서도 부호가 뒤집히거나 발산하지 않는다.</summary>
    public static float StepSpeed(float speed, float drive, float friction, float mass, float maxSpeed, float dt)
    {
        mass = Mathf.Max(mass, 0.01f);
        if (friction > 1e-6f)
        {
            float decay = Mathf.Exp(-friction / mass * dt);
            speed = speed * decay + drive / friction * (1f - decay);
        }
        else speed += drive / mass * dt;
        return Mathf.Clamp(speed, -maxSpeed, maxSpeed);
    }

    public static string SelfCheck()
    {
        var failures = new System.Collections.Generic.List<string>();
        float v = 0f;
        for (int i = 0; i < 200; i++) v = StepSpeed(v, 4000f, 560f, 40f, 6f, 0.02f);
        if (Mathf.Abs(v - 6f) > 0.01f) failures.Add($"출력 1 전속력이 maxSpeed(6)에 붙지 않는다 ({v:F3})");
        v = 0f;
        for (int i = 0; i < 200; i++) v = StepSpeed(v, 4000f * 0.5f, 560f, 40f, 6f, 0.02f);
        if (Mathf.Abs(v - 4000f * 0.5f / 560f) > 0.05f) failures.Add($"출력 0.5 균형 속도가 F/마찰과 다르다 ({v:F3})");
        float heavy = 0f;
        for (int i = 0; i < 5; i++) heavy = StepSpeed(heavy, 4000f, 560f, 52f, 6f, 0.02f);
        float light = 0f;
        for (int i = 0; i < 5; i++) light = StepSpeed(light, 4000f, 560f, 40f, 6f, 0.02f);
        if (!(heavy < light)) failures.Add($"화물로 무거워졌는데 가속이 느려지지 않는다 (heavy={heavy:F3}, light={light:F3})");
        v = 6f;
        for (int i = 0; i < 100; i++) v = StepSpeed(v, 0f, 560f, 40f, 6f, 0.02f);
        if (Mathf.Abs(v) > 0.01f) failures.Add($"구동이 끊기면 마찰로 멈춰야 한다 ({v:F3})");
        if (StepSpeed(0.1f, 0f, 560f, 1f, 6f, 0.02f) < 0f) failures.Add("마찰이 속력의 부호를 뒤집는다(가벼운 카트 발산)");
        return failures.Count == 0 ? "OK" : string.Join("\n", failures);
    }
}
