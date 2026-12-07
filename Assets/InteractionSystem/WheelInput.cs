using UnityEngine;

/// <summary>
/// 마우스 휠 입력 공용 창구(태엽 축·실 길이·투석기 당김). 맥에서 "트랙패드는 되는데 마우스 휠은 안 먹는다"(2026-12-03 플레이테스트,
/// 원인 미확인)를 대비해 Input.GetAxis가 0이면 mouseScrollDelta로 보완하고, 실제로 들어온 값을 로그(Player.log 앞 30건)와
/// QA 콘솔 화면에 남긴다 — 맥 테스트 결과로 원인을 확정한 뒤 이 보완을 정리한다.
/// 단위는 기존과 같은 "Mouse ScrollWheel" 축 값(윈도우 휠 한 눈금 ≈ ±0.1)이다.
/// </summary>
public static class WheelInput
{
    const float AxisPerNotch = 0.1f; // InputManager "Mouse ScrollWheel" 감도 — mouseScrollDelta 한 눈금(1)을 축 값으로 바꾼다

    static int frame = -1;
    static float value;
    static int logged;

    /// <summary>마지막으로 0이 아니던 원시 값(진단용).</summary>
    public static float LastAxis { get; private set; }
    public static float LastDelta { get; private set; }

    /// <summary>이번 프레임의 휠 값. 같은 프레임에 여러 곳이 불러도 같은 값을 준다.</summary>
    public static float Delta()
    {
        if (frame == Time.frameCount) return value;
        frame = Time.frameCount;
        float axis = Input.GetAxis("Mouse ScrollWheel");
        float raw = Input.mouseScrollDelta.y;
        value = axis != 0f ? axis : raw * AxisPerNotch;
        if (axis != 0f || raw != 0f)
        {
            LastAxis = axis;
            LastDelta = raw;
            if (logged++ < 30) Debug.Log($"[Wheel] axis={axis:F3} scrollDelta={raw:F3} → {value:F3} ({SystemInfo.operatingSystem})");
        }
        return value;
    }
}
