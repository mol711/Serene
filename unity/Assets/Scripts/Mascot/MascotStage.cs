using System.Collections;
using System.Text;
using Serene.Mascot;
using Serene.Shared.Contract;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UniVRM10;

// What mascot mode draws: only the character, framed full-body by its own camera on a transparent background.
// The room keeps running (layout, pipe, furniture) but is not drawn; the room camera and screen UI are turned off.
// Mascot mode can end while the renderer keeps running (DisplayModeController destroys this component): everything
// this component turns off or changes in the room is recorded and put back in OnDestroy.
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
    private float standingFullHeight;

    public Camera Camera => mascotCamera;

    // Framing, 0 = full body, 1 = face (MascotWindow sets it from Ctrl + wheel). The framed height follows it smoothly.
    public float Zoom { get; set; }
    // Face framing: from the shoulders to the top of the head.
    private const float FaceBelowNeck = 0.7f;

    // --- What the room had before mascot mode (put back in OnDestroy) ---------------------------------------------
    private readonly System.Collections.Generic.List<Behaviour> turnedOff = new System.Collections.Generic.List<Behaviour>();
    private readonly System.Collections.Generic.Dictionary<Transform, int> originalLayers =
        new System.Collections.Generic.Dictionary<Transform, int>();
    private readonly System.Collections.Generic.List<(Renderer renderer, int index, Color color)> softenedRims =
        new System.Collections.Generic.List<(Renderer, int, Color)>();
    private bool roomPoseSaved;
    private Vector3 roomPosition;
    private Quaternion roomRotation;
    private UniversalRenderPipelineAsset changedPipeline;
    private HDRColorBufferPrecision originalPrecision;
    private Light originalSun;
    private AmbientMode originalAmbientMode;
    private Color originalAmbientLight;
    private float originalAmbientIntensity;
    // Farther than this from the stage: the room (re)placed the character, for example when the layout loaded.
    private const float OffStageDistance = 100f;

    private void Awake()
    {
        originalSun = RenderSettings.sun;
        originalAmbientMode = RenderSettings.ambientMode;
        originalAmbientLight = RenderSettings.ambientLight;
        originalAmbientIntensity = RenderSettings.ambientIntensity;
        // The default HDR buffer (32-bit R11G11B10) has no alpha: the box would be opaque black.
        // 64-bit keeps alpha. Only this run changes; the asset file is not saved.
        if (GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset urp)
        {
            changedPipeline = urp;
            originalPrecision = urp.hdrColorBufferPrecision;
            urp.hdrColorBufferPrecision = HDRColorBufferPrecision._64Bits;
        }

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

    // The box can hang off the screen (below the taskbar): the camera draws only the part on the screen, with the
    // projection of the whole box cut to that part, so nothing is squeezed.
    private Rect fullViewport = new Rect(0f, 0f, 1f, 1f);

    public void SetViewport(Rect full)
    {
        fullViewport = full;
        float x0 = Mathf.Max(0f, full.xMin), y0 = Mathf.Max(0f, full.yMin);
        float x1 = Mathf.Min(1f, full.xMax), y1 = Mathf.Min(1f, full.yMax);
        if (x1 <= x0 || y1 <= y0 || full.width <= 0f || full.height <= 0f) return;
        mascotCamera.rect = Rect.MinMaxRect(x0, y0, x1, y1);
        bool cropped = x0 > full.xMin || y0 > full.yMin || x1 < full.xMax || y1 < full.yMax;
        if (!cropped)
        {
            mascotCamera.ResetProjectionMatrix();
            return;
        }
        float near = mascotCamera.nearClipPlane;
        float t = near * Mathf.Tan(mascotCamera.fieldOfView * 0.5f * Mathf.Deg2Rad);
        float aspect = full.width * Screen.width / Mathf.Max(1f, full.height * Screen.height);
        float r = t * aspect;
        float u0 = (x0 - full.xMin) / full.width, u1 = (x1 - full.xMin) / full.width;
        float v0 = (y0 - full.yMin) / full.height, v1 = (y1 - full.yMin) / full.height;
        mascotCamera.projectionMatrix = Matrix4x4.Frustum(-r + 2f * r * u0, -r + 2f * r * u1,
            -t + 2f * t * v0, -t + 2f * t * v1, near, mascotCamera.farClipPlane);
    }

    // Viewport point of the cropped camera -> fraction of the whole box (0..1, bottom to top).
    private float BoxFractionY(float croppedViewportY)
    {
        Rect shown = mascotCamera.rect;
        float screenY = shown.yMin + croppedViewportY * shown.height;
        return fullViewport.height > 0f ? (screenY - fullViewport.yMin) / fullViewport.height : croppedViewportY;
    }

    // Ctrl + drag offset of the framing in meters (x: right, y: up). Clamped to the body every frame.
    public Vector2 Pan { get; set; }

    public void PanByPixels(int dxPixels, int dyPixels, int boxHeightPixels)
    {
        if (!framed || boxHeightPixels <= 0) return;
        float metersPerPixel = smoothedHeight * FrameMargin / boxHeightPixels;
        // The picture follows the cursor: the camera moves the other way.
        Pan += new Vector2(-dxPixels * metersPerPixel, dyPixels * metersPerPixel);
    }

    // Width / height the box needs for what is drawn now: the bones in the framed height, with room for the hair
    // around the head and for hands, skirt and shoes around the others.
    public float DesiredAspect { get; private set; } = MascotWindowLayout.WidthRatio;
    private const float HeadTopRatio = 0.17f;
    private const float TopMargin = 0.03f;
    private const float HeadRoom = 0.11f;
    private const float LimbRoom = 0.05f;
    private const float SideMargin = 1.12f;
    private static readonly HumanBodyBones[] WidthBones =
    {
        HumanBodyBones.Hips, HumanBodyBones.Chest, HumanBodyBones.Neck,
        HumanBodyBones.LeftShoulder, HumanBodyBones.RightShoulder, HumanBodyBones.LeftUpperArm, HumanBodyBones.RightUpperArm,
        HumanBodyBones.LeftLowerArm, HumanBodyBones.RightLowerArm, HumanBodyBones.LeftHand, HumanBodyBones.RightHand,
        HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.RightLowerLeg,
        HumanBodyBones.LeftFoot, HumanBodyBones.RightFoot,
    };

    private float MeasureAspect(float feetY, float top, float bodyHeight)
    {
        if (animator == null || !animator.isHuman) return MascotWindowLayout.WidthRatio;
        Vector3 c = mascotCamera.transform.position - viewDirection * Vector3.Dot(mascotCamera.transform.position - smoothedCenter, viewDirection);
        Vector3 right = mascotCamera.transform.right;
        float frameHalf = smoothedHeight * FrameMargin * 0.5f;
        float bottomY = c.y - frameHalf, topY = c.y + frameHalf;
        float half = 0f;
        foreach (HumanBodyBones bone in WidthBones)
        {
            Transform t = animator.GetBoneTransform(bone);
            if (t == null || t.position.y < bottomY - bodyHeight * LimbRoom || t.position.y > topY + bodyHeight * LimbRoom) continue;
            half = Mathf.Max(half, Mathf.Abs(Vector3.Dot(t.position - c, right)) + bodyHeight * LimbRoom);
        }
        Transform head = animator.GetBoneTransform(HumanBodyBones.Head);
        if (head != null && head.position.y > bottomY - bodyHeight * HeadRoom)
            half = Mathf.Max(half, Mathf.Abs(Vector3.Dot(head.position - c, right)) + bodyHeight * HeadRoom);
        // Hair and ribbons: as far as each chain can swing from its root.
        for (int i = 0; i < swingRoots.Count; i++)
        {
            Transform r = swingRoots[i];
            if (r == null || !MascotWindowLayout.SwingInFrame(r.position.y, swingLengths[i], bottomY, topY)) continue;
            half = Mathf.Max(half, MascotWindowLayout.SwingSide(Vector3.Dot(r.position - c, right), swingLengths[i]));
        }
        if (half <= 0f) return MascotWindowLayout.WidthRatio;
        return 2f * half * SideMargin / (smoothedHeight * FrameMargin);
    }

    // Spring bone chains of the current model: root joint and the chain length (joint to joint, plus the tip radius).
    private readonly System.Collections.Generic.List<Transform> swingRoots = new System.Collections.Generic.List<Transform>();
    private readonly System.Collections.Generic.List<float> swingLengths = new System.Collections.Generic.List<float>();
    private Vrm10Instance swingModel;

    private Vrm10Instance CurrentVrm()
    {
        if (vrm == null && actions != null) vrm = actions.GetComponentInChildren<Vrm10Instance>();
        return vrm;
    }

    private void RefreshSwingChains()
    {
        Vrm10Instance model = CurrentVrm();
        if (model == swingModel) return;
        swingModel = model;
        swingRoots.Clear();
        swingLengths.Clear();
        if (model == null || model.SpringBone == null) return;
        foreach (var spring in model.SpringBone.Springs)
        {
            if (spring == null || spring.Joints == null || spring.Joints.Count < 2 || spring.Joints[0] == null) continue;
            float length = 0f;
            for (int i = 1; i < spring.Joints.Count; i++)
                if (spring.Joints[i] != null && spring.Joints[i - 1] != null)
                    length += Vector3.Distance(spring.Joints[i].transform.position, spring.Joints[i - 1].transform.position);
            var tip = spring.Joints[spring.Joints.Count - 1];
            if (tip != null) length += tip.m_jointRadius * tip.transform.lossyScale.x;
            if (length <= 0f) continue;
            swingRoots.Add(spring.Joints[0].transform);
            swingLengths.Add(length);
        }
        Debug.Log($"[Mascot] {swingRoots.Count} swaying chains (longest {(swingLengths.Count > 0 ? Mathf.Max(swingLengths.ToArray()) : 0f):0.00} m)");
    }

    // Highest point the swaying parts can reach (part of their length above the root).
    private float SwingTop(float top)
    {
        for (int i = 0; i < swingRoots.Count; i++)
            if (swingRoots[i] != null) top = Mathf.Max(top, MascotWindowLayout.SwingTop(swingRoots[i].position.y, swingLengths[i]));
        return top;
    }

    // Off while a full-screen app is in front: the clear camera keeps the window transparent, the character is not drawn.
    public void SetVisible(bool visible) => mascotCamera.enabled = visible;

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
        // Drawn extent inside the box (rows/columns from the top-left) and the bones, to tune the framing.
        int minX = bw, maxX = -1, minRow = bh, maxRow = -1;
        for (int i = 0; i < pixels.Length; i++)
        {
            if (pixels[i].a == 0) continue;
            int px = i % bw, row = bh - 1 - i / bw;
            if (px < minX) minX = px;
            if (px > maxX) maxX = px;
            if (row < minRow) minRow = row;
            if (row > maxRow) maxRow = row;
        }
        log.Append($" | drawnExtent x={minX}..{maxX} rows={minRow}..{maxRow} of {bw}x{bh}");
        if (actions != null && animator != null && animator.isHuman)
        {
            Transform head = animator.GetBoneTransform(HumanBodyBones.Head);
            var b = new Bounds(actions.transform.position, Vector3.zero);
            foreach (Renderer rr in actions.GetComponentsInChildren<Renderer>()) b.Encapsulate(rr.bounds);
            log.Append($" | feetY={actions.transform.position.y:F3} headY={(head != null ? head.position.y : 0f):F3} boundsMin={b.min} boundsMax={b.max}");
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
            vrm = null;
            if (actions != null) SoftenRimLight(actions.transform);
        }
        if (actions != null)
        {
            // The first time, and again when the room moved the character back (the layout loaded after the start).
            if ((actions.transform.position - StagePosition).sqrMagnitude > OffStageDistance * OffStageDistance)
                PlaceOnStage(actions.transform);
            SetLayerRecursively(actions.transform, CharacterLayer);
            HideRoom();
        }

        // Safety net: lights that are still on (a lamp spawned later, or one under a kept object) stay off.
        foreach (Light other in FindObjectsByType<Light>(FindObjectsSortMode.None))
            if (other != keyLight && other.enabled) TurnOff(other);
        if (RenderSettings.sun != keyLight) RenderSettings.sun = keyLight;
        if (RenderSettings.ambientMode != AmbientMode.Flat || RenderSettings.ambientLight != AmbientColor)
        {
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = AmbientColor;
        }

        foreach (Camera other in FindObjectsByType<Camera>(FindObjectsSortMode.None))
            if (other != mascotCamera && other != clearCamera && other.enabled) TurnOff(other);
        foreach (Canvas canvas in FindObjectsByType<Canvas>(FindObjectsSortMode.None))
            if (canvas.isRootCanvas && canvas.renderMode != RenderMode.WorldSpace && canvas.enabled)
                TurnOff(canvas);
    }

    private void TurnOff(Behaviour component)
    {
        component.enabled = false;
        if (!turnedOff.Contains(component)) turnedOff.Add(component);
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

    private void SoftenRimLight(Transform character)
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
                softenedRims.Add((r, i, original));
                changed++;
            }
        }
        Debug.Log($"[Mascot] rim matcap x{scale} on {changed} materials");
    }

    // The room's place of the character is kept for the way back (the first character, or the room's new place).
    private void PlaceOnStage(Transform character)
    {
        // Stand first, without the stand-up motion (it turns the body to the chair's side after the camera framed
        // the front). From a seat this puts the character at the stand spot, which is also the place to come back to.
        if (actions != null) actions.StandImmediately();
        roomPosition = character.position;
        roomRotation = character.rotation;
        roomPoseSaved = true;
        character.position = StagePosition;
        Debug.Log($"[Mascot] character placed at {StagePosition} (room place {roomPosition})");
    }

    // The room stays loaded but is not drawn: the mascot camera sees only the character's layer, the room camera and
    // lights are off (Scan). Reflection probes would still render the room into cubemaps: turn them off too.
    // Room objects stay active, so the room controller, the furniture and the pipe keep running as they are.
    private void HideRoom()
    {
        foreach (ReflectionProbe probe in FindObjectsByType<ReflectionProbe>(FindObjectsSortMode.None))
            if (probe.enabled) TurnOff(probe);
    }

    private void SetLayerRecursively(Transform root, int layer)
    {
        if (root.gameObject.layer != layer)
        {
            if (!originalLayers.ContainsKey(root)) originalLayers[root] = root.gameObject.layer;
            root.gameObject.layer = layer;
        }
        for (int i = 0; i < root.childCount; i++) SetLayerRecursively(root.GetChild(i), layer);
    }

    // Back to the room: lights, cameras, screen UI and probes on again, the character in its room place, layers,
    // rim light, lighting and the color buffer as they were.
    private void OnDestroy()
    {
        foreach (Behaviour component in turnedOff)
            if (component != null) component.enabled = true;
        turnedOff.Clear();

        int fallbackLayer = 0;
        foreach (var pair in originalLayers)
        {
            if (pair.Key == null) continue;
            pair.Key.gameObject.layer = pair.Value;
            fallbackLayer = pair.Value;
        }
        // A model loaded during mascot mode has parts that were never on another layer: give them the room's layer.
        if (actions != null) RestoreUnknownLayers(actions.transform, fallbackLayer);
        originalLayers.Clear();

        var block = new MaterialPropertyBlock();
        foreach ((Renderer r, int index, Color color) in softenedRims)
        {
            if (r == null) continue;
            r.GetPropertyBlock(block, index);
            block.SetColor(MatcapColorId, color);
            r.SetPropertyBlock(block, index);
        }
        softenedRims.Clear();

        if (actions != null)
        {
            if (IsSitting) Stand();
            if (sleepAmount > 0f && CurrentVrm() != null && vrm.Runtime != null && vrm.Runtime.Expression != null)
                vrm.Runtime.Expression.SetWeight(ExpressionKey.Blink, 0f);
            if (roomPoseSaved)
            {
                actions.transform.position = roomPosition;
                actions.transform.rotation = roomRotation;
            }
        }

        RenderSettings.sun = originalSun;
        RenderSettings.ambientMode = originalAmbientMode;
        RenderSettings.ambientLight = originalAmbientLight;
        RenderSettings.ambientIntensity = originalAmbientIntensity;
        if (changedPipeline != null) changedPipeline.hdrColorBufferPrecision = originalPrecision;
        Debug.Log("[Mascot] room restored");
    }

    private void RestoreUnknownLayers(Transform root, int layer)
    {
        if (root.gameObject.layer == CharacterLayer) root.gameObject.layer = layer;
        for (int i = 0; i < root.childCount; i++) RestoreUnknownLayers(root.GetChild(i), layer);
    }

    private void LateUpdate()
    {
        if (actions == null) return;
        Transform root = actions.transform;
        Vector3 feet = root.position;
        Transform head = animator != null && animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.Head) : null;
        Transform hips = animator != null && animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.Hips) : null;
        // Top of the head (with the hair) is about 17% of the head bone height above it (measured with Shino),
        // plus a margin that does not shrink when zooming in, so the hair is not cut.
        Transform neck = animator != null && animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.Neck) : null;
        float headY = head != null ? head.position.y : feet.y + 1.5f;
        float top = headY + (headY - feet.y) * HeadTopRatio;
        RefreshSwingChains();
        top = SwingTop(top);
        top += (top - feet.y) * TopMargin;
        float fullHeight = Mathf.Max(0.3f, top - feet.y);
        // Sitting lowers the head; framing the sitting body would draw the character bigger. Keep the standing
        // height while sitting (except when zoomed toward the face), so the size on the screen does not change.
        float headTop = top;
        if (IsSitting && standingFullHeight > 0f)
        {
            fullHeight = standingFullHeight;
            top = Mathf.Lerp(feet.y + standingFullHeight, headTop, Mathf.Clamp01(Zoom));
        }
        else if (actions.CurrentAction == CharacterAction.Idle)
        {
            standingFullHeight = fullHeight;
        }
        float neckY = neck != null ? neck.position.y : headY - fullHeight * 0.05f;
        float faceHeight = (headTop - neckY) * (1f + FaceBelowNeck);
        int zoomStep = Mathf.RoundToInt(Mathf.Clamp01(Zoom) * MascotWindowLayout.MaxZoom);
        float height = Mathf.Max(0.1f, (float)MascotWindowLayout.FramedHeight(fullHeight, faceHeight, zoomStep));
        // The top of the head stays near the top of the box while zooming; the bottom edge rises.
        Vector3 hipsAxis = hips != null ? new Vector3(hips.position.x, 0f, hips.position.z) : new Vector3(feet.x, 0f, feet.z);
        Vector3 headAxis = head != null ? new Vector3(head.position.x, 0f, head.position.z) : hipsAxis;
        Vector3 axis = Vector3.Lerp(hipsAxis, headAxis, Mathf.Clamp01(Zoom));
        Vector3 center = new Vector3(axis.x, top - height * 0.5f, axis.z);

        // Ctrl + drag: look at another part. The frame stays on the body (between the feet and the top of the head,
        // and within half a body height to the sides).
        Vector3 right = framed ? mascotCamera.transform.right : Vector3.right;
        float maxDown = Mathf.Max(0f, (top - feet.y) - height);
        Pan = new Vector2(Mathf.Clamp(Pan.x, -fullHeight * 0.5f, fullHeight * 0.5f), Mathf.Clamp(Pan.y, -maxDown, 0f));
        center += right * Pan.x + Vector3.up * Pan.y;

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
        DesiredAspect = MeasureAspect(feet.y, top, fullHeight);
        // From the viewer's side: the light turns with the camera, so it always comes from in front of the screen.
        keyLight.transform.rotation = mascotCamera.transform.rotation * Quaternion.Euler(KeyLightPitch, KeyLightYaw, 0f);
        UpdateDoze();
        UpdateGaming();
    }

    // Clicking the character: a smile and the next gesture (gestures only start from standing idle).
    // --- Drag, sitting on edges, dozing -------------------------------------------------------------------------

    // The box moved on the screen by (dx, dy) pixels: move the character (and the camera with it) by the same amount
    // in the world. The picture does not change, but the hair and skirt springs feel the motion and sway.
    public void Nudge(int dxPixels, int dyPixels, int boxHeightPixels)
    {
        if (actions == null || !framed || boxHeightPixels <= 0 || (dxPixels == 0 && dyPixels == 0)) return;
        float metersPerPixel = smoothedHeight * FrameMargin / boxHeightPixels;
        // Sideways only: moving the character up and down fought the code that keeps it on the floor and made the
        // picture shake (seen when zoomed in).
        if (dxPixels == 0) return;
        Vector3 delta = mascotCamera.transform.right * dxPixels * metersPerPixel;
        actions.transform.position += delta;
        smoothedCenter += delta;
    }

    public bool IsSitting => actions != null && actions.CurrentAction == CharacterAction.Sitting;

    public bool Sit() => actions != null && (IsSitting || actions.TrySetAction(CharacterAction.Sitting));

    public void Stand()
    {
        if (IsSitting) actions.TrySetAction(CharacterAction.Idle);
    }

    // Where the hips are drawn, as a fraction of the box height from its top (0 = top, 1 = bottom).
    public bool TryGetHipsFromTop(out float fraction)
    {
        fraction = 0f;
        Transform hips = animator != null && animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.Hips) : null;
        if (hips == null || !framed) return false;
        Vector3 viewport = mascotCamera.WorldToViewportPoint(hips.position);
        fraction = 1f - BoxFractionY(viewport.y);
        return viewport.z > 0f;
    }

    // Dozing: the eyes close and the head drops a little, breathing slowly. Any input wakes the character.
    private const float DozeHeadAngle = 16f;
    private const float DozeBreathAngle = 2.5f;
    private const float DozeFadeSeconds = 1.5f;
    private bool sleeping;
    private float sleepAmount;
    private Vrm10Instance vrm;
    public bool IsSleeping => sleeping;

    public void SetSleeping(bool value)
    {
        if (sleeping == value) return;
        sleeping = value;
        Debug.Log(value ? "[Mascot] dozing off" : "[Mascot] awake");
    }

    private void UpdateDoze()
    {
        float target = sleeping ? 1f : 0f;
        float previous = sleepAmount;
        sleepAmount = Mathf.MoveTowards(sleepAmount, target, Time.unscaledDeltaTime / DozeFadeSeconds);
        // Dozing owns the blink weight: the automatic blinking waits until the eyes are open again.
        if (expressions is CharacterExpressionController blinker) blinker.AutoBlinkPaused = sleepAmount > 0f;
        if (actions == null || (previous <= 0f && sleepAmount <= 0f)) return;
        CurrentVrm();
        // Only while dozing or waking up: other expressions keep the blink weight otherwise.
        if (vrm != null && vrm.Runtime != null && vrm.Runtime.Expression != null)
            vrm.Runtime.Expression.SetWeight(ExpressionKey.Blink, sleepAmount);
        if (sleepAmount <= 0f) return;
        Transform neck = animator != null && animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.Neck) : null;
        if (neck == null) return;
        float breath = Mathf.Sin(Time.unscaledTime * 0.9f) * DozeBreathAngle;
        neck.rotation = Quaternion.AngleAxis((DozeHeadAngle + breath) * sleepAmount, actions.transform.right) * neck.rotation;
    }

    // Watching a game on another monitor (2026-12-11 decision; 2026-12-15 first version). The upper body and the
    // head turn toward that monitor (left, right, up or down), sway a little with the play, and now and then the
    // face lights up. Never toward the viewer. The game motion and props (a controller, sunglasses) are not made yet:
    // they replace this later.
    private const float GamingTurnAngle = 38f;   // sideways: chest + neck + head together
    private const float GamingLookUpAngle = 22f; // up or down: neck + head
    private const float GamingSwayAngle = 2.5f;
    private const float GamingFadeSeconds = 0.8f;
    private const float GamingReactionMinSeconds = 7f;
    private const float GamingReactionMaxSeconds = 16f;
    private const int GamingReactionMs = 1800;
    private int gamingX, gamingY;
    private int lastGamingX, lastGamingY = 1;
    private float gamingAmount;
    private float nextGamingReaction;
    public bool IsGaming => gamingX != 0 || gamingY != 0;

    // x: -1 = the game is on the screen's left, +1 = right; y: +1 = above, -1 = below; both 0 = no game.
    public void SetGaming(int x, int y)
    {
        x = System.Math.Sign(x);
        y = System.Math.Sign(y);
        if (gamingX == x && gamingY == y) return;
        gamingX = x;
        gamingY = y;
        nextGamingReaction = Time.unscaledTime + GamingReactionMinSeconds;
        Debug.Log(!IsGaming ? "[Mascot] game over" : $"[Mascot] watching a game ({(x < 0 ? "left" : x > 0 ? "right" : y > 0 ? "above" : "below")})");
    }

    private void UpdateGaming()
    {
        gamingAmount = Mathf.MoveTowards(gamingAmount, IsGaming ? 1f : 0f, Time.unscaledDeltaTime / GamingFadeSeconds);
        if (IsGaming) { lastGamingX = gamingX; lastGamingY = gamingY; }
        if (gamingAmount <= 0f || actions == null || animator == null || !animator.isHuman || !framed) return;

        float w = Mathf.SmoothStep(0f, 1f, gamingAmount);
        float sway = Mathf.Sin(Time.unscaledTime * 1.7f) * GamingSwayAngle * gamingAmount;
        // The face points along viewDirection (toward the viewer); turn it toward the game's side of the screen.
        Vector3 target = lastGamingX != 0
            ? Vector3.RotateTowards(viewDirection, mascotCamera.transform.right * lastGamingX, GamingTurnAngle * Mathf.Deg2Rad * w, 0f)
            : Vector3.RotateTowards(viewDirection, Vector3.up * lastGamingY, GamingLookUpAngle * Mathf.Deg2Rad * w, 0f);
        Quaternion full = Quaternion.FromToRotation(viewDirection, target);
        if (lastGamingX != 0) Rotate(HumanBodyBones.UpperChest, HumanBodyBones.Chest, Quaternion.Slerp(Quaternion.identity, full, 0.3f));
        Rotate(HumanBodyBones.Neck, HumanBodyBones.Neck, Quaternion.Slerp(Quaternion.identity, full, lastGamingX != 0 ? 0.3f : 0.4f));
        Rotate(HumanBodyBones.Head, HumanBodyBones.Head,
            Quaternion.AngleAxis(sway, viewDirection) * Quaternion.Slerp(Quaternion.identity, full, lastGamingX != 0 ? 0.4f : 0.6f));

        if (IsGaming && !sleeping && Time.unscaledTime >= nextGamingReaction)
        {
            nextGamingReaction = Time.unscaledTime + UnityEngine.Random.Range(GamingReactionMinSeconds, GamingReactionMaxSeconds);
            expressions?.TrySetExpression(UnityEngine.Random.value < 0.6f ? Expressions.Happy : Expressions.Surprised, GamingReactionMs);
        }

        void Rotate(HumanBodyBones bone, HumanBodyBones fallback, Quaternion turn)
        {
            Transform t = animator.GetBoneTransform(bone);
            if (t == null) t = animator.GetBoneTransform(fallback);
            if (t != null) t.rotation = turn * t.rotation;
        }
    }

    public void React()
    {
        if (actions == null) return;
        expressions?.TrySetExpression(Expressions.Happy, ReactionExpressionMs);
        actions.TryPlayNextGesture();
    }
}
