using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using RescueFlood;
using SelVadisi;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public struct FloodSliceInstallResult
{
    public GameObject boat, director, villagers;          // villagers: Flood_Koyluler (başarısızsa null)
    public Vector3 mooring;
    public bool villagersOk; public string failReason;
    public int groupCount, rescuableCount, decorCount, visibleGroups;
    /// friendPeopleRemoved: bu kurulumda sahneden silinen arkadaş figürü; friendPeopleLeft: kurulumdan sonra sahnede kalan (başarıda 0).
    public int friendPeopleRemoved, friendPeopleLeft;
    /// layoutPoints: plana giren kişi noktası; layoutFromBaked: noktalar pişmiş veriden (FloodFriendPoints); bakeNote: pişmiş veri yazıldı / uyuşmadı notu ("" = değişmedi).
    public int layoutPoints; public bool layoutFromBaked; public string bakeNote;
    /// Köylü köklerinin (kurtarılacak + dekor, kurulum sırası) konum ve yön bitlerinin FNV-1a özeti: iki kurulum aynıysa sapma tam 0.
    public uint villagerHash;
    public float estimatedTourSeconds;
    public string report;
}

/// Sel ilk dilimini (bot + koltuk + yolcu çekirdeği + biniş noktası + köylüler + indirme noktaları + kurtarma yöneticisi + E hakemi)
/// açık Sel sahnesine kurar. İdempotent; sahneyi KAYDETMEZ. Arkadaşın figürleri (PeopleAnimator kökü, ~217 figür) yalnız köylüler
/// yerleşince sahneden SİLİNİR (kök nesneyle birlikte); noktaları önce FloodFriendPoints dosyasına pişirilir, sonraki kurulumlar oradan okur.
public static class FloodSliceInstaller
{
    public const string DirectorName = "Flood_Kurtarma";
    public const string DropRootName = "Flood_IndirmeNoktalari";
    public const string BoardingSpotName = "Flood_BinisNoktasi";
    public static readonly string[] OwnedRootNames = { FloodBoatSpec.RootName, DirectorName, DropRootName, BoardingSpotName, FloodSliceLayout.VillagersRootName };
    public const string MarkerMaterialPath = "Assets/SelVadisi/Gorev/SV_KurtarmaHedefi.mat";
    public const string DeskName = "KoordinasyonMasasi", SpawnName = "PlayerSpawn";
    public const float CruiseSpeed = 6f;          // tahmini tur süresindeki seyir hızı (m/s)

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// Açık Sel sahnesine dilimi kurar; aynı adlı eskileri önce siler (idempotent). Sahneyi KAYDETMEZ.
    /// simulateVillagerFailure: test kancası (köylü adımı başarısız sayılır).
    public static FloodSliceInstallResult Install(Scene scene, ThirdPersonPlayer player, OrbitCamera orbit, bool simulateVillagerFailure = false)
    {
        var res = new FloodSliceInstallResult { failReason = "", bakeNote = "" };
        var sb = new StringBuilder();
        var warnings = new List<string>();
        sb.AppendLine("SEL DİLİMİ KURULUMU — sahne '" + scene.name + "'" + (simulateVillagerFailure ? " (TEST: köylü adımı başarısız sayılacak)" : ""));

        // (i) eskiler silinir; arkadaşın figür kökü (varsa) açılır: eski kurulumlar kapatıyordu, başarısızlık yolunda açık kalmalı
        int removed = 0;
        foreach (var go in scene.GetRootGameObjects())
            if (System.Array.IndexOf(OwnedRootNames, go.name) >= 0) { Object.DestroyImmediate(go); removed++; }
        if (removed > 0) sb.AppendLine("Önceki kurulumdan silinen kök: " + removed);
        FloodVillagerPlacer.ReadFriendPeople(scene, out GameObject friendRoot);
        if (friendRoot != null && !friendRoot.activeSelf) friendRoot.SetActive(true);
        Physics.SyncTransforms();

        // (ii) demir + bot
        Vector3 mooring = FindMooring(out float offX, out float cornerMin, out float propDepth, out bool mooringOk);
        res.mooring = mooring;
        sb.AppendLine("Demir: " + V(mooring) + " (PadEdgeX + " + F2(offX) + "), başlık " + F0(FloodSliceLayout.MooringYawDeg) + "°, köşe derinliği en az " + F3(cornerMin) +
                      " m, pervane derinliği " + F3(propDepth) + " m, akıntı " + F2(Valley.Flow(mooring.x, mooring.z).magnitude) + " m/s");
        if (!mooringOk) { sb.AppendLine("DEMİR UYGUN DEĞİL: köşe ≥ 0.80 / pervane ≥ 0.90 PadEdgeX + " + F1(FloodSliceLayout.MooringMaxOffsetX) + "'e kadar sağlanamadı"); warnings.Add("UYARI demir derinliği yetersiz"); }
        var boat = FloodBoatFactory.Create(null, mooring, FloodSliceLayout.MooringYawDeg);
        if (boat.gameObject.scene != scene) SceneManager.MoveGameObjectToScene(boat.gameObject, scene);
        res.boat = boat.gameObject;

        // (iii) yolcu çekirdeği + koltuk, (iv) biniş noktası
        var passengers = boat.gameObject.AddComponent<FloodPassengers>();
        passengers.Bind(boat);
        var spot = new GameObject(BoardingSpotName);
        if (spot.scene != scene) SceneManager.MoveGameObjectToScene(spot, scene);
        spot.transform.SetPositionAndRotation(FloodSliceLayout.BoardingSpot(), Quaternion.Euler(0f, 90f, 0f));
        var seat = boat.gameObject.AddComponent<FloodBoatSeat>();
        seat.boat = boat; seat.player = player; seat.orbitCamera = orbit; seat.boardingSpot = spot.transform;
        Vector3 bp = spot.transform.position;
        sb.AppendLine("Biniş noktası: " + V(bp) + ", Depth " + F3(Valley.Depth(bp.x, bp.z)) + " m, gövde kutusuna " + F3(seat.HullDistance(bp, out _)) + " m (boardRange " + F2(seat.boardRange) + ")");

        // (v) köylüler
        float ex = Valley.PadEdgeX, zc = FloodSliceLayout.PadCenterZ;
        var deskGo = FindInScene(scene, DeskName);
        var spawnGo = FindInScene(scene, SpawnName);
        Vector3 desk = deskGo != null ? deskGo.transform.position : new Vector3(ex - 19f, Valley.TerrainHeight(ex - 19f, zc - 15f), zc - 15f);
        Vector3 spawn = spawnGo != null ? spawnGo.transform.position : new Vector3(ex - 22.5f, Valley.TerrainHeight(ex - 22.5f, zc - 18.5f), zc - 18.5f);
        sb.AppendLine("Masa " + V(desk) + (deskGo == null ? " (formül)" : "") + ", doğma " + V(spawn) + (spawnGo == null ? " (formül)" : ""));

        FloodVillagerRoster roster = null;
        FloodVillagerPlacer.Plan plan = null;
        var prefabs = new Dictionary<string, GameObject>();
        string prefabWhy = CheckPrefabs(prefabs);
        if (prefabWhy != null)
        {
            res.failReason = "köylü prefab'ı yok ya da mesh'siz (git lfs pull ve FloodVillagerBuilder gerekli)";
            sb.AppendLine("Köylü prefab ön koşulu: " + prefabWhy);
        }
        else if (simulateVillagerFailure) res.failReason = "test: köylü adımı başarısız sayıldı";
        else
        {
            plan = FloodVillagerPlacer.MakePlan(scene, mooring, desk, spawn, bp);
            if (!plan.ok) res.failReason = string.IsNullOrEmpty(plan.failReason) ? "yerleşim planı tutmadı" : plan.failReason;
        }
        res.villagersOk = plan != null && plan.ok;

        if (res.villagersOk)
        {
            var root = new GameObject(FloodSliceLayout.VillagersRootName);
            if (root.scene != scene) SceneManager.MoveGameObjectToScene(root, scene);
            roster = root.AddComponent<FloodVillagerRoster>();
            foreach (var pg in plan.groups)
            {
                var c = pg.source;
                var groupTf = new GameObject("Grup_" + c.key.ToString(Inv)).transform;
                groupTf.SetParent(root.transform, false);
                var g = new FloodRescueGroup
                {
                    key = c.key, spotLabel = c.spotLabel, dockPoint = c.dock, dockYawDeg = c.dockYawDeg, dockDistance = c.dockDistance, visibleFromShore = c.visibleFromShore,
                };
                Vector3 sum = Vector3.zero; Vector3 top = pg.spots[0].position;
                for (int j = 0; j < pg.spots.Count; j++)
                {
                    var v = Spawn(prefabs[pg.variants[j]], scene, groupTf, pg.spots[j], c.key, c.spotLabel, false);
                    g.members.Add(v);
                    sum += pg.spots[j].position;
                    if (pg.spots[j].position.y > top.y) top = pg.spots[j].position;
                }
                g.center = sum / pg.spots.Count + Vector3.up * 1.1f;
                g.top = top;
                roster.groups.Add(g);
            }
            var decorTf = new GameObject("Dekor").transform;
            decorTf.SetParent(root.transform, false);
            for (int i = 0; i < plan.decor.Count; i++)
                roster.decor.Add(Spawn(prefabs[plan.decorVariants[i]], scene, decorTf, plan.decor[i], -1, "Pad", true));
            res.villagers = root;
            res.groupCount = roster.groups.Count;
            res.rescuableCount = roster.groups.Sum(g => g.members.Count);
            res.decorCount = roster.decor.Count;
            res.visibleGroups = plan.visibleGroups;
        }

        // (vi) indirme noktaları (dekor köküne yatay < 0.8 m ise −x yönünde 0.6 m, en çok 3 kez; y altındaki Arazi collider'ına oturtulur)
        Physics.SyncTransforms();
        var dropRoot = new GameObject(DropRootName);
        if (dropRoot.scene != scene) SceneManager.MoveGameObjectToScene(dropRoot, scene);
        var drops = new Transform[FloodSliceLayout.DropPointCount];
        int shifted = 0, shiftFailed = 0; float maxGroundDy = 0f; int ungrounded = 0;
        var shiftNotes = new List<string>();
        for (int i = 0; i < drops.Length; i++)
        {
            Vector3 p = FloodSliceLayout.DropPointBase(i);
            int tries = 0;
            while (roster != null && tries < 3 && NearDecor(roster, p, FloodSliceLayout.DecorMinSpacing)) { p.x -= 0.6f; tries++; }
            if (tries > 0)
            {
                shifted++;
                p.y = Valley.TerrainHeight(p.x, p.z);
                shiftNotes.Add(i + ": −x " + F1(0.6f * tries) + " m");
                if (NearDecor(roster, p, FloodSliceLayout.DecorMinSpacing)) shiftFailed++;
            }
            if (GroundY(p, out float gy)) { maxGroundDy = Mathf.Max(maxGroundDy, Mathf.Abs(gy - p.y)); p.y = gy; }
            else ungrounded++;
            var t = new GameObject("Indirme_" + i.ToString("D2", Inv)).transform;
            t.SetParent(dropRoot.transform, false);
            // indirilen kişi suya / iskeleye (demire) dönük durur (kök indirme noktasının dönüşünü alır)
            t.SetPositionAndRotation(p, Quaternion.Euler(0f, FloodVillagerPlacer.YawTo(p, mooring), 0f));
            drops[i] = t;
        }
        sb.AppendLine("İndirme noktaları: " + drops.Length + " (x " + F1(drops.Min(d => d.position.x)) + ".." + F1(drops.Max(d => d.position.x)) + ", z " + F1(drops.Min(d => d.position.z)) + ".." + F1(drops.Max(d => d.position.z)) +
                      "), yön demire (iskeleye) dönük: yaw " + F0(drops.Min(d => d.eulerAngles.y)) + ".." + F0(drops.Max(d => d.eulerAngles.y)) + "°, kaydırılan " + shifted + (shiftNotes.Count > 0 ? " [" + string.Join("; ", shiftNotes) + "]" : "") + ", zemine oturtma en büyük |Δy| " + F3(maxGroundDy) + " m" +
                      (ungrounded > 0 ? ", altında Arazi collider'ı bulunamayan " + ungrounded + " (analitik y)" : ""));
        if (shiftFailed > 0) warnings.Add("UYARI " + shiftFailed + " indirme noktası 3 kaydırmadan sonra da bir dekor köylüye < " + F1(FloodSliceLayout.DecorMinSpacing) + " m");

        // (viii) hedef işareti malzemesi
        var marker = MarkerMaterial();

        // (vii) kurtarma yöneticisi + E hakemi
        var dirGo = new GameObject(DirectorName);
        if (dirGo.scene != scene) SceneManager.MoveGameObjectToScene(dirGo, scene);
        var director = dirGo.AddComponent<FloodRescueDirector>();
        director.boat = boat; director.seat = seat; director.passengers = passengers; director.roster = roster;
        director.mooringPoint = mooring; director.mooringYawDeg = FloodSliceLayout.MooringYawDeg;
        director.dropPoints = drops; director.targetMarkerMaterial = marker;
        var hakem = dirGo.AddComponent<FloodInteraction>();
        hakem.director = director; hakem.seat = seat;
        hakem.playerInteraction = player != null ? player.GetComponent<PlayerInteraction>() : null;
        res.director = dirGo;
        if (player == null || orbit == null) warnings.Add("UYARI oyuncu / OrbitCamera verilmedi (oyuncu " + (player != null) + ", kamera " + (orbit != null) + ")");
        else if (hakem.playerInteraction == null) warnings.Add("UYARI oyuncuda PlayerInteraction yok");

        // (ix) arkadaşın figürleri YALNIZ köylüler yerleştiyse silinir; noktaları önce pişirilir (pişirme doğrulanamazsa silinmez, kapatılır)
        string removeLine = "sahnede arkadaş figürü yoktu";
        if (res.villagersOk)
        {
            var lay = plan.layout;
            res.layoutPoints = lay.points.Count; res.layoutFromBaked = lay.fromBaked;
            bool bakeOk = true;
            if (lay.sceneFigures > 0 && lay.mismatch != null)
            {
                bakeOk = FloodFriendPoints.Save(lay.scenePoints, out string saveError);
                if (bakeOk)
                {
                    res.bakeNote = lay.bakedExists ? "pişmiş veri GÜNCELLENDİ (taze figürlerle uyuşmuyordu: " + lay.mismatch + ")" : "pişmiş veri yazıldı (" + lay.sceneFigures + " nokta)";
                    if (lay.bakedExists) warnings.Add("UYARI pişmiş figür noktaları taze figürlerle uyuşmuyordu (" + lay.mismatch + "); " + FloodFriendPoints.DataPath + " güncellendi, depoya işlenmeli");
                    else sb.AppendLine("Pişmiş figür noktaları yazıldı: " + FloodFriendPoints.DataPath + " (" + lay.sceneFigures + " nokta); depoya işlenmeli");
                }
                else
                {
                    res.bakeNote = "pişmiş veri YAZILAMADI: " + saveError;
                    warnings.Add("UYARI pişmiş figür noktaları yazılamadı (" + saveError + "); figürler SİLİNMEDİ, yalnız kapatıldı");
                }
            }
            if (lay.sceneFigures > 0 || friendRoot != null)
            {
                if (bakeOk) removeLine = RemoveFriendPeople(scene, out res.friendPeopleRemoved);
                else { if (friendRoot != null) friendRoot.SetActive(false); removeLine = "figürler silinmedi (kapatıldı)"; }
            }
        }
        res.friendPeopleLeft = FloodVillagerPlacer.CountFriendFigures(scene, out int animatorsLeft);
        if (res.villagersOk && roster != null) res.villagerHash = VillagerHash(roster);

        // (x) rapor
        if (plan != null && !string.IsNullOrEmpty(plan.report)) sb.Append(plan.report.Replace("\r", "").TrimEnd('\n')).AppendLine();
        if (res.villagersOk)
        {
            int slots = Mathf.Max(1, FloodBoatSpec.EnabledSlotCount);
            float total = 0f; int trips = 0;
            sb.AppendLine("Kurulan gruplar (kurtarma sırası; çatı − su = en yüksek kök y − yanaşma su yüzeyi y):");
            sb.AppendLine("  sıra | key | yer    | kişi | varyantlar | demire m (yön) | çatı − su m | yanaşma derinlik / akıntı | görünür | sefer | tahmini sn");
            for (int i = 0; i < roster.groups.Count; i++)
            {
                var g = roster.groups[i];
                int k = g.members.Count, sefer = Mathf.CeilToInt(k / (float)slots);
                float sec = sefer * (2f * g.dockDistance / CruiseSpeed) + 0.6f * k + 2.5f + 0.5f * k + 3f;
                total += sec; trips += sefer;
                sb.AppendLine("  " + (i + 1).ToString(Inv).PadLeft(4) + " | " + g.key.ToString(Inv).PadLeft(3) + " | " + g.spotLabel.PadRight(6) + " | " + k.ToString(Inv).PadLeft(4) + " | " +
                    string.Join(", ", g.members.Select(m => m.variant)) + " | " + (F0(g.dockDistance) + " " + FloodVillagerPlacer.Compass(mooring, g.dockPoint)).PadLeft(14) + " | " +
                    F2(g.top.y - g.dockPoint.y).PadLeft(11) + " | " + F2(Valley.Depth(g.dockPoint.x, g.dockPoint.z)) + " m / " + F2(Valley.Flow(g.dockPoint.x, g.dockPoint.z).magnitude) + " m/s | " +
                    (g.visibleFromShore ? "evet" : "hayır") + " | " + sefer + " | " + F0(sec));
            }
            res.estimatedTourSeconds = total;
            sb.AppendLine("Köylüler: " + res.rescuableCount + " kurtarılacak, " + res.groupCount + " grup (kıyıdan görünür " + res.visibleGroups + "), dekor " + res.decorCount +
                          "; nokta kaynağı " + plan.layout.describe);
            sb.AppendLine("Arkadaşın figürleri: " + removeLine + "; kurulumdan sonra sahnede figür " + res.friendPeopleLeft + ", PeopleAnimator " + animatorsLeft);
            sb.AppendLine("Köylü kökleri özeti: " + (res.rescuableCount + res.decorCount) + " kök, konum+yön FNV-1a 0x" + res.villagerHash.ToString("X8", Inv) + " | " +
                          string.Join(" ", roster.groups.SelectMany(g => g.members).Concat(roster.decor).Select(v => F3(v.transform.position.x) + "," + F3(v.transform.position.y) + "," + F3(v.transform.position.z) + "@" + F1(v.transform.eulerAngles.y))));
            sb.AppendLine("Tahmini tam tur: " + F0(total) + " sn (" + F1(total / 60f) + " dk), " + trips + " sefer, kapasite " + slots + ", seyir " + F0(CruiseSpeed) +
                          " m/s; Σ_g [sefer·(2·uzaklık/" + F0(CruiseSpeed) + ") + 0.6k + 2.5 + 0.5k + 3]");
        }
        else
        {
            sb.AppendLine("HATA: köylüler kurulamadı: " + res.failReason + "; " +
                          (res.friendPeopleLeft > 0 && friendRoot != null
                              ? "arkadaşın figürleri silinmedi (açık), görev telsiz yoluna döner (figür kökü '" + friendRoot.name + "', " + res.friendPeopleLeft + " figür, etkin " + friendRoot.activeInHierarchy + ")"
                              : "sahnede arkadaş figürü YOK (figür kökü bulunamadı; önceki başarılı kurulum silmiş olabilir): telsiz yolunda bildirilecek grup kalmaz — " +
                                "köylü prefab'larını düzeltip yeniden kurun ya da haritayı yeniden üretin (Rescue Team > Sel Vadisi > Haritayı Yeniden Üret ve Görevi Kur)"));
        }
        foreach (string w in warnings) sb.AppendLine(w);
        res.report = sb.ToString().Replace("\r\n", "\n");
        EditorSceneManager.MarkSceneDirty(scene);
        return res;
    }

    // ------------------------------------------------------------------ demir

    public static bool HullDepth(Vector3 m, float yawDeg, out float cornerMin, out float propDepth)
    {
        Quaternion rot = Quaternion.Euler(0f, yawDeg, 0f);
        cornerMin = float.PositiveInfinity;
        foreach (float sx in new[] { -0.97f, 0.97f })
            foreach (float sz in new[] { -2.30f, 2.30f })
            {
                Vector3 c = m + rot * new Vector3(sx, 0f, sz);
                cornerMin = Mathf.Min(cornerMin, Valley.Depth(c.x, c.z));
            }
        Vector3 p = m + rot * new Vector3(FloodBoatSpec.PropLocal.x, 0f, FloodBoatSpec.PropLocal.z);
        propDepth = Valley.Depth(p.x, p.z);
        return cornerMin >= 0.80f && propDepth >= 0.90f;
    }

    /// Demir: MooringPoint(1.8); köşe Depth ≥ 0.80 ve pervane ≥ 0.90 değilse offsetX 0.1 adımla en çok MooringMaxOffsetX.
    public static Vector3 FindMooring(out float offsetX, out float cornerMin, out float propDepth, out bool ok)
    {
        Vector3 m = FloodSliceLayout.MooringPoint(FloodSliceLayout.MooringOffsetX);
        offsetX = FloodSliceLayout.MooringOffsetX; cornerMin = 0f; propDepth = 0f; ok = false;
        for (int i = 0; ; i++)
        {
            float off = FloodSliceLayout.MooringOffsetX + 0.1f * i;
            if (off > FloodSliceLayout.MooringMaxOffsetX + 1e-4f) break;
            m = FloodSliceLayout.MooringPoint(off);
            offsetX = off;
            ok = HullDepth(m, FloodSliceLayout.MooringYawDeg, out cornerMin, out propDepth);
            if (ok) break;
        }
        return m;
    }

    // ------------------------------------------------------------------ köylüler

    /// 12 prefab: FloodVillager + Model altında ≥ 5 SkinnedMeshRenderer, hepsi mesh'li. Sorun yoksa null.
    private static string CheckPrefabs(Dictionary<string, GameObject> prefabs)
    {
        for (int i = 0; i < FloodSliceLayout.VillagerVariantCount; i++)
        {
            string variant = FloodSliceLayout.VillagerVariant(i);
            string path = FloodSliceLayout.VillagerPrefabPath(variant);
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefab == null) return "yüklenemedi: " + path;
            var v = prefab.GetComponent<FloodVillager>();
            if (v == null) return "FloodVillager yok: " + path;
            Transform model = v.model != null ? v.model : prefab.transform.Find("Model");
            if (model == null) return "Model yok: " + path;
            var smrs = model.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            if (smrs.Length < 5) return "SkinnedMeshRenderer " + smrs.Length + " < 5: " + path;
            foreach (var s in smrs)
                if (s.sharedMesh == null || s.sharedMesh.vertexCount <= 0) return "mesh'siz SkinnedMeshRenderer '" + s.name + "': " + path;
            prefabs[variant] = prefab;
        }
        return null;
    }

    private static FloodVillager Spawn(GameObject prefab, Scene scene, Transform parent, FloodVillagerPlacer.Spot spot, int groupKey, string spotLabel, bool decor)
    {
        var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
        go.transform.SetParent(parent, false);
        go.transform.SetPositionAndRotation(spot.position, Quaternion.Euler(0f, spot.yawDeg, 0f));
        var v = go.GetComponent<FloodVillager>();
        v.groupKey = groupKey;
        v.spotLabel = spotLabel;
        v.decor = decor;
        PrefabUtility.RecordPrefabInstancePropertyModifications(v);
        PrefabUtility.RecordPrefabInstancePropertyModifications(go.transform);
        return v;
    }

    /// Arkadaşın figürlerini sahneden siler: sahnedeki her PeopleAnimator için sözleşmedeki adı taşıyan kök nesne bütünüyle (figürler,
    /// oturaklar, eşyalar), başka adlı kökte yalnız kişi kökleri ve bileşen. Dönüş: rapor metni (silinen sayılar; sahnede Renderer / Animator önce → sonra).
    private static string RemoveFriendPeople(Scene scene, out int removedFigures)
    {
        removedFigures = 0;
        Count(scene, out int r0, out int smr0, out int an0, out int tf0);
        int partial = 0; var names = new List<string>();
        foreach (var a in Object.FindObjectsByType<PeopleAnimator>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (a == null || a.gameObject.scene != scene) continue;
            if (a.people != null) foreach (var p in a.people) if (p != null && p.root != null) removedFigures++;
            names.Add("'" + a.name + "'");
            if (a.name == FloodSliceLayout.FriendPeopleRootName) Object.DestroyImmediate(a.gameObject);
            else
            {
                if (a.people != null) foreach (var p in a.people) if (p != null && p.root != null) Object.DestroyImmediate(p.root.gameObject);
                Object.DestroyImmediate(a);
                partial++;
            }
        }
        Count(scene, out int r1, out int smr1, out int an1, out int tf1);
        return removedFigures + " figür SİLİNDİ (kök " + string.Join(", ", names) + (partial > 0 ? "; " + partial + " kökte yalnız kişiler ve bileşen silindi (ad sözleşmedeki değil)" : "") +
               "); sahnede Renderer " + r0 + " → " + r1 + ", bunların SkinnedMeshRenderer'ı " + smr0 + " → " + smr1 + ", Animator " + an0 + " → " + an1 + ", Transform " + tf0 + " → " + tf1;
    }

    private static void Count(Scene scene, out int renderers, out int skinned, out int animators, out int transforms)
    {
        renderers = skinned = animators = transforms = 0;
        foreach (var root in scene.GetRootGameObjects())
        {
            foreach (var r in root.GetComponentsInChildren<Renderer>(true)) { renderers++; if (r is SkinnedMeshRenderer) skinned++; }
            animators += root.GetComponentsInChildren<Animator>(true).Length;
            transforms += root.GetComponentsInChildren<Transform>(true).Length;
        }
    }

    /// Köylü köklerinin konum (x, y, z) ve dünya yönü (quaternion) float bitlerinin FNV-1a özeti (gruplar sırayla, sonra dekor).
    public static uint VillagerHash(FloodVillagerRoster roster)
    {
        uint h = 2166136261u;
        void Mix(float f) { foreach (byte b in System.BitConverter.GetBytes(f)) { h ^= b; h *= 16777619u; } }
        foreach (var v in roster.groups.SelectMany(g => g.members).Concat(roster.decor))
        {
            if (v == null) { Mix(float.NaN); continue; }
            Vector3 p = v.transform.position; Quaternion q = v.transform.rotation;
            Mix(p.x); Mix(p.y); Mix(p.z); Mix(q.x); Mix(q.y); Mix(q.z); Mix(q.w);
        }
        return h;
    }

    private static bool NearDecor(FloodVillagerRoster roster, Vector3 p, float min)
    {
        if (roster == null) return false;
        foreach (var d in roster.decor)
            if (d != null && HDist(d.transform.position, p) < min) return true;
        return false;
    }

    // ------------------------------------------------------------------ yardımcılar

    private static bool GroundY(Vector3 p, out float y)
    {
        y = p.y;
        float bd = float.PositiveInfinity;
        foreach (var h in Physics.RaycastAll(p + Vector3.up * 1.5f, Vector3.down, 3f, ~0, QueryTriggerInteraction.Ignore))
        {
            bool arazi = false;
            for (var t = h.collider.transform; t != null; t = t.parent)
                if (t.name.StartsWith("Arazi", System.StringComparison.Ordinal)) { arazi = true; break; }
            if (arazi && h.distance < bd) { bd = h.distance; y = h.point.y; }
        }
        return bd < float.PositiveInfinity;
    }

    private static Material MarkerMaterial()
    {
        var mat = AssetDatabase.LoadAssetAtPath<Material>(MarkerMaterialPath);
        if (mat == null)
        {
            string dir = Path.GetDirectoryName(MarkerMaterialPath).Replace('\\', '/');
            if (!AssetDatabase.IsValidFolder(dir)) AssetDatabase.CreateFolder(Path.GetDirectoryName(dir).Replace('\\', '/'), Path.GetFileName(dir));
            mat = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            AssetDatabase.CreateAsset(mat, MarkerMaterialPath);
        }
        var blue = new Color(0.15f, 0.55f, 1.0f);
        mat.SetColor("_BaseColor", blue);
        mat.EnableKeyword("_EMISSION");
        mat.SetColor("_EmissionColor", blue * 3f);
        mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
        EditorUtility.SetDirty(mat);
        AssetDatabase.SaveAssetIfDirty(mat);
        return mat;
    }

    public static GameObject FindInScene(Scene scene, string name)
    {
        foreach (var root in scene.GetRootGameObjects())
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
                if (t.name == name) return t.gameObject;
        return null;
    }

    private static float HDist(Vector3 a, Vector3 b) { float dx = a.x - b.x, dz = a.z - b.z; return Mathf.Sqrt(dx * dx + dz * dz); }
    private static string F0(float v) { return v.ToString("F0", Inv); }
    private static string F1(float v) { return v.ToString("F1", Inv); }
    private static string F2(float v) { return v.ToString("F2", Inv); }
    private static string F3(float v) { return v.ToString("F3", Inv); }
    private static string V(Vector3 v) { return "(" + F2(v.x) + ", " + F2(v.y) + ", " + F2(v.z) + ")"; }
}
