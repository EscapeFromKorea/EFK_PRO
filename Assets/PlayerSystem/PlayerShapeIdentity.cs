using UnityEngine;

/// <summary>
/// 플레이어 Root에 부착. 자신의 PlayerShapeStats 에셋을 참조해 Start에서 이속/점프높이/질량/물리
/// 머티리얼(마찰·반발)을 적용하고, 도형 종류(Kind)를 외부에 노출한다(요구사항 #2·#6·#7).
///
/// 기믹은 닿은 Collider에서 GetComponentInParent&lt;PlayerShapeIdentity&gt;()로 이 컴포넌트를 찾아
/// Kind로 누가 닿았는지 판별한다(CompareTag 하드코딩 대신). 스탯이 에셋에 있으므로 값 조정에
/// 재컴파일이 필요 없다.
/// </summary>
public class PlayerShapeIdentity : MonoBehaviour
{
    [Tooltip("이 플레이어의 도형 스탯 에셋. 이속/점프높이/질량/마찰/반발을 여기서 읽어 적용한다.")]
    public PlayerShapeStats stats;

    [Tooltip("물리 머티리얼(마찰/반발)을 적용할 솔리드 콜라이더(Player_Collider).")]
    public Collider solidCollider;

    /// <summary>기믹이 조회하는 도형 종류. stats가 없으면 Sphere로 간주.</summary>
    public PlayerShapeStats.ShapeKind Kind =>
        stats != null ? stats.kind : PlayerShapeStats.ShapeKind.Sphere;

    void Start()
    {
        if (stats == null)
        {
            Debug.LogWarning($"[PlayerShapeIdentity] '{name}'에 PlayerShapeStats가 지정되지 않아 스탯을 적용하지 못했습니다.");
            return;
        }

        Rigidbody rb = GetComponent<Rigidbody>();
        if (rb != null) rb.mass = stats.mass;

        PlayerMover mover = GetComponent<PlayerMover>();
        if (mover != null) mover.moveSpeed = stats.moveSpeed;

        PlayerJump jump = GetComponent<PlayerJump>();
        if (jump != null) jump.jumpHeight = stats.jumpHeight;

        if (solidCollider != null)
        {
            // 이 오브젝트 전용 인스턴스 재질(공유 에셋/다른 콜라이더 오염 방지).
            solidCollider.material = new PhysicsMaterial($"{name}_Physic")
            {
                staticFriction = stats.friction,
                dynamicFriction = stats.friction,
                frictionCombine = PhysicsMaterialCombine.Average,
                bounciness = stats.bounciness,
                bounceCombine = PhysicsMaterialCombine.Minimum
            };
            // 각진 도형(정육면체·정사면체)은 옆면 접촉의 마찰을 없앤다 — 아래 SlipOnWalls
            if (Kind != PlayerShapeStats.ShapeKind.Sphere) solidCollider.hasModifiableContacts = true;
        }
    }

    // 벽으로 방향키를 누르면 이동 속도가 매 스텝 벽 안쪽으로 들어가고, 그 접촉의 마찰이 점프 상승과 벽 따라 미끄러짐을
    // 지웠다(2026-12-25 실측: 정육면체 점프 1.15→0, 벽 따라 3.5→0.01/s). 바닥 접촉은 그대로 두고 옆면만 마찰 0·수평 법선으로 만든다.
    // 구는 굴러서 벽을 타는 연출(PlayerMover.wallBumpHeight)이 이 마찰을 쓰므로 건드리지 않는다.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void HookContacts()
    {
        Physics.ContactModifyEvent -= SlipOnWalls;
        Physics.ContactModifyEvent += SlipOnWalls;
        Physics.ContactModifyEventCCD -= SlipOnWalls;
        Physics.ContactModifyEventCCD += SlipOnWalls;
    }

    // 물리 스레드에서 불린다 — Unity 객체를 만지지 않는다. hasModifiableContacts를 켠 콜라이더는 각진 도형뿐이다.
    private static void SlipOnWalls(PhysicsScene scene, Unity.Collections.NativeArray<ModifiableContactPair> pairs)
    {
        for (int i = 0; i < pairs.Length; i++)
        {
            ModifiableContactPair pair = pairs[i];
            for (int c = 0; c < pair.contactCount; c++)
            {
                Vector3 n = pair.GetNormal(c);
                if (Mathf.Abs(n.y) >= 0.5f) continue; // 바닥·천장
                // 정사면체의 기울어진 옆면이 벽에 물리면 법선이 아래로 기울어(y≈-0.31) 마찰 없이도 상승을 깎는다 — 수평으로 눕힌다
                pair.SetNormal(c, new Vector3(n.x, 0f, n.z).normalized);
                pair.SetStaticFriction(c, 0f);
                pair.SetDynamicFriction(c, 0f);
            }
        }
    }
}
