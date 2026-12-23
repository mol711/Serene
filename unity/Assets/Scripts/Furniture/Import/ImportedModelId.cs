using System;
using System.IO;

internal static class ImportedModelId
{
    public const string Prefix = "glb-";

    public static bool IsImported(string modelId) =>
        modelId != null && modelId.StartsWith(Prefix, StringComparison.Ordinal);

    public static string GetPath(string directory, string modelId)
    {
        if (!IsImported(modelId) || modelId.Length != 68)
            throw new InvalidDataException("GLBの素材IDが不正です。");
        for (int index = Prefix.Length; index < modelId.Length; index++)
        {
            char value = modelId[index];
            if (!((value >= '0' && value <= '9') || (value >= 'a' && value <= 'f')))
                throw new InvalidDataException("GLBの素材IDが不正です。");
        }
        return Path.Combine(directory, modelId + ".glb");
    }
}
