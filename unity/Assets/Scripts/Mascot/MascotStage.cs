using System.Collections;
using System.Text;
using Serene.Shared.Contract;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// What mascot mode draws: only the character, framed full-body by its own camera on a transparent background.
// The room keeps running (layout, pipe, furniture) but is not drawn; the room camera and screen UI are turned off.
// One camera clears the whole window to transparent; the character camera draws into the character box (viewport)
// with the room's tone mapping, so the colors match the room view.
public sealed class MascotStage : MonoBehaviour
{
    // Layers no scene object uses: the character is moved to one, the mascot's own volume lives on the other.
    public const int CharacterLayer = 31;
    public const int VolumeLayer = 30;
    private const float FieldOfView = 20f;
    private const float FrameMargin = 1.12f;
    private const float ScanInterval = 0.5f;
    private const float FollowSharpness = 6f;
    private const int ReactionExpressionMs = 2500;

    private Camera mascotCamera;
    private Camera clearCamera;
    private Light keyLight;

    // Lighting: the room's lights (sun, lamps) would light the character from places the user cannot see.
    // Mascot mode turns them off and lights the character from the user's side of the screen, a little above
    // and to the left, plus an even ambient light. Shadows are off (there is nothing to fall on).
    private const float KeyLightIntensity = 1.0f;
    private const float KeyLightPitch = 25f;
    private const float KeyLightYaw = 20f;
    private static readonly Color AmbientColor = new Color(0.55f, 0.55f, 0.57f);

    // Where the character stands in mascot mode: far from the room, so nothing of the room reaches it.
    public static readonly Vector3 StagePosition = new Vector3(1000f, 0f, 1000f);
    private CharacterActionController actions;
    private Animator animator;
    private ICharacterExpressionTarget expressions;
    private float nextScan;
    private Vector3 viewDirection;
    private Vector3 smoothedCenter;
    private float smoothedHeight;
    private bool framed;

    public Camera Camera => mascotCamera;

    private void Awake()
    {
        // The default HDR buffer (32-bit R11G11B10) has no alpha: the box would be opaque black.
        // 64-bit keeps alpha. Only this run changes; the asset file is not saved.
        if (GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset urp)
            urp.hdrColorBufferPrecision = HDRColorBufferPrecision._64Bits;

        // Clears everything outside the character box to fully transparent.
        clearCamera = CreateCamera("MascotClearCamera", 99f);
        clearCamera.cullingMask = 0;
        clearCamera.allowHDR = false;
        clearCamera.GetUniversalAdditionalCameraData().renderPostProcessing = false;

        mascotCamera = CreateCamera("MascotCamera", 100f);
        mascotCamera.cullingMask = 1 << CharacterLayer;
        mascotCamera.fieldOfView = FieldOfView;
        mascotCamera.nearClipPlane = 0.05f;
        mascotCamera.farClipPlane = 50f;
        mascotCamera.allowHDR = true;
        UniversalAdditionalCameraData data = mascotCamera.GetUniversalAdditionalCameraData();
        // Tone mapping as in the room; without it the skin is blown out to white.
        // The URP asset keeps the alpha through post-processing (Alpha Processing).
        data.renderPostProcessing = true;
        data.volumeLayerMask = 1 << VolumeLayer;
        data.renderShadows = false;
        data.antialiasing = AntialiasingMode.None;
        CreateToneMappingVolume();
        CreateLighting();
        StartCoroutine(LogDiagnostics());
    }

    private Camera CreateCamera(string name, float depth)
    {
        var cameraObject = new GameObject(name);
        cameraObject.transform.SetParent(transform, false);
        var created = cameraObject.AddComponent<Camera>();
        created.clearFlags = CameraClearFlags.SolidColor;
        created.backgroundColor = new Color(0f, 0f, 0f, 0f);
        created.depth = depth;
        return created;
    }

    // Same tone mapping as the room's SampleSceneProfile (Neutral). Effects that spread light (bloom, flare,
    // vignette, grain, aberration) are forced off: around the character they add color where alpha is 0,
    // and Windows composites that as a glow (a "halo") over the desktop.
    private void CreateToneMappingVolume()
    {
        var volumeObject = new GameObject("MascotVolume") { layer = VolumeLayer };
        volumeObject.transform.SetParent(transform, false);
        Volume volume = volumeObject.AddComponent<Volume>();
        volume.isGlobal = true;
        volume.priority = 1000f;
        VolumeProfile profile = ScriptableObject.CreateInstance<VolumeProfile>();
        Tonemapping tonemapping = profile.Add<Tonemapping>(true);
        tonemapping.mode.Override(TonemappingMode.Neutral);
        profile.Add<Bloom>(true).intensity.Override(0f);
        profile.Add<ScreenSpaceLensFlare>(true).intensity.Override(0f);
        profile.Add<Vignette>(true).intensity.Override(0f);
        profile.Add<FilmGrain>(true).intensity.Override(0f);
        profile.Add<ChromaticAberration>(true).intensity.Override(0f);
        profile.Add<MotionBlur>(true).intensity.Override(0f);
        volume.sharedProfile = profile;
    }

    private void CreateLighting()
    {
        var lightObject = new GameObject("MascotKeyLight");
        lightObject.transform.SetParent(transform, false);
        keyLight = lightObject.AddComponent<Light>();
        keyLight.type = LightType.Directional;
        keyLight.color = Color.white;
        keyLight.intensity = KeyLightIntensity;
        keyLight.shadows = LightShadows.None;
        keyLight.cullingMask = 1 << CharacterLayer;
        RenderSettings.sun = keyLight;
        RenderSettings.ambientMode = AmbientMode.Flat;
        RenderSettings.ambientLight = AmbientColor;
        RenderSettings.ambientIntensity = 1f;
    }

    public void SetViewport(Rect viewport) => mascotCamera.rect = viewport;

    // One log line a few seconds after start: cameras and the alpha of a background and a box pixel.
    private IEnumerator LogDiagnostics()
    {
        yield return new WaitForSecondsRealtime(4f);
        yield return new WaitForEndOfFrame();
        var log = new StringBuilder("[Mascot] diag");
        foreach (Camera c in FindObjectsByType<Camera>(FindObjectsSortMode.None))
            log.Append($" | {c.name} enabled={c.enabled} clear={c.clearFlags} bg={c.backgroundColor} depth={c.depth} rect={c.rect}");
        var probe = new Texture2D(1, 1, TextureFormat.RGBA32, false);
        probe.ReadPixels(new Rect(2, 2, 1, 1), 0, 0, false);
        log.Append($" | corner={probe.GetPixel(0, 0)}");
        UniversalAdditionalCameraData data = mascotCamera.GetUniversalAdditionalCameraData();
        Bloom bloom = data.volumeStack?.GetComponent<Bloom>();
        log.Append($" | volumeMask={data.volumeLayerMask.value} bloom={(bloom != null ? bloom.intensity.value : -1f)}");
        Rect r = mascotCamera.pixelRect;
        probe.ReadPixels(new Rect(r.x + 2, r.y + r.height - 3, 1, 1), 0, 0, false);
        log.Append($" | boxTopLeft={probe.GetPixel(0, 0)} screen={Screen.width}x{Screen.height}");
        Destroy(probe);

        // Glow check: pixels with no alpha but some color show up as light around the character.
        int bw = Mathf.Max(1, (int)r.width), bh = Mathf.Max(1, (int)r.height);
        var area = new Texture2D(bw, bh, TextureFormat.RGBA32, false);
        area.ReadPixels(new Rect(r.x, r.y, bw, bh), 0, 0, false);
        Color32[] pixels = area.GetPixels32();
        // partial: drawn but not opaque, the desktop shows through. brighter: color above alpha, added on top of
        // the desktop as light (seams and edges look white).
        int glow = 0, drawn = 0, partial = 0, brighter = 0;
        foreach (Color32 c in pixels)
        {
            if (c.a > 0) drawn++;
            else if (c.r > 4 || c.g > 4 || c.b > 4) glow++;
            if (c.a > 0 && c.a < 250) partial++;
            if (Mathf.Max(c.r, Mathf.Max(c.g, c.b)) > c.a + 8) brighter++;
        }
        Destroy(area);
        log.Append($" | boxPixels={pixels.Length} drawn={drawn} glow={glow} partial={partial} brighter={brighter}");
        Debug.Log(log.ToString());
    }

    private void Update()
    {
        if (Time.unscaledTime < nextScan) return;
        nextScan = Time.unscaledTime + ScanInterval;
        Scan();
    }

    // The character object is replaced when the model changes, and the room scene can reload: look again.
    private void Scan()
    {
        if (actions == null)
        {
            actions = FindFirstObjectByType<CharacterActionController>();
            animator = actions != null ? actions.GetComponentInChildren<Animator>() : null;
            expressions = null;
            if (actions != null)
                foreach (MonoBehaviour component in actions.GetComponents<MonoBehaviour>())
                    if (component is ICharacterExpressionTarget target) { expressions = target; break; }
            framed = false;
            if (actions != null) { PlaceOnStage(actions.transform); SoftenRimLight(actions.transform); }
        }
        if (actions != null)
        {
            SetLayerRecursively(actions.transform, CharacterLayer);
            HideRoom(actions.transform);
        }

        // Safety net: lights that are still on (a lamp spawned later, or one under a kept object) stay off.
        foreach (Light other in FindObjectsByType<Light>(FindObjectsSortMode.None))
            if (other != keyLight && other.enabled) other.enabled = false;
        if (RenderSettings.sun != keyLight) RenderSettings.sun = keyLight;
        if (RenderSettings.ambientMode != AmbientMode.Flat || RenderSettings.ambientLight != AmbientColor)
        {
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = AmbientColor;
        }

        foreach (Camera other in FindObjectsByType<Camera>(FindObjectsSortMode.None))
            if (other != mascotCamera && other != clearCamera && other.enabled) other.enabled = false;
        foreach (Canvas canvas in FindObjectsByType<Canvas>(FindObjectsSortMode.None))
            if (canvas.isRootCanvas && canvas.renderMode != RenderMode.WorldSpace && canvas.enabled)
                canvas.enabled = false;
    }

    // The VRoid materials (MToon) add a white "rim" matcap along the edges of every part. In the room it blends into
    // the lighting; over the desktop it shows as light lines at the seams between parts. Mascot mode scales it down
    // with a property block per renderer: the material assets stay as they are, and the room view is unchanged.
    private const float RimMatcapScale = 0.25f;
    private static readonly int MatcapColorId = Shader.PropertyToID("_MatcapColor");

    private static float RimScale()
    {
        // Test knob for comparing strengths: SERENE_MASCOT_RIM=0..1.
        string value = System.Environment.GetEnvironmentVariable("SERENE_MASCOT_RIM");
        return float.TryParse(value, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out float parsed) ? Mathf.Clamp01(parsed) : RimMatcapScale;
    }

    private static void SoftenRimLight(Transform character)
    {
        float scale = RimScale();
        int changed = 0;
        var block = new MaterialPropertyBlock();
        foreach (Renderer r in character.GetComponentsInChildren<Renderer>(true))
        {
            Material[] materials = r.sharedMaterials;
            for (int i = 0; i < materials.Length; i++)
            {
                Material m = materials[i];
                if (m == null || !m.HasProperty(MatcapColorId)) continue;
                Color original = m.GetColor(MatcapColorId);
                r.GetPropertyBlock(block, i);
                block.SetColor(MatcapColorId, new Color(original.r * scale, original.g * scale, original.b * scale, original.a));
                r.SetPropertyBlock(block, i);
                changed++;
            }
        }
        Debug.Log($"[Mascot] rim matcap x{scale} on {changed} materials");
    }

    private static void PlaceOnStage(Transform character)
    {
        character.position = StagePosition;
        Debug.Log($"[Mascot] character placed at {StagePosition}");
    }

    // The room is not loaded in mascot mode, but the scene's own room parts (floor, walls, desk, light, volume) exist.
    // Turn off every object that draws, lights or post-processes, except the character, the mascot objects and the
    // objects above them (the room controller and the pipe must keep running).
    private void HideRoom(Transform character)
    {
        foreach (Component part in FindRoomParts())
        {
            if (part == null) continue;
            GameObject go = part.gameObject;
            if (!go.activeSelf) continue;
            Transform t = go.transform;
            if (t.IsChildOf(character) || t.IsChildOf(transform) || character.IsChildOf(t) || transform.IsChildOf(t)) continue;
            if (go.GetComponent<FurnitureEditController>() != null || go.GetComponentInChildren<RuntimePipeClient>(true) != null) continue;
            go.SetActive(false);
        }
    }

    private static System.Collections.Generic.IEnumerable<Component> FindRoomParts()
    {
        foreach (Renderer r in FindObjectsByType<Renderer>(FindObjectsSortMode.None)) yield return r;
        foreach (Light l in FindObjectsByType<Light>(FindObjectsSortMode.None)) yield return l;
        foreach (Volume v in FindObjectsByType<Volume>(FindObjectsSortMode.None)) yield return v;
        foreach (ReflectionProbe p in FindObjectsByType<ReflectionProbe>(FindObjectsSortMode.None)) yield return p;
    }

    private static void SetLayerRecursively(Transform root, int layer)
    {
        if (root.gameObject.layer != layer) root.gameObject.layer = layer;
        for (int i = 0; i < root.childCount; i++) SetLayerRecursively(root.GetChild(i), layer);
    }

    private void LateUpdate()
    {
        if (actions == null) return;
        Transform root = actions.transform;
        Vector3 feet = root.position;
        Transform head = animator != null && animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.Head) : null;
        Transform hips = animator != null && animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.Hips) : null;
        // Top of the head is a little above the head bone.
        float headY = head != null ? head.position.y : feet.y + 1.5f;
        float top = headY + (headY - feet.y) * 0.12f;
        float height = Mathf.Max(0.3f, top - feet.y);
        Vector3 axis = hips != null ? new Vector3(hips.position.x, 0f, hips.position.z) : new Vector3(feet.x, 0f, feet.z);
        Vector3 center = new Vector3(axis.x, feet.y + height * 0.5f, axis.z);

        if (!framed)
        {
            // Look at the character's front once; later turns (gestures) do not swing the camera.
            Vector3 forward = root.forward;
            forward.y = 0f;
            viewDirection = forward.sqrMagnitude > 1e-4f ? forward.normalized : Vector3.forward;
            smoothedCenter = center;
            smoothedHeight = height;
            framed = true;
        }
        else
        {
            float t = 1f - Mathf.Exp(-FollowSharpness * Time.unscaledDeltaTime);
            smoothedCenter = Vector3.Lerp(smoothedCenter, center, t);
            smoothedHeight = Mathf.Lerp(smoothedHeight, height, t);
        }

        float halfFov = mascotCamera.fieldOfView * 0.5f * Mathf.Deg2Rad;
        float distance = smoothedHeight * FrameMargin * 0.5f / Mathf.Tan(halfFov);
        mascotCamera.transform.position = smoothedCenter + viewDirection * distance;
        mascotCamera.transform.rotation = Quaternion.LookRotation(-viewDirection, Vector3.up);
        // From the viewer's side: the light turns with the camera, so it always comes from in front of the screen.
        keyLight.transform.rotation = mascotCamera.transform.rotation * Quaternion.Euler(KeyLightPitch, KeyLightYaw, 0f);
    }

    // Clicking the character: a smile and the next gesture (gestures only start from standing idle).
    public void React()
    {
        if (actions == null) return;
        expressions?.TrySetExpression(Expressions.Happy, ReactionExpressionMs);
        actions.TryPlayNextGesture();
    }
}
