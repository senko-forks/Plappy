using Plappy.Sync;

namespace Plappy.Library;

/// <summary>Read a clip or timeline only after checking the size on the open file.</summary>
internal static class AnimationFile
{
    public static byte[] Read(string path)
    {
        using var stream = File.OpenRead(path);
        var length = stream.Length;
        if (length > PairPacket.MaxFile)
            throw new InvalidDataException("This animation file is too large.");
        var data = new byte[length];
        stream.ReadExactly(data);
        return data;
    }
}
