using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 자유 회전 장난감 판. 플레이어가 밀거나 부딪혀 임의 각도로 돌리고, 원하는 각도에서 멈춰 지형(경사로/
/// 다리/임시 벽/발사대)으로 쓰는 장치.
///
/// [왜 HingeJoint + 모터·스프링 없음인가]
/// - 스프링을 쓰면 목표 각도로 되돌아가 "임의 각도 유지"가 깨진다 → useSpring = false.
/// - 모터를 쓰면 강제 회전이라 "플레이어가 밀어서 돈다"가 죽는다 → useMotor = false.
/// - 그래서 판은 그냥 다이나믹 Rigidbody이고, 회전은 전부 PhysX가 처리한다:
///   · 플레이어 밀기/충돌 → 접촉 토크로 자연 회전 (코드 없음)
///   · 정사면체 쐐기 / 딱딱 블록 / 벨크로 스티커 → 콜라이더가 물리로 막음 (코드 없음)
///   · 회전 저항 = Rigidbody.angularDrag / 최대 각속도 = Rigidbody.maxAngularVelocity
///   · 회전 범위 = HingeJoint.limits (limit은 각도 제한일 뿐 스냅이 아니다)
/// - 복귀 옵션을 켠 경사판은 플레이어가 위에 없을 때만 토크로 시작 각도를 회복한다.
///
/// [태엽 축 연동 — 이 진입점은 현재 아무도 호출하지 않는다, 2026-09-15 확인]
/// 이 클래스가 작성된 시점엔 `WindupAxleSystem`이 미착수였고, 태엽이 나오면 여기 노출한
/// <see cref="ApplyDriveTorque"/>/<see cref="HingeAxisWorld"/>를 호출할 것으로 가정했다. 실제로는
/// `WindupAxleSystem`이 이 클래스를 쓰지 않고, **완전히 별개의 클래스**
/// `Assets/WindupAxleSystem/RotatingPlatform.cs`(`IWindupReceiver` 구현, `transform.Rotate` 직접
/// 회전 — 이 클래스처럼 물리 힌지 토크가 아니다)로 태엽 연동 회전판을 새로 만들었다. 이름이 "Plate"
/// vs "Platform"으로 한 글자 차이라 혼동하기 쉽다 — **태엽 축과 연동된 회전판이 필요하면
/// `WindupAxleSystem/RotatingPlatform`을 쓰고, 이 클래스는 건드리지 마라.** `ApplyDriveTorque`는
/// 저장소 전체에 호출하는 곳이 없는 죽은 API로 남아 있다(순수 물리 힌지 기반 회전판이 필요해지면
/// 그때 다시 쓸 수 있게 삭제하지 않고 남겨둔다).
///
/// [와이어 앵커] 자식으로 ThreadAnchor(DreamThreadSystem) 마커를 두면 실타래 스윙 지점이 된다.
/// DreamThreadController의 진자 피벗은 연결 시점의 월드 좌표 스냅샷이라, 연결 후 판이 돌아도
/// 물리가 터지지 않는다(피벗이 판을 따라 도는 건 후속 과제).
///
/// [규약] 전역 상태(Physics.*) 미변경(MP-01). 모든 수치 Inspector 노출. PlayerSystem·씬 무수정.
/// </summary>
[RequireComponent(typeof(Rigidbody))]
[RequireComponent(typeof(HingeJoint))]
[DisallowMultipleComponent]
public class RotatingPlate : MonoBehaviour
{
    [Header("회전 축 (로컬)")]
    [Tooltip("판이 도는 축(이 오브젝트 로컬 기준). HingeJoint.axis에 그대로 넣는다. " +
             "경사로처럼 위아래로 젖히려면 (1,0,0), 회전문처럼 수평 회전이면 (0,1,0).")]
    public Vector3 rotationAxis = Vector3.right;

    [Header("회전 범위 (스냅 아님, 각도 제한만)")]
    [Tooltip("켜면 HingeJoint.limits로 회전 범위를 minAngle~maxAngle로 제한한다. 스프링을 쓰지 않으므로 " +
             "범위 안에서는 어떤 각도든 그대로 유지된다(특정 각도로 끌리지 않는다). 끄면 제한 없이 자유 회전.")]
    public bool useLimits = true;
    [Tooltip("[useLimits] 회전 하한(도). 씬에 놓인 판의 현재 방향이 0도 기준이다.")]
    public float minAngle = -75f;
    [Tooltip("[useLimits] 회전 상한(도).")]
    public float maxAngle = 75f;

    [Header("회전 물리")]
    [Tooltip("회전 저항. Rigidbody.angularDrag에 넣는다. 높을수록 밀었을 때 금방 멈춘다. 0이면 관성으로 계속 돈다.")]
    public float angularResistance = 1.5f;
    [Tooltip("최대 각속도(도/초). Rigidbody.maxAngularVelocity에 넣는다(내부적으로 라디안 변환). " +
             "Unity 기본 상한은 약 401도/초라, 크게 돌리려면 올려야 한다.")]
    public float maxAngularSpeedDeg = 360f;
    [Tooltip("판이 중력을 받는가. 끄면(기본) 밀어 놓은 각도에 그대로 머문다. 켜면 무게로 아래쪽 각도/제한까지 처진다.")]
    public bool plateUseGravity = false;

    [Header("빈 판 복귀")]
    [Tooltip("판 위에 올라선 플레이어 도형이 없으면 씬에 배치된 각도로 돌아갑니다.")]
    public bool returnToStartWhenUnoccupied;
    [Tooltip("판이 이 시간(초) 동안 계속 비어 있어야 복귀를 시작합니다. 점프 체공(약 1초) 중에 되돌아가지 않도록 그보다 길게 둡니다.")]
    public float returnDelaySeconds = 2f;

    [Header("외부 토크 주입 창구 (현재 미사용 — 태엽 축 연동은 WindupAxleSystem/RotatingPlatform이 대신 담당)")]
    [Tooltip("ApplyDriveTorque로 들어온 값에 곱하는 배율. 태엽 축 쪽 수치를 안 건드리고 여기서 세기를 맞춘다. " +
             "토크는 ForceMode.Acceleration으로 인가한다(질량/관성 무관, 저장소 관례) — 값은 각가속(rad/s²) 느낌. " +
             "클래스 상단 주석 참고 — ApplyDriveTorque를 실제로 호출하는 곳은 현재 저장소에 없다.")]
    public float driveTorqueScale = 1f;

    private Rigidbody rb;
    private HingeJoint hinge;
    private Quaternion startRotation;
    private Vector3 localReturnReference;
    private float emptySeconds;
    private readonly HashSet<Collider> playerContacts = new();
    // [멀티] 판 위에 올라선 참가자 몸 → (판 로컬 접촉점, 마지막 접촉 시각)
    private readonly Dictionary<Rigidbody, (Vector3 point, float time)> remoteLoads = new();
    private readonly List<Rigidbody> staleLoads = new();
    private float pendingDriveTorque;   // 이번 FixedUpdate에 인가할 외부 토크 합(인가 후 0으로 리셋).

    /// <summary>힌지 회전축의 월드 방향(정규화). 태엽 축 등 외부 시스템이 토크 방향을 잡을 때 쓴다.</summary>
    public Vector3 HingeAxisWorld =>
        transform.TransformDirection(rotationAxis.sqrMagnitude > 1e-6f ? rotationAxis.normalized : Vector3.right);

    /// <summary>외부 구동 시스템(태엽 축 등)이 매 FixedUpdate 호출해 힌지 축 토크를 주입한다.
    /// 양수 = HingeAxisWorld 방향. 이번 물리 스텝에 driveTorqueScale을 곱해 인가하고 자동으로 비운다.</summary>
    public void ApplyDriveTorque(float torqueNm)
    {
        pendingDriveTorque += torqueNm;
    }

    private void Reset()
    {
        // 인스펙터에서 직접 붙였을 때도 바로 그럴듯하게 동작하도록 기본 배선.
        Rigidbody body = GetComponent<Rigidbody>();
        body.useGravity = false;
        body.angularDamping = angularResistance;

        HingeJoint hj = GetComponent<HingeJoint>();
        hj.axis = rotationAxis;
        hj.connectedBody = null;      // 월드에 고정된 축
        hj.useMotor = false;
        hj.useSpring = false;
        hj.useLimits = useLimits;
    }

    private void Awake()
    {
        rb = GetComponent<Rigidbody>();
        hinge = GetComponent<HingeJoint>();
        ApplyConfig();
        startRotation = rb.rotation;
        Vector3 axis = hinge.axis.normalized;
        localReturnReference = Vector3.ProjectOnPlane(
            Mathf.Abs(axis.y) < 0.9f ? Vector3.up : Vector3.forward, axis).normalized;
        MpBodySync.Ensure(this); // [멀티 M4 B1] 서버가 굴리고 참가자 PC는 키네마틱으로 따라간다
    }

    private void Start() => SeesawWeightTilt.TryUpgrade(this);

    private void OnValidate()
    {
        // 에디터에서 값을 바꾸면 바로 반영(플레이 중이 아니어도).
        if (rb == null) rb = GetComponent<Rigidbody>();
        if (hinge == null) hinge = GetComponent<HingeJoint>();
        if (rb != null && hinge != null) ApplyConfig();
    }

    private void ApplyConfig()
    {
        rb.useGravity = plateUseGravity;
        rb.angularDamping = Mathf.Max(0f, angularResistance);
        rb.maxAngularVelocity = Mathf.Max(0.01f, maxAngularSpeedDeg * Mathf.Deg2Rad);

        hinge.axis = rotationAxis.sqrMagnitude > 1e-6f ? rotationAxis : Vector3.right;
        hinge.connectedBody = null;
        hinge.useMotor = false;
        hinge.useSpring = false;
        hinge.useLimits = useLimits;
        if (useLimits)
        {
            hinge.limits = new JointLimits
            {
                min = Mathf.Min(minAngle, maxAngle),
                max = Mathf.Max(minAngle, maxAngle),
                bounciness = 0f,
                bounceMinVelocity = 0f
            };
        }
    }

    private void FixedUpdate()
    {
        if (MpSync.IsClient) return;
        if (Mathf.Abs(pendingDriveTorque) > 1e-6f)
        {
            rb.AddTorque(HingeAxisWorld * (pendingDriveTorque * driveTorqueScale), ForceMode.Acceleration);
            pendingDriveTorque = 0f;
        }
        if (returnToStartWhenUnoccupied) ReturnWhenEmpty();
        ApplyRemoteLoads();
    }

    // [멀티] 서버에 있는 참가자 몸은 키네마틱 복사본이라 판을 누르지 못한다(참가자가 올라타도 판이 0도였다).
    // 싱글에서 접촉이 주는 것과 같은 무게 × 중력을 서버가 접촉점에 직접 싣는다.
    private void OnCollisionStay(Collision collision)
    {
        if (!MpSync.IsServer) return;
        Rigidbody other = collision.rigidbody;
        if (other == null || !other.isKinematic || MpSync.IsOwnBody(other) ||
            other.GetComponentInChildren<PlayerShapeIdentity>() == null) return;
        for (int i = 0; i < collision.contactCount; i++)
        {
            ContactPoint c = collision.GetContact(i);
            if (c.normal.y > -0.5f) continue; // 위에서 누르는 접촉만(옆·아래는 하중이 아니다)
            remoteLoads[other] = (transform.InverseTransformPoint(c.point), Time.fixedTime);
            return;
        }
    }

    private void ApplyRemoteLoads()
    {
        if (remoteLoads.Count == 0) return;
        foreach (var load in remoteLoads)
        {
            // 복사본은 네트워크 보간으로 움직여 접촉이 한두 스텝 끊길 수 있다 — 0.1초까지는 올라선 것으로 본다.
            if (load.Key == null || Time.fixedTime - load.Value.time > 0.1f) { staleLoads.Add(load.Key); continue; }
            rb.AddForceAtPosition(Physics.gravity * PlayerWeight.Of(load.Key), transform.TransformPoint(load.Value.point));
        }
        foreach (Rigidbody gone in staleLoads) remoteLoads.Remove(gone);
        staleLoads.Clear();
    }

    private void OnCollisionEnter(Collision collision)
    {
        if (!returnToStartWhenUnoccupied || MpSync.IsClient) return;
        if (collision.collider.GetComponentInParent<PlayerShapeIdentity>() == null) return;
        playerContacts.Add(collision.collider);
    }

    private void OnCollisionExit(Collision collision) => playerContacts.Remove(collision.collider);

    private void OnDisable()
    {
        playerContacts.Clear();
        remoteLoads.Clear();
        emptySeconds = 0f;
    }

    private void ReturnWhenEmpty()
    {
        playerContacts.RemoveWhere(contact => contact == null || !contact.enabled || !contact.gameObject.activeInHierarchy);
        Vector3 up = rb.rotation * Vector3.up;
        foreach (Collider contact in playerContacts)
        {
            if (Vector3.Dot(contact.bounds.center - rb.position, up) <= 0f) continue;
            emptySeconds = 0f;
            return;
        }
        // 점프로 잠깐 떨어진 건 "비었다"로 치지 않는다 — 예전 0.2초는 점프 체공보다 짧아 점프만 해도 판이 처음 각도로 되돌아갔다.
        emptySeconds = Mathf.Min(emptySeconds + Time.fixedDeltaTime, returnDelaySeconds);
        if (emptySeconds < returnDelaySeconds || rb.isKinematic) return;

        Vector3 axis = HingeAxisWorld;
        float angle = Vector3.SignedAngle(rb.rotation * localReturnReference,
            startRotation * localReturnReference, axis);
        float angularSpeed = Vector3.Dot(rb.angularVelocity, axis);
        if (Mathf.Abs(angle) < 0.15f && Mathf.Abs(angularSpeed) < 0.01f) return;
        float acceleration = 28f * angle * Mathf.Deg2Rad - 10f * angularSpeed;
        rb.AddTorque(axis * acceleration, ForceMode.Acceleration);
    }

    private void OnDrawGizmosSelected()
    {
        Vector3 axis = HingeAxisWorld;
        Vector3 c = transform.position;
        Gizmos.color = new Color(0.4f, 0.9f, 1f, 0.9f);
        Gizmos.DrawLine(c - axis * 1.5f, c + axis * 1.5f);
        Gizmos.DrawWireSphere(c, 0.12f);
    }
}
