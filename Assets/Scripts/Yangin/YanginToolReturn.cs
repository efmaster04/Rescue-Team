using System.Collections.Generic;
using RescueHazards;
using UnityEngine;

// Düşen oyuncunun tüpü alevin içinde kalmasın: oyuncu başka yerde yeniden doğunca elindeki tüp yanına gelir.
// Arkadaşı olduğu yerde kaldırırsa tüp zaten yakındadır, yerinden oynamaz. Tüpü bu arada başkası aldıysa ondadır.
[DefaultExecutionOrder(50)]
public sealed class YanginToolReturn : MonoBehaviour
{
    [Tooltip("Tüp, kalkan oyuncudan bundan uzaktaysa (m) yanına taşınır.")]
    public float farDistance = 4f;
    public float besideDistance = 0.8f;

    private sealed class Held { public Extinguisher Tool; public bool Fell; }
    private readonly Dictionary<ThirdPersonPlayer, Held> last = new Dictionary<ThirdPersonPlayer, Held>();

    private void Update()
    {
        foreach (var health in PlayerHealth.All)
        {
            var player = health != null ? health.player : null;
            if (player == null) continue;
            if (player.HeldTool is Extinguisher tool)
            {
                if (!last.TryGetValue(player, out var now)) last[player] = now = new Held();
                now.Tool = tool;
                now.Fell = false;
            }
            else if (last.TryGetValue(player, out var held))
            {
                if (player.IsDown) { held.Fell = true; continue; }
                last.Remove(player);
                if (held.Fell) BringBeside(held.Tool, player);
            }
        }
    }

    private void BringBeside(Extinguisher tool, ThirdPersonPlayer player)
    {
        if (tool == null || tool.Holder != null || tool.IsFlying) return;
        Transform p = player.transform;
        if (Vector3.Distance(tool.transform.position, p.position) < farDistance) return;
        Vector3 at = p.position + (p.right + p.forward).normalized * besideDistance;
        if (!GroundProbe.Find(at + Vector3.up, 3f, out RaycastHit ground)) return;
        tool.transform.SetPositionAndRotation(ground.point, Quaternion.LookRotation(p.forward, Vector3.up));
    }
}
