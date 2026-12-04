using Serene.Shared;
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

internal static class RoomLockImage
{
    public static void Export(Camera camera, IReadOnlyList<GameObject> excludedRoots, string path)
    {
        if (camera == null || excludedRoots == null || excludedRoots.Count == 0)
            throw new InvalidOperationException("ロック画像用のカメラまたは除外対象が未設定です。");
        foreach (GameObject root in excludedRoots)
            if (root == null || root.scene != camera.gameObject.scene)
                throw new InvalidOperationException("ロック画像の除外対象が現在のシーンにありません。");

        const int width = 1920;
        const int height = 1080;
        var hiddenRenderers = new List<Renderer>();
        var hiddenCanvases = new List<Canvas>();
        RenderTexture previousActive = RenderTexture.active;
        RenderTexture previousTarget = camera.targetTexture;
        RenderTexture target = RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.ARGB32);
        Texture2D image = null;
        byte[] png;
        try
        {
            var request = new UniversalRenderPipeline.SingleCameraRequest { destination = target };
            if (!RenderPipeline.SupportsRenderRequest(camera, request))
                throw new InvalidOperationException("現在のレンダーパイプラインは画像出力に対応していません。");

            foreach (GameObject root in excludedRoots)
            {
                foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>())
                {
                    if (renderer.forceRenderingOff) continue;
                    hiddenRenderers.Add(renderer);
                    renderer.forceRenderingOff = true;
                }
            }
            foreach (Canvas canvas in UnityEngine.Object.FindObjectsByType<Canvas>())
            {
                if (!canvas.enabled || canvas.gameObject.scene != camera.gameObject.scene) continue;
                hiddenCanvases.Add(canvas);
                canvas.enabled = false;
            }

            RenderPipeline.SubmitRenderRequest(camera, request);
            RenderTexture.active = target;
            image = new Texture2D(width, height, TextureFormat.RGB24, false);
            image.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
            png = image.EncodeToPNG();
            if (png == null || png.Length == 0) throw new InvalidOperationException("PNG画像を生成できませんでした。");
        }
        finally
        {
            RenderTexture.active = previousActive;
            camera.targetTexture = previousTarget;
            RenderTexture.ReleaseTemporary(target);
            if (image != null) UnityEngine.Object.Destroy(image);
            foreach (Renderer renderer in hiddenRenderers) if (renderer != null) renderer.forceRenderingOff = false;
            foreach (Canvas canvas in hiddenCanvases) if (canvas != null) canvas.enabled = true;
        }

        AtomicFile.WriteBytes(path, png);
    }
}
