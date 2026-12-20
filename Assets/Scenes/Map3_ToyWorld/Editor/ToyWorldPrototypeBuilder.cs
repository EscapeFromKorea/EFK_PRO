using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public static class ToyWorldPrototypeBuilder
{
    public const string ScenePath = "Assets/Scenes/Map3_ToyWorld/Scenes/Map3_ToyWorld.unity";
    private const string MaterialFolder = "Assets/Scenes/Map3_ToyWorld/Materials";

    private static readonly Dictionary<string, Material> Materials = new Dictionary<string, Material>();

    private sealed class PlazaRefs
    {
        public Transform returnPoint;
        public HubProgressDisplay progress;
    }

    private sealed class BranchRefs
    {
        public ToyWorldRepairItem item;
    }

    [MenuItem("Tools/The Axiom/Build Map3 ToyWorld Prototype")]
    public static void BuildMenu() => BuildPrototype();

    public static void BuildFromCommandLine()
    {
        try
        {
            BuildPrototype();
            int errors = ToyWorldPrototypeValidator.ValidateScene(false);
            if (errors > 0) throw new InvalidOperationException($"Map3 validation failed with {errors} error(s).");
            Debug.Log("[ToyWorldBuilder] Command-line build and validation passed.");
        }
        catch (Exception exception)
        {
            Debug.LogException(exception);
            throw;
        }
    }

    [MenuItem("Tools/The Axiom/Rebuild Train Yard RailCart Sector")]
    public static void RebuildTrainYardMenu() => RebuildTrainYardSector();

    public static void RebuildTrainYardFromCommandLine()
    {
        try
        {
            RebuildTrainYardSector();
            int errors = ToyWorldPrototypeValidator.ValidateScene(false);
            if (errors > 0) throw new InvalidOperationException($"Map3 validation failed with {errors} error(s).");
            Debug.Log("[ToyWorldBuilder] Train Yard RailCart rebuild and validation passed.");
        }
        catch (Exception exception)
        {
            Debug.LogException(exception);
            throw;
        }
    }

    private static void RebuildTrainYardSector()
    {
        EnsureFolders();
        LoadMaterials();

        Scene scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        GameObject root = GameObject.Find("Map3_ToyWorld_Root");
        if (root == null) throw new InvalidOperationException("Map3_ToyWorld_Root is missing.");

        Transform generated = root.transform.Find("Generated");
        Transform areas = generated != null ? generated.Find("Areas") : null;
        Transform safety = generated != null ? generated.Find("CheckpointsAndResetVolumes") : null;
        Transform debug = generated != null ? generated.Find("Debug_RouteMarkers") : null;
        if (areas == null || safety == null)
            throw new InvalidOperationException("Map3 generated roots are incomplete.");

        Transform oldArea = areas.Find("Branch_TrainYard");
        if (oldArea != null) UnityEngine.Object.DestroyImmediate(oldArea.gameObject);
        DestroyNamedChild(safety, "CP_TrainYard_Entry");
        DestroyNamedChild(safety, "CP_TrainYard");

        DestroyNamedChild(safety, "RESET_ObjectVolume_3");
        CreateObjectResetVolume(safety, 3, new Vector3(52.5f, -6f, 20f), new Vector3(58f, 2f, 42f));
        if (debug != null)
        {
            DestroyNamedChild(debug, "ROUTE_Train_Normal_ExistingCloudShuttle");
            DestroyNamedChild(debug, "ROUTE_Train_Bypass_RotatingBridgeOrAccelJump");
            DestroyNamedChild(debug, "ROUTE_Train_Normal_WindupRailCart");
            DestroyNamedChild(debug, "ROUTE_Train_Coop_MovingAnchorAndCargo");
            Node("ROUTE_Train_Normal_WindupRailCart", debug);
            Node("ROUTE_Train_Coop_MovingAnchorAndCargo", debug);
        }

        BranchRefs train = BuildTrainYard(areas, safety);
        ToyWorldLevelDirector director = generated.GetComponentInChildren<ToyWorldLevelDirector>(true);
        if (director == null) throw new InvalidOperationException("ToyWorldLevelDirector is missing.");
        train.item.director = director;

        ToyWorldArtDirector.ApplyTrainYard(generated);
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene, ScenePath);
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Selection.activeGameObject = areas.Find("Branch_TrainYard").gameObject;
        Debug.Log("[ToyWorldBuilder] Rebuilt only Branch_TrainYard with the RailCart route.");
    }

    private static void DestroyNamedChild(Transform parent, string childName)
    {
        Transform child = parent.Find(childName);
        if (child != null) UnityEngine.Object.DestroyImmediate(child.gameObject);
    }

    public static void BuildPrototype()
    {
        EnsureFolders();
        LoadMaterials();

        Scene scene = System.IO.File.Exists(ScenePath)
            ? EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single)
            : EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        GameObject root = GameObject.Find("Map3_ToyWorld_Root");
        if (root == null) root = new GameObject("Map3_ToyWorld_Root");

        Transform existingGenerated = root.transform.Find("Generated");
        if (existingGenerated != null) UnityEngine.Object.DestroyImmediate(existingGenerated.gameObject);

        Transform generated = Node("Generated", root.transform);
        if (root.transform.Find("Manual") == null) Node("Manual", root.transform);

        Transform managers = Node("Managers", generated);
        Transform players = Node("Players", generated);
        Transform areas = Node("Areas", generated);
        Transform shared = Node("SharedPuzzleObjects", generated);
        Transform safety = Node("CheckpointsAndResetVolumes", generated);
        Transform lighting = Node("GrayboxLighting", generated);
        Transform debug = Node("Debug_RouteMarkers", generated);

        Camera camera = BuildLightingAndCamera(lighting);
        BuildPlayers(players, camera);

        RespawnController respawn = managers.gameObject.AddComponent<RespawnController>();
        respawn.killY = -12f;
        respawn.outOfBoundsSeconds = 0.8f;
        respawn.dropExtraHeight = 5f;
        respawn.showDebugGui = false;

        managers.gameObject.AddComponent<PuzzleResetManager>();
        ToyWorldLevelDirector director = managers.gameObject.AddComponent<ToyWorldLevelDirector>();
        HubProgressDisplay progress = managers.gameObject.AddComponent<HubProgressDisplay>();
        SnapBlockController snapController = managers.gameObject.AddComponent<SnapBlockController>();
        snapController.snapDistance = 0.45f;
        snapController.snapAngleToleranceDeg = 15f;
        snapController.maxBlocksPerStructure = 14;

        FrictionStickerController stickerController = managers.gameObject.AddComponent<FrictionStickerController>();
        stickerController.aimRange = 4f;
        stickerController.slipCount = 2;
        stickerController.velcroCount = 2;

        BuildDreamThreadManager(managers);

        PlazaRefs plaza = BuildPlaza(areas, safety, progress);
        BuildToyBox(areas, shared, safety);
        BranchRefs fort = BuildBlockFort(areas, shared, safety);
        BranchRefs train = BuildTrainYard(areas, safety);
        BuildTrainYardEast(areas, safety);
        BranchRefs doll = BuildDollHouse(areas, shared, safety);
        MusicBoxRepairController musicBox;
        doorPhysics finalGate;
        doorPhysics installationGate;
        BuildFinalRoom(areas, shared, safety, director, out musicBox, out finalGate, out installationGate);

        director.finalGate = finalGate;
        director.installationGate = installationGate;
        director.musicBox = musicBox;
        director.hubProgress = progress;
        musicBox.director = director;

        fort.item.director = director;
        train.item.director = director;
        doll.item.director = director;
        BuildWorldSafety(safety);
        BuildRouteMarkers(debug);
        ToyWorldArtDirector.Apply(generated);

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene, ScenePath);
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Selection.activeGameObject = root;
        Debug.Log($"[ToyWorldBuilder] Built playable stylized ToyWorld at {ScenePath}. Manual subtree was preserved.");
    }

    private static Camera BuildLightingAndCamera(Transform parent)
    {
        GameObject cameraObject = new GameObject("Main Camera");
        cameraObject.tag = "MainCamera";
        cameraObject.transform.SetParent(parent, false);
        cameraObject.transform.position = new Vector3(0f, 8f, -58f);
        cameraObject.transform.rotation = Quaternion.Euler(20f, 0f, 0f);
        Camera camera = cameraObject.AddComponent<Camera>();
        camera.farClipPlane = 250f;
        cameraObject.AddComponent<AudioListener>();
        PlayerFollowCamera follow = cameraObject.AddComponent<PlayerFollowCamera>();
        follow.offset = new Vector3(0f, 7f, -11f);
        follow.lookHeightOffset = 1f;
        follow.enableMouseOrbit = true;

        GameObject sun = new GameObject("Directional Light");
        sun.transform.SetParent(parent, false);
        sun.transform.rotation = Quaternion.Euler(48f, -32f, 0f);
        Light light = sun.AddComponent<Light>();
        light.type = LightType.Directional;
        light.intensity = 1.1f;
        light.shadows = LightShadows.Soft;

        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
        RenderSettings.ambientSkyColor = new Color(0.45f, 0.5f, 0.62f);
        RenderSettings.ambientEquatorColor = new Color(0.28f, 0.3f, 0.34f);
        RenderSettings.ambientGroundColor = new Color(0.12f, 0.13f, 0.16f);
        return camera;
    }

    private static void BuildPlayers(Transform parent, Camera camera)
    {
        string[] menuItems =
        {
            "Tools/PlayerSystem/Create Player/Sphere",
            "Tools/PlayerSystem/Create Player/Cube",
            "Tools/PlayerSystem/Create Player/Tetrahedron"
        };
        string[] objectNames = { "Player_Sphere", "Player_Cube", "Player_Tetrahedron" };
        float[] xPositions = { -1.5f, 0f, 1.5f };

        for (int i = 0; i < menuItems.Length; i++)
        {
            if (!EditorApplication.ExecuteMenuItem(menuItems[i]))
                throw new InvalidOperationException("Could not invoke existing player builder: " + menuItems[i]);
            GameObject player = GameObject.Find(objectNames[i]);
            if (player == null) throw new InvalidOperationException("Existing PlayerSystem builder did not create " + objectNames[i]);
            Transform visual = player.transform.Find("Player_Mesh/Player_MeshVisual");
            int materialIndex = i == 0 ? 1 : i == 1 ? 0 : 2;
            Material material = AssetDatabase.LoadAssetAtPath<Material>("Assets/LevelDesignSystem/Materials/Codex/Codex_Player_" + materialIndex + ".mat");
            if (visual == null || material == null) throw new InvalidOperationException("Player visual or material missing: " + objectNames[i]);
            visual.GetComponent<Renderer>().sharedMaterial = material;
            player.transform.SetParent(parent, true);
            player.transform.position = new Vector3(xPositions[i], 0.05f, -50f);
        }

        PlayerMover initialPlayer = GameObject.Find("Player_Sphere").GetComponent<PlayerMover>();
        PlayerFollowCamera follow = camera.GetComponent<PlayerFollowCamera>();
        follow.target = initialPlayer.transform;
        PlayerControlSwitcher switcher = UnityEngine.Object.FindFirstObjectByType<PlayerControlSwitcher>();
        if (switcher != null)
        {
            switcher.initialPlayer = initialPlayer;
            switcher.transform.SetParent(parent, true);
        }
    }

    private static void BuildDreamThreadManager(Transform parent)
    {
        GameObject controllerObject = new GameObject("DreamThreadController_Map3");
        controllerObject.transform.SetParent(parent, false);
        DreamThreadController controller = controllerObject.AddComponent<DreamThreadController>();
        controller.maxLength = 10f;
        controller.minLength = 1.5f;
        LineRenderer line = controllerObject.GetComponent<LineRenderer>();
        line.sharedMaterial = AssetDatabase.LoadAssetAtPath<Material>(
            "Assets/DreamThreadSystem/Materials/DreamThread_Line_Mat.mat");
        line.widthMultiplier = controller.lineWidth;

        GameObject pinPlacer = new GameObject("DreamThreadPinPlacer_Map3");
        pinPlacer.transform.SetParent(parent, false);
        pinPlacer.AddComponent<ThreadPinPlacer>();
    }

    private static PlazaRefs BuildPlaza(Transform areas, Transform safety, HubProgressDisplay progress)
    {
        Transform area = Node("ToyPlaza_Hub", areas);
        Box("GEO_PlazaFloor", area, new Vector3(0f, -0.5f, 0f), new Vector3(30f, 1f, 30f), Mat("Ground"));
        Box("GEO_MusicBoxSilhouette", area, new Vector3(0f, 4f, 13f), new Vector3(12f, 8f, 2f), Mat("MusicBoxDark"));

        Transform returnPoint = Node("HubReturnPoint", area);
        returnPoint.position = new Vector3(0f, 0f, 6f);

        Renderer[] slots = new Renderer[3];
        Renderer[] beacons = new Renderer[3];
        Color[] colors = { new Color(1f, 0.4f, 0.08f), new Color(0.1f, 0.9f, 0.85f), new Color(0.9f, 0.2f, 0.8f) };
        Vector3[] slotPositions = { new Vector3(-3f, 0.35f, 2f), new Vector3(0f, 0.35f, 2f), new Vector3(3f, 0.35f, 2f) };
        Vector3[] beaconPositions = { new Vector3(-13f, 2f, 6f), new Vector3(13f, 2f, 6f), new Vector3(10f, 2f, -12f) };
        for (int i = 0; i < 3; i++)
        {
            GameObject slot = Box("VIS_HubSlot_" + ((ToyWorldRepairItemType)i), area, slotPositions[i], new Vector3(2f, 0.7f, 2f), Mat("Inactive"), false);
            slots[i] = slot.GetComponentInChildren<Renderer>();
            GameObject beacon = Box("VIS_BranchBeacon_" + i, area, beaconPositions[i], new Vector3(1f, 4f, 1f), MaterialForColor("Route" + i, colors[i]), false);
            beacons[i] = beacon.GetComponentInChildren<Renderer>();
        }
        progress.itemSlots = slots;
        progress.branchBeacons = beacons;

        Walkway("GEO_Path_ToyBox_To_Plaza", areas, new Vector3(0f, 0f, -31f), new Vector3(0f, 0f, -15f), 6f);
        Walkway("GEO_Path_Plaza_To_BlockFort", areas, new Vector3(-14f, 0f, 5f), new Vector3(-27f, 0f, 12f), 5f);
        Walkway("GEO_Path_Plaza_To_TrainYard", areas, new Vector3(14f, 0f, 5f), new Vector3(27f, 0f, 12f), 5f);
        Walkway("GEO_Path_Plaza_To_DollHouse", areas, new Vector3(10f, 0f, -12f), new Vector3(24f, 0f, -25f), 5f);
        Walkway("GEO_Path_Plaza_To_Final", areas, new Vector3(0f, 0f, 15f), new Vector3(0f, 0f, 27f), 6f);

        Checkpoint("CP_ToyPlaza", safety, new Vector3(0f, 2f, -10f));
        return new PlazaRefs { returnPoint = returnPoint, progress = progress };
    }

    private static void BuildToyBox(Transform areas, Transform shared, Transform safety)
    {
        Transform area = Node("ToyBox_Entrance", areas);
        Box("GEO_ToyBoxFloor", area, new Vector3(0f, -0.5f, -42f), new Vector3(28f, 1f, 22f), Mat("Ground"));
        Box("GEO_ToyBoxBackWall", area, new Vector3(0f, 4f, -53f), new Vector3(28f, 8f, 1f), Mat("Wall"));
        Box("GEO_ToyBoxLeftWall", area, new Vector3(-14f, 3f, -42f), new Vector3(1f, 6f, 22f), Mat("Wall"));
        Box("GEO_ToyBoxRightWall", area, new Vector3(14f, 3f, -42f), new Vector3(1f, 6f, 22f), Mat("Wall"));
        Box("GEO_BrokenShelf_Left", area, new Vector3(-9f, 2f, -35f), new Vector3(12f, 4f, 2f), Mat("Wall"));
        Box("GEO_BrokenShelf_Right", area, new Vector3(9f, 2f, -35f), new Vector3(12f, 4f, 2f), Mat("Wall"));
        Box("GEO_BrokenShelf_Center", area, new Vector3(0f, 2f, -34.5f), new Vector3(6f, 4f, 1f), Mat("Wall"));

        LiftPad shelfPad;
        LiftPlatform shelfLift = LiftSet("ExistingLift_ToyBoxShelf", area,
            new Vector3(0f, 0.25f, -37f), new Vector3(-7f, 0.15f, -42f), 3.5f, out shelfPad);
        shelfLift.moveSpeed = 1.4f;
        shelfPad.lightWeightGate = 2f;

        Portal enable = PortalObject("TRG_ToyBox_RollModeEnable", area, new Vector3(-7f, 2f, -46f), Portal.PortalAction.Enable);
        PortalObject("TRG_ToyBox_RollModeDisable", area, new Vector3(-7f, 2f, -43.5f), Portal.PortalAction.Disable);

        for (int i = 0; i < 8; i++)
        {
            float x = -5.5f + (i % 4) * 1.7f;
            float z = -49f + (i / 4) * 1.8f;
            SnapBlockObject("DYN_ToyBox_SnapBlock_" + (i + 1), shared, new Vector3(x, 0.55f, z), new Vector3(1.4f, 1.1f, 1.4f));
        }

        Seesaw("DYN_ToyBox_Seesaw_Bypass", area, new Vector3(7f, 0.7f, -43f), Quaternion.Euler(0f, 90f, 0f), true);
        Checkpoint("CP_ToyBox_Start", safety, new Vector3(0f, 2f, -50f));
        enable.name = "TRG_ToyBox_RollModeEnable_ExistingPortal";
    }

    private static BranchRefs BuildBlockFort(Transform areas, Transform shared, Transform safety)
    {
        Transform area = Node("Branch_BlockFort", areas);
        Box("GEO_BlockFortFloor", area, new Vector3(-40f, -0.5f, 18f), new Vector3(30f, 1f, 28f), Mat("Ground"));
        // 성벽은 바닥 깊이(28) 전체를 막는다 — 예전 22/24는 양 끝에 걸어서 돌아가는 틈을 남겼다.
        // 윗면 6.0(2026-11-27 플레이테스트로 5.5에서 상향). 씬에는 본체를 세로 1.1배 스케일해 아트까지 함께 늘렸다.
        Box("GEO_BlockFortWall", area, new Vector3(-37f, 2.75f, 18f), new Vector3(2f, 5.5f, 28.4f), Mat("Wall"));
        Box("GEO_BlockFortBattlement", area, new Vector3(-37f, 5.75f, 18f), new Vector3(3f, 0.5f, 28.3f), Mat("Accent"));
        // 안쪽 요새(윗면 5.5) — 열쇠는 그 위. 계단 블록(높이 1~5)을 쌓아야 오른다. 성벽 윗단에서 약 10 떨어져 뛰어 건널 수 없다.
        Box("GEO_BlockFortKeepWall_N", area, new Vector3(-52f, 2.5f, 20f), new Vector3(6f, 5f, 2f), Mat("Wall"));
        Box("GEO_BlockFortKeepWall_S", area, new Vector3(-52f, 2.5f, 16f), new Vector3(6f, 5f, 2f), Mat("Wall"));
        Box("GEO_BlockFortKeepWall_W", area, new Vector3(-54f, 2.5f, 18f), new Vector3(2f, 5f, 6f), Mat("Wall"));
        Box("GEO_BlockFortKeepWall_E", area, new Vector3(-50f, 2.5f, 18f), new Vector3(2f, 5f, 6f), Mat("Wall"));
        Box("GEO_BlockFortKeepBattlement", area, new Vector3(-52f, 5.25f, 18f), new Vector3(7f, 0.5f, 7f), Mat("Accent"));

        for (int i = 0; i < 5; i++)
        {
            float height = i + 1f;
            GameObject step = SnapBlockObject("DYN_BlockFort_StairBlock_" + (i + 1), shared,
                new Vector3(-25.75f - i * 2.25f, height * 0.5f, 17f), new Vector3(2.2f, height, 3f));
            step.GetComponent<Rigidbody>().mass = 4f + i * 2f;
        }
        for (int i = 0; i < 4; i++)
            SnapBlockObject("DYN_BlockFort_LooseBlock_" + (i + 1), shared, new Vector3(-30f + i * 1.7f, 0.55f, 23f), new Vector3(1.4f, 1.1f, 1.4f));

        GameObject slipRamp = Ramp("GEO_BlockFort_SlipRamp_Bypass", area,
            new Vector3(-26f, 0.2f, 27f), new Vector3(-37f, 5.65f, 27f), 3.2f, Mat("Slip"));
        slipRamp.AddComponent<StickerSurface>();
        Seesaw("DYN_BlockFort_Seesaw_Bypass", area, new Vector3(-31f, 0.7f, 10f), Quaternion.identity, true);

        Checkpoint("CP_BlockFort", safety, new Vector3(-44f, 2f, 18f));
        ToyWorldRepairItem item = RepairItem("GOAL_WindUpSpring", area, ToyWorldRepairItemType.WindUpSpring,
            new Vector3(-52f, 6.7f, 18f), Mat("Spring"));
        return new BranchRefs { item = item };
    }


    private static BranchRefs BuildTrainYard(Transform areas, Transform safety)
    {
        Transform area = Node("Branch_TrainYard", areas);
        Box("GEO_TrainWestBank", area, new Vector3(33f, -0.5f, 20f), new Vector3(16f, 1f, 38f), Mat("Ground"));
        Box("GEO_TrainEastBank", area, new Vector3(72f, -0.5f, 20f), new Vector3(16f, 1f, 38f), Mat("Ground"));
        // 2026-12-01 플레이테스트: 협곡 바닥 장식판(회색)은 뺐다 — 동쪽 확장 구역과 같음.

        Vector3[] railPoints =
        {
            new Vector3(37f, 0.35f, 8f),
            new Vector3(45f, 0.35f, 10f),
            new Vector3(50f, 0.35f, 20f),
            new Vector3(57f, 0.35f, 31f),
            new Vector3(68f, 0.35f, 30f),
        };
        Vector3[] curvePoints =
        {
            new Vector3(41f, 0.35f, 5.5f),
            new Vector3(48f, 0.35f, 14f),
            new Vector3(52f, 0.35f, 29f),
            new Vector3(63f, 0.35f, 34f),
        };

        RailPath path = CreateTrainRailPath(area, railPoints, curvePoints);
        CreateTrainRailBed(area, path, 8, 3.6f);

        // 2026-11-30: 카트는 레일 반대편 끝(동쪽 강둑)에서 시작한다 — 역방향으로 감아 불러온다.
        GameObject cartObject = RailCartMenuItem.CreateRailCartAt(railPoints[railPoints.Length - 1]);
        cartObject.name = "DYN_Train_RailCart";
        cartObject.transform.SetParent(area, true);
        RailCart cart = cartObject.GetComponent<RailCart>();
        if (cart.path != null) UnityEngine.Object.DestroyImmediate(cart.path.gameObject);
        cart.path = path;
        cart.maxSpeed = 5.5f;
        cart.releaseDelay = 3f;
        cart.GetComponent<Rigidbody>().interpolation = RigidbodyInterpolation.Interpolate;

        GameObject axleObject = WindupAxleMenuItem.CreateWindupAxleAt(new Vector3(31f, 0f, 10f));
        axleObject.name = "WindupAxle_TrainStation";
        axleObject.transform.SetParent(area, true);
        WindupAxle axle = axleObject.GetComponent<WindupAxle>();
        axle.crank.GetComponent<BoxCollider>().isTrigger = true;
        ToyWorldTrainAxleInput normalInput = axle.crank.gameObject.AddComponent<ToyWorldTrainAxleInput>();
        normalInput.axle = axle;
        normalInput.deltaPerHit = 1f;
        cart.axle = axle;
        CreateTrainCartAnchor(cartObject.transform);

        for (int i = 0; i < 2; i++)
        {
            GameObject cargo = SnapBlockObject("DYN_Train_CargoBlock_" + (i + 1), area,
                new Vector3(29.5f + i * 1.8f, 0.55f, 20f), new Vector3(1.4f, 1.1f, 1.4f));
            cargo.GetComponent<Rigidbody>().mass = 6f;
        }

        Checkpoint("CP_TrainYard_Entry", safety, new Vector3(30f, 2f, 8f));
        Checkpoint("CP_TrainYard", safety, new Vector3(74f, 2f, 30f));
        // 2026-11-30: Gear는 동쪽 확장 구역의 무지개 다리(동쪽 강둑 북쪽 끝) 너머 받침으로 옮겼다.
        ToyWorldRepairItem item = RepairItem("GOAL_PowerGear", area, ToyWorldRepairItemType.PowerGear,
            TrainGearPosition, Mat("Gear"));
        return new BranchRefs { item = item };
    }

    private static RailPath CreateTrainRailPath(Transform parent, Vector3[] points, Vector3[] controls, string name = "RailPath_TrainYard")
    {
        GameObject pathObject = new GameObject(name, typeof(RailPath), typeof(RailTrackVisual));
        pathObject.transform.SetParent(parent, false);
        RailPath path = pathObject.GetComponent<RailPath>();

        path.waypoints = new Transform[points.Length];
        for (int i = 0; i < points.Length; i++)
        {
            Transform waypoint = Node("Waypoint_" + (i + 1), pathObject.transform);
            waypoint.position = points[i];
            path.waypoints[i] = waypoint;
        }

        path.curveControlPoints = new Transform[controls.Length];
        for (int i = 0; i < controls.Length; i++)
        {
            Transform control = Node("CurveControl_" + (i + 1), pathObject.transform);
            control.position = controls[i];
            path.curveControlPoints[i] = control;
        }
        path.segmentMaxSafeSpeed = new[] { 9f, 8f, 8f, 9f };

        RailTrackVisual visual = pathObject.GetComponent<RailTrackVisual>();
        visual.gauge = 1.25f;
        visual.railWidth = 0.15f;
        visual.sleeperSize = new Vector3(2.25f, 0.15f, 0.45f);
        visual.sleeperEverySamples = 2;
        visual.samplesPerSegment = 24;
        visual.ForceRebuild();
        return path;
    }

    private static void CreateTrainRailBed(Transform parent, RailPath path, int samplesPerSegment, float width)
    {
        List<Collider> trackColliders = new List<Collider>();
        int index = 1;
        for (int segment = 0; segment < path.SegmentCount; segment++)
        {
            Vector3 previous = path.Evaluate(segment, 0f);
            for (int sample = 1; sample <= samplesPerSegment; sample++)
            {
                Vector3 next = path.Evaluate(segment, (float)sample / samplesPerSegment);
                Vector3 delta = next - previous;
                GameObject bed = Box("GEO_TrainTrackBed_" + index++, parent,
                    (previous + next) * 0.5f + Vector3.down * 0.2f,
                    new Vector3(width, 0.4f, delta.magnitude + 0.2f), Mat("Rail"));
                bed.transform.rotation = Quaternion.LookRotation(delta.normalized, Vector3.up);
                trackColliders.Add(bed.GetComponent<Collider>());
                previous = next;
            }
        }
        ToyWorldRailCartOnlyTrack collisionFilter = path.gameObject.AddComponent<ToyWorldRailCartOnlyTrack>();
        collisionFilter.trackColliders = trackColliders.ToArray();
    }

    private static void CreateTrainCartAnchor(Transform cart)
    {
        GameObject anchorObject = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        anchorObject.name = "WIRE_TrainCartAnchor";
        UnityEngine.Object.DestroyImmediate(anchorObject.GetComponent<Collider>());
        anchorObject.transform.SetParent(cart, false);
        anchorObject.transform.localPosition = new Vector3(0f, 2.25f, 0f);
        anchorObject.transform.localScale = Vector3.one * 0.45f;
        anchorObject.GetComponent<Renderer>().sharedMaterial = Mat("Wire");
        ThreadAnchor anchor = anchorObject.AddComponent<ThreadAnchor>();
        anchor.connectRange = 7f;
    }

    // ───────────────────────── 기차 마당 동쪽 확장 (2026-11-30, 협동 스테이지 초안) ─────────────────────────
    // 기존 레일카(서쪽→동쪽 강둑)는 그대로 두고 동쪽 강둑에서 새 협곡으로 이어 붙인다.
    // 구 = 태엽 A·B를 감아 카트 4대 조종 / 정사면체 = 카트 고리에 매달려 갈아타며 벽 2개를 핀으로 오름 /
    // 정육면체 = 전용 이동판으로 높이 5 받침에 가서 고리 역할 / 골 받침의 발판 → 강둑 북쪽 무지개 다리 10칸 → Gear.
    // 별도 구역(Branch_TrainYardEast)인 이유: 검증기가 Branch_TrainYard의 레일카를 정확히 1대로 검사한다.
    // 모든 수치는 측정 전 초안 — 사용자 플레이테스트로 조정한다.
    private static readonly Vector3 TrainGearPosition = new Vector3(72f, 1.2f, 62f);

    [MenuItem("Tools/The Axiom/Rebuild Train Yard East Extension")]
    public static void RebuildTrainYardEastMenu()
    {
        RebuildTrainYardEastInOpenScene();
        EditorSceneManager.MarkSceneDirty(SceneManager.GetActiveScene());
    }

    public static void RebuildTrainYardEastFromCommandLine()
    {
        try
        {
            Scene scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            RebuildTrainYardEastInOpenScene();
            int errors = ToyWorldPrototypeValidator.ValidateScene(false);
            if (errors > 0) throw new InvalidOperationException($"Map3 validation failed with {errors} error(s).");
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene, ScenePath);
            Debug.Log("[ToyWorldBuilder] Train Yard East extension rebuilt and validated.");
        }
        catch (Exception exception)
        {
            Debug.LogException(exception);
            throw;
        }
    }

    private static void RebuildTrainYardEastInOpenScene()
    {
        // 색을 다시 쓰지 않고 기존 머티리얼만 읽는다(LoadMaterials는 아트 패스가 바꾼 색을 덮어쓴다).
        Materials.Clear();
        foreach (string key in new[] { "Ground", "Wall", "Accent", "Dynamic", "Danger", "Rail", "Wire", "Checkpoint", "Jump", "Gold" })
        {
            Material material = AssetDatabase.LoadAssetAtPath<Material>(MaterialFolder + "/TW_" + key + ".mat");
            if (material == null) throw new InvalidOperationException("Missing Map3 material TW_" + key);
            Materials[key] = material;
        }

        GameObject root = GameObject.Find("Map3_ToyWorld_Root");
        if (root == null) throw new InvalidOperationException("Map3_ToyWorld_Root is missing — open Map3_ToyWorld first.");
        Transform areas = root.transform.Find("Generated/Areas");
        Transform safety = root.transform.Find("Generated/CheckpointsAndResetVolumes");
        if (areas == null || safety == null) throw new InvalidOperationException("Map3 generated roots are incomplete.");

        Transform old = areas.Find("Branch_TrainYardEast");
        if (old != null) UnityEngine.Object.DestroyImmediate(old.gameObject);
        DestroyNamedChild(safety, "CP_TrainEast_Wall1");
        DestroyNamedChild(safety, "CP_TrainEast_Start");
        BuildTrainYardEast(areas, safety);

        Transform gear = areas.Find("Branch_TrainYard/GOAL_PowerGear");
        if (gear == null) throw new InvalidOperationException("GOAL_PowerGear is missing.");
        gear.position = TrainGearPosition;
        Transform oldCanyon = areas.Find("Branch_TrainYard/VIS_TrainCanyonDanger");
        if (oldCanyon != null) UnityEngine.Object.DestroyImmediate(oldCanyon.gameObject);

        ToyWorldArtDirector.ApplyTrainYardEast(root.transform.Find("Generated"));
    }

    private static void BuildTrainYardEast(Transform areas, Transform safety)
    {
        Transform area = Node("Branch_TrainYardEast", areas);
        // 2026-12-01 플레이테스트: 협곡 바닥 장식판(회색)은 뺐다 — 떨어지면 RESET_PlayerOutOfBounds(-8.5)가 받는다.
        Checkpoint("CP_TrainEast_Start", safety, new Vector3(73f, 2f, 16f));

        // 지형: 벽 1(윗면 5), 벽 2(윗면 8), 골 받침(윗면 4), Gear 받침(윗면 0).
        // 2026-11-30 플레이테스트 3차: 벽 2를 2 낮추고(레일 3·레일 4 끝도 함께), 골 받침을 x+10·y+4.
        // 2026-11-30 플레이테스트: 정육면체 받침은 뺐다 — 정육면체는 이동판 위에 선 채로 고리가 된다.
        Box("GEO_TrainEast_Wall1", area, new Vector3(103.5f, -0.5f, 15f), new Vector3(5f, 11f, 10f), Mat("Wall"));
        Box("GEO_TrainEast_Wall2", area, new Vector3(139.5f, 0f, 24f), new Vector3(5f, 16f, 12f), Mat("Wall"));
        Box("GEO_TrainEast_GoalFloor", area, new Vector3(173f, 0.75f, 9f), new Vector3(10f, 6.5f, 14f), Mat("Ground"));
        Box("GEO_TrainEast_GearFloor", area, new Vector3(72f, -0.5f, 62f), new Vector3(6f, 1f, 6f), Mat("Ground"));

        // 태엽 A(카트 1·2), B(카트 3·4) — 동쪽 강둑 위, 구가 출발 지점에서 둘 다 감는다(휠 범위 3보다 멀리 떨어뜨림).
        WindupAxle axleA = TrainEastAxle("WindupAxle_TrainEast_A", area, new Vector3(77f, 0f, 13f));
        WindupAxle axleB = TrainEastAxle("WindupAxle_TrainEast_B", area, new Vector3(77f, 0f, 19f));

        // 태엽 A: 레일 1(높이 0, 16) → 벽 1 앞에서 끝. 레일 2(높이 5, 18)는 벽 1 위에서 시작해 넓은 틈(벽 2까지 8) 앞에서 끝.
        // 같은 태엽이라 둘이 함께 움직인다 — 정방향(카트 1이 벽 1 앞까지) → 역방향(카트 2를 벽 1 위로 불러옴) → 정방향.
        TrainEastCart("DYN_TrainEast_Cart1", area, axleA, "RailPath_TrainEast_1",
            new Vector3(81f, 0.35f, 14f), new Vector3(97f, 0.35f, 14f));
        TrainEastCart("DYN_TrainEast_Cart2", area, axleA, "RailPath_TrainEast_2",
            new Vector3(104f, 5.35f, 15f), new Vector3(112f, 5.35f, 16f), new Vector3(119f, 5.35f, 23f));

        // 태엽 B: 레일 3(높이 8, 약 35, 김)은 벽 2 위에서 출발. 레일 4(약 29, 짧음)는 골 받침에서 출발해 레일 3 끝 아래(높이차 3)에서 끝.
        // 정방향(휠 위로 = +, 두 카트가 모임): 카트 4가 먼저 와서 서고, 정사면체를 단 카트 3이 그 위에 도착 → 갈아탐
        // → 역방향(휠 아래로, 멀어짐): 카트 4가 골 받침으로 돌아간다. 레일 3이 레일 4보다 길어야 이 순서가 성립한다.
        TrainEastCart("DYN_TrainEast_Cart3", area, axleB, "RailPath_TrainEast_3",
            new Vector3(139.5f, 8.35f, 20f), new Vector3(139.5f, 8.35f, 36f), new Vector3(148f, 8.35f, 40f), new Vector3(156f, 8.35f, 34f));
        TrainEastCart("DYN_TrainEast_Cart4", area, axleB, "RailPath_TrainEast_4",
            new Vector3(173f, 4.35f, 9f), new Vector3(164f, 4.85f, 20f), new Vector3(154f, 5.35f, 31f));

        // 정육면체 고리 — 씬에 하나만 두는 전역 컴포넌트라 맵3 어디서든 정육면체가 닻이 된다.
        new GameObject("DreamThreadCubeAnchor_Map3").transform.SetParent(area, false);
        area.Find("DreamThreadCubeAnchor_Map3").gameObject.AddComponent<ThreadCubeAnchor>();

        // 정육면체 전용 이동판(정육면체 기본 크기 1×1 발판): 강둑 동쪽 끝(윗면 0) → 공중 도착점(윗면 5).
        // 2026-11-30 플레이테스트 2차: 벽 2를 x+10(서면 137)으로 밀고, 도착점은 레일 2 끝(119,23)과 벽 2 서면의 중간.
        // 2026-12-01: 정사면체가 벽 1 위 스위치를 밟고 있는 동안만 도착점 쪽으로 가고, 떼면 선다.
        // 20초(2026-12-20: 10→20) 동안 안 밟으면 속도 2로 출발점에 돌아간다. 탑승 조건 없음, 동승도 막지 않는다(사용자 결정).
        GameObject switchRoot = new GameObject("TRG_TrainEast_TetraOnWall1");
        switchRoot.transform.SetParent(area, false);
        switchRoot.transform.position = new Vector3(102.5f, 5.4f, 18.5f);
        BoxCollider switchTrigger = switchRoot.AddComponent<BoxCollider>();
        switchTrigger.size = new Vector3(2f, 0.8f, 2f);
        switchTrigger.isTrigger = true;
        // 윗면 5.16 — 벽 꾸미기의 WallCap(윗면 5.1) 위로 나오게.
        GameObject switchPlate = Box("VIS_TrainEast_TetraSwitchPlate", switchRoot.transform, new Vector3(102.5f, 5.08f, 18.5f),
            new Vector3(2f, 0.16f, 2f), Mat("Jump"), false, false, true);
        CoopSwitch tetraSwitch = switchRoot.AddComponent<CoopSwitch>();
        tetraSwitch.kind = PlayerShapeStats.ShapeKind.Tetrahedron;
        tetraSwitch.hold = true;
        tetraSwitch.indicator = switchPlate.GetComponentInChildren<Renderer>();
        tetraSwitch.readyMaterial = Mat("Checkpoint");

        Vector3 pickup = new Vector3(80.5f, -0.3f, 30f);
        GameObject shuttle = Box("PLATFORM_TrainEast_CubeShuttle", area, pickup, new Vector3(1f, 0.6f, 1f), Mat("Dynamic"));
        Rigidbody shuttleBody = shuttle.AddComponent<Rigidbody>();
        shuttleBody.isKinematic = true;
        shuttleBody.useGravity = false;
        CoopPlatform platform = shuttle.AddComponent<CoopPlatform>();
        platform.passengers = new[] { PlayerShapeStats.ShapeKind.Cube };
        platform.requires = new[] { tetraSwitch };
        platform.pickup = pickup;
        platform.destination = new Vector3(128f, 4.7f, 23.5f);
        platform.holdToMove = true;
        platform.speed = 3f;
        platform.idleReturnDelay = 20f;
        platform.returnSpeed = 2f;

        // 벽 1 위 체크포인트는 2026-11-30 플레이테스트 후 뺐다(재생성 시 옛 것은 RebuildTrainYardEastInOpenScene이 지운다).

        // 무지개 다리: 발판은 골 받침에만, 다리 10칸(2×2)은 동쪽 강둑 북쪽 끝(z 39)에서 Gear 받침까지.
        // 2026-12-01: 카트 4 정지 위치(173,9)와 겹쳐서 동쪽으로 3 옮김(골 받침 동쪽 끝 x 178 안).
        GameObject pad = Box("TRG_TrainEast_BridgePad", area, new Vector3(176f, 4.05f, 9f), new Vector3(2f, 0.1f, 2f),
            AssetDatabase.LoadAssetAtPath<Material>("Assets/RainbowBridgeSystem/Materials/RainbowBridge_Switch_Mat.mat"), true, true);
        Material segmentMaterial = AssetDatabase.LoadAssetAtPath<Material>("Assets/RainbowBridgeSystem/Materials/RainbowBridge_Segment_Mat.mat");
        GameObject[] segments = new GameObject[10];
        for (int i = 0; i < segments.Length; i++)
        {
            segments[i] = Box("GEO_TrainEast_BridgeSegment_" + (i + 1), area, new Vector3(72f, -0.1f, 40f + i * 2f),
                new Vector3(2f, 0.2f, 2f), segmentMaterial);
            segments[i].GetComponent<Collider>().enabled = false;
            segments[i].GetComponentInChildren<Renderer>().enabled = false;
        }
        RainbowBridgeSwitch bridge = pad.AddComponent<RainbowBridgeSwitch>();
        bridge.targetObjects = segments;
        bridge.activatorRequiresHold = true;

        BuildTrainEastShortcutPads(area);
    }

    // 지름길 발판(2026-12-20): 동쪽 강둑에서 서쪽으로 돌아갈 길이 없어서(되감는 태엽이 서쪽에만 있다) 동→서 발판을 두고,
    // 같은 방식의 서→동 발판도 둔다. 둘 다 동쪽 시작 체크포인트 구역(CP_TrainEast_Start)에 누가 처음 들어오면
    // 서서히 나타나고, 밟은 사람만 반대편 안전점으로 건너간다. 이동은 구간 복귀(SectionSafePoint)라 팀 체크포인트를
    // 바꾸지 않는다. 서→동 발판은 동쪽에 누가 먼저 도착해야 나타나므로 첫 카트 퍼즐을 아무도 풀지 않은 채로는 쓸 수 없다.
    internal static void BuildTrainEastShortcutPads(Transform area)
    {
        // 안전점은 바닥 높이(0). 동→서는 서쪽 태엽(31,0,10) 동쪽 약 5 — 레일 침대(x 35 이상)와 짐 블록(z 20)을 피한다.
        // 서→동은 동쪽 강둑 중간(z 22) — 태엽 B(77,0,19)의 휠 범위·시작 체크포인트(z 14~18)·CP_TrainYard(z 28~)와 겹치지 않는다.
        SectionSafePoint west = TrainEastSafePoint("SAFE_TrainEast_ReturnWest", area, new Vector3(30f, 0f, 14.5f), "CH3_TrainEastReturn");
        SectionSafePoint east = TrainEastSafePoint("SAFE_TrainEast_ShortcutEast", area, new Vector3(71.5f, 0f, 22f), "CH3_TrainEastShortcut");
        TrainEastShortcutPad("TRG_TrainEast_ReturnPad", area, new Vector3(68.5f, 0f, 16f), Vector3.left, west);
        TrainEastShortcutPad("TRG_TrainEast_ShortcutPad", area, new Vector3(36f, 0f, 22f), Vector3.right, east);
    }

    private static SectionSafePoint TrainEastSafePoint(string name, Transform area, Vector3 position, string sectionId)
    {
        GameObject safe = new GameObject(name);
        safe.transform.SetParent(area, false);
        safe.transform.position = position;
        SectionSafePoint point = safe.AddComponent<SectionSafePoint>();
        point.sectionId = sectionId;
        return point;
    }

    // 겉모습: 장난감 태엽 메달 — 슬레이트 받침 + 금빛 톱니 + 상아색 중심판 + 가는 방향을 가리키는 산호색 화살표(>) + 떠서 도는 금별.
    // 맵3 아트 키트의 기존 메시·머티리얼(Art/Meshes, Art/Materials/TWArt_*)을 그대로 읽는다(아트 패스를 다시 돌리지 않는다).
    // 충돌체는 없다 — 밟힘은 루트의 트리거가 본다. 켜지기 전에는 visual 노드를 통째로 꺼 둔다.
    private static void TrainEastShortcutPad(string name, Transform area, Vector3 floorPoint, Vector3 direction, SectionSafePoint destination)
    {
        GameObject padRoot = new GameObject(name);
        padRoot.transform.SetParent(area, false);
        padRoot.transform.position = floorPoint + Vector3.up * 0.6f;
        BoxCollider padTrigger = padRoot.AddComponent<BoxCollider>();
        padTrigger.size = new Vector3(2.4f, 1.2f, 2.4f);
        padTrigger.isTrigger = true;

        Transform visual = Node("VIS_" + name, padRoot.transform);
        Quaternion facing = Quaternion.LookRotation(direction, Vector3.up);
        ArtPart("Base", visual, floorPoint + new Vector3(0f, 0.07f, 0f), new Vector3(2.5f, 0.14f, 2.5f), "Slate", "FacetedCylinder");
        ArtPart("Cog", visual, floorPoint + new Vector3(0f, 0.18f, 0f), new Vector3(2.15f, 0.1f, 2.15f), "Gold", "TwelveToothGear");
        ArtPart("Center", visual, floorPoint + new Vector3(0f, 0.27f, 0f), new Vector3(1.3f, 0.12f, 1.3f), "Ivory", "FacetedCylinder");
        // 화살표 ">" — 앞(direction)을 가리키는 두 팔. 팔 하나는 길이 0.7, 끝점에서 뒤쪽 대각선으로 뻗는다.
        Vector3 tip = new Vector3(0f, 0f, 0.45f);
        ArtPart("ArrowL", visual, floorPoint + facing * (tip + new Vector3(-0.175f, 0.38f, -0.175f)), new Vector3(0.7f, 0.07f, 0.2f),
            "Coral", "BeveledBlock", facing * Quaternion.Euler(0f, 135f, 0f));
        ArtPart("ArrowR", visual, floorPoint + facing * (tip + new Vector3(0.175f, 0.38f, -0.175f)), new Vector3(0.7f, 0.07f, 0.2f),
            "Coral", "BeveledBlock", facing * Quaternion.Euler(0f, 45f, 0f));
        Transform star = ArtPart("Star", visual, floorPoint + new Vector3(0f, 1.35f, 0f), new Vector3(0.6f, 0.6f, 0.12f), "Gold", "FivePointStar");

        ToyWorldShortcutPad pad = padRoot.AddComponent<ToyWorldShortcutPad>();
        pad.destination = destination;
        pad.arrivalCenter = new Vector3(73f, 2f, 16f); // CP_TrainEast_Start 구역과 같은 자리·크기
        pad.arrivalHalfSize = new Vector3(2f, 2f, 2f);
        pad.visual = visual.gameObject;
        pad.spinner = star;
    }

    private static Transform ArtPart(string name, Transform parent, Vector3 position, Vector3 size, string material, string mesh, Quaternion? rotation = null)
    {
        const string artFolder = "Assets/Scenes/Map3_ToyWorld/Art";
        Mesh sharedMesh = AssetDatabase.LoadAssetAtPath<Mesh>(artFolder + "/Meshes/" + mesh + ".asset");
        Material sharedMaterial = AssetDatabase.LoadAssetAtPath<Material>(artFolder + "/Materials/TWArt_" + material + ".mat");
        if (sharedMesh == null || sharedMaterial == null) throw new InvalidOperationException("Missing Map3 art asset: " + mesh + " / " + material);
        GameObject part = new GameObject(name);
        part.transform.SetParent(parent, false);
        part.transform.position = position;
        part.transform.rotation = rotation ?? Quaternion.identity;
        part.transform.localScale = size;
        part.AddComponent<MeshFilter>().sharedMesh = sharedMesh;
        MeshRenderer renderer = part.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = sharedMaterial;
        renderer.receiveShadows = true;
        return part.transform;
    }

    private static WindupAxle TrainEastAxle(string name, Transform parent, Vector3 position)
    {
        GameObject axleObject = WindupAxleMenuItem.CreateWindupAxleAt(position);
        axleObject.name = name;
        axleObject.transform.SetParent(parent, true);
        WindupAxle axle = axleObject.GetComponent<WindupAxle>();
        axle.crank.GetComponent<BoxCollider>().isTrigger = true;
        ToyWorldTrainAxleInput input = axle.crank.gameObject.AddComponent<ToyWorldTrainAxleInput>();
        input.axle = axle;
        input.deltaPerHit = 1f;
        return axle;
    }

    private static void TrainEastCart(string name, Transform parent, WindupAxle axle, string pathName, params Vector3[] points)
    {
        RailPath path = CreateTrainRailPath(parent, points, Array.Empty<Vector3>(), pathName);
        CreateTrainRailBed(parent, path, 8, 3.6f);

        GameObject cartObject = RailCartMenuItem.CreateRailCartAt(points[0]);
        cartObject.name = name;
        cartObject.transform.SetParent(parent, true);
        cartObject.transform.rotation = Quaternion.LookRotation(path.Tangent(0, 0f), Vector3.up);
        RailCart cart = cartObject.GetComponent<RailCart>();
        if (cart.path != null) UnityEngine.Object.DestroyImmediate(cart.path.gameObject);
        cart.path = path;
        cart.axle = axle;
        cart.maxSpeed = 5.5f;
        cart.releaseDelay = 3f;
        cart.GetComponent<Rigidbody>().interpolation = RigidbodyInterpolation.Interpolate;
        CreateTrainCartAnchor(cartObject.transform);
    }

    private static BranchRefs BuildDollHouse(Transform areas, Transform shared, Transform safety)
    {
        Transform area = Node("Branch_DollHouse", areas);
        Box("GEO_DollHouseBase", area, new Vector3(34f, -0.5f, -34f), new Vector3(24f, 1f, 24f), Mat("Ground"));
        Box("GEO_DollHouseBackWall", area, new Vector3(34f, 10f, -46f), new Vector3(24f, 20f, 1f), Mat("Wall"));
        Box("GEO_DollHouseLeftWall", area, new Vector3(22f, 10f, -37f), new Vector3(1f, 20f, 18f), Mat("Wall"));
        Box("GEO_DollEntryLintel", area, new Vector3(22f, 12f, -25f), new Vector3(1f, 16f, 6f), Mat("Wall"));
        Box("GEO_DollHouseRightWall", area, new Vector3(46f, 10f, -34f), new Vector3(1f, 20f, 24f), Mat("Wall"));
        Box("GEO_DollLevel1", area, new Vector3(34f, 5.5f, -41f), new Vector3(22f, 1f, 5f), Mat("Accent"));
        Box("GEO_DollLevel2", area, new Vector3(34f, 11.5f, -27f), new Vector3(22f, 1f, 5f), Mat("Accent"));
        Box("GEO_DollAttic", area, new Vector3(34f, 17.5f, -41f), new Vector3(22f, 1f, 5f), Mat("Accent"));

        // 2026-11-30: 위쪽 끝이 1층 발판(GEO_DollLevel1, 앞면 z=-38.5)에 걸려 판이 못 기울던 것을 앞으로 0.3 옮김(기울 때 모서리가 최대 0.14 파고듦).
        RotatingBoard("DYN_DollBed_Ramp", area, new Vector3(34f, 0.3f, -24.7f), new Vector3(34f, 6.1f, -37.95f), 4f);
        RotatingBoard("DYN_DollLivingBoard_Ramp", area, new Vector3(25.5f, 6.3f, -38.75f), new Vector3(35f, 12.1f, -29.75f), 4f,
            returnToStartWhenUnoccupied: true);
        RotatingBoard("DYN_DollAtticBoard_Ramp", area, new Vector3(42.5f, 12.3f, -29.25f), new Vector3(33f, 18.1f, -38.25f), 4f,
            returnToStartWhenUnoccupied: true);
        Seesaw("DYN_DollShelf_Seesaw", area, new Vector3(39f, 18.8f, -41f), Quaternion.identity, false);

        ThreadAnchorObject("WIRE_DollMobile_Low", area, new Vector3(34f, 10f, -34f), 8f);
        ThreadAnchorObject("WIRE_DollMobile_High", area, new Vector3(34f, 17f, -34f), 8f);
        AccelJumpBypass(area, new Vector3(27f, 0.35f, -34f), Vector3.up, 8f);
        AccelJumpBypass(area, new Vector3(25f, 6.2f, -40f), Vector3.up, 16f);
        AccelJumpBypass(area, new Vector3(42f, 12.2f, -27f), Vector3.up, 16f);

        Checkpoint("CP_DollHouse_Level1", safety, new Vector3(34f, 8f, -41f));
        Checkpoint("CP_DollHouse_Level2", safety, new Vector3(34f, 14f, -28f));
        Checkpoint("CP_DollHouse_Attic", safety, new Vector3(34f, 20f, -41f));

        ToyWorldRepairItem item = RepairItem("GOAL_MelodyCylinder", area, ToyWorldRepairItemType.MelodyCylinder,
            new Vector3(34f, 19.2f, -41f), Mat("Cylinder"));
        return new BranchRefs { item = item };
    }


    private static void BuildFinalRoom(Transform areas, Transform shared, Transform safety,
        ToyWorldLevelDirector director, out MusicBoxRepairController musicBox,
        out doorPhysics finalGate, out doorPhysics installationGate)
    {
        Transform area = Node("Final_BrokenMusicBox", areas);
        Box("GEO_FinalFloor", area, new Vector3(0f, -0.5f, 40f), new Vector3(30f, 1f, 28f), Mat("MusicBoxDark"));
        Box("GEO_FinalLeftWall", area, new Vector3(-15f, 5f, 40f), new Vector3(1f, 10f, 28f), Mat("Wall"));
        Box("GEO_FinalRightWall", area, new Vector3(15f, 5f, 40f), new Vector3(1f, 10f, 28f), Mat("Wall"));
        finalGate = ExistingDoor("DOOR_FinalGate_Requires3Parts", area, new Vector3(0f, 2.5f, 27.5f),
            new Vector3(7f, 5f, 1f), 6f);
        Box("GEO_FinalGateBarrierLeft", area, new Vector3(-9.25f, 4f, 27.5f), new Vector3(11.5f, 8f, 1.5f), Mat("Wall"));
        Box("GEO_FinalGateBarrierRight", area, new Vector3(9.25f, 4f, 27.5f), new Vector3(11.5f, 8f, 1.5f), Mat("Wall"));

        musicBox = area.gameObject.AddComponent<MusicBoxRepairController>();
        musicBox.director = director;
        ToyWorldInstallSocket[] sockets = new ToyWorldInstallSocket[3];
        for (int i = 0; i < sockets.Length; i++)
            sockets[i] = InstallSocket("TRG_Install_" + ((ToyWorldRepairItemType)i), area,
                (ToyWorldRepairItemType)i, new Vector3(-4f + i * 4f, 0.3f, 33f), director);
        musicBox.installSockets = sockets;
        installationGate = ExistingDoor("DOOR_InstallationGate", area, new Vector3(0f, 2f, 36f),
            new Vector3(6f, 4f, 0.6f), 5f);
        Box("GEO_InstallPartitionLeft", area, new Vector3(-9f, 2f, 36f), new Vector3(12f, 4f, 0.6f), Mat("Wall"));
        Box("GEO_InstallPartitionRight", area, new Vector3(9f, 2f, 36f), new Vector3(12f, 4f, 0.6f), Mat("Wall"));

        musicBox.activationLever = ExistingLever("MusicBox_ExistingLever", area, new Vector3(-4f, 0.8f, 40f));
        musicBox.activationDoor = ExistingDoor("DOOR_MusicBoxExit", area, new Vector3(0f, 10f, 53f),
            new Vector3(6f, 4f, 0.6f), 5f);
        musicBox.activationAngle = 20f;

        LiftPad finalPad;
        LiftSet("ExistingLift_Final", area, new Vector3(0f, 0.25f, 46.5f),
            new Vector3(-7f, 0.15f, 44f), 7.5f, out finalPad);
        finalPad.lightWeightGate = 2f;
        Box("GEO_FinalExitPlatform", area, new Vector3(0f, 7.5f, 52f), new Vector3(10f, 1f, 7f), Mat("Accent"));
        GameObject exit = Box("GOAL_FinalExitTrigger", area, new Vector3(0f, 9.5f, 54.5f),
            new Vector3(4f, 3f, 1.5f), Mat("Goal"), true, true);
        exit.AddComponent<ToyWorldExitTrigger>().director = director;
        AccelJumpBypass(area, new Vector3(7f, 0.2f, 44f), Vector3.up, 10f);
        RotatingBoard("DYN_Final_FreeBoard_Bypass", area, new Vector3(-11f, 0.3f, 39f),
            new Vector3(-4f, 8f, 50f), 3f);
        ThreadAnchorObject("WIRE_FinalExitAnchor", area, new Vector3(-2f, 12f, 49f), 10f);
        for (int i = 0; i < 4; i++)
            SnapBlockObject("DYN_Final_BypassBlock_" + (i + 1), shared,
                new Vector3(8f + (i % 2) * 1.6f, 0.55f, 38f + (i / 2) * 1.6f), new Vector3(1.4f, 1.1f, 1.4f));
        Checkpoint("CP_FinalRoom", safety, new Vector3(0f, 2f, 30f));
    }

    private static void BuildWorldSafety(Transform safety)
    {
        Vector3[] centers =
        {
            new Vector3(0f, -6f, -42f), new Vector3(0f, -6f, 0f), new Vector3(-40f, -6f, 18f),
            new Vector3(52.5f, -6f, 20f), new Vector3(34f, -6f, -34f), new Vector3(0f, -6f, 40f)
        };
        Vector3[] sizes =
        {
            new Vector3(34f, 2f, 28f), new Vector3(36f, 2f, 36f), new Vector3(36f, 2f, 34f),
            new Vector3(58f, 2f, 42f), new Vector3(30f, 2f, 30f), new Vector3(36f, 2f, 34f)
        };
        for (int i = 0; i < centers.Length; i++)
        {
            CreateObjectResetVolume(safety, i, centers[i], sizes[i]);
        }

        GameObject playerBounds = Box("RESET_PlayerOutOfBounds", safety, new Vector3(0f, -8.5f, 0f),
            new Vector3(170f, 3f, 170f), Mat("Danger"), true, true);
        playerBounds.AddComponent<OutOfBoundsVolume>();
        playerBounds.GetComponentInChildren<Renderer>().enabled = false;
    }

    private static void CreateObjectResetVolume(Transform safety, int index, Vector3 center, Vector3 size)
    {
        GameObject reset = Box("RESET_ObjectVolume_" + index, safety, center, size, Mat("Danger"), true, true);
        reset.AddComponent<ToyWorldObjectResetVolume>();
        reset.GetComponentInChildren<Renderer>().enabled = false;
    }

    private static void BuildRouteMarkers(Transform parent)
    {
        string[] names =
        {
            "ROUTE_ToyBox_Normal_ExistingLiftPad", "ROUTE_ToyBox_Bypass_SnapBlockStairs",
            "ROUTE_BlockFort_Normal_SnapBlockStairs", "ROUTE_BlockFort_Bypass_SeesawOrSlipRamp",
            "ROUTE_Train_Normal_WindupRailCart", "ROUTE_Train_Coop_MovingAnchorAndCargo",
            "ROUTE_Doll_Normal_RotatingFurniture", "ROUTE_Doll_Bypass_WireOrJump",
            "ROUTE_Final_Normal_ExistingLeverAndLift", "ROUTE_Final_Bypass_BlocksOrBoardOrJump"
        };
        for (int i = 0; i < names.Length; i++) Node(names[i], parent);
    }

    private static LiftPlatform LiftSet(string name, Transform parent, Vector3 platformPosition,
        Vector3 padPosition, float height, out LiftPad pad)
    {
        LiftPlatform lift = MovingBox<LiftPlatform>("PLATFORM_" + name, parent, platformPosition,
            new Vector3(5f, 0.5f, 4f), Mat("Dynamic"), true);
        // AddComponent invokes Reset in the editor: reapply dimensions afterwards.
        foreach (BoxCollider col in lift.GetComponents<BoxCollider>())
            if (!col.isTrigger) col.size = new Vector3(5f, 0.5f, 4f);
        BoxCollider sensor = lift.riderSensor as BoxCollider;
        if (sensor == null) sensor = lift.gameObject.AddComponent<BoxCollider>();
        sensor.isTrigger = true;
        sensor.size = new Vector3(5f, 1f, 4f);
        sensor.center = new Vector3(0f, 0.75f, 0f);
        lift.riderSensor = sensor;
        lift.riseHeight = height;
        lift.moveSpeed = 1.4f;
        lift.GetComponent<Rigidbody>().interpolation = RigidbodyInterpolation.Interpolate;
        GameObject padObject = Box("TRG_" + name + "_Pad", parent, padPosition,
            new Vector3(3f, 0.3f, 3f), Mat("Gold"), true, true);
        pad = padObject.AddComponent<LiftPad>();
        pad.targetLift = lift;
        return lift;
    }

    private static doorPhysics ExistingDoor(string name, Transform parent, Vector3 position,
        Vector3 size, float openHeight)
    {
        doorPhysics door = MovingBox<doorPhysics>(name, parent, position, size, Mat("Locked"), true);
        door.doorTargetYOffset = openHeight;
        door.doorSpeed = 3f;
        BoxCollider antiCrush = door.gameObject.AddComponent<BoxCollider>();
        antiCrush.size = size + new Vector3(0.1f, 0.1f, 0.15f);
        antiCrush.isTrigger = true;
        return door;
    }

    private static LeverHead ExistingLever(string name, Transform parent, Vector3 position)
    {
        Transform pivot = Node(name, parent);
        pivot.position = position;
        pivot.localRotation = Quaternion.Euler(0f, -45f, 0f);
        GameObject handle = Box("GEO_" + name + "_Handle", pivot, position,
            new Vector3(3f, 0.45f, 0.5f), Mat("Gold"));
        handle.transform.localPosition = new Vector3(-1.2f, 0f, 0f);
        handle.transform.localRotation = Quaternion.identity;
        LeverHead lever = handle.AddComponent<LeverHead>();
        lever.leverPivot = pivot;
        lever.returnDelay = 1f;
        lever.returnSpeed = 0.1f;
        lever.maxAngle = 45f;
        Box("GEO_" + name + "_Base", parent, position + Vector3.down * 0.5f,
            new Vector3(0.65f, 0.6f, 0.65f), Mat("Accent"));
        return lever;
    }

    private static Portal PortalObject(string name, Transform parent, Vector3 position, Portal.PortalAction action)
    {
        Material color = action == Portal.PortalAction.Disable ? Mat("Danger") : Mat("Checkpoint");
        GameObject root = Box(name, parent, position, new Vector3(5f, 4f, 0.6f), color, true, true);
        root.GetComponentInChildren<Renderer>().enabled = false;
        Box("VIS_PortalLeft", root.transform, position + new Vector3(-2.2f, 0f, 0f),
            new Vector3(0.4f, 4f, 0.5f), color, false);
        Box("VIS_PortalRight", root.transform, position + new Vector3(2.2f, 0f, 0f),
            new Vector3(0.4f, 4f, 0.5f), color, false);
        Box("VIS_PortalTop", root.transform, position + new Vector3(0f, 2f, 0f),
            new Vector3(4.8f, 0.4f, 0.5f), color, false);
        Portal portal = root.AddComponent<Portal>();
        portal.action = action;
        portal.logBlocking = false;
        return portal;
    }

    private static ToyWorldRepairItem RepairItem(string name, Transform parent, ToyWorldRepairItemType type, Vector3 position, Material material)
    {
        GameObject root = new GameObject(name);
        root.transform.SetParent(parent, false);
        root.transform.position = position;
        SphereCollider trigger = root.AddComponent<SphereCollider>();
        trigger.radius = 1.2f;
        trigger.isTrigger = true;
        GameObject visualRoot = new GameObject("VisualMesh");
        visualRoot.transform.SetParent(root.transform, false);
        if (type == ToyWorldRepairItemType.PowerGear)
        {
            CylinderVisual("GearCore", visualRoot.transform, position, new Vector3(1.5f, 0.35f, 1.5f), material, true);
            for (int i = 0; i < 6; i++)
            {
                GameObject spoke = Box("GearTooth_" + i, visualRoot.transform, position, new Vector3(0.35f, 0.45f, 2.1f), material, false, false, true);
                spoke.transform.localRotation = Quaternion.Euler(0f, i * 60f, 0f);
            }
        }
        else if (type == ToyWorldRepairItemType.MelodyCylinder)
        {
            GameObject cylinder = CylinderVisual("MelodyCylinder", visualRoot.transform, position, new Vector3(1.3f, 1.8f, 1.3f), material, true);
            cylinder.transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
        }
        else
        {
            for (int i = 0; i < 4; i++)
            {
                GameObject coil = CylinderVisual("SpringSegment_" + i, visualRoot.transform, position, new Vector3(1.4f, 0.12f, 1.4f), material, true);
                coil.transform.localPosition = new Vector3(0f, -0.55f + i * 0.38f, 0f);
            }
        }
        ToyWorldRepairItem item = root.AddComponent<ToyWorldRepairItem>();
        item.itemType = type;
        item.visualRoot = visualRoot;
        return item;
    }

    private static ToyWorldInstallSocket InstallSocket(string name, Transform parent, ToyWorldRepairItemType type, Vector3 position, ToyWorldLevelDirector director)
    {
        GameObject root = Box(name, parent, position, new Vector3(2.2f, 0.6f, 2.2f), Mat("Inactive"), true, true);
        ToyWorldInstallSocket socket = root.AddComponent<ToyWorldInstallSocket>();
        socket.itemType = type;
        socket.director = director;
        socket.socketRenderer = root.GetComponentInChildren<Renderer>();
        return socket;
    }

    private static GameObject SnapBlockObject(string name, Transform parent, Vector3 position, Vector3 size)
    {
        GameObject root = Box(name, parent, position, size, Mat("Dynamic"));
        Rigidbody body = root.AddComponent<Rigidbody>();
        body.mass = 0.9f;
        body.interpolation = RigidbodyInterpolation.Interpolate;
        root.AddComponent<SnapBlock>();
        root.AddComponent<PuzzleResettable>().autoResetBelowY = -7f;
        return root;
    }

    private static RotatingPlate Seesaw(string name, Transform parent, Vector3 position, Quaternion rotation, bool launchPad)
    {
        GameObject root = Box(name, parent, position, new Vector3(8f, 0.4f, 3f), Mat("Dynamic"));
        root.transform.rotation = rotation;
        Rigidbody body = root.AddComponent<Rigidbody>();
        body.mass = 0.5f;
        RotatingPlate plate = root.AddComponent<RotatingPlate>();
        plate.rotationAxis = Vector3.forward;
        plate.useLimits = true;
        plate.minAngle = -30f;
        plate.maxAngle = 30f;
        // 하중에 즉시 반응하고 반대편 탑승자를 발사하는 우회 풀이도 가능하도록 저항은 낮추고 상한은 높인다.
        plate.angularResistance = 0.05f;
        plate.maxAngularSpeedDeg = 720f;
        plate.plateUseGravity = true;
        root.AddComponent<SeesawWeightTilt>();
        root.AddComponent<PuzzleResettable>().autoResetBelowY = -7f;

        if (launchPad)
        {
            // JumpPad receives collision callbacks on its own static collider. A child of the
            // seesaw Rigidbody would route those callbacks to the seesaw root instead.
            Vector3 padPosition = position - root.transform.right * 3.5f + root.transform.forward * 2.4f;
            padPosition.y = position.y - 0.5f;
            GameObject pad = Box("GEO_SeesawSideJump_Bypass", parent, padPosition,
                new Vector3(1.8f, 0.4f, 2.4f), Mat("Jump"));
            JumpPad jump = pad.AddComponent<JumpPad>();
            jump.jumpHeight = 6f;
        }
        return plate;
    }

    private static RotatingPlate RotatingBoard(string name, Transform parent, Vector3 start, Vector3 end, float width,
        bool returnToStartWhenUnoccupied = false)
    {
        Vector3 delta = end - start;
        GameObject root = Box(name, parent, (start + end) * 0.5f, new Vector3(width, 0.4f, delta.magnitude), Mat("Dynamic"));
        root.transform.rotation = Quaternion.LookRotation(delta.normalized, Vector3.up);
        Rigidbody body = root.AddComponent<Rigidbody>();
        body.mass = 0.5f;
        RotatingPlate board = root.AddComponent<RotatingPlate>();
        board.rotationAxis = Vector3.right;
        board.useLimits = true;
        board.minAngle = -55f;
        board.maxAngle = 55f;
        board.angularResistance = 0.05f;
        board.maxAngularSpeedDeg = 720f;
        board.plateUseGravity = false;
        board.returnToStartWhenUnoccupied = returnToStartWhenUnoccupied;
        root.AddComponent<PuzzleResettable>().autoResetBelowY = -7f;
        root.AddComponent<StickerSurface>();
        ThreadAnchorObject("WIRE_" + name, root.transform, end + Vector3.up * 0.5f, 6f, true);
        return board;
    }

    private static void AccelJumpBypass(Transform parent, Vector3 position, Vector3 direction, float jumpHeight)
    {
        Quaternion rotation = direction == Vector3.up ? Quaternion.identity : Quaternion.LookRotation(direction, Vector3.up);
        if (direction != Vector3.up)
        {
            GameObject accelObject = Box("TRG_AccelBypass", parent, position, new Vector3(3f, 0.6f, 3f), Mat("Accel"), true, true);
            accelObject.transform.rotation = rotation;
            AccelPad accel = accelObject.AddComponent<AccelPad>();
            accel.boostSpeed = 12f;
            accel.holdDuration = 0.8f;
        }
        GameObject jumpObject = Box("GEO_JumpBypass", parent, position + (direction == Vector3.up ? Vector3.zero : direction * 2.5f),
            new Vector3(3f, 0.35f, 3f), Mat("Jump"));
        JumpPad jump = jumpObject.AddComponent<JumpPad>();
        jump.jumpHeight = jumpHeight;
    }

    private static ThreadAnchor ThreadAnchorObject(string name, Transform parent, Vector3 worldPosition, float range, bool keepWorld = false)
    {
        GameObject anchor = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        anchor.name = name;
        UnityEngine.Object.DestroyImmediate(anchor.GetComponent<Collider>());
        anchor.GetComponent<Renderer>().sharedMaterial = Mat("Wire");
        anchor.transform.localScale = Vector3.one * 0.45f;
        anchor.transform.SetParent(parent, keepWorld);
        anchor.transform.position = worldPosition;
        ThreadAnchor component = anchor.AddComponent<ThreadAnchor>();
        component.connectRange = range;
        return component;
    }

    private static RespawnZone Checkpoint(string name, Transform parent, Vector3 position)
    {
        GameObject root = new GameObject(name);
        root.transform.SetParent(parent, false);
        root.transform.position = position;
        BoxCollider trigger = root.AddComponent<BoxCollider>();
        trigger.size = new Vector3(4f, 4f, 4f);
        trigger.isTrigger = true;
        RespawnZone zone = root.AddComponent<RespawnZone>();
        CylinderVisual("VIS_CheckpointPole", root.transform, position + new Vector3(-1.3f, -0.7f, 0f), new Vector3(0.15f, 1.3f, 0.15f), Mat("Checkpoint"), true);
        GameObject flag = Box("VIS_CheckpointFlag", root.transform, position + new Vector3(-0.65f, 0.4f, 0f), new Vector3(1.3f, 0.7f, 0.1f), Mat("Checkpoint"), false, false, true);
        zone.flagRenderer = flag.GetComponentInChildren<Renderer>();
        zone.raiseFromLocalY = -2f;
        return zone;
    }

    private static GameObject Ramp(string name, Transform parent, Vector3 start, Vector3 end, float width, Material material)
    {
        Vector3 delta = end - start;
        GameObject root = Box(name, parent, (start + end) * 0.5f, new Vector3(width, 0.35f, delta.magnitude), material);
        root.transform.rotation = Quaternion.LookRotation(delta.normalized, Vector3.up);
        return root;
    }

    private static void Walkway(string name, Transform parent, Vector3 start, Vector3 end, float width)
    {
        Vector3 delta = end - start;
        Vector3 center = (start + end) * 0.5f + Vector3.down * 0.3f;
        Quaternion rotation = Quaternion.LookRotation(delta.normalized, Vector3.up);
        GameObject floor = Box(name, parent, center, new Vector3(width, 0.6f, delta.magnitude), Mat("Ground"));
        floor.transform.rotation = rotation;

        Vector3 side = Vector3.Cross(Vector3.up, delta.normalized) * (width * 0.5f);
        GameObject railA = Box(name + "_VisibleRailA", parent, center + side + Vector3.up * 0.65f,
            new Vector3(0.25f, 0.7f, delta.magnitude), Mat("Accent"));
        GameObject railB = Box(name + "_VisibleRailB", parent, center - side + Vector3.up * 0.65f,
            new Vector3(0.25f, 0.7f, delta.magnitude), Mat("Accent"));
        railA.transform.rotation = rotation;
        railB.transform.rotation = rotation;
    }

    private static T MovingBox<T>(string name, Transform parent, Vector3 position, Vector3 size, Material material, bool kinematic)
        where T : Component
    {
        GameObject root = Box(name, parent, position, size, material);
        Rigidbody body = root.AddComponent<Rigidbody>();
        body.isKinematic = kinematic;
        body.useGravity = !kinematic;
        return root.AddComponent<T>();
    }

    private static GameObject Box(string name, Transform parent, Vector3 position, Vector3 size, Material material,
        bool collider = true, bool trigger = false, bool worldPositionForChild = false)
    {
        GameObject root = new GameObject(name);
        root.transform.SetParent(parent, worldPositionForChild);
        root.transform.position = position;
        if (collider)
        {
            BoxCollider box = root.AddComponent<BoxCollider>();
            box.size = size;
            box.isTrigger = trigger;
        }

        GameObject visual = GameObject.CreatePrimitive(PrimitiveType.Cube);
        visual.name = "VisualMesh";
        UnityEngine.Object.DestroyImmediate(visual.GetComponent<Collider>());
        visual.GetComponent<Renderer>().sharedMaterial = material;
        visual.transform.SetParent(root.transform, false);
        visual.transform.localPosition = Vector3.zero;
        visual.transform.localRotation = Quaternion.identity;
        visual.transform.localScale = size;
        return root;
    }

    private static GameObject CylinderVisual(string name, Transform parent, Vector3 position, Vector3 scale, Material material, bool worldPosition)
    {
        GameObject visual = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        visual.name = name;
        UnityEngine.Object.DestroyImmediate(visual.GetComponent<Collider>());
        visual.GetComponent<Renderer>().sharedMaterial = material;
        visual.transform.SetParent(parent, worldPosition);
        visual.transform.position = position;
        visual.transform.localScale = scale;
        return visual;
    }

    private static Transform Node(string name, Transform parent)
    {
        GameObject node = new GameObject(name);
        node.transform.SetParent(parent, false);
        return node.transform;
    }

    private static Material Mat(string key) => Materials[key];

    private static Material MaterialForColor(string name, Color color)
    {
        Material material;
        if (Materials.TryGetValue(name, out material)) return material;
        material = LoadOrCreateMaterial(name, color);
        Materials[name] = material;
        return material;
    }

    private static void LoadMaterials()
    {
        Materials.Clear();
        AddMaterial("Ground", new Color(0.42f, 0.44f, 0.48f));
        AddMaterial("Wall", new Color(0.3f, 0.32f, 0.37f));
        AddMaterial("Accent", new Color(0.65f, 0.67f, 0.72f));
        AddMaterial("Dynamic", new Color(0.1f, 0.85f, 0.78f));
        AddMaterial("Torque", new Color(1f, 0.42f, 0.06f));
        AddMaterial("Disable", new Color(0.15f, 0.55f, 1f));
        AddMaterial("Gold", new Color(1f, 0.78f, 0.08f));
        AddMaterial("Slip", new Color(0.1f, 0.48f, 1f));
        AddMaterial("Jump", new Color(0.8f, 0.35f, 1f));
        AddMaterial("Accel", new Color(0.1f, 0.9f, 1f));
        AddMaterial("Danger", new Color(0.8f, 0.08f, 0.08f));
        AddMaterial("Spring", new Color(1f, 0.35f, 0.05f));
        AddMaterial("Gear", new Color(0.08f, 0.9f, 0.82f));
        AddMaterial("Cylinder", new Color(0.95f, 0.15f, 0.78f));
        AddMaterial("Goal", new Color(0.18f, 1f, 0.35f));
        AddMaterial("Inactive", new Color(0.12f, 0.12f, 0.16f));
        AddMaterial("Locked", new Color(0.35f, 0.06f, 0.06f));
        AddMaterial("MusicBoxDark", new Color(0.08f, 0.09f, 0.18f));
        AddMaterial("Rail", new Color(0.22f, 0.24f, 0.27f));
        AddMaterial("Wire", new Color(0.75f, 0.92f, 1f));
        AddMaterial("Checkpoint", new Color(0.2f, 0.95f, 0.5f));
    }

    private static void AddMaterial(string name, Color color)
    {
        Materials[name] = LoadOrCreateMaterial(name, color);
    }

    private static Material LoadOrCreateMaterial(string name, Color color)
    {
        string path = MaterialFolder + "/TW_" + name + ".mat";
        Material material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (material == null)
        {
            Shader shader = Shader.Find("Standard") ?? Shader.Find("Diffuse") ?? Shader.Find("Hidden/InternalErrorShader");
            material = new Material(shader) { name = "TW_" + name };
            AssetDatabase.CreateAsset(material, path);
        }
        material.color = color;
        EditorUtility.SetDirty(material);
        return material;
    }

    private static void EnsureFolders()
    {
        EnsureFolder("Assets/Scenes", "Map3_ToyWorld");
        EnsureFolder("Assets/Scenes/Map3_ToyWorld", "Materials");
        EnsureFolder("Assets/Scenes/Map3_ToyWorld", "Validation");
    }

    private static void EnsureFolder(string parent, string child)
    {
        string full = parent + "/" + child;
        if (!AssetDatabase.IsValidFolder(full)) AssetDatabase.CreateFolder(parent, child);
    }
}
