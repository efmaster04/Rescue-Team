using System.Collections.Generic;
using System.Globalization;
using System.Text;
using RescueFlood;
using UnityEditor;
using UnityEngine;

/// Kurtarma botunu KurtarmaBotu.fbx'ten kodla kurar (prefab/asset yazmaz, SaveAssets çağırmaz).
public static class FloodBoatFactory
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    public const float MinBowSpan = 4.0f;

    public static FloodBoat Create(Transform parent, Vector3 position, float yawDeg, IFloodWater water = null)
    {
        var root = new GameObject(FloodBoatSpec.RootName);
        root.transform.SetParent(parent, false);
        root.transform.SetPositionAndRotation(position, Quaternion.Euler(0f, yawDeg, 0f));

        root.AddComponent<Rigidbody>();
        var box = root.AddComponent<BoxCollider>();
        box.center = FloodBoatSpec.HullCenter;
        box.size = FloodBoatSpec.HullSize;
        var boat = root.AddComponent<FloodBoat>();

        // görsel: FBX kökünün kendi dönüşü korunur, +Z pruvaya çevrilir
        var model = AssetDatabase.LoadAssetAtPath<GameObject>(FloodBoatSpec.ModelPath);
        Transform visual = null;
        if (model != null)
        {
            var go = (GameObject)PrefabUtility.InstantiatePrefab(model, root.transform);
            go.name = FloodBoatSpec.VisualName;
            visual = go.transform;
            Quaternion fbxRot = visual.localRotation;
            visual.localPosition = Vector3.zero;
            visual.localRotation = Quaternion.Euler(0f, -90f, 0f) * fbxRot;
            visual.localScale = Vector3.one;
            if (BowSpan(root.transform) < MinBowSpan)
            {
                visual.localRotation = Quaternion.Euler(0f, 180f, 0f) * visual.localRotation;
                Debug.LogWarning("FloodBoatFactory: pruva denetimi tutmadı, Gorsel 180° döndürüldü (yeni açıklık " + BowSpan(root.transform).ToString("F3", Inv) + " m)");
            }
        }
        else Debug.LogError("FloodBoatFactory: model yok: " + FloodBoatSpec.ModelPath);

        // koltuk: x/z FBX sürücü noktasından, y sözleşmeden
        Vector3 seatLocal = FloodBoatSpec.DriverSeatLocal;
        var driverPoint = FindExact(visual, FloodBoatSpec.FbxDriverPoint);
        if (driverPoint != null)
        {
            Vector3 dl = root.transform.InverseTransformPoint(driverPoint.position);
            seatLocal = new Vector3(dl.x, FloodBoatSpec.DriverSeatLocal.y, dl.z);
        }
        var seat = Child(root.transform, FloodBoatSpec.DriverSeatName, seatLocal, 0f);
        var slots = new Transform[FloodBoatSpec.PassengerSlots];
        for (int i = 0; i < slots.Length; i++)
            slots[i] = Child(root.transform, FloodBoatSpec.SlotPrefix + i, FloodBoatSpec.SlotLocal[i], FloodBoatSpec.SlotYawDeg[i]);
        var prop = Child(root.transform, FloodBoatSpec.PropPointName, FloodBoatSpec.PropLocal, 0f);

        // görsel bağlar
        Transform kb13 = FindPrefix(visual, FloodBoatSpec.FbxPropellerPrefix);
        Transform kb10 = FindPrefix(visual, FloodBoatSpec.FbxMotorPrefix);
        Transform kb12 = FindPrefix(visual, "KB12");
        Transform wheel = FindExact(visual, FloodBoatSpec.FbxSteeringAxis);
        boat.Bind(seat, prop, slots, kb13, kb10, MotorExtras(kb10, kb12, kb13), wheel);

        boat.EnsureInitialized();
        boat.SetWater(water ?? new ValleyFloodWater());
        boat.Payload = 0f;
        boat.PlaceOnWater(position, yawDeg);
        boat.MoorAt(position, yawDeg);
        return boat;
    }

    /// KB10 dönünce kendiliğinden dönmeyen motor parçaları (KB12 gövde, KB13 pervane).
    private static Transform[] MotorExtras(Transform kb10, Transform kb12, Transform kb13)
    {
        var list = new List<Transform>();
        if (kb10 == null) return list.ToArray();
        if (kb12 != null && !kb12.IsChildOf(kb10) && !kb10.IsChildOf(kb12)) list.Add(kb12);
        bool kb12Turns = kb12 != null && (kb12.IsChildOf(kb10) || list.Contains(kb12));
        if (kb13 != null && !kb13.IsChildOf(kb10) && !kb10.IsChildOf(kb13) && !(kb12Turns && kb13.IsChildOf(kb12))) list.Add(kb13);
        return list.ToArray();
    }

    /// Çekme gözü − itiş noktası, kök pruva ekseninde (m). Model doğru yönlüyse ~4.66.
    public static float BowSpan(Transform root)
    {
        var tow = FindExact(root, FloodBoatSpec.FbxTowPoint);
        var thrust = FindExact(root, FloodBoatSpec.FbxThrustPoint);
        if (tow == null || thrust == null) return float.NaN;
        return Vector3.Dot(tow.position - thrust.position, root.forward);
    }

    public static Transform FindExact(Transform root, string name)
    {
        if (root == null) return null;
        foreach (var t in root.GetComponentsInChildren<Transform>(true))
            if (t.name == name) return t;
        return null;
    }

    public static Transform FindPrefix(Transform root, string prefix)
    {
        if (root == null) return null;
        foreach (var t in root.GetComponentsInChildren<Transform>(true))
            if (t.name.StartsWith(prefix, System.StringComparison.Ordinal)) return t;
        return null;
    }

    private static Transform Child(Transform parent, string name, Vector3 localPos, float yawDeg)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = localPos;
        go.transform.localRotation = Quaternion.Euler(0f, yawDeg, 0f);
        return go.transform;
    }

    private static string PathFrom(Transform root, Transform t)
    {
        if (t == null) return "(yok)";
        var parts = new List<string>();
        for (var c = t; c != null && c != root; c = c.parent) parts.Add(c.name);
        parts.Reverse();
        return string.Join(" / ", parts);
    }

    private static string V(Vector3 v) { return "(" + v.x.ToString("F3", Inv) + ", " + v.y.ToString("F3", Inv) + ", " + v.z.ToString("F3", Inv) + ")"; }

    public static string Describe(FloodBoat boat)
    {
        var sb = new StringBuilder();
        if (boat == null) return "bot yok";
        Transform root = boat.transform;
        Transform visual = root.Find(FloodBoatSpec.VisualName);
        var rb = boat.Body;
        sb.AppendLine("  kök " + root.name + " konum " + V(root.position) + " yaw " + root.eulerAngles.y.ToString("F2", Inv) +
            " | mod " + boat.Mode + (boat.MooringFirm ? " (sıkı)" : "") + " demir " + V(boat.MooringPoint) + " / " + boat.MooringYawDeg.ToString("F2", Inv) + "°");
        if (rb != null)
            sb.AppendLine("  Rigidbody kütle " + rb.mass.ToString("F1", Inv) + " kg, COM " + V(rb.centerOfMass) + ", yük " + boat.Payload.ToString("F1", Inv) + " kg");
        sb.AppendLine("  Gorsel yerel dönüş " + (visual != null ? V(visual.localEulerAngles) : "(yok)") + ", pruva açıklığı (çekme − itiş)·ileri = " + BowSpan(root).ToString("F3", Inv) + " m");
        foreach (string n in new[] { FloodBoatSpec.FbxTowPoint, FloodBoatSpec.FbxThrustPoint, FloodBoatSpec.FbxDriverPoint, FloodBoatSpec.FbxPassengerPoint, FloodBoatSpec.FbxWaterline, FloodBoatSpec.FbxSteeringAxis })
        {
            var t = FindExact(visual, n);
            sb.AppendLine("  " + n + " bot-yerel " + (t != null ? V(root.InverseTransformPoint(t.position)) : "(yok)"));
        }
        Transform kb10 = FindPrefix(visual, FloodBoatSpec.FbxMotorPrefix), kb12 = FindPrefix(visual, "KB12"), kb13 = FindPrefix(visual, FloodBoatSpec.FbxPropellerPrefix);
        sb.AppendLine("  hiyerarşi KB10: " + PathFrom(visual, kb10));
        sb.AppendLine("  hiyerarşi KB12: " + PathFrom(visual, kb12) + (kb12 != null && kb10 != null ? (kb12.IsChildOf(kb10) ? "  [KB10 altında]" : "  [KB10 altında DEĞİL]") : ""));
        sb.AppendLine("  hiyerarşi KB13: " + PathFrom(visual, kb13) + (kb13 != null && kb10 != null ? (kb13.IsChildOf(kb10) ? "  [KB10 altında]" : "  [KB10 altında DEĞİL]") : "") +
            (kb13 != null ? ", mesh " + (kb13.GetComponent<MeshFilter>() != null ? "var" : "yok") : ""));
        var extras = MotorExtras(kb10, kb12, kb13);
        var names = new List<string>();
        foreach (var e in extras) names.Add(e.name);
        sb.AppendLine("  motor görseli: KB10" + (names.Count > 0 ? " + birlikte dönen: " + string.Join(", ", names) : " tek başına (KB12/KB13 altında)"));
        var wheel = FindExact(visual, FloodBoatSpec.FbxSteeringAxis);
        if (wheel != null)
            sb.AppendLine("  direksiyon düğümü: çocuk " + wheel.childCount + ", renderer " + wheel.GetComponentsInChildren<Renderer>(true).Length +
                ", yerel eksenler bot çerçevesinde X" + V(root.InverseTransformDirection(wheel.right)) + " Y" + V(root.InverseTransformDirection(wheel.up)) + " Z" + V(root.InverseTransformDirection(wheel.forward)));
        sb.Append("  collider sayısı (tüm hiyerarşi) " + root.GetComponentsInChildren<Collider>(true).Length + ", renderer " + root.GetComponentsInChildren<Renderer>(true).Length);
        return sb.ToString();
    }
}
