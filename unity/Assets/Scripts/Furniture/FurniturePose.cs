using UnityEngine;

internal readonly struct FurniturePose
{
    public readonly Vector3 Position;
    public readonly Quaternion Rotation;
    public readonly Vector3 Scale;

    public FurniturePose(Transform target, Vector3? position = null)
    {
        Position = position ?? target.position;
        Rotation = target.localRotation;
        Scale = target.localScale;
    }

    public bool Matches(FurniturePose other) =>
        Position == other.Position && Rotation == other.Rotation && Scale == other.Scale;

    public void Apply(EditableFurniture furniture)
    {
        if (furniture == null) return;
        Transform target = furniture.transform;
        target.position = Position;
        target.localRotation = Rotation;
        target.localScale = Scale;
    }
}
