using UnityEngine;

namespace RescueFlood
{
    /// Sel köylüsü: kurtarılacak kişi (IFloodRescuable) ya da Pad dekoru. Patient DEĞİL (Bölüm 1 sistemlerini tetiklemez).
    /// Hiyerarşi: kök (bu bileşen; collider/Rigidbody yok; ayak tabanı y=0) → "Model" (FBX örneği, Animator, ragdoll kemikleri).
    /// Statik alan yok; çalışma durumu OnEnable'da idempotent sıfırlanır (Enter Play Mode'da domain/sahne reload kapalı).
    [DisallowMultipleComponent]
    public sealed class FloodVillager : MonoBehaviour, IFloodRescuable
    {
        public const string ParamPose = "Pose";                         // Animator int
        public const int AnimIdle = 0, AnimWave = 1, AnimBenchSit = 2, AnimFloorSit = 3;
        public const string StateIdle = "Idle", StateWave = "Wave", StateBenchSit = "BenchSit", StateFloorSit = "FloorSit";

        public string variant;                       // "Ciftci" ... (FBX SK_Villager_<variant>)
        public Transform model;                      // "Model" çocuğu
        public Animator animator;                    // Model üzerindeki Animator
        public int groupKey = -1;                    // kurucu yazar (>= 0)
        public string spotLabel = "Çatı";            // "Çatı" | "Balkon"
        public float mass = 70f;
        public int boardOrder = 2;                   // Nine, Dede 0; Teyze, Muhtar 1; diğerleri 2
        public bool decor;                           // Pad dekoru: kurtarılmaz, hep Idle
        public float benchOffsetY = 0.03f;           // oturak yuvasında Model yerel y (kurucu seçilen klibe göre yazar)
        public float floorOffsetY = 0f;              // zemin yuvasında Model yerel y
        public float waveMinSeconds = 4f, waveMaxSeconds = 7f, idleMinSeconds = 2f, idleMaxSeconds = 4f;
        public Rigidbody[] ragdollBodies;            // BuildRagdoll: kinematik, gravity kapalı (bu dilimde açılmaz)
        public Collider[] ragdollColliders;          // kapalı
        public string buildStamp;                    // kurucu yazar: FBX md5 + BuildVersion + klip adları + controller GUID

        // ---- serileşmeyen çalışma durumu (OnEnable sıfırlar) ----
        [System.NonSerialized] RescuePose pose;
        [System.NonSerialized] int slot = -1;
        [System.NonSerialized] int animPose;
        [System.NonSerialized] System.Random rng;
        [System.NonSerialized] float phaseLeft;      // şimdiki Idle/Wave evresinin kalan süresi (sn)
        [System.NonSerialized] float waitingSeconds, waveSeconds;
        [System.NonSerialized] int poseHash;

        // ---- IFloodRescuable ----
        public Transform Root { get { return transform; } }
        public int GroupKey { get { return groupKey; } }
        public string SpotLabel { get { return spotLabel; } }
        public float Mass { get { return mass; } }
        public int BoardOrder { get { return boardOrder; } }
        public RescuePose Pose { get { return pose; } }

        // ---- test/okuma ----
        public int Slot { get { return slot; } }
        public int AnimPose { get { return animPose; } }
        public float WaveFraction { get { return waitingSeconds > 0f ? waveSeconds / waitingSeconds : 0f; } }

        void OnEnable()
        {
            poseHash = Animator.StringToHash(ParamPose);
            int seed = (variant != null ? variant.GetHashCode() : 0) ^ (groupKey * 7919) ^ transform.GetSiblingIndex();
            rng = new System.Random(seed);
            waitingSeconds = 0f;
            waveSeconds = 0f;
            BeginWaiting();
        }

        void Update()
        {
            // Animator, kök yeniden etkinleşince parametrelerini sıfırlayabilir: yazılan değer tutmuyorsa yeniden yaz.
            if (AnimatorReady() && animator.GetInteger(poseHash) != animPose) animator.SetInteger(poseHash, animPose);
            if (pose != RescuePose.Waiting || decor) return;

            float dt = Time.deltaTime;
            waitingSeconds += dt;
            if (animPose == AnimWave) waveSeconds += dt;
            phaseLeft -= dt;
            if (phaseLeft > 0f) return;
            bool toWave = animPose != AnimWave;
            phaseLeft = toWave ? Range(waveMinSeconds, waveMaxSeconds) : Range(idleMinSeconds, idleMaxSeconds);
            SetAnim(toWave ? AnimWave : AnimIdle);
        }

        public void SetRescuePose(RescuePose newPose, int newSlot)
        {
            switch (newPose)
            {
                case RescuePose.Seated:
                {
                    bool valid = newSlot >= 0 && newSlot < FloodBoatSpec.SlotOnBench.Length;
                    bool bench = !valid || FloodBoatSpec.SlotOnBench[newSlot];
                    pose = RescuePose.Seated;
                    slot = valid ? newSlot : -1;
                    SetModelY(bench ? benchOffsetY : floorOffsetY);
                    SetAnim(bench ? AnimBenchSit : AnimFloorSit);
                    break;
                }
                case RescuePose.Waiting:
                    BeginWaiting();
                    break;
                default: // Transfer, Delivered: ayakta, Model kökte
                    pose = newPose;
                    slot = -1;
                    SetModelY(0f);
                    SetAnim(AnimIdle);
                    break;
            }
        }

        void BeginWaiting()
        {
            if (rng == null) rng = new System.Random(0);
            pose = RescuePose.Waiting;
            slot = -1;
            SetModelY(0f);
            if (decor)
            {
                phaseLeft = 0f;
                SetAnim(AnimIdle);
                return;
            }
            bool wave = rng.Next(2) == 1;
            phaseLeft = wave ? Range(waveMinSeconds, waveMaxSeconds) : Range(idleMinSeconds, idleMaxSeconds);
            SetAnim(wave ? AnimWave : AnimIdle);
        }

        float Range(float min, float max)
        {
            if (max < min) max = min;
            return min + (float)rng.NextDouble() * (max - min);
        }

        void SetModelY(float y)
        {
            if (model == null) return;
            model.localPosition = new Vector3(0f, y, 0f);
            model.localRotation = Quaternion.identity;
        }

        void SetAnim(int value)
        {
            animPose = value;
            if (AnimatorReady()) animator.SetInteger(poseHash, value);
        }

        bool AnimatorReady()
        {
            return animator != null && animator.isActiveAndEnabled && animator.runtimeAnimatorController != null;
        }
    }
}
