using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// 기차 마당 동쪽 ↔ 서쪽 지름길 발판. 동쪽 구역에 처음 누가 도착하면 서서히 나타나고(팀 전체에 영구),
/// 나타난 뒤에는 발판을 밟은 사람만 destination으로 건너간다. 서→동, 동→서 발판이 같은 컴포넌트를 쓴다.
///
/// 이동은 RespawnController.RespawnPlayer(몸, SectionSafePoint)를 그대로 쓴다 — 페이드·카메라 스냅·붙잡힘 해제·
/// 멀티(몸 주인 PC가 실행)가 전부 거기 있다. 이 경로는 <b>공용 체크포인트를 건드리지 않는다</b>(구간 복귀 규칙).
/// 대신 리스폰과 같은 부수 효과가 따른다: 도형 크기 기본값 복귀, PlayerRespawned 이벤트, 팀 리스폰 횟수 +1.
///
/// 판정은 서버(오프라인은 자신)만 한다. 참가자 몸은 서버의 복사본이 발판에 닿고, 서버가 그 몸의 주인 PC에 이동을 요청한다.
/// 켜짐 상태는 MpSync로 전원에게 맞춘다(CoopSwitch와 같은 방식). 늦게 합류·재접속해서 이미 켜진 상태를 받으면
/// 연출 없이 바로 보인다 — 나타나는 연출은 같은 판에서 실제로 켜지는 순간을 본 PC에서만 나온다.
/// </summary>
[RequireComponent(typeof(BoxCollider))]
public sealed class ToyWorldShortcutPad : MonoBehaviour, IMpSynced
{
    public SectionSafePoint destination;
    [Tooltip("이 영역에 플레이어가 처음 들어오면 발판이 켜진다(월드 좌표).")]
    public Vector3 arrivalCenter;
    public Vector3 arrivalHalfSize = new Vector3(2f, 2f, 2f);
    [Tooltip("켜지기 전에는 꺼 두는 겉모습(판·표지 전부). 충돌체는 이 오브젝트에 그대로 둔다.")]
    public GameObject visual;
    [Tooltip("겉모습이 투명에서 불투명으로 서서히 나타나는 시간(초).")]
    public float fadeInSeconds = 1.6f;
    [Tooltip("떠서 도는 표지(선택). 보이는 동안만 돌고 위아래로 흔들린다.")]
    public Transform spinner;
    public float spinDegreesPerSecond = 70f;
    public float bobHeight = 0.1f;
    [Tooltip("같은 몸이 연달아 밟힘 처리되는 것을 막는 시간(초). 페이드 아웃 동안 몸이 아직 발판 위에 있다.")]
    public float cooldownSeconds = 3f;

    public bool IsUnlocked { get; private set; }
    public bool IsFading { get; private set; }

    private uint syncId;
    private bool started;
    private Vector3 spinnerHome;
    private readonly Collider[] hits = new Collider[64]; // 구역 안 정적 충돌체(바닥·체크포인트 볼륨 등)가 많아도 플레이어가 잘리지 않게 넉넉히
    private readonly Dictionary<PlayerMover, float> readyAt = new Dictionary<PlayerMover, float>();

    private void Awake()
    {
        if (visual != null) visual.SetActive(false);
        if (spinner != null) spinnerHome = spinner.localPosition;
        syncId = MpSync.Register(this); // 재접속·늦은 합류면 여기서 켜짐이 연출 없이 적용된다
    }

    private void Start() => started = true;

    private void OnDestroy() => MpSync.Unregister(syncId, this);

    private void Update()
    {
        if (spinner == null || visual == null || !visual.activeInHierarchy) return;
        spinner.Rotate(0f, spinDegreesPerSecond * Time.deltaTime, 0f, Space.Self);
        spinner.localPosition = spinnerHome + Vector3.up * (Mathf.Sin(Time.time * 2f) * bobHeight);
    }

    private void FixedUpdate()
    {
        if (IsUnlocked || MpSync.IsClient) return;
        int count = Physics.OverlapBoxNonAlloc(arrivalCenter, arrivalHalfSize, hits, Quaternion.identity, ~0,
            QueryTriggerInteraction.Collide); // 플레이어의 트리거 콜라이더도 센다(체크포인트가 밟히는 기준과 같다)
        for (int i = 0; i < count; i++)
        {
            if (!hits[i].CompareTag("Player")) continue;
            Unlock(true);
            MpSync.Publish(syncId, 0, 1);
            return;
        }
    }

    private void OnTriggerStay(Collider other)
    {
        if (!IsUnlocked || destination == null || MpSync.IsClient || !other.CompareTag("Player")) return;
        PlayerMover mover = other.GetComponentInParent<PlayerMover>();
        if (mover == null || (readyAt.TryGetValue(mover, out float until) && Time.time < until)) return;
        RespawnController respawn = FindFirstObjectByType<RespawnController>();
        if (respawn == null) return;
        readyAt[mover] = Time.time + cooldownSeconds;
        respawn.RespawnPlayer(mover.gameObject, destination);
    }

    public void OnMpValue(int channel, float value)
    {
        if (channel == 0 && value > 0.5f) Unlock(started);
    }

    private void Unlock(bool animate)
    {
        if (IsUnlocked) return;
        IsUnlocked = true;
        if (visual == null) return;
        visual.SetActive(true);
        if (animate && fadeInSeconds > 0f) StartCoroutine(FadeIn());
    }

    // 겉모습의 머티리얼을 복사해 투명 모드로 바꾸고 알파를 0→1로 올린 뒤, 원래 공유 머티리얼로 되돌린다
    // (공유 에셋은 건드리지 않는다 — RespawnController의 페이드와 같은 방식).
    private IEnumerator FadeIn()
    {
        IsFading = true;
        Renderer[] renderers = visual.GetComponentsInChildren<Renderer>(true);
        var originals = new Material[renderers.Length][];
        var copies = new List<(Material mat, Color color)>();
        for (int i = 0; i < renderers.Length; i++)
        {
            originals[i] = renderers[i].sharedMaterials;
            Material[] instances = renderers[i].materials;
            foreach (Material m in instances)
            {
                if (m == null || !m.HasProperty("_Color")) continue;
                copies.Add((m, m.GetColor("_Color")));
                SetTransparent(m);
            }
        }
        SetAlpha(copies, 0f);

        for (float t = 0f; t < fadeInSeconds; t += Time.deltaTime)
        {
            SetAlpha(copies, Mathf.SmoothStep(0f, 1f, t / fadeInSeconds));
            yield return null;
        }

        for (int i = 0; i < renderers.Length; i++)
            if (renderers[i] != null) renderers[i].sharedMaterials = originals[i];
        foreach (var copy in copies) Destroy(copy.mat);
        IsFading = false;
    }

    private static void SetAlpha(List<(Material mat, Color color)> copies, float alpha)
    {
        foreach (var copy in copies)
        {
            if (copy.mat == null) continue;
            Color c = copy.color;
            c.a = alpha;
            copy.mat.SetColor("_Color", c);
        }
    }

    // Built-in Standard의 Opaque→Transparent 전환(RespawnController.SetTransparent와 같은 설정).
    private static void SetTransparent(Material m)
    {
        m.SetFloat("_Mode", 3f);
        m.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
        m.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
        m.SetInt("_ZWrite", 0);
        m.EnableKeyword("_ALPHABLEND_ON");
        m.renderQueue = (int)RenderQueue.Transparent;
    }

    private void OnDrawGizmosSelected()
    {
        Gizmos.color = new Color(0.3f, 1f, 0.6f, 0.5f);
        Gizmos.DrawWireCube(arrivalCenter, arrivalHalfSize * 2f);
        if (destination != null) Gizmos.DrawLine(transform.position, destination.transform.position);
    }
}
