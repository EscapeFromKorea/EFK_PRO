using UnityEngine;

/// <summary>
/// 순서 레버 위에 그 레버의 기호(파도·달·십자)를 선으로 그려 띄운다 — 어느 레버가 어느 기호인지 레버만 보고 알 수 있게
/// (2026-12-03 플레이테스트 요청, 2026-12-05 결정). 기호 이름은 같은 씬의 대응표(CorrespondenceMap.symbolNames)를 따른다.
/// 저장소에 한글 폰트가 없어 글자 대신 LineRenderer 도형으로 그린다. 표시 전용, 판정과 무관. SequenceLever가 Start에서 붙인다.
/// </summary>
public class LeverSymbolIcon : MonoBehaviour
{
    const float Size = 0.6f, Width = 0.08f, Lift = 1.2f;

    Transform icon;

    public static void Attach(SequenceLever lever)
    {
        if (lever.GetComponent<LeverSymbolIcon>() != null) return;
        string[] names = IsolationSymbols.DefaultNames;
        foreach (CorrespondenceMap m in Object.FindObjectsByType<CorrespondenceMap>(FindObjectsSortMode.None))
            if (m.gameObject.scene == lever.gameObject.scene) { names = m.symbolNames; break; }
        lever.gameObject.AddComponent<LeverSymbolIcon>().Build(IsolationSymbols.NameOf(names, lever.leverNumber), lever.leverNumber);
    }

    void Build(string symbol, int number)
    {
        float top = transform.position.y;
        foreach (Renderer r in GetComponentsInChildren<Renderer>()) top = Mathf.Max(top, r.bounds.max.y);
        // 레버(lever_pivot)는 축마다 배율이 달라(맵4 S2: 0.22/0.11/0.23) 자식으로 붙이면 기호가 찌그러지고 회전 때 비틀린다 —
        // 부모 없이 레버와 같은 씬에 둔다(씬이 내려가면 같이 사라진다).
        icon = new GameObject("LeverSymbolIcon_" + number).transform;
        UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(icon.gameObject, gameObject.scene);
        icon.position = new Vector3(transform.position.x, top + Lift, transform.position.z);

        switch (symbol)
        {
            case "파도": Line(new Color(0.3f, 0.7f, 1f), Wave()); break;
            case "달": Line(new Color(1f, 0.9f, 0.3f), Crescent()); break;
            case "십자":
                Color red = new Color(1f, 0.35f, 0.35f);
                Line(red, new[] { new Vector3(-Size, 0f), new Vector3(Size, 0f) });
                Line(red, new[] { new Vector3(0f, -Size), new Vector3(0f, Size) });
                break;
            default: // 이름이 바뀌어 모양이 없으면 레버 번호만큼 점(짧은 막대)을 찍는다
                for (int i = 0; i < number; i++)
                {
                    float x = (i - (number - 1) * 0.5f) * 0.4f;
                    Line(Color.white, new[] { new Vector3(x, -0.15f), new Vector3(x, 0.15f) });
                }
                break;
        }
    }

    static Vector3[] Wave()
    {
        var p = new Vector3[17];
        for (int i = 0; i < p.Length; i++)
        {
            float t = i / (p.Length - 1f);
            p[i] = new Vector3((t * 2f - 1f) * Size, Mathf.Sin(t * Mathf.PI * 4f) * Size * 0.35f);
        }
        return p;
    }

    static Vector3[] Crescent()
    {
        // 바깥 원호(반지름 Size)와 안쪽 원호(오른쪽으로 비킨 작은 원)를 이어 초승달 외곽선을 만든다.
        const int n = 12;
        var p = new Vector3[n * 2 + 1];
        for (int i = 0; i <= n; i++)
        {
            float a = Mathf.Lerp(60f, 300f, i / (float)n) * Mathf.Deg2Rad;
            p[i] = new Vector3(Mathf.Cos(a), Mathf.Sin(a)) * Size;
        }
        for (int i = 1; i <= n; i++)
        {
            float a = Mathf.Lerp(300f, 60f, i / (float)n) * Mathf.Deg2Rad;
            p[n + i] = new Vector3(Size * 0.45f + Mathf.Cos(a) * Size * 0.75f, Mathf.Sin(a) * Size * 0.87f);
        }
        return p;
    }

    void Line(Color c, Vector3[] points)
    {
        var lr = new GameObject("Stroke").AddComponent<LineRenderer>();
        lr.transform.SetParent(icon, false);
        lr.useWorldSpace = false;
        lr.positionCount = points.Length;
        lr.SetPositions(points);
        lr.widthMultiplier = Width;
        lr.numCapVertices = 4;
        lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        lr.sharedMaterial = SharedMaterial();
        lr.startColor = lr.endColor = c;
    }

    static Material mat;
    static Material SharedMaterial() => mat != null ? mat : (mat = new Material(Shader.Find("Sprites/Default")));

    void OnDestroy() { if (icon != null) Destroy(icon.gameObject); }

    // 어느 방향에서 봐도 읽히게 카메라를 향한다.
    void LateUpdate()
    {
        Camera cam = Camera.main;
        if (icon != null && cam != null) icon.rotation = cam.transform.rotation;
    }
}
