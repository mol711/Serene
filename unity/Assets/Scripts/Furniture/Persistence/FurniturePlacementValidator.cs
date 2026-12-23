using System.IO;
using UnityEngine;

internal static class FurniturePlacementValidator
{
    public static void Validate(FurniturePlacement item)
    {
        if (!item.displayAdjustment.IsValid)
            throw new InvalidDataException($"状態表示の調整値が不正です: {item.id}");

        if (item.function is not (FurnitureFunction.None or FurnitureFunction.StatusDisplay))
            throw new InvalidDataException($"家具の機能設定が不正です: {item.id}");

        Vector3 position = item.position;
        Vector3 scale = item.localScale;
        Quaternion rotation = item.localRotation;
        float magnitude = rotation.x * rotation.x + rotation.y * rotation.y +
                          rotation.z * rotation.z + rotation.w * rotation.w;
        if (!IsFinite(position.x) || !IsFinite(position.y) || !IsFinite(position.z) ||
            !IsFinite(scale.x) || !IsFinite(scale.y) || !IsFinite(scale.z) ||
            scale.x <= 0f || scale.y <= 0f || scale.z <= 0f ||
            !IsFinite(magnitude) || magnitude < 0.000001f)
        {
            throw new InvalidDataException($"家具の配置値が不正です: {item.id}");
        }
    }

    private static bool IsFinite(float value) => float.IsFinite(value);
}
