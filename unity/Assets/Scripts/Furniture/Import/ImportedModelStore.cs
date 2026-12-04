using System;
using System.IO;
using System.Security.Cryptography;
using UniGLTF;

internal sealed class ImportedModelStore
{
    private readonly string directory;
    public ImportedModelStore(string directory) { this.directory = directory; }
    public string GetPath(string modelId) => ImportedModelId.GetPath(directory, modelId);

    public string Cache(string sourcePath)
    {
        if (!string.Equals(Path.GetExtension(sourcePath), ".glb", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(".glb ファイルを選択してください。");

        // 自己完結したGLBを読み込み、内容のハッシュを素材IDにする。
        byte[] bytes = GlbFileValidator.Read(sourcePath);

        using (GltfData data = new GlbBinaryParser(bytes, sourcePath).Parse())
        {
            foreach (glTFBuffer buffer in data.GLTF.buffers)
            {
                ValidateEmbeddedUri(buffer.uri);
            }

            foreach (glTFImage image in data.GLTF.images)
            {
                ValidateEmbeddedUri(image.uri);
            }
        }

        string hash;
        using (SHA256 sha = SHA256.Create())
        {
            hash = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }

        string modelId = ImportedModelId.Prefix + hash;
        Directory.CreateDirectory(directory);
        string modelPath = GetPath(modelId);
        if (!File.Exists(modelPath))
        {
            string temporaryPath = modelPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temporaryPath, bytes);
                if (!File.Exists(modelPath))
                {
                    File.Move(temporaryPath, modelPath);
                }
            }
            finally
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
        }

        return modelId;
    }

    private static void ValidateEmbeddedUri(string uri)
    {
        if (!string.IsNullOrEmpty(uri) && !uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "外部ファイルを参照しています。テクスチャとメッシュを埋め込んだGLBで書き出してください。");
        }
    }

}
