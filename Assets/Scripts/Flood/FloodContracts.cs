// Assets/Scripts/Flood/FloodContracts.cs  (şef; v2 = köylü karakterleri; UTF-8 BOM'suz, LF)
using System.Collections.Generic;
using SelVadisi;
using UnityEngine;

// Sel ilk dilimi (bot + köylü grupları) ortak sözleşmesi. Paketler yalnız buradaki imzalara ve
// kendi brief'lerindeki "ARAYÜZ" bölümüne güvenir. v2: kurtarılacak kişi karakterden bağımsızdır (IFloodRescuable);
// hiçbir imza arkadaşın prosedürel figürlerine (PeopleAnimator / Person) bağlı değildir.
// Proje: Enter Play Mode'da domain reload VE sahne reload kapalı (EditorSettings m_EnterPlayModeOptions 3).
//  - Statikler RuntimeInitializeLoadType.SubsystemRegistration'da sıfırlanır. İçeriği değiştirilebilir statik dizi yok.
//  - Edit modunda kurulan durum oyuna ve kayda yalnız [SerializeField]/public serileşen alanlarla geçer;
//    Awake/OnEnable bu alanlardan idempotent ilkler (edit modunda Awake'e güvenilmez).
namespace RescueFlood
{
    /// Su örnekleyici. Bot fiziği yalnız bunu görür (Sel haritası ya da test havuzu).
    public interface IFloodWater
    {
        /// Dalga dahil su yüzeyi (dünya y, m). t: saniye (oyunda Time.timeSinceLevelLoad; su shader'ı ve DebrisDrift ile aynı saat).
        float SurfaceY(float x, float z, float t);
        /// Akıntı hızı (m/s): x = dünya +x, y = dünya +z.
        Vector2 Flow(float x, float z);
        /// Dalgasız su yüzeyi eksi zemin (m). Negatif = kuru (Valley.Depth ile aynı tanım).
        float Depth(float x, float z);
    }

    public enum BoatMode { Moored = 0, Driven = 1, Adrift = 2 }

    /// Yolcu yuvası sağlayan gövde: gerçek bot ya da doğrulamadaki kinematik taklit.
    public interface IFloodPassengerHost
    {
        Transform Root { get; }
        int PassengerSlotCount { get; }
        /// i. yuva: kişi kökü buraya yerel sıfır konum ve dönüşle bağlanır (+Z = kişinin önü).
        Transform PassengerSlot(int i);
        /// Sürücü ve yolcular dahil ek yük (kg); gerçek botta Rigidbody kütlesine eklenir, taklitte yalnız saklanır.
        float Payload { get; set; }
    }

    public interface IFloodBoat : IFloodPassengerHost
    {
        Rigidbody Body { get; }
        BoatMode Mode { get; }
        /// Moored iken HoldHere ile sıkı tutuluyor (yükleme/indirme). MoorHere/MoorAt false yapar.
        bool MooringFirm { get; }
        /// Yatay hız büyüklüğü (m/s, dünyaya / yere göre).
        float HorizontalSpeed { get; }
        /// Pruva yönündeki hız (m/s, + = ileri, yere göre).
        float ForwardSpeed { get; }
        float Throttle { get; }
        float Steer { get; }
        /// Pervane noktasının su yüzeyi altındaki derinliği (m). <= 0: pervane sudan çıkmış, itki yok.
        float PropSubmersion { get; }
        /// Demir noktası (dünya) ve başlığı (derece, dünya y). Serileşir.
        Vector3 MooringPoint { get; }
        float MooringYawDeg { get; }
        Transform DriverSeat { get; }
        /// Gövde kutusu, bot kökü yerel çerçevesinde (FloodBoatSpec.HullCenter/HullSize).
        Bounds HullLocalBounds { get; }
        IFloodWater Water { get; }
        /// throttle -1..1 (geri yön reverseFactor ile ölçeklenir), steer -1..1 (+1 = sağa: yukarıdan saat yönü). Yalnız Driven'da etkili.
        void SetControls(float throttle, float steer);
        void SetDriven();
        void SetAdrift();
        /// Şu anki yatay konum ve başlıkta YUMUŞAK demir (bekleme). Gaz/dümen 0.
        void MoorHere();
        /// Şu anki yatay konum ve başlıkta SIKI tutma (yükleme/indirme; 2.6 m/s yan akıntıda <= 1 m). Gaz/dümen 0. Mode = Moored, MooringFirm = true.
        /// Ayrı bir tutma noktası kullanır: MooringPoint / MooringYawDeg (gerçek demir) DEĞİŞMEZ.
        void HoldHere();
        /// Verilen noktada yumuşak demir; uzaktaysa kuvvet sınırlı yayla kayarak gelir (ışınlama yok).
        void MoorAt(Vector3 worldPoint, float yawDeg);
        /// Botu verilen yatay noktaya su üstüne koyar (y = SurfaceY - DesignWaterlineY), hızlar 0, Physics.SyncTransforms. Mode değişmez.
        void PlaceOnWater(Vector3 worldPoint, float yawDeg);
    }

    /// E tuşu hakemi (sel dilimi). SelVadisiMission bunu okur; null ise eski davranış.
    /// Kural: PlayerInteraction'ın o karede bir ipucu/eylemi varsa (CurrentHint dolu) sel dilimi yayaya eylem sunmaz.
    public interface IFloodInteraction
    {
        /// Oyuncu botun sürücü koltuğunda.
        bool PlayerAboard { get; }
        /// Bu karede E bir sel eylemine gidiyor (ipucu bir eylem).
        bool HasAction { get; }
        /// Gösterilecek ipucu ("" = yok). Eylem değil bilgi de olabilir ("Bota biniyorlar…").
        string Hint { get; }
        /// E'nin bir sel eylemine harcandığı son Time.frameCount (-1 = hiç).
        int ConsumedFrame { get; }
    }

    /// Kurtarılacak kişinin aşaması. FloodPassengers çağırır; kişi yalnız kendi alt hiyerarşisini (model, Animator) günceller.
    public enum RescuePose
    {
        Waiting = 0,    // çatıda/balkonda bekliyor (ayakta, ara ara el sallar)
        Transfer = 1,   // yaylı aktarımda (kök dünyada serbest; FloodPassengers taşır)
        Seated = 2,     // bot yuvasında (kök yuvaya yerel sıfırla bağlı)
        Delivered = 3,  // kurtarma alanında, indirme noktasında ayakta bekler
    }

    /// Kurtarılacak kişi (karakterden bağımsız). Kök = ayak tabanı hizası, +Z = kişinin önü.
    public interface IFloodRescuable
    {
        Transform Root { get; }
        /// Grup anahtarı (>= 0). Aynı anahtarlı kişiler tek grup: telsiz bildirimi ve bot hedefi grup bazında.
        int GroupKey { get; }
        /// Yer etiketi: "Çatı" ya da "Balkon" (telsiz ve HUD metinleri).
        string SpotLabel { get; }
        /// Kütle (kg): botta IFloodPassengerHost.Payload'a eklenir, inince çıkarılır.
        float Mass { get; }
        /// Bota alınma sırası (küçük önce; eşitlikte verilen listedeki sıra). Önce alınan önce oturak yuvasına oturur.
        int BoardOrder { get; }
        RescuePose Pose { get; }
        /// Aşama değişimi. Transfer: kök serbest bırakılmadan hemen önce. Seated: kök yuvaya yerel sıfırla bağlandıktan SONRA
        /// (slot = yuva indeksi). Delivered: kök indirme noktasına konduktan SONRA. Seated dışında slot = -1.
        /// Kişi kökün konumuna, dönüşüne ve ebeveynine dokunmaz.
        void SetRescuePose(RescuePose pose, int slot);
    }

    /// Sahnedeki kurtarılacak kişiler (dekor kişiler dahil değil). FloodLink.People üzerinden okunur.
    public interface IFloodRescuableSource
    {
        IReadOnlyList<IFloodRescuable> Rescuables { get; }
    }

    /// Kurtarma sayacı (görev HUD'u, masada bitiş, telsiz akışından bot gruplarının ayıklanması).
    public interface IFloodRescueProgress
    {
        /// Toplam kurtarılacak kişi (dilimde FloodSliceLayout.RescuePeople). 0 = bot kurtarma yok.
        int TargetCount { get; }
        /// Kurtarma alanına indirilen kişi.
        int Delivered { get; }
        /// Botta oturan + aktarımda olan kişi.
        int Aboard { get; }
        /// Delivered >= TargetCount (TargetCount > 0 iken).
        bool AllDelivered { get; }
        /// Sıradaki hedef grup, örn. "Çatı · 3 kişi"; hedef yoksa "".
        string TargetLabel { get; }
        /// Sıradaki hedef grubun anahtarı (IFloodRescuable.GroupKey). Hedef yoksa int.MinValue.
        int TargetGroupKey { get; }
        /// Hedef gruptan en az bir kişi yerinden ayrıldı.
        bool TargetTouched { get; }
        /// Bütün üyeleri kurtarma alanına indirilmiş grup sayısı.
        int GroupsDelivered { get; }
        /// Bu grubun en az bir üyesi yerinden ayrıldı (aktarımda, botta ya da indirildi).
        bool IsGroupTouched(int groupKey);
    }

    public static class FloodLink
    {
        public static IFloodInteraction Interaction;
        public static IFloodRescueProgress Progress;
        /// Köylü kaynağı: FloodVillagerRoster OnEnable'da atar, OnDisable'da (kendisiyse) siler. null: görev eski kaynağa döner.
        public static IFloodRescuableSource People;

        public static bool PlayerAboard { get { return Interaction != null && Interaction.PlayerAboard; } }
        /// Bu karede E sel diliminin: görev kendi E'sini (telsiz/masa) kullanmamalı.
        public static bool OwnsInteract
        {
            get { return Interaction != null && (Interaction.PlayerAboard || Interaction.HasAction || Interaction.ConsumedFrame == Time.frameCount); }
        }
        /// Masada bitirmeye yeter: en az bir grup tamamen kurtarma alanında (kalanlar isteğe bağlı).
        public static bool RescueComplete { get { return Progress != null && Progress.TargetCount > 0 && Progress.GroupsDelivered >= 1; } }
        /// Bu grup bot ile kurtarılmaya başlandı: telsiz akışı onu artık bildirmez.
        public static bool IsRescueGroup(int groupKey)
        {
            return Progress != null && Progress.TargetCount > 0 && Progress.IsGroupTouched(groupKey);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() { Interaction = null; Progress = null; People = null; }
    }

    /// Bot ölçüleri BOT KÖKÜ çerçevesinde: +Z pruva, +Y yukarı, +X sancak; kök = gövde tabanı ortası (FBX KB00 orijini).
    /// Kaynak: KurtarmaBotu.fbx düğüm/köşe ölçümü ve KurtarmaBotu.points.json; Blender (x,y,z) -> bot (y, z, -x).
    public static class FloodBoatSpec
    {
        public const string ModelPath = "Assets/_Project/Art/Models/RescueGear/KurtarmaBotu/KurtarmaBotu.fbx";
        public const string RootName = "SV_KurtarmaBotu";
        public const string VisualName = "Gorsel";
        public const string DriverSeatName = "Bot_SurucuKoltugu";
        public const string SlotPrefix = "Bot_Yolcu_";          // + 0..3
        public const string PropPointName = "Bot_Pervane";
        public const int PassengerSlots = 4;

        // FBX boş düğüm adları (points.json ile birebir)
        public const string FbxTowPoint = "KB_Cekme_Noktasi";       // pruva çekme gözü, Blender (-2.291, 0, 0.412)
        public const string FbxThrustPoint = "KB_Itis_Noktasi";     // pervane, Blender (2.37, 0, -0.20)
        public const string FbxDriverPoint = "KB_Surucu_Noktasi";   // arka oturak üstü ortası, Blender (1.10, 0, 0.42)
        public const string FbxPassengerPoint = "KB_Yolcu_Noktasi"; // ön oturak üstü ortası, Blender (-0.45, 0, 0.42)
        public const string FbxWaterline = "KB_Su_Hatti";           // Blender (0, 0, 0.155)
        public const string FbxSteeringAxis = "KB05_Direksiyon_Ekseni";
        public const string FbxPropellerPrefix = "KB13";            // pervane mesh düğümü (ad bu önekle başlar)
        public const string FbxMotorPrefix = "KB10";                // motor bağlantı braketi (dümende döner)

        public const float DesignWaterlineY = 0.155f;     // KB_Su_Hatti
        public const float HullBottomY = 0f;
        public const float SeatTopY = 0.42f;              // KB03 oturak üstü
        public const float DeckMidY = 0.128f;             // KB02 iç zemin üstü, bot z <= 1.02 (FBX köşe ölçümü)
        public const float DriveSeatedSurface = 0.262f;   // Drive_Seated seat_surface_root_local_z yedeği
        public const float NominalMass = 480f;            // gövde+motor 400 + sürücü 80
        public const float InteriorZMin = -1.80f, InteriorZMax = 1.80f;

        public static readonly Vector3 HullCenter = new Vector3(0f, 0.42f, 0f);
        public static readonly Vector3 HullSize = new Vector3(1.94f, 0.84f, 4.60f);
        /// Sürücü kökü: KB_Surucu_Noktasi (bot z -1.10) üstünde, oturak yüzeyinin DriveSeatedSurface altında (minibüs deseni).
        public static readonly Vector3 DriverSeatLocal = new Vector3(0f, SeatTopY - DriveSeatedSurface, -1.10f);
        public static readonly Vector3 PropLocal = new Vector3(0f, -0.20f, -2.37f);
        public static readonly Vector3 TowLocal = new Vector3(0f, 0.412f, 2.291f);
        public static readonly Vector3 SteeringAxisLocal = new Vector3(0f, 0.887f, -0.535f);

        /// Yolcu yuvaları (kök yerel). 0-1: ön oturak (yüz pruvaya, oturakta oturur), 2-3: pruva zemini (yerde).
        /// Ölçüt: oturakta oturanın ayak ucu z ~1.03; pruva oturanının kalça arkası z ~1.13; pruvada ayak ucu z ~1.78 (iç genişlik ±0.46).
        public static readonly Vector3[] SlotLocal =
        {
            new Vector3(-0.28f, DeckMidY, 0.45f), new Vector3(0.28f, DeckMidY, 0.45f),
            new Vector3(-0.28f, 0.19f, 1.30f), new Vector3(0.28f, 0.19f, 1.30f),
        };
        public static readonly float[] SlotYawDeg = { 0f, 0f, 0f, 0f };
        public static readonly bool[] SlotOnBench = { true, true, false, false };

        /// Kullanılan yuvalar (bit i = yuva i). Köylü oturma ölçümü (FloodVillagerVerify V5/V6) bir yuva türünde tutmazsa
        /// şef o türün iki bitini kapatır (oturak 0b1100, zemin 0b0011: kapasite 2). Kapalı yuvaya kimse oturtulmaz; bot yine
        /// 4 yuva Transform'u üretir. Değişmez sabittir: testler kendi örnek alanıyla (FloodPassengers.slotMaskOverride) daraltır.
        public const int SlotEnabledMask = 0b1111;
        public static bool SlotEnabled(int i) { return SlotEnabledIn(SlotEnabledMask, i); }
        public static bool SlotEnabledIn(int mask, int i) { return i >= 0 && i < PassengerSlots && (mask & (1 << i)) != 0; }
        public static int EnabledSlotCount
        {
            get { int n = 0; for (int i = 0; i < PassengerSlots; i++) if (SlotEnabled(i)) n++; return n; }
        }
        /// Oturak üstünün yuva y'sine göre yüksekliği: oturakta SeatTopY - yuva y (0.292), zeminde 0.
        public static float SlotSeatHeight(int i) { return SlotOnBench[i] ? SeatTopY - SlotLocal[i].y : 0f; }

        /// İç zemin üstü y (bot yerel), merkez hattında, bot z'ye göre (KB02 köşe ölçümü; pruvaya doğru yükselir).
        public static float DeckYAt(float z)
        {
            if (z <= 1.02f) return DeckMidY;
            if (z <= 1.30f) return Mathf.Lerp(DeckMidY, 0.180f, (z - 1.02f) / 0.28f);
            if (z <= 1.52f) return Mathf.Lerp(0.180f, 0.216f, (z - 1.30f) / 0.22f);
            if (z <= 1.70f) return Mathf.Lerp(0.216f, 0.250f, (z - 1.52f) / 0.18f);
            return 0.250f;
        }
        /// İç yarı genişlik (bot yerel |x|, zemin hizasında), bot z'ye göre.
        public static float InteriorHalfWidthAt(float z)
        {
            if (z <= 1.30f) return 0.60f;
            if (z <= 1.52f) return Mathf.Lerp(0.60f, 0.55f, (z - 1.30f) / 0.22f);
            if (z <= 1.70f) return Mathf.Lerp(0.55f, 0.46f, (z - 1.52f) / 0.18f);
            return 0.40f;
        }
    }

    /// Kurtarma alanı (Pad) yerleşimi ve dilim sayıları; Valley analitik olduğu için her makinede aynı sayılar.
    /// Pad bölgesinde (x <= PadEdgeX + 3) zemin gürültüsüz. z = -287'de: derinlik = 0.458 + 0.55 * (x - PadEdgeX); kıyı çizgisi x ~ PadEdgeX - 0.83;
    /// 0.75 m (GuardWater eşiği) x ~ PadEdgeX + 0.53.
    public static class FloodSliceLayout
    {
        public const float MooringOffsetX = 1.8f;     // demir: PadEdgeX + 1.8 (gövde yakın kenarı PadEdgeX + 0.83, köşe derinliği ~0.92 m, pervane ~1.45 m)
        public const float MooringMaxOffsetX = 2.4f;  // kurucu derinlik yetmezse 0.1 m adımla en çok buraya açar
        public const float MooringOffsetZ = -12f;     // Pad merkezine göre
        public const float MooringYawDeg = 0f;        // pruva +z (akıntıya karşı)
        public const float BoardingSpotOffsetX = -1.3f; // biniş/iniş noktası: kuru kıyı (zemin suyun ~0.26 m üstü), gövde kenarına 2.13 m
        /// İndirme noktaları: 6 sütun x 4 sıra; her kurtarılan kendi noktasında kalır (20 <= 24).
        /// Izgara x PadEdgeX-5.5..-11.5, z PadCenterZ-10..-5.8 (-285..-280.8): pompa (PadEdgeX-9, PadCenterZ-4) >= 1.8 m,
        /// ızgaranın x aralığındaki pompa hortumları (z >= PadCenterZ-4.6) >= 1.2 m, koni (PadEdgeX-5.6, PadZ0+15.5) >= 1.5 m (SVBuild.Props RescuePad).
        public const int DropPointCount = 24;
        public const int DropPointColumns = 6;

        // Dilim nesne adları (kurucu, görev ve doğrulamalar ortak kullanır)
        public const string VillagersRootName = "Flood_Koyluler";             // köylüler + FloodVillagerRoster (kurucu sahibi)
        public const string FriendPeopleRootName = "Insanlar (animasyonlu)";  // arkadaşın figür kökü (PeopleAnimator); kurucu yalnız yerleşim başarılıysa sahneden siler

        // Köylüler: 12 varyant, dağıtım sırası (erkek/kadın, genç/yaşlı karışık). FBX SK_Villager_<ad>, prefab Villager_<ad>.
        public const int VillagerVariantCount = 12;
        private static readonly string[] villagerVariants =
            { "Ciftci", "Teyze", "Dede", "Nine", "Balikci", "GencKadin", "Esnaf", "Anne", "GencErkek", "Ogrenci", "Muhtar", "Komsu" };
        public static string VillagerVariant(int i) { return villagerVariants[((i % VillagerVariantCount) + VillagerVariantCount) % VillagerVariantCount]; }
        public const string VillagerPrefabFolder = "Assets/Prefabs/Flood/";
        public static string VillagerPrefabPath(string variant) { return VillagerPrefabFolder + "Villager_" + variant + ".prefab"; }

        // Dilim sayıları
        public const int RescuePeople = 20;
        public const int RescueGroupsMin = 6, RescueGroupsMax = 7;   // hedef aralık
        public const int RescueGroupsWarnMax = 10;                   // 8..10: UYARI ile kabul; < 6 ya da > 10: FAIL
        public const int GroupSizeMin = 2, GroupSizeMax = 4;
        public const int DecorPeopleMin = 5, DecorPeopleMax = 6;
        public const float SpotMinSpacing = 0.7f;    // aynı gruptaki köylü kökleri arası en küçük yatay uzaklık (m)
        public const float DecorMinSpacing = 0.8f;   // dekor köylü kökleri arası en küçük yatay uzaklık (m)
        public const float DockDistanceMax = 400f;   // yanaşma noktasının demire en büyük yatay uzaklığı (m)
        /// Telsizle bildirilmesi gereken grup sayısı (görev; 6-8 grupta 2, 9-10 grupta 3).
        public static int RequiredReports(int groupCount) { return Mathf.Clamp(groupCount / 3, 2, 4); }
        /// Kıyıdan (bildirme menzilinde) görülebilmesi gereken en az grup: gerekenin iki katı (SelVadisiVerify kuralı).
        public static int VisibleGroupsMin(int groupCount) { return 2 * RequiredReports(groupCount); }

        public static float PadCenterZ { get { return (Valley.PadZ0 + Valley.PadZ1) * 0.5f; } }

        public static Vector3 MooringPoint(float offsetX = MooringOffsetX)
        {
            float x = Valley.PadEdgeX + offsetX, z = PadCenterZ + MooringOffsetZ;
            return new Vector3(x, Valley.WaterLevel(z), z);
        }

        public static Vector3 BoardingSpot()
        {
            float x = Valley.PadEdgeX + BoardingSpotOffsetX, z = PadCenterZ + MooringOffsetZ;
            return new Vector3(x, Valley.TerrainHeight(x, z), z);
        }

        /// i. indirme noktasının taban konumu (0 <= i < DropPointCount; dekor köylülerden kaçınma kaydırması kurucuda yapılır).
        public static Vector3 DropPointBase(int i)
        {
            float x = Valley.PadEdgeX - 5.5f - 1.2f * (i % DropPointColumns);
            float z = PadCenterZ + MooringOffsetZ + 2.0f + 1.4f * (i / DropPointColumns);
            return new Vector3(x, Valley.TerrainHeight(x, z), z);
        }
    }
}
