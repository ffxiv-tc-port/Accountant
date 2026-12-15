using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace Accountant.Gui.Helper;

/// <summary>出廠字級（16 px）下的設計像素換成目前字級的像素。</summary>
/// <remarks>GetFontSize() 已含全域縮放，不再乘 GlobalScale；只能在繪製中呼叫，量的是當下推入的字型。</remarks>
public static class UiScale
{
    // Dalamud 出廠字級；不用 UiBuilder.DefaultFontSizePx：那是使用者改過的字級，當分母會抵銷放大。
    private const float FactoryFontSizePx = 12f * 4f / 3f;

    public static float Px(float designPixels)
        => designPixels * ImGui.GetFontSize() / FactoryFontSizePx;

    public static Vector2 Px(float designX, float designY)
        => new(Px(designX), Px(designY));
}
