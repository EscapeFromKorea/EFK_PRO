using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// 리스폰(공용 안전망) 컨트롤러 — 씬에 하나. 낙사·소프트락을 "실패 처리"가 아니라 흐름을 끊지 않는
/// 복귀로 되돌린다. <b>연출은 두 가지, 발동은 셋이다 — 발동 사유가 연출을 고른다.</b>
///
/// - <b>킬 라인 → 낙하 리스폰</b>: killY 아래에 outOfBoundsSeconds 이상 머무르면, 체크포인트 구역
///   상단(+dropExtraHeight)으로 순간이동시킨 뒤 중력으로 자연 낙하시킨다. 암전도 페이드도 없어
///   화면상으로는 "하늘에서 다시 떨어져 내려온 것"으로 보인다 — <b>떨어져서 죽었으니 떨어져서
///   돌아온다.</b> 장외의 기본 판정을 트리거 볼륨이 아니라 <b>높이 한 줄</b>로 두는 이유: 볼륨은
///   맵이 넓어질 때마다 늘려야 하고 빠뜨린 빈틈에 떨어진 플레이어는 영영 리스폰되지 않는다(구멍 난
///   안전망은 없는 것보다 나쁘다).
/// - <b>장외 볼륨(OutOfBoundsVolume) → 페이드 리스폰</b>: 볼륨은 낙하와 무관한 상황을 덮는다(맵
///   옆으로 튕겨나가 같은 높이에 뜸, 지형 틈에 낀 채 안 떨어짐). 그런 자리에서 "하늘에서 다시
///   떨어지는" 연출은 사유와 어긋나므로, 그 자리에서 흐려져 사라지고 체크포인트 바닥에 나타난다.
/// - <b>수동 R / 외부 호출(낙석 피격 등) → 페이드 리스폰</b>: 조작 중인 도형이 그 자리에서 흐려져
///   사라지고 체크포인트 바닥 위에서 나타난다. R에 대기 시간이 없는 이유는 수동 입력 자체가 확정
///   의사표시라서다. 지형에 끼거나 되돌릴 수 없는 협동 배치를 만들었을 때의 소프트락 방지 장치이기도 하다.
///
/// [순간이동하면 카메라도 같은 프레임에 스냅한다]
/// PlayerFollowCamera는 SmoothDamp로 따라오므로, 그냥 옮기면 카메라가 옛 위치에서 복귀 지점까지
/// 화면을 가로질러 날아간다 — 플레이어가 보는 것이 "돌아간 결과"가 아니라 "이동하는 과정"이 된다.
/// PlayerFollowCamera.SnapToTarget()으로 보간 상태까지 지운다(PlayerSystem에 순수 추가, 허가받음).
///
/// 카운터와 체크포인트를 이 컴포넌트가 소유한다. 씬에 하나뿐이므로 "세 도형 공유"가 구조적으로
/// 보장되고(도형별 카운터를 합산하는 구조를 만들지 않는다), 이 게임의 실패는 개인이 아니라 팀
/// 단위라는 전제와도 맞는다.
///
/// [플레이어에 상시 컴포넌트를 심지 않는다]
/// 리스폰 수신자를 플레이어에 붙이려면 PlayerSystem의 생성 메뉴를 고쳐야 해 교차 폴더 하드룰에
/// 걸린다. DreamThreadController가 검증한 회피 구조(씬 컨트롤러가 읽기 + 런타임 플래그 토글만)를
/// 그대로 따른다. 여기서는 카운터·체크포인트가 원래 공유 상태라 컨트롤러 소유가 더 자연스럽다.
///
/// [조작 차단 = PlayerMover.ExternallyDriven]
/// mover.enabled를 끄면 PlayerControlSwitcher 로스터에서 빠져 Tab 순환이 깨진다(실타래 Phase 1에서
/// 이미 치른 부채). 점프는 따로 막지 않는다 — 낙하 중엔 비접지, 페이드 중엔 isKinematic이라
/// 구조적으로 성립하지 않는다. 유일하게 뚫리던 경로는 부스트라 순간이동 시 CancelBoost()를 부른다.
///
/// [SectionRespawn 확장 — 구간별 개인 복귀 (docs/PRD/SectionRespawn.md)]
/// RespawnPlayer(GameObject, SectionSafePoint) 오버로드가 지정된 구간 목적지로 보낸다. 공용
/// 체크포인트(위 문단)로 보내는 기존 경로와 연출·안전 로직을 100% 공유하고, 목적지 조회와 점유
/// 검사만 다르다 — SectionHitCounter가 임계 피격에서 이 오버로드를 발화한다.
/// </summary>
public class RespawnController : MonoBehaviour, IMpEventSink
{
    [Header("킬 라인 (장외 판정 — 항상 켜져 있는 바닥)")]
    [Tooltip("이 높이 아래에 머무르면 장외로 본다. 맵 최저 지형보다 충분히 아래(권장 -30 이하)에 " +
             "둬라 — 라인이 지형에 가까우면 낮은 발판에서 잠깐 벗어난 것만으로 체류 카운트가 시작된다. " +
             "씬 뷰에 붉은 기즈모 평면으로 그려진다. 맵 옆으로 튕겨나가는 경우처럼 이 라인이 못 잡는 " +
             "구역은 OutOfBoundsVolume(Tools > Respawn > Create Respawn Scale)을 따로 놓아 더한다 — " +
             "볼륨은 라인을 대체하지 않는다(빠뜨린 빈틈이 곧 영구 미복귀라, 무조건 덮는 바닥이 있어야 한다).")]
    public float killY = -30f;

    [Tooltip("장외(킬 라인 아래 또는 장외 볼륨 안)에 이 시간(초) 이상 머무르면 낙하 리스폰이 " +
             "발동한다. 즉시 되돌리면 아슬아슬한 점프가 성공 직전에 취소되고, 너무 길면 허공에서 기다린다.")]
    public float outOfBoundsSeconds = 3f;

    [Tooltip("씬 뷰에 그릴 킬 라인 평면의 한 변 길이(Unit). 표시 전용 — 판정은 무한 평면이다.")]
    public float killLineGizmoSize = 100f;

    [Header("낙하 리스폰 (자동 — 킬 라인)")]
    [Tooltip("낙하 시작 지점을 체크포인트 구역 상단보다 이만큼 더 위로 올린다(Unit). 구역 높이만으로는 " +
             "낙하가 짧아 '툭 떨어뜨린' 느낌이 나기 때문인데, 구역을 늘리는 대신 이 값으로 올린다 — " +
             "구역 크기는 체크포인트 판정 범위이기도 해서 연출 길이 때문에 키우면 엉뚱한 곳에서 저장된다. " +
             "★ 이 높이에 천장 지형이 있으면 그 안에서 스폰한다(기즈모의 하늘색 구가 실제 시작점이다).")]
    public float dropExtraHeight = 10f;

    [Tooltip("장외로 떨어지던 낙하 속도를 복귀 지점에서도 이어서 유지한다(U/s 상한). 0이면 정지 상태에서 " +
             "새로 낙하한다. 순간이동으로 속도가 0이 되면 '떨어지던 흐름이 끊기고 다시 떨어뜨려진' 것으로 " +
             "보이는데, 이어 주면 화면이 끊기지 않는다. 수평 속도는 이어받지 않는다 — 그러면 복귀 지점 밖으로 " +
             "날아가 그대로 다시 장외가 되는 리스폰 루프가 된다(속도를 0으로 지우던 원래 이유). " +
             "★ 상한이 필요한 이유: 킬 라인 아래에서 3초를 세는 동안 무저항 낙하가 30 U/s를 넘어서, " +
             "그대로 이어받으면 물리 스텝당 0.6 U 이상 이동해 얇은 바닥을 뚫고 지나간다(Discrete 충돌 판정). " +
             "기본 15는 자유낙하 체감(약 10 U/s)보다 빠르면서 스텝당 0.3 U라 안전한 값이다.")]
    public float maxCarriedFallSpeed = 15f;

    [Tooltip("착지를 못 잡았을 때(체크포인트 바닥이 사라진 경우 등) 조작을 강제로 되돌려 주는 시간(초). " +
             "이 안전망이 없으면 조작 불능으로 영구히 남는다. 위 dropExtraHeight를 크게 올렸으면 " +
             "낙하 시간도 같이 늘어나므로 이 값이 그보다 넉넉한지 확인해라.")]
    public float landingTimeoutSeconds = 5f;

    [Header("페이드 리스폰 (수동 R)")]
    [Tooltip("사라지는 데 걸리는 시간(초).")]
    public float fadeOutSeconds = 0.35f;

    [Tooltip("나타나는 데 걸리는 시간(초). '복귀'가 '퇴장'보다 눈에 남아야 해서 일부러 더 길다.")]
    public float fadeInSeconds = 0.6f;

    [Tooltip("페이드 스폰 시 콜라이더 밑면과 바닥 사이 간격(Unit). 0이면 콜라이더가 바닥에 파묻혀 " +
             "PhysX가 밀어내며 튕긴다. 도형 크기가 아니라 '바닥과의 틈'이라 스케일이 커져도 이 값 그대로다.")]
    public float groundClearance = 0.05f;

    /// <summary>세 도형이 공유하는 총 리스폰 횟수(팀 단위 스코어). 도형별·사유별 집계는 만들지
    /// 않는다 — 쓸 곳이 정해지기 전에 만드는 통계는 죽은 코드가 된다(디버그 로그로만 남긴다).
    /// 세션 간 저장도 하지 않는다(그건 세이브 시스템의 일이다).</summary>
    public int RespawnCount { get; private set; }

    [Tooltip("Shows the temporary IMGUI respawn counter. Disable in finished scenes that provide no debug HUD.")]
    public bool showDebugGui = true;

    /// <summary>복귀가 시작될 때(자동·수동 R·구간 복귀 모두) 대상 플레이어 Root를 넘겨 발신한다. 복귀는
    /// 개인의 이동일 뿐이라 역할·진행 상태는 그대로 두고 그 참가자의 화면(패널)만 닫으면 되는 시스템들이
    /// 구독한다(RoleAssignmentManager — docs/PRD/RoleClueTerminal.md §2.5). 다른 시스템의 존재를 이
    /// 컨트롤러가 알 필요가 없도록 이벤트로만 열어 둔다.</summary>
    public event System.Action<GameObject> PlayerRespawned;

    /// <summary>복귀 직전, "붙잡힘" 판정(IsHeld) 전에 발신한다. 몸을 붙잡는 기믹이 구독해 그 참가자를
    /// 스스로 놓는다 — 탑승은 R로 풀 수 없고 탑승 중 추격자에게 잡히는 것이 CH1의 정상 경로라 거절하면
    /// 영영 복귀하지 못한다. 구독자: RailCartRider·CatapultLoadController(원래), DreamThreadController·
    /// ThreadPinPlacer·CatapultBucket·CatapultSteerHandle(2026-10-10 — 구독자가 없는 붙잡힘은 위험 피격을
    /// 면역으로 만들었다, docs/PRD/Respawn.md §310). 자동 장외(킬 라인) 경로는 이 이벤트 전에 IsHeld로
    /// 미루므로 영향이 없다. 구독자를 이 컨트롤러가 알 필요가 없도록 static 이벤트로만 연다.</summary>
    public static event System.Action<PlayerMover> ReleaseHoldRequested;

    /// <summary>복귀 말고 다른 이유(팀 이동)로 몸을 옮기기 전에 붙잡은 기믹이 스스로 놓게 한다.</summary>
    public static void ReleaseHold(PlayerMover mover) => ReleaseHoldRequested?.Invoke(mover);

#if UNITY_EDITOR || DEVELOPMENT_BUILD
    internal static bool TryReleaseForQaTeleport(PlayerMover mover)
    {
        if (instance != null && instance.busy.Contains(mover)) return false;
        ReleaseHoldRequested?.Invoke(mover);
        return !IsHeld(mover);
    }
#endif

    private static RespawnController instance;

    // 체크포인트는 도형별이 아니라 마지막에 갱신된 하나만 공유한다. 좌표로 들고 있어서 구역이
    // 파괴/비활성화돼도 복귀 지점이 살아 있다.
    private RespawnZone currentZone;

    // 이미 한 번 잡은 구역. 뒤로 되돌아가 다시 밟아도 재활성화되지 않게 한다(StoreCheckpoint 참고).
    private readonly HashSet<RespawnZone> claimed = new HashSet<RespawnZone>();

    private bool hasCheckpoint;
    private Vector3 dropPoint;
    private Vector3 groundPoint;
    private bool warnedNoCheckpoint;

    private readonly List<PlayerMover> players = new List<PlayerMover>();
    private readonly List<PlayerMover> pruneBuffer = new List<PlayerMover>();
    private float nextRosterRefresh;

    // 플레이어별 "킬 라인 아래로 내려간 시각". 라인 위로 돌아오면 지운다. 좌표 비교라 플레이어의
    // 콜라이더가 둘(Player_Mesh/Player_Collider)이어서 생기는 Enter/Exit 중복 문제가 아예 없다.
    private readonly Dictionary<PlayerMover, float> belowSince = new Dictionary<PlayerMover, float>();

    // 연출이 진행 중인 플레이어. 연출 중 재입력(R 연타)과 중복 발동을 막는다.
    private readonly HashSet<PlayerMover> busy = new HashSet<PlayerMover>();

    // 연출 도중 컨트롤러가 꺼질 때 되돌릴 것들 — 코루틴 지역 변수는 OnDisable에서 닿지 않아 필드로 든다.
    private readonly List<List<FadeMaterial>> activeFades = new List<List<FadeMaterial>>();
    private readonly Dictionary<Rigidbody, RigidbodyInterpolation> savedInterpolation =
        new Dictionary<Rigidbody, RigidbodyInterpolation>();

    private static readonly int ColorId = Shader.PropertyToID("_Color");

    private void Awake()
    {
        if (instance != null && instance != this)
            Debug.LogWarning("[Respawn] RespawnController가 씬에 둘 이상이다 — 마지막 하나만 " +
                             "체크포인트를 받는다. 하나만 남겨라.", this);
        instance = this;
        mpId = MpSync.Register(this);
    }

    private void OnDestroy()
    {
        if (instance == this) instance = null;
        MpSync.Unregister(mpId, this);
    }

    // [멀티 M4] 복귀는 몸 주인 PC가 실행하므로 서버의 PlayerRespawned 구독자(ZoneEntry 등)는 남의 복귀를 모른다.
    // 주인 PC가 복귀 시작을 서버에 알리면 서버가 그 몸 복사본으로 같은 이벤트를 낸다.
    private uint mpId;

    public void OnMpEvent(int kind, Vector3 data, uint arg)
    {
        if (!MpSync.IsServer || kind != 0 || !MpSync.SenderOwnsBody((ulong)data.x)) return;
        var nm = Unity.Netcode.NetworkManager.Singleton;
        if (nm != null && nm.SpawnManager.SpawnedObjects.TryGetValue((ulong)data.x, out var no) && no != null)
            PlayerRespawned?.Invoke(no.gameObject);
    }

    private void OnDisable()
    {
        // 연출 도중 컨트롤러가 꺼지면 코루틴이 멈춰 ExternallyDriven/isKinematic이 켜진 채로 남아
        // 영구 조작 불능이 된다. 진행 중이던 대상만 풀어 준다(리스폰은 붙잡히지 않은 플레이어에게만
        // 시작하므로, 여기서의 복원값은 항상 '풀린 상태'가 맞다).
        StopAllCoroutines();
        foreach (PlayerMover mover in busy)
        {
            if (mover == null) continue;
            mover.ExternallyDriven = false;
            Rigidbody rb = mover.GetComponent<Rigidbody>();
            if (rb != null) rb.isKinematic = false;
        }
        busy.Clear();

        // 몸이 투명한 Fade 머티리얼 채로, 또는 interpolation이 None인 채로 남지 않게 되돌린다.
        foreach (List<FadeMaterial> fade in new List<List<FadeMaterial>>(activeFades)) EndFade(fade);
        activeFades.Clear();
        foreach (var pair in savedInterpolation)
            if (pair.Key != null) pair.Key.interpolation = pair.Value;
        savedInterpolation.Clear();
    }

    /// <summary>RespawnZone이 플레이어 진입 시 호출한다. 컨트롤러가 없으면 저장되지 않는다.</summary>
    public static void SetCheckpoint(RespawnZone zone)
    {
        if (zone == null) return;
        if (instance == null)
        {
            Debug.LogWarning("[Respawn] 씬에 RespawnController가 없어 체크포인트를 저장하지 못했다.", zone);
            return;
        }
        instance.StoreCheckpoint(zone);
    }

    /// <summary>SetCheckpoint와 같은 저장 경로이되 <b>실제로 저장됐는지</b>를 돌려준다(RemoteCheckpointGate용).
    /// 이미 잡은 구역·순서 역행·배치 오류·컨트롤러 없음은 false.</summary>
    public static bool TryStoreCheckpoint(RespawnZone zone)
    {
        if (zone == null || instance == null) return false;
        return instance.StoreCheckpoint(zone);
    }

    /// <summary>챕터 전체 재시작용(RemoteCheckpointGate.RestartChapter가 부른다). 현재 체크포인트를 비우고
    /// clearZones의 잡음 기록·깃발을 지운 뒤, returnTo가 있으면 그 구역을 팀 체크포인트로 되돌린다
    /// (순서 비교는 비운 뒤라 적용되지 않는다). returnTo가 null이면 체크포인트 없음 상태가 된다.</summary>
    public static void RestartCheckpoint(RespawnZone returnTo, IEnumerable<RespawnZone> clearZones)
    {
        if (instance == null)
        {
            Debug.LogWarning("[Respawn] 씬에 RespawnController가 없어 체크포인트를 되돌리지 못했다.");
            return;
        }

        if (MpSync.IsClient) return;
        if (instance.currentZone != null) instance.currentZone.SetFlagState(RespawnZone.FlagState.Hidden);
        if (clearZones != null)
            foreach (RespawnZone z in clearZones)
            {
                if (z == null) continue;
                instance.claimed.Remove(z);
                z.SetFlagState(RespawnZone.FlagState.Hidden);
            }

        instance.currentZone = null;
        instance.hasCheckpoint = false;
        if (returnTo == null) return;
        instance.claimed.Remove(returnTo);
        instance.StoreCheckpoint(returnTo);
    }

    /// <summary>진행 순서 규칙. 현재 체크포인트가 순서를 쓸 때만 개입한다 — 순서를 안 쓰는 기존 맵은 항상 통과다.
    /// 현재가 순서 없음이고 새 구역이 순서 있음이면 통과(마지막 구역이 이기는 기존 규칙 그대로).</summary>
    private bool PassesProgressOrder(RespawnZone zone)
    {
        if (currentZone == null || !currentZone.useProgressOrder) return true;

        if (!zone.useProgressOrder)
        {
            Debug.LogError($"[Respawn] 배치 오류: 진행 순서가 없는 '{zone.name}'이 순서 있는 체크포인트 " +
                           $"'{currentZone.name}'을 덮으려 해 거절했다. 이 구역에도 progressOrder를 줘라.", zone);
            return false;
        }
        if (zone.progressOrder == currentZone.progressOrder)
        {
            Debug.LogError($"[Respawn] 배치 오류: '{zone.name}'과 '{currentZone.name}'의 progressOrder가 " +
                           $"{zone.progressOrder}로 같아 어느 쪽이 뒤인지 알 수 없다. 거절했다.", zone);
            return false;
        }
        return zone.progressOrder > currentZone.progressOrder; // 작으면 과거 구역 — 조용히 거절
    }

    private bool StoreCheckpoint(RespawnZone zone)
    {
        if (zone.requiredCheckpoint != null && !claimed.Contains(zone.requiredCheckpoint)) return false;
        if (MpSync.IsClient) return false; // [멀티 M4] 체크포인트는 서버만 확정한다 — 참가자 PC는 RespawnZone.Active를 따른다(SyncCheckpointFromZone)
        // **한 번 잡은 구역은 다시 활성화되지 않는다.** 뒤로 걸어가 이전 체크포인트를 다시 밟으면
        // 복귀 지점이 뒤로 밀려 진행이 되감기고, 어려운 구간을 통과한 직후에 죽으면 그 구간을 다시
        // 하게 된다("체크포인트는 구간 진입부에 둔다"는 배치 원칙이 무너지는 것과 같은 결과다).
        // 진행은 앞으로만 간다 — 흰 깃발은 "지나온 경로"라는 뜻 그대로 남는다.
        //
        // 이 한 줄이 같은 구역 재진입 중복도 같이 막는다(플레이어 콜라이더가 둘이라 진입마다 두 번,
        // 경계에서 반복 Enter). 바닥 레이도 구역당 정확히 한 번만 쏘게 된다.
        //
        // 파괴된 구역이 목록에 남지만 정리하지 않는다 — 파괴 후 재생성된 구역은 다른 인스턴스라
        // 새로 잡히고, 씬에 미리 배치되는 오브젝트라 목록이 자라지 않는다.
        if (claimed.Contains(zone)) return false;

        // 순서 거절은 claimed에 넣지 않는다 — 거절된 구역이 나중에 정당하게 앞 순서가 될 수도 있어서다
        // (재시작으로 현재가 되돌려진 뒤 등).
        if (!PassesProgressOrder(zone)) return false;
        claimed.Add(zone);

        // 초록 깃발은 씬에서 정확히 하나 — 직전 체크포인트는 "지나온 경로"인 흰 깃발로 내린다.
        // 잡은 곳을 전부 초록으로 두면 실제 저장된 체크포인트는 하나뿐인데 여러 개가 켜져 있어
        // UI가 거짓말을 한다.
        if (currentZone != null) currentZone.SetFlagState(RespawnZone.FlagState.Visited);
        zone.SetFlagState(RespawnZone.FlagState.Active);

        currentZone = zone;
        dropPoint = zone.DropSpawnPoint;
        groundPoint = zone.FindGroundPoint();
        hasCheckpoint = true;
        warnedNoCheckpoint = false;
        Debug.Log($"[Respawn] 체크포인트 갱신: '{zone.name}' (낙하 {DropPosition}, 페이드 바닥 {groundPoint})");
        return true;
    }

    /// <summary>외부 기믹이 리스폰을 강제 발동하는 진입점(낙석 피격 등). 인자는 맞은 플레이어의 Root.
    ///
    /// FallingRockSpawner의 PlayerHitEvent가 UnityEvent&lt;GameObject&gt;라, 인스펙터에서 <b>동적 인자</b>로
    /// 꽂으려면 시그니처가 정확히 void(GameObject)여야 한다 — 이름이나 인자를 바꾸면 이미 해둔 배선이
    /// 조용히 끊긴다(정적 인자로 떨어져 항상 같은 오브젝트를 리스폰한다).</summary>
    public void RespawnPlayer(GameObject playerRoot)
    {
        if (playerRoot == null) return;

        PlayerMover mover = playerRoot.GetComponentInParent<PlayerMover>();
        if (mover == null)
        {
            Debug.LogWarning($"[Respawn] '{playerRoot.name}'에서 PlayerMover를 못 찾아 리스폰을 건너뛴다 " +
                             "(인자는 플레이어 Root여야 한다).", playerRoot);
            return;
        }
        if (MpSync.Active && !IsOwnBody(mover)) { MpSync.RequestRespawnAtOwner(mover.gameObject); return; } // 몸은 주인 PC가 옮긴다
        TryRespawn(mover, useFade: true, reason: "외부 호출");
    }

    /// <summary>구간 지정 복귀 — SectionHitCounter/위험 장치(낙석·레이저·함정 등)가 직접 호출한다.
    /// 목적지 조회만 다르고 연출·안전 로직(조작 차단, 로프 해제, 페이드, 착지 대기)은
    /// RespawnPlayer(GameObject)와 100% 동일하다(docs/PRD/SectionRespawn.md §3 — 복제하지 않는다).
    ///
    /// destination이 null이면 공용 체크포인트로 보내는 기존 동작으로 폴백한다(오배선 시 안전망).</summary>
    public void RespawnPlayer(GameObject playerRoot, SectionSafePoint destination)
    {
        if (destination == null) { RespawnPlayer(playerRoot); return; }
        if (playerRoot == null) return;

        PlayerMover mover = playerRoot.GetComponentInParent<PlayerMover>();
        if (mover == null)
        {
            Debug.LogWarning($"[Respawn] '{playerRoot.name}'에서 PlayerMover를 못 찾아 구간 복귀를 건너뛴다 " +
                             "(인자는 플레이어 Root여야 한다).", playerRoot);
            return;
        }
        if (MpSync.Active && !IsOwnBody(mover)) { MpSync.RequestRespawnAtOwner(mover.gameObject, destination); return; } // 몸은 주인 PC가 옮긴다
        TryRespawn(mover, useFade: true, reason: $"구간 복귀({destination.sectionId})", destination: destination);
    }

    private void Update()
    {
        RefreshRoster();

        if (!InputGate.Blocked && Input.GetKeyDown(KeyCode.R)) // 일시정지 메뉴가 열려 있으면 수동 리스폰을 막는다(PauseMenuSystem).
        {
            PlayerMover mover = ControlledPlayer();
            if (mover != null) TryRespawn(mover, useFade: true, reason: "수동 R");
        }

        CheckOutOfBounds();
    }

    // ponytail: 1초에 한 번 씬을 다시 훑는다. 플레이어는 씬에 미리 배치되는 3개뿐이라 이 주기로
    // 충분하고, FindObjectsOfType를 매 프레임 돌리는 건 비싸다. 런타임 생성이 잦아지면 PlayerMover가
    // 스스로 등록하는 방식으로 바꾼다(= PlayerSystem 수정이므로 지금은 하지 않는다).
    private void RefreshRoster()
    {
        if (Time.unscaledTime < nextRosterRefresh) return;
        nextRosterRefresh = Time.unscaledTime + 1f;

        players.Clear();
        players.AddRange(Object.FindObjectsByType<PlayerMover>(FindObjectsSortMode.None));
        // [멀티 M4 분류 D] 몸은 주인 PC가 굴리므로 낙하·장외 판정과 복귀도 주인 PC가 자기 몸만 한다(남의 몸 복사본을 건드리면 안 된다)
        if (MpSync.Active) players.RemoveAll(m => m == null || !IsOwnBody(m));

        // 파괴된 플레이어가 남긴 항목 정리.
        pruneBuffer.Clear();
        foreach (KeyValuePair<PlayerMover, float> entry in belowSince)
            if (entry.Key == null) pruneBuffer.Add(entry.Key);
        foreach (PlayerMover dead in pruneBuffer)
            belowSince.Remove(dead);
        busy.RemoveWhere(m => m == null);
    }

    private static bool IsOwnBody(PlayerMover m)
    {
        var no = m.GetComponent<Unity.Netcode.NetworkObject>();
        return no != null && no.IsOwner;
    }

    // 참가자 PC: 서버가 확정한 현재 체크포인트(깃발이 Active인 구역)를 복귀 지점으로 삼는다
    private void SyncCheckpointFromZone()
    {
        RespawnZone z = RespawnZone.Active;
        if (z == currentZone) return;
        currentZone = z;
        hasCheckpoint = z != null;
        if (z == null) return;
        dropPoint = z.DropSpawnPoint;
        groundPoint = z.FindGroundPoint();
        warnedNoCheckpoint = false;
    }

    private PlayerMover ControlledPlayer()
    {
        Transform active = PlayerControlSwitcher.ActiveTarget;
        if (active != null)
        {
            PlayerMover m = active.GetComponent<PlayerMover>();
            if (m != null) return m;
        }

        // 스위처가 없는 단일 플레이어 테스트 씬 폴백 — IsControlled 기본값이 true다.
        foreach (PlayerMover m in players)
            if (m != null && m.IsControlled) return m;

        return null;
    }

    /// <summary>장외 = 킬 라인 아래 <b>또는</b> 장외 볼륨(OutOfBoundsVolume) 안. 둘은 대체 관계가
    /// 아니라 합집합이다 — 킬 라인이 맵 아래를 무조건 덮어 "빈틈에 떨어져 영영 안 돌아오는" 사고를
    /// 막고, 볼륨은 킬 라인이 못 잡는 곳(맵 옆으로 튕겨나가 같은 높이에 뜬 경우 등)을 골라 덮는다.
    /// 볼륨이 하나도 없으면 AnyContains는 즉시 false라 비용이 0이다.
    ///
    /// byVolume으로 <b>어느 쪽이 잡았는지</b>를 돌려주는 이유: 연출이 갈린다. 킬 라인은 "떨어져서
    /// 사라졌다"라 하늘에서 다시 떨어지는 게 맞지만, 볼륨은 옆으로 튕겨나감·지형 틈에 낌처럼 낙하와
    /// 무관한 상황을 덮으므로 그 자리에서 사라져 체크포인트에 나타나는 편이 읽힌다. 킬 라인이 먼저
    /// 걸리면 그쪽이 이긴다(볼륨을 라인 아래까지 늘려 놓은 경우 낙하로 취급).</summary>
    private bool IsOutOfBounds(PlayerMover mover, out bool byVolume)
    {
        Vector3 p = mover.transform.position;
        byVolume = false;
        if (p.y < killY) return true;
        byVolume = OutOfBoundsVolume.AnyContains(p);
        return byVolume;
    }

    private void CheckOutOfBounds()
    {
        foreach (PlayerMover mover in players)
        {
            if (mover == null) continue;

            if (!IsOutOfBounds(mover, out bool byVolume))
            {
                belowSince.Remove(mover);
                continue;
            }

            if (!belowSince.TryGetValue(mover, out float since))
            {
                belowSince[mover] = Time.time;
                continue;
            }
            if (Time.time - since < outOfBoundsSeconds) continue;
            if (busy.Contains(mover)) continue;

            // 붙잡힌 플레이어는 리스폰을 건너뛰는 게 아니라 미룬다 — 체류 타이머를 그대로 두고
            // 풀리는 즉시 실행한다. 건너뛰면 실타래 발사(놓은 뒤 착지까지 최대 6초 ExternallyDriven)로
            // 장외로 날아간 플레이어가 6초 + 재계측 3초를 허공에서 기다린다.
            if (IsHeld(mover)) continue;

            // 실패(체크포인트 없음)하면 타이머를 살려둬, 체크포인트가 생기는 즉시 복귀시킨다.
            if (TryRespawn(mover, useFade: byVolume, reason: byVolume ? "장외 볼륨" : "킬 라인",
                           automatic: true))
                belowSince.Remove(mover);
        }
    }

    /// <summary>automatic = 킬 라인·장외 볼륨처럼 <b>매 프레임 스스로 재시도하는</b> 발동. 이 경우에만
    /// "체크포인트 없음" 경고를 세션당 1회로 줄인다(안 줄이면 콘솔이 초당 수십 줄로 도배된다).
    ///
    /// 수동 R·외부 호출(낙석 피격)은 사용자가 요청한 <b>1회성 이벤트</b>라 거절을 매번 알려야 한다.
    /// 예전엔 일회성 게이트가 이쪽까지 삼켜, 낙석에 맞아도 리스폰이 안 되는데 콘솔이 완전히 무음이었다
    /// (2026-07-31 실제 사고 — 원인 추적을 로그가 아니라 스택 트레이스에 의존해야 했다). 아래 IsHeld
    /// 거절이 이미 매번 찍히는 것과도 일관되지 않았다.</summary>
    private bool TryRespawn(PlayerMover mover, bool useFade, string reason, bool automatic = false,
                            SectionSafePoint destination = null)
    {
        if (mover == null) return false;
        if (busy.Contains(mover)) return false; // 연출 중 재입력 무시
        if (MpSync.IsClient) SyncCheckpointFromZone();

        Vector3? temporaryGround = null;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        if (destination == null && QaCommandConsole.TryGetCheckpoint(out Vector3 qaPoint))
        {
            temporaryGround = qaPoint;
            useFade = true;
        }
#endif

        // 구간 목적지가 있으면 독립 좌표라 공용 체크포인트 유무와 무관하게 진행한다.
        if (destination == null && !hasCheckpoint && !temporaryGround.HasValue)
        {
            if (!automatic || !warnedNoCheckpoint)
            {
                if (automatic) warnedNoCheckpoint = true;
                Debug.LogWarning($"[Respawn] 아직 지나온 체크포인트(RespawnZone)가 없어 되돌릴 곳이 없다 " +
                                 $"({reason} 거절). 플레이어가 낙석 구간에 닿기 전에 통과하는 자리에 " +
                                 "RespawnZone을 놓아라 — 체크포인트가 생기면 즉시 복귀한다.", this);
            }
            return false;
        }

        // 구간 목적지의 점유 검사 — 벽/도형 겹침 없이, 전부 막히면 강제로 밀어 넣지 않고 이번 호출을
        // 포기한다(docs/PRD/SectionRespawn.md §4 "안전점 다중화"). 아래 좌석 해제보다 먼저 한다 —
        // 복귀가 불발될 호출에서 탑승자를 내려놓으면 안 된다.
        Vector3? sectionPoint = temporaryGround;
        if (destination != null)
        {
            // 예약 시간 = 페이드 아웃 + 순간이동 여유. 실제 도착 뒤엔 몸이 겹침 검사에 직접 잡힌다.
            if (!destination.TryGetAvailablePoint(mover, out Vector3 point, fadeOutSeconds + 0.5f))
            {
                Debug.LogWarning($"[Respawn] '{destination.sectionId}' 안전점(및 보조 지점)이 전부 다른 " +
                                 $"참가자로 막혀 있어 '{ShapeLabel(mover)}' 구간 복귀를 건너뛴다 " +
                                 "(다음 피격/재시도에서 다시 시도된다).", destination);
                return false;
            }
            // 보조 지점이 없는 안전점(맵4 S2 안팎 등)은 슬롯마다 다른 지점을 고를 수가 없다 — 체크포인트처럼 옆으로 비킨다
            sectionPoint = destination.backupPoints == null || destination.backupPoints.Length == 0
                ? Spread(mover, point + Vector3.up * 1.5f, point, point) : point;
        }

        // 좌석형 기믹(레일카)은 여기서 스스로 내려놓는다 — 그 뒤엔 IsHeld가 false라 정상 진행한다.
        ReleaseHoldRequested?.Invoke(mover);

        // 조인트/키네마틱으로 붙잡힌 바디를 순간이동시키면 기믹 상태가 꼬인다. 수동·외부 발동은
        // 미루지 않고 거절한다 — R은 "지금" 되돌리라는 의사표시라, 몇 초 뒤 갑자기 발동하면 더 나쁘다.
        if (IsHeld(mover))
        {
            Debug.Log($"[Respawn] '{ShapeLabel(mover)}'는 다른 기믹이 붙잡고 있어 리스폰하지 않는다 " +
                      "(매달림은 F, 벽 부착은 F/점프로 먼저 푼 뒤 다시 시도해라).");
            return false;
        }

        StartCoroutine(RespawnRoutine(mover, useFade, reason, sectionPoint));
        return true;
    }

    /// <summary>"다른 기믹이 이 바디를 붙잡고 있는가" — 저장소에 소유 신호가 하나가 아니다.
    /// 실타래 매달림은 ExternallyDriven을 세우지만, 세모 벽 부착(ThreadPinPlacer)은 로스터 churn을
    /// 피하려고 <b>isKinematic으로만</b> 고정한다. 플래그만 보면 벽에 붙은 세모가 R을 눌렀을 때
    /// 키네마틱인 채 체크포인트 공중에 정지하고, 배치기는 여전히 부착 중이라 믿어 완전 소프트락이 된다.</summary>
    private static bool IsHeld(PlayerMover mover)
    {
        if (mover.ExternallyDriven) return true;
        Rigidbody rb = mover.GetComponent<Rigidbody>();
        return rb != null && rb.isKinematic;
    }

    private IEnumerator RespawnRoutine(PlayerMover mover, bool useFade, string reason,
                                       Vector3? sectionFadePoint = null)
    {
        Rigidbody rb = mover.GetComponent<Rigidbody>();
        busy.Add(mover);

        // 플래그는 "내가 켠 경우에만" 되돌린다(진입 시 값 저장 → 종료 시 복원). ExternallyDriven을
        // 실타래와 공유하는데 소유권 카운팅이 없어, 무조건 false로 되돌리면 남의 소유를 뺏는다.
        bool prevDriven = mover.ExternallyDriven;
        bool prevKinematic = rb != null && rb.isKinematic;
        mover.ExternallyDriven = true;

        RespawnCount++;
        Debug.Log($"[Respawn] '{ShapeLabel(mover)}' 리스폰 — {reason} / {(useFade ? "페이드" : "낙하")}, " +
                  $"팀 누적 {RespawnCount}회");
        PlayerRespawned?.Invoke(mover.gameObject);
        if (MpSync.IsClient)
        {
            var respawnedNo = mover.GetComponentInParent<Unity.Netcode.NetworkObject>();
            if (respawnedNo != null) MpSync.SendEvent(mpId, 0, new Vector3(respawnedNo.NetworkObjectId, 0f, 0f));
        }

        List<FadeMaterial> fadeMats = null;
        if (useFade)
        {
            // 반투명한 채 미끄러지거나 바닥 5cm 위에서 굴러 내려가면 연출이 깨진다. 완전히 나타난
            // 순간에 물리를 되살린다.
            if (rb != null) rb.isKinematic = true;
            fadeMats = BeginFade(mover.transform);
            yield return FadeAlpha(fadeMats, 1f, 0f, fadeOutSeconds);
        }

        if (mover == null || rb == null)
        {
            Cleanup(mover, fadeMats);
            yield break;
        }

        // 모든 복귀(R·낙하·피격)는 기믹이 바꾼 크기를 기본값으로 되돌린다. 스폰 높이가 콜라이더 크기로 정해지므로 순간이동 계산보다 먼저 한다.
        if (mover.TryGetComponent(out PlayerShapeController shape))
        {
            shape.ResetToDefault();
            Physics.SyncTransforms();
        }

        // 낙하 리스폰은 떨어지던 속도를 이어받는다 — 순간이동 후 0에서 다시 가속하면 "떨어지던 흐름이
        // 끊기고 다시 떨어뜨려진" 것으로 보인다. 페이드는 그 자리에서 사라지는 연출이라 이어받지 않는다
        // (반투명한 채 아래로 쏘아지면 연출이 깨진다).
        float carriedFall = useFade ? 0f : Mathf.Min(Mathf.Max(0f, -rb.linearVelocity.y), maxCarriedFallSpeed);

        yield return TeleportRoutine(mover, rb,
            useFade ? FadeSpawnPosition(mover, sectionFadePoint ?? Spread(mover, groundPoint + Vector3.up * 1.5f, groundPoint, groundPoint))
                    : Spread(mover, DropPosition, DropPosition, groundPoint), carriedFall);

        if (mover == null || rb == null)
        {
            Cleanup(mover, fadeMats);
            yield break;
        }

        if (useFade)
        {
            yield return FadeAlpha(fadeMats, 0f, 1f, fadeInSeconds);
            EndFade(fadeMats);

            if (rb != null)
            {
                rb.isKinematic = prevKinematic;
                // 키네마틱 동안 대입한 속도는 반영되지 않는다 — 다이내믹으로 돌아온 직후 다시 지운다.
                rb.linearVelocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
            }
        }
        else
        {
            // 낙하 중 조작을 열어 두면 반사적으로 방향키를 눌러 복귀 지점 밖으로 튕겨나가고 그대로
            // 다시 장외 → 리스폰 루프가 된다. 그래서 착지까지 막아 둔다.
            yield return WaitForLanding(mover);
        }

        if (mover != null) mover.ExternallyDriven = prevDriven;
        busy.Remove(mover);
    }

    // 대상이 연출 도중 파괴된 경로. 머티리얼은 이미 사라졌을 수 있으니 살아 있는 것만 되돌린다.
    private void Cleanup(PlayerMover mover, List<FadeMaterial> fadeMats)
    {
        EndFade(fadeMats);
        busy.Remove(mover);
    }

    /// <summary>복귀 지점으로 순간이동시킨다. carriedFallSpeed(U/s, 0 이상)를 주면 그 속도로 <b>아래로</b>
    /// 떨어지던 상태를 이어받는다 — 수평 성분은 언제나 버린다(복귀 지점 밖으로 날아가 다시 장외가 되는
    /// 리스폰 루프를 막는다).</summary>
    private IEnumerator TeleportRoutine(PlayerMover mover, Rigidbody rb, Vector3 position,
                                        float carriedFallSpeed = 0f)
    {
        // 세 도형 모두 Interpolate라, 보간된 바디를 순간이동시키면 한 프레임 동안 이전 위치에서 새
        // 위치로 길게 늘어나 보인다. "암전 없이 자연스럽게"가 이 시스템의 전부인데 정확히 그 한
        // 프레임이 깨지므로, 물리 스텝 하나가 지나 보간 버퍼가 새 위치로 갱신될 때까지 꺼 둔다.
        RigidbodyInterpolation prevInterpolation = rb.interpolation;
        savedInterpolation[rb] = prevInterpolation;
        rb.interpolation = RigidbodyInterpolation.None;

        rb.linearVelocity = Vector3.zero;
        rb.angularVelocity = Vector3.zero;
        rb.position = position;                  // 물리 쪽 위치
        mover.transform.position = position;     // 렌더/즉시 조회 쪽 위치
        // [멀티] 다른 PC에서 몸이 이전 위치에서 새 위치까지 미끄러져 보이지 않도록 네트워크 보간을 끊는다
        if (mover.TryGetComponent(out Unity.Netcode.Components.NetworkTransform nt))
        {
            if (nt.IsSpawned && nt.CanCommitToTransform) nt.Teleport(position, mover.transform.rotation, mover.transform.localScale);
        }

        // 속도 0만으로는 부족하다: 부스트 중이면 PlayerAccelReceiver가 매 FixedUpdate에 velocity를
        // 통째 대입해 다음 물리 스텝에 되살아난다(가속 발판을 밟고 장외로 날아간 경우가 정확히 이
        // 상황이다). enabled 토글로는 state/holdTimer가 남아 소용없다.
        PlayerAccelReceiver accel = mover.GetComponent<PlayerAccelReceiver>();
        if (accel != null) accel.CancelBoost();

        // 버블·감속 구역 안에서 리스폰을 발동하면 배율이 걸린 채 밖으로 나간다. 특히 페이드 중에는
        // isKinematic이라 PlayerGravityOverride.FixedUpdate가 즉시 return해 배율이 얼어붙는다.
        PlayerGravityOverride gravity = mover.GetComponent<PlayerGravityOverride>();
        if (gravity != null) gravity.RestoreDefault(0f);

        // 낙하 속도 이어받기는 위 CancelBoost/RestoreDefault **뒤에** 대입한다 — 부스트가 살아 있으면
        // 다음 FixedUpdate에 velocity가 통째로 덮어써져 여기서 넣은 값이 사라진다.
        if (carriedFallSpeed > 0f) rb.linearVelocity = Vector3.down * carriedFallSpeed;

        // 카메라를 같은 프레임에 새 위치로 스냅한다. 안 하면 SmoothDamp가 옛 위치에서 복귀 지점까지
        // 화면을 가로질러 날아가, "어디로 돌아갔는지"가 아니라 "이동하는 과정"이 보인다 — 특히 낙하
        // 리스폰은 시작점이 dropExtraHeight만큼 더 높아 그 거리가 길다. 페이드 리스폰에서도 맞는
        // 동작이다(알파 0인 동안 옮기므로 스냅이 아예 안 보인다).
        // onlyForTarget으로 대상을 넘겨, 조작 중이 아닌 플레이어가 리스폰할 때 화면이 튀지 않게 한다.
        PlayerFollowCamera.SnapToTarget(mover.transform);

        yield return new WaitForFixedUpdate();
        if (rb != null) rb.interpolation = prevInterpolation;
        savedInterpolation.Remove(rb);
    }

    /// <summary>[멀티] 세 사람이 같은 순간 같은 체크포인트로 돌아오면 겹친다(각자 자기 PC에서 실행해 서로의 자리를
    /// 모른다) — 슬롯마다 옆으로 1.5씩 비킨다. 그 자리에 바닥이 없거나 벽이 막으면 원래 지점을 쓴다.
    /// 오프라인은 항상 원래 지점이다. probe = 아래로 훑을 시작 높이, point = 비킬 좌표.
    /// ground = 그 복귀 지점의 기준 좌표(체크포인트 바닥 또는 구간 안전점). 비킨 자리 바닥이 원래 자리 바닥과 0.3 이내여야 비킨다.</summary>
    private Vector3 Spread(PlayerMover mover, Vector3 probe, Vector3 point, Vector3 ground)
    {
        int slot = MpSync.Active ? MpSync.SlotOf(mover) : -1;
        if (slot < 0 || slot == 1) return point;
        Vector3 offset = Vector3.right * ((slot - 1) * 1.5f);
        Vector3 chest = ground + Vector3.up * 0.6f;
        if (Physics.Linecast(chest, chest + offset, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) return point;

        float reach = probe.y - ground.y + 2f;
        return FloorBelow(probe, reach, out float baseY) && FloorBelow(probe + offset, reach, out float floorY) &&
               Mathf.Abs(floorY - baseY) < 0.3f ? point + offset : point;
    }

    /// <summary>probe에서 아래로 훑어 가장 가까운 바닥 높이. 시작부터 벽 속이거나 바닥이 없으면 false.</summary>
    private static bool FloorBelow(Vector3 probe, float reach, out float floorY)
    {
        bool found = false;
        float nearest = float.PositiveInfinity;
        floorY = 0f;
        foreach (RaycastHit hit in Physics.SphereCastAll(probe, 0.45f, Vector3.down, reach,
                     Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
        {
            if (hit.collider.GetComponentInParent<PlayerMover>() != null) continue;
            if (hit.distance <= 0f) return false;
            if (hit.distance >= nearest) continue;
            nearest = hit.distance;
            floorY = hit.point.y;
            found = true;
        }
        return found;
    }

    /// <summary>낙하 리스폰 시작 지점 — 체크포인트 구역 상단 + dropExtraHeight. 저장 시점에 더해
    /// 두지 않고 쓸 때 더하는 이유: 플레이 중 인스펙터로 값을 바꿔도 즉시 반영된다(체크포인트를
    /// 다시 밟게 만들지 않는다). 기즈모도 같은 값을 쓴다.</summary>
    private Vector3 DropPosition => dropPoint + Vector3.up * dropExtraHeight;

    /// <summary>페이드 스폰 좌표 — 지정한 바닥 지점 위로 "콜라이더 밑면이 groundClearance만큼 뜨는" 높이.
    /// 요구사항의 "바닥 + 5cm"는 스케일 1 전제라, ScalingSystem으로 커진 도형은 5cm가 몸 절반보다
    /// 낮아 바닥에 파묻힌다. 현재 콜라이더 바운즈로 피벗~발바닥 거리를 재서 스케일과 무관하게 세운다.
    ///
    /// groundPointToUse를 인자로 받는 이유(SectionRespawn 확장) — 공용 체크포인트(groundPoint)로
    /// 보낼 때와 SectionSafePoint가 지정한 구간별 목적지로 보낼 때가 이 계산 자체는 똑같고 바닥
    /// 좌표만 다르다. 이 오프셋 계산을 SectionSafePoint 쪽에 복제하지 않기 위해 여기서 인자화한다.</summary>
    private Vector3 FadeSpawnPosition(PlayerMover mover, Vector3 groundPointToUse)
    {
        float pivotToBottom = 0f;
        if (TryGetSolidBounds(mover.transform, out Bounds body))
            pivotToBottom = Mathf.Max(0f, mover.transform.position.y - body.min.y);

        return new Vector3(groundPointToUse.x, groundPointToUse.y + pivotToBottom + groundClearance,
                           groundPointToUse.z);
    }

    // 트리거 콜라이더(Player_Mesh)는 시각 메쉬 크기라 실제로 바닥에 닿는 면이 아니다 — 솔리드
    // 콜라이더만 합쳐 몸의 아랫면을 잡는다(정사면체처럼 콜라이더가 여러 개인 도형도 포함된다).
    private static bool TryGetSolidBounds(Transform root, out Bounds bounds)
    {
        bounds = default;
        bool any = false;
        foreach (Collider col in root.GetComponentsInChildren<Collider>())
        {
            if (col.isTrigger) continue;
            if (!any) { bounds = col.bounds; any = true; }
            else bounds.Encapsulate(col.bounds);
        }
        return any;
    }

    /// <summary>착지까지 기다린다. 공중에서 조작을 미리 풀면 리스폰 루프가 재현되고, 착지보다 늦게
    /// 풀면 조작이 씹힌 것처럼 느껴진다.
    ///
    /// 접지 창구는 Root의 PlayerShapeController.IsGrounded()다 — PlayerGroundContact는 Root가 아니라
    /// Player_Collider 자식에 붙어 있어 Root에서 GetComponent하면 null이다(DreamThreadController가
    /// 쓰는 것과 같은 창구). 둘 다 없으면 타임아웃이 마지막 안전망이다.</summary>
    private IEnumerator WaitForLanding(PlayerMover mover)
    {
        PlayerShapeController shape = mover.GetComponent<PlayerShapeController>();
        PlayerGroundContact contact = shape == null ? mover.GetComponentInChildren<PlayerGroundContact>() : null;

        // 접지 판정에는 유예 창(PlayerGroundContact.groundedGraceTime, 기본 0.1초)이 있어, 킬 라인
        // 아래 바닥에 앉아 있다 되돌아온 경우 순간이동 직후에도 몇 프레임은 접지로 읽힌다. 그 창을
        // 지나 보내고 나서 착지를 재기 시작한다.
        yield return new WaitForSeconds(0.15f);

        float deadline = Time.time + landingTimeoutSeconds;
        while (Time.time < deadline)
        {
            if (mover == null) yield break;
            if (shape != null ? shape.IsGrounded() : (contact != null && contact.IsGrounded)) yield break;
            yield return null;
        }

        if (mover != null)
            Debug.Log($"[Respawn] '{ShapeLabel(mover)}' 착지를 못 잡아 {landingTimeoutSeconds}초 타임아웃으로 " +
                      "조작을 되돌린다(체크포인트 아래에 바닥이 있는지 확인해라).");
    }

    // ── 페이드 ────────────────────────────────────────────────────────────────
    // renderer.material(인스턴스)의 알파를 직접 보간한다. MaterialPropertyBlock을 쓰지 않는 이유:
    // 블렌드 모드(Opaque→Transparent)는 프로퍼티 블록으로 못 바꿔 어차피 인스턴스가 생기고, 인스턴스가
    // 생긴 순간 MPB는 순수 중복이다(무지개 다리가 MPB를 쓰는 건 에디터 로더가 에셋을 미리 Transparent로
    // 만들어 둬 인스턴스화를 피하기 때문인데, 플레이어는 그 전제가 없다).
    // 프로퍼티는 _Color 하나만 본다 — 이 프로젝트는 Built-in RP이고 _BaseColor(URP/HDRP) 대응은 죽은 코드다.

    private struct FadeMaterial
    {
        public Material mat;
        public Color baseColor;
    }

    private List<FadeMaterial> BeginFade(Transform root)
    {
        List<FadeMaterial> list = new List<FadeMaterial>();
        foreach (Renderer r in root.GetComponentsInChildren<Renderer>())
        {
            // [인스턴스 수명] renderer.materials 접근은 공유 에셋(구·네모는 Unity 내장 Default-Material을
            // 공유한다)의 사본을 만든다 — 에셋 원본은 오염되지 않고, 이 저장소에서 반복 재발한 머티리얼
            // 드리프트도 애초에 생기지 않는다. 사본은 렌더러가 소유해 렌더러와 함께 파괴되고, 두 번째
            // 리스폰부터는 같은 사본이 재사용된다(호출할 때마다 늘어나지 않는다). 그래서 우리가 Material을
            // 만들지도 Destroy하지도 않는다 — 우리가 지는 책임은 연출이 끝나면 Opaque로 되돌리는 것뿐이다.
            // 대가는 이 렌더러가 배칭에서 빠지는 것 하나이고, 그건 플레이어 3개짜리 씬에서 무해하다.
            foreach (Material m in r.materials)
            {
                if (m == null || !m.HasProperty(ColorId)) continue;
                list.Add(new FadeMaterial { mat = m, baseColor = m.GetColor(ColorId) });
                SetTransparent(m);
            }
        }
        activeFades.Add(list);
        return list;
    }

    private void EndFade(List<FadeMaterial> mats)
    {
        if (mats == null) return;
        activeFades.Remove(mats);
        foreach (FadeMaterial fm in mats)
        {
            if (fm.mat == null) continue;
            fm.mat.SetColor(ColorId, fm.baseColor);
            SetOpaque(fm.mat);
        }
        mats.Clear();
    }

    private IEnumerator FadeAlpha(List<FadeMaterial> mats, float from, float to, float duration)
    {
        if (mats == null || mats.Count == 0) yield break;

        float elapsed = 0f;
        while (elapsed < duration)
        {
            elapsed += Time.deltaTime;
            ApplyAlpha(mats, Mathf.Lerp(from, to, elapsed / duration));
            yield return null;
        }
        ApplyAlpha(mats, to);
    }

    private static void ApplyAlpha(List<FadeMaterial> mats, float alpha)
    {
        foreach (FadeMaterial fm in mats)
        {
            if (fm.mat == null) continue;
            Color c = fm.baseColor;
            c.a = alpha;
            fm.mat.SetColor(ColorId, c);
        }
    }

    // Built-in Standard에서 Opaque↔Transparent 전환은 한 줄이 아니라 여섯 세팅이다(무지개 다리
    // 에디터 로더가 하는 일을 런타임에 옮긴 것). 이 비용을 알고 쓴다.
    private static void SetTransparent(Material m)
    {
        m.SetFloat("_Mode", 3f);
        m.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
        m.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
        m.SetInt("_ZWrite", 0);
        m.EnableKeyword("_ALPHABLEND_ON");
        m.renderQueue = (int)RenderQueue.Transparent;
    }

    // 연출이 끝나면 반드시 되돌린다 — 반투명(ZWrite off)으로 남으면 정렬 아티팩트가 난다
    // (구름 트램펄린이 겪고 _ZWrite=1로 해결한 그 문제다). 원래 블렌드 상태를 저장했다 복원하지 않고
    // Opaque로 못 박는 이유는 플레이어 머티리얼이 전부 Opaque이기 때문이다(구·네모는 내장
    // Default-Material, 세모는 씬 Standard). 반투명 플레이어 머티리얼을 쓰게 되면 그때 상태를 저장해라.
    private static void SetOpaque(Material m)
    {
        m.SetFloat("_Mode", 0f);
        m.SetInt("_SrcBlend", (int)BlendMode.One);
        m.SetInt("_DstBlend", (int)BlendMode.Zero);
        m.SetInt("_ZWrite", 1);
        m.DisableKeyword("_ALPHABLEND_ON");
        m.renderQueue = -1; // 셰이더 기본 큐로 복귀
    }

    private static string ShapeLabel(PlayerMover mover)
    {
        PlayerShapeIdentity identity = mover.GetComponent<PlayerShapeIdentity>();
        return identity != null ? identity.Kind.ToString() : mover.gameObject.name;
    }

    // 임시 표시. 이 저장소에는 UI 시스템(Canvas/uGUI/TMP)이 아직 없어, 정식 HUD를 여기서 신설하면
    // 리스폰 작업이 UI 시스템 작업이 된다. 씬 세팅이 0인 라벨 한 줄로 두고, 정식 HUD가 생기면 이
    // 메서드만 지우고 RespawnCount를 읽어 가면 된다. 내장 GUI 폰트에 한글 글리프가 없어 영문이다.
    private void OnGUI()
    {
        if (!showDebugGui) return;
        GUI.Label(new Rect(12f, 12f, 220f, 22f), $"Respawns: {RespawnCount}");
    }

    private void OnDrawGizmos()
    {
        Vector3 center = new Vector3(transform.position.x, killY, transform.position.z);
        Vector3 size = new Vector3(killLineGizmoSize, 0.01f, killLineGizmoSize);

        Gizmos.color = new Color(1f, 0.25f, 0.25f, 0.12f);
        Gizmos.DrawCube(center, size);
        Gizmos.color = new Color(1f, 0.25f, 0.25f, 0.7f);
        Gizmos.DrawWireCube(center, size);

        if (!hasCheckpoint) return;
        Gizmos.color = Color.cyan;
        Gizmos.DrawWireSphere(DropPosition, 0.4f);
        Gizmos.DrawLine(DropPosition, groundPoint);
        Gizmos.color = Color.yellow;
        Gizmos.DrawWireSphere(groundPoint, 0.3f);
    }
}
