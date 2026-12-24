using UnityEngine;

// Yangın apartmanı sahnesinin veri kapısı: diğer sistemler (yangın, sakinler, görev) işaretlere buradan ulaşır.
// markers Blender koordinatındadır; Unity'ye dönüşüm (x, y, z) -> (-x, z, -y).
public sealed class YanginLevelData : MonoBehaviour
{
    public TextAsset markers;
    public TextAsset meta;
    [Tooltip("FireNode_01…21; her birinde YanginRoomMarker var.")]
    public Transform fireNodesRoot;
    [Tooltip("Resident_01…07; her birinde YanginRoomMarker var.")]
    public Transform residentsRoot;
    [Tooltip("FireStart, VisualFlame_*, Trampoline, PlayerSpawn, DeliveryArea ve araç yerleri.")]
    public Transform markersRoot;
    [Tooltip("Door_F*: menteşe objesi kapalı konumdadır, açıklık altındaki Leaf objesinin yerel Y dönüşüdür.")]
    public Transform doorsRoot;
}
