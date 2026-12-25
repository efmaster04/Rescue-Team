using UnityEngine;

namespace RescueHazards
{
    // Bir yangın düğümünün söndürme hedefi. FireSimRunner ekler; collider'ı yoktur (kamera engeli sayılmasın).
    public class FireNodeTarget : MonoBehaviour, ISuppressible
    {
        private FireSimRunner runner;
        private int index;

        public Vector3 Center => transform.position + Vector3.up * 0.6f; // alevin gövdesi
        public bool IsBurning => runner != null && runner.Sim != null && runner.Sim.State(index) == FireState.Burning;

        private void OnEnable() => SuppressionTargets.Add(this);
        private void OnDisable() => SuppressionTargets.Remove(this);

        public void Bind(FireSimRunner owner, int nodeIndex)
        {
            runner = owner;
            index = nodeIndex;
            SuppressionTargets.Add(this); // editör testlerinde OnEnable çalışmaz
        }

        public void Suppress(float dose)
        {
            if (runner != null && runner.Sim != null) runner.Sim.Suppress(index, dose);
        }
    }
}
