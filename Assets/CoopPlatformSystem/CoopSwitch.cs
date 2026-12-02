using System;
using System.Collections.Generic;
using UnityEngine;

[RequireComponent(typeof(BoxCollider))]
public sealed class CoopSwitch : MonoBehaviour, IMpSynced
{
    public PlayerShapeStats.ShapeKind kind;
    public CoopSwitch[] requires = Array.Empty<CoopSwitch>();
    public GameObject[] reveal = Array.Empty<GameObject>();
    public GameObject[] conceal = Array.Empty<GameObject>();
    public Renderer indicator;
    public Material readyMaterial;
    [Tooltip("꺼짐(기본) = 한 번 밟으면 계속 켜짐(맵1). 켜짐 = 지정 도형이 밟고 있는 동안만 켜짐(맵3 기차 마당 동쪽).")]
    public bool hold;
    public bool IsSet { get; private set; }
    private uint syncId;
    private Material idleMaterial;
    private readonly HashSet<Rigidbody> pressing = new HashSet<Rigidbody>();

    private void Awake()
    {
        if (indicator != null) idleMaterial = indicator.sharedMaterial;
        syncId = MpSync.Register(this); // 재접속이면 여기서 켜진 상태가 적용된다 — 꺼진 색을 먼저 기억한다
    }

    private void OnDestroy() => MpSync.Unregister(syncId, this);

    private void OnTriggerEnter(Collider other)
    {
        if (hold) TryPress(other);
        else TrySet(other);
    }

    private void OnTriggerStay(Collider other)
    {
        if (!hold) TrySet(other);
    }

    private void OnTriggerExit(Collider other)
    {
        // 들어올 때와 같은 기준(솔리드 콜라이더)으로만 뺀다 — 도형의 트리거 콜라이더가 먼저 빠져도 아직 밟고 있는 것이다.
        if (hold && !other.isTrigger && other.attachedRigidbody != null) pressing.Remove(other.attachedRigidbody);
    }

    // 꺼진 몸(재접속·도형 교체)은 Exit가 안 오므로 매 스텝 걸러낸다.
    private void FixedUpdate()
    {
        if (!hold || MpSync.IsClient) return;
        pressing.RemoveWhere(body => body == null || !body.gameObject.activeInHierarchy);
        bool on = pressing.Count > 0;
        if (on == IsSet) return;
        Apply(on);
        MpSync.Publish(syncId, 0, on ? 1 : 0);
    }

    private void TrySet(Collider other)
    {
        if (IsSet || MpSync.IsClient || other.isTrigger || !AllSet(requires)) return;
        var shape = other.GetComponentInParent<PlayerShapeIdentity>();
        if (shape == null || shape.Kind != kind) return;
        Apply(true);
        MpSync.Publish(syncId, 0, 1);
    }

    // 켜고 끄는 건 FixedUpdate가 pressing 개수로 정한다.
    private void TryPress(Collider other)
    {
        if (MpSync.IsClient || other.isTrigger || other.attachedRigidbody == null || !AllSet(requires)) return;
        var shape = other.GetComponentInParent<PlayerShapeIdentity>();
        if (shape != null && shape.Kind == kind) pressing.Add(other.attachedRigidbody);
    }

    public void OnMpValue(int channel, float value)
    {
        if (channel != 0) return;
        if (value > 0.5f) Apply(true);
        else if (hold) Apply(false);
    }

    private void Apply(bool on)
    {
        if (IsSet == on) return;
        IsSet = on;
        if (indicator != null)
        {
            Material material = on ? readyMaterial : idleMaterial;
            if (material != null) indicator.sharedMaterial = material;
        }
        foreach (GameObject target in conceal)
            if (target != null) target.SetActive(!on);
        foreach (GameObject target in reveal)
            if (target != null) target.SetActive(on);
    }

    internal static bool AllSet(CoopSwitch[] switches)
    {
        foreach (CoopSwitch trigger in switches)
            if (trigger == null || !trigger.IsSet) return false;
        return true;
    }
}
