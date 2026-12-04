using System;
using UnityEngine;

internal enum FurnitureFunction
{
    None = 0,
    StatusDisplay = 1
}

[Serializable]
internal struct StatusDisplayAdjustment
{
    public Vector3 offset;
    public Vector3 angles;
    public float sizeOffset;

    public bool IsDefault => offset.Equals(Vector3.zero) && angles.Equals(Vector3.zero) && sizeOffset == 0f;
    public bool IsValid => IsFinite(offset) && IsFinite(angles) && sizeOffset >= -0.9f && sizeOffset <= 3f;

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.x) && float.IsFinite(value.y) && float.IsFinite(value.z);
}

public class EditableFurniture : MonoBehaviour
{
    [SerializeField] private string furnitureId = "";

    public string FurnitureId => furnitureId;

    [SerializeField] private string modelId = "";

    public string ModelId => modelId;
    private FurnitureFunction function;
    private StatusDisplayAdjustment displayAdjustment;
    internal StatusDisplayAdjustment DisplayAdjustment
    {
        get => displayAdjustment;
        set
        {
            displayAdjustment = value;
            if (TryGetComponent(out FurnitureStatusDisplay display)) display.ApplyAdjustment(value);
        }
    }
    internal FurnitureFunction Function
    {
        get => function;
        set
        {
            function = value;
            if (TryGetComponent(out FurnitureStatusDisplay display))
            {
                display.Show(value == FurnitureFunction.StatusDisplay);
                display.ApplyAdjustment(displayAdjustment);
            }
        }
    }

    public void InitializeIdentity(string id, string prefabModelId)
    {
        furnitureId = id;
        modelId = prefabModelId;
        Function = FurnitureFunction.None;
        DisplayAdjustment = default;
    }
}
