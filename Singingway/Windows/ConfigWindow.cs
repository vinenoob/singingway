using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace Singingway.Windows;

public sealed class ConfigWindow : Window, IDisposable
{
    private readonly Plugin plugin;
    private readonly Configuration configuration;

    public ConfigWindow(Plugin plugin)
        : base("Singingway Settings###SingingwayConfig")
    {
        Flags = ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;
        Size = new Vector2(360, 240);
        SizeCondition = ImGuiCond.FirstUseEver;

        this.plugin = plugin;
        configuration = plugin.Configuration;
    }

    public void Dispose() { }

    public override void PreDraw()
    {
        // Flags must be set before Draw() or they won't apply this frame.
        if (configuration.IsConfigWindowMovable)
            Flags &= ~ImGuiWindowFlags.NoMove;
        else
            Flags |= ImGuiWindowFlags.NoMove;
    }

    public override void Draw()
    {
        var enabled = configuration.Enabled;
        if (ImGui.Checkbox("Enable lyrics overlay", ref enabled))
            plugin.SetOverlayEnabled(enabled);

        var locked = configuration.Locked;
        if (ImGui.Checkbox("Lock overlay (click-through, no chrome)", ref locked))
        {
            configuration.Locked = locked;
            configuration.Save();
        }
        HelpMarker("When locked, the overlay has no title bar or background, can't be moved, " +
                   "and passes mouse clicks to the game. Unlock here (or /lyrics lock) to reposition it.");

        var floating = configuration.FloatingOverlay;
        if (ImGui.Checkbox("Floating karaoke (outlined text, wipe)", ref floating))
        {
            configuration.FloatingOverlay = floating;
            configuration.Save();
        }
        HelpMarker("Draws the lyric straight onto the screen instead of in a box: outlined glyphs " +
                   "centered in the lower third, with a left-to-right highlight sweep across the " +
                   "active line. Uncheck for the classic scrolling list.");

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        // Font scale: how large lyric text renders in the overlay. Clamped to the same
        // 0.5–4 range the renderer enforces via SetWindowFontScale.
        var fontScale = configuration.FontScale;
        if (ImGui.SliderFloat("Font scale", ref fontScale, 0.5f, 4f, "%.2fx"))
        {
            configuration.FontScale = Math.Clamp(fontScale, 0.5f, 4f);
            configuration.Save();
        }
        HelpMarker("Size of the lyric text in the overlay. Takes effect immediately.");

        // Manual sync offset: nudges the playhead the renderer reads. Positive values make
        // lines appear later; negative makes them appear earlier. Drag-only spec is ±2000ms.
        var offset = configuration.SyncOffsetMs;
        if (ImGui.SliderInt("Sync offset", ref offset, -2000, 2000, "%d ms"))
        {
            configuration.SyncOffsetMs = Math.Clamp(offset, -2000, 2000);
            configuration.Save();
        }
        HelpMarker("Fine-tune timing if lyrics run ahead or behind. Positive = show lines later, " +
                   "negative = show them earlier. Ctrl+click a slider to type an exact value.");

        ImGui.SameLine();
        if (ImGui.Button("Reset"))
        {
            configuration.SyncOffsetMs = 0;
            configuration.Save();
        }
    }

    private static void HelpMarker(string text)
    {
        ImGui.SameLine();
        ImGui.TextDisabled("(?)");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(text);
    }
}
