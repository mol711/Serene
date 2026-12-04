using System;
using UnityEngine;

[Serializable]
internal sealed class RoomLayout
{
    public int version;
    public FurniturePlacement[] items;
    public string[] removedInitialIds;
}

[Serializable]
internal sealed class FurniturePlacement
{
    public string id;
    public string modelId;
    public string displayName;
    public Vector3 position;
    public Quaternion localRotation;
    public Vector3 localScale;
    public FurnitureFunction function;
    public StatusDisplayAdjustment displayAdjustment;
}

