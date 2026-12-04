using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

internal sealed class CharacterNavigation
{
    private readonly Transform roomGeometry;
    private readonly Transform[] floors;
    private readonly string fallbackPrefix;

    public CharacterNavigation(Transform roomGeometry, Transform[] floors, string fallbackPrefix)
    {
        this.roomGeometry = roomGeometry;
        this.floors = floors ?? Array.Empty<Transform>();
        this.fallbackPrefix = fallbackPrefix;
    }

    private bool IsWalkable(Transform renderer, Transform part)
    {
        if (floors.Length == 0)
            return !string.IsNullOrEmpty(fallbackPrefix) && part.name.StartsWith(fallbackPrefix, StringComparison.Ordinal);
        foreach (Transform floor in floors)
            if (floor != null && (renderer == floor || renderer.IsChildOf(floor))) return true;
        return false;
    }

    public bool TryFindPath(Vector3 startPosition, Vector3 destination, IReadOnlyList<EditableFurniture> furniture, out Vector3[] corners)
    {
        corners = null;
        if (roomGeometry == null || NavMesh.GetSettingsCount() == 0) return false;

        var sources = new List<NavMeshBuildSource>();
        Bounds walkBounds = default;
        bool hasFloor = false;
        foreach (Transform part in roomGeometry)
        {
            if (!part.gameObject.activeInHierarchy) continue;
            foreach (MeshRenderer renderer in part.GetComponentsInChildren<MeshRenderer>())
            {
                if (!renderer.enabled) continue;
                Bounds bounds = renderer.bounds;
                if (!IsWalkable(renderer.transform, part))
                {
                    AddObstacle(sources, bounds);
                    continue;
                }

                sources.Add(new NavMeshBuildSource { shape = NavMeshBuildSourceShape.Box,
                    size = bounds.size, transform = Matrix4x4.Translate(bounds.center), area = 0 });
                if (hasFloor) walkBounds.Encapsulate(bounds);
                else walkBounds = bounds;
                hasFloor = true;
            }
        }
        if (!hasFloor) return false;

        Physics.SyncTransforms();
        foreach (EditableFurniture item in furniture)
        {
            if (item == null || !item.gameObject.activeInHierarchy) continue;
            foreach (Collider collider in item.GetComponentsInChildren<Collider>())
            {
                if (collider.enabled && !collider.isTrigger) AddObstacle(sources, collider.bounds);
            }
        }

        walkBounds.Expand(new Vector3(0.2f, 6f, 0.2f));
        NavMeshBuildSettings settings = NavMesh.GetSettingsByIndex(0);
        settings.agentRadius = 0.18f;
        settings.agentHeight = 1.5f;
        settings.agentClimb = 0.1f;
        settings.overrideVoxelSize = true;
        settings.voxelSize = 0.05f;
        NavMeshData data = NavMeshBuilder.BuildNavMeshData(settings, sources, walkBounds, Vector3.zero, Quaternion.identity);
        if (data == null) return false;

        NavMeshDataInstance instance = NavMesh.AddNavMeshData(data);
        try
        {
            var filter = new NavMeshQueryFilter { agentTypeID = settings.agentTypeID, areaMask = 1 };
            var path = new NavMeshPath();
            if (!instance.valid || !NavMesh.SamplePosition(startPosition, out NavMeshHit start, 0.4f, filter) ||
                !NavMesh.SamplePosition(destination, out NavMeshHit end, 0.3f, filter) ||
                !NavMesh.CalculatePath(start.position, end.position, filter, path) || path.status != NavMeshPathStatus.PathComplete)
                return false;

            corners = path.corners;
            return corners.Length > 0;
        }
        finally
        {
            instance.Remove();
            UnityEngine.Object.Destroy(data);
        }
    }

    private static void AddObstacle(List<NavMeshBuildSource> sources, Bounds bounds)
    {
        if (bounds.size.x <= 0f || bounds.size.y <= 0f || bounds.size.z <= 0f) return;
        sources.Add(new NavMeshBuildSource { shape = NavMeshBuildSourceShape.Box,
            size = bounds.size, transform = Matrix4x4.Translate(bounds.center), area = 1 });
    }

}
