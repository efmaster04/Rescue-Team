// Assets/Scripts/Flood/FloodContracts.cs  (şef ekler, dalga 0; UTF-8, LF)
using SelVadisi;
using UnityEngine;

// Sel ilk dilimi (bot + tek çatı ailesi) ortak sözleşmesi. Paketler yalnız buradaki imzalara ve
// kendi brief'lerindeki "ARAYÜZ" bölümüne güvenir.
// Proje: Enter Play Mode'da domain reload VE sahne reload kapalı (EditorSettings m_EnterPlayModeOptions 3).
//  - Statikler RuntimeInitializeLoadType.SubsystemRegistration'da sıfırlanır.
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
        /// Gösterilecek ipucu ("" = yok). Eylem değil bilgi de olabilir ("Aile bota biniyor…").
        string Hint { get; }
        /// E'nin bir sel eylemine harcandığı son Time.frameCount (-1 = hiç).
        int ConsumedFrame { get; }
    }

    /// Kurtarma sayacı (görev HUD'u, masada bitiş, telsiz akışından hedef ailenin ayıklanması).
    public interface IFloodRescueProgress
    {
        int TargetCount { get; }
        int Delivered { get; }
        int Aboard { get; }
        bool AllDelivered { get; }
        /// Örn. "Çatı · 4 kişi"; hedef yoksa "".
        string TargetLabel { get; }
        /// Hedef ailenin grup anahtarı = PeopleAnimator Person.group (SelVadisiMission grup anahtarıyla aynı). Hedef yoksa int.MinValue.
        int TargetGroupKey { get; }
        /// Hedef aileden en az bir kişi çatıdan ayrıldı (uçuşta, botta ya da indirildi).
        bool TargetTouched { get; }
    }

    public static class FloodLink
    {
        public static IFloodInteraction Interaction;
        public static IFloodRescueProgress Progress;

        public static bool PlayerAboard { get { return Interaction != null && Interaction.PlayerAboard; } }
        /// Bu karede E sel diliminin: görev kendi E'sini (telsiz/masa) kullanmamalı.
        public static bool OwnsInteract
        {
            get { return Interaction != null && (Interaction.PlayerAboard || Interaction.HasAction || Interaction.ConsumedFrame == Time.frameCount); }
        }
        public static bool RescueComplete { get { return Progress != null && Progress.TargetCount > 0 && Progress.AllDelivered; } }
        /// Bu grup bot ile kurtarılmaya başlandı: telsiz akışı onu artık bildirmez.
        public static bool IsRescueGroup(int groupKey)
        {
            return Progress != null && Progress.TargetCount > 0 && Progress.TargetTouched && Progress.TargetGroupKey == groupKey;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() { Interaction = null; Progress = null; }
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

        /// Yolcu yuvaları (kök yerel). 0-1: ön oturak (yüz pruvaya, oturakta oturur), 2-3: pruva zemini (yerde dizlerine sarılı oturur).
        /// Ölçüt: oturakta oturanın ayak ucu z ~1.03; pruva oturanının kalça arkası z ~1.13; pruvada ayak ucu z ~1.78 (iç genişlik ±0.46).
        public static readonly Vector3[] SlotLocal =
        {
            new Vector3(-0.27f, DeckMidY, 0.45f), new Vector3(0.27f, DeckMidY, 0.45f),
            new Vector3(-0.28f, 0.19f, 1.30f), new Vector3(0.28f, 0.19f, 1.30f),
        };
        public static readonly float[] SlotYawDeg = { 0f, 0f, 0f, 0f };
        public static readonly bool[] SlotOnBench = { true, true, false, false };
        /// Person.seatH değeri: oturakta oturak üstü - yuva y (0.292), zeminde 0.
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

    /// Kurtarma alanı (Pad) yerleşimi; Valley analitik olduğu için her makinede aynı sayılar.
    /// Pad bölgesinde (x <= PadEdgeX + 3) zemin gürültüsüz. z = -287'de: derinlik = 0.458 + 0.55 * (x - PadEdgeX); kıyı çizgisi x ~ PadEdgeX - 0.83;
    /// 0.75 m (GuardWater eşiği) x ~ PadEdgeX + 0.53.
    public static class FloodSliceLayout
    {
        public const float MooringOffsetX = 1.8f;     // demir: PadEdgeX + 1.8 (gövde yakın kenarı PadEdgeX + 0.83, köşe derinliği ~0.92 m, pervane ~1.45 m)
        public const float MooringMaxOffsetX = 2.4f;  // kurucu derinlik yetmezse 0.1 m adımla en çok buraya açar
        public const float MooringOffsetZ = -12f;     // Pad merkezine göre
        public const float MooringYawDeg = 0f;        // pruva +z (akıntıya karşı)
        public const float BoardingSpotOffsetX = -1.3f; // biniş/iniş noktası: kuru kıyı (zemin suyun ~0.26 m üstü), gövde kenarına 2.13 m
        public const int DropPointCount = 8;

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

        /// i. indirme noktasının taban konumu (Pad figürlerinden kaçınma kaydırması kurucuda yapılır).
        public static Vector3 DropPointBase(int i)
        {
            float x = Valley.PadEdgeX - 5.5f - 1.2f * (i % 4);
            float z = PadCenterZ + MooringOffsetZ + 2.0f + 1.4f * (i / 4);
            return new Vector3(x, Valley.TerrainHeight(x, z), z);
        }
    }
}
