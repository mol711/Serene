using System;
using Serene.Shared.Contract;
using UnityEngine;

// Attaches an open book prop to the humanoid RightHand bone while UpperBodyOverlay is playing Reading_Upper
// with weight > 0.5 (serene-idle-behavior §5, ticket I2). Uses a runtime-built procedural open book by default
// (15 x 21 cm closed, 2 cm thick, wisteria cover, off-white pages) or an optional designer-supplied prefab.
[DisallowMultipleComponent]
public sealed class ReadingProp : MonoBehaviour
{
    public const float VisibilityWeightThreshold = 0.5f;
    public const string BookRootName = "ReadingBookProp";

    // Closed book dimensions (metres): 15 x 21 cm, 2 cm thick.
    public const float ClosedWidthMeters = 0.15f;
    public const float ClosedHeightMeters = 0.21f;
    public const float ClosedThicknessMeters = 0.02f;

    private const float CoverThicknessMeters = 0.0025f;
    private const float PageInsetWidthMeters = 0.005f;
    private const float PageInsetHeightMeters = 0.008f;
    private const float OpenWingAngleDegrees = 22f;

    // Wisteria cover (#8E7CC3) and warm off-white paper (#F6F1E3).
    private static readonly Color DefaultCoverColor = new Color(0x8E / 255f, 0x7C / 255f, 0xC3 / 255f, 1f);
    private static readonly Color DefaultPageColor = new Color(0xF6 / 255f, 0xF1 / 255f, 0xE3 / 255f, 1f);

    [Tooltip("Optional designer-supplied book prefab. When unassigned, a procedural open book is built at runtime.")]
    [SerializeField] private GameObject bookPrefabOverride;

    [Tooltip("Local position offset relative to the humanoid RightHand bone (metres).")]
    [SerializeField] private Vector3 handLocalPosition = new Vector3(0.06f, 0.02f, 0.06f);

    [Tooltip("Local Euler rotation offset relative to the humanoid RightHand bone (degrees).")]
    [SerializeField] private Vector3 handLocalEulerAngles = new Vector3(15f, -90f, -70f);

    private Animator animator;
    private UpperBodyOverlay overlay;
    private AmbientBehavior ambient;
    private GameObject bookInstance;
    private GameObject instantiatedPrefabSource;
    private Material coverMaterial;
    private Material pageMaterial;

    public GameObject BookInstance => bookInstance;
    public bool IsVisible => bookInstance != null && bookInstance.activeSelf;

    public static ReadingProp EnsureOn(GameObject target)
    {
        if (target == null) return null;
        ReadingProp existing = target.GetComponent<ReadingProp>();
        return existing != null ? existing : target.AddComponent<ReadingProp>();
    }

    public static bool ShouldShowBook(bool isOnReadingUpperState, float upperBodyLayerWeight, bool readingActivityActive = true) =>
        readingActivityActive && isOnReadingUpperState && upperBodyLayerWeight > VisibilityWeightThreshold;

    internal void CopyConfigurationFrom(ReadingProp source)
    {
        if (source == null) return;
        bookPrefabOverride = source.bookPrefabOverride;
        handLocalPosition = source.handLocalPosition;
        handLocalEulerAngles = source.handLocalEulerAngles;
    }

    public void HideImmediate()
    {
        SetVisible(false);
    }

    public void SetVisible(bool visible)
    {
        if (bookInstance != null && bookInstance.activeSelf != visible)
            bookInstance.SetActive(visible);
    }

    public bool AttachToRightHand()
    {
        ResolveReferences();
        Transform rightHand = animator != null && animator.isHuman
            ? animator.GetBoneTransform(HumanBodyBones.RightHand)
            : null;
        return AttachToTransform(rightHand);
    }

    public bool AttachToTransform(Transform handBone)
    {
        if (handBone == null)
        {
            SetVisible(false);
            return false;
        }

        if (bookInstance == null || instantiatedPrefabSource != bookPrefabOverride)
        {
            DestroyBookInstance();
            bookInstance = CreateBookInstance();
            instantiatedPrefabSource = bookPrefabOverride;
            if (bookInstance == null) return false;
            bookInstance.SetActive(false);
        }

        if (bookInstance.transform.parent != handBone)
            bookInstance.transform.SetParent(handBone, false);

        bookInstance.transform.localPosition = handLocalPosition;
        bookInstance.transform.localRotation = Quaternion.Euler(handLocalEulerAngles);
        return true;
    }

    private void Awake()
    {
        ResolveReferences();
    }

    private void OnDisable()
    {
        HideImmediate();
    }

    private void OnDestroy()
    {
        DestroyBookInstance();
        DestroyMaterials();
    }

    // Runs in LateUpdate so UpperBodyOverlay.Update has already updated the state and layer weight for this frame.
    private void LateUpdate()
    {
        ResolveReferences();
        bool readingActivityActive = ambient == null ||
            string.Equals(ambient.CurrentActivity, AmbientActivities.Read, StringComparison.Ordinal);
        bool shouldShow = overlay != null &&
            ShouldShowBook(overlay.IsReadingUpperActive, overlay.CurrentWeight, readingActivityActive);

        if (!shouldShow)
        {
            SetVisible(false);
            return;
        }

        if (AttachToRightHand())
            SetVisible(true);
        else
            SetVisible(false);
    }

    private void ResolveReferences()
    {
        if (animator == null)
            animator = GetComponentInChildren<Animator>();

        if (overlay == null || (animator != null && overlay.gameObject != animator.gameObject))
        {
            overlay = animator != null
                ? animator.GetComponent<UpperBodyOverlay>()
                : GetComponentInChildren<UpperBodyOverlay>();
        }

        if (ambient == null)
            ambient = GetComponent<AmbientBehavior>();
    }

    private GameObject CreateBookInstance()
    {
        if (bookPrefabOverride != null)
        {
            GameObject instance = Instantiate(bookPrefabOverride);
            instance.name = BookRootName;
            return instance;
        }

        return BuildProceduralOpenBook();
    }

    private GameObject BuildProceduralOpenBook()
    {
        EnsureMaterials();

        var root = new GameObject(BookRootName);
        float halfSpine = ClosedThicknessMeters * 0.5f;
        float pageThickness = Mathf.Max(0.002f, (ClosedThicknessMeters - 2f * CoverThicknessMeters) * 0.5f);
        float pageWidth = ClosedWidthMeters - PageInsetWidthMeters;
        float pageHeight = ClosedHeightMeters - PageInsetHeightMeters;

        CreateBoxPart(
            "Spine",
            root.transform,
            Vector3.zero,
            new Vector3(ClosedThicknessMeters, CoverThicknessMeters, ClosedHeightMeters),
            coverMaterial);

        BuildWing(
            root.transform,
            namePrefix: "Left",
            sideSign: -1f,
            halfSpine: halfSpine,
            pageThickness: pageThickness,
            pageWidth: pageWidth,
            pageHeight: pageHeight);

        BuildWing(
            root.transform,
            namePrefix: "Right",
            sideSign: 1f,
            halfSpine: halfSpine,
            pageThickness: pageThickness,
            pageWidth: pageWidth,
            pageHeight: pageHeight);

        return root;
    }

    private void BuildWing(
        Transform bookRoot,
        string namePrefix,
        float sideSign,
        float halfSpine,
        float pageThickness,
        float pageWidth,
        float pageHeight)
    {
        var wing = new GameObject(namePrefix + "Wing");
        wing.transform.SetParent(bookRoot, false);
        wing.transform.localPosition = new Vector3(sideSign * halfSpine, 0f, 0f);
        wing.transform.localRotation = Quaternion.Euler(0f, 0f, sideSign * OpenWingAngleDegrees);

        CreateBoxPart(
            namePrefix + "Cover",
            wing.transform,
            new Vector3(sideSign * ClosedWidthMeters * 0.5f, 0f, 0f),
            new Vector3(ClosedWidthMeters, CoverThicknessMeters, ClosedHeightMeters),
            coverMaterial);

        CreateBoxPart(
            namePrefix + "Pages",
            wing.transform,
            new Vector3(sideSign * pageWidth * 0.5f, (CoverThicknessMeters + pageThickness) * 0.5f, 0f),
            new Vector3(pageWidth, pageThickness, pageHeight),
            pageMaterial);
    }

    private static void CreateBoxPart(string partName, Transform parent, Vector3 localPosition, Vector3 localScale, Material material)
    {
        GameObject part = GameObject.CreatePrimitive(PrimitiveType.Cube);
        part.name = partName;
        Collider collider = part.GetComponent<Collider>();
        if (collider != null)
            DestroyObject(collider);

        part.transform.SetParent(parent, false);
        part.transform.localPosition = localPosition;
        part.transform.localRotation = Quaternion.identity;
        part.transform.localScale = localScale;

        if (material != null && part.TryGetComponent(out Renderer renderer))
            renderer.sharedMaterial = material;
    }

    private void EnsureMaterials()
    {
        if (coverMaterial == null)
            coverMaterial = CreateSolidMaterial("ReadingBookCover (Runtime)", DefaultCoverColor, smoothness: 0.2f);
        if (pageMaterial == null)
            pageMaterial = CreateSolidMaterial("ReadingBookPages (Runtime)", DefaultPageColor, smoothness: 0.1f);
    }

    private static Material CreateSolidMaterial(string materialName, Color color, float smoothness)
    {
        Shader shader = Shader.Find("Universal Render Pipeline/Lit")
            ?? Shader.Find("Universal Render Pipeline/Simple Lit")
            ?? Shader.Find("Standard")
            ?? BorrowSceneColorShader();
        if (shader == null) return null;

        var mat = new Material(shader)
        {
            name = materialName,
            hideFlags = HideFlags.DontSave
        };
        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
        if (mat.HasProperty("_Color")) mat.SetColor("_Color", color);
        if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", smoothness);
        if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", smoothness);
        return mat;
    }

    // Shader.Find only finds shaders that are in the player build. If none of the names above are there, borrow the
    // shader of a room renderer that has a colour property (the furniture is always in the build).
    private static Shader BorrowSceneColorShader()
    {
        foreach (MeshRenderer renderer in FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None))
        {
            Material material = renderer != null ? renderer.sharedMaterial : null;
            if (material != null && material.shader != null &&
                (material.HasProperty("_BaseColor") || material.HasProperty("_Color")))
                return material.shader;
        }
        return null;
    }

    private void DestroyBookInstance()
    {
        if (bookInstance != null)
        {
            DestroyObject(bookInstance);
            bookInstance = null;
        }
        instantiatedPrefabSource = null;
    }

    private void DestroyMaterials()
    {
        if (coverMaterial != null)
        {
            DestroyObject(coverMaterial);
            coverMaterial = null;
        }
        if (pageMaterial != null)
        {
            DestroyObject(pageMaterial);
            pageMaterial = null;
        }
    }

    private static void DestroyObject(UnityEngine.Object obj)
    {
        if (obj == null) return;
        if (Application.isPlaying) Destroy(obj);
        else DestroyImmediate(obj);
    }
}
