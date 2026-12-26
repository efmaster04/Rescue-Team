using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

// Yangın apartmanı sahnesini sıfırdan kurar: 11 modül, markers.json collider'ları, kapılar, işaretler, ışık, oyuncu ve kamera.
// Yerleşimin tek kaynağı markers.json'dur (Blender koordinatı); dönüşüm Bolum1Coordinates.ToUnity: (x, y, z) -> (-x, z, -y).
// Oyuncu, ofis ve Sel Vadisi kurulumlarında olduğu gibi Bölüm 1 sahnesindeki oyuncudan alınır (oyuncunun prefab'ı yok).
// Sahne Build Settings'e eklenmez.
// Batchmode: bash unity-kos.sh <proje> YanginSceneBuilder.BuildBatch <log>
public static class YanginSceneBuilder
{
    public const string ScenePath = "Assets/Scenes/Yangin_Apartman.unity";
    public const string ModelFolder = YanginImportSettings.Folder;
    public const string MarkersPath = ModelFolder + "markers.json";
    public const string MetaPath = ModelFolder + "yangin_apartman_meta.json";
    public const string SkyMaterialPath = ModelFolder + "M_YanginSky.mat";
    public const string Prefix = "SM_YanginApartman_";

    // Sahne kökleri
    public const string LevelName = "YanginApartman";
    public const string ModulesName = "Modules", CollidersName = "Colliders", DoorsName = "Doors", LightsName = "InteriorLights";
    public const string FireNodesName = "FireNodes", ResidentsName = "Residents", MarkersName = "Markers";
    public const string PropsName = "Props", ExtinguisherPrefix = "Extinguisher_F", ExtinguisherModel = "Assets/Models/Props/FireExtinguisher/SM_FireExtinguisher.fbx";
    public const int ExtinguisherCount = 4;
    public const string PlayerName = "Player_RescueCrew", CameraName = "Main Camera", HudName = "PlayerHud";
    public const string MissionName = "RescueMission", DeliveryName = "DeliveryArea";
    // Teslim alanı apartman girişinin tam karşısında, yolda (Blender x, y; genişlik, derinlik). markers.json'daki yer girişin 9 m
    // yanındaydı (kullanıcı kararı 2026-12-26). Ön kenarı girişe 7,6 m ve doğma noktasının arkasındadır; arkası bölüm sınırına (-12) değmez.
    private static readonly Vector2 DeliveryCenter = new Vector2(0f, -9.75f), DeliverySize = new Vector2(6f, 4.3f);
    public const float KillBelowY = -6f; // yol y = -0.12; oyun alanının altı boşluk

    // Kapı FBX'i sahneye bütün hâlde konmaz; kanatları Doors altında kullanılır.
    public const string DoorModule = "Door";
    public static readonly string[] StaticModules = { "Shell_F0", "Shell_F1", "Shell_F2", "Shell_F3", "Facade", "Roof", "Stairs", "FireEscape", "Street", "Backdrop" };

    [MenuItem("Rescue Team/Yangın/Sahneyi Kur")]
    public static void BuildMenu()
    {
        if (!EditorUtility.DisplayDialog("Yangın", ScenePath + " yeniden kurulacak (varsa üzerine yazılır). Devam?", "Kur", "Vazgeç")) return;
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        Build();
    }

    public static void BuildBatch()
    {
        try
        {
            Build();
            Debug.Log("YANGIN BUILD OK");
            EditorApplication.Exit(0);
        }
        catch (Exception e)
        {
            Debug.LogError("YANGIN BUILD FAILED: " + e);
            EditorApplication.Exit(1);
        }
    }

    public static void Build()
    {
        var data = Bolum1Coordinates.LoadJson(MarkersPath);
        var dims = Bolum1Coordinates.Obj(Bolum1Coordinates.LoadJson(MetaPath), "dimensions");
        var markers = Bolum1Coordinates.Obj(data, "markers");
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        var level = new GameObject(LevelName).transform;
        BuildModules(Child(level, ModulesName));
        BuildColliders(Child(level, CollidersName), (List<object>)data["colliders"]);
        var doors = Child(level, DoorsName);
        BuildInteriorLights(Child(level, LightsName), dims);

        var fireNodes = new GameObject(FireNodesName).transform;
        var residents = new GameObject(ResidentsName).transform;
        var others = new GameObject(MarkersName).transform;
        BuildMarkers(markers, dims, fireNodes, residents, others);

        var levelData = level.gameObject.AddComponent<YanginLevelData>();
        levelData.markers = AssetDatabase.LoadAssetAtPath<TextAsset>(MarkersPath);
        levelData.meta = AssetDatabase.LoadAssetAtPath<TextAsset>(MetaPath);
        levelData.fireNodesRoot = fireNodes;
        // Ateş simülasyonu: düğümleri FireNodes kökünden alır, graf markers.json'dan kurulur
        var fire = level.gameObject.AddComponent<RescueHazards.FireSimRunner>();
        fire.markers = levelData.markers;
        fire.nodeRoot = fireNodes;
        BuildDoors(doors, (List<object>)data["doors"], FireStartDoors(markers), fire);
        BuildExtinguishers(Child(level, PropsName), (List<object>)data["colliders"], dims);
        // Duman (ve kök altındaki öbür hasar hacimleri) oyuncuya buradan ulaşır
        level.gameObject.AddComponent<RescueHazards.HazardRegistrar>();
        levelData.residentsRoot = residents;
        levelData.markersRoot = others;
        levelData.doorsRoot = doors;

        BuildSun();
        BuildPlayer(scene, others.Find("PlayerSpawn"));
        BuildMission(dims, residents, others.Find(DeliveryName), GameObject.Find(HudName).GetComponent<PlayerHud>());
        // Bölüm 1 sahnesi açılıp kapandı; ortam ayarı etkin sahneye en son yazılır.
        SceneManager.SetActiveScene(scene);
        ApplyEnvironment();

        EditorSceneManager.MarkSceneDirty(scene);
        if (!EditorSceneManager.SaveScene(scene, ScenePath)) throw new Exception("Sahne kaydedilemedi: " + ScenePath);
        AssetDatabase.SaveAssets();
    }

    // ---- Mekân ----

    private static void BuildModules(Transform parent)
    {
        foreach (string module in StaticModules)
        {
            var go = (GameObject)PrefabUtility.InstantiatePrefab(LoadModel(module));
            go.transform.SetParent(parent, true); // FBX kökünün eksen dönüşümü korunur
            foreach (var t in go.GetComponentsInChildren<Transform>())
                GameObjectUtility.SetStaticEditorFlags(t.gameObject, StaticEditorFlags.BatchingStatic);
            // Duvar ve çatı tek yüzlü yerlerde ışık sızdırmasın
            foreach (var r in go.GetComponentsInChildren<MeshRenderer>())
                r.shadowCastingMode = ShadowCastingMode.TwoSided;
        }
    }

    private static void BuildColliders(Transform parent, List<object> colliders)
    {
        foreach (var c in colliders)
        {
            var d = (Dictionary<string, object>)c;
            string group = d["floor"] == null ? "Outside" : "Floor_" + Convert.ToInt32(d["floor"]);
            var groupRoot = parent.Find(group);
            if (groupRoot == null) groupRoot = Child(parent, group);
            var t = Child(groupRoot, (string)d["name"]);
            Vector3 size = Bolum1Coordinates.Vec3(d, "size");
            t.position = Bolum1Coordinates.ToUnity(Bolum1Coordinates.Vec3(d, "center"));
            t.rotation = Bolum1Coordinates.ToUnity(Bolum1Coordinates.BlenderEulerXYZ(new Vector3(Convert.ToSingle(d["rotation_x_deg"]), 0f, 0f)));
            t.gameObject.AddComponent<BoxCollider>().size = new Vector3(size.x, size.z, size.y); // Blender Z = Unity Y
        }
    }

    // Yangının başladığı odanın kapısı (markers.json FireStart düğümünün "door" komşulukları)
    private static HashSet<string> FireStartDoors(Dictionary<string, object> markers)
    {
        var result = new HashSet<string>();
        var start = Bolum1Coordinates.Obj(markers, (string)Bolum1Coordinates.Obj(markers, "FireStart")["node"]);
        foreach (var n in (List<object>)start["neighbours"])
        {
            var e = (Dictionary<string, object>)n;
            if ((string)e["via"] == "door") result.Add((string)e["door"]);
        }
        return result;
    }

    // Oda ve balkon kapıları kapalı başlar; bina girişi, yangın çıkışları ve yangının başladığı oda açık başlar.
    private static bool StartsOpen(string door, HashSet<string> fireStartDoors)
    {
        return door.Contains("_Entry_") || door.EndsWith("_Exit", StringComparison.Ordinal) || fireStartDoors.Contains(door);
    }

    // Menteşe objesi kapalı konumda durur; Leaf açıklık kadar döner (HazardDoor).
    private static void BuildDoors(Transform parent, List<object> doors, HashSet<string> fireStartDoors, RescueHazards.FireSimRunner fire)
    {
        var leaves = new Dictionary<string, Transform>();
        foreach (var t in LoadModel(DoorModule).GetComponentsInChildren<Transform>()) leaves[t.name] = t;
        foreach (var o in doors)
        {
            var d = (Dictionary<string, object>)o;
            var source = leaves[(string)d["leaf"]];
            var hinge = Child(parent, (string)d["name"]);
            hinge.position = Bolum1Coordinates.ToUnity(Bolum1Coordinates.Vec3(d, "position"));
            hinge.rotation = YawToUnity(Convert.ToSingle(d["yaw_deg"]));
            var leaf = Child(hinge, "Leaf");
            var body = leaf.gameObject.AddComponent<Rigidbody>(); // dönen collider kinematik gövdeye bağlı olmalı
            body.isKinematic = true;
            body.useGravity = false;
            var mesh = Child(leaf, source.name);
            mesh.localRotation = source.rotation; // prefabdaki eksen dönüşümü
            mesh.localScale = source.lossyScale;
            mesh.gameObject.AddComponent<MeshFilter>().sharedMesh = source.GetComponent<MeshFilter>().sharedMesh;
            mesh.gameObject.AddComponent<MeshRenderer>().sharedMaterials = source.GetComponent<MeshRenderer>().sharedMaterials;
            mesh.gameObject.AddComponent<BoxCollider>(); // mesh sınırına kendiliğinden oturur
            // Blender +Z dönüşü Unity'de -Y dönüşüdür (YawToUnity ile aynı)
            hinge.gameObject.AddComponent<RescueHazards.HazardDoor>().Configure(hinge.name, leaf, -Convert.ToSingle(d["open_deg"]), StartsOpen(hinge.name, fireStartDoors), fire);
        }
    }

    // ---- İşaretler ----

    private static void BuildMarkers(Dictionary<string, object> markers, Dictionary<string, object> dims, Transform fireNodes, Transform residents, Transform others)
    {
        foreach (var kv in markers)
        {
            var d = (Dictionary<string, object>)kv.Value;
            bool node = kv.Key.StartsWith("FireNode_", StringComparison.Ordinal);
            bool resident = kv.Key.StartsWith("Resident_", StringComparison.Ordinal);
            var t = Child(node ? fireNodes : resident ? residents : others, kv.Key);
            t.position = Bolum1Coordinates.ToUnity(Bolum1Coordinates.Vec3(d, "position"));
            // Blender'da ön -Y, Unity'de +Z: aynı yaw dönüşümüyle forward ön yönü gösterir
            if (d.ContainsKey("yaw_deg")) t.rotation = YawToUnity(Convert.ToSingle(d["yaw_deg"]));
            if (!node && !resident) continue;

            var m = t.gameObject.AddComponent<YanginRoomMarker>();
            m.id = kv.Key;
            m.room = (string)d["room"];
            m.floor = Convert.ToInt32(d["floor"]);
            m.roomBounds = RoomBounds(m.room, m.floor, dims);
            if (!node) continue;
            var links = new List<YanginRoomMarker.Link>();
            foreach (var n in (List<object>)d["neighbours"])
            {
                var e = (Dictionary<string, object>)n;
                links.Add(new YanginRoomMarker.Link { node = (string)e["node"], via = (string)e["via"], door = e.ContainsKey("door") ? (string)e["door"] : "" });
            }
            m.neighbours = links.ToArray();
        }
    }

    // markers.json oda boyutu taşımaz; meta'daki ölçülerden çıkar. Merdivenin hacmi kattan kata tam kat boyudur.
    public static Bounds RoomBounds(string room, int floor, Dictionary<string, object> dims)
    {
        float D(string key) { return Convert.ToSingle(dims[key]); }
        float x0, x1, y0, y1, height = D("ceil");
        float side = room.StartsWith("A_", StringComparison.Ordinal) ? -1f : 1f;
        switch (room)
        {
            case "A_Salon": case "B_Salon": x0 = side * D("room0"); x1 = side * D("room1"); y0 = D("outer"); y1 = D("outer") + D("front_d"); break;
            case "A_Bed": case "B_Bed": x0 = side * D("room0"); x1 = side * D("room1"); y0 = D("rear0"); y1 = D("back"); break;
            case "A_Balcony": case "B_Balcony":
                x0 = side * D("balcony_x") - D("balcony_w") / 2f; x1 = x0 + D("balcony_w"); y0 = -D("balcony_d"); y1 = 0f; break;
            case "Hall": case "EntryHall": x0 = -D("well"); x1 = D("well"); y0 = D("outer"); y1 = D("cor0"); break;
            case "Corridor": x0 = 0f; x1 = D("room1"); y0 = D("cor0"); y1 = D("cor1"); break;
            case "Corridor_L": x0 = -D("room1"); x1 = -D("well"); y0 = D("cor0"); y1 = D("cor1"); break;
            case "Corridor_R": x0 = D("well"); x1 = D("room1"); y0 = D("cor0"); y1 = D("cor1"); break;
            case "Stairs": x0 = -D("well"); x1 = D("well"); y0 = D("cor1"); y1 = D("back"); height = D("step"); break;
            default: throw new Exception("Bilinmeyen oda: " + room);
        }
        float z = floor * D("step");
        var b = new Bounds(Bolum1Coordinates.ToUnity(new Vector3(x0, y0, z)), Vector3.zero);
        b.Encapsulate(Bolum1Coordinates.ToUnity(new Vector3(x1, y1, z + height)));
        return b;
    }

    // ---- Işık ----

    private static void BuildSun()
    {
        var sun = new GameObject("Sun").AddComponent<Light>();
        sun.type = LightType.Directional;
        // Render'daki güneş: Blender yönü (-0.62, 0.80, -0.62). Blender enerjisi 3.1 / pi = URP şiddeti ~1.
        sun.transform.rotation = Quaternion.LookRotation(Bolum1Coordinates.ToUnity(new Vector3(-0.62f, 0.80f, -0.62f)));
        sun.color = new Color(1f, 0.86f, 0.68f).gamma;
        sun.intensity = 1.15f;
        sun.shadows = LightShadows.Soft;
        // 50 m'lik proje gölgesi karşı sokağa yetmez; bileşen yalnız sahne açıkken uzatır.
        sun.gameObject.AddComponent<SelVadisiShadowRange>().shadowDistance = 80f;
    }

    private static void ApplyEnvironment()
    {
        var shader = Shader.Find("RescueTeam/YanginSky");
        if (shader == null) throw new Exception("YanginSky shader'ı bulunamadı");
        var sky = AssetDatabase.LoadAssetAtPath<Material>(SkyMaterialPath);
        if (sky == null)
        {
            sky = new Material(shader);
            AssetDatabase.CreateAsset(sky, SkyMaterialPath);
        }
        RenderSettings.skybox = sky;
        RenderSettings.sun = GameObject.Find("Sun").GetComponent<Light>();
        // Render'daki dolgu ışığı (0.74, 0.77, 0.86) x 0.78; yere bakan yüzler sıcak yansıma alır.
        RenderSettings.ambientMode = AmbientMode.Trilight;
        RenderSettings.ambientSkyColor = new Color(0.58f, 0.59f, 0.63f).gamma;
        RenderSettings.ambientEquatorColor = new Color(0.52f, 0.49f, 0.47f).gamma;
        RenderSettings.ambientGroundColor = new Color(0.44f, 0.37f, 0.30f).gamma;
        RenderSettings.reflectionIntensity = 0.3f;
        RenderSettings.fog = false;
    }

    // Koridor, hol ve merdiven lambaları (render'daki iç ışıkların yerleri). Gölgesiz ve kısa menzilli.
    private static void BuildInteriorLights(Transform parent, Dictionary<string, object> dims)
    {
        float D(string key) { return Convert.ToSingle(dims[key]); }
        for (int f = 0; f < 3; f++)
        {
            float top = f * D("step") + D("ceil") - 0.8f; // tavana yakın lamba tavanı yakıyordu
            if (f > 0) AddLight(parent, "Corridor_L_F" + f, new Vector3(-3.6f, D("mid"), top));
            AddLight(parent, "Corridor_F" + f, new Vector3(0f, D("mid"), top));
            AddLight(parent, "Corridor_R_F" + f, new Vector3(3.6f, D("mid"), top));
            AddLight(parent, "Hall_F" + f, new Vector3(0f, D("outer") + 2.2f, top));
            AddLight(parent, "Stairs_F" + f, new Vector3(0f, D("back") - 1f, top));
        }
    }

    private static void AddLight(Transform parent, string name, Vector3 blender)
    {
        var l = Child(parent, name).gameObject.AddComponent<Light>();
        l.transform.position = Bolum1Coordinates.ToUnity(blender);
        l.type = LightType.Point;
        l.color = new Color(1f, 0.85f, 0.64f);
        l.intensity = 0.9f;
        l.range = 4.5f;
        l.shadows = LightShadows.None;
    }

    // Her katta bir tüp: merdiven boşluğu ile arka oda kapısı arasındaki duvar parçasının dibinde, sırtı duvara dönük.
    // 3. katın duvar collider'ı yok (oynanmaz kat); yatay yeri 2. kattaki duvardan alınır.
    private static void BuildExtinguishers(Transform parent, List<object> colliders, Dictionary<string, object> dims)
    {
        const float backToWall = 0.18f; // kök ile duvar yüzü arası: modelin arkası 0,16 m + 2 cm pay
        var model = AssetDatabase.LoadAssetAtPath<GameObject>(ExtinguisherModel);
        if (model == null) throw new Exception("FBX bulunamadı: " + ExtinguisherModel);
        for (int f = 0; f < ExtinguisherCount; f++)
        {
            string wallName = "F" + Mathf.Min(f, 2) + "_Door_bed_R_00";
            var wall = (Dictionary<string, object>)colliders.Find(c => (string)((Dictionary<string, object>)c)["name"] == wallName);
            if (wall == null) throw new Exception("Tüpün dayanacağı duvar markers.json'da yok: " + wallName);
            Vector3 center = Bolum1Coordinates.Vec3(wall, "center"), size = Bolum1Coordinates.Vec3(wall, "size");
            var at = new Vector3(center.x, center.y - size.y * 0.5f - backToWall, f * Convert.ToSingle(dims["step"]));
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(model);
            var tool = RescueHazards.Extinguisher.Create(instance, parent, Bolum1Coordinates.ToUnity(at), Quaternion.LookRotation(Bolum1Coordinates.ToUnity(Vector3.down)));
            tool.name = ExtinguisherPrefix + f;
        }
    }

    // ---- Oyuncu ----

    private static void BuildPlayer(Scene scene, Transform spawn)
    {
        var b1 = EditorSceneManager.OpenScene(Bolum1SceneBuilder.ScenePath, OpenSceneMode.Additive);
        GameObject sourcePlayer = null;
        OrbitCamera sourceCamera = null;
        foreach (var root in b1.GetRootGameObjects())
        {
            if (root.name == Bolum1SceneBuilder.CharacterName) sourcePlayer = root;
            if (sourceCamera == null) sourceCamera = root.GetComponentInChildren<OrbitCamera>(true);
        }
        if (sourcePlayer == null || sourceCamera == null) throw new Exception("Bölüm 1 sahnesinde oyuncu ya da OrbitCamera yok");
        SceneManager.SetActiveScene(scene);
        var character = UnityEngine.Object.Instantiate(sourcePlayer);
        var cameraObject = UnityEngine.Object.Instantiate(sourceCamera.gameObject);
        character.name = PlayerName;
        cameraObject.name = CameraName;
        SceneManager.MoveGameObjectToScene(character, scene);
        SceneManager.MoveGameObjectToScene(cameraObject, scene);
        ClearReferencesTo(b1, character);
        ClearReferencesTo(b1, cameraObject);
        EditorSceneManager.CloseScene(b1, true);

        character.transform.SetPositionAndRotation(spawn.position + Vector3.up * 0.02f, spawn.rotation);
        var player = character.GetComponent<ThirdPersonPlayer>();
        var input = character.GetComponent<PlayerInputReader>();
        var interaction = character.GetComponent<PlayerInteraction>();
        var combat = character.GetComponent<PlayerCombat>();
        var orbit = cameraObject.GetComponent<OrbitCamera>();
        if (player == null || input == null || interaction == null) throw new Exception("Oyuncu kopyasında bileşen eksik");
        player.cameraTransform = cameraObject.transform;
        orbit.target = character.transform;
        orbit.tightFraming = true; // odalar ve koridor dar: arkada yer kalmayınca omuz üstü kadraj
        orbit.resetViewOnRespawn = true; // doğma noktası binaya bakar
        new GameObject(HudName).AddComponent<PlayerHud>().player = player;
        input.player = player;
        input.interaction = interaction;
        input.orbitCamera = orbit;
        input.combat = combat;
        var fall = character.GetComponent<PlayerFallRespawn>();
        if (fall != null) { fall.player = player; fall.spawnPoint = spawn; fall.killBelowY = KillBelowY; }
        var health = character.GetComponent<PlayerHealth>();
        if (health != null) { health.player = player; health.respawnPoint = spawn; }
        if (combat != null) { combat.player = player; combat.killBelowY = KillBelowY; }

        var cam = cameraObject.GetComponent<Camera>();
        cam.tag = "MainCamera";
        cam.clearFlags = CameraClearFlags.Skybox;
        cam.farClipPlane = 400f;
        cam.GetUniversalAdditionalCameraData().antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;
        if (cameraObject.GetComponent<AudioListener>() == null) cameraObject.AddComponent<AudioListener>();
        Vector3 pivot = character.transform.position + Vector3.up * orbit.pivotHeight;
        cam.transform.position = pivot - spawn.forward * orbit.distance + Vector3.up * 1.2f;
        cam.transform.LookAt(pivot);
    }

    // Kopyada kalan Bölüm 1 nesnesi başvuruları boşaltılır (yardımcı bot, doğma noktası…).
    private static void ClearReferencesTo(Scene source, GameObject copy)
    {
        foreach (var c in copy.GetComponentsInChildren<Component>(true))
        {
            if (c == null) continue;
            var so = new SerializedObject(c);
            var it = so.GetIterator();
            bool changed = false;
            while (it.NextVisible(true))
            {
                if (it.propertyType != SerializedPropertyType.ObjectReference) continue;
                var v = it.objectReferenceValue;
                var owner = v is GameObject g ? g.scene : v is Component k ? k.gameObject.scene : default;
                if (!owner.IsValid() || owner != source) continue;
                it.objectReferenceValue = null;
                changed = true;
            }
            if (changed) so.ApplyModifiedPropertiesWithoutUndo();
        }
    }

    // ---- Görev: baygın sakinler ve teslim alanı ----

    // Kurtarılacak sakinler: işaret, hasta modeli, işaretten kayma (Blender, m) ve baş yönü. Kayma, gövdeyi odanın yangın
    // düğümünden uzak tutar: oda tutuşunca sakin alevin içinde kalmaz, oyuncuya süre kalır.
    // Resident_01 (zemin kat) kullanılmaz: sakinler 1. ve 2. kattadır.
    private struct ResidentSpot
    {
        public string Marker, Patient;
        public Vector2 Offset, Head;
        public ResidentSpot(string marker, string patient, Vector2 offset, Vector2 head) { Marker = marker; Patient = patient; Offset = offset; Head = head; }
    }
    private static readonly ResidentSpot[] ResidentSpots =
    {
        new ResidentSpot("Resident_02", "Tourist", Vector2.zero, Vector2.left),
        new ResidentSpot("Resident_03", "Elder", new Vector2(-0.6f, 1.1f), Vector2.left),
        new ResidentSpot("Resident_04", "Civilian", new Vector2(0.6f, -0.2f), Vector2.right),
        new ResidentSpot("Resident_05", "Elder", Vector2.zero, Vector2.left),
        new ResidentSpot("Resident_06", "Tourist", new Vector2(-0.6f, 1.1f), Vector2.left),
        new ResidentSpot("Resident_07", "Civilian", new Vector2(0.6f, 1.1f), Vector2.right), // yanan salonun karşısındaki oda
    };

    private static void BuildMission(Dictionary<string, object> dims, Transform residentMarkers, Transform delivery, PlayerHud hud)
    {
        var root = new GameObject(MissionName);
        var residents = new List<YanginResident>();
        foreach (var spot in ResidentSpots) residents.Add(BuildResident(residentMarkers.Find(spot.Marker), spot));

        Vector3 at = Bolum1Coordinates.ToUnity(DeliveryCenter);
        delivery.position = new Vector3(at.x, delivery.position.y, at.z); // yükseklik işaretten: yol yüzeyi
        var mission = root.AddComponent<YanginMission>();
        mission.residents = residents.ToArray();
        mission.deliveryArea = delivery;
        mission.deliverySize = new Vector3(DeliverySize.x, 2.5f, DeliverySize.y);
        mission.balconies = Balconies(dims);
        mission.deliverySlots = BuildDeliveryArea(delivery, mission.deliverySize, residents.Count);
        root.AddComponent<YanginToolReturn>();
        var view = root.AddComponent<YanginMissionHud>();
        view.mission = mission;
        view.hud = hud;
    }

    // 1. ve 2. katın balkonları ve arkalarındaki salonlar
    private static BalconyAir[] Balconies(Dictionary<string, object> dims)
    {
        var result = new List<BalconyAir>();
        for (int floor = 1; floor <= 2; floor++)
            foreach (string side in new[] { "A", "B" })
            {
                Bounds room = RoomBounds(side + "_Salon", floor, dims);
                result.Add(new BalconyAir { area = RoomBounds(side + "_Balcony", floor, dims), roomFloor = new Vector3(room.center.x, room.min.y, room.center.z) });
            }
        return result.ToArray();
    }

    // Patient kökü sahnede ebeveynsiz yatar (Patient.LieOnGround da ayırır).
    private static YanginResident BuildResident(Transform marker, ResidentSpot spot)
    {
        string path = Bolum1AmbulanceBuilder.PatientPrefabPath(spot.Patient);
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
        if (prefab == null) throw new Exception("Hasta prefab'ı bulunamadı: " + path);
        var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
        go.name = "Person_" + spot.Marker;
        var patient = go.GetComponent<Patient>();
        patient.canWave = false; // baygın: el sallamaz
        patient.displayName = "Sakin";
        patient.piggybackAnywhere = true;
        Vector3 hipsInRoot = go.transform.InverseTransformPoint(patient.hips.position);
        Patient.LiePoseInFrame(hipsInRoot, patient.hipsToBack, out Vector3 localPosition, out Quaternion localRotation);
        Vector3 at = marker.position + Bolum1Coordinates.ToUnity(spot.Offset);
        Quaternion frame = Quaternion.LookRotation(Bolum1Coordinates.ToUnity(spot.Head), Vector3.up);
        go.transform.SetPositionAndRotation(at + frame * localPosition, frame * localRotation);
        PrefabUtility.RecordPrefabInstancePropertyModifications(patient);
        PrefabUtility.RecordPrefabInstancePropertyModifications(go.transform);
        return go.AddComponent<YanginResident>();
    }

    // Yolda beyaz çerçeve, giriş tarafında beyaz zeminde yeşil haç, arkada sakin sayısı kadar minder. Yazı yok, collider yok.
    private static Transform[] BuildDeliveryArea(Transform area, Vector3 size, int slotCount)
    {
        const float line = 0.14f, slotLength = 1.9f;
        var white = FlatMaterial("M_YanginDelivery_White", new Color(0.93f, 0.93f, 0.9f));
        var green = FlatMaterial("M_YanginDelivery_Green", new Color(0.05f, 0.62f, 0.27f));
        var mat = FlatMaterial("M_YanginDelivery_Mat", new Color(0.2f, 0.45f, 0.62f));
        float x = size.x * 0.5f, z = size.z * 0.5f;
        Slab(area, "Frame_Front", new Vector3(0f, 0f, -z + line * 0.5f), new Vector2(size.x, line), 0.01f, white);
        Slab(area, "Frame_Back", new Vector3(0f, 0f, z - line * 0.5f), new Vector2(size.x, line), 0.01f, white);
        Slab(area, "Frame_Left", new Vector3(-x + line * 0.5f, 0f, 0f), new Vector2(line, size.z), 0.01f, white);
        Slab(area, "Frame_Right", new Vector3(x - line * 0.5f, 0f, 0f), new Vector2(line, size.z), 0.01f, white);
        // Bina Unity'de -Z yönündedir; haç o tarafta durur
        var cross = new Vector3(0f, 0f, -z + 1.15f);
        Slab(area, "Sign", cross, new Vector2(1.9f, 1.9f), 0.01f, white);
        Slab(area, "Cross_A", cross, new Vector2(1.5f, 0.5f), 0.02f, green);
        Slab(area, "Cross_B", cross, new Vector2(0.5f, 1.5f), 0.022f, green);

        var slots = new Transform[slotCount];
        float pitch = (size.x - 2f * line) / slotCount, slotZ = z - line - 0.1f - slotLength * 0.5f;
        for (int i = 0; i < slotCount; i++)
        {
            var center = new Vector3((i - (slotCount - 1) * 0.5f) * pitch, 0f, slotZ);
            Slab(area, "Mat_" + (i + 1), center, new Vector2(pitch - 0.2f, slotLength), 0.05f, mat);
            slots[i] = Child(area, "Slot_" + (i + 1));
            slots[i].localPosition = center + Vector3.up * 0.05f; // kalça noktası; baş +Z'de
        }
        return slots;
    }

    private static void Slab(Transform parent, string name, Vector3 center, Vector2 size, float height, Material material)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = name;
        UnityEngine.Object.DestroyImmediate(go.GetComponent<Collider>());
        go.transform.SetParent(parent, false);
        go.transform.localPosition = center + Vector3.up * height * 0.5f;
        go.transform.localScale = new Vector3(size.x, height, size.y);
        var renderer = go.GetComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
    }

    private static Material FlatMaterial(string name, Color color)
    {
        string path = ModelFolder + name + ".mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m == null)
        {
            m = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            AssetDatabase.CreateAsset(m, path);
        }
        m.SetColor("_BaseColor", color);
        m.SetFloat("_Smoothness", 0.1f);
        return m;
    }

    // ---- Yardımcılar ----

    public static GameObject LoadModel(string module)
    {
        string path = ModelFolder + Prefix + module + ".fbx";
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
        if (prefab == null) throw new Exception("FBX bulunamadı: " + path);
        return prefab;
    }

    public static Quaternion YawToUnity(float blenderYawDegrees)
    {
        return Bolum1Coordinates.ToUnity(Bolum1Coordinates.BlenderEulerXYZ(new Vector3(0f, 0f, blenderYawDegrees)));
    }

    private static Transform Child(Transform parent, string name)
    {
        var t = new GameObject(name).transform;
        t.SetParent(parent, false);
        return t;
    }
}
