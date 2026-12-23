using System.Collections.Generic;
using UnityEngine;

// Temporary material copies preserve textures, lighting, transparency and depth tests.
internal sealed class FurnitureSurfaceHighlight
{
    private readonly Dictionary<Renderer, Material[]> originalMaterials = new Dictionary<Renderer, Material[]>();
    private readonly Dictionary<Material, Material> highlightedMaterials = new Dictionary<Material, Material>();
    private EditableFurniture selected;
    private readonly FurnitureOutline outline = new FurnitureOutline();

    public void SetSelection(EditableFurniture furniture)
    {
        if (furniture == null || !furniture.gameObject.activeInHierarchy)
        {
            Clear();
            return;
        }
        if (selected == furniture) return;
        Clear();
        selected = furniture;

        foreach (Renderer renderer in furniture.GetComponentsInChildren<Renderer>(true))
        {
            Material[] originals = renderer.sharedMaterials;
            Material[] highlights = new Material[originals.Length];
            originalMaterials.Add(renderer, originals);
            for (int i = 0; i < originals.Length; i++)
            {
                Material original = originals[i];
                if (original == null) continue;
                if (!highlightedMaterials.TryGetValue(original, out Material highlight))
                {
                    highlight = new Material(original)
                    {
                        name = original.name + " (Selection)",
                        hideFlags = HideFlags.DontSave
                    };
                    // Different importers expose their base tint under different names.
                    string property = highlight.HasProperty("_BaseColor") ? "_BaseColor" :
                        highlight.HasProperty("_Color") ? "_Color" :
                        highlight.HasProperty("_MainColor") ? "_MainColor" : null;
                    if (property != null)
                    {
                        Color color = highlight.GetColor(property);
                        Color tinted = Color.Lerp(color, new Color(0.25f, 0.9f, 1f, color.a), 0.4f);
                        tinted.a = color.a;
                        highlight.SetColor(property, tinted);
                    }
                    highlightedMaterials.Add(original, highlight);
                }
                highlights[i] = highlight;
            }
            renderer.sharedMaterials = highlights;
        }
        outline.Show(furniture);
    }

    public void Clear()
    {
        outline.Clear();
        foreach (KeyValuePair<Renderer, Material[]> entry in originalMaterials)
        {
            if (entry.Key != null) entry.Key.sharedMaterials = entry.Value;
        }
        originalMaterials.Clear();
        foreach (Material material in highlightedMaterials.Values)
        {
            if (material != null) Object.Destroy(material);
        }
        highlightedMaterials.Clear();
        selected = null;
    }
}
