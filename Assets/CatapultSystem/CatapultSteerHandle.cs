using UnityEngine;

/// <summary>
/// 투석기의 조향 손잡이(구 전용) — "도킹 후 직접 조작" 방식. 이 컴포넌트는 손잡이(그립/고리)
/// 오브젝트가 아니라 **투석기 루트 자신**에 붙는다(`CatapultLoadController`/`Rigidbody`와 같은
/// 자리) — 물리 충돌이나 트리거를 하나도 다루지 않고, C키 도킹 상태머신과 조향 회전만 담당하는
/// 순수 스크립트다.
///
/// 개편 이력(라운드별로 무엇을 왜 바꿨는지)은 코드가 아니라 `CatapultSystem/CLAUDE.md`에 기록돼
/// 있다 — 이 요약은 "지금 코드가 왜 이렇게 동작하는가"만 담는다.
///
/// [**경고 — SpringJoint 기반 조향을 다시 시도하지 마라.**]
/// 이 파일은 원래 구가 손잡이를 물리적으로 밀거나(충돌) SpringJoint로 당기는 방식이었다. 12라운드에
/// 걸쳐 damper/spring 튜닝, `maxDistance` 재검산, `enableCollision`, 트리거 부착/해제 상태 관리,
/// 콜라이더 충돌 임펄스 튜닝을 모두 시도했지만 "구가 밀어도 투석기가 안 움직인다"는 증상이 매번
/// 다른 근본 원인(터널링·물리적 도달 불가·마찰·좁은 자유 구간의 폭력적 가속 등)으로 재현됐다 —
/// 진단 키(F9)로 "Rigidbody 자체는 힘/velocity에 정상 반응한다"는 것까지 확인했는데도 SpringJoint를
/// 거치면 매번 실패했다. 순수 콜라이더 충돌 방식(21차)도 시도했지만 씬에서 검증되기 전에 폐기됐다.
/// **지금 쓰는 "C로 도킹 후 직접 조작" 방식은 이 두 접근을 전부 버리고 나온 결론이다** — 물리
/// 조인트/충돌이 아니라 이 저장소가 이미 신뢰하는 세 패턴을 그대로 조합한다: `ThreadPinPlacer`의
/// 벽 부착(`isKinematic=true`로 완전 고정, 조인트 없음), `CatapultBucket`의 C키 탑승(거리 기반
/// 판정, 물리적 겹침 불필요), `Rigidbody.MoveRotation`(논카인매틱 Rigidbody 위에 얹는 스크립트
/// 회전). **다음에 조향을 또 손보게 되더라도 SpringJoint/충돌 기반으로 되돌아가지 마라** — 실패
/// 이력의 자세한 진단 과정은 `CatapultSystem/CLAUDE.md`에 그대로 남겨 뒀다.
///
/// [연결/해제 — 거리 기반 C키, 트리거/충돌 아님]
/// `CatapultLoadController.TryConnect()`/`CatapultBucket`의 C키 탑승과 정확히 같은 패턴 —
/// `Vector3.Distance(sphereBody.position, dockAnchor.position) &lt;= dockRange`를 C가 눌린 순간에만
/// 확인한다. `OnTriggerEnter` 자체가 필요 없어, 위 경고의 모든 물리/충돌 함정을 원천적으로 비껴간다.
///
/// [역할 게이트 — 구 전용]
/// 이 파일이 조향 전반에서 계속 써 온 `Kind == PlayerShapeStats.ShapeKind.Sphere` 게이트를 그대로
/// 쓴다. 도킹 범위 안에서 다른 도형이 C를 눌러도 조용히 반환한다(로그만 남기고 아무 일도 하지
/// 않는다 — `CatapultLoadController`가 정육면체를 거부하는 것과 같은 관례).
///
/// [도킹 시 하는 일]
/// - 구 `Rigidbody.isKinematic = true`(`ThreadPinPlacer`의 벽 부착과 같은 선택 — 조인트도 velocity
///   다툼도 없다).
/// - `dockAnchor`(고리 시각 장식의 중심, 로컬 스케일이 항상 (1,1,1)인 전용 오브젝트)에 부모화해
///   위치/회전을 스냅한다 — 투석기가 조향으로 돌 때 도킹된 구도 그 회전을 그대로 따라가야
///   "손잡이를 쥐고 함께 도는" 느낌이 난다(`CatapultBucket`이 탑승자를 `armPivot`에 부모화해 당김
///   회전을 따라가게 하는 것과 같은 이유). `dockAnchor`의 스케일이 항상 균일(1,1,1)이라
///   `CatapultBucket`이 겪은 "비균일 스케일 부모에 부모화하면 전단으로 스케일이 왜곡된다"는
///   함정을 애초에 피한다.
/// - 도킹 중엔 `Rigidbody.interpolation`도 `None`으로 끈다(`Undock()`에서 원래 값으로 복원) — 킨네마틱
///   Rigidbody가 `Interpolate` 모드인 채로 부모(dockAnchor) Transform 회전에 간접적으로 끌려가면
///   Unity의 보간 버퍼가 그 변화를 제대로 못 쫓아가 렌더링용 Transform이 실제 자세와 어긋나거나
///   지연될 수 있다(Unity 알려진 함정, `CatapultBucket`의 탑승자가 겪은 것과 같은 종류 — 회전량이
///   클수록 어긋남이 커진다). 가설 기반 수정이라 실측으로 완전히 검증되지는 않았다.
/// - `PlayerMover.ExternallyDriven = true`(`mover.enabled`는 절대 건드리지 않는다 — Tab 로스터를
///   깨는 것은 이 저장소의 하드룰이다, `Assets/CLAUDE.md` 참고).
/// - 구를 "링에 맞게" 확대한다 — `PlayerShapeController.SetGrowMultiplier`/`SetScaleState`
///   (2026-09-29 추가, ScalingSystem 교차 폴더 수정, 사용자 승인)를 쓴다. 전환 보간(`lerpSpeed`)은
///   `PlayerShapeController`가 스스로 처리하므로 여기서 새 스무딩 코드가 필요 없다. `growMultiplier`는
///   도킹 해제 후에도 원래 값으로 복원하지 않는다(사용자 확정 — `ScalePad` 등 다른 기믹과 공유하는
///   필드라, 씬에 두 기믹이 공존하면 영향을 줄 수 있다).
///   [2026-09-29 정정] 예전엔 `ToggleScale`(대칭 토글)을 도킹/해제 두 번 불렀다 — 이미 ScalePad로
///   Grown/Shrunk인 채 도킹하면 토글이 반대로 작동해 오히려 꺼지거나(Grown→Normal) 잃어버리는
///   (Shrunk→Grown→해제 시 Normal) 결함이 있었다(전 기믹 점검에서 발견). 지금은 도킹 전 상태를
///   저장했다가 `SetScaleState`(멱등)로 그대로 복원한다 — ScalingSystem에 메서드를 추가하지 않던
///   이전 방침은 유지할 수 없었다(대칭 토글로는 이 결함을 구조적으로 못 고친다).
///
/// [입력 게이트 — 도킹된 플레이어가 조작 대상이 아니면 다른 플레이어의 C/A/D를 무시]
/// `DreamThreadController`/`CatapultLoadController`가 이미 쓰는 패턴이다(2026-07-30 입력 게이트
/// 감사가 지적한 종류의 버그를 처음부터 만들지 않기 위함). 구가 도킹된 채 Tab으로 다른 플레이어에게
/// 조작권이 넘어간 동안(`dockedMover.IsControlled == false`), 다른 플레이어가 아무 데서나 C를 눌러도
/// 로그만 남기고 도킹을 풀거나 새로 걸지 않는다. `Input.GetAxis("Horizontal")`은 전역 축이라 C키
/// 게이트만으로는 부족하다 — 조향 입력을 읽는 지점에도 `dockedMover.IsControlled`를 함께 확인해야
/// "지금 실제로 이 구를 조작 중"일 때만 반응한다(그렇지 않으면 파킹된 도킹 세션에도 다른 플레이어의
/// A/D가 새어 들어와 투석기가 제멋대로 돈다).
///
/// [다중 투석기 안전장치 — 가장 가까운 것에만 도킹]
/// `CatapultLoadController.IsNearestCatapult`/`CatapultBucket.IsNearestBucket`과 같은 아이디어를
/// 이 컴포넌트에도 새로 구현했다(공유 헬퍼로 리팩터링하지 않는다 — 이 저장소의 관례상 작은 패턴은
/// 컴포넌트마다 각자 복제한다, `CatapultLoadController.cs` 상단 주석 참고).
///
/// [조향 — 요(Y) 회전만, 스폰 시점 방향 기준 ±steerYawRange]
/// 도킹돼 있는 동안 `Input.GetAxis("Horizontal")`(플레이어가 평소 이동에 쓰는 것과 같은 전역 축 —
/// `ExternallyDriven=true`가 `PlayerMover`의 이 값 처리를 막아 주므로 여기서 재사용해도 안전하다)를
/// 매 프레임 읽어 `Update()`에 캐시하고, 실제 회전 대입은 `FixedUpdate()`에서
/// `Rigidbody.MoveRotation`으로 한다 — 물리 스텝에 반영되는 값이라 프레임레이트와 무관하게
/// 일관되려면 고정 타임스텝에서 처리해야 한다. `baseYaw`(스폰 시점 요, "링이 있는 방향")는
/// `Awake()`에서 한 번만 캡처한다. 매 스텝 `Mathf.DeltaAngle(baseYaw, candidateYaw)`로 부호 있는
/// 오프셋을 구해 `[-steerYawRange, +steerYawRange]`로 클램프한 뒤 `baseYaw + clampedOffset`을 다시
/// 대입한다 — 원시 오일러 각도를 그대로 `Mathf.Clamp`하면 0°/360° 경계에서 랩어라운드 버그가 나므로
/// `DeltaAngle`이 반드시 필요하다. 전후 이동은 없다(사용자 확정 — 회전만) — 위치는 기존 루트
/// Rigidbody 물리(중력/접지)에 완전히 맡긴다.
/// **목표 요는 `rootBody.rotation`(물리 시뮬레이션 결과)에서 다시 읽지 않는다.** 매 스텝
/// `rootBody.rotation.eulerAngles.y`를 다음 목표의 기준으로 삼으면, 입력이 0이어도 이 값은 바퀴
/// 접지 노이즈 등으로 미세하게 계속 드리프트할 수 있고 스크립트가 그 드리프트를 매 스텝 "새 목표"로
/// 그대로 재확인해 버려 도킹된 채 정지해 있어도 서서히 회전하는 버그가 난다(드리프트가 교정되지
/// 않고 매 스텝 앞으로 전달된다). 대신 `dockedYawOffset`(`baseYaw` 기준 오프셋, 항상
/// `[-steerYawRange, +steerYawRange]`로 클램프된 채 스크립트 자신이 들고 있다)이 유일한 진실이다 —
/// 매 스텝 이 필드에만 입력을 누적하고, `rootBody.rotation`은 다음 계산의 입력으로 두 번 다시 읽지
/// 않는다. `Dock()` 순간에는 그 시점의 실제 요(이전 도킹 세션에서 남은 회전이 있을 수 있다)로
/// `dockedYawOffset`을 한 번 초기화해 도킹 스냅 때 시각적으로 튀지 않게 한다. 도킹 중에는 매
/// `FixedUpdate`마다 `rootBody.angularVelocity`도 `Vector3.zero`로 강제한다 — `MoveRotation`이 그
/// 프레임의 목표 자세를 정확히 대입해도, 논카인매틱 Rigidbody에 남아 있는 시뮬레이션 각속도가 같은
/// 스텝 안에서 다음 프레임의 실제 자세를 살짝 더 밀 수 있기 때문이다(Unity가 `MoveRotation`과
/// 시뮬레이션 적분을 같은 스텝에 함께 적용한다) — 도킹은 회전의 소유권을 스크립트에 완전히 넘기는
/// 것이므로, 물리 엔진이 만든 잔여 토크가 다음 스텝까지 살아남을 여지를 아예 남기지 않는다.
/// `dockedBody != null`일 때만 이 강제 리셋을 하고, 도킹된 사람이 없을 때는 `angularVelocity`를
/// 전혀 건드리지 않는다 — 아무도 조향하지 않는 동안의 기존 물리 거동(충돌·안착 등)은 그대로 유지한다.
///
/// [해제 — 자동 이탈 없음]
/// 도킹된 플레이어가 다시 C를 누르면 링크 시의 모든 단계를 역순으로 되돌린다 —
/// `SetScaleState(preDockScaleState)`로 도킹 전 크기(Normal/Grown/Shrunk)를 그대로 복원하고
/// (2026-09-29 정정 — 예전 `ToggleScale` 방식은 도킹 전 상태를 몰라 잘못 복원했다), `isKinematic =
/// false`, `mover.ExternallyDriven = false`. **자동 "튕겨나가기"는 없다
/// (사용자 명시적 확정)** — 구는 현재(도킹된, 확대된) 위치에서 그대로 다시 조작 가능해질 뿐이고,
/// 걸어/뛰어 나가는 것은 플레이어 몫이다.
/// </summary>
public class CatapultSteerHandle : MonoBehaviour, IInteractionProvider, IMpSynced, IMpEventSink
{
    [Header("도킹 대상 (구 전용)")]
    [Tooltip("도킹 지점 — 고리 시각 장식의 중심(또는 그 안의 빈 자식). CatapultMenuItem이 자동으로 " +
             "연결한다. 로컬 스케일이 항상 (1,1,1)이어야 한다 — 아니면 도킹된 구가 부모화 시 " +
             "전단으로 왜곡된다(CatapultBucket이 겪은 함정과 같음).")]
    public Transform dockAnchor;

    [Tooltip("투석기 루트의 Rigidbody. 조향 회전(MoveRotation)의 대상이자 baseYaw(스폰 시점 방향)의 " +
             "기준이다. CatapultArm.aimRoot와 같은 방식으로 CatapultMenuItem이 연결한다.")]
    public Rigidbody rootBody;

    [Header("도킹 판정 [TBD, 임시값]")]
    [Tooltip("구가 C를 눌러 도킹을 시도할 수 있는 dockAnchor 기준 최대 거리.")]
    public float dockRange = 1.2f;

    [Header("도킹 시 크기 확대 [TBD, 임시값]")]
    [Tooltip("도킹 시 구를 '링에 맞게' 키울지 여부(2026-08-31 신규). 미니 투석기처럼 링 자체가 " +
             "작게 지어진 경우 확대 연출이 오히려 어색해 끌 수 있다 — 기본 true(기존 손수레형/ " +
             "Sling 투석기와 동일한 동작을 유지). `MiniCatapultMenuItem`이 미니 투석기의 조향 " +
             "손잡이에서만 false로 세팅한다.")]
    public bool growOnDock = true;

    [Tooltip("도킹한 구를 '링에 맞게' 키우는 배율(growOnDock이 true일 때만 쓰인다). " +
             "PlayerShapeController.growMultiplier에 이 값을 " +
             "대입한 뒤 ToggleScale(Grown)을 호출한다 — growMultiplier는 ScalePad 등 다른 기믹과도 " +
             "공유하는 필드라, 도킹 중 이 값으로 덮어써진다(해제 후에도 원래 값으로 복원하지 " +
             "않는다 — 스펙 확정, 문제가 되면 CatapultSystem/CLAUDE.md TBD 참고).")]
    public float dockedScaleMultiplier = 1.5f;

    [Header("조향 회전 [TBD, 임시값]")]
    [Tooltip("스폰 시점 방향(링이 있는 방향) 기준 좌우 최대 회전각(도). Mathf.DeltaAngle로 계산해 " +
             "0/360도 랩어라운드를 피한다.")]
    public float steerYawRange = 100f;

    [Tooltip("조향 회전 속도(도/초).")]
    public float steerRotateSpeed = 90f;

    private float baseYaw;
    private float pendingHorizontal;
    // `baseYaw` 기준 오프셋(항상 [-steerYawRange, +steerYawRange] 안). 조향 요 회전의 유일한
    // 진실이다 — `rootBody.rotation`을 다음 계산의 입력으로 다시 읽지 않는다(클래스 상단 "조향"
    // 주석 참고, 드리프트 되먹임 방지).
    private float dockedYawOffset;

    private Rigidbody dockedBody;
    private PlayerMover dockedMover;
    private PlayerShapeController dockedShapeController;
    // 도킹 전 크기 상태(Normal/Grown/Shrunk). ToggleScale은 대칭 토글이라 "이미 커진/작아진 채
    // 도킹"하면 두 번째 토글(해제)이 엉뚱한 상태로 튄다(2026-09-29 점검에서 발견 — ScalePad로 이미
    // Grown인 채 도킹하면 오히려 Normal로 꺼지고, Shrunk인 채 도킹하면 해제 후 Shrunk를 잃는다).
    // SetScaleState(멱등, PlayerShapeController 2026-09-29 추가)로 대체해 이 문제를 없앴다.
    private PlayerShapeController.EScaleState preDockScaleState;
    private Transform dockedOriginalParent;
    // 도킹 중 보간을 끈다(CatapultBucket.occupantOriginalInterpolation과 같은 이유·패턴, 클래스
    // 상단 "도킹 시 하는 일" 주석 참고). Undock()에서 원래 값으로 되돌린다.
    private RigidbodyInterpolation dockedOriginalInterpolation;

    void Awake()
    {
        if (rootBody != null) baseYaw = rootBody.rotation.eulerAngles.y;
        if (rootBody != null) MpBodySync.Ensure(rootBody); // [멀티 M4 B1] 투석기 몸체 자세는 서버가 돌리고 참가자 PC는 따라간다
        mpId = MpSync.Register(this);
    }

    // ── [멀티 M4 B1] 도킹(구를 조향석에 붙임)은 구 주인 PC가 자기 몸에 한다. 몸체 회전은 서버가 하므로 좌우 입력을 서버로 보낸다:
    // 이벤트 0 = 도킹, 1 = 해제, 2 = 좌우 입력(data.x, 20Hz). arg = 구 몸 ID. 서버는 도킹한 몸 ID+1을 채널 0으로 알려
    // 다른 PC가 "이미 도킹됨"을 안다.
    private uint mpId;
    private float mpDockedBody;      // 도킹 중인 몸 ID+1(서버: 다른 PC의 구 / 참가자: 서버가 알린 값)
    private float mpRemoteHorizontal;
    private float mpRemoteHorizontalAt;
    private float mpNextSteerSend;

    void OnDestroy() => MpSync.Unregister(mpId, this);

    public void OnMpValue(int channel, float value) { if (channel == 0) mpDockedBody = value; }

    public void OnMpEvent(int kind, Vector3 data, uint arg)
    {
        if (!MpSync.IsServer || !MpSync.SenderOwnsBody(arg)) return;
        float body = arg + 1f;
        if (kind == 0 && dockedBody == null && mpDockedBody <= 0f)
        {
            mpDockedBody = body;
            if (rootBody != null)
                dockedYawOffset = Mathf.Clamp(Mathf.DeltaAngle(baseYaw, rootBody.rotation.eulerAngles.y), -steerYawRange, steerYawRange);
        }
        else if (kind == 1 && Mathf.Approximately(mpDockedBody, body)) { mpDockedBody = 0f; mpRemoteHorizontal = 0f; }
        else if (kind == 2 && Mathf.Approximately(mpDockedBody, body))
        {
            mpRemoteHorizontal = float.IsFinite(data.x) ? Mathf.Clamp(data.x, -1f, 1f) : 0f;
            mpRemoteHorizontalAt = Time.time;
        }
        MpSync.Publish(mpId, 0, mpDockedBody);
    }

    private static uint BodyIdOf(Rigidbody body)
    {
        var no = body != null ? body.GetComponentInParent<Unity.Netcode.NetworkObject>() : null;
        return no != null ? (uint)no.NetworkObjectId : 0u;
    }

    // 다른 PC의 구가 도킹해 있는가(내 PC에서는 그 몸을 직접 들고 있지 않다)
    private bool RemoteDocked => dockedBody == null && MpSync.Active && mpDockedBody > 0f;

    private System.Action onInteract;

    void OnEnable()
    {
        InteractionController.Register(this);
        RespawnController.ReleaseHoldRequested += HandleReleaseHold;
    }

    void OnDisable()
    {
        InteractionController.Unregister(this);
        RespawnController.ReleaseHoldRequested -= HandleReleaseHold;
        // 비활성화로 갱신이 멈추면 도킹된 몸이 isKinematic+ExternallyDriven인 채 영구히 남는다(2026-10-10 점검).
        if (dockedMover != null) Undock();
    }

    // 복귀가 도킹된 구를 지목하면 순간이동 전에 스스로 해제한다(2026-10-10 B안, docs/PRD/Respawn.md §310).
    // 도킹은 isKinematic+ExternallyDriven이라 이 훅이 없으면 위험 피격 복귀가 거절된다.
    private void HandleReleaseHold(PlayerMover mover)
    {
        if (dockedMover != null && dockedMover == mover) Undock();
    }

    // 키를 직접 읽지 않는다 — 도킹 중인 구에게는 해제(붙잡힌 상태에서도 허용), 그 외엔 구가 범위 안일 때
    // 도킹을 E 탭 액션으로 올린다. 다른 플레이어가 도킹 중이면 회색 사유로 막는다(키맵 통합안 §2-1).
    public void CollectActions(System.Collections.Generic.List<InteractionAction> into)
    {
        PlayerMover mover = InteractionController.Controlled;
        if (mover == null) return;
        onInteract ??= HandleDockInput;

        if (dockedBody != null)
        {
            if (dockedMover == mover)
            {
                into.Add(new InteractionAction
                {
                    channel = InteractionChannel.Hand, trigger = InteractionTrigger.Tap,
                    verb = "조향석 해제", enabled = true,
                    priority = InteractionPriority.StateOwner, distance = 0f, execute = onInteract,
                    allowWhenGripped = true,
                });
            }
            else if (dockAnchor != null && Vector3.Distance(mover.transform.position, dockAnchor.position) <= dockRange)
            {
                into.Add(new InteractionAction
                {
                    channel = InteractionChannel.Hand, trigger = InteractionTrigger.Tap,
                    verb = "조향석 도킹", enabled = false,
                    reason = MpSync.Active ? "다른 플레이어가 조향석에 도킹되어 있습니다."
                        : "다른 플레이어가 조향석에 도킹되어 있습니다 — Tab으로 그 플레이어를 조작해 해제하세요.",
                    priority = InteractionPriority.Panel, distance = 0f, execute = onInteract,
                });
            }
            return;
        }

        if (dockAnchor == null || rootBody == null) return;
        PlayerShapeIdentity identity = mover.GetComponent<PlayerShapeIdentity>();
        if (identity == null || identity.Kind != PlayerShapeStats.ShapeKind.Sphere) return;
        Rigidbody body = mover.GetComponent<Rigidbody>();
        if (body == null) return;

        float d = Vector3.Distance(body.position, dockAnchor.position);
        if (d > dockRange) return;
        into.Add(new InteractionAction
        {
            channel = InteractionChannel.Hand, trigger = InteractionTrigger.Tap,
            verb = "조향석 도킹", enabled = !RemoteDocked,
            reason = RemoteDocked ? "다른 플레이어가 조향석에 도킹되어 있습니다." : null,
            priority = InteractionPriority.Panel, distance = d, execute = onInteract,
        });
    }

    void Update()
    {
        // 입력은 여기서 읽고, 실제 회전 대입은 FixedUpdate에서 한다(클래스 상단 "조향" 주석 참고).
        // `dockedBody != null`만으로는 부족하다 — Input.GetAxis("Horizontal")은 전역 축이라, 도킹된
        // 구가 Tab으로 파킹된 동안 다른 플레이어가 A/D를 눌러도 그 값이 그대로 여기 들어와 투석기가
        // 제멋대로 돈다 — `dockedMover.IsControlled`까지 함께 확인해야 "지금 실제로 이 구를 조작
        // 중"일 때만 반응한다(HandleDockInput의 C키 게이트가 이미 쓰는 것과 같은 조건, 클래스 상단
        // "입력 게이트" 주석 참고).
        pendingHorizontal = (dockedBody != null && dockedMover != null && dockedMover.IsControlled && !dockedMover.InputLocked)
            ? Input.GetAxis("Horizontal") : 0f;

        // 참가자 PC: 몸체는 서버가 돌리므로 입력을 서버로 보낸다(도킹 중에만, 20Hz)
        if (MpSync.IsClient && dockedBody != null && Time.time >= mpNextSteerSend)
        {
            mpNextSteerSend = Time.time + 0.05f;
            MpSync.SendEvent(mpId, 2, new Vector3(pendingHorizontal, 0f, 0f), BodyIdOf(dockedBody));
        }
        // 서버: 다른 PC의 구가 도킹해 있으면 그 입력을 쓴다(입력이 끊기면 0 — 끊김·파괴로 멈춘 입력이 계속 돌리지 않게)
        if (MpSync.IsServer && dockedBody == null && mpDockedBody > 0f)
        {
            var nm = Unity.Netcode.NetworkManager.Singleton;
            if (nm != null && !nm.SpawnManager.SpawnedObjects.ContainsKey((ulong)(mpDockedBody - 1f)))
            {
                mpDockedBody = 0f; // 도킹한 채 끊김
                MpSync.Publish(mpId, 0, 0f);
            }
            pendingHorizontal = Time.time - mpRemoteHorizontalAt < 0.3f ? mpRemoteHorizontal : 0f;
        }
    }

    void FixedUpdate()
    {
        if (MpSync.IsClient) return; // 몸체 회전은 서버가 하고 MpBodySync가 전한다
        if (rootBody == null || (dockedBody == null && !(MpSync.IsServer && mpDockedBody > 0f))) return;

        // `rootBody.rotation`을 다시 읽지 않는다. 이번 스텝의 델타를 스크립트가 이미 들고 있는
        // `dockedYawOffset`(baseYaw 기준, 클램프됨)에만 누적한다 — 물리 시뮬레이션이 만든 드리프트가
        // 다음 목표로 되먹임되는 경로 자체를 없앤다(클래스 상단 "조향" 주석 참고).
        dockedYawOffset = Mathf.Clamp(
            dockedYawOffset + pendingHorizontal * steerRotateSpeed * Time.fixedDeltaTime,
            -steerYawRange, steerYawRange);
        rootBody.MoveRotation(Quaternion.Euler(0f, baseYaw + dockedYawOffset, 0f));

        // 도킹 중엔 회전을 스크립트가 전적으로 소유한다 — 논카인매틱 Rigidbody에 남은 시뮬레이션
        // 각속도(바퀴 접지 노이즈 등)가 이번 MoveRotation과 같은 스텝에 함께 적분돼 다음 프레임의
        // 자세를 살짝 더 미는 것을 막는다(위 "조향" 주석 참고). 아무도 도킹하지 않았을 때는 이 줄
        // 자체가 실행되지 않으므로(위 조기 반환) 기존 물리 거동을 그대로 둔다.
        rootBody.angularVelocity = Vector3.zero;
    }

    private void HandleDockInput()
    {
        if (RemoteDocked) return; // 다른 PC의 구가 도킹 중
        if (dockedBody != null)
        {
            // 입력 게이트(DreamThreadController/CatapultLoadController와 같은 패턴, 클래스 상단
            // "입력 게이트" 주석 참고) — 도킹된 플레이어가 지금 조작 대상이 아니면(Tab으로 파킹)
            // 다른 플레이어의 C가 새어 들어와도 무시한다. TryDock으로 흘려보내면 파킹된 플레이어의
            // 참조가 새 플레이어로 덮여 영구히 추적에서 사라진다.
            if (dockedMover != null && !dockedMover.IsControlled)
            {
                Debug.Log("[Catapult] 다른 플레이어가 조향석에 도킹되어 있습니다 — Tab으로 그 " +
                          "플레이어를 조작해 C로 해제하세요(동시 1인 도킹).");
                return;
            }
            Undock();
            return;
        }

        TryDock();
    }

    private void TryDock()
    {
        if (dockAnchor == null || rootBody == null) return;

        PlayerMover mover = FindControlledPlayer();
        if (mover == null)
        {
            Debug.Log("[Catapult] 조작 중인 플레이어를 찾지 못했습니다.");
            return;
        }

        // 조향석은 구 전용 — 나머지 도형은 조용히 무시한다(로그만, CatapultLoadController의
        // 정육면체 거부와 같은 관례).
        PlayerShapeIdentity identity = mover.GetComponent<PlayerShapeIdentity>();
        if (identity == null || identity.Kind != PlayerShapeStats.ShapeKind.Sphere)
        {
            Debug.Log("[Catapult] 조향석은 구 전용입니다.");
            return;
        }

        Rigidbody body = mover.GetComponent<Rigidbody>();
        if (body == null) return;

        // 이미 다른 기믹이 붙잡고 있는 몸이면 도킹시키지 않는다(2026-09-29 점검에서 발견).
        if (mover.ExternallyDriven || body.isKinematic)
        {
            Debug.Log("[Catapult] 이미 다른 기믹이 이 구를 붙잡고 있어 도킹할 수 없습니다.");
            return;
        }

        float myDistance = Vector3.Distance(body.position, dockAnchor.position);
        if (myDistance > dockRange)
        {
            Debug.Log("[Catapult] 조향석 범위 밖입니다.");
            return;
        }

        // 범위가 겹치는 투석기가 여럿이면 가장 가까운 것에만 도킹한다 — CatapultLoadController.
        // IsNearestCatapult와 같은 이유(C는 전역 키라 모든 인스턴스가 같은 프레임에 독립적으로 반응).
        if (!IsNearestSteerHandle(body.position, myDistance)) return;

        Dock(mover, body, identity);
    }

    private void Dock(PlayerMover mover, Rigidbody body, PlayerShapeIdentity identity)
    {
        dockedMover = mover;
        dockedBody = body;
        dockedShapeController = identity.GetComponent<PlayerShapeController>();
        dockedOriginalParent = body.transform.parent;

        // 도킹 순간의 실제 요(이전 도킹 세션에서 남은 회전이 있을 수 있다)로 dockedYawOffset을
        // 초기화한다. 그래야 회전 소유권을 스크립트로 넘기는 순간 투석기가 시각적으로 튀지 않는다
        // (클래스 상단 "조향" 주석 참고).
        dockedYawOffset = Mathf.Clamp(
            Mathf.DeltaAngle(baseYaw, rootBody.rotation.eulerAngles.y), -steerYawRange, steerYawRange);

        body.isKinematic = true; // ThreadPinPlacer의 벽 부착과 같은 선택 — 조인트도 velocity 다툼도 없다.

        // 탑승 중엔 보간을 끈다(CatapultBucket.Board()와 같은 이유, 클래스 상단 "도킹 시 하는 일"
        // 주석 참고). Undock()에서 원래 값으로 되돌린다.
        dockedOriginalInterpolation = body.interpolation;
        body.interpolation = RigidbodyInterpolation.None;

        // dockAnchor에 부모화해 위치/회전을 스냅한다 — 조향으로 투석기 루트가 돌 때 도킹된 구가
        // 그 회전을 그대로 따라가야 "손잡이를 쥐고 함께 도는" 느낌이 난다(클래스 상단 "도킹 시
        // 하는 일" 주석 참고).
        body.transform.SetParent(dockAnchor, false);
        body.transform.localPosition = Vector3.zero;
        body.transform.localRotation = Quaternion.identity;

        mover.ExternallyDriven = true; // mover.enabled는 절대 건드리지 않는다(Tab 로스터 보존, 하드룰).
        if (MpSync.IsClient) MpSync.SendEvent(mpId, 0, Vector3.zero, BodyIdOf(body));
        else if (MpSync.IsServer) MpSync.Publish(mpId, 0, BodyIdOf(body) + 1f);

        // ScalingSystem 파일은 SetScaleState/SetGrowMultiplier(2026-09-29 추가, 사용자 승인 하
        // 교차 폴더 수정)만 호출한다 — growMultiplier가 공유 필드라는 사실도, "해제 후 원래 값으로
        // 되돌리지 않는다"는 기존 확정 방침(위 클래스 주석 §22차 개편 참고)도 그대로다.
        // growOnDock=false(미니 투석기)면 이 블록을 통째로 건너뛴다 — Undock()도 같은 조건으로
        // 막아야 한다.
        //
        // [2026-09-29 정정] 예전엔 ToggleScale(대칭 토글)을 도킹/해제 두 번 불렀다 — 이미 ScalePad로
        // Grown인 채 도킹하면 두 번째 "토글"로 오인돼 오히려 Normal로 꺼지고, Shrunk인 채 도킹하면
        // Grown으로 덮어써진 뒤 해제 시 Shrunk를 되찾지 못하고 Normal이 됐다(전 기믹 점검에서 발견).
        // 이제 도킹 전 상태(preDockScaleState)를 저장해 뒀다가 해제 시 그대로 복원한다 — SetScaleState는
        // 멱등(이미 그 상태면 무동작)이라 "몇 번 불렀는가"에 결과가 좌우되지 않는다.
        if (growOnDock && dockedShapeController != null)
        {
            preDockScaleState = dockedShapeController.CurrentState;
            dockedShapeController.SetGrowMultiplier(dockedScaleMultiplier);
            dockedShapeController.SetScaleState(PlayerShapeController.EScaleState.Grown);
        }

        Debug.Log("[Catapult] 구가 조향석에 도킹했습니다. 좌우 이동 입력으로 투석기를 조향하세요(다시 C로 해제).");
    }

    private void Undock()
    {
        // Dock()과 같은 growOnDock 조건이어야 한다.
        if (growOnDock && dockedShapeController != null)
        {
            // 도킹 전 크기로 정확히 되돌린다(ScalePad로 이미 Grown/Shrunk였던 상태도 보존) —
            // growMultiplier 자체는 되돌리지 않는다(기존 확정 방침, 위 참고).
            dockedShapeController.SetScaleState(preDockScaleState);
        }

        if (dockedBody != null)
        {
            // 현재(도킹된, 확대된) 위치를 그대로 유지한 채 부모만 되돌린다 — 자동 이탈 없음(사용자
            // 명시적 확정, 클래스 상단 "해제" 주석 참고).
            dockedBody.transform.SetParent(dockedOriginalParent, true);
            MpSync.RestoreBodyRoot(dockedBody.gameObject);
            dockedBody.isKinematic = false;
            if (MpSync.IsClient) MpSync.SendEvent(mpId, 1, Vector3.zero, BodyIdOf(dockedBody));
            else if (MpSync.IsServer) MpSync.Publish(mpId, 0, 0f);
            // 도킹 중 꺼뒀던 보간을 해제 즉시 원래 값으로 되돌린다(CatapultBucket.ConsumeOccupant()
            // 와 같은 이유 — 해제 후엔 다시 비킨네마틱 실제 물리로 움직이므로 시각적 떨림 방지가
            // 필요하다).
            dockedBody.interpolation = dockedOriginalInterpolation;
        }

        if (dockedMover != null) dockedMover.ExternallyDriven = false;

        Debug.Log("[Catapult] 구가 조향석에서 해제됐습니다.");

        dockedBody = null;
        dockedMover = null;
        dockedShapeController = null;
        dockedOriginalParent = null;
        pendingHorizontal = 0f;
    }

    // 범위 안에 있는 다른 조향 손잡이 중 이 손잡이보다 가까운 것(또는 정확히 같은 거리라면
    // InstanceID가 더 작은 것)이 있으면 false를 반환해 도킹을 양보한다.
    private bool IsNearestSteerHandle(Vector3 playerPosition, float myDistance)
    {
        foreach (CatapultSteerHandle other in FindObjectsByType<CatapultSteerHandle>(FindObjectsSortMode.None))
        {
            if (other == this || other.dockAnchor == null) continue;

            float otherDistance = Vector3.Distance(playerPosition, other.dockAnchor.position);
            if (otherDistance > other.dockRange) continue;

            if (otherDistance < myDistance) return false;
            if (otherDistance == myDistance && other.GetInstanceID() < GetInstanceID()) return false;
        }
        return true;
    }

    private static PlayerMover FindControlledPlayer()
    {
        foreach (PlayerMover m in Object.FindObjectsByType<PlayerMover>(FindObjectsSortMode.None))
            if (m.IsControlled) return m;
        return null;
    }
}
