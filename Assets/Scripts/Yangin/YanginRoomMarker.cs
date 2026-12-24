using System;
using UnityEngine;

// Bir odaya bağlı işaret (yangın düğümü ya da sakin). Değerleri YanginSceneBuilder yazar.
public sealed class YanginRoomMarker : MonoBehaviour
{
    [Serializable]
    public struct Link
    {
        public string node;
        [Tooltip("door, opening ya da stairwell")]
        public string via;
        [Tooltip("via = door ise Doors altındaki kapının adı.")]
        public string door;
    }

    public string id;
    public string room;
    public int floor;
    [Tooltip("Odanın iç hacmi (dünya uzayı, eksenlere paralel).")]
    public Bounds roomBounds;
    [Tooltip("Komşu düğümler; sakinlerde boştur.")]
    public Link[] neighbours = new Link[0];

    private void OnDrawGizmosSelected()
    {
        Gizmos.color = new Color(1f, 0.45f, 0.1f, 0.8f);
        Gizmos.DrawWireCube(roomBounds.center, roomBounds.size);
        Gizmos.DrawSphere(transform.position, 0.1f);
    }
}
