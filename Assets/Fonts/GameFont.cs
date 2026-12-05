using UnityEngine;

/// <summary>
/// 화면 글씨(IMGUI) 기본 글꼴을 Pretendard(OFL, Assets/Fonts/Pretendard-LICENSE.txt)로 맞춘다. 저장소에 한글 글꼴이 없어
/// OS 대체 글꼴로 한글을 그리던 탓에 맥에서 글씨가 깨졌다(2026-12-03 플레이테스트, 2026-12-05 맥 호환 작업).
/// 기본 스킨의 글꼴을 바꾸므로 font를 따로 지정하지 않은 모든 GUIStyle(new GUIStyle(GUI.skin.label) 포함)에 적용된다.
/// 굵은 글씨는 Regular 한 벌로 Unity가 합성한다(파일 크기 절약).
/// </summary>
[DefaultExecutionOrder(-10000)]
public class GameFont : MonoBehaviour
{
    static Font font;
    static bool loaded;

    /// <summary>한글이 들어 있는 기본 글꼴(없으면 null — OS 대체 글꼴로 그려진다).</summary>
    public static Font Korean
    {
        get
        {
            if (!loaded) { loaded = true; font = Resources.Load<Font>("Pretendard-Regular"); }
            return font;
        }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void Bootstrap()
    {
        var go = new GameObject("GameFont");
        DontDestroyOnLoad(go);
        go.AddComponent<GameFont>();
    }

    void OnGUI()
    {
        if (Korean != null && GUI.skin.font != Korean) GUI.skin.font = Korean;
    }
}
