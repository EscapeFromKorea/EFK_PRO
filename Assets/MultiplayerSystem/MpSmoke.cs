#if DEVELOPMENT_BUILD
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// 개발 빌드 전용 자동 점검. 싱글: -spsmoke / 멀티: -mpsmoke host|client -slot N -map N -codefile 경로.
/// 맵 4 재접속 점검은 -map 3 -rejoin, 로딩 중 이탈 점검은 -loadleave, 방 생성·입장 점검은 -roomcheck.
/// 맵 1 재접속 점검은 -map 0에 -rejoin(일반 깃발) 또는 -rejointeam(팀 깃발·재접속 스폰)을 더한다.
/// 결과는 로그의 [Smoke] 줄. 기믹 조작감은 확인하지 못한다 — 진입·복귀·일시정지·컨트롤러·이동·스폰만 본다.
/// </summary>
public class MpSmoke : MonoBehaviour
{
    static string[] args;
    static string Arg(string k) { int i = Array.IndexOf(args, k); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Init()
    {
        args = Environment.GetCommandLineArgs();
        if (!args.Contains("-spsmoke") && Arg("-mpsmoke") == null) return;
        var go = new GameObject("MpSmoke");
        DontDestroyOnLoad(go);
        go.AddComponent<MpSmoke>();
    }

    int fails;
    readonly HashSet<string> errors = new HashSet<string>();

    void OnEnable() => Application.logMessageReceived += OnLog;
    void OnDisable() => Application.logMessageReceived -= OnLog;
    void OnLog(string m, string st, LogType t)
    {
        if ((t == LogType.Error || t == LogType.Exception) && !m.StartsWith("[Smoke]")) errors.Add(t + ": " + m.Split('\n')[0]);
    }

    void Check(bool ok, string what)
    {
        if (!ok) fails++;
        Debug.Log("[Smoke] " + (ok ? "PASS " : "FAIL ") + what);
    }

    void FlushErrors(string where)
    {
        foreach (var e in errors) Debug.Log($"[Smoke] LOGERR ({where}) {e}");
        errors.Clear();
    }

    IEnumerator Start()
    {
        Application.runInBackground = true;
        yield return Arg("-mpsmoke") != null ? Multi() : Single();
        Debug.Log($"[Smoke] DONE fails={fails}");
        Application.Quit(fails == 0 ? 0 : 1);
    }

    static IEnumerator Until(Func<bool> c, float timeout)
    {
        float end = Time.realtimeSinceStartup + timeout;
        while (!c() && Time.realtimeSinceStartup < end) yield return null;
    }

    static string Active => SceneManager.GetActiveScene().path;
    static IEnumerable<PlayerMover> Movers => FindObjectsByType<PlayerMover>(FindObjectsSortMode.None);
    static bool Map4Busy => FindFirstObjectByType<Map4Director>() != null && Movers.Any(m => m.TryGetComponent(out Rigidbody r) && !r.useGravity);

    void CheckControllers(string map)
    {
        Check(FindFirstObjectByType<InteractionController>() != null && FindFirstObjectByType<BlockCarryController>() != null
            && FindFirstObjectByType<CubeDockController>() != null && FindFirstObjectByType<FrictionStickerController>() != null
            && FindFirstObjectByType<SnapBlockController>() != null, map + " 자동 생성 컨트롤러 5종 존재");
    }

    IEnumerator WaitMap(int i)
    {
        string path = MpLobby.MapScenes[i];
        yield return Until(() => Active == path, 90f);
        Check(Active == path, $"맵{i + 1} 씬 진입 ({Active})");
        yield return null;
        yield return Until(() => !Map4Busy, 60f);
        yield return new WaitForSecondsRealtime(3f);
    }

    IEnumerator CheckPlayable(int i)
    {
        string n = "맵" + (i + 1);
        var startZone = RespawnZone.Active; // 이동 시험 전에 — 시작 지점에서 잡힌 체크포인트
        var all = Movers.ToArray();
        var ctl = all.Where(m => m.IsControlled).ToArray();
        Check(all.Length == 3, $"{n} 도형 3개 (실제 {all.Length})");
        Check(ctl.Length == 1, $"{n} 조작 도형 1개 (실제 {ctl.Length})");
        Check(FindFirstObjectByType<PlayerControlSwitcher>() != null, n + " Tab 전환기 존재");
        Check(!MpSync.Active && !(NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening), n + " 네트워크 비활성");
        CheckControllers(n);
        if (i == 3) Check(FindFirstObjectByType<Map4Director>().LoadedSectorCount == 8, "맵4 섹터 8개 로드");
        if (ctl.Length == 1)
        {
            var m = ctl[0]; var start = m.transform.position;
            m.UseRemoteInput = true; m.RemoteAxes = new Vector2(0, 1); m.RemoteYaw = m.transform.eulerAngles.y;
            yield return new WaitForSecondsRealtime(1f);
            m.RemoteAxes = Vector2.zero; m.UseRemoteInput = false;
            var d = m.transform.position - start; d.y = 0;
            Check(d.magnitude > 0.05f, $"{n} 조작 도형 이동 {d.magnitude:F2}m");
            Check(m.transform.position.y > start.y - 3f, $"{n} 추락 없음 (y {start.y:F1}→{m.transform.position.y:F1})");
        }
        // ESC 메뉴: 싱글은 시간이 멈추고, 닫으면 돌아온다. 메인화면으로 나가기가 켜져 있다.
        var pause = FindFirstObjectByType<PauseMenuController>();
        var t = typeof(PauseMenuController); var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        t.GetMethod("Open", flags).Invoke(pause, null);
        Check(Time.timeScale == 0f && InputGate.Blocked, n + " ESC 일시정지 시간 정지");
        Check(PauseMenuController.OnLeaveToMain != null, n + " 메인화면으로 나가기 활성");
        Check(PauseMenuController.OnReturnToLobby == null, n + " 싱글엔 대기 화면 버튼 없음");
        if (i == 0) Check(GameFont.Korean != null && GameFont.Korean.HasCharacter('가') && GameFont.Korean.HasCharacter('A'), "한글 글꼴(Pretendard) 로드·한글 글자 포함");
        t.GetMethod("Close", flags).Invoke(pause, null);
        Check(Time.timeScale == 1f && !InputGate.Blocked, n + " ESC 해제 후 복원");
        yield return null;
        if (i != 1 && ctl.Length == 1) yield return CheckStartCheckpoint(n, i, ctl[0], startZone);
        if (ctl.Length == 1) yield return CheckScaleReset(n, ctl[0]);
        if (ctl.Length == 1) yield return CheckThreadSingle(n, i);
        if (i == 3 && ctl.Length == 1)
        {
            // 싱글: 포탈 구역(S6) 밖에서 볼을 들고 있으면 곧바로 원래 자리로 돌아간다(2026-12-05). 시작 섹터 S1은 구역 밖이다
            var ball = FindFirstObjectByType<EnergyBall>();
            var r = ctl[0].GetComponent<PlayerEnergyReceiver>() ?? ctl[0].gameObject.AddComponent<PlayerEnergyReceiver>();
            r.TryPickup(ball);
            yield return new WaitForSecondsRealtime(0.3f);
            Check(ball.State == EnergyBall.BallState.Ground && r.CarriedBall == null, "맵4 싱글 볼 든 채 구역 밖 → 원래 자리로");
        }
    }

    // 싱글: 실 컨트롤러가 있는 맵(1·3, 2026-12-05부터 4도)에서 조작 도형이 고리에 매달렸다가 풀리면 조작이 돌아온다
    IEnumerator CheckThreadSingle(string n, int i)
    {
        var ctl = FindFirstObjectByType<DreamThreadController>();
        if (i == 3) Check(ctl != null && FindFirstObjectByType<ThreadPinPlacer>() != null, "맵4 싱글 실·핀 기믹 존재");
        if (ctl == null) yield break;
        var m = Movers.FirstOrDefault(x => x.IsControlled);
        if (m == null) yield break;
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var t = typeof(DreamThreadController);
        var ring = new GameObject("Smoke_ThreadRing").AddComponent<ThreadAnchor>();
        ring.connectRange = 0f;
        ring.transform.position = m.transform.position + Vector3.up * 2.5f;
        t.GetMethod("BeginHang", flags).Invoke(ctl, new object[] { m, m.GetComponent<Rigidbody>(), ring });
        yield return new WaitForSecondsRealtime(0.5f);
        Check(m.ExternallyDriven && t.GetField("state", flags).GetValue(ctl).ToString() == "Hanging", n + " 실 매달리기");
        t.GetMethod("Release", flags).Invoke(ctl, new object[] { false });
        Destroy(ring.gameObject);
        yield return new WaitForSecondsRealtime(0.5f);
        Check(!m.ExternallyDriven, n + " 실 풀면 조작 복귀");
        yield return new WaitForSecondsRealtime(1f);
    }

    // 시작 직후 체크포인트가 있는지, 있으면 다음 체크포인트 전에 떨어져도 거기로 돌아오는지 본다
    IEnumerator CheckStartCheckpoint(string n, int i, PlayerMover m, RespawnZone zone)
    {
        Debug.Log($"[Smoke] INFO {n} 시작 체크포인트: {(zone != null ? zone.name : "없음")}");
        if (i == 0) Check(zone != null && zone.name == "Checkpoint_P00", "맵1 시작 체크포인트");
        if (zone == null) yield break;
        var rb = m.GetComponent<Rigidbody>();
        var fall = new Vector3(m.transform.position.x, -40f, m.transform.position.z);
        rb.linearVelocity = Vector3.zero;
        rb.position = fall;
        m.transform.position = fall;
        yield return Until(() => m.transform.position.y > -5f, 20f);
        yield return Until(() => !m.ExternallyDriven, 15f);
        yield return new WaitForSecondsRealtime(1f);
        var p = m.transform.position;
        var c = zone.GetComponent<Collider>().bounds;
        Check(c.Contains(new Vector3(p.x, c.center.y, p.z)) && p.y > c.min.y - 2f, $"{n} 낙하 후 시작 체크포인트 복귀 {p:F2}");
    }

    static bool StoreFirstCheckpoint()
    {
        var zone = FindFirstObjectByType<RespawnZone>();
        var rc = FindFirstObjectByType<RespawnController>();
        if (zone == null || rc == null) return false;
        typeof(RespawnController).GetMethod("StoreCheckpoint", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(rc, new object[] { zone });
        return true;
    }

    // fade=true: R·피격과 같은 페이드 복귀, false: 낙하 복귀
    static bool Respawn(PlayerMover m, bool fade) => (bool)typeof(RespawnController)
        .GetMethod("TryRespawn", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
        .Invoke(FindFirstObjectByType<RespawnController>(), new object[] { m, fade, "smoke", !fade, null });

    IEnumerator CheckScaleReset(string n, PlayerMover m)
    {
        if (!StoreFirstCheckpoint()) { Debug.Log($"[Smoke] SKIP {n} 체크포인트 없음 — 크기 초기화 미확인"); yield break; }
        var shape = m.GetComponent<PlayerShapeController>();
        var rb = m.GetComponent<Rigidbody>();
        float s0 = m.transform.localScale.x, mass0 = rb.mass;
        foreach (bool fade in new[] { false, true })
        {
            string how = fade ? "R·피격(페이드)" : "낙하";
            shape.ToggleScale(PlayerShapeController.EScaleState.Grown);
            yield return new WaitForSecondsRealtime(1.5f);
            Check(m.transform.localScale.x > s0 * 1.2f, $"{n} 커짐 ({s0:F2}→{m.transform.localScale.x:F2})");
            Check(Respawn(m, fade), $"{n} {how} 복귀 시작");
            yield return Until(() => !m.ExternallyDriven, 12f);
            float y = m.transform.position.y;
            yield return new WaitForSecondsRealtime(1f);
            Check(shape.CurrentState == PlayerShapeController.EScaleState.Normal && Mathf.Abs(m.transform.localScale.x - s0) < 0.001f, $"{n} {how} 후 기본 크기 ({m.transform.localScale.x:F2})");
            Check(Mathf.Abs(rb.mass - mass0) < 0.001f, $"{n} {how} 후 기본 질량 ({rb.mass:F2})");
            Check(m.transform.position.y > y - 1f, $"{n} {how} 후 추락 없음 (y {y:F2}→{m.transform.position.y:F2})");
        }
    }

    static void Put(Transform me, Vector3 p) => Map2KitchenDraft.KitchenDraftController.MoveActor(me, p);

    // 맵 4 퍼즐: 배선 → 격리 → 에너지볼·포탈 → 혼합(역할) → 매니저 수면 → 열쇠·문 → 최종 탈출(팀 이동) → 클리어
    // 세 창이 같은 단계에 도착할 때까지 기다린다(참가 코드별 표시 파일)
    string lastCode;
    IEnumerator Barrier(string step, int slot, int parties = 3)
    {
        if (MpNet.I.Session != null) lastCode = MpNet.I.Session.Code;
        string prefix = Arg("-codefile") + "." + lastCode + "." + step + ".";
        File.WriteAllText(prefix + slot, "1");
        yield return Until(() => Enumerable.Range(0, parties).All(i => File.Exists(prefix + i)), 90f);
    }

    IEnumerator CheckLabPuzzlesMp(MpLobby L, int slot, bool host)
    {
        var me = NetProtoRunner.LocalPlayer;
        var mover = me.GetComponent<PlayerMover>();
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        yield return Barrier("start", slot);

        // 서버실은 전실에 도착해야 켜진다: 슬롯 0이 들어가면 전원의 장치가 켜진다
        var activator = FindObjectsByType<Lab_ActivateWhenPlayersReady>(FindObjectsSortMode.None).First(a => a.name.StartsWith("S7"));
        if (slot == 0) Put(me, activator.zone.bounds.center);

        // 배선: 슬롯 1이 맞는 쌍 하나를 연결하면 전원이 본다
        WiringPanel panel = null;
        yield return Until(() => (panel = FindObjectsByType<WiringPanel>(FindObjectsSortMode.None).Where(p => p.CurrentCircuit != null).OrderBy(p => p.name).FirstOrDefault()) != null, 10f);
        Check(panel != null, "맵4 배선 회로 공유");
        if (panel != null)
        {
            if (slot == 1)
            {
                var pair = panel.CurrentCircuit.pairs[0];
                panel.SelectOutput(panel.outputPorts.First(p => p.portId == pair.outputId));
                yield return Until(() => panel.SelectedOutput != null, 8f);
                panel.TrySelectInput(panel.inputPorts.First(p => p.portId == pair.inputId));
            }
            yield return Until(() => panel.Connections.Count > 0, 12f);
            Check(panel.Connections.Count > 0, "맵4 배선 연결 공유");
        }
        yield return Barrier("wiring", slot);

        // 격리 구출: 방장이 슬롯 1을 격리, 바깥 준비는 슬롯 2의 버튼
        var iso = FirstByName<IsolationRescueController>();
        var cube = MpSync.MoverById(MpSync.BodyId(FindObjectsByType<NetProtoPlayer>(FindObjectsSortMode.None).First(b => b.OwnerClientId == L.Owners[1])));
        // 준비 중 방 밖이면 격리가 취소되므로 실제로 방 안에 둔다
        if (slot == 1) Put(me, FindFirstObjectByType<Lab_IsolationFlow>().roleReturn.transform.parent.TransformPoint(new Vector3(-22f, 1f, 42f)));
        yield return new WaitForSecondsRealtime(1.5f);
        yield return Barrier("iso-in", slot);
        if (host) { iso.RequestCapture(cube.gameObject); iso.ReportDoorClosedSafe(); iso.SetReady(true); }
        yield return Until(() => iso.InsidePlayer == cube.gameObject, 12f);
        Check(iso.InsidePlayer == cube.gameObject, "맵4 격리 대상 공유");
        if (slot == 2)
        {
            var button = FindObjectsByType<IsolationReadyButton>(FindObjectsSortMode.None).First(b => !b.inside && b.controller == iso);
            typeof(IsolationInteractZone).GetMethod("PressOrRequest", flags).Invoke(button, null);
        }
        yield return Until(() => iso.Current == IsolationRescueController.State.InProgress, 12f);
        Check(iso.Current == IsolationRescueController.State.InProgress && iso.Timer.Remaining > 0f && iso.CurrentOrder[0] > 0, $"맵4 격리 시작·타이머·문제 공유 (남은 {iso.Timer.Remaining:F0}초)");
        yield return new WaitForSecondsRealtime(1f);
        yield return Barrier("iso", slot);
        if (host) iso.FullRestart();
        yield return Until(() => iso.Current == IsolationRescueController.State.Idle, 10f);

        // 에너지볼: 슬롯 2가 줍고 포탈을 설치한다
        Vector3 beforeBall = me.position; // 볼 단계가 끝나면 원래 자리로 돌려 다음 단계 조건을 예전과 같게 둔다
        var ball = FirstByName<EnergyBall>();
        var surface = FirstByName<PortalSurface>();
        if (slot == 2)
        {
            var receiver = me.GetComponent<PlayerEnergyReceiver>();
            if (receiver == null) receiver = me.gameObject.AddComponent<PlayerEnergyReceiver>();
            Put(me, ball.transform.position + Vector3.up * 1f); // 볼은 포탈 구역(S6) 안에서만 들고 있을 수 있다 — 밖에서 들면 곧바로 원래 자리로 돌아간다
            yield return new WaitForSecondsRealtime(0.3f);
            receiver.TryPickup(ball);
        }
        yield return Until(() => ball.State == EnergyBall.BallState.Carried, 12f);
        Check(ball.State == EnergyBall.BallState.Carried && ball.Owner != null, "맵4 에너지볼 줍기 공유");
        yield return Barrier("ball", slot);
        if (slot == 2)
        {
            surface.MpRequestPlace(ball.color, surface.Box.bounds.center);
            ball.MpNotifyInstalled(me.GetComponent<PlayerEnergyReceiver>());
        }
        System.Func<SpacePortal> portal = () => ball.color == EnergyColor.Orange ? SpacePortal.Orange : SpacePortal.Blue;
        yield return Until(() => portal() != null && portal().transform.parent == surface.transform, 12f);
        Check(portal() != null && portal().transform.parent == surface.transform, "맵4 포탈 설치 공유");
        if (slot == 2)
        {
            // 포탈 구역(S6) 안에서는 설치 소유 색이 남고, 밖으로 나가면 회수된다. 설치된 포탈은 그대로(2026-12-05 결정).
            var receiver = me.GetComponent<PlayerEnergyReceiver>();
            var installed = typeof(PlayerEnergyReceiver).GetProperty("InstalledColor");
            Vector3 home = me.position;
            Put(me, ball.transform.position + Vector3.up * 1f);
            installed.SetValue(receiver, (EnergyColor?)ball.color);
            yield return new WaitForSecondsRealtime(0.3f);
            Check(receiver.InstalledColor != null, "맵4 포탈 구역 안에선 포탈 능력 유지");
            FindFirstObjectByType<Map4Director>().TryGetSector(1, out var s1);
            Put(me, s1.spawnSlots[2].position + Vector3.up * 0.5f);
            yield return new WaitForSecondsRealtime(0.3f);
            Put(me, home);
            Check(receiver.InstalledColor == null && portal() != null, "맵4 포탈 구역 밖으로 나가면 능력 회수·포탈은 남음");
        }
        // 볼을 든 채 구역 밖으로 나가면 볼이 원래 자리로 돌아간다(2026-12-05 요청). 설치 후 재생성(5초)을 기다린 뒤 슬롯 2가 다시 든다
        yield return Until(() => ball.State == EnergyBall.BallState.Ground, 10f);
        Vector3 ballHome = ball.transform.position;
        if (slot == 2)
        {
            Put(me, ball.transform.position + Vector3.up * 1f);
            yield return new WaitForSecondsRealtime(0.3f);
            me.GetComponent<PlayerEnergyReceiver>().TryPickup(ball);
        }
        yield return Until(() => ball.State == EnergyBall.BallState.Carried, 10f);
        Check(ball.State == EnergyBall.BallState.Carried, "맵4 볼 다시 들기 공유");
        if (slot == 2)
        {
            Vector3 home2 = me.position;
            FindFirstObjectByType<Map4Director>().TryGetSector(1, out var s1b);
            Put(me, s1b.spawnSlots[2].position + Vector3.up * 0.5f);
            yield return Until(() => ball.State == EnergyBall.BallState.Ground, 5f);
            Check(me.GetComponent<PlayerEnergyReceiver>().CarriedBall == null, "맵4 볼 든 채 구역 밖 → 내 손에서 회수");
            Put(me, home2);
        }
        yield return Until(() => ball.State == EnergyBall.BallState.Ground, 8f);
        Check(ball.State == EnergyBall.BallState.Ground && (ball.transform.position - ballHome).sqrMagnitude < 1f, "맵4 볼 든 채 구역 밖 → 원래 자리로 (전원)");
        if (slot == 2) Put(me, beforeBall);
        yield return Barrier("ball-return", slot);
        yield return Barrier("portal", slot);

        // 혼합대: 슬롯 1이 역할을 맡고 서버의 조합식대로 넣는다(조합식이 다르면 완성되지 않는다)
        var chapter = FirstByName<ManagerChapterController>();
        var station = chapter.station;

        // 매니저에게 잡히면 팀 실패: 전원이 CH8 시작으로 돌아간다(각 몸의 주인 PC가 옮긴다)
        if (host) chapter.RequestStart(mover);
        yield return Until(() => chapter.Current == ManagerChapterController.State.Running, 12f);
        yield return Barrier("catch-start", slot);
        Transform managerBody = chapter.managerAgent.agent.transform;
        float catchEnd = Time.realtimeSinceStartup + 4f;
        while (slot == 2 && Time.realtimeSinceStartup < catchEnd)
        {
            Put(me, managerBody.position + Vector3.up * 0.3f);
            yield return new WaitForSecondsRealtime(0.15f);
            if (mover.ExternallyDriven) break; // 복귀가 시작됐다
        }
        yield return Until(() => chapter.InStartZone(me.position) && !mover.ExternallyDriven, 20f);
        Check(chapter.InStartZone(me.position), $"맵4 잡힘: 내 몸이 시작 구역으로 복귀 {me.position:F1}");
        if (host) Check(chapter.FailureCount > 0, $"맵4 잡힘: 서버 팀 실패 처리 ({chapter.FailureCount}회)");
        yield return Barrier("caught", slot);
        // 이후 단계는 감시를 끄고 진행한다(사용 지점이 매니저 바로 옆이다)
        if (host)
        {
            typeof(ManagerChapterController).GetField("skipSurveillance", flags).SetValue(chapter, true);
            chapter.managerAgent.Deactivate();
            chapter.ResetAll();
        }
        yield return Barrier("skip", slot);
        if (slot == 1)
        {
            yield return Until(() => station.Recipe.Count > 0, 10f);
            station.slot.HandleInteract(mover);
            yield return Until(() => station.slot.HasUser(mover), 10f);
            Check(station.slot.CanShowTo(mover), "맵4 역할 화면이 담당자에게 열림");
            for (int i = 0; i < station.Recipe.Count; i++)
            {
                int index = System.Array.FindIndex(station.reagents, r => r.id == station.Recipe[i]);
                int expected = i + 1;
                station.Select(index, mover);
                yield return Until(() => station.SelectedIndex == index, 6f);
                station.Submit(mover);
                yield return Until(() => station.Buffer.Count >= expected || station.IsComplete, 6f);
            }
        }
        yield return Until(() => station.slot.Users.Count > 0, 12f);
        Check(station.slot.Users.Count > 0, "맵4 역할 담당자 공유");
        if (slot != 1) Check(!station.slot.CanShowTo(mover), "맵4 역할 화면은 다른 사람에게 열리지 않음");
        yield return Until(() => station.IsComplete && station.HasToken, 20f);
        Check(station.IsComplete && station.HasToken, "맵4 혼합 완성 공유");
        Check(station.book == null || station.book.PageCount > 0, "맵4 가이드북에 조합식 표시");
        yield return Barrier("mix", slot);

        // 매니저: 방장이 시작, 슬롯 2가 완성물을 쓰면 잠든다
        if (host) chapter.RequestStart(mover);
        yield return Until(() => chapter.Current == ManagerChapterController.State.Running, 12f);
        Check(chapter.Current == ManagerChapterController.State.Running && chapter.managerAgent.IsAwake, "맵4 매니저 시작 공유");
        yield return Barrier("manager", slot);
        if (slot == 2)
        {
            Put(me, chapter.usePoint.transform.position + Vector3.up * 0.6f);
            yield return new WaitForSecondsRealtime(1.2f);
            Put(me, chapter.usePoint.transform.position + Vector3.up * 0.6f);
            yield return new WaitForSecondsRealtime(0.5f);
            chapter.usePoint.RequestUse(mover);
        }
        yield return Until(() => chapter.Current == ManagerChapterController.State.Asleep, 15f);
        Check(chapter.Current == ManagerChapterController.State.Asleep && chapter.managerAgent.Current == ManagerAgent.State.Asleep && !station.HasToken, "맵4 매니저 수면 공유");
        yield return Barrier("sleep", slot);

        // 열쇠·문
        var key = chapter.keyPoint;
        var exit = FirstByName<Lab_FinalExitFlow>();
        yield return Until(() => key.Revealed, 8f);
        if (slot == 0)
        {
            Put(me, key.transform.position + Vector3.up * 0.3f);
            yield return new WaitForSecondsRealtime(1f);
            Put(me, key.transform.position + Vector3.up * 0.3f);
            yield return new WaitForSecondsRealtime(0.3f);
            key.TryTake(mover);
        }
        yield return Until(() => key.HasKey, 12f);
        Check(key.HasKey, "맵4 열쇠 공유");
        yield return Barrier("key", slot);
        if (slot == 1)
        {
            Put(me, exit.keyDoor.transform.position + Vector3.up * 0.3f);
            yield return new WaitForSecondsRealtime(0.6f);
            exit.keyDoor.TryOpen(mover);
        }
        yield return Until(() => exit.keyDoor.IsOpen, 12f);
        Check(exit.keyDoor.IsOpen, "맵4 잠긴 문 공유");
        yield return Barrier("door", slot);

        // 최종 탈출: 슬롯 2 한 명이 들어가면 세 몸이 모두 옮겨지고 맵이 끝난다
        if (slot == 2) Put(me, exit.GetComponent<Collider>().bounds.center);
        yield return Until(() => exit.Completed, 15f);
        Check(exit.Completed, "맵4 최종 탈출 공유");
        yield return new WaitForSecondsRealtime(1.5f);
        Vector3 finalSlot = exit.finalSlots[Mathf.Clamp(slot, 0, 2)].position;
        Check(new Vector2(me.position.x - finalSlot.x, me.position.z - finalSlot.z).magnitude < 2f, $"맵4 팀 이동: 내 몸이 내 자리로 이동 {me.position:F1}");
        // 스테이지 클리어는 최종 구역 안쪽의 체크포인트에 닿을 때 난다
        yield return Barrier("exit", slot);
        if (slot == 2) Put(me, exit.finalCheckpoint.GetComponent<Collider>().bounds.center);
        yield return Until(() => L.Cleared.Value, 15f);
        Check(L.Cleared.Value, "맵4 최종 지점 도달로 전원 클리어");
        FlushErrors("맵4 퍼즐");
    }

    static T FirstByName<T>() where T : Component =>
        FindObjectsByType<T>(FindObjectsSortMode.None).OrderBy(c => c.name).ThenBy(c => c.transform.position.x).ThenBy(c => c.transform.position.z).FirstOrDefault();

    // 맵 4 위험 장치: 서버가 시점을 정하고, 각 PC가 같은 모습을 보며, 피격은 몸 주인 PC에서만 일어난다
    IEnumerator CheckHazardsMp(int slot, bool host)
    {
        var me = NetProtoRunner.LocalPlayer;
        var laser = FirstByName<FixedPeriodicLaser>();
        var launcher = FirstByName<ProjectileLauncher>();
        var trap = FindObjectsByType<PeriodicTrapBase>(FindObjectsSortMode.None).Where(t => !(t is AxeTrap)).OrderBy(t => t.name).ThenBy(t => t.transform.position.x).FirstOrDefault();
        Check(laser != null && launcher != null && trap != null, "맵4 위험 장치 존재");
        if (laser == null || launcher == null || trap == null) yield break;
        if (host) { laser.Activate(); launcher.Activate(); trap.Activate(); }
        var line = laser.GetComponent<LineRenderer>();
        yield return Until(() => line.enabled, 10f);
        Check(line.enabled, "맵4 레이저 표시 공유");
        yield return Until(() => FindObjectsByType<Projectile>(FindObjectsSortMode.None).Length > 0, 15f);
        Check(FindObjectsByType<Projectile>(FindObjectsSortMode.None).Length > 0, "맵4 발사체 공유");
        Vector3 trapStart = trap.transform.position;
        yield return Until(() => (trap.transform.position - trapStart).magnitude > 0.2f, 15f);
        Check((trap.transform.position - trapStart).magnitude > 0.2f, $"맵4 함정 움직임 공유 ({trap.name})");
        int hits = 0;
        UnityEngine.Events.UnityAction<GameObject> onHit = _ => hits++;
        launcher.OnHazardHit.AddListener(onHit);
        float end = Time.realtimeSinceStartup + 14f;
        while (slot == 1 && hits == 0 && Time.realtimeSinceStartup < end)
        {
            Put(me, launcher.transform.position + launcher.transform.forward * 2.5f);
            yield return new WaitForSecondsRealtime(0.1f);
        }
        while (Time.realtimeSinceStartup < end) yield return null; // 다음 시험을 전원이 같은 때 시작한다
        launcher.OnHazardHit.RemoveListener(onHit);
        Check(slot == 1 ? hits > 0 : hits == 0, $"맵4 발사체 피격은 몸 주인 PC만 (이 PC {hits}회)");
        if (host) { laser.Deactivate(); launcher.Deactivate(); trap.Deactivate(); }
        yield return new WaitForSecondsRealtime(1f);
        FlushErrors("맵4 위험 장치");
    }

    // 맵 1 협동 운반대: 탄 채 운반대가 출발하면 몸이 같이 움직여야 한다(수평이 2배로 밀리면 실패).
    // 멀티는 참가자(슬롯 1)가 타고 서버가 보낸다 — 참가자 PC의 운반은 MpBodySync, 서버·싱글은 CoopPlatform이 맡는다.
    CoopPlatform coop;
    Vector3 coopStart, coopOffset;

    IEnumerator CoopBoard(Transform me)
    {
        coop = FindObjectsByType<CoopPlatform>(FindObjectsSortMode.None).OrderBy(p => p.name).First();
        var deck = coop.GetComponent<BoxCollider>().bounds;
        Put(me, new Vector3(deck.center.x, deck.max.y + 0.8f, deck.center.z));
        yield return new WaitForSecondsRealtime(2f);
        coopStart = coop.transform.position;
        coopOffset = me.position - coopStart;
    }

    void CoopDrive()
    {
        if (coop == null) coop = FindObjectsByType<CoopPlatform>(FindObjectsSortMode.None).OrderBy(p => p.name).First();
        var journey = typeof(CoopPlatform).GetField("journey", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        journey.SetValue(coop, Enum.ToObject(journey.FieldType, 3)); // ToDestination
    }

    IEnumerator CoopMeasure(Transform me, string n)
    {
        yield return new WaitForSecondsRealtime(3f);
        Vector3 moved = coop.transform.position - coopStart;
        Vector3 drift = me.position - coop.transform.position - coopOffset;
        Check(moved.magnitude > 2f, $"{n} 운반대 이동 ({coop.name} {moved.magnitude:F2}m)");
        Check(drift.magnitude < 0.75f, $"{n} 운반대 탑승자가 같이 이동 (어긋남 {drift.magnitude:F2}m, 운반대 {moved.magnitude:F2}m)");
    }

    IEnumerator CheckCoopPlatformMp(int slot, bool host)
    {
        var me = NetProtoRunner.LocalPlayer;
        if (slot == 1) yield return CoopBoard(me);
        yield return Barrier("coop-on", slot);
        if (host) CoopDrive();
        if (slot == 1) yield return CoopMeasure(me, "멀티 맵1 참가자");
        yield return Barrier("coop-off", slot);
    }

    // 맵 3: 부품 수집·설치·진행 공유, 레일카 좌석, 스티커, 퍼즐 초기화, 포탈 범위, 출구 클리어
    IEnumerator CheckToyWorldMp(MpLobby L, int slot)
    {
        var d = ToyWorldLevelDirector.Instance;
        var me = NetProtoRunner.LocalPlayer;
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var items = FindObjectsByType<ToyWorldRepairItem>(FindObjectsSortMode.None);
        var sockets = FindObjectsByType<ToyWorldInstallSocket>(FindObjectsSortMode.None);

        // 레일카: 슬롯 0이 타고, 다른 사람은 탈 수 없다. 서버 카트가 떠오르지 않아야 한다.
        var rider = FindFirstObjectByType<RailCartRider>();
        var cart = rider.GetComponent<RailCart>();
        var occupant = typeof(RailCartRider).GetField("mpOccupant", flags);
        float cartY = cart.transform.position.y;
        if (slot == 0)
        {
            // 붙지 않고 조금 떨어져 있으면 탑승이 안 떠야 한다(같은 E의 실 연결에 자리를 내준다, 2026-12-05 결정).
            Put(me, rider.transform.position + rider.transform.right * 2.2f + Vector3.up * 0.6f);
            yield return new WaitForSecondsRealtime(0.5f);
            typeof(RailCartRider).GetMethod("TryBoard", flags).Invoke(rider, null);
            yield return new WaitForSecondsRealtime(0.5f);
            Check((float)occupant.GetValue(rider) <= 0f, "맵3 레일카 조금 떨어지면 탑승 안 됨");
            Put(me, rider.transform.position + rider.transform.right * 1.5f + Vector3.up * 0.6f);
            yield return new WaitForSecondsRealtime(0.5f);
            typeof(RailCartRider).GetMethod("TryBoard", flags).Invoke(rider, null);
        }
        yield return Until(() => (float)occupant.GetValue(rider) > 0f, 12f);
        Check((float)occupant.GetValue(rider) > 0f, "맵3 레일카 탑승 공유");
        yield return new WaitForSecondsRealtime(2.5f);
        Check(Mathf.Abs(cart.transform.position.y - cartY) < 0.4f, $"맵3 탑승 후 카트 안정 (y {cartY:F2}→{cart.transform.position.y:F2})");
        if (slot == 0)
        {
            Check(me.GetComponent<PlayerMover>().ExternallyDriven, "맵3 탑승자 조작 잠금");
            typeof(RailCartRider).GetMethod("OnInteract", flags).Invoke(rider, null);
            Check(!me.GetComponent<Rigidbody>().isKinematic && me.parent == null, "맵3 하차 후 몸 복원");
        }
        yield return Until(() => (float)occupant.GetValue(rider) <= 0f, 12f);
        Check((float)occupant.GetValue(rider) <= 0f, "맵3 하차 공유");

        // 스티커: 슬롯 2가 붙이면 전원에게 보이고, 떼면 사라진다
        var surface = FindObjectsByType<StickerSurface>(FindObjectsSortMode.None).OrderBy(s => s.name).First();
        if (slot == 2)
        {
            Put(me, surface.ResolvedCollider.bounds.center + Vector3.up * (surface.ResolvedCollider.bounds.extents.y + 0.8f));
            yield return new WaitForSecondsRealtime(0.3f);
            var carrier = me.GetComponent<PlayerStickerCarrier>();
            yield return Until(() => carrier != null || (carrier = me.GetComponent<PlayerStickerCarrier>()) != null, 3f);
            yield return null; yield return null;
            typeof(PlayerStickerCarrier).GetField("aimedSurface", flags).SetValue(carrier, surface);
            typeof(PlayerStickerCarrier).GetMethod("HandleAttachKey", flags).Invoke(carrier, null);
        }
        yield return Until(() => surface.Current != null, 12f);
        Check(surface.Current != null, "맵3 스티커 부착 공유");
        yield return new WaitForSecondsRealtime(2f);
        if (slot == 2)
        {
            var carrier = me.GetComponent<PlayerStickerCarrier>();
            typeof(PlayerStickerCarrier).GetField("aimedSurface", flags).SetValue(carrier, surface);
            typeof(PlayerStickerCarrier).GetMethod("HandleAttachKey", flags).Invoke(carrier, null);
        }
        yield return Until(() => surface.Current == null, 12f);
        Check(surface.Current == null, "맵3 스티커 회수 공유");

        // 퍼즐 초기화: 방장이 블록을 옮겨 두고, 슬롯 1이 초기화를 요청하면 전원에게 제자리로 돌아온다
        var block = FindObjectsByType<SnapBlock>(FindObjectsSortMode.None).OrderBy(b => b.name).First();
        Vector3 home = block.transform.position;
        if (slot == 0) { block.Body.position = home + Vector3.up * 3f; block.transform.position = block.Body.position; }
        yield return Until(() => block.transform.position.y > home.y + 0.5f, 6f);
        yield return new WaitForSecondsRealtime(0.2f);
        if (slot == 1) FindFirstObjectByType<PuzzleResetManager>().RequestReset();
        yield return new WaitForSecondsRealtime(1f);
        yield return Until(() => Vector3.Distance(block.transform.position, home) < 0.6f, 12f);
        Check(Vector3.Distance(block.transform.position, home) < 0.6f, "맵3 퍼즐 초기화 공유");

        // 포탈: 복사본에는 굴리기 수신기가 붙지 않는다
        var portal = FindFirstObjectByType<Portal>();
        if (slot == 1) { Put(me, portal.GetComponent<Collider>().bounds.center); }
        yield return new WaitForSecondsRealtime(2f);
        var cubeBody = FindObjectsByType<NetProtoPlayer>(FindObjectsSortMode.None).First(b => b.OwnerClientId == L.Owners[1]);
        if (slot != 1) Check(cubeBody.GetComponent<PlayerRollModeReceiver>() == null, "맵3 포탈이 남의 몸을 건드리지 않음");

        // 기차 마당 동쪽 지름길 발판(2026-12-20): 슬롯 2가 동쪽 시작 구역에 도착하면 두 발판이 전원에게 서서히 켜지고,
        // 슬롯 1(참가자)이 동→서, 슬롯 0(방장)이 서→동 발판을 밟으면 각자 반대편 안전점으로 건너간다. 팀 체크포인트는 그대로.
        var toWest = GameObject.Find("TRG_TrainEast_ReturnPad").GetComponent<ToyWorldShortcutPad>();
        var toEast = GameObject.Find("TRG_TrainEast_ShortcutPad").GetComponent<ToyWorldShortcutPad>();
        var eastStart = GameObject.Find("CP_TrainEast_Start").GetComponent<RespawnZone>();
        Check(!toWest.IsUnlocked && !toEast.IsUnlocked && !toWest.visual.activeSelf, "맵3 지름길 발판은 도착 전에 잠김·숨김");
        yield return Barrier("shortcut-a", slot);
        if (slot == 2) Put(me, eastStart.GetComponent<Collider>().bounds.center);
        yield return Until(() => toWest.IsUnlocked && toEast.IsUnlocked, 12f);
        Check(toWest.IsUnlocked && toEast.IsUnlocked && toWest.visual.activeSelf && toEast.visual.activeSelf, $"맵3 지름길 발판 켜짐 공유 (슬롯 {slot})");
        yield return new WaitForSecondsRealtime(toWest.fadeInSeconds + 0.5f);
        Check(!toWest.IsFading && !toEast.IsFading, $"맵3 지름길 발판 나타나는 연출 종료 (슬롯 {slot})");
        yield return Barrier("shortcut-b", slot);
        if (slot == 1) Put(me, toWest.transform.position);
        if (slot == 0) Put(me, toEast.transform.position);
        if (slot < 2)
        {
            var landing = slot == 1 ? new Vector3(30f, 0f, 14.5f) : new Vector3(71.5f, 0f, 22f);
            yield return Until(() => new Vector2(me.position.x - landing.x, me.position.z - landing.z).magnitude < 3f, 12f);
            Check(new Vector2(me.position.x - landing.x, me.position.z - landing.z).magnitude < 3f && me.position.y < landing.y + 3f,
                $"맵3 {(slot == 1 ? "참가자 동→서" : "방장 서→동")} 지름길 이동 (위치 {me.position:F1})");
        }
        yield return new WaitForSecondsRealtime(2f);
        Check(RespawnZone.Active == eastStart, $"맵3 지름길이 팀 체크포인트를 바꾸지 않음 (활성 {(RespawnZone.Active != null ? RespawnZone.Active.name : "없음")}, 슬롯 {slot})");
        yield return Barrier("shortcut-c", slot);

        // 부품 수집 → 설치 → 활성화 → 출구
        foreach (var it in items) if ((int)it.itemType == slot) Put(me, it.GetComponent<Collider>().bounds.center);
        yield return Until(() => d.AllItemsCollected, 20f);
        Check(d.AllItemsCollected && items.All(i => !i.GetComponent<Collider>().enabled), "맵3 부품 3개 수집 공유");
        yield return new WaitForSecondsRealtime(1f);
        foreach (var s in sockets) if ((int)s.itemType == slot) Put(me, s.GetComponent<Collider>().bounds.center);
        yield return Until(() => d.AllItemsInstalled, 20f);
        Check(d.AllItemsInstalled, "맵3 소켓 3개 설치 공유");
        if (slot == 0) d.TryActivateMusicBox();
        yield return Until(() => d.IsMusicBoxActivated, 12f);
        Check(d.IsMusicBoxActivated, "맵3 오르골 활성화 공유");
        yield return new WaitForSecondsRealtime(1f);
        if (slot == 2) Put(me, FindFirstObjectByType<ToyWorldExitTrigger>().GetComponent<Collider>().bounds.center);
        yield return Until(() => L.Cleared.Value, 20f);
        Check(L.Cleared.Value, "맵3 출구 도달로 전원 클리어");
    }

    // 맵 2: 추격자 공유 → 슬롯 1이 열쇠 획득 → 슬롯 0이 R → 슬롯 2가 출구 도달로 전원 클리어
    IEnumerator CheckKitchenMp(MpLobby L, int slot)
    {
        var kitchen = FindFirstObjectByType<Map2KitchenDraft.KitchenDraftController>();
        var handoff = FindFirstObjectByType<Map2KitchenDraft.KitchenMapHandoff>();
        var me = NetProtoRunner.LocalPlayer;
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        double clock = NetworkManager.Singleton.ServerTime.Time - (DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds;
        Debug.Log($"[Smoke] INFO 서버시계-UTC {clock:F3}");
        var rat = FindObjectsByType<Map2KitchenDraft.KitchenPursuit>(FindObjectsSortMode.None)
            .Where(p => p.Kind == Map2KitchenDraft.CreatureKind.Rat).OrderByDescending(p => p.PathLength).ThenBy(p => p.name).First();
        var ratRenderer = rat.GetComponentInChildren<Renderer>(true);
        if (slot == 2)
        {
            // 쥐는 플레이어가 출발 간격(spawnGap)보다 앞서야 움직인다 — 경로의 80% 지점에 선다
            var along = (Vector3)typeof(Map2KitchenDraft.KitchenPursuit).GetMethod("PointAt", flags).Invoke(rat, new object[] { rat.PathLength * 0.8f });
            Map2KitchenDraft.KitchenDraftController.MoveActor(me, along + Vector3.up * 0.6f);
        }
        yield return Until(() => ratRenderer.enabled, 15f);
        Check(ratRenderer.enabled, "맵2 추격자 표시 공유");
        yield return Until(() => (rat.transform.position - rat.route[0]).magnitude > 1f, 12f);
        Check((rat.transform.position - rat.route[0]).magnitude > 1f, $"맵2 추격자 이동 공유 {rat.transform.position:F1}");
        yield return new WaitForSecondsRealtime(2f);
        if (slot == 1)
        {
            Map2KitchenDraft.KitchenDraftController.MoveActor(me, kitchen.key.position);
            yield return new WaitForSecondsRealtime(0.5f); // 서버의 내 몸 복사본이 도착할 시간
            Map2KitchenDraft.KitchenDraftController.MoveActor(me, kitchen.key.position);
            yield return new WaitForSecondsRealtime(0.5f);
            kitchen.TryCollectKey(me);
        }
        yield return Until(() => kitchen.HasKey, 20f);
        Check(kitchen.HasKey && !kitchen.key.gameObject.activeSelf && !kitchen.doorBlocker.enabled, "맵2 열쇠·문 공유");
        yield return new WaitForSecondsRealtime(3f);
        if (slot == 0)
        {
            // 날벌레 함정: 나는 동안 그 자리에 서면 내 몸이 맞아야 한다(몸은 DDOL 씬에 있다)
            var fly = FindFirstObjectByType<KitchenInsectFlightTrap>();
            float flyEnd = Time.realtimeSinceStartup + 12f;
            while (fly.HitCount == 0 && Time.realtimeSinceStartup < flyEnd)
            {
                if (fly.IsFlying) Put(me, fly.CurrentPosition);
                yield return new WaitForFixedUpdate();
            }
            Check(fly.HitCount > 0, "맵2 날벌레 함정 피격");
            yield return Until(() => !me.GetComponent<PlayerMover>().ExternallyDriven, 10f);
            var shape = me.GetComponent<PlayerShapeController>();
            float s0 = me.localScale.x;
            shape.ToggleScale(PlayerShapeController.EScaleState.Grown);
            yield return new WaitForSecondsRealtime(1f);
            kitchen.RecoverOwnShape();
            var start = kitchen.chapterStarts[kitchen.CurrentChapter].position;
            yield return new WaitForFixedUpdate();
            Check(Vector3.Distance(me.position, start) < 1.5f && Mathf.Abs(me.localScale.x - s0) < 0.001f && kitchen.HasKey, "맵2 R: 내 도형만 구역 시작점·기본 크기, 열쇠 유지");
        }
        if (slot == 2)
        {
            var ledge = (BoxCollider)typeof(Map2KitchenDraft.KitchenMapHandoff).GetField("upperLedge", flags).GetValue(handoff);
            Map2KitchenDraft.KitchenDraftController.MoveActor(me, ledge.bounds.center);
            yield return new WaitForSecondsRealtime(1.5f);
            Map2KitchenDraft.KitchenDraftController.MoveActor(me, handoff.GetComponent<Collider>().bounds.center);
        }
        yield return Until(() => L.Cleared.Value, 25f);
        Check(L.Cleared.Value, "맵2 한 명 도착으로 전원 클리어");
    }

    // 멀티: 참가자(슬롯 1)가 QA 콘솔 명령을 실행하면 방장 PC가 실행하고 결과가 전원에게 적용된다(2026-12-05 결정).
    IEnumerator CheckQaParticipantMp(int slot)
    {
        var console = FindFirstObjectByType<QaCommandConsole>();
        if (console == null) { Debug.Log("[Smoke] SKIP QA 콘솔 없음"); yield break; }
        if (MpLobby.I.Cleared.Value) { Debug.Log("[Smoke] SKIP QA 참가자 명령 — 이미 클리어된 맵"); yield break; }
        var msg = typeof(QaCommandConsole).GetField("message", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        if (slot == 1)
        {
            string first = console.ExecuteCommand("speed 7.5 all");
            Check(first.Contains("방장"), $"참가자 QA 명령 전송 ({first})");
            msg.SetValue(console, first);
            yield return Until(() => ((string)msg.GetValue(console)).Contains("설정했습니다"), 8f);
            Check(((string)msg.GetValue(console)).Contains("설정했습니다"), $"참가자 QA 명령 결과 회신 ({msg.GetValue(console)})");
        }
        var me = NetProtoRunner.LocalPlayer.GetComponent<PlayerMover>();
        yield return Until(() => Mathf.Approximately(me.moveSpeed, 7.5f), 10f);
        Check(Mathf.Approximately(me.moveSpeed, 7.5f), $"참가자 QA 명령이 내 도형에 적용 ({me.moveSpeed:F1})");
        yield return new WaitForSecondsRealtime(2f);
    }

    // 멀티: 움직이는 고리(레일카·네모 닻·움직이는 벽의 핀)에 매달리면 다른 PC의 실도 고리를 따라간다(2026-12-05 수정).
    // 실 컨트롤러가 있는 모든 맵에서 돈다. 슬롯 0이 임시 고리에 매달려 고리를 3m 옮기고, 다른 PC가 받은 고리 위치를 본다.
    IEnumerator CheckThreadAnchorMp(int slot)
    {
        var ctl = FindFirstObjectByType<DreamThreadController>();
        if (ctl == null) { Debug.Log("[Smoke] SKIP 실 컨트롤러 없음"); yield break; }
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var t = typeof(DreamThreadController);
        if (slot == 0)
        {
            var me = NetProtoRunner.LocalPlayer;
            var ring = new GameObject("Smoke_ThreadRing").AddComponent<ThreadAnchor>();
            ring.connectRange = 0f; // 다른 사람이 실수로 걸지 않게
            ring.transform.position = me.position + Vector3.up * 2.5f;
            t.GetMethod("BeginHang", flags).Invoke(ctl, new object[] { me.GetComponent<PlayerMover>(), me.GetComponent<Rigidbody>(), ring });
            yield return new WaitForSecondsRealtime(1.5f);
            for (int i = 0; i < 30; i++) { ring.transform.position += Vector3.right * 0.1f; yield return new WaitForSecondsRealtime(0.05f); }
            yield return new WaitForSecondsRealtime(4f); // 다른 PC가 확인할 시간
            t.GetMethod("Release", flags).Invoke(ctl, new object[] { false });
            Destroy(ring.gameObject);
            yield return new WaitForSecondsRealtime(1f);
            yield break;
        }
        var bodies = (float[])t.GetField("mpBody", flags).GetValue(ctl);
        var anchors = (Vector3[])t.GetField("mpAnchor", flags).GetValue(ctl);
        yield return Until(() => bodies[0] > 0f, 10f);
        Check(bodies[0] > 0f, "실 매달림 공유");
        Vector3 first = anchors[0];
        yield return Until(() => anchors[0].x - first.x > 2.8f, 8f);
        Check(anchors[0].x - first.x > 2.8f, $"실 고리 이동 공유 (Δx {anchors[0].x - first.x:F2})");
        yield return Until(() => bodies[0] <= 0f, 10f);
        Check(bodies[0] <= 0f, "실 끊김 공유");
    }

    // 멀티: 슬롯 1의 주인이 커졌다가 R로 돌아오는 것을 다른 PC도 본다
    IEnumerator CheckScaleResetMp(MpLobby L, int slot, bool host, int map)
    {
        if (map == 0)
        {
            yield return Until(() => RespawnZone.Active != null, 15f);
            Check(RespawnZone.Active != null && RespawnZone.Active.name == "Checkpoint_P00", "멀티 맵1 시작 체크포인트 공유");
        }
        else if (host && !StoreFirstCheckpoint()) // 맵 1은 시작 체크포인트를 그대로 쓴다 { Debug.Log("[Smoke] SKIP 멀티 체크포인트 없음"); yield break; }
        yield return Until(() => RespawnZone.Active != null, 15f);
        Check(RespawnZone.Active != null, "멀티 체크포인트 공유");
        var body = FindObjectsByType<NetProtoPlayer>(FindObjectsSortMode.None).First(b => b.OwnerClientId == L.Owners[1]).transform;
        float s0 = body.localScale.x;
        if (slot == 1)
        {
            var m = body.GetComponent<PlayerMover>();
            var shape = body.GetComponent<PlayerShapeController>();
            shape.ToggleScale(PlayerShapeController.EScaleState.Grown);
            yield return new WaitForSecondsRealtime(4f);
            Check(Respawn(m, true), "멀티 R 경로 리스폰 시작");
            yield return Until(() => !m.ExternallyDriven, 10f);
            Check(Mathf.Abs(body.localScale.x - s0) < 0.001f, $"멀티 R 후 내 도형 기본 크기 ({body.localScale.x:F2})");
            yield return new WaitForSecondsRealtime(12f); // 다른 PC가 확인할 시간
        }
        else
        {
            yield return Until(() => body.localScale.x > s0 * 1.2f, 20f);
            Check(body.localScale.x > s0 * 1.2f, $"멀티 다른 PC에서 커짐 확인 ({body.localScale.x:F2})");
            yield return Until(() => Mathf.Abs(body.localScale.x - s0) < 0.02f, 25f);
            Check(Mathf.Abs(body.localScale.x - s0) < 0.02f, $"멀티 다른 PC에서 기본 크기 복귀 ({body.localScale.x:F2})");
        }
    }

    // 맵 4 재접속: 안내 HUD 표시, 볼을 든 채 끊김 → 원위치, 단말을 연 채 나감 → ESC 잠금 해제, 재접속 PC의 볼 상태
    IEnumerator CheckLabRejoinMp(int slot)
    {
        var mp = MpNet.I;
        string code = mp.Session.Code;
        var hud = FindFirstObjectByType<Lab_MapPresentation>();
        yield return Until(() => hud.CurrentSectorId != 0, 10f);
        Check(hud.CurrentSectorId == 1, $"맵4 멀티 안내 HUD 섹터 인식 ({hud.CurrentSectorId})");
        EnergyBall Ball(EnergyColor c) => FindObjectsByType<EnergyBall>(FindObjectsSortMode.None).First(b => b.color == c);
        yield return Barrier("lr-start", slot);
        if (slot != 0)
        {
            var me = NetProtoRunner.LocalPlayer;
            if (!me.TryGetComponent(out PlayerEnergyReceiver r)) r = me.gameObject.AddComponent<PlayerEnergyReceiver>();
            var mine = Ball(slot == 1 ? EnergyColor.Orange : EnergyColor.Blue);
            Put(me, mine.transform.position + Vector3.up * 1f); // 포탈 구역 안에서 든다(밖에서 들면 곧바로 원래 자리로)
            yield return new WaitForSecondsRealtime(0.3f);
            r.TryPickup(mine);
        }
        yield return Until(() => Ball(EnergyColor.Orange).State == EnergyBall.BallState.Carried && Ball(EnergyColor.Blue).State == EnergyBall.BallState.Carried, 12f);
        Check(Ball(EnergyColor.Orange).Owner != null && Ball(EnergyColor.Blue).Owner != null, "맵4 볼 두 개를 각각 듦");
        yield return Barrier("lr-carried", slot);
        if (slot == 2)
        {
            var terminal = FirstByName<ManagerChapterController>().station.slot;
            terminal.HandleInteract(NetProtoRunner.LocalPlayer.GetComponent<PlayerMover>());
            yield return Until(() => terminal.IsPanelOpen, 10f);
            Check(InputGate.PanelOpenCount == 1, "맵4 단말 화면 열림");
            FlushErrors("맵4 재접속 전");
            var leave = mp.Leave(null);
            yield return Until(() => leave.IsCompleted, 20f);
            yield return BackHome("맵4 단말을 연 채 나가기");
            Check(InputGate.PanelOpenCount == 0, $"맵4 단말을 연 채 나간 뒤 ESC 사용 가능 (열린 화면 {InputGate.PanelOpenCount})");
            yield return new WaitForSecondsRealtime(5f);
            var c = mp.JoinRoom(code); yield return Until(() => c.IsCompleted, 40f);
            Check(c.IsCompleted && c.Result == null, "맵4 재접속 " + (c.IsCompleted ? c.Result : "시간 초과"));
            yield return Until(() => NetProtoRunner.LocalPlayer != null, 120f);
            yield return new WaitForSecondsRealtime(3f);
            Check(NetProtoRunner.LocalPlayer != null, "맵4 재접속 후 내 도형 스폰");
            Check(!errors.Any(e => e.Contains("NullReference")), "맵4 재접속 중 널 참조 없음");
        }
        else yield return Until(() => Ball(EnergyColor.Blue).State == EnergyBall.BallState.Ground, 25f);
        Check(Ball(EnergyColor.Blue).State == EnergyBall.BallState.Ground, "맵4 든 사람이 끊긴 볼이 바닥으로 복귀");
        Check(Ball(EnergyColor.Blue).GetComponentsInChildren<Renderer>().All(x => x.enabled) && Ball(EnergyColor.Blue).transform.position.sqrMagnitude > 1f, "맵4 돌아온 볼이 원래 자리에 보임");
        Check(Ball(EnergyColor.Orange).State == EnergyBall.BallState.Carried && Ball(EnergyColor.Orange).Owner != null, "맵4 남이 든 볼 상태 유지");
        yield return Barrier("lr-back", slot);
    }

    // 머리 위로 든 블록(키네마틱)이 카메라를 도형 쪽으로 당기지 않아야 한다
    IEnumerator CheckHeldBlockCamera(string map)
    {
        var cam = FindFirstObjectByType<PlayerFollowCamera>();
        var block = FindFirstObjectByType<SnapBlock>();
        if (cam == null || block == null || cam.target == null) { Debug.Log($"[Smoke] SKIP {map} 블록·카메라 없음"); yield break; }
        yield return new WaitForSecondsRealtime(1f);
        float before = Vector3.Distance(cam.transform.position, cam.target.position);
        var rb = block.GetComponent<Rigidbody>();
        Vector3 home = rb.position;
        rb.isKinematic = true;
        block.enabled = false;
        foreach (var c in cam.target.GetComponentsInChildren<Collider>()) Physics.IgnoreCollision(block.GetComponent<Collider>(), c, true);
        float end = Time.realtimeSinceStartup + 1.5f;
        while (Time.realtimeSinceStartup < end) { rb.position = block.transform.position = cam.target.position + Vector3.up * 1.1f; yield return null; }
        float held = Vector3.Distance(cam.transform.position, cam.target.position);
        Check(held > before * 0.8f, $"{map} 블록을 들어도 카메라 거리 유지 ({before:F1}→{held:F1})");
        rb.position = block.transform.position = home;
        block.enabled = true;
        rb.isKinematic = false;
    }

    // 방 생성·입장: 틀린 코드 → 로비에서 나갔다 다시 입장 → 방장 이탈 → 방 다시 만들기·시작 → 시작된 방에 모르는 사람 입장 거부
    IEnumerator CheckRooms(MpNet mp, bool host, int slot, string file)
    {
        IEnumerator Join(string room, string what, Action<string> result)
        {
            var c = mp.JoinRoom(room); yield return Until(() => c.IsCompleted, 40f);
            result(c.IsCompleted ? c.Result : "시간 초과");
            Debug.Log($"[Smoke] INFO {what} 결과='{(c.IsCompleted ? c.Result : "시간 초과")}'");
        }
        string err = null;
        IEnumerator Enter(string f, string what)
        {
            if (host)
            {
                var c = mp.CreateRoom(); yield return Until(() => c.IsCompleted, 40f);
                Check(c.IsCompleted && c.Result == null && mp.Session != null, what + " 방 생성 " + (c.IsCompleted ? c.Result : "시간 초과"));
                File.WriteAllText(f + ".tmp", mp.Session.Code);
                File.Move(f + ".tmp", f);
            }
            else
            {
                yield return Until(() => File.Exists(f) && new FileInfo(f).Length > 0, 90f);
                yield return Join(File.ReadAllText(f), what + " 입장", r => err = r);
                Check(err == null, what + " 방 입장 " + err);
            }
            yield return Until(() => MpLobby.I != null && MpLobby.I.IsSpawned && MpLobby.I.Owners.Count == 3, 20f);
            MpLobby.I.ClaimSlotRpc(slot);
            yield return Until(() => MpLobby.I.Owners[slot] == mp.NM.LocalClientId, 10f);
            Check(MpLobby.I.SlotOf(mp.NM.LocalClientId) == slot, what + " 도형 선택");
        }

        if (slot == 2)
        {
            foreach (string bad in new[] { "ZZZZZZ", "BCDFGH" }) // 쓸 수 없는 글자 / 형식은 맞지만 없는 방
            {
                yield return Join(bad, "없는 코드", r => err = r);
                Check(err != null && err.StartsWith("잘못된 코드") && mp.Session == null && MpLobby.I == null, "없는 코드 거부: " + err);
                yield return new WaitForSecondsRealtime(3f);
            }
        }
        yield return Enter(file, "첫 방");
        yield return Barrier("rc-in", slot);
        var L = MpLobby.I;

        // 이미 점유된 도형은 못 고르고, 로비에서 나가면 도형이 비며 같은 코드로 다시 들어올 수 있다
        if (slot == 2) { L.ClaimSlotRpc(0); yield return new WaitForSecondsRealtime(2f); Check(L.SlotOf(mp.NM.LocalClientId) == 2 && L.Owners[0] != mp.NM.LocalClientId, "점유된 도형 선택 거부"); }
        yield return Barrier("rc-taken", slot);

        // 도형 취소: 준비 중에는 거부, 준비 해제 후에는 비워지고 다시 고를 수 있다. 방장·참가자 모두
        {
            ulong meId = mp.NM.LocalClientId;
            L.SetReadyRpc(true);
            yield return Until(() => L.Ready[slot], 10f);
            L.ReleaseSlotRpc();
            yield return new WaitForSecondsRealtime(2f);
            Check(L.Ready[slot] && L.SlotOf(meId) == slot, "준비 중에는 도형 취소 거부");
            L.SetReadyRpc(false);
            yield return Until(() => !L.Ready[slot], 10f);
            L.ReleaseSlotRpc();
            yield return Until(() => L.SlotOf(meId) < 0, 10f);
            Check(L.SlotOf(meId) < 0 && L.Owners[slot] == MpLobby.Empty, "도형 취소 — 슬롯이 비워짐");
            yield return Barrier("rc-cancel", slot);
            yield return new WaitForSecondsRealtime(2f);
            Check(L.Owners[0] == MpLobby.Empty && L.Owners[1] == MpLobby.Empty && L.Owners[2] == MpLobby.Empty, "전원 취소가 모두에게 공유됨");
            yield return Barrier("rc-cancel-seen", slot);
            L.ClaimSlotRpc(slot);
            yield return Until(() => L.SlotOf(meId) == slot, 10f);
            Check(L.SlotOf(meId) == slot && !L.Ready[slot], "취소 후 다시 선택");
            yield return Barrier("rc-reclaim", slot);
            yield return Until(() => L.Owners[0] != MpLobby.Empty && L.Owners[1] != MpLobby.Empty && L.Owners[2] != MpLobby.Empty, 10f); // 아래 이탈 확인이 취소 때의 빈 슬롯을 보지 않도록
        }
        if (slot == 1)
        {
            L.SetReadyRpc(true);
            yield return new WaitForSecondsRealtime(1f);
            string room = mp.Session.Code;
            var leave = mp.Leave(null); yield return Until(() => leave.IsCompleted, 20f);
            Check(mp.Session == null && MpLobby.I == null && SceneManager.GetActiveScene().name == MpNet.HomeScene, "로비에서 나가기");
            yield return new WaitForSecondsRealtime(8f);
            yield return Join(room, "로비 재입장", r => err = r);
            Check(err == null, "로비 나간 뒤 같은 코드로 다시 입장 " + err);
            yield return Until(() => MpLobby.I != null && MpLobby.I.IsSpawned && MpLobby.I.Owners.Count == 3, 20f);
            MpLobby.I.ClaimSlotRpc(1);
            yield return Until(() => MpLobby.I.SlotOf(mp.NM.LocalClientId) == 1, 10f);
            Check(MpLobby.I.SlotOf(mp.NM.LocalClientId) == 1 && !MpLobby.I.Ready[1], "다시 들어와 같은 도형 선택·준비는 해제 상태");
        }
        else
        {
            yield return Until(() => L.Owners[1] == MpLobby.Empty, 15f);
            Check(L.Owners[1] == MpLobby.Empty && !L.Ready[1], "나간 사람의 도형·준비가 비워짐");
            yield return Until(() => L.Owners[1] != MpLobby.Empty, 60f);
            Check(L.Owners[1] != MpLobby.Empty, "다시 들어온 사람의 도형 공유");
        }
        yield return Barrier("rc-back", slot);

        // 방장 이탈: 참가자는 홈에 남고 이유가 표시된다
        if (host)
        {
            yield return new WaitForSecondsRealtime(2f);
            var leave = mp.Leave(null); yield return Until(() => leave.IsCompleted, 20f);
        }
        yield return Until(() => mp.Session == null && MpLobby.I == null && !mp.Leaving, 40f);
        Check(mp.Session == null && MpLobby.I == null && SceneManager.GetActiveScene().name == MpNet.HomeScene, "방장 이탈 후 세션 정리·홈 유지");
        if (!host) Check(MpNet.Message != null && MpNet.Message.Contains("방장"), $"방장 이탈 안내 '{MpNet.Message}'");
        MpNet.Message = null;
        FlushErrors("방장 이탈");
        yield return new WaitForSecondsRealtime(3f);

        // 방 다시 만들기 → 시작
        yield return Enter(file + ".2", "둘째 방");
        L = MpLobby.I;
        L.SetReadyRpc(true);
        if (host)
        {
            L.SetMapRpc(0);
            yield return Until(() => L.CanStart, 90f);
            Check(L.CanStart, "둘째 방 3명 준비 완료");
            L.StartRpc();
        }
        yield return Until(() => Active == MpLobby.MapScenes[0], 90f);
        yield return Until(() => NetProtoRunner.LocalPlayer != null, 90f);
        Check(NetProtoRunner.LocalPlayer != null, "둘째 방 시작 후 내 도형 스폰");
        yield return Barrier("rc-play", slot);

        // 시작된 방: 다른 사람(토큰이 다른 실행)은 이유와 함께 거부, 원래 사람은 재입장
        if (slot == 2)
        {
            string room = mp.Session.Code;
            var leave = mp.Leave(null); yield return Until(() => leave.IsCompleted, 20f);
            yield return BackHome("시작 후 나가기");
            yield return new WaitForSecondsRealtime(4f);
            var token = typeof(MpNet).GetField("Token", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            string mine = (string)token.GetValue(null);
            token.SetValue(null, "stranger");
            yield return Join(room, "시작된 방에 다른 사람 입장", r => err = r);
            Check(err != null && err.Contains("이미 시작된") && mp.Session == null, "시작된 방 거부 이유 표시: " + err);
            yield return Until(() => !mp.Leaving, 20f);
            Check(MpNet.Message == null, $"거부 뒤 남은 안내 문구 없음 '{MpNet.Message}'");
            token.SetValue(null, mine);
            yield return new WaitForSecondsRealtime(4f);
            yield return Join(room, "원래 사람 재입장", r => err = r);
            Check(err == null, "거부당한 뒤 원래 사람 재입장 " + err);
            yield return Until(() => NetProtoRunner.LocalPlayer != null, 90f);
            Check(NetProtoRunner.LocalPlayer != null, "재입장 후 내 도형 스폰");
        }
        yield return Barrier("rc-end", slot);
        FlushErrors("방 생성·입장");
        yield return new WaitForSecondsRealtime(host ? 6f : 1f);
        var last = mp.Leave(null); yield return Until(() => last.IsCompleted, 20f);
        yield return BackHome("마지막 나가기");
    }

    // 로딩 중 이탈: 슬롯 1은 시작 직후 나가고(홈으로 돌아와야 한다), 슬롯 2는 남들이 다 불러온 뒤 나간다(남은 방장의 도형이 나와야 한다)
    IEnumerator CheckLoadLeave(MpLobby L, int slot, string path)
    {
        var mp = MpNet.I;
        yield return Until(() => L == null || L.Round.Value > 0, 90f);
        if (slot == 0)
        {
            yield return Until(() => Active == path, 90f);
            yield return Until(() => NetProtoRunner.LocalPlayer != null, 60f);
            Check(NetProtoRunner.LocalPlayer != null, "로딩 중 두 명이 나가도 남은 사람의 도형 스폰");
            yield return new WaitForSecondsRealtime(3f);
            int n = FindObjectsByType<NetProtoPlayer>(FindObjectsSortMode.None).Length;
            Check(n == 1, $"나간 사람의 도형 없음 ({n})");
        }
        else if (slot == 2) System.Threading.Thread.Sleep(15000); // 느린 PC 흉내 — 남들이 먼저 다 불러온다
        var session = mp.Session;
        if (slot == 1) mp.Session = null; // 세션 정리가 맵 로드보다 먼저 끝난 상황(끊김)을 만든다 — 홈 화면인 채로 나가기가 진행된다
        var leave = mp.Leave(null);
        yield return Until(() => mp.Session == null, 30f);
        Debug.Log($"[Smoke] INFO 세션을 나간 순간 씬={SceneManager.GetActiveScene().name} 로딩중={MpGame.Loading}");
        yield return Until(() => leave.IsCompleted, 60f);
        yield return new WaitForSecondsRealtime(slot == 0 ? 2f : 20f);
        yield return BackHome("로딩 중 나가기");
        Check(MpNet.I.Session == null && MpLobby.I == null, "로딩 중 나가기 후 세션 정리");
        if (slot == 1) _ = session.LeaveAsync();
        FlushErrors("로딩 중 나가기");
    }

    // 재접속 후 체크포인트 갱신: A(재접속 전) → 슬롯 2 나갔다 재접속 → B(재접속자) → C(슬롯 1)
    IEnumerator CheckRejoinCheckpoint(int slot)
    {
        var mp = MpNet.I;
        var team = FindObjectsByType<Map1TeamCheckpoint>(FindObjectsSortMode.None).Select(t => t.checkpoint).ToHashSet();
        var free = FindObjectsByType<RespawnZone>(FindObjectsSortMode.None)
            .Where(z => z.name != "Checkpoint_P00" && !team.Contains(z) && z.requiredCheckpoint == null && !z.useProgressOrder && z.GetComponent<Collider>().enabled)
            .OrderBy(z => z.name).ToArray();
        var names = free.Select(z => z.name).ToArray();
        if (free.Length < 3) { Debug.Log("[Smoke] SKIP 자유 체크포인트 3개 미만"); yield break; }
        string code = mp.Session.Code;

        IEnumerator Claim(int who, string zn, string label)
        {
            var z = FindObjectsByType<RespawnZone>(FindObjectsSortMode.None).First(x => x.name == zn); // 재접속자는 맵을 다시 불러와 옛 참조가 파괴됨
            if (slot == who)
            {
                var me = NetProtoRunner.LocalPlayer;
                var b = z.GetComponent<Collider>().bounds;
                Put(me, new Vector3(b.center.x, z.FindGroundPoint().y + 1f, b.center.z));
            }
            yield return Until(() => RespawnZone.Active == z, 15f);
            Check(RespawnZone.Active == z, $"{label}: 슬롯{who}이 {z.name} 진입 → 이 PC 활성 체크포인트 {(RespawnZone.Active != null ? RespawnZone.Active.name : "없음")}");
        }

        yield return Barrier("rj-a", slot);
        yield return Claim(1, names[0], "재접속 전");
        yield return Barrier("rj-left", slot);
        if (slot == 2)
        {
            var leave = mp.Leave(null);
            yield return Until(() => leave.IsCompleted, 20f);
            yield return BackHome("재접속 시험 나가기");
            yield return new WaitForSecondsRealtime(3f);
            var c = mp.JoinRoom(code); yield return Until(() => c.IsCompleted, 40f);
            Check(c.IsCompleted && c.Result == null, "재접속 " + (c.IsCompleted ? c.Result : "시간 초과"));
            yield return Until(() => Active == MpLobby.MapScenes[0], 90f);
            yield return Until(() => NetProtoRunner.LocalPlayer != null, 60f);
            Check(NetProtoRunner.LocalPlayer != null, "재접속 후 내 도형 스폰");
            yield return new WaitForSecondsRealtime(4f);
            Debug.Log($"[Smoke] INFO 재접속 후 활성 체크포인트 {(RespawnZone.Active != null ? RespawnZone.Active.name : "없음")}");
        }
        else yield return new WaitForSecondsRealtime(2f);
        yield return Barrier("rj-back", slot);
        Check(FindObjectsByType<NetProtoPlayer>(FindObjectsSortMode.None).Length == 3, "재접속 후 네트워크 도형 3개");
        yield return Claim(2, names[1], "재접속 후 재접속자");
        yield return Barrier("rj-b", slot);
        yield return Claim(1, names[2], "재접속 후 기존 참가자");
        yield return Barrier("rj-c", slot);
        if (free.Length > 3) yield return Claim(0, names[3], "재접속 후 방장");
        yield return Barrier("rj-d", slot);
    }

    // 맵 1 팀 깃발: 슬롯 2가 나가 있는 동안 둘이 P05에 모이면 저장돼야 하고(접속 중인 도형만 집결 조건),
    // 재접속자는 현재 체크포인트에서 태어나며, 셋이 P06에 모이면 저장돼야 한다(P06은 P05가 저장돼 있어야 열린다).
    IEnumerator CheckRejoinTeamCheckpoint(int slot)
    {
        var mp = MpNet.I;
        string code = mp.Session.Code;
        if (MpSync.IsServer)
            foreach (var sw in FindObjectsByType<CoopSwitch>(FindObjectsSortMode.None))
            {
                typeof(CoopSwitch).GetMethod("Apply", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(sw, new object[] { true });
                MpSync.Publish((uint)typeof(CoopSwitch).GetField("syncId", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(sw), 0, 1);
            }
        yield return Barrier("tm-a", slot);

        IEnumerator Gather(string zoneName)
        {
            var team = FindObjectsByType<Map1TeamCheckpoint>(FindObjectsSortMode.None).First(t => t.checkpoint.name == zoneName);
            Put(NetProtoRunner.LocalPlayer, team.transform.position + team.transform.right * ((slot - 1) * 0.9f) + Vector3.up * 1f);
            yield return Until(() => RespawnZone.Active != null && RespawnZone.Active.name == zoneName, 12f);
        }
        string ActiveName() => RespawnZone.Active != null ? RespawnZone.Active.name : "없음";

        if (slot == 2)
        {
            var leave = mp.Leave(null);
            yield return Until(() => leave.IsCompleted, 20f);
            yield return BackHome("팀 깃발 시험 나가기");
            yield return Until(() => File.Exists(Arg("-codefile") + "." + code + ".tm-p05.1"), 90f);
            yield return new WaitForSecondsRealtime(2f);
            var c = mp.JoinRoom(code); yield return Until(() => c.IsCompleted, 40f);
            Check(c.IsCompleted && c.Result == null, "팀 깃발 시험 재접속 " + (c.IsCompleted ? c.Result : "시간 초과"));
            yield return Until(() => Active == MpLobby.MapScenes[0], 90f);
            yield return Until(() => NetProtoRunner.LocalPlayer != null, 60f);
            yield return new WaitForSecondsRealtime(3f);
            var z = RespawnZone.Active;
            var p = NetProtoRunner.LocalPlayer.position;
            var g = z != null ? z.FindGroundPoint() : Vector3.zero;
            float flat = z != null ? new Vector2(p.x - g.x, p.z - g.z).magnitude : -1f;
            Check(z != null && z.name != "Checkpoint_P00" && flat < 6f && p.y > g.y - 2f, $"재접속자가 현재 체크포인트({ActiveName()})에서 태어남 (위치 {p:F1}, 바닥 {g:F1}, 수평 {flat:F1}m)");
        }
        else
        {
            yield return new WaitForSecondsRealtime(4f);
            yield return Barrier("tm-two", slot, 2);
            yield return Gather("Checkpoint_P05");
            Check(ActiveName() == "Checkpoint_P05", $"한 명 이탈 중 접속자 둘이 팀 깃발 P05 저장 (활성 {ActiveName()})");
            yield return Barrier("tm-p05", slot, 2);
        }
        yield return Barrier("tm-back", slot);
        yield return new WaitForSecondsRealtime(2f);
        Check(ActiveName() == "Checkpoint_P05", $"재접속 직후 체크포인트가 뒤로 밀리지 않음 (활성 {ActiveName()})");
        yield return Gather("Checkpoint_P06");
        Check(ActiveName() == "Checkpoint_P06", $"재접속 후 셋이 모여 팀 깃발 P06 저장 (활성 {ActiveName()})");
        yield return Barrier("tm-end", slot);
    }

    // ESC "대기 화면으로 돌아가기"(2026-12-05): 방장이 누르면 전원이 세션을 유지한 채 대기 화면으로 → 슬롯 유지·준비 해제·기믹 상태 비움 →
    // 같은 맵으로 다시 시작 → 다시 돌아온 뒤 대기 화면에서 나간 사람 자리가 빈다. 맵 0~3 각각 tl.ps1로 돈다.
    IEnumerator CheckReturnToLobby(MpLobby L, MpNet mp, int slot, bool host, int map, string path)
    {
        Check(PauseMenuController.OnReturnToLobby != null && PauseMenuController.ReturnToLobbyAllowed == host, $"맵{map + 1} ESC 대기 화면 버튼 (방장만={PauseMenuController.ReturnToLobbyAllowed})");
        yield return Barrier("tl-go", slot);
        if (host) PauseMenuController.OnReturnToLobby();
        yield return LobbyAgain(L, mp, slot, map, "1차");

        L.SetReadyRpc(true);
        if (host)
        {
            yield return Until(() => L.CanStart, 60f);
            Check(L.CanStart, "대기 화면에서 다시 3명 준비");
            L.StartRpc();
        }
        yield return Until(() => Active == path && NetProtoRunner.LocalPlayer != null, 90f);
        Check(Active == path && NetProtoRunner.LocalPlayer != null, $"맵{map + 1} 대기 화면에서 다시 시작 → 내 도형 스폰");
        yield return new WaitForSecondsRealtime(6f);
        Check(FindObjectsByType<NetProtoPlayer>(FindObjectsSortMode.None).Length == 3, "다시 시작 후 네트워크 도형 3개");
        if (map == 3) Check(FindFirstObjectByType<Map4Director>().LoadedSectorCount == 8, "다시 시작 후 맵4 섹터 8개 로드");
        FlushErrors("대기 화면 후 재시작 맵" + (map + 1));

        yield return Barrier("tl-go2", slot);
        if (host) PauseMenuController.OnReturnToLobby();
        yield return LobbyAgain(L, mp, slot, map, "2차");
        if (slot == 2)
        {
            var leave = mp.Leave(null);
            yield return Until(() => leave.IsCompleted, 20f);
        }
        else
        {
            yield return Until(() => L.Owners[2] == MpLobby.Empty, 20f);
            Check(L.Owners[2] == MpLobby.Empty, "대기 화면에서 나간 사람 자리 비움");
        }
    }

    IEnumerator LobbyAgain(MpLobby L, MpNet mp, int slot, int map, string tag)
    {
        yield return Until(() => SceneManager.GetActiveScene().name == MpNet.HomeScene && FindFirstObjectByType<MpMenu>() != null, 30f);
        // 대기 화면 이동 RPC가 서버 상태(NetworkVariable/List) 변경보다 먼저 도착할 수 있다 — 상태가 따라올 때까지 잠깐 기다린다
        yield return Until(() => !L.Started.Value && !L.Ready[slot] && L.SyncVals.Count == 0 && L.PoseVals.Count == 0, 5f);
        var menu = FindFirstObjectByType<MpMenu>();
        string view = menu != null ? typeof(MpMenu).GetField("v", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(menu).ToString() : "없음";
        Check(view == "Lobby" && mp.Session != null, $"{tag} 대기 화면 복귀·세션 유지 (화면 {view})");
        Check(L.Owners[slot] == mp.NM.LocalClientId && !L.Ready[slot] && !L.Started.Value && L.Map.Value == map, $"{tag} 슬롯 유지·준비 해제·맵 유지");
        Check(L.SyncVals.Count == 0 && L.PoseVals.Count == 0 && !L.Cleared.Value, $"{tag} 기믹 상태 비움 (값 {L.SyncVals.Count}, 자세 {L.PoseVals.Count})");
        Check(FindObjectsByType<NetProtoPlayer>(FindObjectsSortMode.None).Length == 0, $"{tag} 도형 내려감");
        Check(PauseMenuController.OnReturnToLobby == null && PauseMenuController.OnLeaveToMain == null && Time.timeScale == 1f && !InputGate.Blocked, $"{tag} 훅 해제·시간·입력 정상");
        Check(SceneManager.sceneCount == 1, $"{tag} 맵 씬 모두 내려감 ({SceneManager.sceneCount})");
    }

    IEnumerator BackHome(string how)
    {
        yield return Until(() => SceneManager.GetActiveScene().name == MpNet.HomeScene, 30f);
        yield return null; yield return null;
        Check(SceneManager.GetActiveScene().name == MpNet.HomeScene && FindFirstObjectByType<MpMenu>() != null, how + " → 메인 화면");
        Check(Time.timeScale == 1f && !InputGate.Blocked && Cursor.lockState == CursorLockMode.None, how + " 후 시간·입력·커서 정상");
        Check(PauseMenuController.OnLeaveToMain == null, how + " 후 나가기 훅 해제");
    }

    // 맵 4 최종 출구: 섹터 8의 S8_FinalExit_Checkpoint 트리거를 실제로 밟아 클리어 화면이 뜨는지, 마지막 맵이라 Next가 무동작인지 본다
    IEnumerator CheckFinalExit()
    {
        var exit = FindObjectsByType<LevelGoal>(FindObjectsSortMode.None).FirstOrDefault(g => g.name == "S8_FinalExit_Checkpoint");
        Check(exit != null, "맵4 최종 출구에 LevelGoal 부착");
        if (exit == null) yield break;
        Check(!LevelManager.Instance.IsCleared, "맵4 출구 밟기 전 클리어 아님");
        var m = Movers.First(x => x.IsControlled);
        var rb = m.GetComponent<Rigidbody>();
        var p = exit.GetComponent<Collider>().bounds.center;
        rb.linearVelocity = Vector3.zero; rb.position = p; m.transform.position = p;
        yield return Until(() => LevelManager.Instance.IsCleared, 5f);
        Check(LevelManager.Instance.IsCleared && Time.timeScale == 0f, "맵4 최종 출구 트리거 → 클리어 화면");
        string scene = SceneManager.GetActiveScene().path;
        LevelManager.Instance.GoNext(); // 마지막 맵: Last Stage Clear(비활성)와 같은 경로라 아무 일도 없어야 한다
        yield return new WaitForSecondsRealtime(1f);
        Check(SceneManager.GetActiveScene().path == scene && LevelManager.Instance.IsCleared, "맵4 Last Stage Clear — 다음 맵 없음");
    }

    IEnumerator Single()
    {
        yield return Until(() => FindFirstObjectByType<MpMenu>() != null, 20f);
        Check(SceneManager.GetActiveScene().name == MpNet.HomeScene, "첫 화면이 메인 화면");
        yield return MenuViews();
        yield return LeaveDuringMap4Load();
        // 클리어 기록은 PlayerPrefs라 이 PC의 실제 기록과 섞인다 — 비우고 시험한 뒤 원래 값으로 되돌린다
        var saved = MpLobby.MapScenes.Select(s => PlayerPrefs.GetInt(LevelManager.ClearKey(s), 0)).ToArray();
        foreach (var s in MpLobby.MapScenes) PlayerPrefs.DeleteKey(LevelManager.ClearKey(s));
        for (int i = 0; i < 4; i++)
        {
            FindFirstObjectByType<MpMenu>().StartSingle(i);
            yield return WaitMap(i);
            yield return CheckPlayable(i);
            if (i >= 2) yield return CheckHeldBlockCamera("맵" + (i + 1));
            if (i == 0)
            {
                var rider = Movers.First(m => m.IsControlled).transform;
                yield return CoopBoard(rider);
                CoopDrive();
                yield return CoopMeasure(rider, "맵1");
                // 팀 깃발은 스위치와 무관하게 한 도형만 도착해도 켜진다(2026-11-24 회의 결정)
                var flag = FindObjectsByType<Map1TeamCheckpoint>(FindObjectsSortMode.None).First(t => t.checkpoint.name == "Checkpoint_P05");
                Put(rider, flag.transform.position + Vector3.up * 1f);
                yield return Until(() => RespawnZone.Active == flag.checkpoint, 5f);
                Check(RespawnZone.Active == flag.checkpoint, $"맵1 스위치 없이 한 도형 도착 → 팀 깃발 P05 저장 (활성 {(RespawnZone.Active != null ? RespawnZone.Active.name : "없음")})");
            }
            if (i == 3)
            {
                // ESC로 나가면 클리어 기록 없음 → 다시 들어가 최종 출구를 밟고 Home으로 나가면 기록
                PauseMenuController.OnLeaveToMain(); yield return BackHome("맵4 ESC 나가기");
                Check(!LevelManager.IsMapCleared(MpLobby.MapScenes[3]), "맵4 ESC 나가기 → 클리어 기록 없음");
                FindFirstObjectByType<MpMenu>().StartSingle(3);
                yield return WaitMap(3);
                yield return CheckFinalExit();
                LevelManager.Instance.GoHome(); yield return BackHome("최종 클리어 Home");
                Check(LevelManager.IsMapCleared(MpLobby.MapScenes[3]), "맵4 클리어 Home → 클리어 기록");
            }
            else if (i % 2 == 0) { LevelManager.Instance.CompleteLevel(); Check(LevelManager.Instance.IsCleared, $"맵{i + 1} 클리어 화면"); LevelManager.Instance.GoHome(); yield return BackHome("클리어 Home"); }
            else { PauseMenuController.OnLeaveToMain(); yield return BackHome("ESC 나가기"); }
            FlushErrors("맵" + (i + 1));
        }
        // 맵 1부터 Next Stage로 끝까지(컨트롤러가 다음 맵에서도 살아 있는지)
        FindFirstObjectByType<MpMenu>().StartSingle(0);
        yield return WaitMap(0);
        for (int i = 1; i < 4; i++)
        {
            LevelManager.Instance.CompleteLevel();
            LevelManager.Instance.GoNext();
            yield return WaitMap(i);
            Check(!LevelManager.Instance.IsCleared && Time.timeScale == 1f, $"Next Stage → 맵{i + 1} 시간 정상");
            CheckControllers($"Next Stage 맵{i + 1}");
            FlushErrors("Next 맵" + (i + 1));
        }
        for (int i = 0; i < saved.Length; i++)
            if (saved[i] == 1) PlayerPrefs.SetInt(LevelManager.ClearKey(MpLobby.MapScenes[i]), 1); else PlayerPrefs.DeleteKey(LevelManager.ClearKey(MpLobby.MapScenes[i]));
        PlayerPrefs.Save();
    }

    IEnumerator Multi()
    {
        bool host = Arg("-mpsmoke") == "host";
        int slot = int.Parse(Arg("-slot")), map = int.Parse(Arg("-map") ?? "0");
        string file = Arg("-codefile");
        yield return Until(() => FindFirstObjectByType<MpMenu>() != null, 20f);
        var mp = MpNet.Ensure();
        if (args.Contains("-roomcheck")) { yield return CheckRooms(mp, host, slot, file); yield break; }
        if (host)
        {
            var c = mp.CreateRoom(); yield return Until(() => c.IsCompleted, 40f);
            Check(c.IsCompleted && c.Result == null, "방 생성 " + (c.IsCompleted ? c.Result : "시간 초과"));
            File.WriteAllText(file + ".tmp", mp.Session.Code); // 쓰는 중에 참가자가 읽으면 공유 위반 — 다 쓴 뒤 이름 바꾸기
            File.Move(file + ".tmp", file);
        }
        else
        {
            yield return Until(() => File.Exists(file) && new FileInfo(file).Length > 0, 60f);
            var c = mp.JoinRoom(File.ReadAllText(file)); yield return Until(() => c.IsCompleted, 40f);
            Check(c.IsCompleted && c.Result == null, "방 입장 " + (c.IsCompleted ? c.Result : "시간 초과"));
            if (args.Contains("-crashback")) // 튕긴 뒤 게임을 다시 켠 사람
            {
                yield return Until(() => NetProtoRunner.LocalPlayer != null, 90f);
                Check(NetProtoRunner.LocalPlayer != null && MpLobby.I.SlotOf(mp.NM.LocalClientId) == slot, "다시 켠 뒤 내 도형 되찾음");
                yield return new WaitForSecondsRealtime(15f);
                yield break;
            }
        }
        yield return Until(() => MpLobby.I != null && MpLobby.I.IsSpawned && MpLobby.I.Owners.Count == 3, 20f);
        var L = MpLobby.I;
        L.ClaimSlotRpc(slot);
        yield return Until(() => L.Owners[slot] == mp.NM.LocalClientId, 10f);
        L.SetReadyRpc(true);
        if (host)
        {
            L.SetMapRpc(map);
            yield return Until(() => L.CanStart && L.Map.Value == map, 90f);
            Check(L.CanStart, "3명 준비 완료");
            L.StartRpc();
        }
        string path = MpLobby.MapScenes[map];
        if (args.Contains("-loadleave")) { yield return CheckLoadLeave(L, slot, path); yield break; }
        yield return Until(() => Active == path, 90f);
        yield return Until(() => NetProtoRunner.LocalPlayer != null, 90f);
        Check(NetProtoRunner.LocalPlayer != null, $"맵{map + 1} 내 도형 스폰");
        yield return new WaitForSecondsRealtime(6f);
        var me = NetProtoRunner.LocalPlayer;
        float y1 = me.position.y;
        var bodies = FindObjectsByType<NetProtoPlayer>(FindObjectsSortMode.None);
        Check(bodies.Length == 3, "네트워크 도형 3개");
        float minGap = float.MaxValue;
        for (int a = 0; a < bodies.Length; a++)
            for (int b = a + 1; b < bodies.Length; b++)
            {
                var d = bodies[a].transform.position - bodies[b].transform.position; d.y = 0;
                minGap = Mathf.Min(minGap, d.magnitude);
            }
        Check(minGap > 1f, $"멀티 맵{map + 1} 도형끼리 겹치지 않음 (최소 간격 {minGap:F2}m)");
        CheckControllers($"멀티 맵{map + 1}");
        if (map == 3) Check(FindFirstObjectByType<Map4Director>().LoadedSectorCount == 8, "맵4 섹터 8개 로드");
        if (map == 3)
        {
            Check(FindFirstObjectByType<DreamThreadController>() != null && FindFirstObjectByType<ThreadPinPlacer>() != null, "맵4 실·핀 기믹 존재");
            var bridges = FindObjectsByType<ThreadBridge>(FindObjectsSortMode.None);
            Check(bridges.Length > 0 && bridges.All(b => !b.allowPinBranches), $"맵4 줄다리 핀 가지 차단 ({bridges.Count(b => !b.allowPinBranches)}/{bridges.Length})");
            var levers = FindObjectsByType<SequenceLever>(FindObjectsSortMode.None);
            var icons = FindObjectsByType<Transform>(FindObjectsSortMode.None).Where(t => t.name.StartsWith("LeverSymbolIcon_") && t.parent == null).ToArray();
            Check(levers.Length == 3 && icons.Length == 3 && icons.All(t => t.GetComponentsInChildren<LineRenderer>().Length >= 1 && (t.lossyScale - Vector3.one).sqrMagnitude < 1e-4f), $"맵4 S2 레버 기호 표시·배율 1 (기호 {icons.Length}/레버 {levers.Length})");
        }
        var pause = FindFirstObjectByType<PauseMenuController>();
        var t = typeof(PauseMenuController); var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        t.GetMethod("Open", flags).Invoke(pause, null);
        Check(Time.timeScale == 1f, "멀티 ESC는 시간을 멈추지 않음");
        t.GetMethod("Close", flags).Invoke(pause, null);
        yield return new WaitForSecondsRealtime(6f);
        Debug.Log($"[Smoke] 내 도형 위치 {me.position:F2}");
        Check(Mathf.Abs(me.position.y - y1) < 1f, $"멀티 맵{map + 1} 바닥 위 유지 (y {y1:F2}→{me.position.y:F2})");
        if (map == 3)
        {
            Check(me.GetComponent<Lab_AntiStuck>() != null && me.GetComponent<Rigidbody>().collisionDetectionMode == CollisionDetectionMode.ContinuousDynamic, "맵4 전용 도형 설정이 내 몸에 적용됨");
            var iso = FindFirstObjectByType<Lab_IsolationFlow>().controller;
            if (host)
            {
                Check(iso.RequestCapture(me.gameObject), "맵4 격리 준비 시작"); // 나는 방 밖에 있다 = 안쪽 도형이 방을 떠난 상태
                yield return new WaitForSecondsRealtime(0.5f);
                Check(iso.Current == IsolationRescueController.State.Idle, $"맵4 안쪽 도형이 방을 떠나면 격리 준비 취소 ({iso.Current})");
            }
        }
        if (args.Contains("-tolobby")) yield return CheckReturnToLobby(L, mp, slot, host, map, path);
        else if (args.Contains("-crash")) yield return CheckCrash(L, slot);
        else if (map == 1) yield return CheckKitchenMp(L, slot);
        else if (map == 2) yield return CheckToyWorldMp(L, slot);
        else if (map == 3 && args.Contains("-rejoin")) yield return CheckLabRejoinMp(slot);
        else if (map == 3 && args.Contains("-isospread")) yield return CheckIsolationSpreadMp(L, slot, host);
        else if (map == 3) { yield return CheckHazardsMp(slot, host); yield return CheckScaleResetMp(L, slot, host, map); yield return CheckLabPuzzlesMp(L, slot, host); }
        else if (args.Contains("-rejointeam")) { yield return CheckRejoinTeamCheckpoint(slot); }
        else if (args.Contains("-rejoin")) { yield return CheckRejoinCheckpoint(slot); }
        else { yield return CheckScaleResetMp(L, slot, host, map); yield return CheckCoopPlatformMp(slot, host); }
        if (!args.Contains("-tolobby") && !args.Contains("-crash") && !args.Contains("-rejoin") && !args.Contains("-rejointeam") && !args.Contains("-isospread")) { yield return CheckThreadAnchorMp(slot); yield return CheckQaParticipantMp(slot); }
        FlushErrors("멀티 맵" + (map + 1));
        yield return new WaitForSecondsRealtime(host ? 8f : 2f);
        var leave = mp.Leave(null);
        yield return Until(() => leave.IsCompleted, 20f);
        yield return BackHome("멀티 나가기");
        // 멀티를 하고 나온 뒤의 싱글: 네트워크 도형·상태가 남지 않아야 한다
        FindFirstObjectByType<MpMenu>().StartSingle(0);
        yield return WaitMap(0);
        yield return CheckPlayable(0);
        FlushErrors("멀티 뒤 싱글");
    }

    // PR150 검토 2·4번: 방 안에서 준비 → R로 나가면 취소되고 다시 시작 가능, 셋이 동시에 S2 바깥 안전점으로 복귀해도 안 겹침,
    // 안쪽 사람이 게임을 강제 종료해도 취소. 슬롯 2는 마지막에 스스로 죽는다.
    IEnumerator CheckIsolationSpreadMp(MpLobby L, int slot, bool host)
    {
        var me = NetProtoRunner.LocalPlayer;
        var mover = me.GetComponent<PlayerMover>();
        var iso = FindFirstObjectByType<Lab_IsolationFlow>().controller;
        var rc = FindFirstObjectByType<RespawnController>();
        SectionSafePoint Safe(string id) => FindObjectsByType<SectionSafePoint>(FindObjectsSortMode.None).First(p => p.sectionId == id);
        Vector3 inside = Safe("S2_InsideSafe").transform.position + Vector3.up * 0.5f;
        var outside = Safe("S2_OutsideSafe");
        float MinGap()
        {
            var b = FindObjectsByType<NetProtoPlayer>(FindObjectsSortMode.None).Select(p => p.transform.position).ToArray();
            float g = float.MaxValue;
            for (int i = 0; i < b.Length; i++) for (int j = i + 1; j < b.Length; j++) { var d = b[i] - b[j]; d.y = 0; g = Mathf.Min(g, d.magnitude); }
            return g;
        }

        // 1) 방 안에서 준비 시작 → R
        if (host)
        {
            QaCommandConsole.TeleportPlayer(mover, inside);
            yield return new WaitForSecondsRealtime(1.5f);
            Check(iso.RequestCapture(me.gameObject), "격리 준비 시작(방 안)");
            yield return new WaitForSecondsRealtime(1f);
            Check(iso.Current == IsolationRescueController.State.Preparing, $"방 안에 있으면 준비 유지 ({iso.Current})");
            rc.RespawnPlayer(me.gameObject);
            yield return Until(() => iso.Current == IsolationRescueController.State.Idle, 6f);
            Check(iso.Current == IsolationRescueController.State.Idle, $"방 안에서 R → 준비 취소 ({iso.Current})");
        }
        yield return Barrier("iso-r", slot);
        yield return Until(() => iso.Current == IsolationRescueController.State.Idle, 5f);
        Check(iso.Current == IsolationRescueController.State.Idle, $"R 취소가 이 화면에도 반영 ({iso.Current})");
        if (host)
        {
            yield return new WaitForSecondsRealtime(4f); // 복귀 연출이 끝나야 다시 옮길 수 있다
            QaCommandConsole.TeleportPlayer(mover, inside);
            yield return new WaitForSecondsRealtime(1.5f);
            Check(iso.RequestCapture(me.gameObject), "취소 뒤 다시 격리 준비 시작");
            QaCommandConsole.TeleportPlayer(mover, outside.transform.position + Vector3.back * 4f);
            yield return Until(() => iso.Current == IsolationRescueController.State.Idle, 5f);
            Check(iso.Current == IsolationRescueController.State.Idle, $"두 번째 준비도 방을 나가면 취소 ({iso.Current})");
        }

        // 2) 셋이 같은 순간 보조 지점 없는 안전점으로 복귀
        yield return Barrier("spread", slot);
        yield return new WaitForSecondsRealtime(1f);
        rc.RespawnPlayer(me.gameObject, outside);
        yield return new WaitForSecondsRealtime(4f);
        yield return Barrier("spread-done", slot);
        yield return new WaitForSecondsRealtime(1f);
        float gap = MinGap();
        Debug.Log($"[Smoke] INFO 동시 복귀 위치 {me.position:F2}");
        Check(gap > 1f, $"S2 바깥 안전점 동시 복귀에 안 겹침 (최소 간격 {gap:F2}m)");

        // 3) 안쪽 사람(슬롯 2)이 준비 중에 강제 종료
        yield return Barrier("iso-crash", slot);
        if (slot == 2)
        {
            QaCommandConsole.TeleportPlayer(mover, inside);
            yield return new WaitForSecondsRealtime(4f);
            System.Diagnostics.Process.GetCurrentProcess().Kill();
        }
        if (host)
        {
            yield return new WaitForSecondsRealtime(2f);
            var body = FindObjectsByType<NetProtoPlayer>(FindObjectsSortMode.None).First(p => p.OwnerClientId == L.Owners[2]);
            Check(iso.RequestCapture(body.gameObject), "슬롯 2를 안쪽으로 격리 준비 시작");
        }
        yield return Until(() => iso.Current == IsolationRescueController.State.Preparing, 5f);
        yield return Until(() => iso.Current == IsolationRescueController.State.Idle, 60f);
        Check(iso.Current == IsolationRescueController.State.Idle, $"안쪽 사람 강제 종료 → 준비 취소 ({iso.Current})");
    }

    // 메뉴 화면을 차례로 띄워 IMGUI 오류를 잡고 스크린샷을 남긴다(버튼 클릭 자체는 사람이 확인)
    // 슬롯 2는 나가기 없이 프로세스가 죽고, 밖에서 -crashback으로 다시 켠다. 남은 사람은 그 자리가 되살아나는지 본다.
    IEnumerator CheckCrash(MpLobby L, int slot)
    {
        ulong old = L.Owners[2];
        yield return Barrier("crash", slot);
        if (slot == 2)
        {
            yield return new WaitForSecondsRealtime(2f);
            System.Diagnostics.Process.GetCurrentProcess().Kill();
        }
        yield return Until(() => L.Owners[2] != old, 150f);
        Check(L.Owners[2] != old, "튕긴 사람이 자기 슬롯을 되찾음");
        yield return new WaitForSecondsRealtime(8f);
        int n = FindObjectsByType<NetProtoPlayer>(FindObjectsSortMode.None).Length;
        Check(n == 3, $"도형이 겹치지 않고 3개 ({n})");
    }

    IEnumerator MenuViews()
    {
        var menu = FindFirstObjectByType<MpMenu>();
        var field = typeof(MpMenu).GetField("v", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        string dir = Arg("-shots");
        foreach (string name in new[] { "Home", "Single", "Multi", "Join" })
        {
            field.SetValue(menu, Enum.Parse(field.FieldType, name));
            for (int i = 0; i < 3; i++) yield return null;
            if (dir != null) ScreenCapture.CaptureScreenshot(Path.Combine(dir, "menu_" + name + ".png"));
            for (int i = 0; i < 3; i++) yield return null;
        }
        var pause = FindFirstObjectByType<PauseMenuController>();
        pause.OpenSettings();
        field.SetValue(menu, Enum.Parse(field.FieldType, "Settings"));
        for (int i = 0; i < 3; i++) yield return null;
        if (dir != null) ScreenCapture.CaptureScreenshot(Path.Combine(dir, "menu_Settings.png"));
        for (int i = 0; i < 3; i++) yield return null;
        Check(pause.SettingsOpen && Time.timeScale == 1f && !InputGate.Blocked, "메인 화면 설정 열기(게임 상태 변화 없음)");
        typeof(PauseMenuController).GetMethod("LeaveSettings", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(pause, null);
        for (int i = 0; i < 3; i++) yield return null;
        Check(!pause.SettingsOpen && field.GetValue(menu).ToString() == "Home", "설정 닫으면 메인 화면 복귀");
        FlushErrors("메뉴 화면");
    }

    // 맵 4 섹터가 로드되는 도중 나가도 섹터가 메인 화면에 남지 않아야 한다
    IEnumerator LeaveDuringMap4Load()
    {
        FindFirstObjectByType<MpMenu>().StartSingle(3);
        yield return Until(() => Active == MpLobby.MapScenes[3], 90f);
        PauseMenuController.OnLeaveToMain();
        yield return BackHome("맵4 로딩 중 나가기");
        yield return new WaitForSecondsRealtime(8f);
        Check(SceneManager.sceneCount == 1 && SceneManager.GetActiveScene().name == MpNet.HomeScene, $"맵4 로딩 중 나가기 후 남은 씬 없음 (씬 {SceneManager.sceneCount}개)");
        FlushErrors("맵4 로딩 중 나가기");
    }
}
#endif
