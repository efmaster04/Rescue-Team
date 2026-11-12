using UnityEngine;
using UnityEngine.InputSystem;

namespace RescueFlood
{
    /// E tuşu hakemi (sel dilimi): bin / bota al / indir / in. E'yi herkesten önce okur (−60); görev FloodLink.OwnsInteract ile susar.
    /// Botta öncelik: indir > bota al > in. Aktarım sürerken eylem yok, yalnız bilgi ipucu.
    /// Statik alan yok; referanslar serileşir, çalışma durumu OnEnable'da sıfırlanır.
    [DefaultExecutionOrder(-60)]
    public sealed class FloodInteraction : MonoBehaviour, IFloodInteraction
    {
        public enum FloodAction { None, Board, Load, Unload, Exit }

        public FloodRescueDirector director;
        public FloodBoatSeat seat;
        public PlayerInteraction playerInteraction;

        public bool PlayerAboard { get { return seat != null && seat.PlayerAboard; } }
        public bool HasAction { get { return Current != FloodAction.None; } }
        public string Hint { get; private set; } = "";
        public int ConsumedFrame { get; private set; } = -1;
        public FloodAction Current { get; private set; }

        private InputAction interact;
        private bool testPress;

        /// Bir sonraki Update'te E basılmış sayılır.
        public void PressForTest() { testPress = true; }

        private void OnEnable()
        {
            Hint = "";
            ConsumedFrame = -1;
            Current = FloodAction.None;
            testPress = false;
            if (interact == null) interact = new InputAction("FloodInteract", InputActionType.Button, "<Keyboard>/e");
            interact.Enable();
            FloodLink.Interaction = this;
        }

        private void OnDisable()
        {
            if (interact != null) interact.Disable();
            if (ReferenceEquals(FloodLink.Interaction, this)) FloodLink.Interaction = null;
        }

        private void OnDestroy()
        {
            if (interact != null) interact.Dispose();
            interact = null;
        }

        private void Update()
        {
            bool pressed = testPress || (interact != null && interact.WasPressedThisFrame());
            testPress = false;
            Current = FloodAction.None;
            Hint = "";
            if (seat == null) return;

            if (seat.PlayerAboard)
            {
                bool busy = director != null && director.Busy;
                if (busy) Hint = director.Unloading ? FloodRescueDirector.HintUnloading : FloodRescueDirector.HintLoading;
                else if (director != null && director.CanUnload(out int unload))
                {
                    Current = FloodAction.Unload;
                    Hint = FloodRescueDirector.HintUnloadPrefix + unload + " kişi)";
                }
                else if (director != null && director.CanLoad(out int load))
                {
                    Current = FloodAction.Load;
                    Hint = FloodRescueDirector.HintLoadPrefix + load + " kişi)";
                }
                else if (seat.CanExit(out _))
                {
                    Current = FloodAction.Exit;
                    Hint = FloodRescueDirector.HintExit;
                }
                else if (director != null) Hint = director.DockGuideHint();   // bilgi: "Mavi şamandıraya yanaş (12 m)" / "Yavaşla"

                if (!pressed) return;
                switch (Current)
                {
                    case FloodAction.Unload: director.TryUnload(); ConsumedFrame = Time.frameCount; break;
                    case FloodAction.Load: director.TryLoad(); ConsumedFrame = Time.frameCount; break;
                    case FloodAction.Exit: seat.TryExit(); ConsumedFrame = Time.frameCount; break;
                    default:
                        // eylem yokken E: koltuk nedenini bildirir ("Bot durmadan inilmez" / "Burada inilemez")
                        if (!busy) seat.TryExit();
                        break;
                }
                return;
            }

            // yaya: PlayerInteraction'ın ipucu/eylemi varsa sel dilimi eylem sunmaz (sözleşme kuralı)
            if (playerInteraction != null && playerInteraction.isActiveAndEnabled && !string.IsNullOrEmpty(playerInteraction.CurrentHint)) return;
            if (!seat.CanBoard()) return;
            Current = FloodAction.Board;
            Hint = FloodRescueDirector.HintBoard;
            if (pressed)
            {
                // Bilinen sınır: PlayerInteraction.CurrentHint burada (−60) bir önceki karenin değeridir (PlayerInteraction ipucunu kendi
                // Update'inde hesaplar; yan etkisiz bir sorgusu yok). Oyuncu aynı karede başka bir etkileşilebilirin menziline girip E'ye
                // basarsa biniş öne geçer. Binişi LateUpdate'e ertelemek E'yi PlayerInputReader'a kaçırır (G3 kuralını bozar): Player
                // tarafında açık bir "Refresh()" gerekir (N5 raporu: SÖZLEŞME ÖNERİSİ).
                seat.TryBoard();
                ConsumedFrame = Time.frameCount;
            }
        }
    }
}
