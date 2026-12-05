using System.Security.Cryptography;

namespace PanelApp.Core;

/// <summary>Quick identity: size + first and last 64 KB. Lets progress and bookmarks survive renames and moves.</summary>
public static class FileHasher
{
    const int Chunk = 64 * 1024;

    public static string Hash(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.SequentialScan);
        long len = fs.Length;
        using var sha = SHA1.Create();
        var lenBytes = BitConverter.GetBytes(len);
        sha.TransformBlock(lenBytes, 0, lenBytes.Length, null, 0);
        var buf = new byte[Chunk];
        int n = fs.ReadAtLeast(buf, Chunk, throwOnEndOfStream: false);
        sha.TransformBlock(buf, 0, n, null, 0);
        if (len > Chunk)
        {
            fs.Seek(Math.Max(Chunk, len - Chunk), SeekOrigin.Begin);
            n = fs.ReadAtLeast(buf, Chunk, throwOnEndOfStream: false);
            sha.TransformBlock(buf, 0, n, null, 0);
        }
        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return Convert.ToHexString(sha.Hash!).ToLowerInvariant();
    }

    public static string HashOfString(string s) =>
        Convert.ToHexString(SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
}
