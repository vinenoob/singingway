using System.Runtime.InteropServices;
using Dalamud.Plugin.Services;

namespace Singingway.Bgm;

/// <summary>
/// Resolves the location of the game's BGM scene array via signature scanning.
/// Ported (and trimmed to read-only detection) from perchbirdd/OrchestrionPlugin
/// (Orchestrion/BGMSystem/BGMAddressResolver.cs).
/// </summary>
public static class BgmAddressResolver
{
    private static nint baseAddress;

    public static bool Resolved => baseAddress != nint.Zero;

    public static void Init(ISigScanner sigScanner)
    {
        // Static address holding the pointer to the BGM scene manager.
        baseAddress = sigScanner.GetStaticAddressFromSig("48 8B 05 ?? ?? ?? ?? 48 85 C0 74 51 83 78 08 0B");
        Plugin.Log.Debug($"[Singingway] BGM base address resolved: {baseAddress.ToInt64():X}");
    }

    /// <summary>
    /// Pointer to the first element of the 12-entry BGMScene array, or Zero if unavailable.
    /// </summary>
    public static nint BgmSceneList
    {
        get
        {
            if (baseAddress == nint.Zero) return nint.Zero;

            var baseObject = Marshal.ReadIntPtr(baseAddress);
            // The game itself guards against this pointer being null in several places.
            return baseObject == nint.Zero ? nint.Zero : Marshal.ReadIntPtr(baseObject + 0xC0);
        }
    }
}
