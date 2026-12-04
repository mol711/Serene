using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

internal sealed class FurnitureOutline
{
    private readonly List<GameObject> objects = new List<GameObject>();
    private Material material;

    public void Show(EditableFurniture furniture)
    {
        Shader shader = Resources.Load<Shader>("FurnitureOutline");
        if (shader == null || !shader.isSupported) return;
        material = new Material(shader) { hideFlags = HideFlags.DontSave };
        // Take a snapshot before adding renderers below the selected object.
        foreach (Renderer source in furniture.GetComponentsInChildren<Renderer>(true))
        {
            Mesh mesh = null;
            SkinnedMeshRenderer skin = source as SkinnedMeshRenderer;
            if (skin != null) mesh = skin.sharedMesh;
            else if (source is MeshRenderer)
            {
                MeshFilter filter = source.GetComponent<MeshFilter>();
                if (filter != null) mesh = filter.sharedMesh;
            }
            if (mesh == null) continue;

            GameObject obj = new GameObject("SelectionOutline")
            {
                hideFlags = HideFlags.DontSave,
                layer = source.gameObject.layer
            };
            obj.transform.SetParent(source.transform, false);
            objects.Add(obj);
            Renderer target;
            if (skin != null)
            {
                SkinnedMeshRenderer copy = obj.AddComponent<SkinnedMeshRenderer>();
                copy.sharedMesh = mesh;
                copy.bones = skin.bones;
                copy.rootBone = skin.rootBone;
                copy.localBounds = skin.localBounds;
                for (int i = 0; i < mesh.blendShapeCount; i++)
                    copy.SetBlendShapeWeight(i, skin.GetBlendShapeWeight(i));
                target = copy;
            }
            else
            {
                obj.AddComponent<MeshFilter>().sharedMesh = mesh;
                target = obj.AddComponent<MeshRenderer>();
            }
            Material[] slots = new Material[mesh.subMeshCount];
            for (int i = 0; i < slots.Length; i++) slots[i] = material;
            target.sharedMaterials = slots;
            target.enabled = source.enabled;
            target.shadowCastingMode = ShadowCastingMode.Off;
            target.receiveShadows = false;
            target.lightProbeUsage = LightProbeUsage.Off;
            target.reflectionProbeUsage = ReflectionProbeUsage.Off;
        }
    }

    public void Clear()
    {
        foreach (GameObject obj in objects)
        {
            if (obj == null) continue;
            obj.SetActive(false);
            obj.transform.SetParent(null, false);
            Object.Destroy(obj);
        }
        objects.Clear();
        if (material != null) Object.Destroy(material);
        material = null;
    }
}
