using System;
using Dalamud.Plugin.Services;

namespace Singingway.Bgm;

/// <summary>
/// Watches the game's BGM scene array on each framework tick and reports the
/// top-priority (lowest scene index) song that is currently audible.
///
/// Detection approach ported from perchbirdd/OrchestrionPlugin
/// (Orchestrion/BGMSystem/BGMController.cs): lower scene index = higher priority,
/// so the audible song is the first active scene with a real BgmId.
/// </summary>
public sealed class BgmWatcher : IDisposable
{
    private const int SceneCount = 12;
    private const ushort SilentBgmId = 9999; // sentinel the game uses for silence/no-track

    private readonly IFramework framework;

    /// <summary>The BgmId currently audible. 0 means nothing is playing / not detected.</summary>
    public int CurrentSongId { get; private set; }

    /// <summary>Fires when the top-priority song changes, passing the new BgmId (0 = silence).</summary>
    public event Action<int>? SongChanged;

    public BgmWatcher(IFramework framework, ISigScanner sigScanner)
    {
        this.framework = framework;

        try
        {
            BgmAddressResolver.Init(sigScanner);
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "[Singingway] Failed to resolve BGM addresses; song detection disabled. " +
                                 "The signature may need updating for the current game patch.");
        }

        this.framework.Update += OnFrameworkUpdate;
    }

    public void Dispose()
    {
        framework.Update -= OnFrameworkUpdate;
        SongChanged = null;
    }

    private void OnFrameworkUpdate(IFramework fw)
    {
        // Hot path: keep this cheap and allocation-free. Name resolution happens
        // only on change, in the SongChanged handler.
        var top = ReadTopPrioritySong();
        if (top == CurrentSongId) return;

        CurrentSongId = top;
        SongChanged?.Invoke(top);
    }

    private static unsafe int ReadTopPrioritySong()
    {
        var listPtr = BgmAddressResolver.BgmSceneList;
        if (listPtr == nint.Zero) return 0;

        var scenes = (BgmScene*)listPtr;
        for (var i = 0; i < SceneCount; i++)
        {
            if (scenes[i].BgmReference == 0) continue;       // scene inactive
            var id = scenes[i].BgmId;
            if (id != 0 && id != SilentBgmId) return id;     // first live scene wins (highest priority)
        }

        return 0;
    }
}
