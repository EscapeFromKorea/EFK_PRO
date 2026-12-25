using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>동적 퍼즐 오브젝트의 최초 안전 상태를 보관한다.
/// 딱딱 블록(<see cref="SnapBlock"/>)은 낙하하면 잠시 더 떨어진 뒤, 처음 자리에 "유령"(충돌 없음)으로 서서히 나타난다.
/// 자리에 플레이어나 다른 블록이 있으면 반투명으로 기다렸다가 비켜지면 실체가 된다.</summary>
public sealed class PuzzleResettable : MonoBehaviour, IPuzzleResettable, IMpSynced
{
    public float autoResetBelowY = -8f;
    public bool resetScale;

    [Header("딱딱 블록 리스폰 연출")]
    [Tooltip("낙하 판정 뒤 이 시간(초) 동안 더 떨어지고 나서 처음 자리로 돌아온다.")]
    public float fallRespawnDelay = 2.5f;
    [Tooltip("투명 → 불투명까지 걸리는 시간(초).")]
    public float fadeInSeconds = 1f;
    [Tooltip("자리가 막혀 있는 동안의 불투명도.")]
    [Range(0.1f, 0.9f)] public float blockedAlpha = 0.35f;

    private Rigidbody body;
    private Vector3 resetPosition;
    private Quaternion resetRotation;
    private Vector3 resetLocalScale;
    private bool captured;
    private bool resetPending;
    private float fallResetAt = -1f;

    private SnapBlock snap;
    private bool ghost;
    private float alpha;
    private bool kinematicBeforeGhost;
    private Collider[] ghostColliders;
    private Renderer[] ghostRenderers;
    private Material[][] ghostOriginals;
    private readonly List<(Material mat, Color color)> ghostCopies = new List<(Material, Color)>();

    // [멀티] 채널 0: 0 = 실체, 그 외 = 유령 회차 × 2 + (서버 쪽 자리가 막혔으면 1). 판정은 서버, 연출은 각 PC.
    private uint mpId;
    private int ghostRound;
    private bool serverGhost;
    private bool serverBlocked;

    public bool IsGhost => ghost;
    public bool NeedsAutomaticReset => !MpSync.IsClient && captured && !resetPending && !ghost && fallResetAt < 0f &&
                                       transform.position.y < autoResetBelowY;

    private void Awake()
    {
        CaptureResetState();
        snap = GetComponent<SnapBlock>();
        if (snap != null) mpId = MpSync.Register(this);
    }

    private void OnDestroy()
    {
        if (snap != null) MpSync.Unregister(mpId, this);
    }

    public void CaptureResetState()
    {
        body = GetComponent<Rigidbody>();
        resetPosition = body != null ? body.position : transform.position;
        resetRotation = body != null ? body.rotation : transform.rotation;
        resetLocalScale = transform.localScale;
        captured = true;
    }

    /// <summary>낙하 판정(높이·초기화 볼륨)용. 딱딱 블록은 조금 더 떨어진 뒤 되돌리고, 나머지는 바로 되돌린다.</summary>
    public void RequestFallReset()
    {
        if (MpSync.IsClient || resetPending || ghost) return;
        if (snap == null || !isActiveAndEnabled) { ResetPuzzleObject(); return; }
        if (fallResetAt < 0f) fallResetAt = Time.time + fallRespawnDelay;
    }

    public void ResetPuzzleObject()
    {
        if (resetPending || MpSync.IsClient) return; // 퍼즐 물체는 서버 권한이다(자세는 MpBodySync가 전한다)
        fallResetAt = -1f;
        if (!captured) CaptureResetState();
        // 누가 들거나 도킹한 블록은 그쪽이 움직이고 있어 되돌리지 않는다(놓은 뒤 다시 낙하·초기화하면 된다)
        if (snap != null && !snap.enabled && !ghost) return;
        // Release through the existing SnapBlock API before teleporting either joint body.
        if (snap != null && isActiveAndEnabled)
        {
            EndGhost();
            snap.DetachAll();
            resetPending = true;
            StartCoroutine(ResetAfterJointDestruction());
            return;
        }
        ApplyResetPose();
    }

    private IEnumerator ResetAfterJointDestruction()
    {
        // SnapBlock.DetachAll uses Destroy(joint), whose native constraint survives until frame end.
        // Wait before teleporting, otherwise the still-live constraint projects the body back.
        yield return null;
        ApplyResetPose();
        resetPending = false;
        ghostRound++;
        BeginGhost();
        PublishGhost(Occupied());
    }

    private void ApplyResetPose()
    {
        transform.SetPositionAndRotation(resetPosition, resetRotation);
        if (body != null)
        {
            if (!body.isKinematic)
            {
                body.linearVelocity = Vector3.zero;
                body.angularVelocity = Vector3.zero;
            }
            body.position = resetPosition;
            body.rotation = resetRotation;
            body.Sleep();
        }
        if (resetScale) transform.localScale = resetLocalScale;
        Physics.SyncTransforms();
    }

    private void OnDisable()
    {
        resetPending = false;
        fallResetAt = -1f;
        EndGhost();
    }

    private void Update()
    {
        if (fallResetAt >= 0f && Time.time >= fallResetAt) ResetPuzzleObject();
        if (!ghost) return;

        bool blocked = Occupied();
        if (MpSync.IsClient) blocked |= serverBlocked;
        else PublishGhost(blocked);

        float target = blocked ? blockedAlpha : 1f;
        alpha = Mathf.MoveTowards(alpha, target, Time.deltaTime / Mathf.Max(0.01f, fadeInSeconds));
        SetAlpha(alpha);
        if (blocked || alpha < 1f || (MpSync.IsClient && serverGhost)) return;
        EndGhost();
        if (MpSync.IsServer) MpSync.Publish(mpId, 0, 0f);
    }

    private void PublishGhost(bool blocked)
    {
        if (MpSync.IsServer) MpSync.Publish(mpId, 0, ghostRound * 2 + (blocked ? 1 : 0));
    }

    public void OnMpValue(int channel, float value)
    {
        if (channel != 0) return;
        int v = (int)value;
        serverGhost = v != 0;
        serverBlocked = (v & 1) != 0;
        if (v == 0) return; // 실체화는 Update에서 — 내 PC에서 몸이 겹쳐 있으면 벗어날 때까지 유지한다
        if (v / 2 != ghostRound) EndGhost(); // 새 회차면 처음부터 다시 나타난다
        ghostRound = v / 2;
        BeginGhost();
    }

    private void BeginGhost()
    {
        if (ghost || snap == null) return;
        ghost = true;
        alpha = 0f;
        snap.Ghost = true;
        snap.enabled = false; // 들기·결합·도킹 후보에서 빠진다

        List<Collider> off = new List<Collider>();
        foreach (Collider c in GetComponentsInChildren<Collider>())
            if (c.enabled) { c.enabled = false; off.Add(c); }
        ghostColliders = off.ToArray();
        if (body != null)
        {
            kinematicBeforeGhost = body.isKinematic;
            body.isKinematic = true;
        }

        // 공유 머티리얼은 두고 복사본만 투명 모드로 바꾼다(ToyWorldShortcutPad와 같은 방식).
        ghostRenderers = GetComponentsInChildren<Renderer>();
        ghostOriginals = new Material[ghostRenderers.Length][];
        for (int i = 0; i < ghostRenderers.Length; i++)
        {
            ghostOriginals[i] = ghostRenderers[i].sharedMaterials;
            foreach (Material m in ghostRenderers[i].materials)
            {
                if (m == null || !m.HasProperty("_Color")) continue;
                ghostCopies.Add((m, m.GetColor("_Color")));
                m.SetFloat("_Mode", 3f);
                m.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
                m.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
                m.SetInt("_ZWrite", 0);
                m.EnableKeyword("_ALPHABLEND_ON");
                m.renderQueue = (int)RenderQueue.Transparent;
            }
        }
        SetAlpha(0f);
    }

    private void EndGhost()
    {
        if (!ghost) return;
        ghost = false;
        for (int i = 0; i < ghostRenderers.Length; i++)
            if (ghostRenderers[i] != null) ghostRenderers[i].sharedMaterials = ghostOriginals[i];
        foreach (var copy in ghostCopies)
            if (copy.mat != null) Destroy(copy.mat);
        ghostCopies.Clear();
        foreach (Collider c in ghostColliders)
            if (c != null) c.enabled = true;
        if (body != null)
        {
            body.isKinematic = MpSync.IsClient || kinematicBeforeGhost; // 참가자 PC의 블록은 늘 서버 자세를 따라간다
            if (!body.isKinematic) body.WakeUp();
        }
        if (snap != null)
        {
            snap.Ghost = false;
            snap.enabled = true;
        }
    }

    private void SetAlpha(float value)
    {
        foreach (var copy in ghostCopies)
        {
            if (copy.mat == null) continue;
            Color c = copy.color;
            c.a = copy.color.a * value;
            copy.mat.SetColor("_Color", c);
        }
    }

    // 블록 자리에 플레이어 몸이나 다른(실체) 블록이 겹쳐 있는가. 면이 닿기만 한 것은 겹침으로 치지 않는다.
    private bool Occupied()
    {
        BoxCollider box = GetComponent<BoxCollider>();
        Vector3 half = Vector3.Scale(box.size, transform.lossyScale) * 0.5f - Vector3.one * 0.03f;
        foreach (Collider other in Physics.OverlapBox(transform.TransformPoint(box.center), half, transform.rotation,
                     ~0, QueryTriggerInteraction.Ignore))
        {
            if (other.attachedRigidbody == body) continue;
            if (other.GetComponentInParent<PlayerMover>() != null || other.GetComponentInParent<SnapBlock>() != null) return true;
        }
        return false;
    }
}
