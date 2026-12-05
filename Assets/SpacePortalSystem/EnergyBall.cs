using UnityEngine;

/// <summary>포탈 색 — 주황(입구) / 파랑(출구). PRD §1 원문 그대로.</summary>
public enum EnergyColor { Orange, Blue }

/// <summary>
/// 레벨에 정확히 두 개(주황 1 · 파랑 1) 배치되는 고정 개체. 스포너가 아니다 — "3번째 볼"이 새로
/// 생기는 경우는 없다(PRD §3.1). Ground(바닥에 떠 있음) / Carried(플레이어가 소지, 볼 자체는
/// 숨김) / Installed(포탈로 변환돼 필드에 존재, 볼도 숨김) 세 상태를 스스로 갖는다.
///
/// Installed는 더 이상 영구 상태가 아니다(2026-09-15) — 설치(=사용) 시 <see cref="Respawn"/>이
/// 함께 걸려, `respawnDelaySeconds`(기본 5초) 뒤 자동으로 원래 배치 자리에 Ground로 되돌아간다.
/// 포탈 자체(<see cref="SpacePortal"/>)는 별개 오브젝트라 그대로 남는다 — 이 재생성은 "포탈을 다시 옮기고 싶을 때 새 볼을
/// 집을 수 있게" 하는 것뿐, 3번째 볼이 생기는 게 아니다(그 색의 볼은 항상 하나뿐이다). 포탈 회수(R 2초)와 볼 드랍(R 짧게)은
/// 2026-10-03 제거했다 — 자동 재생성이 있어 불필요하고, R은 리스폰 전용 키로 비운다(키맵 통합안).
///
/// 발신자-수신자 분리 패턴을 따른다: 획득은 AccelPad와 같은 "트리거 + 근접 판정"으로 근처 플레이어를 감지하고,
/// 키는 직접 읽지 않는다 — E 탭 액션으로 <see cref="InteractionController"/>에 올리면 중앙 입력이 골라
/// <see cref="PlayerEnergyReceiver"/>의 TryPickup(this)를 부른다(키맵 통합안 §2-1). 리시버가 없으면
/// Portal.cs의 "리시버는 포탈이 즉석에서 AddComponent" 관례처럼 그 자리에서 붙인다.
/// </summary>
[RequireComponent(typeof(Collider))]
public class EnergyBall : MonoBehaviour, IInteractionProvider, IMpSynced, IMpEventSink
{
    [Tooltip("이 볼의 색. 주황=입구, 파랑=출구(PRD §1 원문).")]
    public EnergyColor color = EnergyColor.Orange;

    [Header("바닥 상태 연출")]
    public float bobHeight = 0.2f;
    public float bobSpeed = 2f;
    public float spinSpeed = 60f;

    [Tooltip("다른 색 볼을 주워 이 볼이 소지 해제될 때, 원래 자리에 다시 나타나기까지 걸리는 시간(초).")]
    public float respawnDelaySeconds = 5f;

    public enum BallState { Ground, Carried, Installed }

    public BallState State { get; private set; } = BallState.Ground;
    public PlayerEnergyReceiver Owner { get; private set; }

    private Vector3 groundPosition;
    private Vector3 originPosition; // 레벨에 최초 배치된 자리. groundPosition은 SetGround마다 덮어써지므로 별도 보존.
    private Renderer[] renderers;
    private Collider[] colliders;

    // 근접 후보. Portal.cs의 lastOverlapTime과 같은 "도장 찍기" 관용구 — OnTriggerStay가 매 물리
    // 스텝 갱신하고, 액션 수집은 그 도장이 최근(fixedDeltaTime*2.5) 것일 때만 유효로 본다.
    private PlayerEnergyReceiver nearbyReceiver;
    private float nearbySeenTime = -1f;

    private void Reset()
    {
        Collider col = GetComponent<Collider>();
        if (col != null) col.isTrigger = true;
    }

    // ── [멀티] 볼은 서버가 관리한다. 채널 0=상태, 1=가진 몸 ID+1. 이벤트 0=줍기, 1=설치됨(arg=몸 ID).
    private uint mpId;
    private BallState mpState;
    private float mpOwner;
    private PlayerEnergyReceiver mpCarrier; // 마지막으로 이 볼을 든 몸(내려놓기 통지용)

    private void OnDestroy() => MpSync.Unregister(mpId, this);

    public void MpRequestPickup(PlayerEnergyReceiver r) => MpSync.SendEvent(mpId, 0, Vector3.zero, MpSync.BodyId(r));
    public void MpNotifyInstalled(PlayerEnergyReceiver r) => MpSync.SendEvent(mpId, 1, Vector3.zero, MpSync.BodyId(r));

    public void OnMpEvent(int kind, Vector3 data, uint arg)
    {
        if (!MpSync.IsServer || !MpSync.SenderOwnsBody(arg)) return;
        if (kind == 0 && State == BallState.Ground) MpSetState(BallState.Carried, arg + 1f);
        else if (kind == 1 && State == BallState.Carried && Mathf.Approximately(mpOwner, arg + 1f))
        {
            MpSetState(BallState.Installed, arg + 1f);
            Respawn();
        }
    }

    private void MpSetState(BallState s, float owner)
    {
        MpSync.Publish(mpId, 1, owner);
        MpSync.Publish(mpId, 0, (int)s);
        mpOwner = owner;
        mpState = s;
        MpApplyState();
    }

    public void OnMpValue(int channel, float value)
    {
        if (channel == 1) mpOwner = value;
        else if (channel == 0) { mpState = (BallState)(int)value; MpApplyState(); }
    }

    private void MpApplyState()
    {
        PlayerMover m = mpOwner > 0f ? MpSync.MoverById((uint)(mpOwner - 1f)) : null;
        PlayerEnergyReceiver r = null;
        if (m != null && !m.TryGetComponent(out r)) r = m.gameObject.AddComponent<PlayerEnergyReceiver>();
        if (mpState == BallState.Carried) { SetCarried(r); if (r != null) r.MpCarry(this); mpCarrier = r; }
        else
        {
            // 서버는 주인(채널 1)을 0으로 먼저 보내고 상태를 보내므로, 여기선 r이 이미 null일 수 있다 — 마지막으로 든 몸에서 내린다
            if (r != null) r.MpDrop(this);
            if (mpCarrier != null && mpCarrier != r) mpCarrier.MpDrop(this);
            mpCarrier = null;
            if (mpState == BallState.Installed) SetInstalled(r);
            else SetGround(originPosition);
        }
    }

    private void Awake()
    {
        groundPosition = transform.position;
        originPosition = transform.position;
        renderers = GetComponentsInChildren<Renderer>();
        colliders = GetComponentsInChildren<Collider>();
        zone = GetComponentInParent<SectorController>();
        mpId = MpSync.Register(this); // 재접속이면 여기서 곧바로 서버 상태가 적용된다 — 위 초기화가 먼저여야 한다
    }

    private System.Action onInteract;

    private void OnEnable() => InteractionController.Register(this);
    private void OnDisable() => InteractionController.Unregister(this);

    // 바닥에 있고 조작 중인 플레이어가 근접해 있을 때만 E 탭 "줍기"를 올린다. 이미 다른 볼을 들고 있으면
    // 회색 사유로 보여 준다(무반응 금지). 우선순위는 블록·패널보다 낮다(통합안 §3).
    public void CollectActions(System.Collections.Generic.List<InteractionAction> into)
    {
        if (State != BallState.Ground || nearbyReceiver == null) return;
        if (Time.time - nearbySeenTime > Time.fixedDeltaTime * 2.5f) return;
        if (!nearbyReceiver.IsControlledByLocalPlayer) return;

        EnergyBall carried = nearbyReceiver.CarriedBall;
        onInteract ??= () => nearbyReceiver.TryPickup(this);
        into.Add(new InteractionAction
        {
            channel = InteractionChannel.Hand, trigger = InteractionTrigger.Tap,
            verb = color == EnergyColor.Orange ? "주황 에너지볼 줍기" : "파랑 에너지볼 줍기",
            enabled = carried == null,
            reason = carried != null ? $"이미 {carried.color} 에너지볼을 들고 있어 주울 수 없습니다." : null,
            priority = InteractionPriority.EnergyBall,
            distance = Vector3.Distance(nearbyReceiver.transform.position, transform.position),
            execute = onInteract,
        });
    }

    // 이 볼이 놓인 포탈 구역(맵4 S6 섹터). 든 몸이 이 구역을 벗어나면 볼을 원래 자리로 돌린다 — 볼을 들고 나가 버리면
    // 구역에 남은 사람이 못 쓰고, 밖에선 놓을 면도 없다(2026-12-05 요청). 섹터가 없는 씬(SampleScene)은 해당 없음.
    private SectorController zone;

    private void Update()
    {
        // [멀티] 든 채 접속이 끊기면 내려놓기가 오지 않는다 — 서버가 원래 자리로 돌린다
        if (State == BallState.Carried && MpSync.IsServer && MpSync.MoverById((uint)(mpOwner - 1f)) == null)
            MpSetState(BallState.Ground, 0f);
        if (State == BallState.Carried && zone != null) ReturnIfCarriedOutside();
        if (State != BallState.Ground) return;

        float y = groundPosition.y + Mathf.Sin(Time.time * bobSpeed) * bobHeight;
        transform.position = new Vector3(groundPosition.x, y, groundPosition.z);
        transform.Rotate(Vector3.up, spinSpeed * Time.deltaTime, Space.World);
    }

    private void OnTriggerStay(Collider other)
    {
        if (State != BallState.Ground) return;

        PlayerShapeIdentity identity = other.GetComponentInParent<PlayerShapeIdentity>();
        if (identity == null || !MpSync.IsOwnBody(identity)) return; // 줍기 안내는 내 몸 기준이다

        PlayerEnergyReceiver receiver = identity.GetComponent<PlayerEnergyReceiver>();
        if (receiver == null) receiver = identity.gameObject.AddComponent<PlayerEnergyReceiver>();

        nearbyReceiver = receiver;
        nearbySeenTime = Time.time;
    }

    private void ReturnIfCarriedOutside()
    {
        if (MpSync.Active)
        {
            if (!MpSync.IsServer) return; // 서버가 판정한다 — 남의 몸 위치도 서버 화면 기준
            PlayerMover m = MpSync.MoverById((uint)(mpOwner - 1f));
            if (m != null && !PlayerEnergyReceiver.InsideSector(zone, m.transform.position)) MpSetState(BallState.Ground, 0f);
            return;
        }
        if (Owner == null || PlayerEnergyReceiver.InsideSector(zone, Owner.transform.position)) return;
        Owner.MpDrop(this); // 손에서 내려놓기(싱글도 같은 함수)
        SetGround(originPosition);
    }

    public void SetCarried(PlayerEnergyReceiver owner)
    {
        // 재생성 대기 코루틴이 남아 있다면 나중에 끝나면서 손에 든 볼을 뜬금없이 원위치에 떨어뜨리는
        // 경합을 막는다.
        StopAllCoroutines();
        State = BallState.Carried;
        Owner = owner;
        SetVisible(false);
    }

    public void SetInstalled(PlayerEnergyReceiver owner)
    {
        State = BallState.Installed;
        Owner = owner;
        SetVisible(false);
    }

    /// <summary>Ground 상태로 되돌린다(재생성 때 원래 배치 자리로). 호출자가 위치를 정한다.</summary>
    public void SetGround(Vector3 position)
    {
        State = BallState.Ground;
        Owner = null;
        groundPosition = position;
        transform.position = position;
        SetVisible(true);
    }

    /// <summary>포탈로 설치(=사용)되어 <see cref="SetInstalled"/>로 넘어갈 때 함께 부른다 — 레벨에 최초 배치된 자리로,
    /// 즉시가 아니라 <see cref="respawnDelaySeconds"/> 뒤에 되돌아간다.</summary>
    public void Respawn()
    {
        StopAllCoroutines();
        StartCoroutine(RespawnAfterDelay());
    }

    private System.Collections.IEnumerator RespawnAfterDelay()
    {
        yield return new WaitForSeconds(respawnDelaySeconds);
        if (MpSync.IsServer) MpSetState(BallState.Ground, 0f);
        else SetGround(originPosition);
    }

    private void SetVisible(bool visible)
    {
        foreach (Renderer r in renderers) if (r != null) r.enabled = visible;
        foreach (Collider c in colliders) if (c != null) c.enabled = visible;
    }
}
