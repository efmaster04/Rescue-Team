using UnityEngine;

// Afet sistemlerinin ortak sözleşmesi. Paketler birbirini değil yalnız bu dosyayı tanır.
// Kural: karar veren hesap saf C# sınıfında ve sabit adımla çalışır, görsel ayrı bileşendir.
// Böylece ileride ağda yalnız host simüle eder. Bu dosyayı yalnız şef değiştirir.
namespace RescueHazards
{
    // Rüzgâr veya akıntı: verilen noktada ortamın hızı (m/sn)
    public interface IForceField
    {
        Vector3 VelocityAt(Vector3 position, float time);
    }

    public enum EnvDamage { Smoke, Fire, Cold, Debris }

    // Duman, alev gibi sürekli hasar veren hacim. head: oyuncunun baş noktası.
    public interface IHazardVolume
    {
        bool Sample(Vector3 head, out EnvDamage kind, out float damagePerSecond);
    }

    // Söndürülebilen hedef (alev noktası). dose: bu karede gelen söndürücü miktarı.
    public interface ISuppressible
    {
        Vector3 Center { get; }
        void Suppress(float dose);
    }

    // Elde tutulan ve kullanılan alet (tüp, hortum ucu)
    public interface IHeldTool : IHeldProp
    {
        bool AllowThrow { get; }
        void Use(bool held, Vector3 origin, Vector3 direction, float dt);
    }

    // Dünyadaki genel etkileşim noktası (kapı, hidrant, vana)
    public interface IWorldInteractable
    {
        bool CanUse(ThirdPersonPlayer player);
        string Hint { get; }
        float HoldSeconds { get; }
        void Use(ThirdPersonPlayer player);
    }

    // Oyuncu hareketini geçici olarak devralan kip (yüzme, savrulma, gerdirme bezi).
    // false dönerse kip biter ve normal hareket sürer.
    public interface IMotionOverride
    {
        bool Step(ThirdPersonPlayer player, Vector2 input, float dt);
    }

    // Bir yangın düğümünün görseli (alev, duman, ışık). Simülasyon bilmez, yalnız değer alır.
    // burn01: alev şiddeti, smoke01: duman yoğunluğu, ikisi de 0…1.
    public interface IFireNodeView
    {
        string NodeId { get; }
        void Apply(float burn01, float smoke01);
    }
}
