using System;
using System.IO;
using System.Security.Cryptography;
using UnityEngine;

namespace DarkwoodMultiplayerFramework.DarkwoodAdapter;

// Compare the pair before save transfer. RN keeps vanilla's Application.version.
internal static class GameContent
{
    private const string Code = "96D50FFA00378F37CC8CDDBABA879404F9D9AB98C0B621CB44027A56F4D0B099";
    private const string Data = "C791450C855F0D0F33FE31EB52BD40028EA59652A37EED0CB9F07F15860A112F";
    internal static readonly string Version = Detect();
    internal static bool Nightmare => Version.EndsWith("|RN-1.1g", StringComparison.Ordinal);
    internal static bool Valid => Version.Length != 0;

    private static string Detect()
    {
        try
        {
            var assembly = Digest(Path.Combine(Application.dataPath, "Managed", "Assembly-CSharp.dll"));
            var resources = Digest(Path.Combine(Application.dataPath, "resources.assets"));
            return Classify(Application.version, assembly, resources);
        }
        catch (Exception e)
        {
            Debug.LogWarning("[DMF] Game content check failed: " + e.Message);
            return string.Empty;
        }
    }

    internal static string Classify(string version, string assembly, string resources)
    {
        if ((assembly == Code) != (resources == Data)) return string.Empty;
        if (assembly == Code) return version + "|RN-1.1g";
        return version;
    }

    private static string Digest(string path)
    {
        using var stream = File.OpenRead(path);
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
    }
}
