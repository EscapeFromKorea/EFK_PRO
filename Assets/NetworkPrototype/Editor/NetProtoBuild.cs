using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

public static class NetProtoBuild
{
    // 배치모드: -executeMethod NetProtoBuild.BuildWin  (개발용 빌드여야 패킷 지연 시뮬레이터가 켜진다)
    public static void BuildWin() => Build(BuildTarget.StandaloneWindows64, "C:/TheAxiom/netproto_build/NetProto.exe");

    // 배치모드: -executeMethod NetProtoBuild.BuildMac — 윈도우에서 맥 빌드(Mono, 인텔·애플 실리콘 공용). 서명이 없어 맥에서 처음 열 때
    // "확인되지 않은 개발자" 허용이 필요하다(2026-12-05 맥 호환 작업).
    public static void BuildMac() => Build(BuildTarget.StandaloneOSX, "C:/TheAxiom/netproto_build_mac/NetProto.app");

    static void Build(BuildTarget target, string path)
    {
        var opts = new BuildPlayerOptions
        {
            scenes = new[] { "Assets/Scenes/MpHome.unity", "Assets/Scenes/IsolationRescue_Test_local.unity", // 평지 모드는 런타임에 월드를 갈아끼우므로 아무 씬이나 하나
                "Assets/Scenes/Map1_DayDream/Map1_DayDream.unity", "Assets/KitchenTeamTrial/Map2KitchenTeamTrial.unity",
                "Assets/Scenes/Map3_ToyWorld/Scenes/Map3_ToyWorld.unity", "Assets/Scenes/Map4_Laboratory/Scenes/Map4_Master.unity",
                "Assets/Scenes/Map4_Laboratory/Scenes/Sectors/Map4_S1.unity", "Assets/Scenes/Map4_Laboratory/Scenes/Sectors/Map4_S2.unity",
                "Assets/Scenes/Map4_Laboratory/Scenes/Sectors/Map4_S3.unity", "Assets/Scenes/Map4_Laboratory/Scenes/Sectors/Map4_S4.unity",
                "Assets/Scenes/Map4_Laboratory/Scenes/Sectors/Map4_S5.unity", "Assets/Scenes/Map4_Laboratory/Scenes/Sectors/Map4_S6.unity",
                "Assets/Scenes/Map4_Laboratory/Scenes/Sectors/Map4_S7.unity", "Assets/Scenes/Map4_Laboratory/Scenes/Sectors/Map4_S8.unity" }, // Map4Director가 시작 때 섹터를 이름으로 추가 로드한다
            locationPathName = path,
            target = target,
            options = BuildOptions.Development,
        };
        var r = BuildPipeline.BuildPlayer(opts);
        Debug.Log("[NetProto] 빌드 결과: " + r.summary.result + " 오류=" + r.summary.totalErrors);
        EditorApplication.Exit(r.summary.result == BuildResult.Succeeded ? 0 : 1);
    }
}
