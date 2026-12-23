using System;
using System.IO;

internal static class GlbFileValidator
{
    public const int DefaultMaxBytes = 100 * 1024 * 1024;

    public static byte[] Read(string sourcePath, int maxImportBytes = DefaultMaxBytes)
    {
        const int headerLength = 12;
        const int chunkHeaderLength = 8;
        const uint glbMagic = 0x46546C67;
        const uint jsonChunk = 0x4E4F534A;
        const uint binaryChunk = 0x004E4942;

        using FileStream stream = File.Open(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        long length = stream.Length;
        if (length > maxImportBytes)
            throw new InvalidDataException("家具GLBのサイズが取り込み上限を超えています。");

        using var reader = new BinaryReader(stream);
        if (length < headerLength + chunkHeaderLength || reader.ReadUInt32() != glbMagic ||
            reader.ReadUInt32() != 2 || reader.ReadUInt32() != length)
            throw new InvalidDataException("有効なGLB 2.0ファイルを指定してください。");

        int chunkIndex = 0;
        while (stream.Position < length)
        {
            if (length - stream.Position < chunkHeaderLength)
                throw new InvalidDataException("GLBのチャンクヘッダーが途中で切れています。");

            uint chunkLength = reader.ReadUInt32();
            uint chunkType = reader.ReadUInt32();
            if (chunkLength % 4 != 0 || chunkLength > length - stream.Position)
                throw new InvalidDataException("GLBのチャンクサイズが不正です。");
            if (chunkIndex == 0 && (chunkType != jsonChunk || chunkLength == 0))
                throw new InvalidDataException("GLBの先頭に有効なJSONチャンクがありません。");
            if ((chunkType == jsonChunk && chunkIndex != 0) || (chunkType == binaryChunk && chunkIndex != 1))
                throw new InvalidDataException("GLBのチャンクの並びが不正です。");

            stream.Seek(chunkLength, SeekOrigin.Current);
            chunkIndex++;
        }

        stream.Position = 0;
        byte[] bytes = reader.ReadBytes((int)length);
        if (bytes.Length != length)
            throw new EndOfStreamException("GLBの読み込みが途中で終了しました。");
        return bytes;
    }

}
