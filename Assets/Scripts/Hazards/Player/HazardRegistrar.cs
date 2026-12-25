using System.Collections.Generic;
using UnityEngine;

namespace RescueHazards
{
    // Altındaki bütün hasar hacimlerini ve kuvvet alanlarını kaydeder. Bölüm köküne bir tane eklenir.
    // Start'ı geç çalışır: FireSimRunner duman hacmini kendi Start'ında oluşturur.
    [DefaultExecutionOrder(100)]
    public sealed class HazardRegistrar : MonoBehaviour
    {
        private readonly List<IHazardVolume> volumes = new List<IHazardVolume>();
        private readonly List<IForceField> fields = new List<IForceField>();
        private bool started;

        private void OnEnable() { if (started) Refresh(); }

        private void Start()
        {
            started = true;
            Refresh();
        }

        private void OnDisable() => Clear();

        // Oyun sırasında alta yeni nesne eklenirse çağrılır
        public void Refresh()
        {
            Clear();
            GetComponentsInChildren(true, volumes);
            GetComponentsInChildren(true, fields);
            foreach (var v in volumes) HazardVolumes.Add(v);
            foreach (var f in fields) ForceFields.Add(f);
        }

        private void Clear()
        {
            foreach (var v in volumes) HazardVolumes.Remove(v);
            foreach (var f in fields) ForceFields.Remove(f);
            volumes.Clear();
            fields.Clear();
        }
    }
}
