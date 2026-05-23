using System.Runtime.InteropServices;

namespace Singingway.Bgm;

/// <summary>
/// Memory layout of a single FFXIV BGM scene. Ported from
/// perchbirdd/OrchestrionPlugin (Orchestrion/Game/BGMSystem/BGMScene.cs).
///
/// The game keeps an array of 12 of these. We only read <see cref="BgmReference"/> and
/// <see cref="BgmId"/>, but the FULL layout must be reproduced so the array stride
/// (sizeof) is correct when indexing scenes[i]. Field order/sizes matter; the trailing
/// "Unknown" fields are effectively padding. All fields are public so the unused ones
/// don't trip CS0649.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public unsafe struct BgmScene
{
    public int SceneIndex;
    public uint Flags;                // SceneFlags bitfield in Orchestrion; only its 4-byte size matters here
    public int Padding1;
    public ushort BgmReference;       // Reference into BGM/BGMSwitch/BGMSituation sheets; 0 means the scene is inactive
    public ushort BgmId;              // The actual BGM row currently playing in this scene
    public ushort PreviousBgmId;
    public byte TimerEnable;
    public byte Padding2;
    public float Timer;
    public fixed byte DisableRestartList[24];
    public byte Unknown1;
    public uint Unknown2;
    public uint Unknown3;
    public uint Unknown4;
    public uint Unknown5;
    public uint Unknown6;
    public ulong Unknown7;
    public uint Unknown8;
    public byte Unknown9;
    public byte Unknown10;
    public byte Unknown11;
    public byte Unknown12;
    public float Unknown13;
    public uint Unknown14;
}
