using UnityEngine;

/// <summary>
/// Player_Collider(솔리드 콜라이더)에 부착해 접지 여부를 판단한다. 두 신호를 OR로 합친다:
///
/// (1) 실제 충돌 접촉의 법선(월드 스페이스라 물체 회전과 무관)이 위를 향하는지 — OnCollisionStay.
/// (2) 콜라이더 중심에서 월드 아래로 쏘는 SphereCast가 바닥에 닿는지 — 매 FixedUpdate.
///
/// 원래 (1)만 썼지만, 정사면체 솔리드 콜라이더는 단일 Convex MeshCollider + ContinuousDynamic
/// 조합이라 좁은 접촉 패치에서 PhysX가 지속 접촉(OnCollisionStay)을 안정적으로 만들지 못해
/// 접지가 계속 false로 잡혔다("공중" 취급 → 구르기 토크가 안 걸리고 약한 공중 제어만 먹어
/// 면으로 미동만 함). 접촉 콜백에만 의존하는 판정 자체가 이 도형에 부적합했다. (2)는 회전과
/// 무관하게 아래를 확인하므로 그 변덕을 우회한다. 정육면체/구는 (1)만으로도 잘 잡히므로 (2)는
/// 안전망으로만 작동한다.
///
/// [유예 창(grace)] 마지막으로 접지를 확인한 시각으로부터 groundedGraceTime 이내면 접지로
/// 간주한다. 스텝 사이 순간 끊김을 메우고, 점프에는 코요테 타임으로 자연스럽게 작용한다.
/// </summary>
[RequireComponent(typeof(Collider))]
public class PlayerGroundContact : MonoBehaviour
{
    [Tooltip("이 값보다 위쪽을 향한 접촉면/바닥만 '바닥'으로 인정한다 (완전한 수평면 = 1).")]
    public float groundNormalThreshold = 0.5f;

    [Tooltip("마지막 접지 확인 이후 이 시간(초) 동안은 접지로 유지한다(순간 끊김 흡수 + 코요테 타임).")]
    public float groundedGraceTime = 0.1f;

    [Header("아래 방향 SphereCast 보조 판정")]
    [Tooltip("콜라이더 중심에서 아래로 쏘는 구의 반지름(Normal 스케일 기준). 살짝 기울어 굴러도 " +
             "바닥을 놓치지 않게 한다 — 실제로 캐스트에 쓰는 값은 FixedUpdate가 이 값에 현재 " +
             "transform.lossyScale.y를 곱해서 구한다(아래 '2026-08-31 ScalePad 연동' 주석 참고).")]
    public float groundCheckRadius = 0.25f;
    [Tooltip("콜라이더 중심에서 아래로 확인할 거리(Normal 스케일 기준). 도형 절반 높이 + 여유(≈0.6)면 " +
             "접지/근접을 잡는다 — 실제로 캐스트에 쓰는 값은 위와 같은 방식으로 스케일된다.")]
    public float groundCheckDistance = 0.6f;

    // 마지막으로 접지를 확인한 시각. 이 시각으로부터 grace 이내면 접지로 본다.
    private float lastGroundedTime = -999f;

    // 자기 자신(Player_Root 계층 전체)의 콜라이더 — 아래 캐스트가 자기 몸에 맞는 것을 제외한다.
    private Collider[] ownColliders;
    private readonly RaycastHit[] hitBuffer = new RaycastHit[8];

    public bool IsGrounded => Time.time - lastGroundedTime <= groundedGraceTime;

    /// <summary>마지막으로 확인된 바닥 법선(둘 중 어느 판정이 잡았든). 평지 기본값은 Vector3.up —
    /// PlayerMover의 경사면 롤링(레거시 경로, 구 전용)이 자기 raycast를 새로 쏘는 대신 이 값을
    /// 읽는다. 이 컴포넌트는 이미 ownColliders로 자기 자신을 제외하고 판정하므로, PlayerMover가
    /// 별도 raycast를 쏘면 자기 자신/다른 플레이어에 걸려 불안정한 법선을 얻을 위험이 있었다
    /// (2026-08-05 실제로 이동이 구불거리는 버그로 드러남 — 판정 소스를 하나로 합쳤다).</summary>
    public Vector3 GroundNormal { get; private set; } = Vector3.up;

    /// <summary>밟고 있는 접촉점의 월드 속도(바닥이 정적이면 Vector3.zero). 시소처럼 스스로 도는
    /// dynamic Rigidbody 위에서, PlayerMover가 수평 velocity를 "월드 고정값"으로 대입하면 플레이어가
    /// 회전하는 표면에 대해 제자리에 붙박여 접촉점이 매 프레임 어긋나고, 그게 다시 판에 토크로
    /// 되먹임돼 시소가 스스로 계속 왔다갔다 진동하는 문제가 실측으로 확인됐다(2026-09-08, 시소
    /// 플레이테스트). `Rigidbody.GetPointVelocity`로 선속도+각속도를 모두 반영한 접촉점 속도를 구해
    /// PlayerMover가 자기 목표 velocity에 더하게 한다 — 이 프로젝트에 회전하는 발판을 딛고 서는
    /// 첫 사례라 지금까지 안 드러났었다(리프트=수직 이동만이라 이 경로를 안 탐, 레일카=탑승 시
    /// 부모화라 PlayerMover 자체가 관여하지 않음).</summary>
    public Vector3 GroundVelocity { get; private set; } = Vector3.zero;

    /// <summary>마지막으로 바닥으로 잡힌 콜라이더(마찰 스티커 판정용). 접지가 끊겨도 값은 남으므로 IsGrounded와 함께 본다.</summary>
    public Collider GroundCollider { get; private set; }

    /// <summary>마지막으로 바닥으로 잡힌 접촉점(월드). 점프 반작용을 발판의 이 지점에 준다(PlayerJump).</summary>
    public Vector3 GroundPoint { get; private set; }

    /// <summary>움직이는 발판이 탑승자를 좌표로 옮길 때(rider.position += delta) 실제로 더할 양.
    /// 접지 중이면 PlayerMover가 GroundVelocity로 수평 이동을 이미 따라가므로 수직만 옮긴다 —
    /// 수평까지 더하면 발판보다 2배로 밀려 앞쪽으로 미끄러진다(2026-11-22 맵 1 운반대 멀티 실측).
    /// 공중(튕기는 중)이면 속도로 따라가지 않으니 전부 옮긴다.</summary>
    public static Vector3 CarryDelta(Rigidbody rider, Vector3 delta)
    {
        var contact = rider.GetComponentInChildren<PlayerGroundContact>();
        return contact != null && contact.IsGrounded ? new Vector3(0f, delta.y, 0f) : delta;
    }

    private void Awake()
    {
        // The player can be grouped below a scene/map root. transform.root would then include every
        // floor collider in ownColliders, causing valid ground hits to be discarded as self hits.
        PlayerMover owner = GetComponentInParent<PlayerMover>();
        ownColliders = owner != null
            ? owner.GetComponentsInChildren<Collider>(true)
            : transform.root.GetComponentsInChildren<Collider>(true);
    }

    private void FixedUpdate()
    {
        // 2026-08-31 ScalePad 연동 — groundCheckRadius/groundCheckDistance는 원래 절대(월드) 단위
        // 고정값이라 ScalePad로 축소(Shrunk)된 플레이어에게는 자기 몸 크기 대비 과도하게 긴
        // 캐스트가 됐다(예: 반높이 0.25인 축소 정육면체에 0.6유닛 캐스트 = 자기 크기의 2.4배).
        // CatapultSystem의 미니 투석기(버킷/팔이 전부 조밀하게 붙어 있다)에서 발사 직후 이 캐스트가
        // 투석기 자신의 구조물에 걸려 "착지"로 오판되고, `CatapultBucket.Update()`가 그 순간
        // `PlayerMover.ExternallyDriven`을 풀어버려 발사 속도(수평 성분)가 `PlayerMover.
        // DampWhenUncontrolled()`에 조용히 감쇠당하는 버그로 실측됐다(진단 로그로 확인 —
        // `CatapultArm.cs`/`CatapultBucket.cs`는 건드리지 않는다, 원인이 이 컴포넌트에 있었다).
        // Player_Collider(이 컴포넌트가 붙는 곳)는 Player_Root의 자식이라, PlayerShapeController가
        // Root에 적용하는 배율이 `transform.lossyScale`에 그대로 반영된다 — 그 배율만큼 캐스트
        // 반지름/거리를 함께 줄이면(Grown 상태는 늘어나면) 캐스트가 항상 "지금 이 몸 크기 기준"으로
        // 일관되게 반응한다. 스케일이 0/음수가 될 일은 없지만(PlayerShapeController.minScale=0.2가
        // 하한을 보장) 방어적으로 최소값을 둔다.
        float scale = Mathf.Max(0.01f, transform.lossyScale.y);
        float scaledRadius = groundCheckRadius * scale;
        float scaledDistance = groundCheckDistance * scale;

        // (2) 아래 방향 SphereCast 보조 판정. 자기 콜라이더는 무시하고, 위를 향한 면에 닿으면 접지.
        int hitCount = Physics.SphereCastNonAlloc(
            transform.position, scaledRadius, Vector3.down, hitBuffer,
            scaledDistance, ~0, QueryTriggerInteraction.Ignore);

        for (int i = 0; i < hitCount; i++)
        {
            if (System.Array.IndexOf(ownColliders, hitBuffer[i].collider) >= 0) continue;
            if (hitBuffer[i].normal.y > groundNormalThreshold)
            {
                lastGroundedTime = Time.time;
                GroundNormal = hitBuffer[i].normal;
                GroundCollider = hitBuffer[i].collider;
                GroundPoint = hitBuffer[i].point;
                Rigidbody groundRb = hitBuffer[i].collider.attachedRigidbody;
                GroundVelocity = groundRb != null ? PointVel(groundRb, hitBuffer[i].point) : Vector3.zero;
                return;
            }
        }
    }

    /// <summary>[멀티 프로토타입] 네트워크로 보간만 되는 발판(키네마틱 복사본)은 Rigidbody 속도가 0이라 몸이 안 실려 간다 — 속도를 따로 공급하는 훅. null이면 기존 동작 그대로.</summary>
    public static System.Func<Rigidbody, Vector3, Vector3?> PointVelocityOverride;

    private static Vector3 PointVel(Rigidbody rb, Vector3 point)
    {
        if (PointVelocityOverride != null)
        {
            Vector3? v = PointVelocityOverride(rb, point);
            if (v.HasValue) return v.Value;
        }
        // 키네마틱 발판은 MovePosition으로 움직여도 Rigidbody 속도가 0이다 — 자기 속도를 아는 발판(레일카)이 알려준다.
        if (rb.isKinematic && rb.TryGetComponent(out IMovingGround moving)) return moving.PointVelocity(point);
        return rb.GetPointVelocity(point);
    }

    // (1) 실제 충돌 접촉 기반 판정(정육면체/구는 이쪽이 주력, 정사면체는 보조).
    private void OnCollisionStay(Collision collision)
    {
        if (collision.gameObject.CompareTag("Player")) return;

        // collision.contacts는 호출마다 배열을 새로 할당한다 — 이 콜백은 접지 중인 플레이어마다
        // 매 물리 스텝 불리는 핫패스라 GetContact(i)/contactCount로 할당 없이 순회한다
        // (2026-09-29 점검에서 발견).
        int contactCount = collision.contactCount;
        for (int i = 0; i < contactCount; i++)
        {
            ContactPoint contact = collision.GetContact(i);
            if (contact.normal.y > groundNormalThreshold)
            {
                lastGroundedTime = Time.time;
                GroundNormal = contact.normal;
                GroundCollider = collision.collider;
                GroundPoint = contact.point;
                GroundVelocity = collision.rigidbody != null
                    ? PointVel(collision.rigidbody, contact.point)
                    : Vector3.zero;
                return;
            }
        }
    }
}

/// <summary>스스로 경로를 따라 움직이는 키네마틱 발판이 위에 선 도형에게 접촉점 속도를 알려준다(예: RailCart).</summary>
public interface IMovingGround
{
    Vector3 PointVelocity(Vector3 worldPoint);
}
